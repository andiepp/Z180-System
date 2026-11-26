using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Z180.Core.Build;
using Z180.Core.Cpu;
using Z180.Core.Debugging;
using Z180.Core.Machine;
using Z180.Studio.Editor;

namespace Z180.Studio;

public sealed partial class MainViewModel
{
    private bool _realTime;
    private bool _instructionSteps;
    private TargetState _targetState = TargetState.Stopped;
    private string _stateText = "Stopped";
    private string _memoryAddressText = "8000";
    private string _boardTime = "";
    private string _pcLocation = "";
    private DispatcherTimer? _timer;
    private CpuRegisters? _previous;

    public IoViewModel Io { get; } = new();
    public ObservableCollection<RegisterItem> Registers { get; } = new();
    public ObservableCollection<RegisterItem> AltRegisters { get; } = new();
    public ObservableCollection<FlagItem> Flags { get; } = new();
    public ObservableCollection<MemoryRow> Memory { get; } = new();
    public ObservableCollection<DisasmLine> Disassembly { get; } = new();

    private string _disassemblyAddressText = "";

    /// <summary>Disassembly from this address or symbol; empty = around PC.</summary>
    public string DisassemblyAddressText
    {
        get => _disassemblyAddressText;
        set
        {
            if (!Set(ref _disassemblyAddressText, value?.Trim() ?? "")) return;
            if (_disassemblyAddressText.Length > 0 && !TryAddress(_disassemblyAddressText, out _))
                Status = $"Disassembly: '{_disassemblyAddressText}' is no address or symbol";
            else
                Guarded(RefreshDisassembly);
        }
    }

