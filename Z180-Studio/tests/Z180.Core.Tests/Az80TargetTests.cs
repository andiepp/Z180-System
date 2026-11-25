using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Cpu;
using Z180.Core.Debugging;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>
/// The SCM board target against the aZ80 model with the board's ROM (SCM 1.0.0 R1): download,
/// entry stop, steps, breakpoints, C line steps, exit - and reset without a reset line.
/// </summary>
[Trait("Category", "Toolchain")]
public sealed class Az80TargetTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly SimulatorSession _session;
    private readonly Az80Board _board = new();
    private readonly ScmTarget _target;
    private readonly StringBuilder _console = new();

    public Az80TargetTests(ITestOutputHelper output)
    {
        _output = output;
        _board.LoadRom(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", Az80Tests.Rom)));
        _session = new SimulatorSession(_board) { RealTime = false, StopOnTrap = false };
        _target = new ScmTarget(new SimulatorLink(_session) { ResetLine = false }, "aZ80")
        {
            Baud = 57600, Cpu = CpuModel.Z80, SoftReset = true, BoardName = "aZ80", ResetButtonSeconds = 3,
        };
        _target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        _target.Log += s => _output.WriteLine("log: " + s);
    }

    public void Dispose()
    {
        _target.Dispose();
        _session.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    private static async Task<BuildResult> Build(string example)
    {
        string studio = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(studio, "Z180Studio.slnx"))) studio = Path.GetDirectoryName(studio)!;
        string src = Path.Combine(studio, "examples", example);
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "a-" + Guid.NewGuid().ToString("N")[..8]);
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
    public async Task Assembler_entry_steps_breakpoints_and_soft_reset()
    {
        await _session.ResetAsync();
        var build = await Build(Path.Combine("aZ80", "asm", "counter", "counter.z"));
        await _target.StartAsync(build, stopAtEntry: true);   // reset = SCM's RESET command
        Assert.Contains("Small Computer Monitor - RC2014", Console);
        Assert.Equal(StopReason.Entry, _target.LastStop);
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(new byte[] { 0xDB, 0x00 }, _target.ReadMemory(0x8000, 2));   // planted RST removed

        Assert.Equal(StopReason.Step, await Within(_target.StepInstructionAsync()));
        Assert.Equal(0x8002, _target.ReadRegisters().PC);
        for (int i = 0; i < 6; i++) await Within(_target.StepInstructionAsync());   // or, jr, ld, inc, ld, out
        Assert.Equal(1, _session.WithMachine(b => b.Leds));
        for (int i = 0; i < 2; i++) await Within(_target.StepInstructionAsync());   // ld de, ld c
        var r = _target.ReadRegisters();
        Assert.Equal(0x0A, (byte)r.BC);
        ushort atRst = r.PC;
        Assert.Equal(StopReason.Step, await Within(_target.StepOverInstructionAsync()));   // RST 30h
        Assert.Equal(atRst + 1, _target.ReadRegisters().PC);

        _target.SetBreakpoint(0x8000, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(2, _session.WithMachine(b => b.Leds));

        _target.WriteRegisters(_target.ReadRegisters() with { HL = 0x1234 });
        Assert.Equal(0x1234, _target.ReadRegisters().HL);

        // a running program that ignores the console cannot be reset without the button: the
        // target asks for it (the counter itself would end on the CR of the probe)
        _target.ClearBreakpoints();
        _target.WriteMemory(0x8100, [0x18, 0xFE]);   // JR $
        _target.WriteRegisters(_target.ReadRegisters() with { PC = 0x8100 });
        bool asked = false;
        _target.ResetButtonNeeded += () => { asked = true; _ = _session.ResetAsync(); };   // "the user presses RESET"
        var run = _target.ContinueAsync();
        for (int i = 0; i < 100 && !_target.ProgramRunning; i++) await Task.Delay(20);
        Assert.True(_target.ProgramRunning);
        await _target.ResetAsync();
        Assert.True(asked);
        Assert.False(_target.ProgramRunning);
        Assert.Equal(StopReason.Reset, await Within(run));
        _output.WriteLine(Console);
    }

    [Fact]
    public async Task C_program_line_steps_and_exit()
    {
        await _session.ResetAsync();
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

        Assert.Equal(StopReason.Exited, await Within(_target.ContinueAsync()));
        Assert.Contains("counter = 3\r\n*", Console);
        Assert.DoesNotContain("Trap", Console);
        _output.WriteLine(Console);
    }
}
