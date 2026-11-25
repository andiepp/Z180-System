using System.Net.Sockets;
using System.Text;

namespace Z180.Core.Debugging;

/// <summary>
/// WiFi link: a TCP connection to the ESP32-C3 bridge, which passes bytes to and from the Z180's
/// serial B. SCM starts with its console on serial A after every reset, so reset and the console
/// switch go through the USB link (DTR, then "CONSOLE 2" typed on serial A) when one is given.
/// </summary>
public sealed class TcpLink : ISerialLink
{
    public const int DefaultPort = 2323;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly ISerialLink? _usb;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _usbLock = new();
    private StringBuilder? _usbCapture;

    public TcpLink(string host, int port = DefaultPort, ISerialLink? usb = null, int timeoutMs = 4000)
    {
        _client = new TcpClient { NoDelay = true };
        if (!_client.ConnectAsync(host, port).Wait(timeoutMs))
        {
            _client.Dispose();
            throw new IOException($"No connection to {host}:{port} within {timeoutMs / 1000.0:F0} s");
        }
        _stream = _client.GetStream();
        _usb = usb;
        if (_usb != null) _usb.Received += OnUsb;
        Description = $"{host}:{port}" + (usb != null ? $" (reset via {usb.Description})" : "");
        new Thread(ReadLoop) { IsBackground = true, Name = "Z180 WiFi link" }.Start();
    }

    public string Description { get; }
    public event Action<byte[]>? Received;

    public bool HasUsb => _usb != null;

    public bool CanReset => _usb is { CanReset: true };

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
    /// Reset over USB (DTR). On release: wait for SCM's banner on serial A, switch the console to
    /// serial B with CONSOLE 2, and pass the banner on as if it came over WiFi.
    /// </summary>
    public bool SetReset(bool asserted)
    {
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
