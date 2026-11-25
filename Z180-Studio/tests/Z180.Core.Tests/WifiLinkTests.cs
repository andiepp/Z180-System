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
    private readonly TcpListener _control = new(IPAddress.Loopback, 0);
    private volatile StringBuilder? _swallow;    // serial B during a reset: not passed on (as the firmware)

    /// <summary>Firmware 1.1: reset wiring tested / answer to RESET other than doing it.</summary>
    public bool Wired { get; set; }
    public string? ResetError { get; set; }
    public int ControlPort { get; }
    public int Resets { get; private set; }

    /// <summary>The bridge on serial A (SCM's console after a reset) instead of serial B.</summary>
    private readonly bool _serialA;

    public SimulatedBridge(SimulatorSession session, bool serialA = false)
    {
        _serialA = serialA;
        _control.Start();
        ControlPort = ((IPEndPoint)_control.LocalEndpoint).Port;
        new Thread(ServeControl) { IsBackground = true }.Start();
        _session = session;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        (serialA ? session.Board!.Chip.Asci0 : session.Board!.Chip.Asci1).Transmitted += b =>
        {
            var swallow = _swallow;
            if (swallow != null) lock (swallow) swallow.Append((char)b);
            else if (!_toClient.IsAddingCompleted) _toClient.Add(b);
        };
        new Thread(Serve) { IsBackground = true }.Start();
    }

    public int Port { get; }

    private void ServeControl()
    {
        try
        {
            while (true)
            {
                using var client = _control.AcceptTcpClient();
                using var stream = client.GetStream();
                string line = "";
                int b;
                while ((b = stream.ReadByte()) >= 0 && b != '\n') line += (char)b;
                string answer = line.Trim() switch
                {
                    "?" => $"Z180 WiFi bridge 1.1 reset={(Wired ? 1 : 0)}",
                    "RESET" => !Wired ? "ERR the reset wiring has not been tested (TEST)" : ResetError ?? Reset(),
                    _ => "ERR unknown command",
                };
                stream.Write(Encoding.ASCII.GetBytes(answer + "\r\n"));
            }
        }
        catch (Exception) { }
    }

    /// <summary>What the firmware does: reset, CONSOLE 2 on serial A, SCM's prompt on serial B.</summary>
    private string Reset()
    {
        Resets++;
        var b = new StringBuilder();
        _swallow = b;
        try
        {
            _session.ResetAsync().Wait(10000);
            if (_serialA)
            {
                for (int i = 0; i < 200; i++)
                {
                    string text;
                    lock (b) text = b.ToString();
                    int banner = text.IndexOf("Small Computer Monitor", StringComparison.Ordinal);
                    if (banner >= 0 && text.TrimEnd().EndsWith('*'))
                    {
                        foreach (char c in text[banner..]) _toClient.Add((byte)c);
                        return "OK A";
                    }
                    Thread.Sleep(10);
                }
                return "ERR no SCM banner";
            }
            lock (b) b.Clear();
            _session.SendConsole("\rCONSOLE 2\r"u8);
            for (int i = 0; i < 200; i++)
            {
                lock (b) if (b.ToString().TrimEnd().EndsWith('*')) return "OK B";
                Thread.Sleep(10);
            }
            return "ERR no SCM prompt on serial B";
        }
        finally
        {
            _swallow = null;
        }
    }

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
                _session.WithMachine(b =>
                {
                    var chip = ((Z180.Core.Machine.Sc126Board)b).Chip;
                    (_serialA ? chip.Asci0 : chip.Asci1).Receive(data);
                });
            }
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        _toClient.CompleteAdding();
        _client?.Dispose();
        _listener.Stop();
        _control.Stop();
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

    private ScmTarget Connect(bool usb = true, bool control = false)
    {
        var target = new ScmTarget(new TcpLink("127.0.0.1", _bridge.Port, usb ? new SimulatorLink(_session) : null,
            controlPort: control ? _bridge.ControlPort : 0), "SC126 over WiFi");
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
    public async Task Bridge_on_serial_A_answers_after_every_reset_and_shows_the_real_banner()
    {
        await _session.ResetAsync();
        using var bridge = new SimulatedBridge(_session, serialA: true) { Wired = true };
        using var target = new ScmTarget(new TcpLink("127.0.0.1", bridge.Port, controlPort: bridge.ControlPort), "SC126 over WiFi");
        target.ConsoleOutput += b => { lock (_console) _console.Append(Encoding.Latin1.GetString(b)); };
        target.Log += s => _output.WriteLine("log: " + s);
        Assert.True(await target.ProbeAsync());      // no CONSOLE 2 needed
        await target.ResetAsync();
        Assert.Contains("Small Computer Monitor - SC126", Console);
        Assert.DoesNotContain("reset over WiFi", Console);

        var run = target.StartAsync(EndlessLoop(), stopAtEntry: false);
        for (int i = 0; i < 400 && !target.ProgramRunning; i++) await Task.Delay(20);
        await target.ResetAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        await target.StartAsync(build, stopAtEntry: true).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(StopReason.Entry, target.LastStop);
        Assert.Equal(StopReason.Exited, await target.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("counter = 3", Console);
        Assert.Equal(4, bridge.Resets);            // F5 resets too
    }

    private static BuildResult EndlessLoop() => new()
    {
        Success = true, EntryPoint = 0x8000,
        Image = new[] { new IntelHex.Segment(0x8000, new byte[] { 0x18, 0xFE }) },   // JR $
    };

    [Fact]
    public async Task The_bridge_resets_a_running_program_without_usb()
    {
        await _session.ResetAsync();
        _bridge.Wired = true;
        using var target = Connect(usb: false, control: true);
        Assert.False(await target.ProbeAsync());     // console still on serial A
        await target.ResetAsync();
        Assert.Equal(1, _bridge.Resets);
        Assert.True(await target.ProbeAsync());

        var run = target.StartAsync(EndlessLoop(), stopAtEntry: false);
        for (int i = 0; i < 400 && !target.ProgramRunning; i++) await Task.Delay(20);
        Assert.True(target.ProgramRunning);
        await target.ResetAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(target.ProgramRunning);
        Assert.True(await target.ProbeAsync());

        // and F5 from the running state: reset, load, start
        _ = target.StartAsync(EndlessLoop(), stopAtEntry: false);
        for (int i = 0; i < 400 && !target.ProgramRunning; i++) await Task.Delay(20);
        var build = await ScmTargetTests.Build(Path.Combine("c", "hello", "hello.c"));
        await target.StartAsync(build, stopAtEntry: true).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(StopReason.Entry, target.LastStop);
        Assert.Equal(StopReason.Exited, await target.ContinueAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("counter = 3", Console);
    }

    [Fact]
    public async Task Untested_wiring_changes_nothing()
    {
        await _session.ResetAsync();
        _bridge.Wired = false;
        using (var target = Connect(usb: true, control: true))
        {
            await target.ResetAsync();               // over "USB", as with firmware 1.0
            Assert.Equal(0, _bridge.Resets);
            Assert.True(await target.ProbeAsync());
        }
    }

    [Fact]
    public async Task A_failed_bridge_reset_is_reported()
    {
        await _session.ResetAsync();
        _bridge.Wired = true;
        _bridge.ResetError = "ERR no SCM prompt on serial B";
        using var target = Connect(usb: false, control: true);
        var e = await Assert.ThrowsAsync<IOException>(() => target.ResetAsync());
        Assert.Contains("no SCM prompt", e.Message);
        _bridge.ResetError = null;
        await target.ResetAsync();                   // works again afterwards
        Assert.True(await target.ProbeAsync());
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
