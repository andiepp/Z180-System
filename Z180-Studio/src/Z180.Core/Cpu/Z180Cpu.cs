namespace Z180.Core.Cpu;

/// <summary>
/// Z8S180 CPU core: Z80 instruction set with exact documented and undocumented flags, the Z180
/// additions (IN0, OUT0, TST, TSTIO, MLT, OTIM/OTDM(R), SLP), TRAP on undefined opcodes and the
/// Z180 interrupt structure (NMI, INT0 modes 0/1/2, vectored INT1/INT2 and internal sources).
/// States are the Z180 values of the user manual (UM005004, instruction summary) without wait states.
/// </summary>
public sealed partial class Z180Cpu
{
    // flag bits
    public const byte FlagS = 0x80, FlagZ = 0x40, FlagY = 0x20, FlagH = 0x10, FlagX = 0x08, FlagP = 0x04, FlagN = 0x02, FlagC = 0x01;

    // ITC bits
    public const byte ItcTrap = 0x80, ItcUfo = 0x40, ItcIte2 = 0x04, ItcIte1 = 0x02, ItcIte0 = 0x01;

    private readonly IZ180Bus _bus;

    public Z180Cpu(IZ180Bus bus, CpuModel model = CpuModel.Z180)
    {
        _bus = bus;
        Model = model;
        Reset();
    }

    /// <summary>Instruction set and clock states: Z180 (UM005004) or Z80 (Zilog UM0080).</summary>
    public CpuModel Model
    {
        get => _model;
        set
        {
            _model = value;
            _t = value == CpuModel.Z180 ? Z180Timing : Z80Timing;
        }
    }

    private CpuModel _model;
    private Timing _t = Z180Timing;

    // ---- registers --------------------------------------------------------------------------
    public byte A, F, B, C, D, E, H, L;
    public ushort AF_, BC_, DE_, HL_;   // alternate set
    public ushort IX, IY, SP, PC;
    public byte I, R;
    /// <summary>Internal MEMPTR register (WZ); it shows in undocumented flags only.</summary>
    public ushort WZ;
    public bool IFF1, IFF2;
    public int IM;

    /// <summary>Interrupt vector low register IL (bits 7..5).</summary>
    public byte IL;

    /// <summary>INT/TRAP control register ITC: TRAP, UFO, ITE2..ITE0 (reset 01h).</summary>
    public byte Itc;

    /// <summary>HALT executed, waiting for an interrupt.</summary>
    public bool Halted;

    /// <summary>SLP executed, waiting for an interrupt.</summary>
    public bool Sleeping;

    /// <summary>Total clock states executed (without wait states).</summary>
    public long States;

    /// <summary>Instructions executed.</summary>
    public long Instructions;

    public ushort AF { get => (ushort)(A << 8 | F); set { A = (byte)(value >> 8); F = (byte)value; } }
    public ushort BC { get => (ushort)(B << 8 | C); set { B = (byte)(value >> 8); C = (byte)value; } }
    public ushort DE { get => (ushort)(D << 8 | E); set { D = (byte)(value >> 8); E = (byte)value; } }
    public ushort HL { get => (ushort)(H << 8 | L); set { H = (byte)(value >> 8); L = (byte)value; } }

    // ---- interrupt inputs -------------------------------------------------------------------

    /// <summary>Set by the system on a falling NMI edge; cleared when the NMI is accepted.</summary>
    public bool NmiRequest;

    /// <summary>Level of the external INT0 input (true = asserted).</summary>
    public bool Int0Request;

    /// <summary>Byte the interrupting device puts on the data bus during the INT0 acknowledge (mode 0 and 2).</summary>
    public Func<byte>? Int0Vector;

    /// <summary>
    /// Highest-priority pending INT1/INT2/internal source as its fixed vector bits (00h INT1, 02h INT2,
    /// 04h PRT0, 06h PRT1, 08h DMA0, 0Ah DMA1, 0Ch CSIO, 0Eh ASCI0, 10h ASCI1), or -1. The system applies
    /// ITE1/ITE2 and the per-source enables.
    /// </summary>
    public Func<int>? InternalInterrupt;

    /// <summary>Raised when an interrupt is accepted: the vector source (-1 NMI, -2 INT0, -3 TRAP, else the internal vector).</summary>
    public event Action<int>? InterruptAccepted;

    /// <summary>Raised when RETI executes (Z80 peripherals end their interrupt service on it).</summary>
    public event Action? Reti;

    private bool _afterEi;  // interrupts are not sampled at the end of EI/DI
    private int _idx;       // 0 = HL, 1 = IX, 2 = IY for the current instruction
    private ushort _opStart; // address of the first byte of the current instruction

    public void Reset()
    {
        PC = 0; I = 0; R = 0; IM = 0; IFF1 = IFF2 = false;
        IL = 0; Itc = ItcIte0;
        AF = 0xFFFF; SP = 0xFFFF;
        Halted = Sleeping = false;
        _afterEi = false;
        NmiRequest = false;
    }

