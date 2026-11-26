using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Z180.Core.Build;
using Z180.Core.Cpu;

namespace Z180.Core.Debugging;

/// <summary>
/// The real SC126 or aZ80 as a debug target, driven through the Small Computer Monitor's console:
/// Intel HEX download, G, R, S (single step with SCM's next-address prediction), M, and RST 28
/// bytes planted by the IDE as breakpoints (SCM stops on a foreign RST 28 with "Trap" and the
/// registers). Planted bytes are removed at every stop, so memory, disassembly and SCM's own step
/// always see the real program. Pausing a running program is not possible (no NMI on the board).
/// </summary>
public sealed partial class ScmTarget : IDebugTarget
{
    private const byte Rst28 = 0xEF;

    private readonly ISerialLink _link;
    private readonly SemaphoreSlim _ops = new(1, 1);
    private readonly object _rxLock = new();
    private readonly HashSet<ushort> _breakpoints = new();
    private readonly Dictionary<ushort, byte> _image = new();    // program bytes as loaded
    private readonly Dictionary<ushort, byte> _planted = new();  // address -> original byte
    private StringBuilder? _capture;                             // protocol traffic (not shown in the console)
    private readonly StringBuilder _tail = new();                // recent console text while running
    private TaskCompletionSource<string>? _stopWaiter;           // set while a program runs under control
    private CpuRegisters _registers = new();
    private volatile bool _pauseRequested;

    public ScmTarget(ISerialLink link, string name = "SC126 board")
    {
        _link = link;
        Name = name;
        _link.Received += OnReceived;
    }

    public string Name { get; }
    public TargetState State { get; private set; } = TargetState.Running;

    /// <summary>
    /// A program started with G is executing (until a breakpoint, its return or a reset): SCM is
    /// busy, so memory cannot be read or patched now.
    /// </summary>
    public bool ProgramRunning => State == TargetState.Running && _stopWaiter != null;
    public StopReason LastStop { get; private set; } = StopReason.Reset;

    /// <summary>Line map of the loaded program (for step out).</summary>
    public SourceMap? Map { get; set; }

    /// <summary>Bytes per Intel HEX record when downloading.</summary>
    public int HexRecordSize { get; set; } = 16;

    /// <summary>Read the program back after a download and compare.</summary>
    public bool VerifyDownload { get; set; } = true;

    /// <summary>Line speed (download timeouts): 115200 on the SC126, 57600 on the aZ80.</summary>
    public int Baud { get; set; } = 115200;

    /// <summary>Z180: an SCM restart may be a TRAP (ITC register at F4h); the Z80 has no TRAP.</summary>
    public CpuModel Cpu { get; set; } = CpuModel.Z180;

    /// <summary>Name of the board in messages ("SC126", "aZ80").</summary>
    public string BoardName { get; set; } = "SC126";

    /// <summary>
    /// true (aZ80): without a reset line, reset with SCM's RESET command or ask for the reset button.
    /// false (SC126 over WiFi without USB): RESET is a cold start and would move SCM's console back to
    /// serial A, away from the link - a start then goes without a reset and a reset is refused.
    /// </summary>
    public bool SoftReset { get; set; }

    /// <summary>Seconds to wait for the reset button when the link has no reset line and SCM does not answer.</summary>
    public double ResetButtonSeconds { get; set; } = 60;

    public event Action<byte[]>? ConsoleOutput;
    public event Action<TargetState, StopReason>? StateChanged;

    /// <summary>
    /// The step of a long operation and its share done (0..1, null = not known): resetting, downloading,
    /// verifying, starting. Raised on background threads.
    /// </summary>
    public event Action<string, double?>? Progress;

    /// <summary>Protocol messages for the IDE's output pane.</summary>
    public event Action<string>? Log;

    // ---- receiving --------------------------------------------------------------------------

    private string _echo = "";                       // echo of our G command, not shown
    private readonly Graphics.GfxDecoder _frameFilter = new();
    private readonly StringBuilder _held = new();    // console text that may be the start of a stop report

