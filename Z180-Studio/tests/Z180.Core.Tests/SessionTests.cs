using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Debugging;

namespace Z180.Core.Tests;

/// <summary>Simulator debug session with real builds (zmac / z88dk), unthrottled.</summary>
[Trait("Category", "Toolchain")]
public sealed class SessionTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly SimulatorSession _session;
    private readonly StringBuilder _console = new();

    public SessionTests(ITestOutputHelper output)
    {
        _output = output;
        string rom = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", ScmBootTests.ScmRom));
        _session = new SimulatorSession(rom) { RealTime = false };
        _session.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
    }

    public void Dispose() => _session.Dispose();

    private string Console { get { lock (_console) return _console.ToString(); } }

    private static async Task<BuildResult> Build(string example)
    {
        string studio = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(studio, "Z180Studio.slnx"))) studio = Path.GetDirectoryName(studio)!;
        string src = Path.Combine(studio, "examples", example);
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "s-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Path.GetFileName(src));
        File.Copy(src, file);
        var r = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file));
        Assert.True(r.Success, string.Join("\n", r.Messages));
        return r;
    }

    private static async Task<T> Within<T>(Task<T> task, int seconds = 20)
    {
        var done = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds)));
        Assert.True(done == task, "debug command did not finish");
        return await task;
    }

    [Fact]
    public async Task Reset_boots_scm_and_the_console_answers()
    {
        await _session.ResetAsync();
        Assert.Contains("Small Computer Monitor - SC126", Console);
        Assert.Equal(TargetState.Running, await WaitRunning());
        _session.SendConsole("help\r"u8);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!Console.Contains("Monitor 1.3.1") && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);
        Assert.Contains("Monitor 1.3.1", Console);
    }

    private async Task<TargetState> WaitRunning()
    {
        for (int i = 0; i < 100 && _session.State != TargetState.Running; i++) await Task.Delay(10);
        return _session.State;
    }

    [Fact]
    public async Task Assembler_program_stops_at_entry_steps_and_steps_over_api_calls()
    {
        var build = await Build(Path.Combine("asm", "counter", "counter.z"));
        await _session.StartAsync(build, stopAtEntry: true);
        Assert.Equal(StopReason.Entry, _session.LastStop);
        Assert.Equal(0x8000, _session.ReadRegisters().PC);

        Assert.Equal(StopReason.Step, await Within(_session.StepInstructionAsync()));   // LD A,(count)
        Assert.Equal(0x8003, _session.ReadRegisters().PC);
        for (int i = 0; i < 5; i++) await Within(_session.StepInstructionAsync());       // INC, LD, OUT, LD DE, LD C
        var regs = _session.ReadRegisters();
        Assert.Equal(0x0A, (byte)regs.BC);
        Assert.Equal(1, _session.WithMachine(b => b.Leds));
        ushort atRst = regs.PC;
        Assert.Equal(StopReason.Step, await Within(_session.StepOverInstructionAsync())); // RST 30h: delay 100 ms
        Assert.Equal(atRst + 1, _session.ReadRegisters().PC);
        _output.WriteLine($"stepped over RST 30h at {atRst:X4}");

        // breakpoint on the loop start: next round
        _session.SetBreakpoint(0x8000, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_session.ContinueAsync()));
        Assert.Equal(0x8000, _session.ReadRegisters().PC);
        Assert.Equal(StopReason.Breakpoint, await Within(_session.ContinueAsync()));
        Assert.Equal(2, _session.WithMachine(b => b.Leds));
        _session.ClearBreakpoints();

        // registers can be changed while stopped
        var r = _session.ReadRegisters();
        _session.WriteRegisters(r with { AF = 0x1200 });
        Assert.Equal(0x12, _session.ReadRegisters().A);
    }

    [Fact]
    public async Task Continue_and_pause()
    {
        var build = await Build(Path.Combine("asm", "counter", "counter.z"));
        await _session.StartAsync(build, stopAtEntry: true);
        var run = _session.ContinueAsync();
        // the counter steps every 100 ms board time; under the parallel load of the whole suite the
        // simulator may run slower than real time, so wait for the second count instead of a fixed time
        for (int i = 0; i < 100 && _session.WithMachine(b => b.Leds) <= 1; i++) await Task.Delay(50);
        Assert.Equal(TargetState.Running, _session.State);
        _session.Pause();
        Assert.Equal(StopReason.Pause, await Within(run));
        Assert.True(_session.WithMachine(b => b.Leds) > 1);
    }

    [Fact]
    public async Task C_program_breakpoint_on_a_line_and_line_steps()
    {
        var build = await Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        await _session.StartAsync(build, stopAtEntry: true);

        // hello.c: 11 printf("Hello..."), 12 for, 13 counter += i, 14 printf(counter)
        ushort bp = build.Map.AddressesOf(file, 13)[0];
        _session.SetBreakpoint(bp, true);
        Assert.Equal(StopReason.Breakpoint, await Within(_session.ContinueAsync()));
        Assert.Equal(new SourceLocation(file, 13), build.Map.Locate(_session.ReadRegisters().PC));
        Assert.Contains("Hello from C on the Z180", Console);
        _session.ClearBreakpoints();

        Assert.Equal(StopReason.Step, await Within(_session.StepLineAsync(build.Map, over: true)));
        Assert.Equal(14, build.Map.Locate(_session.ReadRegisters().PC)?.Line);
        Assert.Equal(StopReason.Step, await Within(_session.StepLineAsync(build.Map, over: true)));   // printf runs through
        Assert.Contains("counter = 0", Console);
        Assert.Equal(12, build.Map.Locate(_session.ReadRegisters().PC)?.Line);

        // memory: the global counter
        ushort counter = build.Map.Symbols["counter"];
        Assert.Equal(new byte[] { 0, 0 }, _session.ReadMemory(counter, 2));

        // run to the return statement
        ushort ret = build.Map.AddressesOf(file, 16)[0];
        Assert.Equal(StopReason.Breakpoint, await Within(_session.RunToAsync(ret)));
        Assert.Equal(new byte[] { 3, 0 }, _session.ReadMemory(counter, 2));
        Assert.Contains("counter = 3", Console);

        // finish: back to SCM
        var run = _session.ContinueAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!Console.TrimEnd().EndsWith('*') && sw.ElapsedMilliseconds < 5000) await Task.Delay(20);
        Assert.EndsWith("*", Console.TrimEnd());
        _session.Pause();
        await Within(run);
    }

    [Fact]
    public async Task Undefined_opcode_stops_with_trap()
    {
        await _session.ResetAsync();
        await _session.LoadAsync(new BuildResult { Success = true, Image = new[] { new IntelHex.Segment(0x8000, new byte[] { 0x00, 0xED, 0x54 }) }, EntryPoint = 0x8000 });
        await _session.StartAsync(new BuildResult { Success = true, Image = new[] { new IntelHex.Segment(0x8000, new byte[] { 0x00, 0xED, 0x54 }) }, EntryPoint = 0x8000 }, stopAtEntry: true);
        Assert.Equal(StopReason.Trap, await Within(_session.ContinueAsync()));
        Assert.Equal(0x0000, _session.ReadRegisters().PC);
    }
}
