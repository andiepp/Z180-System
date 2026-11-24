namespace Z180.Core.Machine;

/// <summary>
/// One Z8S180 asynchronous serial channel (ASCI0 or ASCI1): CNTLA, CNTLB, STAT, TDR, RDR, ASEXT,
/// ASTC, a 4-byte receive FIFO, the baud rate generator and character timing in CPU clock states.
/// The host side (terminal, WiFi bridge) receives <see cref="Transmitted"/> bytes and feeds
/// <see cref="Receive(byte)"/>.
/// </summary>
public sealed class Asci
{
    public const byte StatRdrf = 0x80, StatOvrn = 0x40, StatPe = 0x20, StatFe = 0x10, StatRie = 0x08,
                      StatDcd0Cts1e = 0x04, StatTdre = 0x02, StatTie = 0x01;

    private readonly Queue<byte> _input = new();
    private readonly Queue<byte> _fifo = new();
    private byte _tdr;
    private bool _tdrFull;
    private byte _tsr;
    private long _txRemaining;   // states until the byte in TSR is on the line; 0 = idle
    private long _rxRemaining;   // states until the next input byte has arrived; 0 = idle
    private byte _rdrLast;

    public Asci(int channel) => Channel = channel;

    public int Channel { get; }

    public byte Cntla, Cntlb, Asext, StatEnables;

    /// <summary>CNTLB as read: on channel 0 bit 5 is the /CTS0 pin (high on the SC126) instead of PS.</summary>
    public byte CntlbRead => Channel == 0 ? (byte)((Cntlb & ~0x20) | 0x20) : Cntlb;
    public ushort Astc;
    public bool Overrun;

    /// <summary>
    /// true: the host waits while the receive FIFO is full (like RTS/CTS), so pasted text and
    /// downloads never overrun. false: bytes arrive at line speed and can overrun as on the board.
    /// </summary>
    public bool HostFlowControl { get; set; } = true;

    /// <summary>A byte left the transmitter (after its character time).</summary>
    public event Action<byte>? Transmitted;

    public void Reset()
    {
        Cntla = (byte)(Channel == 0 ? 0x10 : 0x00);
        Cntlb = 0x07;
        Asext = 0;
        Astc = 0xFFFF;
        StatEnables = 0;
        Overrun = false;
        _tdrFull = false;
        _txRemaining = 0;
        _fifo.Clear();
    }

    /// <summary>Bytes waiting on the host side that the channel has not received yet.</summary>
    public int PendingInput => _input.Count;

    /// <summary>Host sends a byte to the Z180.</summary>
    public void Receive(byte b) => _input.Enqueue(b);

    public void Receive(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) _input.Enqueue(b);
    }

    public void ClearInput() => _input.Clear();

    private bool Re => (Cntla & 0x40) != 0;
    private bool Te => (Cntla & 0x20) != 0;

    /// <summary>CPU clock states per character for the current format and baud rate.</summary>
    public long CharacterStates
    {
        get
        {
            int bits = 1 + ((Cntla & 0x04) != 0 ? 8 : 7) + ((Cntla & 0x02) != 0 ? 1 : 0) + ((Cntla & 0x01) != 0 ? 2 : 1);
            return BitStates * bits;
        }
    }

    /// <summary>CPU clock states per bit (divisor from phi to the baud rate).</summary>
    public long BitStates
    {
        get
        {
            int sample = (Asext & 0x10) != 0 ? 1 : ((Cntlb & 0x08) != 0 ? 64 : 16);
            if ((Asext & 0x08) != 0)
                return 2L * (Astc + 2) * sample;   // Z8S180 baud rate generator mode
            int ss = Cntlb & 0x07;
            int prescale = (Cntlb & 0x20) != 0 ? 30 : 10;
            return (long)prescale * sample * (ss == 7 ? 1 : 1 << ss);
        }
    }

    public byte Stat
    {
        get
        {
            byte s = (byte)(StatEnables & (StatRie | StatTie | (Channel == 1 ? StatDcd0Cts1e : 0)));
            if (_fifo.Count > 0) s |= StatRdrf;
            if (Overrun) s |= StatOvrn;
            if (!_tdrFull) s |= StatTdre;
            return s;
        }
        set => StatEnables = (byte)(value & (StatRie | StatTie | StatDcd0Cts1e));
    }

    public void WriteCntla(byte v)
    {
        // writing 0 to EFR (bit 3) clears the error flags
        if ((v & 0x08) == 0) Overrun = false;
        Cntla = (byte)(v & ~0x08);   // bit 3 reads MPBR (last multiprocessor bit received) = 0
    }

    public void WriteTdr(byte v)
    {
        _tdr = v;
        _tdrFull = true;
    }

    public byte ReadRdr()
    {
        if (_fifo.Count > 0) _rdrLast = _fifo.Dequeue();
        return _rdrLast;
    }

    public bool InterruptRequest
    {
        get
        {
            byte s = Stat;
            return ((s & StatRie) != 0 && (s & (StatRdrf | StatOvrn)) != 0) || ((s & StatTie) != 0 && (s & StatTdre) != 0);
        }
    }

    /// <summary>Advances the channel by <paramref name="states"/> CPU clock states.</summary>
    public void Tick(long states)
    {
        // transmitter
        if (_txRemaining > 0)
        {
            _txRemaining -= states;
            if (_txRemaining <= 0)
            {
                _txRemaining = 0;
                Transmitted?.Invoke(_tsr);
            }
        }
        if (_txRemaining == 0 && _tdrFull && Te)
        {
            _tsr = _tdr;
            _tdrFull = false;
            _txRemaining = Math.Max(1, CharacterStates);
        }

        // receiver
        if (_rxRemaining > 0)
        {
            _rxRemaining -= states;
            if (_rxRemaining <= 0)
            {
                _rxRemaining = 0;
                byte b = _input.Dequeue();
                if (Re)
                {
                    if (_fifo.Count < 4) _fifo.Enqueue(b);
                    else Overrun = true;
                }
            }
        }
        if (_rxRemaining == 0 && _input.Count > 0 && (!HostFlowControl || _fifo.Count == 0))
            _rxRemaining = Math.Max(1, CharacterStates);
    }
}