    private static readonly string[] ReportStarts = { "Trap\r\nPC:", "Breakpoint\r\nPC:" };

    /// <summary>
    /// Index from which <paramref name="s"/> could be (the beginning of) SCM's stop report; text before
    /// it is ordinary program output and can be shown.
    /// </summary>
    private static int PossibleReportStart(string s)
    {
        for (int i = Math.Max(0, s.Length - 200); i < s.Length; i++)
        {
            if (s[i] != 'T' && s[i] != 'B') continue;
            string rest = s[i..];
            foreach (string start in ReportStarts)
                if (start.StartsWith(rest, StringComparison.Ordinal) || rest.StartsWith(start, StringComparison.Ordinal))
                    return i;
        }
        return s.Length;
    }

    private void OnReceived(byte[] data)
    {
        string text = Encoding.Latin1.GetString(data);
        TaskCompletionSource<string>? stop = null;
        string stopText = "";
        string show = "";
        lock (_rxLock)
        {
            if (_capture != null)
            {
                _capture.Append(text);
                Monitor.PulseAll(_rxLock);
            }
            else
            {
                // the echo of our G command is protocol, not output
                int k = 0;
                while (_echo.Length > 0 && k < text.Length && text[k] == _echo[0]) { k++; _echo = _echo[1..]; }
                if (k < text.Length) _echo = "";
                text = text[k..];

                // SCM's messages are looked for in the text without graphics frames (frame bytes
                // such as 0D 0A 2A must not look like the prompt)
                _tail.Append(Encoding.Latin1.GetString(_frameFilter.Feed(Encoding.Latin1.GetBytes(text))));
                if (_tail.Length > 600) _tail.Remove(0, _tail.Length - 400);
                if (_stopWaiter == null)
                {
                    show = text;
                }
                else
                {
                    _held.Append(text);
                    string t = _tail.ToString();
                    var m = StopRegex().Match(t);
                    if (m.Success)
                    {
                        stop = _stopWaiter;
                        _stopWaiter = null;
                        stopText = m.Value;
                        _tail.Clear();
                        // show what came before the report
                        string held = _held.ToString();
                        int report = held.LastIndexOf(m.Groups[1].Value + "\r\n", StringComparison.Ordinal);
                        show = report >= 0 ? held[..report] : "";
                        _held.Clear();
                    }
                    else
                    {
                        string held = _held.ToString();
                        int keep = PossibleReportStart(held);
                        show = held[..keep];
                        _held.Remove(0, keep);
                        // SCM prints just "*" when a program returns (after our swallowed echo)
                        if (t.EndsWith("\r\n*", StringComparison.Ordinal) || t == "*")
                        {
                            // a prompt without "Trap": the program returned to SCM, or SCM restarted
                            // (TRAP, reset button). Confirm after a quiet moment.
                            var waiter = _stopWaiter;
                            int length = _tail.Length;
                            bool banner = t.Contains("Small Computer Monitor", StringComparison.Ordinal);
                            _ = Task.Delay(300).ContinueWith(_ =>
                            {
                                string rest;
                                lock (_rxLock)
                                {
                                    if (_stopWaiter != waiter || _tail.Length != length) return;
                                    _stopWaiter = null;
                                    _tail.Clear();
                                    rest = _held.ToString();
                                    _held.Clear();
                                }
                                if (rest.Length > 0) ConsoleOutput?.Invoke(Encoding.Latin1.GetBytes(rest));
                                waiter.TrySetResult(banner ? "restart" : "exit");
                            });
                        }
                    }
                }
            }
        }
        if (show.Length > 0) ConsoleOutput?.Invoke(Encoding.Latin1.GetBytes(show));
        stop?.TrySetResult(stopText);
    }

    // "Trap" or "Breakpoint", the register line, the prompt
    [GeneratedRegex(@"(Trap|Breakpoint)\r\n(PC:[0-9A-F]{4} AF:[0-9A-F]{4}[^\r]*)\r\n\*$")]
    private static partial Regex StopRegex();

