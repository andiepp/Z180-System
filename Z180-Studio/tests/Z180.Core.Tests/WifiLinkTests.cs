using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Debugging;

namespace Z180.Core.Tests;

/// <summary>
/// Stand-in for the ESP32-C3 bridge: a TCP server on localhost passing bytes to and from the
/// simulator's serial B (ASCI1), as the bridge firmware does with the real one.
/// </summary>
internal sealed class SimulatedBridge : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly SimulatorSession _session;
    private readonly BlockingCollection<byte> _toClient = new();
    private TcpClient? _client;

    public SimulatedBridge(SimulatorSession session)
    {
        _session = session;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        session.Board!.Chip.Asci1.Transmitted += _toClient.Add;
        new Thread(Serve) { IsBackground = true }.Start();
    }

    public int Port { get; }

    private void Serve()
    {
        try
        {
            _client = _listener.AcceptTcpClient();
            _client.NoDelay = true;
            var stream = _client.GetStream();
            new Thread(() =>
            {
                try
                {
                    var one = new byte[1];
                    foreach (byte b in _toClient.GetConsumingEnumerable())
                    {
                        one[0] = b;
                        var batch = new List<byte> { b };
                        while (_toClient.TryTake(out byte more)) batch.Add(more);
                        stream.Write(batch.ToArray());
                    }
                }
                catch (Exception) { }
            }) { IsBackground = true }.Start();
            var buffer = new byte[1024];
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                byte[] data = buffer[..n];
                _session.WithMachine(b => ((Z180.Core.Machine.Sc126Board)b).Chip.Asci1.Receive(data));
            }
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        _toClient.CompleteAdding();
        _client?.Dispose();
        _listener.Stop();
    }
}

/// <summary>The board target over WiFi (TCP to serial B) with reset and CONSOLE 2 over "USB" (serial A).</summary>
[Trait("Category", "Toolchain")]
public sealed class WifiLinkTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly SimulatorSession _session;
    private readonly SimulatedBridge _bridge;
    private readonly StringBuilder _console = new();

    public WifiLinkTests(ITestOutputHelper output)
    {
        _output = output;
        string rom = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", ScmBootTests.ScmRom));
        _session = new SimulatorSession(rom) { RealTime = false, StopOnTrap = false };
        _bridge = new SimulatedBridge(_session);
    }

    public void Dispose()
    {
        _output.WriteLine("---- console ----\n" + Console);
        _bridge.Dispose();
        _session.Dispose();
    }

    private string Console { get { lock (_console) return _console.ToString(); } }

    private ScmTarget Connect(bool usb = true)
    {
        var target = new ScmTarget(new TcpLink("127.0.0.1", _bridge.Port, usb ? new SimulatorLink(_session) : null), "SC126 over WiFi");
        target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        target.Log += s => _output.WriteLine("log: " + s);
        return target;
    }

    [Fact]
    public async Task Scm_answers_on_serial_b_after_the_console_switch()
    {
        await _session.ResetAsync();
        using var target = Connect();
        Assert.False(await target.ProbeAsync());   // console still on serial A
        await target.ResetAsync();                 // DTR reset + CONSOLE 2 over "USB"
        Assert.Contains("Small Computer Monitor - SC126", Console);
        Assert.True(await target.ProbeAsync());    // now SCM answers over WiFi
    }

    /// <summary>
    /// 1.1.0 sent SCM's RESET here: a cold start, which moved the console to serial A and cut the link.
    /// </summary>
    [Fact]
    public async Task Without_usb_a_start_needs_no_reset_and_a_reset_is_refused()
    {
        await _session.ResetAsync();
        _session.SendConsole("CONSOLE 2\r"u8);      // typed on serial A by the user
        await Task.Delay(500);
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        using var target = Connect(usb: false);
        Assert.True(await target.ProbeAsync());

        // refused, and SCM still answers over WiFi
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.ResetAsync());
        Assert.True(await target.ProbeAsync());

        // twice, the second time from a breakpoint inside main: the new G starts with a new stack
        ushort bp = build.Map.AddressesOf(file, 13)[0];
        for (int round = 0; round < 2; round++)
        {
            target.SetBreakpoint(bp, true);
            Assert.Equal(StopReason.Breakpoint, await target.StartAsync(build, stopAtEntry: false).ContinueWith(_ => target.LastStop).WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(13, build.Map.Locate(target.ReadRegisters().PC)?.Line);
        }
        target.ClearBreakpoints();
        Assert.Equal(StopReason.Exited, await target.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("counter = 3\r\n*", Console);
        Assert.DoesNotContain("Small Computer Monitor", Console);

        // a running program: start and reset are refused and nothing is typed into it
        var loop = new BuildResult
        {
            Success = true, EntryPoint = 0x8000,
            Image = new[] { new IntelHex.Segment(0x8000, new byte[] { 0x0E, 0x03, 0xF7, 0x28, 0xFB, 0x0E, 0x01, 0xF7, 0xC9 }) },   // until a key: API 03h, JR Z, API 01h
        };
        var run = target.StartAsync(loop, stopAtEntry: false);
        for (int i = 0; i < 200 && !target.ProgramRunning; i++) await Task.Delay(20);
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.ResetAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => target.StartAsync(build, stopAtEntry: false));
        await Task.Delay(500);
        Assert.True(target.ProgramRunning);
        Assert.False(run.IsCompleted);
        target.SendConsole("x"u8);
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(StopReason.Exited, target.LastStop);
    }

    [Fact]
    public async Task C_program_debugging_over_wifi()
    {
        await _session.ResetAsync();
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        string file = build.Map.Files.Single();
        using var target = Connect();
        target.SetBreakpoint(build.Map.AddressesOf(file, 13)[0], true);
        _ = target.StartAsync(build, stopAtEntry: false);
        for (int i = 0; i < 400 && target.State != TargetState.Stopped; i++) await Task.Delay(50);
        Assert.Equal(TargetState.Stopped, target.State);
        Assert.Equal(13, build.Map.Locate(target.ReadRegisters().PC)?.Line);
        target.ClearBreakpoints();
        Assert.Equal(StopReason.Step, await target.StepLineAsync(build.Map, over: true));
        Assert.Equal(14, build.Map.Locate(target.ReadRegisters().PC)?.Line);
        Assert.Equal(StopReason.Exited, await target.ContinueAsync());
        Assert.Contains("Hello from C on the Z180\r\ncounter = 0\r\ncounter = 1\r\ncounter = 3\r\n*", Console);
    }
}
