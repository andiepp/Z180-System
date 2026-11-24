namespace Z180.Core.Machine;

/// <summary>
/// Z180 programmable reload timers PRT0/PRT1 (clocked at phi/20) and the free running counter FRC
/// (phi/10). TIF is cleared by reading TCR and then TMDRnL or TMDRnH, as on the chip.
/// </summary>
public sealed class Prt
{
    public const byte Tif1 = 0x80, Tif0 = 0x40, Tie1 = 0x20, Tie0 = 0x10, Tde1 = 0x02, Tde0 = 0x01;

    public readonly ushort[] Tmdr = new ushort[2];
    public readonly ushort[] Rldr = new ushort[2];
    public byte Tcr;
    public byte Frc;

    private readonly bool[] _tcrReadWithTif = new bool[2];
    private readonly byte[] _latchedHigh = new byte[2];
    private readonly bool[] _latchValid = new bool[2];
    private int _prtPhase;
    private int _frcPhase;

    public void Reset()
    {
        Tmdr[0] = Tmdr[1] = 0xFFFF;
        Rldr[0] = Rldr[1] = 0xFFFF;
        Tcr = 0;
        Frc = 0xFF;
        _tcrReadWithTif[0] = _tcrReadWithTif[1] = false;
    }

    public bool InterruptRequest(int ch) => ch == 0
        ? (Tcr & (Tif0 | Tie0)) == (Tif0 | Tie0)
        : (Tcr & (Tif1 | Tie1)) == (Tif1 | Tie1);

    public byte ReadTcr()
    {
        _tcrReadWithTif[0] = (Tcr & Tif0) != 0;
        _tcrReadWithTif[1] = (Tcr & Tif1) != 0;
        return Tcr;
    }

    public void WriteTcr(byte v) => Tcr = (byte)((Tcr & (Tif0 | Tif1)) | (v & 0x3F));

    /// <summary>Reading the low byte latches the high byte (the chip reads both halves consistently).</summary>
    public byte ReadTmdr(int ch, bool high)
    {
        ClearTifAfterRead(ch);
        if (!high)
        {
            _latchedHigh[ch] = (byte)(Tmdr[ch] >> 8);
            _latchValid[ch] = true;
            return (byte)Tmdr[ch];
        }
        if (_latchValid[ch])
        {
            _latchValid[ch] = false;
            return _latchedHigh[ch];
        }
        return (byte)(Tmdr[ch] >> 8);
    }

    private void ClearTifAfterRead(int ch)
    {
        if (!_tcrReadWithTif[ch]) return;
        _tcrReadWithTif[ch] = false;
        Tcr &= (byte)~(ch == 0 ? Tif0 : Tif1);
    }

    public void WriteTmdr(int ch, bool high, byte v) =>
        Tmdr[ch] = high ? (ushort)(v << 8 | (Tmdr[ch] & 0xFF)) : (ushort)((Tmdr[ch] & 0xFF00) | v);

    public void WriteRldr(int ch, bool high, byte v) =>
        Rldr[ch] = high ? (ushort)(v << 8 | (Rldr[ch] & 0xFF)) : (ushort)((Rldr[ch] & 0xFF00) | v);

    public byte ReadRldr(int ch, bool high) => high ? (byte)(Rldr[ch] >> 8) : (byte)Rldr[ch];

    public void Tick(long states)
    {
        _frcPhase += (int)states;
        while (_frcPhase >= 10) { _frcPhase -= 10; Frc--; }

        if ((Tcr & (Tde0 | Tde1)) == 0)
        {
            _prtPhase = (_prtPhase + (int)states) % 20;
            return;
        }
        _prtPhase += (int)states;
        while (_prtPhase >= 20)
        {
            _prtPhase -= 20;
            if ((Tcr & Tde0) != 0) Count(0);
            if ((Tcr & Tde1) != 0) Count(1);
        }
    }

    private void Count(int ch)
    {
        if (Tmdr[ch] == 0)
        {
            Tmdr[ch] = Rldr[ch];
            return;
        }
        Tmdr[ch]--;
        if (Tmdr[ch] == 0) Tcr |= ch == 0 ? Tif0 : Tif1;
    }
}
