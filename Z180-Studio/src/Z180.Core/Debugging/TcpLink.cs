using System.Net.Sockets;
using System.Text;

namespace Z180.Core.Debugging;

/// <summary>
/// WiFi link: a TCP connection to the ESP32-C3 bridge, which passes bytes to and from one of the Z180's
/// serial ports. On serial A (firmware 1.2) SCM answers after every reset. On serial B, as SCM starts
/// with its console on serial A after every reset, reset and the console
/// switch go through the bridge's reset wiring (control port, firmware 1.1 with tested wiring), else
/// through the USB link (DTR, then "CONSOLE 2" typed on serial A) when one is given.
/// </summary>
public sealed class TcpLink : ISerialLink
{
    public const int DefaultPort = 2323, DefaultControlPort = 2324;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly ISerialLink? _usb;
    private readonly System.Net.IPAddress _address;   // of the connection: no new name lookup (1.2 s for .local)
    private readonly int _controlPort;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _usbLock = new();
    private StringBuilder? _usbCapture;

    /// <param name="controlPort">Control port of the bridge; null: 2324 with the default port, else none.</param>
    public TcpLink(string host, int port = DefaultPort, ISerialLink? usb = null, int timeoutMs = 4000, int? controlPort = null)
    {
        _controlPort = controlPort ?? (port == DefaultPort ? DefaultControlPort : 0);
        _client = new TcpClient { NoDelay = true };
        if (!_client.ConnectAsync(host, port).Wait(timeoutMs))
        {
            _client.Dispose();
            throw new IOException($"No connection to {host}:{port} within {timeoutMs / 1000.0:F0} s");
        }
        _stream = _client.GetStream();
        _address = ((System.Net.IPEndPoint)_client.Client.RemoteEndPoint!).Address;
        if (_address.IsIPv4MappedToIPv6) _address = _address.MapToIPv4();   // dual-mode socket
        _usb = usb;
        if (_usb != null) _usb.Received += OnUsb;
        if (_controlPort != 0)
        {
            try
            {
                string status = Control("?", 1500);
                BridgeReset = status.Contains("reset=1", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is IOException or SocketException or AggregateException) { /* firmware 1.0: no control port */ }
        }
        Description = $"{host}:{port}" + (BridgeReset ? " (reset over WiFi)" : usb != null ? $" (reset via {usb.Description})" : "");
        new Thread(ReadLoop) { IsBackground = true, Name = "Z180 WiFi link" }.Start();
    }

    public string Description { get; }
    public event Action<byte[]>? Received;

    public bool HasUsb => _usb != null;

    /// <summary>The bridge can reset the Z180 itself (its reset wiring passed the bridge's TEST).</summary>
    public bool BridgeReset { get; }

    public bool CanReset => BridgeReset || _usb is { CanReset: true };

    /// <summary>One command line to the bridge's control port, its answer line.</summary>
    private string Control(string command, int timeoutMs)
    {
        using var client = new TcpClient(_address.AddressFamily) { NoDelay = true };
        if (!client.ConnectAsync(_address, _controlPort).Wait(Math.Min(timeoutMs, 2000)))
            throw new IOException($"No connection to the control port {_address}:{_controlPort}");
        using var stream = client.GetStream();
        stream.ReadTimeout = timeoutMs;
        stream.Write(Encoding.ASCII.GetBytes(command + "\r\n"));
        var answer = new StringBuilder();
        int b;
        while ((b = stream.ReadByte()) >= 0 && b != '\n') answer.Append((char)b);
        return answer.ToString().Trim();
    }

    private void ReadLoop()
    {
        var buffer = new byte[4096];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                int n = _stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                var swallow = _swallow;
                if (swallow != null) swallow(buffer[..n]);
                else Received?.Invoke(buffer[..n]);
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    public void Write(ReadOnlySpan<byte> data) => _stream.Write(data);

    private void OnUsb(byte[] data)
    {
        lock (_usbLock)
        {
            if (_usbCapture == null) return;   // the USB console is not used in WiFi mode
            _usbCapture.Append(Encoding.Latin1.GetString(data));
            Monitor.PulseAll(_usbLock);
        }
    }

    /// <summary>
    /// Reset by the bridge, else over USB (DTR): on release wait for SCM's banner on serial A, switch
    /// the console to serial B with CONSOLE 2, and pass the banner on as if it came over WiFi.
    /// </summary>
    public bool SetReset(bool asserted)
    {
        if (BridgeReset)
        {
            if (asserted) return true;   // the bridge times the whole reset
            string answer = Control("RESET", 8000);
            if (!answer.StartsWith("OK", StringComparison.Ordinal))
                throw new IOException($"The bridge could not reset the Z180: {(answer.Length > 0 ? answer : "no answer")}");
            if (answer == "OK A") return true;   // the bridge is on serial A: SCM's own banner comes over the link
            // bridge on serial B: SCM's banner went to serial A
            Received?.Invoke(Encoding.ASCII.GetBytes("\r\n\r\nSmall Computer Monitor (reset over WiFi)\r\n*"));
            return true;
        }
        if (_usb == null) return false;
        if (asserted)
        {
            lock (_usbLock) _usbCapture = new StringBuilder();
            _usb.SetReset(true);
            return true;
        }
        _usb.SetReset(false);
        string banner = WaitUsb(s => s.Contains("Small Computer Monitor", StringComparison.Ordinal) && s.TrimEnd().EndsWith('*'), 4000);
        SwitchConsoleToSerialB();
        Received?.Invoke(Encoding.Latin1.GetBytes(banner));
        return true;
    }

    /// <summary>Types CONSOLE 2 on serial A (USB): SCM's console moves to serial B (WiFi).</summary>
    public bool SwitchConsoleToSerialB()
    {
        if (_usb == null) return false;
        lock (_usbLock) _usbCapture ??= new StringBuilder();
        // SCM answers with a prompt on serial B; it is swallowed here so that it is not taken as the
        // reply to the next command
        var prompt = new ManualResetEventSlim();
        var seen = new StringBuilder();
        _swallow = data =>
        {
            seen.Append(Encoding.Latin1.GetString(data));
            if (seen.ToString().TrimEnd().EndsWith('*')) prompt.Set();
        };
        try
        {
            _usb.Write("\rCONSOLE 2\r"u8);
            WaitUsb(s => s.Contains("CONSOLE 2", StringComparison.OrdinalIgnoreCase), 1000);
            prompt.Wait(1000);
            Thread.Sleep(50);
        }
        finally
        {
            _swallow = null;
            lock (_usbLock) _usbCapture = null;
        }
        return true;
    }

    private volatile Action<byte[]>? _swallow;

    private string WaitUsb(Func<string, bool> done, int timeoutMs)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        lock (_usbLock)
        {
            _usbCapture ??= new StringBuilder();
            while (!done(_usbCapture.ToString()))
            {
                var left = end - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                Monitor.Wait(_usbLock, left);
            }
            return _usbCapture.ToString();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_usb != null)
        {
            _usb.Received -= OnUsb;
            _usb.Dispose();
        }
        _client.Dispose();
    }
}
