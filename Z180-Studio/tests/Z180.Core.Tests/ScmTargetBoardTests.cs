using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Debugging;

namespace Z180.Core.Tests;

/// <summary>
/// The board target on the real SC126 (COM30, SCM S6 1.3.1, DTR = reset). Resets the board and runs
/// programs in its RAM: run only on purpose with --filter Category=Board.
/// Set Z180_BOARD_PORT to use another port.
/// </summary>
[Trait("Category", "Board")]
[Collection("Real board")]
public sealed class ScmTargetBoardTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly ScmTarget _target;
    private readonly StringBuilder _console = new();

    public ScmTargetBoardTests(ITestOutputHelper output)
    {
        _output = output;
        string port = Environment.GetEnvironmentVariable("Z180_BOARD_PORT") ?? "COM30";
        _target = new ScmTarget(new SerialPortLink(port));
        _target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        _target.Log += s => _output.WriteLine("log: " + s);
    }

    public void Dispose()
    {
        _output.WriteLine("---- console ----\n" + Console);
        _target.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    private static async Task<T> Within<T>(Task<T> task, int seconds = 30)
    {
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        Assert.True(done == task, "command did not finish");
        return await task;
    }

    [Fact]
    public async Task Reset_download_and_verify()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _target.ResetAsync();
        _output.WriteLine($"reset {sw.Elapsed.TotalSeconds:F2} s");
        Assert.Contains("Small Computer Monitor - SC126", Console);
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        sw.Restart();
        await _target.LoadAsync(build);   // throws if the read-back differs
        _output.WriteLine($"download + verify of {build.Size} bytes: {sw.Elapsed.TotalSeconds:F2} s");
    }

    [Fact]
    public async Task Assembler_program_entry_steps_breakpoints_registers()
    {
        var build = await ScmTargetTests.Build(Path.Combine("asm", "counter", "counter.z"));
        await _target.StartAsync(build, stopAtEntry: true);
        Assert.Equal(StopReason.Entry, _target.LastStop);
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(new byte[] { 0x3A, 0x1B }, _target.ReadMemory(0x8000, 2));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(StopReason.Step, await Within(_target.StepInstructionAsync()));
        _output.WriteLine($"one step {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0x8003, _target.ReadRegisters().PC);
        for (int i = 0; i < 5; i++) await Within(_target.StepInstructionAsync());
        var r = _target.ReadRegisters();
        Assert.Equal(0x0A, (byte)r.BC);
        Assert.Equal(0x0064, r.DE);
        ushort atRst = r.PC;
        Assert.Equal(StopReason.Step, await Within(_target.StepOverInstructionAsync()));
        Assert.Equal(atRst + 1, _target.ReadRegisters().PC);

        _target.SetBreakpoint(0x8000, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(1, _target.ReadMemory(0x801B, 1)[0]);   // count
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(2, _target.ReadMemory(0x801B, 1)[0]);
        Assert.Equal(0x3A, _target.ReadMemory(0x8000, 1)[0]);

        _target.WriteRegisters(_target.ReadRegisters() with { HL = 0x1234, BC = 0xBEEF });
        Assert.Equal(0x1234, _target.ReadRegisters().HL);
        Assert.Equal(0xBEEF, _target.ReadRegisters().BC);
        await _target.ResetAsync();
    }

    [Fact]
    public async Task C_program_line_breakpoint_line_steps_memory_and_exit()
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        _target.SetBreakpoint(build.Map.AddressesOf(file, 13)[0], true);
        _ = _target.StartAsync(build, stopAtEntry: false);
        for (int i = 0; i < 400 && _target.State != TargetState.Stopped; i++) await Task.Delay(50);
        Assert.Equal(TargetState.Stopped, _target.State);
        Assert.Equal(new SourceLocation(file, 13), build.Map.Locate(_target.ReadRegisters().PC));
        Assert.Contains("Hello from C on the Z180", Console);
        _target.ClearBreakpoints();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(StopReason.Step, await Within(_target.StepLineAsync(build.Map, over: true)));
        _output.WriteLine($"line step {sw.ElapsedMilliseconds} ms");
        Assert.Equal(14, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        sw.Restart();
        Assert.Equal(StopReason.Step, await Within(_target.StepLineAsync(build.Map, over: true)));
        _output.WriteLine($"line step over printf {sw.ElapsedMilliseconds} ms");
        Assert.Equal(12, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        Assert.Contains("counter = 0", Console);

        ushort counter = build.Map.Symbols["counter"];
        Assert.Equal(StopReason.Breakpoint, await Within(_target.RunToAsync(build.Map.AddressesOf(file, 16)[0])));
        Assert.Equal(new byte[] { 3, 0 }, _target.ReadMemory(counter, 2));
        Assert.Equal(StopReason.Exited, await Within(_target.ContinueAsync()));
        Assert.Contains("Hello from C on the Z180\r\ncounter = 0\r\ncounter = 1\r\ncounter = 3\r\n*", Console);
        Assert.DoesNotContain("Trap", Console);
    }

    /// <summary>
    /// The same instruction steps on the board and in the simulator (through the same SCM protocol):
    /// every register after every step must agree. Covers the C library (printf) code.
    /// </summary>
    [Fact]
    public async Task Board_and_simulator_traces_agree()
    {
        const int steps = 150;
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string rom = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", ScmBootTests.ScmRom));
        using var session = new SimulatorSession(rom) { RealTime = false, StopOnTrap = false };
        using var sim = new ScmTarget(new SimulatorLink(session), "simulator");
        await session.ResetAsync();

        await _target.StartAsync(build, stopAtEntry: true);
        await sim.StartAsync(build, stopAtEntry: true);
        int flagDiffs = 0;
        var lines = new List<string>();
        for (int i = 0; i < steps; i++)
        {
            var b = _target.ReadRegisters();
            var s = sim.ReadRegisters();
            string bt = $"PC {b.PC:X4} AF {b.AF:X4} BC {b.BC:X4} DE {b.DE:X4} HL {b.HL:X4} IX {b.IX:X4} IY {b.IY:X4} SP {b.SP:X4}";
            string st = $"PC {s.PC:X4} AF {s.AF:X4} BC {s.BC:X4} DE {s.DE:X4} HL {s.HL:X4} IX {s.IX:X4} IY {s.IY:X4} SP {s.SP:X4}";
            if (bt != st)
            {
                // F bits 5 and 3 (undocumented) are reported separately
                var bm = b with { AF = (ushort)(b.AF & 0xFFD7), R = 0 };
                var sm = s with { AF = (ushort)(s.AF & 0xFFD7), R = 0 };
                if ((b.AF & 0xFFD7) == (s.AF & 0xFFD7) && bt.Replace($"AF {b.AF:X4}", "") == st.Replace($"AF {s.AF:X4}", ""))
                {
                    flagDiffs++;
                    lines.Add($"{i,3} undocumented flags: board F={b.F:X2} sim F={s.F:X2} at {b.PC:X4}");
                }
                else
                {
                    _output.WriteLine(string.Join("\n", lines));
                    Assert.Fail($"step {i}: board {bt}\n         sim   {st}");
                }
            }
            await _target.StepInstructionAsync();
            await sim.StepInstructionAsync();
        }
        _output.WriteLine(string.Join("\n", lines));
        _output.WriteLine($"{steps} steps compared, {flagDiffs} differences in the undocumented flag bits only");
        Assert.Equal(0, flagDiffs);   // the Z180 model keeps F bits 5/3 as the chip does
        await _target.ResetAsync();
    }

    /// <summary>Do F bits 5 and 3 exist on the Z8S180? POP AF with FFh, then an ADD that sets them on a Z80.</summary>
    [Fact]
    public async Task Undocumented_flag_bits_on_the_z8s180()
    {
        var build = new BuildResult
        {
            Success = true,
            Image = new[] { new IntelHex.Segment(0x8000, new byte[]
            {
                0x01, 0xFF, 0x00,   // LD BC,00FFh
                0xC5,               // PUSH BC
                0xF1,               // POP AF        F = FFh written
                0xF5,               // PUSH AF
                0xE1,               // POP HL        L = F as stored
                0x3E, 0x28,         // LD A,28h
                0xC6, 0x00,         // ADD A,0       Z80: F = 28h (Y and X from the result)
                0xF5, 0xD1,         // PUSH AF ; POP DE   E = F
                0x00,
            }) },
            EntryPoint = 0x8000,
        };
        await _target.StartAsync(build, stopAtEntry: true);
        for (int i = 0; i < 9; i++) await _target.StepInstructionAsync();
        var r = _target.ReadRegisters();
        _output.WriteLine($"after POP AF with FFh: F read back {(byte)r.HL:X2}; after ADD A,0 with A=28h: F = {(byte)r.DE:X2}");

        // F = 00h, then ADD A,0 with A = 28h: computed -> 28h, unchanged -> 00h;
        // F = FFh, then XOR A (result 0): computed -> 44h, unchanged -> 6Ch
        var build2 = new BuildResult
        {
            Success = true,
            Image = new[] { new IntelHex.Segment(0x8000, new byte[]
            {
                0x01, 0x00, 0x00, 0xC5, 0xF1,   // AF = 0000h
                0x3E, 0x28, 0xC6, 0x00,         // LD A,28h ; ADD A,0
                0xF5, 0xE1,                     // L = F
                0x01, 0xFF, 0x00, 0xC5, 0xF1,   // AF = 00FFh
                0xAF,                           // XOR A
                0xF5, 0xD1,                     // E = F
                0x00,
            }) },
            EntryPoint = 0x8000,
        };
        await _target.StartAsync(build2, stopAtEntry: true);
        for (int i = 0; i < 14; i++) await _target.StepInstructionAsync();
        r = _target.ReadRegisters();
        _output.WriteLine($"F=00h then ADD A,0 (A=28h): F = {(byte)r.HL:X2} (computed 28, unchanged 00); F=FFh then XOR A: F = {(byte)r.DE:X2} (computed 44, unchanged 6C)");
        await _target.ResetAsync();
    }

    /// <summary>The graphics example on the board: the picture from its console equals the simulator's.</summary>
    [Fact]
    public async Task Graphics_from_the_board_equal_the_simulator()
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", "graphics", "graphics.c"));
        var (simDisplay, _) = GraphicsTests.RunOnSimulator(build);

        var display = new Graphics.GfxDisplay();
        var decoder = new Graphics.GfxDecoder();
        decoder.Frame += f => display.Execute(f);
        var text = new StringBuilder();
        _target.ConsoleOutput += b => { lock (decoder) text.Append(Encoding.Latin1.GetString(decoder.Feed(b))); };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _target.StartAsync(build, stopAtEntry: false);
        _output.WriteLine($"ran in {sw.Elapsed.TotalSeconds:F1} s: {display.FramesExecuted} frames (simulator {simDisplay.FramesExecuted})");
        Assert.Equal(StopReason.Exited, _target.LastStop);
        Assert.Contains("Drawing on the display...\r\nDone.", text.ToString());
        Assert.Equal(simDisplay.FramesExecuted, display.FramesExecuted);
        int diffs = 0;
        for (int i = 0; i < display.Pixels.Length; i++) if (display.Pixels[i] != simDisplay.Pixels[i]) diffs++;
        GraphicsTests.SaveScreenshot(display, "graphics-board.ppm");
        Assert.Equal(0, diffs);
    }

    [Fact]
    public async Task Undefined_opcode_is_reported_as_trap()
    {
        var build = new BuildResult
        {
            Success = true,
            Image = new[] { new IntelHex.Segment(0x8000, new byte[] { 0x00, 0xED, 0x54 }) },
            EntryPoint = 0x8000,
        };
        await _target.StartAsync(build, stopAtEntry: true);
        Assert.Equal(StopReason.Trap, await Within(_target.ContinueAsync()));
    }
}
