namespace Z180.Core.Graphics;

/// <summary>
/// Paddle and dial (MOUSE bits 4 and 8): decides when their values go to the program. A value is sent as soon as
/// the program asks for it, on a change (at most every 20 ms) and again every 0.5 s - the boards have no handshake,
/// so a message may get lost; the values are absolute, a lost one does no harm. The HHB-Z180 handheld uses the
/// same rule.
/// </summary>
public sealed class InputReporter
{
    public const int MinGapMs = 20, RepeatMs = 500;

    private int? _paddleSent, _dialSent;
    private double _paddleAt = double.NegativeInfinity, _dialAt = double.NegativeInfinity;

    /// <summary>The paddle now, 0..255.</summary>
    public int Paddle { get; set; } = 128;

    /// <summary>The dial's position (any integer; it goes out modulo 256).</summary>
    public int Dial { get; set; }

    /// <summary>The message to send now (null: nothing); call often with the program's requests.</summary>
    public byte[]? Next(bool paddleMode, bool dialMode, double milliseconds)
    {
        if (!paddleMode) _paddleSent = null;
        if (!dialMode) _dialSent = null;
        if (paddleMode && Due(_paddleSent, Paddle, _paddleAt, milliseconds))
        {
            _paddleSent = Paddle;
            _paddleAt = milliseconds;
            return GfxProtocol.Paddle(Paddle);
        }
        if (dialMode && Due(_dialSent, Dial & 0xFF, _dialAt, milliseconds))
        {
            _dialSent = Dial & 0xFF;
            _dialAt = milliseconds;
            return GfxProtocol.Dial(Dial);
        }
        return null;
    }

    private static bool Due(int? sent, int value, double at, double now)
    {
        if (sent == null) return true;                      // just asked for
        double since = now - at;
        if (since >= RepeatMs) return true;
        return sent != value && since >= MinGapMs;
    }

    public void Reset()
    {
        _paddleSent = _dialSent = null;
    }
}
