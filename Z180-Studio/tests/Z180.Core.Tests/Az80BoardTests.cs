using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Cpu;
using Z180.Core.Debugging;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>
/// The board target on the real aZ80 (COM33, 57600, SCM 1.0.0 R1, no reset line: SCM's RESET
/// command). Runs programs in the board's RAM: run only on purpose with --filter Category=Az80Board.
/// Set Z180_AZ80_PORT to use another port. SCM must be at its prompt (press RESET otherwise).
/// </summary>
[Trait("Category", "Az80Board")]
[Collection("Real board")]
public sealed class Az80BoardTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly ScmTarget _target;
    private readonly StringBuilder _console = new();

    public Az80BoardTests(ITestOutputHelper output)
    {
        _output = output;
        string port = Environment.GetEnvironmentVariable("Z180_AZ80_PORT") ?? "COM33";
        var p = SystemProfile.Az80;
        _target = new ScmTarget(new SerialPortLink(port, p.Baud, p.ResetLine), "aZ80")
        {
            Baud = p.Baud, Cpu = CpuModel.Z80, SoftReset = true, BoardName = p.ShortName, ResetButtonSeconds = 5,
        };
        _target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        _target.Log += s => _output.WriteLine("log: " + s);
    }

    public void Dispose()
    {
        _output.WriteLine("---- console ----\n" + Console);
        _target.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    private static async Task<BuildResult> Build(string example)
    {
        string studio = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(studio, "Z180Studio.slnx"))) studio = Path.GetDirectoryName(studio)!;
        string src = Path.Combine(studio, "examples", example);
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "b-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetFileName(src));
        File.Copy(src, file);
        var r = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file) { System = SystemKind.Az80 });
        Assert.True(r.Success, string.Join("\n", r.Messages));
        return r;
    }

    private static async Task<T> Within<T>(Task<T> task, int seconds = 30)
    {
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        Assert.True(done == task, "command did not finish");
        return await task;
    }

    [Fact]
    public async Task Soft_reset_download_and_verify()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _target.ResetAsync();
        _output.WriteLine($"reset {sw.Elapsed.TotalSeconds:F2} s");
        Assert.Contains("Small Computer Monitor - RC2014", Console);
        var build = await Build(Path.Combine("c", "hello", "hello.c"));
        sw.Restart();
        await _target.LoadAsync(build);   // throws if the read-back differs
        _output.WriteLine($"download + verify of {build.Size} bytes: {sw.Elapsed.TotalSeconds:F2} s");
    }

    /// <summary>26 KB: a download longer than one serial write, moves typed and clicked, perft and search speed.</summary>
    [Fact]
    public async Task Chess_plays_on_the_board()
    {
        var build = await Build(Path.Combine("c", "chess", "chess.c"));
        var display = new Graphics.GfxDisplay();
        var decoder = new Graphics.GfxDecoder();
        var text = new StringBuilder();
        decoder.Frame += f => display.Execute(f);
        _target.ConsoleOutput += b => { lock (text) text.Append(Encoding.Latin1.GetString(decoder.Feed(b))); };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ = _target.StartAsync(build, stopAtEntry: false);

        async Task<string> Wait(string end, double seconds)
        {
            var limit = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                string s;
                lock (text) s = text.ToString();
                if (s.EndsWith(end, StringComparison.Ordinal) && display.MouseRequested) { lock (text) text.Clear(); return s; }
                Assert.True(DateTime.UtcNow < limit, $"no '{end}': {s}");
                await Task.Delay(10);
            }
        }
        async Task<string> Send(string line, string end = "White> ", double seconds = 60)
        {
            display.TakeMouseRequest();
            sw.Restart();
            foreach (char c in line) { _target.SendConsole(new[] { (byte)c }); await Task.Delay(3); }
            return await Wait(end, seconds);
        }
        async Task Click(int x, int y)
        {
            Assert.True(display.TakeMouseRequest());
            foreach (byte b in Graphics.GfxProtocol.Click(x, y)) { _target.SendConsole(new[] { b }); await Task.Delay(5); }
        }

        await Wait("White> ", 120);
        _output.WriteLine($"download, verify, start and first picture: {sw.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(0x1905, display.GetPixel(234, 100));       // the panel colour contains the byte 05h
        Assert.Equal(0xFFFF, display.GetPixel(8 + 4 * 28 + 14, 3 + 6 * 28 + 23));    // pawn e2
        Assert.Contains("nodes 8902\r", await Send("perft 3\r"));
        _output.WriteLine($"perft 3: {sw.Elapsed.TotalSeconds:F1} s");
        Assert.Contains("Z80: ", await Send("e2e4\r"));
        await Click(8 + 6 * 28 + 14, 3 + 7 * 28 + 14);          // g1
        for (int i = 0; i < 300 && !display.MouseRequested; i++) await Task.Delay(10);
        await Click(8 + 5 * 28 + 14, 3 + 5 * 28 + 14);          // f3
        string reply = await Wait("White> ", 60);
        Assert.Contains("g1f3", reply);
        Assert.Contains("Z80: ", reply);
        await Send("fen r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - -\r");
        foreach (int level in new[] { 3, 4 })
        {
            await Send($"level {level}\r");
            reply = await Send("hint\r");
            _output.WriteLine($"level {level}: {sw.Elapsed.TotalSeconds:F1} s: {reply.Trim().Replace("\r\n", " ")}");
            Assert.Contains("hint: ", reply);
        }
        foreach (char c in "quit\r") { _target.SendConsole(new[] { (byte)c }); await Task.Delay(3); }
        for (int i = 0; i < 300 && _target.LastStop != StopReason.Exited; i++) await Task.Delay(10);
        Assert.Equal(StopReason.Exited, _target.LastStop);
    }

    [Fact]
    public async Task Lander_frames_arrive_intact()
    {
        Assert.Equal("", await GameTests.WatchLander(_target, await Build(Path.Combine("c", "lander", "lander.c")), 90, _output.WriteLine));
    }

    [Fact]
    public async Task Glider_is_played_by_the_bot()
    {
        double seconds = await GameTests.PlayGlider(_target, await Build(Path.Combine("c", "glider", "glider.c")), 40, _output.WriteLine);
        Assert.True(seconds > 15, $"{seconds:F1} s");
    }

    [Fact]
    public async Task Assembler_entry_steps_breakpoints_registers()
    {
        var build = await Build(Path.Combine("aZ80", "asm", "counter", "counter.z"));
        await _target.StartAsync(build, stopAtEntry: true);
        Assert.Equal(StopReason.Entry, _target.LastStop);
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(new byte[] { 0xDB, 0x00 }, _target.ReadMemory(0x8000, 2));

        Assert.Equal(StopReason.Step, await Within(_target.StepInstructionAsync()));
        Assert.Equal(0x8002, _target.ReadRegisters().PC);
        for (int i = 0; i < 8; i++) await Within(_target.StepInstructionAsync());   // or jr ld inc ld out ld ld
        var r = _target.ReadRegisters();
        Assert.Equal(0x0A, (byte)r.BC);
        Assert.Equal(50, r.DE);
        ushort atRst = r.PC;
        Assert.Equal(StopReason.Step, await Within(_target.StepOverInstructionAsync()));   // RST 30h runs in SCM
        Assert.Equal(atRst + 1, _target.ReadRegisters().PC);

        _target.SetBreakpoint(0x8000, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        ushort count = build.Map.Symbols["count"];
        Assert.Equal(2, _target.ReadMemory(count, 1)[0]);
        Assert.Equal(0xDB, _target.ReadMemory(0x8000, 1)[0]);   // planted RST not visible

        _target.WriteRegisters(_target.ReadRegisters() with { HL = 0x1234, BC = 0xBEEF });
        Assert.Equal(0x1234, _target.ReadRegisters().HL);
        Assert.Equal(0xBEEF, _target.ReadRegisters().BC);

        // stopped at a breakpoint: SCM answers, so the reset is SCM's RESET command
        _target.ClearBreakpoints();
        await _target.ResetAsync();
        Assert.False(_target.ProgramRunning);
        Assert.EndsWith("*", Console.TrimEnd());
    }

    [Fact]
    public async Task C_program_line_breakpoint_line_steps_memory_and_exit()
    {
        var build = await Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        ushort bp = build.Map.AddressesOf(file, 13)[0];
        _target.SetBreakpoint(bp, true);
        var start = _target.StartAsync(build, stopAtEntry: false);
        await Within(Task.WhenAny(start, Task.Delay(30000)).ContinueWith(_ => 0));
        for (int i = 0; i < 300 && _target.State != TargetState.Stopped; i++) await Task.Delay(50);
        Assert.Equal(TargetState.Stopped, _target.State);
        Assert.Equal(new SourceLocation(file, 13), build.Map.Locate(_target.ReadRegisters().PC));
        Assert.Contains("Hello from C on the aZ80 (Z80)", Console);
        _target.ClearBreakpoints();

        Assert.Equal(StopReason.Step, await Within(_target.StepLineAsync(build.Map, over: true)));
        Assert.Equal(14, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        Assert.Equal(StopReason.Step, await Within(_target.StepLineAsync(build.Map, over: true)));
        Assert.Equal(12, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        Assert.Contains("counter = 0", Console);

        ushort counter = build.Map.Symbols["counter"];
        Assert.Equal(StopReason.Breakpoint, await Within(_target.RunToAsync(build.Map.AddressesOf(file, 16)[0])));
        Assert.Equal(new byte[] { 3, 0 }, _target.ReadMemory(counter, 2));

        Assert.Equal(StopReason.Exited, await Within(_target.ContinueAsync()));
        Assert.Contains("counter = 3\r\n*", Console);
        Assert.DoesNotContain("Trap", Console);
    }
}