    /// <summary>A view refresh that may talk to the board: failures go to the status line.</summary>
    private void Guarded(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.IO.IOException)
        {
            Status = ex.Message;
        }
    }

    public bool RealTime
    {
        get => _realTime;
        set
        {
            if (!Set(ref _realTime, value)) return;
            if (Simulator != null) Simulator.RealTime = value;
        }
    }

    /// <summary>F10/F11 step machine instructions even where a source line is known.</summary>
    public bool InstructionSteps { get => _instructionSteps; set => Set(ref _instructionSteps, value); }

    public TargetState TargetState
    {
        get => _targetState;
        private set
        {
            if (!Set(ref _targetState, value)) return;
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(IsRunning));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsStopped => TargetState == TargetState.Stopped;

    /// <summary>A program started with G runs on the real board (SCM is busy executing it).</summary>
    public bool BoardProgramRunning => UseBoard && Target is ScmTarget { ProgramRunning: true };
    public bool IsRunning => TargetState == TargetState.Running;

    public string StateText { get => _stateText; private set => Set(ref _stateText, value); }
    public string BoardTime { get => _boardTime; private set => Set(ref _boardTime, value); }
    public string PcLocation { get => _pcLocation; private set => Set(ref _pcLocation, value); }

    public string MemoryAddressText
    {
        get => _memoryAddressText;
        set { if (Set(ref _memoryAddressText, value)) RefreshMemory(); }
    }

    // ---- commands -----------------------------------------------------------------------------

    public RelayCommand NewCCommand { get; private set; } = null!;
    public RelayCommand NewAsmCommand { get; private set; } = null!;
    public RelayCommand OpenCommand { get; private set; } = null!;
    public RelayCommand OpenRecentCommand { get; private set; } = null!;
    public RelayCommand SaveCommand { get; private set; } = null!;
    public RelayCommand SaveAsCommand { get; private set; } = null!;
    public RelayCommand SaveAllCommand { get; private set; } = null!;
    public RelayCommand CloseCommand { get; private set; } = null!;
    public RelayCommand BuildCommand { get; private set; } = null!;
    public RelayCommand StartCommand { get; private set; } = null!;
    public RelayCommand StartAtEntryCommand { get; private set; } = null!;
    public RelayCommand StartWithoutDebuggingCommand { get; private set; } = null!;
    public RelayCommand LoadCommand { get; private set; } = null!;
    public RelayCommand PauseCommand { get; private set; } = null!;
    public RelayCommand ResetCommand { get; private set; } = null!;
    public RelayCommand StepIntoCommand { get; private set; } = null!;
    public RelayCommand StepOverCommand { get; private set; } = null!;
    public RelayCommand StepOutCommand { get; private set; } = null!;
    public RelayCommand RunToCursorCommand { get; private set; } = null!;
    public RelayCommand ToggleBreakpointCommand { get; private set; } = null!;
    public RelayCommand ClearBreakpointsCommand { get; private set; } = null!;
    public RelayCommand ApplyRegistersCommand { get; private set; } = null!;
    public RelayCommand ToggleFlagCommand { get; private set; } = null!;
    public RelayCommand WriteMemoryRowCommand { get; private set; } = null!;
    public RelayCommand MemoryAtCommand { get; private set; } = null!;
    public RelayCommand DisassemblyAtCommand { get; private set; } = null!;
    public RelayCommand SetPioInputCommand { get; private set; } = null!;
    public RelayCommand PioStrobeCommand { get; private set; } = null!;
    public RelayCommand SetButtonsCommand { get; private set; } = null!;
    public RelayCommand GoToMessageCommand { get; private set; } = null!;

    private void CreateCommands()
    {
        bool Idle() => !Busy;
        bool CanStep() => !Busy && IsStopped;
        NewCCommand = new RelayCommand(() => NewFile(".c"));
        NewAsmCommand = new RelayCommand(() => NewFile(".z"));
        OpenCommand = new RelayCommand(OpenDialog);
        OpenRecentCommand = new RelayCommand(p => { if (p is string f && File.Exists(f)) Open(f); });
        SaveCommand = new RelayCommand(() => Save(ActiveDocument), () => ActiveDocument != null);
        SaveAsCommand = new RelayCommand(SaveAs, () => ActiveDocument != null);
        SaveAllCommand = new RelayCommand(() => { foreach (var d in Documents.Where(d => d.IsDirty)) d.Save(); });
        CloseCommand = new RelayCommand(p => Close(p as SourceDocument ?? ActiveDocument));
        BuildCommand = new RelayCommand(async () => await BuildAsync(), () => Idle() && ActiveDocument != null);
        StartCommand = new RelayCommand(async () => await Guard(StartOrContinueAsync), () => Idle() && (IsStopped || ActiveDocument != null));
        StartAtEntryCommand = new RelayCommand(async () => await Guard(() => StartProgramAsync(stopAtEntry: true)), () => Idle() && ActiveDocument != null);
        StartWithoutDebuggingCommand = new RelayCommand(async () => await Guard(() => StartProgramAsync(stopAtEntry: false, ignoreBreakpoints: true)), () => Idle() && ActiveDocument != null);
        LoadCommand = new RelayCommand(async () => await Guard(LoadProgramAsync), () => Idle() && ActiveDocument != null);
        // the SC126 has no NMI source: a running program on the board cannot be paused
        PauseCommand = new RelayCommand(PauseTarget, () => IsRunning && !UseBoard);
        ResetCommand = new RelayCommand(async () => await Guard(ResetAsync), Idle);
        // F11 while not stopped = start and stop at entry; not while a program runs on the board
        // (that would reset the board and restart the program)
        StepIntoCommand = new RelayCommand(async () => await Guard(() => StepAsync(over: false)),
            () => Idle() && (IsStopped || ActiveDocument != null) && !BoardProgramRunning);
        StepOverCommand = new RelayCommand(async () => await Guard(() => StepAsync(over: true)), CanStep);
        StepOutCommand = new RelayCommand(async () => await Guard(() => RunCommandAsync(Target.StepOutAsync())), CanStep);
        RunToCursorCommand = new RelayCommand(async () => await Guard(RunToCursorAsync), () => CanStep() && ActiveDocument != null);
        ToggleBreakpointCommand = new RelayCommand(() => ActiveDocument?.ToggleBreakpoint(ActiveDocument.CaretLine), () => ActiveDocument != null);
        ClearBreakpointsCommand = new RelayCommand(ClearAllBreakpoints);
        ApplyRegistersCommand = new RelayCommand(ApplyRegisters, () => IsStopped);
        ToggleFlagCommand = new RelayCommand(p => { if (p is FlagItem f) { f.On = !f.On; ApplyRegisters(); } }, _ => IsStopped);
        WriteMemoryRowCommand = new RelayCommand(p => { if (p is MemoryRow r) WriteMemoryRow(r); });
        MemoryAtCommand = new RelayCommand(p => { if (p is string s) MemoryAddressText = s; });
        DisassemblyAtCommand = new RelayCommand(p =>
        {
            string s = p as string ?? "";
            if (s.Trim() == DisassemblyAddressText) Guarded(RefreshDisassembly);   // Enter again: refresh
            else DisassemblyAddressText = s;
        });
        SetPioInputCommand = new RelayCommand(p => { if (p is PioPortView port) ApplyPioInputs(port); });
        PioStrobeCommand = new RelayCommand(p => { if (p is PioPortView port) Simulator.WithMachine(m => (m as Sc126Board)?.Pio.Strobe(port == Io.PioA ? 0 : 1)); });
        SetButtonsCommand = new RelayCommand(ApplyButtons);
        GoToMessageCommand = new RelayCommand(p => { if (p is BuildMessage m) GoTo(m); });
    }

    private void InitDebugViews()
    {
        foreach (string r in new[] { "PC", "SP", "AF", "BC", "DE", "HL", "IX", "IY" }) Registers.Add(new RegisterItem(r, 16));
        foreach (string r in new[] { "AF'", "BC'", "DE'", "HL'" }) AltRegisters.Add(new RegisterItem(r, 16));
        AltRegisters.Add(new RegisterItem("I", 8));
        AltRegisters.Add(new RegisterItem("R", 8));
        string names = "SZYHXPNC";
        for (int i = 0; i < 8; i++) Flags.Add(new FlagItem(names[i].ToString(), 0x80 >> i));
        for (int i = 0; i < 8; i++) Memory.Add(new MemoryRow { Address = 0 });

        _timer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    // ---- program control ----------------------------------------------------------------------

    private void PauseTarget() => Target.Pause();   // simulator only (the command is disabled on the board)

    private async Task StartOrContinueAsync()
    {
        if (IsStopped && Target.LastStop != StopReason.Reset)
            await RunCommandAsync(Target.ContinueAsync());
        else
            await StartProgramAsync(stopAtEntry: false);
    }

    private IDisposable? _startProgress;

    private async Task StartProgramAsync(bool stopAtEntry, bool ignoreBreakpoints = false)
    {
        var build = await EnsureBuiltAsync();
        if (build == null) return;
        Busy = true;
        // ends when the program runs: on a board the start returns only when the program stops
        using var progress = _startProgress = BeginProgress(UseBoard ? "Starting" : "Starting in the simulator");
        try
        {
            Status = $"Reset, load and G {build.EntryPoint:X4} ...";
            ShowPane?.Invoke("console");
            if (ignoreBreakpoints) Target.ClearBreakpoints(); else ApplyBreakpoints();
            var start = Target.StartAsync(build, stopAtEntry);
            Busy = false;
            await start;
            WriteLog($"Started {Path.GetFileName(_lastBuildMain)} at {build.EntryPoint:X4}h{(stopAtEntry ? ", stopped at entry" : "")}");
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task LoadProgramAsync()
    {
        var build = await EnsureBuiltAsync();
        if (build == null) return;
        using var progress = BeginProgress("Downloading");
        await Target.LoadAsync(build);
        SetConnection(true);
        Status =$"Loaded {build.Size} bytes at {build.EntryPoint:X4}h - start with G {build.EntryPoint:X4} in the console";
        WriteLog(Status);
    }

    private async Task ResetAsync()
    {
        Busy = true;
        using var progress = BeginProgress("Resetting");
        try
        {
            ClearExecutionLines();
            await Target.ResetAsync();
            Status = "Reset: SCM running";
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task StepAsync(bool over)
    {
        if (!IsStopped || Target.LastStop == StopReason.Reset)
        {
            // not stopped in a program: F11 starts it and stops at the first instruction
            if (!over) await StartProgramAsync(stopAtEntry: true);
            return;
        }
        var map = UsableMap();
        ushort pc = Target.ReadRegisters().PC;
        if (!InstructionSteps && map?.Locate(pc) != null)
            await RunCommandAsync(Target.StepLineAsync(map, over));
        else
            await RunCommandAsync(over ? Target.StepOverInstructionAsync() : Target.StepInstructionAsync());
    }

    private async Task RunToCursorAsync()
    {
        var doc = ActiveDocument;
        var map = UsableMap();
        if (doc == null || map == null) return;
        int line = doc.CaretLine;
        int? withCode = map.NextLineWithCode(doc.FilePath, line);
        var addresses = withCode == null ? Array.Empty<ushort>() : map.AddressesOf(doc.FilePath, withCode.Value);
        if (addresses.Count == 0)
        {
            Status = $"No code at {doc.FileName}:{line}";
            return;
        }
        await RunCommandAsync(Target.RunToAsync(addresses[0]));
    }

    private async Task RunCommandAsync(Task<StopReason> command)
    {
        StopReason reason = await command;
        if (reason == StopReason.Timeout) Status = "The step did not reach a new line within 10 s board time - stopped";
    }

    private SourceMap? UsableMap() => _lastBuild != null && !_buildStale ? _lastBuild.Map : null;

    // ---- breakpoints --------------------------------------------------------------------------

    private void OnBreakpointToggled(SourceDocument doc, int line, bool on)
    {
        // a program runs on the real board: SCM is busy executing it, so the IDE cannot plant a new
        // breakpoint (RST 28) now
        if (on && BoardProgramRunning)
        {
            // removing still works (a planted breakpoint that is no longer wanted is skipped);
            // adding would only take effect at the next start, so it is refused
            doc.SetBreakpoint(line, false);
            Status = "The program runs on the board: breakpoints can be added while it is stopped or before F5 (Shift+F5 resets the board)";
            WriteLog(Status);
            return;
        }
        var map = UsableMap();
        if (map == null) return;
        if (on)
        {
            int? withCode = map.NextLineWithCode(doc.FilePath, line);
            if (withCode == null)
            {
                Status = $"{doc.FileName}:{line} has no code";
                return;
            }
            if (withCode != line)
            {
                doc.SetBreakpoint(line, false);
                doc.SetBreakpoint(withCode.Value, true);
                Status = $"Breakpoint moved to line {withCode} (first line with code)";
            }
        }
        ApplyBreakpoints();
    }

    /// <summary>Breakpoint lines of all open documents -> target addresses (after a build).</summary>
    private void ApplyBreakpoints()
    {
        var map = UsableMap();
        Target.ClearBreakpoints();
        if (map == null) return;
        foreach (var doc in Documents)
        {
            bool inProgram = map.Files.Any(f => SourceMap.SameFile(f, doc.FilePath));
            foreach (int line in doc.BreakpointLines)
            {
                var addresses = map.AddressesOf(doc.FilePath, line);
                if (addresses.Count == 0 && inProgram && map.NextLineWithCode(doc.FilePath, line) is int next)
                {
                    // set before the build on a line without code (a brace, a comment): move it
                    doc.SetBreakpoint(line, false);
                    doc.SetBreakpoint(next, true);
                    WriteLog($"Breakpoint {doc.FileName}:{line} moved to line {next} (first line with code)");
                    addresses = map.AddressesOf(doc.FilePath, next);
                }
                foreach (ushort a in addresses) Target.SetBreakpoint(a, true);
            }
        }
        // only while a program is stopped: before F5 the board may not answer yet (F5 resets it first)
        if (IsStopped) RefreshDisassembly();
    }

    private void ClearAllBreakpoints()
    {
        foreach (var d in Documents) d.ClearBreakpoints();
        _settings.Breakpoints.Clear();
        Target.ClearBreakpoints();
        if (IsStopped) RefreshDisassembly();
    }

    // ---- state --------------------------------------------------------------------------------

    private void OnTargetStateChanged(TargetState state, StopReason reason)
    {
        // a stop immediately followed by the next run (e.g. load) is not shown
        if (state == TargetState.Stopped && Target.State == TargetState.Running) return;
        TargetState = Target.State;
        if (state == TargetState.Running && reason == StopReason.None) { _startProgress?.Dispose(); _startProgress = null; }
        // the program that waited for a click is gone
        if (reason is StopReason.Reset or StopReason.Exited or StopReason.Trap) Display.ClearMouse();
        // Running -> Running (reset, then G) changes BoardProgramRunning but not TargetState
        CommandManager.InvalidateRequerySuggested();
        if (TargetState == TargetState.Running)
        {
            StateText = "Running";
            PcLocation = "";
            if (reason == StopReason.Exited) Status = "The program returned to SCM";
            else if (reason == StopReason.Trap) Status = "TRAP: undefined opcode - SCM restarted";
            else if (!Busy) Status = "Running";
            ClearExecutionLines();
            return;
        }
        var regs = Target.ReadRegisters();
        StateText = reason switch
        {
            StopReason.Breakpoint => "Breakpoint",
            StopReason.Entry => "Program entry",
            StopReason.Step => "Stopped",
            StopReason.Pause => "Paused",
            StopReason.Trap => "TRAP",
            StopReason.Timeout => "Stopped",
            _ => "Stopped",
        };
        ShowStop(regs);
        if (reason == StopReason.Trap)
        {
            Status = "TRAP: the CPU fetched an undefined opcode (PC was stacked, restart at 0000h)";
            WriteLog(Status);
        }
        else if (reason != StopReason.Reset)
        {
            Status = $"{StateText} at {regs.PC:X4}h {PcLocation}";
        }
    }

    private void ShowStop(CpuRegisters regs)
    {
        ShowRegisters(regs, markChanges: true);
        RefreshMemory();
        RefreshDisassembly();
        var map = _lastBuild?.Map;
        var loc = map?.Locate(regs.PC);
        ClearExecutionLines();
        string sym = map?.SymbolFor(regs.PC) ?? "";
        PcLocation = loc != null ? $"{loc}  {sym}" : sym;
        if (loc != null && File.Exists(loc.File))
        {
            var doc = Open(loc.File);
            doc.ExecutionLine = loc.Line;
        }
        else
        {
            ShowPane?.Invoke("disassembly");
        }
    }

    private void ClearExecutionLines()
    {
        foreach (var d in Documents) d.ExecutionLine = null;
    }

    private void ShowRegisters(CpuRegisters r, bool markChanges)
    {
        int[] main = { r.PC, r.SP, r.AF, r.BC, r.DE, r.HL, r.IX, r.IY };
        for (int i = 0; i < main.Length; i++) Registers[i].Show(main[i], markChanges && _previous != null);
        int[] alt = { r.AF_, r.BC_, r.DE_, r.HL_, r.I, r.R };
        for (int i = 0; i < alt.Length; i++) AltRegisters[i].Show(alt[i], markChanges && _previous != null);
        foreach (var f in Flags) f.On = (r.F & f.Mask) != 0;
        _previous = r;
    }

    private void ApplyRegisters()
    {
        if (!IsStopped) return;
        var r = Target.ReadRegisters();
        int Get(ObservableCollection<RegisterItem> list, string name, int current) =>
            list.First(x => x.Name == name).TryParse(out int v) ? v : current;
        byte flags = (byte)Flags.Where(f => f.On).Aggregate(0, (acc, f) => acc | f.Mask);
        int af = Get(Registers, "AF", r.AF);
        if ((byte)af != r.F) flags = (byte)af;   // F typed in the AF box wins over the flag chips
        var updated = r with
        {
            PC = (ushort)Get(Registers, "PC", r.PC),
            SP = (ushort)Get(Registers, "SP", r.SP),
            AF = (ushort)((af & 0xFF00) | flags),
            BC = (ushort)Get(Registers, "BC", r.BC),
            DE = (ushort)Get(Registers, "DE", r.DE),
            HL = (ushort)Get(Registers, "HL", r.HL),
            IX = (ushort)Get(Registers, "IX", r.IX),
            IY = (ushort)Get(Registers, "IY", r.IY),
            AF_ = (ushort)Get(AltRegisters, "AF'", r.AF_),
            BC_ = (ushort)Get(AltRegisters, "BC'", r.BC_),
            DE_ = (ushort)Get(AltRegisters, "DE'", r.DE_),
            HL_ = (ushort)Get(AltRegisters, "HL'", r.HL_),
            I = (byte)Get(AltRegisters, "I", r.I),
            R = (byte)Get(AltRegisters, "R", r.R),
        };
        Target.WriteRegisters(updated);
        ShowStop(updated);
    }

    // ---- memory -------------------------------------------------------------------------------

    private bool TryAddress(string text, out ushort address)
    {
        text = text.Trim();
        if (_lastBuild?.Map.Symbols.TryGetValue(text, out address) == true) return true;
        bool ok = int.TryParse(text.TrimEnd('h', 'H'), NumberStyles.HexNumber, null, out int a) && a is >= 0 and <= 0xFFFF;
        address = (ushort)a;
        return ok;
    }

    public void RefreshMemory()
    {
        if (!TryAddress(MemoryAddressText, out ushort start)) return;
        start &= 0xFFF0;
        byte[] data = Target.ReadMemory(start, Memory.Count * 16);
        for (int i = 0; i < Memory.Count; i++)
        {
            var row = new MemoryRow { Address = (ushort)(start + i * 16) };
            row.Show(data.AsSpan(i * 16, 16).ToArray());
            Memory[i] = row;
        }
    }

    private void WriteMemoryRow(MemoryRow row)
    {
        var bytes = row.Parse();
        if (bytes == null)
        {
            Status = "Memory: enter hex bytes separated by spaces";
            RefreshMemory();
            return;
        }
        Target.WriteMemory(row.Address, bytes);
        Status = $"Wrote {bytes.Length} bytes at {row.Address:X4}h";
        RefreshMemory();
        RefreshDisassembly();
    }

    // ---- disassembly --------------------------------------------------------------------------

    public void RefreshDisassembly()
    {
        var regs = Target.ReadRegisters();
        var map = _lastBuild?.Map;
        ushort pc = regs.PC;
        // start some instructions before PC: at the nearest symbol within 32 bytes, else at a line start within 12
        ushort start = pc;
        if (DisassemblyAddressText.Length > 0 && TryAddress(DisassemblyAddressText, out ushort chosen))
            start = chosen;
        else if (map != null)
        {
            var symbols = map.Symbols.Where(kv => !SourceMap.IsCompilerLabel(kv.Key)).Select(kv => kv.Value).ToHashSet();
            int? symbolStart = null, lineStart = null;
            for (int back = 0; back <= 32; back++)
            {
                ushort a = (ushort)(pc - back);
                if (symbolStart == null && symbols.Contains(a)) symbolStart = a;
                if (back > 0 && back <= 24 && map.IsLineStart(a)) lineStart = a;
            }
            start = (ushort)(symbolStart ?? lineStart ?? pc);
        }
        var bps = Target.Breakpoints.ToHashSet();
        var lines = new List<DisasmLine>();
        byte[] window = Target.ReadMemory(start, 256);
        byte Read(ushort a) => (ushort)(a - start) < window.Length ? window[(ushort)(a - start)] : (byte)0;
        string? Symbol(ushort a) => map?.Symbols.Where(kv => kv.Value == a).OrderBy(kv => SourceMap.IsCompilerLabel(kv.Key)).Select(kv => kv.Key).FirstOrDefault();
        ushort addr = start;
        for (int i = 0; i < 48 && (ushort)(addr - start) < 240; i++)
        {
            int data = map?.DataLengthAt(addr) ?? 0;
            if (data > 0)
            {
                // DB/DW/strings/variables: up to 8 bytes per line, a new line at each label
                int n = Math.Min(data, 8);
                for (int k = 1; k < n; k++)
                    if (Symbol((ushort)(addr + k)) != null) { n = k; break; }
                var dataBytes = Enumerable.Range(0, n).Select(k => Read((ushort)(addr + k))).ToArray();
                var dataLoc = map!.Locate(addr);
                bool firstOfLine = dataLoc != null && (addr == 0 || map.Locate((ushort)(addr - 1)) != dataLoc);
                lines.Add(new DisasmLine(addr, Symbol(addr) ?? "", string.Join(" ", dataBytes.Select(b => b.ToString("X2"))),
                    Disassembler.FormatData(dataBytes), firstOfLine ? dataLoc!.ToString() : "", addr == pc, bps.Contains(addr)));
                addr = (ushort)(addr + n);
                continue;
            }
            var ins = Disassembler.Decode(Read, addr, Symbol);
            string bytes = string.Join(" ", Enumerable.Range(0, ins.Length).Select(k => Read((ushort)(addr + k)).ToString("X2")));
            string label = Symbol(addr) ?? "";
            var loc = map?.Locate(addr);
            string src = loc != null && map!.IsLineStart(addr) ? loc.ToString() : "";
            lines.Add(new DisasmLine(addr, label, bytes, ins.Text, src, addr == pc, bps.Contains(addr)));
            addr = (ushort)(addr + ins.Length);
        }
        Disassembly.Clear();
        foreach (var l in lines) Disassembly.Add(l);
    }

    // ---- I/O ----------------------------------------------------------------------------------

    private void ApplyPioInputs(PioPortView port)
    {
        byte levels = port.InputLevels;
        int index = port == Io.PioA ? 0 : 1;
        Simulator.WithMachine(m => (m as Sc126Board)?.Pio.SetInputs(index, levels));
    }

    /// <summary>20 Hz: I/O card, board time, and registers while running.</summary>
    private void Poll()
    {
        double seconds = 0;
        Io.LedsKnown = !UseBoard;
        Simulator.WithMachine(m =>
        {
            Io.Show(m);
            seconds = m.Seconds;
        });
        BoardTime = $"{seconds:F2} s";
        PollDisplay();
        if (IsRunning) ShowRegisters(Target.ReadRegisters(), markChanges: false);
    }
}
