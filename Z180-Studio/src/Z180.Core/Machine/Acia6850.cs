namespace Z180.Core.Machine;

/// <summary>
/// Motorola MC6850 ACIA (the aZ80 serial card): control/status register (RS = 0) and data register
/// (RS = 1), clock divide 1/16/64, word formats, receive and transmit interrupts, character timing in
/// CPU clock states (the ACIA clock is the CPU clock: 3.6864 MHz / 64 = 57600 baud).
/// </summary>
public sealed class Acia6850
{
    public const byte StatRdrf = 0x01, StatTdre = 0x02, StatDcd = 0x04, StatCts = 0x08,
                      StatFe = 0x10, StatOvrn = 0x20, StatPe = 0x40, StatIrq = 0x80;

    private readonly Queue<byte> _input = new();
    private byte _rdr;
    private bool _rdrFull;
    private byte _tdr;
    private bool _tdrFull;
    private byte _tsr;
    private long _txRemaining;
    private long _rxRemaining;
    private bool _masterReset = true;

    /// <summary>Control register as last written.</summary>
    public byte Control { get; private set; } = 0x03;

    /// <summary>
    /// The status bit OVRN. As in the MC6850 data sheet it shows only once the valid byte before the overrun has
    /// been read; RDRF then stays set, and the next read returns the same byte again and ends the overrun.
    /// </summary>
    public bool Overrun { get; private set; }

    private bool _overrunPending;      // a byte was lost while RDR was full; OVRN is not shown yet

    /// <summary>
    /// true: the host waits while the receive register is full (like RTS/CTS), so pasted text and
    /// downloads never overrun. false: bytes arrive at line speed and can overrun as on the board.
    /// </summary>
    public bool HostFlowControl { get; set; } = true;

    /// <summary>A byte left the transmitter (after its character time).</summary>
    public event Action<byte>? Transmitted;

    /// <summary>Power on: the 6850 needs a master reset (control = xxxxxx11) before it works.</summary>
    public void Reset()
    {
        Control = 0x03;
        _masterReset = true;
        _rdrFull = _tdrFull = false;
        _txRemaining = _rxRemaining = 0;
        Overrun = _overrunPending = false;
    }

    public int PendingInput => _input.Count;

    public void Receive(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) _input.Enqueue(b);
    }

    public void ClearInput() => _input.Clear();

    public void WriteControl(byte v)
    {
        Control = v;
        if ((v & 0x03) == 0x03)
        {
            _masterReset = true;
            _rdrFull = _tdrFull = false;
            _txRemaining = _rxRemaining = 0;
            Overrun = _overrunPending = false;
        }
        else
        {
            _masterReset = false;
        }
    }

    public byte Status
    {
        get
        {
            if (_masterReset) return 0;
            byte s = 0;
            if (_rdrFull) s |= StatRdrf;
            if (!_tdrFull) s |= StatTdre;
            if (Overrun) s |= StatOvrn;
            if (InterruptRequest) s |= StatIrq;
            return s;
        }
    }

    public void WriteData(byte v)
    {
        _tdr = v;
        _tdrFull = true;
    }

    public byte ReadData()
    {
        if (_overrunPending)
        {
            _overrunPending = false;
            Overrun = true;             // RDRF stays: the next read gets the same byte and ends the overrun
            return _rdr;
        }
        _rdrFull = false;
        Overrun = false;
        return _rdr;
    }

    private bool RxInterruptEnabled => (Control & 0x80) != 0;
    private bool TxInterruptEnabled => (Control & 0x60) == 0x20;

    /// <summary>The /IRQ output (to INT on the aZ80 bus).</summary>
    public bool InterruptRequest =>
        !_masterReset && ((RxInterruptEnabled && (_rdrFull || Overrun)) || (TxInterruptEnabled && !_tdrFull));

    /// <summary>RTS output asserted (control bits 6..5 not 10).</summary>
    public bool Rts => (Control & 0x60) != 0x40;

    /// <summary>CPU clock states per bit: the divide ratio of control bits 1..0.</summary>
    public int BitStates => (Control & 0x03) switch { 0 => 1, 1 => 16, _ => 64 };

    /// <summary>CPU clock states per character: start bit, 7/8 data bits, parity, 1/2 stop bits.</summary>
    public long CharacterStates
    {
        get
        {
            int ws = (Control >> 2) & 7;
            int bits = ws switch
            {
                0 or 1 => 1 + 7 + 1 + 2,
                2 or 3 => 1 + 7 + 1 + 1,
                4 => 1 + 8 + 2,
                5 => 1 + 8 + 1,
                _ => 1 + 8 + 1 + 1,
            };
            return (long)BitStates * bits;
        }
    }

    /// <summary>Advances the ACIA by <paramref name="states"/> CPU clock states.</summary>
    public void Tick(long states)
    {
        if (_masterReset) return;

        if (_txRemaining > 0)
        {
            _txRemaining -= states;
            if (_txRemaining <= 0)
            {
                _txRemaining = 0;
                Transmitted?.Invoke(_tsr);
            }
        }
        if (_txRemaining == 0 && _tdrFull)
        {
            _tsr = _tdr;
            _tdrFull = false;
            _txRemaining = Math.Max(1, CharacterStates);
        }

        if (_rxRemaining > 0)
        {
            _rxRemaining -= states;
            if (_rxRemaining <= 0)
            {
                _rxRemaining = 0;
                byte b = _input.Dequeue();
                if (_rdrFull) { if (!Overrun) _overrunPending = true; }   // the byte is lost, RDR keeps the old one
                else
                {
                    _rdr = b;
                    _rdrFull = true;
                }
            }
        }
        if (_rxRemaining == 0 && _input.Count > 0 && (!HostFlowControl || !_rdrFull))
            _rxRemaining = Math.Max(1, CharacterStates);
    }
}
