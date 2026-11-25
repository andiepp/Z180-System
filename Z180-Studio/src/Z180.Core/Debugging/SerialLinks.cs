using System.IO.Ports;

namespace Z180.Core.Debugging;

/// <summary>A byte connection to SCM's console: USB serial (COM30), WiFi (S7), or the simulator for tests.</summary>
public interface ISerialLink : IDisposable
{
    string Description { get; }
    void Write(ReadOnlySpan<byte> data);

    /// <summary>Bytes from the board (raised on a background thread).</summary>
    event Action<byte[]>? Received;

    /// <summary>The link has a reset line (USB adapter's DTR); otherwise <see cref="SetReset"/> does nothing.</summary>
    bool CanReset { get; }

    /// <summary>Holds the Z180 in reset (true) or lets it run. Returns false if the link cannot reset.</summary>
    bool SetReset(bool asserted);
}

/// <summary>
/// USB serial link (FTDI on serial A). The SC126 has the ZASMO modification: the adapter's DTR line
/// drives the reset (DTR asserted = reset held), so opening the port with DTR off does not reset.
/// </summary>
public sealed class SerialPortLink : ISerialLink
{
    private readonly SerialPort _port;

    private readonly bool _resetLine;

    /// <param name="resetLine">
    /// true (SC126): DTR is the reset line. false (aZ80): no reset line; RTS stays asserted, as the
    /// aZ80's serial card may use it as CTS (RTS/CTS jumpers), and <see cref="SetReset"/> returns false.
    /// </param>
    public SerialPortLink(string portName, int baud = 115200, bool resetLine = true)
    {
        _resetLine = resetLine;
        _port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
        {
            DtrEnable = false,
            RtsEnable = !resetLine,
            Handshake = Handshake.None,
            ReadTimeout = 500,
            WriteTimeout = 5000,
        };
        _port.DataReceived += (_, _) =>
        {
            try
            {
                int n = _port.BytesToRead;
                if (n <= 0) return;
                var data = new byte[n];
                n = _port.Read(data, 0, n);
                Received?.Invoke(n == data.Length ? data : data[..n]);
            }
            catch (Exception) { /* port closed */ }
        };
        _port.Open();
        Description = $"{portName} {baud}";
    }

    public string Description { get; }
    public event Action<byte[]>? Received;

    /// <summary>
    /// In pieces: when one write takes longer than WriteTimeout, Windows ends it without an error and the
    /// rest is lost (5 s are 29 KB at 57600 baud - a program of about 10 KB as Intel HEX).
    /// </summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        const int piece = 1024;
        for (int i = 0; i < data.Length; i += piece)
            _port.BaseStream.Write(data.Slice(i, Math.Min(piece, data.Length - i)));
    }

    public bool CanReset => _resetLine;

    public bool SetReset(bool asserted)
    {
        if (!_resetLine) return false;
        _port.DtrEnable = asserted;
        return true;
    }

    public static string[] PortNames() => SerialPort.GetPortNames().OrderBy(p => p.Length).ThenBy(p => p).ToArray();

    public void Dispose()
    {
        try { _port.DtrEnable = false; } catch (Exception) { }
        _port.Dispose();
    }
}

/// <summary>Link to the simulator's console, so the board target can be tested against the same SCM ROM.</summary>
public sealed class SimulatorLink : ISerialLink
{
    private readonly SimulatorSession _session;

    public SimulatorLink(SimulatorSession session)
    {
        _session = session;
        _session.ConsoleOutput += OnOutput;
    }

    private void OnOutput(byte[] data) => Received?.Invoke(data);

    public string Description => "simulator console";
    public event Action<byte[]>? Received;

    public void Write(ReadOnlySpan<byte> data) => _session.SendConsole(data);

    /// <summary>false: behaves like the aZ80's USB cable (no reset line).</summary>
    public bool ResetLine { get; init; } = true;

    public bool CanReset => ResetLine;

    public bool SetReset(bool asserted)
    {
        if (!ResetLine) return false;
        if (!asserted) _ = _session.ResetAsync();
        return true;
    }

    public void Dispose() => _session.ConsoleOutput -= OnOutput;
}
