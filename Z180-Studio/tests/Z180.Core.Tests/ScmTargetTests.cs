using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Debugging;

namespace Z180.Core.Tests;

/// <summary>
/// The board target (SCM protocol) against the simulator's SCM - the same ROM as on the board,
/// so the protocol is tested without hardware. The real board is checked in ScmTargetBoardTests.
/// </summary>
[Trait("Category", "Toolchain")]
public sealed class ScmTargetTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly SimulatorSession _session;
    private readonly ScmTarget _target;
    private readonly StringBuilder _console = new();

    public ScmTargetTests(ITestOutputHelper output)
    {
        _output = output;
        string rom = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", ScmBootTests.ScmRom));
        _session = new SimulatorSession(rom) { RealTime = false, StopOnTrap = false };   // behaves like the board
        _target = new ScmTarget(new SimulatorLink(_session));
        _target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        _target.Log += s => _output.WriteLine("log: " + s);
    }

    public void Dispose()
    {
        _target.Dispose();
        _session.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    [Fact]
    public void Messages_do_not_contain_a_whole_download()
    {
        Assert.Equal("M 8000\\r", ScmTarget.Short("M 8000\r"));
        Assert.True(ScmTarget.Short(new string('A', 70000)).Length < 70);
        Assert.DoesNotContain('\n', ScmTarget.Short(":10\r\n:10"));
    }

    internal static async Task<BuildResult> Build(string example, Machine.SystemKind system = Machine.SystemKind.Sc126)
    {
        string studio = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(studio, "Z180Studio.slnx"))) studio = Path.GetDirectoryName(studio)!;
        string src = Path.Combine(studio, "examples", example);
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "t-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetFileName(src));
        File.Copy(src, file);
        var r = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file) { System = system });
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
    public async Task Assembler_program_entry_steps_breakpoints_registers()
    {
        await _session.ResetAsync();
        var build = await Build(Path.Combine("asm", "counter", "counter.z"));
        await _target.StartAsync(build, stopAtEntry: true);
        Assert.Equal(StopReason.Entry, _target.LastStop);
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(new byte[] { 0x3A, 0x1B }, _target.ReadMemory(0x8000, 2));   // planted RST removed

        Assert.Equal(StopReason.Step, await Within(_target.StepInstructionAsync()));
        Assert.Equal(0x8003, _target.ReadRegisters().PC);
        for (int i = 0; i < 5; i++) await Within(_target.StepInstructionAsync());
        var r = _target.ReadRegisters();
        Assert.Equal(0x0A, (byte)r.BC);
        Assert.Equal(1, _session.WithMachine(b => b.Leds));
        ushort atRst = r.PC;
        Assert.Equal(StopReason.Step, await Within(_target.StepOverInstructionAsync()));   // RST 30h: SCM steps over
        Assert.Equal(atRst + 1, _target.ReadRegisters().PC);

        _target.SetBreakpoint(0x8000, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(0x8000, _target.ReadRegisters().PC);
        Assert.Equal(StopReason.Breakpoint, await Within(_target.ContinueAsync()));
        Assert.Equal(2, _session.WithMachine(b => b.Leds));
        Assert.Equal(0x3A, _target.ReadMemory(0x8000, 1)[0]);

        _target.WriteRegisters(_target.ReadRegisters() with { HL = 0x1234, BC = 0xBEEF });
        Assert.Equal(0x1234, _target.ReadRegisters().HL);
        Assert.Equal(0xBEEF, _target.ReadRegisters().BC);

        // ProgramRunning: false while stopped, true while the program runs (the IDE then refuses new
        // breakpoints), false again after a reset
        Assert.False(_target.ProgramRunning);
        _target.ClearBreakpoints();
        var run = _target.ContinueAsync();
        for (int i = 0; i < 100 && !_target.ProgramRunning; i++) await Task.Delay(20);
        Assert.True(_target.ProgramRunning);
        await _target.ResetAsync();
        Assert.False(_target.ProgramRunning);
        Assert.Equal(StopReason.Reset, await Within(run));
        _output.WriteLine(Console);
    }

    [Fact]
    public async Task C_program_line_breakpoint_line_steps_memory_and_exit()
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
        Assert.Contains("Hello from C on the Z180", Console);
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
        Assert.Contains("Hello from C on the Z180\r\ncounter = 0\r\ncounter = 1\r\ncounter = 3\r\n*", Console);
        Assert.DoesNotContain("Trap", Console);
        Assert.Equal(TargetState.Running, _target.State);
        _output.WriteLine(Console);
    }

    [Fact]
    public async Task Undefined_opcode_is_reported_as_trap()
    {
        await _session.ResetAsync();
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