    [GeneratedRegex(@"PC:(?<PC>[0-9A-F]{4}) AF:(?<AF>[0-9A-F]{4}) BC:(?<BC>[0-9A-F]{4}) DE:(?<DE>[0-9A-F]{4}) HL:(?<HL>[0-9A-F]{4}) IX:(?<IX>[0-9A-F]{4}) IY:(?<IY>[0-9A-F]{4})")]
    private static partial Regex Line1Regex();

    [GeneratedRegex(@"SP:(?<SP>[0-9A-F]{4}) AF'(?<AF_>[0-9A-F]{4}) BC'(?<BC_>[0-9A-F]{4}) DE'(?<DE_>[0-9A-F]{4}) HL'(?<HL_>[0-9A-F]{4}) \(S\)[0-9A-F]{4} IR:(?<IR>[0-9A-F]{4})")]
    private static partial Regex Line2Regex();

    [GeneratedRegex(@"^(?<addr>[0-9A-F]{4}):  (?<bytes>(?:[0-9A-F]{2} {1,2}){16})", RegexOptions.Multiline)]
    private static partial Regex MemoryLineRegex();

    /// <summary>
    /// Sends <paramref name="command"/> and collects the reply until <paramref name="done"/> is true.
    /// The reply is not shown in the console.
    /// </summary>
    private string Exchange(string command, Func<string, bool> done, TimeSpan timeout, Action<double>? sent = null)
    {
        lock (_rxLock) _capture = new StringBuilder();
        try
        {
            byte[] bytes = Encoding.Latin1.GetBytes(command);
            if (sent == null) _link.Write(bytes);
            else
            {
                // in pieces, to tell how far it is (a piece takes about 90 ms at 57600 baud)
                for (int i = 0; i < bytes.Length; i += 512)
                {
                    _link.Write(bytes.AsSpan(i, Math.Min(512, bytes.Length - i)));
                    sent(Math.Min(1.0, (i + 512.0) / bytes.Length));
                }
            }
            var end = DateTime.UtcNow + timeout;
            lock (_rxLock)
            {
                while (!done(_capture!.ToString()))
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                        throw new TimeoutException($"No reply from SCM to '{Short(command.Trim())}': '{Short(_capture.ToString())}'");
                    Monitor.Wait(_rxLock, left);
                }
                return _capture.ToString();
            }
        }
        finally
        {
            lock (_rxLock) _capture = null;
        }
    }

    private static string Visible(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\x1B", "<ESC>");

    /// <summary>For messages: one line, not a whole download.</summary>
    internal static string Short(string s) => Visible(s.Length <= 60 ? s : s[..60] + "...");

    private static bool EndsWithPrompt(string s) => s.EndsWith("\r\n*", StringComparison.Ordinal) || s == "*";

    /// <summary>A monitor command: waits for the prompt.</summary>
    /// <summary>
    /// A monitor command: the reply is complete when the echo of the command line is followed by
    /// the prompt (a late prompt from an earlier exchange must not count).
    /// </summary>
    private string Command(string command, double seconds = 2) =>
        Exchange(command + "\r", s =>
        {
            int echo = s.LastIndexOf(command + "\r\n", StringComparison.OrdinalIgnoreCase);
            return echo >= 0 && s[echo..].EndsWith("\r\n*", StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(seconds));

    private async Task<T> Op<T>(Func<T> action)
    {
        await _ops.WaitAsync();
        try { return await Task.Run(action); }
        finally { _ops.Release(); }
    }

    private Task Op(Action action) => Op(() => { action(); return 0; });

    private void SetState(TargetState state, StopReason reason)
    {
        State = state;
        if (state == TargetState.Stopped) LastStop = reason;
        StateChanged?.Invoke(state, reason);
    }

    // ---- connection and reset -----------------------------------------------------------------

    /// <summary>Checks that SCM answers (Enter gives a prompt) without resetting the board.</summary>
    public Task<bool> ProbeAsync() => Op(PromptAnswers);

    private bool PromptAnswers()
    {
        try
        {
            Exchange("\r", EndsWithPrompt, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public Task ResetAsync() => Op(() => ResetCore(forStart: false));

    private void ResetCore(bool forStart)
    {
        if (!_link.CanReset && !SoftReset)
        {
            // checked before anything is sent: a key must not reach a running program. G with an
            // address sets up a new user stack, so a start at the prompt needs no reset.
            if (forStart && !ProgramRunning && PromptAnswers())
            {
                Log?.Invoke($"Started without a reset: {_link.Description} has no reset line");
                return;
            }
            throw new InvalidOperationException($"{_link.Description} cannot reset the board: press the reset button (with the bridge on serial B also type CONSOLE 2 on serial A), connect the USB cable, or wire and test the bridge's reset (manual 7.3)");
        }
        _stopWaiter?.TrySetCanceled();
        _stopWaiter = null;
        Progress?.Invoke($"Resetting the {BoardName}", null);
        string reply;
        lock (_rxLock) _capture = new StringBuilder();
        try
        {
            double wait = 4;
            bool button = false;
            if (_link.SetReset(true))
            {
                Thread.Sleep(200);
                _link.SetReset(false);
            }
            else if (CaptureAnswers("\r", EndsWithPrompt, 1))
            {
                // no reset line (aZ80): SCM's RESET command restarts the monitor
                lock (_rxLock) _capture.Clear();
                _link.Write(Encoding.Latin1.GetBytes("RESET\r"));
            }
            else
            {
                // a program runs and SCM does not answer: only the reset button helps
                button = true;
                wait = ResetButtonSeconds;
                Log?.Invoke($"The {BoardName} does not answer - press its RESET button");
                ResetButtonNeeded?.Invoke();
            }
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(wait);
            lock (_rxLock)
            {
                while (!(_capture!.ToString().Contains("Small Computer Monitor", StringComparison.Ordinal) && EndsWithPrompt(_capture.ToString().TrimEnd(' '))))
                {
                    var left = end - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero)
                        throw new TimeoutException(button
                            ? $"No SCM banner within {wait:F0} s - press the RESET button of the {BoardName}, then try again"
                            : Cpu == CpuModel.Z180
                                ? "No SCM banner after reset - is jumper P3 removed (SCM) and the board powered?"
                                : $"No SCM banner after reset - is the {BoardName} powered?");
                    Monitor.Wait(_rxLock, left);
                }
                reply = _capture.ToString();
            }
        }
        finally
        {
            lock (_rxLock) _capture = null;
        }
        ConsoleOutput?.Invoke(Encoding.Latin1.GetBytes(reply));
        RestorePlanted(force: true);   // RAM survives the reset: put the program bytes back
        SetState(TargetState.Running, StopReason.Reset);
        LastStop = StopReason.Reset;
    }

    /// <summary>Raised when the IDE must ask for the reset button (no reset line, SCM busy).</summary>
    public event Action? ResetButtonNeeded;

    /// <summary>With the capture already open: sends <paramref name="text"/> and waits for <paramref name="done"/>.</summary>
    private bool CaptureAnswers(string text, Func<string, bool> done, double seconds)
    {
        _link.Write(Encoding.Latin1.GetBytes(text));
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        lock (_rxLock)
        {
            while (!done(_capture!.ToString()))
            {
                var left = end - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) return false;
                Monitor.Wait(_rxLock, left);
            }
            return true;
        }
    }

    // ---- memory -------------------------------------------------------------------------------

    private void WriteBytes(IEnumerable<KeyValuePair<ushort, byte>> bytes)
    {
        // contiguous runs -> records
        var segments = new List<IntelHex.Segment>();
        var run = new List<byte>();
        int start = -1, next = -1;
        foreach (var (a, b) in bytes.OrderBy(kv => kv.Key))
        {
            if (a != next && run.Count > 0)
            {
                segments.Add(new IntelHex.Segment(start, run.ToArray()));
                run.Clear();
            }
            if (run.Count == 0) start = a;
            run.Add(b);
            next = a + 1;
        }
        if (run.Count > 0) segments.Add(new IntelHex.Segment(start, run.ToArray()));
        if (segments.Count == 0) return;
        // SCM's loader ends a record after its checksum: a CR after the end record would be an empty
        // command line and produce a second prompt
        string hex = IntelHex.Write(segments, HexRecordSize).Replace("\r\n", "\r").TrimEnd('\r');
        int bytesTotal = segments.Sum(s => s.Data.Length);
        string reply = Exchange(hex, s => s.Contains("Ready", StringComparison.Ordinal) && EndsWithPrompt(s.TrimEnd()) || s.Contains("rror", StringComparison.Ordinal),
            TimeSpan.FromSeconds(2 + hex.Length * 10.0 / Baud * 2), share => Progress?.Invoke("Downloading", share));
        if (!reply.Contains("Ready", StringComparison.Ordinal))
            throw new InvalidOperationException($"SCM rejected the download: {Short(reply)}");
        _ = bytesTotal;
    }

    private byte[] ReadBytes(ushort address, int count)
    {
        // M shows 8 rows of 16 bytes and waits: Enter shows the next 8 rows, Esc ends
        var result = new byte[count];
        int got = 0;
        bool report = count > 512;
        ushort row = (ushort)(address & 0xFFF0);
        string send = $"M {row:X4}\r";
        static bool EightRows(string s) => MemoryLineRegex().Matches(s).Count >= 8 && s.EndsWith("\r\n", StringComparison.Ordinal);
        while (got < count)
        {
            string reply = Exchange(send, EightRows, TimeSpan.FromSeconds(2));
            send = "\r";
            var rows = MemoryLineRegex().Matches(reply);
            if (rows.Count == 0) throw new InvalidOperationException($"Unexpected memory dump: {Visible(reply)}");
            foreach (Match m in rows)
            {
                ushort a = ushort.Parse(m.Groups["addr"].Value, NumberStyles.HexNumber);
                var bytes = m.Groups["bytes"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < bytes.Length; i++)
                {
                    int offset = (ushort)(a + i - address);
                    if (offset < count) result[offset] = byte.Parse(bytes[i], NumberStyles.HexNumber);
                }
                row = (ushort)(a + 16);
            }
            got = (ushort)(row - address);
            if (report) Progress?.Invoke("Verifying", Math.Min(1.0, (double)got / count));
            if (row == 0) break;   // wrapped at FFFFh
        }
        Exchange("\x1B", EndsWithPrompt, TimeSpan.FromSeconds(2));
        return result;
    }

    // ---- program --------------------------------------------------------------------------------

    public Task LoadAsync(BuildResult build) => Op(() => LoadCore(build));

    private void LoadCore(BuildResult build)
    {
        if (State == TargetState.Running && _stopWaiter != null)
            throw new InvalidOperationException("A program is running - reset first");
        RestorePlanted(force: false);
        _image.Clear();
        foreach (var seg in build.Image)
            for (int i = 0; i < seg.Data.Length; i++) _image[(ushort)(seg.Address + i)] = seg.Data[i];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        WriteBytes(_image);
        Log?.Invoke($"Downloaded {_image.Count} bytes in {sw.Elapsed.TotalSeconds:F1} s");
        if (!VerifyDownload) return;
        foreach (var seg in build.Image)
        {
            byte[] back = ReadBytes((ushort)seg.Address, seg.Data.Length);
            for (int i = 0; i < back.Length; i++)
                if (back[i] != seg.Data[i])
                    throw new InvalidOperationException($"Verify failed at {seg.Address + i:X4}h: wrote {seg.Data[i]:X2}, read {back[i]:X2}");
        }
        Log?.Invoke($"Verified {_image.Count} bytes");
    }

    public async Task StartAsync(BuildResult build, bool stopAtEntry)
    {
        await Op(() => ResetCore(forStart: true));
        Progress?.Invoke("Downloading", 0);
        await LoadAsync(build);
        Map = build.Map;
        Progress?.Invoke("Starting", null);
        var temp = stopAtEntry ? new HashSet<ushort> { build.EntryPoint } : null;
        await RunControlled($"G {build.EntryPoint:X4}", temp, _ => true, stopAtEntry ? StopReason.Entry : StopReason.Breakpoint, stepFirst: false);
    }

    // ---- breakpoints ----------------------------------------------------------------------------

    public IReadOnlyCollection<ushort> Breakpoints
    {
        get { lock (_breakpoints) return _breakpoints.ToArray(); }
    }

    public void SetBreakpoint(ushort address, bool on)
    {
        lock (_breakpoints) { if (on) _breakpoints.Add(address); else _breakpoints.Remove(address); }
    }

    public void ClearBreakpoints()
    {
        lock (_breakpoints) _breakpoints.Clear();
    }

    private void Plant(IEnumerable<ushort> addresses)
    {
        var writes = new Dictionary<ushort, byte>();
        foreach (ushort a in addresses.Distinct())
        {
            if (a < 0x8000 || _planted.ContainsKey(a)) continue;   // ROM: not possible
            byte original = _image.TryGetValue(a, out byte b) ? b : ReadBytes(a, 1)[0];
            _planted[a] = original;
            writes[a] = Rst28;
        }
        WriteBytes(writes);
    }

    /// <summary>Puts the original bytes back (force: also after a reset, when the state is unknown).</summary>
    private void RestorePlanted(bool force)
    {
        if (_planted.Count == 0) return;
        try
        {
            WriteBytes(_planted);
        }
        catch (Exception) when (force) { }
        _planted.Clear();
    }

    // ---- run control ----------------------------------------------------------------------------

    /// <summary>
    /// Plants breakpoints (user + temporary), sends <paramref name="go"/> and waits for a stop.
    /// A stop whose state fails <paramref name="accept"/> is continued (used for step over, step out).
    /// </summary>
    private async Task<StopReason> RunControlled(string go, HashSet<ushort>? temporary, Func<CpuRegisters, bool> accept,
        StopReason temporaryReason, bool stepFirst)
    {
        _pauseRequested = false;
        while (true)
        {
            var plant = new HashSet<ushort>(Breakpoints);
            if (temporary != null) plant.UnionWith(temporary);

            TaskCompletionSource<string> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bool done = await Op(() =>
            {
                if (stepFirst && plant.Contains(_registers.PC))
                {
                    // move off the breakpoint we are stopped on before planting it
                    StepCore();
                    if (plant.Contains(_registers.PC) && accept(_registers)) return true;
                }
                Plant(plant.Where(a => !stepFirst || a != _registers.PC));
                lock (_rxLock)
                {
                    _tail.Clear();
                    _held.Clear();
                    _stopWaiter = waiter;
                    _echo = go + "\r\n";   // SCM echoes the command line
                }
                _link.Write(Encoding.Latin1.GetBytes(go + "\r"));
                return false;
            });
            if (done)
            {
                SetState(TargetState.Stopped, temporary?.Contains(_registers.PC) == true ? temporaryReason : StopReason.Breakpoint);
                return LastStop;
            }

            SetState(TargetState.Running, StopReason.None);
            string stopText;
            try
            {
                stopText = await waiter.Task;
            }
            catch (TaskCanceledException)
            {
                return StopReason.Reset;
            }
            if (stopText is "exit" or "restart")
            {
                bool trap = await Op(() =>
                {
                    RestorePlanted(force: true);
                    if (stopText == "exit" || Cpu != CpuModel.Z180) return false;
                    // ITC bit 7: the restart came from an undefined opcode
                    string itc = Command("I F4");
                    var m = Regex.Match(itc, @"\r\n([0-9A-F]{2})\r\n");
                    return m.Success && (byte.Parse(m.Groups[1].Value, NumberStyles.HexNumber) & 0x80) != 0;
                });
                var reason = trap ? StopReason.Trap : StopReason.Exited;
                Log?.Invoke(trap ? "TRAP: the Z180 fetched an undefined opcode and SCM restarted" :
                            stopText == "exit" ? "The program returned to SCM" : "SCM restarted");
                LastStop = reason;
                SetState(TargetState.Running, reason);
                return reason;
            }
            var regs = await Op(() =>
            {
                RestorePlanted(force: false);
                ReadRegistersCore();
                return _registers;
            });
            bool wasOurs = plant.Contains(regs.PC);
            if (!wasOurs)
            {
                // a RST 28 in the program itself (or SCM's own breakpoint)
                SetState(TargetState.Stopped, StopReason.Trap);
                return StopReason.Trap;
            }
            if (accept(regs) || (Breakpoints.Contains(regs.PC) && temporary?.Contains(regs.PC) != true) || _pauseRequested)
            {
                var reason = temporary?.Contains(regs.PC) == true ? temporaryReason : StopReason.Breakpoint;
                SetState(TargetState.Stopped, reason);
                return reason;
            }
            go = "G";
            stepFirst = true;
        }
    }

    public Task<StopReason> ContinueAsync() =>
        RunControlled("G", null, _ => true, StopReason.Breakpoint, stepFirst: true);

    /// <summary>The board cannot be interrupted; a pause request takes effect at the next stop.</summary>
    public void Pause() => _pauseRequested = true;

    public Task<StopReason> RunToAsync(ushort address) =>
        RunControlled("G", new HashSet<ushort> { address }, _ => true, StopReason.Breakpoint, stepFirst: true);

    public async Task<StopReason> StepInstructionAsync()
    {
        await Op(StepCore);
        SetState(TargetState.Stopped, StopReason.Step);
        return StopReason.Step;
    }

    public async Task<StopReason> StepOverInstructionAsync()
    {
        ushort pc = _registers.PC;
        byte[] code = ReadMemory(pc, 4);
        var ins = Disassembler.Decode(a => code[(ushort)(a - pc) & 3], pc);
        if (!ins.IsCall) return await StepInstructionAsync();
        // API calls (RST 30h, calls below 8000h) are stepped over by SCM itself
        if (ins.Target is ushort t && t < 0x8000) return await StepInstructionAsync();
        ushort next = (ushort)(ins.Address + ins.Length);
        ushort sp = _registers.SP;
        return await RunControlled("G", new HashSet<ushort> { next }, r => r.PC == next && r.SP >= sp, StopReason.Step, stepFirst: true);
    }

    public async Task<StopReason> StepOutAsync()
    {
        var map = Map;
        ushort sp = _registers.SP;
        if (map == null) return await StepInstructionAsync();
        var starts = map.Entries.Where(e => map.IsLineStart(e.Address)).Select(e => e.Address).ToHashSet();
        return await RunControlled("G", starts, r => r.SP > sp, StopReason.Step, stepFirst: true);
    }

    /// <summary>Line step: temporary breakpoints on every other line start of the program.</summary>
    public async Task<StopReason> StepLineAsync(SourceMap map, bool over)
    {
        var current = map.Locate(_registers.PC);
        ushort sp = _registers.SP;
        var starts = map.Entries
            .Where(e => map.IsLineStart(e.Address) && (current == null || e.Location != current))
            .Select(e => e.Address)
            .ToHashSet();
        return await RunControlled("G", starts, r => !over || r.SP >= sp, StopReason.Step, stepFirst: true);
    }

    /// <summary>
    /// One instruction with SCM's S command: S shows the registers at PC, Enter executes one
    /// instruction (SCM follows jumps and steps over calls into the monitor), Esc ends.
    /// </summary>
    private void StepCore()
    {
        if (_planted.ContainsKey(_registers.PC)) RestorePlanted(force: false);
        string first = Exchange("S\r", s => Line1Regex().IsMatch(s) && s.EndsWith("\r\n", StringComparison.Ordinal), TimeSpan.FromSeconds(2));
        string reply = Exchange("\r", s => Line1Regex().IsMatch(s) && s.EndsWith("\r\n", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Exchange("\x1B", EndsWithPrompt, TimeSpan.FromSeconds(2));
        _ = first;
        var m = Line1Regex().Matches(reply);
        ApplyLine1(m[^1]);
        ReadRegistersCore();
    }

    // ---- registers ------------------------------------------------------------------------------

    private void ReadRegistersCore()
    {
        string reply = Command("R");
        var m1 = Line1Regex().Match(reply);
        var m2 = Line2Regex().Match(reply);
        if (!m1.Success || !m2.Success) throw new InvalidOperationException($"Unexpected register display: {Visible(reply)}");
        ApplyLine1(m1);
        ushort H(string g) => ushort.Parse(m2.Groups[g].Value, NumberStyles.HexNumber);
        ushort ir = H("IR");
        _registers = _registers with
        {
            SP = H("SP"), AF_ = H("AF_"), BC_ = H("BC_"), DE_ = H("DE_"), HL_ = H("HL_"),
            I = (byte)(ir >> 8), R = (byte)ir,
        };
    }

    private void ApplyLine1(Match m)
    {
        ushort H(string g) => ushort.Parse(m.Groups[g].Value, NumberStyles.HexNumber);
        _registers = _registers with
        {
            PC = H("PC"), AF = H("AF"), BC = H("BC"), DE = H("DE"), HL = H("HL"), IX = H("IX"), IY = H("IY"),
        };
    }

    public CpuRegisters ReadRegisters() => _registers;

    public void WriteRegisters(CpuRegisters r)
    {
        var old = _registers;
        var changes = new List<(string Name, ushort Value)>();
        void Check(string name, ushort a, ushort b) { if (a != b) changes.Add((name, b)); }
        Check("PC", old.PC, r.PC); Check("SP", old.SP, r.SP); Check("AF", old.AF, r.AF); Check("BC", old.BC, r.BC);
        Check("DE", old.DE, r.DE); Check("HL", old.HL, r.HL); Check("IX", old.IX, r.IX); Check("IY", old.IY, r.IY);
        Check("AF'", old.AF_, r.AF_); Check("BC'", old.BC_, r.BC_); Check("DE'", old.DE_, r.DE_); Check("HL'", old.HL_, r.HL_);
        if (changes.Count == 0) return;
        _ops.Wait();
        try
        {
            foreach (var (name, value) in changes)
            {
                // SCM shows "HL: 8786  " and waits for the new value
                Exchange($"R {name}\r", s => s.Contains(':') && s.EndsWith("  ", StringComparison.Ordinal), TimeSpan.FromSeconds(2));
                Exchange($"{value:X4}\r", EndsWithPrompt, TimeSpan.FromSeconds(2));
            }
            ReadRegistersCore();
        }
        finally
        {
            _ops.Release();
        }
    }

    public byte[] ReadMemory(ushort address, int count)
    {
        if (State == TargetState.Running && _stopWaiter != null) return new byte[count];   // program runs: not readable
        _ops.Wait();
        try
        {
            var data = ReadBytes(address, count);
            // show the program, not our planted breakpoints
            for (int i = 0; i < count; i++)
                if (_planted.TryGetValue((ushort)(address + i), out byte original)) data[i] = original;
            return data;
        }
        finally
        {
            _ops.Release();
        }
    }

    public void WriteMemory(ushort address, ReadOnlySpan<byte> data)
    {
        var writes = new Dictionary<ushort, byte>();
        for (int i = 0; i < data.Length; i++) writes[(ushort)(address + i)] = data[i];
        _ops.Wait();
        try { WriteBytes(writes); }
        finally { _ops.Release(); }
    }

    public void SendConsole(ReadOnlySpan<byte> data)
    {
        lock (_rxLock)
            if (_capture != null) return;   // the debugger is talking to SCM
        _link.Write(data);
    }

    public void Dispose()
    {
        _link.Received -= OnReceived;
        _stopWaiter?.TrySetCanceled();
        _link.Dispose();
    }
}
