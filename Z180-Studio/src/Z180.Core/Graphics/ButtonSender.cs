namespace Z180.Core.Graphics;

/// <summary>
/// Button mode (MOUSE frame 2): decides when the state of the two buttons is sent to the program. A change is
/// sent at once, a held button every 100 ms, a release twice - the boards have no handshake and hold 1 to 4
/// characters, so a byte may get lost. At most one byte in 10 ms.
/// </summary>
public sealed class ButtonSender
{
    /// <summary>The buttons held, for callers that keep the state here.</summary>
    public int State { get; set; }

    private int _sent;
    private double _last = double.NegativeInfinity;
    private int _repeat;

    /// <summary>Called often with the buttons held (bit 0 = A, bit 1 = B) and the time; returns the byte to send now.</summary>
    public byte? Next(int state, double milliseconds)
    {
        double since = milliseconds - _last;
        if (since < 10) return null;
        if (state != _sent) _repeat = 1;
        else if (state != 0) { if (since < 100) return null; }
        else if (_repeat > 0 && since >= 50) _repeat--;
        else return null;
        _sent = state;
        _last = milliseconds;
        return (byte)(GfxProtocol.ButtonEvent + state);
    }

    public void Reset()
    {
        _sent = 0;
        _repeat = 0;
    }
}
