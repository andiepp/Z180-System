using System.Text;
using Xunit.Abstractions;
using Z180.Core.Debugging;

namespace Z180.Core.Tests;

/// <summary>
/// The real SC126 over WiFi: ESP32-C3 bridge (z180.local:2323) on serial B, reset and CONSOLE 2 via
/// the USB adapter (COM30). Run on purpose: --filter Category=BoardWifi.
/// Z180_WIFI_HOST / Z180_BOARD_PORT override the defaults.
/// </summary>
[Trait("Category", "BoardWifi")]
[Collection("Real board")]   // never in parallel with the USB board tests: both use COM30
public sealed class WifiBoardTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly ScmTarget _target;
    private readonly TcpLink _link;
    private readonly StringBuilder _console = new();

    public WifiBoardTests(ITestOutputHelper output)
    {
        _output = output;
        string host = Environment.GetEnvironmentVariable("Z180_WIFI_HOST") ?? "z180.local";
        string port = Environment.GetEnvironmentVariable("Z180_BOARD_PORT") ?? "COM30";
        _link = new TcpLink(host, TcpLink.DefaultPort, new SerialPortLink(port));
        _target = new ScmTarget(_link, "SC126 over WiFi");
        _target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        _target.Log += s => _output.WriteLine("log: " + s);
    }

    public void Dispose()
    {
        _output.WriteLine("---- console ----\n" + Console);
        _target.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    [Fact]
    public async Task Reset_switches_the_console_to_wifi_and_downloads()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await _target.ResetAsync();
        _output.WriteLine($"reset + CONSOLE 2: {sw.Elapsed.TotalSeconds:F2} s");
        Assert.True(await _target.ProbeAsync());
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        sw.Restart();
        await _target.LoadAsync(build);
        _output.WriteLine($"download + verify of {build.Size} bytes over WiFi: {sw.Elapsed.TotalSeconds:F2} s");
    }

    /// <summary>After one reset + CONSOLE 2 over USB, everything without the USB cable (1.1.0 cut the link here).</summary>
    [Fact]
    public async Task Without_usb_a_start_needs_no_reset_and_a_reset_is_refused()
    {
        await _target.ResetAsync();
        _target.Dispose();              // releases COM30 and the bridge; SCM stays on serial B
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        string host = Environment.GetEnvironmentVariable("Z180_WIFI_HOST") ?? "z180.local";
        using var target = new ScmTarget(new TcpLink(host), "SC126 over WiFi only");
        target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        target.Log += s => _output.WriteLine("log: " + s);
        Assert.True(await target.ProbeAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.ResetAsync());
        Assert.True(await target.ProbeAsync());
        target.SetBreakpoint(build.Map.AddressesOf(file, 13)[0], true);
        for (int round = 0; round < 2; round++)
        {
            await target.StartAsync(build, stopAtEntry: false).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(StopReason.Breakpoint, target.LastStop);
            Assert.Equal(13, build.Map.Locate(target.ReadRegisters().PC)?.Line);
        }
        target.ClearBreakpoints();
        Assert.Equal(StopReason.Exited, await target.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(await target.ProbeAsync());
    }

    [Fact]
    public async Task C_program_debugging_over_wifi()
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        _target.SetBreakpoint(build.Map.AddressesOf(file, 13)[0], true);
        _ = _target.StartAsync(build, stopAtEntry: false);
        for (int i = 0; i < 400 && _target.State != TargetState.Stopped; i++) await Task.Delay(50);
        Assert.Equal(TargetState.Stopped, _target.State);
        Assert.Equal(13, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        _target.ClearBreakpoints();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(StopReason.Step, await _target.StepLineAsync(build.Map, over: true));
        _output.WriteLine($"line step over WiFi {sw.ElapsedMilliseconds} ms");
        Assert.Equal(14, build.Map.Locate(_target.ReadRegisters().PC)?.Line);
        sw.Restart();
        Assert.Equal(StopReason.Step, await _target.StepInstructionAsync());
        _output.WriteLine($"instruction step over WiFi {sw.ElapsedMilliseconds} ms");
        Assert.Equal(StopReason.Exited, await _target.ContinueAsync());
        Assert.Contains("Hello from C on the Z180\r\ncounter = 0\r\ncounter = 1\r\ncounter = 3\r\n*", Console);
    }

    [Fact]
    public async Task Graphics_over_wifi_equal_the_simulator()
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", "graphics", "graphics.c"));
        var (simDisplay, _) = GraphicsTests.RunOnSimulator(build);
        var display = new Graphics.GfxDisplay();
        var decoder = new Graphics.GfxDecoder();
        decoder.Frame += f => display.Execute(f);
        _target.ConsoleOutput += b => { lock (decoder) decoder.Feed(b); };
        await _target.StartAsync(build, stopAtEntry: false);
        Assert.Equal(StopReason.Exited, _target.LastStop);
        int diffs = 0;
        for (int i = 0; i < display.Pixels.Length; i++) if (display.Pixels[i] != simDisplay.Pixels[i]) diffs++;
        _output.WriteLine($"{display.FramesExecuted} frames over WiFi (simulator {simDisplay.FramesExecuted}), {diffs} pixels differ");
        Assert.Equal(simDisplay.FramesExecuted, display.FramesExecuted);
        Assert.Equal(0, diffs);
    }
}