    /// <summary>Executes one instruction (or accepts one interrupt, or idles 3 states while halted). Returns the states used.</summary>
    public int Step()
    {
        long start = States;
        if (!AcceptInterrupt())
        {
            if (Halted || Sleeping)
            {
                IncR();
                States += _t.HaltIdle;
            }
            else
            {
                _afterEi = false;
                Execute();
                Instructions++;
            }
        }
        return (int)(States - start);
    }

    // ---- interrupts -------------------------------------------------------------------------

    private bool AcceptInterrupt()
    {
        if (NmiRequest)
        {
            NmiRequest = false;
            LeaveHalt();
            IFF2 = IFF1; IFF1 = false;
            IncR();
            Push(PC);
            PC = 0x0066; WZ = PC;
            States += 11;
            InterruptAccepted?.Invoke(-1);
            return true;
        }
        if (!IFF1 || _afterEi)
        {
            _afterEi = false;
            return false;
        }
        if (Int0Request && (Itc & ItcIte0) != 0)
        {
            LeaveHalt();
            IFF1 = IFF2 = false;
            IncR();
            byte data = Int0Vector?.Invoke() ?? 0xFF;
            switch (IM)
            {
                case 0:
                    // a RST instruction on the bus (anything else is treated as RST 38h)
                    Push(PC);
                    PC = (data & 0xC7) == 0xC7 ? (ushort)(data & 0x38) : (ushort)0x38;
                    States += 13;
                    break;
                case 1:
                    Push(PC);
                    PC = 0x38;
                    States += 13;
                    break;
                default:
                    Push(PC);
                    PC = ReadWord((ushort)(I << 8 | data));
                    States += 19;
                    break;
            }
            WZ = PC;
            InterruptAccepted?.Invoke(-2);
            return true;
        }
        int vector = InternalInterrupt?.Invoke() ?? -1;
        if (vector >= 0)
        {
            LeaveHalt();
            IFF1 = IFF2 = false;
            IncR();
            Push(PC);
            PC = ReadWord((ushort)(I << 8 | (IL & 0xE0) | (vector & 0x1F)));
            WZ = PC;
            States += 19;
            InterruptAccepted?.Invoke(vector);
            return true;
        }
        return false;
    }

    private void LeaveHalt()
    {
        Halted = false;
        Sleeping = false;
    }

    /// <summary>Undefined opcode: TRAP bit, UFO, stack the PC and restart at logical 0000h.</summary>
    private void Trap(bool thirdByte)
    {
        Itc = (byte)(Itc | ItcTrap);
        Itc = thirdByte ? (byte)(Itc | ItcUfo) : (byte)(Itc & ~ItcUfo);
        Push((ushort)(_opStart + (thirdByte ? 2 : 1)));
        PC = 0; WZ = 0;
        States += 11;
        InterruptAccepted?.Invoke(-3);
    }

    /// <summary>Write to ITC from I/O: TRAP can only be cleared, UFO is read-only.</summary>
    public void WriteItc(byte value)
    {
        byte trap = (byte)(Itc & ItcTrap & value);
        Itc = (byte)(trap | (Itc & ItcUfo) | (value & 0x07));
    }

    // ---- bus helpers ------------------------------------------------------------------------

    private void IncR() => R = (byte)((R & 0x80) | ((R + 1) & 0x7F));

    private byte FetchOp()
    {
        IncR();
        return _bus.Fetch(PC++);
    }

    private byte FetchByte() => _bus.Read(PC++);

    private ushort FetchWord()
    {
        byte lo = _bus.Read(PC++);
        byte hi = _bus.Read(PC++);
        return (ushort)(hi << 8 | lo);
    }

    private byte Read(ushort a) => _bus.Read(a);

    private void Write(ushort a, byte v) => _bus.Write(a, v);

    private ushort ReadWord(ushort a) => (ushort)(_bus.Read(a) | _bus.Read((ushort)(a + 1)) << 8);

    private void WriteWord(ushort a, ushort v)
    {
        _bus.Write(a, (byte)v);
        _bus.Write((ushort)(a + 1), (byte)(v >> 8));
    }

    private void Push(ushort v)
    {
        SP--; _bus.Write(SP, (byte)(v >> 8));
        SP--; _bus.Write(SP, (byte)v);
    }

    private ushort Pop()
    {
        byte lo = _bus.Read(SP++);
        byte hi = _bus.Read(SP++);
        return (ushort)(hi << 8 | lo);
    }

    // ---- flag tables ------------------------------------------------------------------------

    private static readonly byte[] Sz53 = new byte[256];
    private static readonly byte[] Sz53P = new byte[256];
    private static readonly byte[] Parity = new byte[256];

    static Z180Cpu()
    {
        for (int i = 0; i < 256; i++)
        {
            int bits = System.Numerics.BitOperations.PopCount((uint)i);
            Parity[i] = (bits & 1) == 0 ? FlagP : (byte)0;
            Sz53[i] = (byte)((i & (FlagS | FlagY | FlagX)) | (i == 0 ? FlagZ : 0));
            Sz53P[i] = (byte)(Sz53[i] | Parity[i]);
        }
        BuildTimingTables();
    }
}
