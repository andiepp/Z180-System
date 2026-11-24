using Z180.Core.Cpu;

namespace Z180.Core.Machine;

/// <summary>What the Z8S180 sees outside the chip: 1 MB physical memory and 64K I/O ports.</summary>
public interface IPhysicalBus
{
    byte ReadMemory(int address);
    void WriteMemory(int address, byte value);
    byte ReadIo(ushort port);
    void WriteIo(ushort port, byte value);
}

/// <summary>
/// The Z8S180 chip: CPU core, MMU, internal I/O block (relocatable with ICR), two ASCI channels,
/// two PRT timers, FRC, CSI/O, wait state generator, refresh and the clock divider/multiplier.
/// DMA registers are stored but transfers are not performed yet.
/// </summary>
public sealed class Z180Chip : IZ180Bus
{
    private readonly IPhysicalBus _bus;
    private readonly int[] _pageOffset = new int[16];
    private readonly byte[] _dma = new byte[0x12];   // SAR0..DMODE (20h..31h)
    private int _waits;
    private int _refreshPhase;

    public Z180Chip(IPhysicalBus bus, double xtalHz = 18_432_000)
    {
        _bus = bus;
        XtalHz = xtalHz;
        Cpu = new Z180Cpu(this);
        Cpu.InternalInterrupt = PendingInternalInterrupt;
        Reset();
    }

    public Z180Cpu Cpu { get; }
    public Asci Asci0 { get; } = new(0);
    public Asci Asci1 { get; } = new(1);
    public Prt Prt { get; } = new();

    public double XtalHz { get; }

    // internal registers
    public byte Icr, Cbar, Cbr, Bbr, Dcntl, Ccr, Cmr, Omcr, Rcr, Cntr, Trdr;

    /// <summary>CSI/O transfer: byte sent, byte received (SPI on the SC126: SD card). Default: nothing attached.</summary>
    public Func<byte, byte>? CsioTransfer { get; set; }

    /// <summary>Clock states since reset, including wait states and refresh.</summary>
    public long States { get; private set; }

    /// <summary>Time since reset in units of 1/(2 * XTAL); independent of clock divider changes.</summary>
    public long TimeUnits { get; private set; }

    public double Seconds => TimeUnits / (2 * XtalHz);

    /// <summary>CPU clock phi in Hz from XTAL, CCR bit 7 (divide by 1) and CMR bit 7 (multiply by 2).</summary>
    public double PhiHz => XtalHz * UnitsPerSecondFactor;

    private double UnitsPerSecondFactor => ((Cmr & 0x80) != 0 ? 2.0 : 1.0) / ((Ccr & 0x80) != 0 ? 1.0 : 2.0);

    /// <summary>Time units (1/(2*XTAL)) per phi state.</summary>
    private int UnitsPerState => (int)(2 / UnitsPerSecondFactor);

    public int InternalBase => Icr & 0xC0;

    public void Reset()
    {
        Cpu.Reset();
        Asci0.Reset();
        Asci1.Reset();
        Prt.Reset();
        Icr = 0x00;
        Cbar = 0xF0; Cbr = 0; Bbr = 0;
        Dcntl = 0xF0;
        Ccr = 0x00; Cmr = 0x00;
        Omcr = 0xFF;
        Rcr = 0xC0;
        Cntr = 0x07; Trdr = 0;
        Array.Clear(_dma);
        UpdateMmu();
    }

    /// <summary>Executes one instruction (or interrupt / halt cycle) and advances the on-chip peripherals.</summary>
    public int Step()
    {
        _waits = 0;
        int s = Cpu.Step() + _waits;
        if ((Rcr & 0x80) != 0)
        {
            int interval = 10 << (Rcr & 0x03);
            _refreshPhase += s;
            while (_refreshPhase >= interval)
            {
                _refreshPhase -= interval;
                s += (Rcr & 0x40) != 0 ? 3 : 2;
            }
        }
        States += s;
        TimeUnits += (long)s * UnitsPerState;
        Asci0.Tick(s);
        Asci1.Tick(s);
        Prt.Tick(s);
        return s;
    }

    // ---- MMU ------------------------------------------------------------------------------

    private void UpdateMmu()
    {
        int ca = Cbar >> 4, ba = Cbar & 0x0F;
        for (int page = 0; page < 16; page++)
        {
            if (page >= ca) _pageOffset[page] = Cbr << 12;
            else if (page >= ba) _pageOffset[page] = Bbr << 12;
            else _pageOffset[page] = 0;
        }
    }

    /// <summary>Physical (20-bit) address of a logical address under the current MMU setting.</summary>
    public int Translate(ushort logical) => (logical + _pageOffset[logical >> 12]) & 0xFFFFF;

    // ---- IZ180Bus (logical side, used by the CPU) -------------------------------------------

    private int MemoryWaits => Dcntl >> 6;

    public byte Fetch(ushort address)
    {
        _waits += MemoryWaits;
        return _bus.ReadMemory(Translate(address));
    }

    public byte Read(ushort address)
    {
        _waits += MemoryWaits;
        return _bus.ReadMemory(Translate(address));
    }

    public void Write(ushort address, byte value)
    {
        _waits += MemoryWaits;
        _bus.WriteMemory(Translate(address), value);
    }

    /// <summary>Reads memory without wait states or side effects (debugger view).</summary>
    public byte Peek(ushort logical) => _bus.ReadMemory(Translate(logical));

    public void Poke(ushort logical, byte value) => _bus.WriteMemory(Translate(logical), value);

    private bool IsInternal(ushort port) => (port & 0xFFC0) == InternalBase;

    public byte In(ushort port)
    {
        if (IsInternal(port)) return ReadInternal(port & 0x3F);
        _waits += ((Dcntl >> 4) & 3) + 1;
        return _bus.ReadIo(port);
    }

    public void Out(ushort port, byte value)
    {
        if (IsInternal(port)) { WriteInternal(port & 0x3F, value); return; }
        _waits += ((Dcntl >> 4) & 3) + 1;
        _bus.WriteIo(port, value);
    }

    // ---- internal I/O ---------------------------------------------------------------------

    public byte ReadInternal(int reg)
    {
        switch (reg)
        {
            case 0x00: return Asci0.Cntla;
            case 0x01: return Asci1.Cntla;
            case 0x02: return Asci0.CntlbRead;
            case 0x03: return Asci1.CntlbRead;
            case 0x04: return Asci0.Stat;
            case 0x05: return Asci1.Stat;
            case 0x06: case 0x07: return 0xFF;   // TDR write only
            case 0x08: return Asci0.ReadRdr();
            case 0x09: return Asci1.ReadRdr();
            case 0x0A: return Cntr;
            case 0x0B: Cntr &= 0x7F; return Trdr;   // reading TRDR clears EF
            case 0x0C: return Prt.ReadTmdr(0, false);
            case 0x0D: return Prt.ReadTmdr(0, true);
            case 0x0E: return Prt.ReadRldr(0, false);
            case 0x0F: return Prt.ReadRldr(0, true);
            case 0x10: return Prt.ReadTcr();
            case 0x12: return Asci0.Asext;
            case 0x13: return Asci1.Asext;
            case 0x14: return Prt.ReadTmdr(1, false);
            case 0x15: return Prt.ReadTmdr(1, true);
            case 0x16: return Prt.ReadRldr(1, false);
            case 0x17: return Prt.ReadRldr(1, true);
            case 0x18: return Prt.Frc;
            case 0x1A: return (byte)Asci0.Astc;
            case 0x1B: return (byte)(Asci0.Astc >> 8);
            case 0x1C: return (byte)Asci1.Astc;
            case 0x1D: return (byte)(Asci1.Astc >> 8);
            case 0x1E: return (byte)((Cmr & 0xC0) | 0x3F);
            case 0x1F: return Ccr;
            case >= 0x20 and <= 0x31: return _dma[reg - 0x20];
            case 0x32: return Dcntl;
            case 0x33: return Cpu.IL;
            case 0x34: return (byte)(Cpu.Itc | 0x38);
            case 0x36: return (byte)(Rcr | 0x3C);
            case 0x38: return Cbr;
            case 0x39: return Bbr;
            case 0x3A: return Cbar;
            case 0x3E: return (byte)((Omcr & 0xA0) | 0x5F);
            case 0x3F: return (byte)(Icr | 0x1F);
            default: return 0xFF;
        }
    }

    public void WriteInternal(int reg, byte v)
    {
        switch (reg)
        {
            case 0x00: Asci0.WriteCntla(v); break;
            case 0x01: Asci1.WriteCntla(v); break;
            case 0x02: Asci0.Cntlb = v; break;
            case 0x03: Asci1.Cntlb = v; break;
            case 0x04: Asci0.Stat = v; break;
            case 0x05: Asci1.Stat = v; break;
            case 0x06: Asci0.WriteTdr(v); break;
            case 0x07: Asci1.WriteTdr(v); break;
            case 0x0A: WriteCntr(v); break;
            case 0x0B: Trdr = v; Cntr &= 0x7F; break;
            case 0x0C: Prt.WriteTmdr(0, false, v); break;
            case 0x0D: Prt.WriteTmdr(0, true, v); break;
            case 0x0E: Prt.WriteRldr(0, false, v); break;
            case 0x0F: Prt.WriteRldr(0, true, v); break;
            case 0x10: Prt.WriteTcr(v); break;
            case 0x12: Asci0.Asext = v; break;
            case 0x13: Asci1.Asext = v; break;
            case 0x14: Prt.WriteTmdr(1, false, v); break;
            case 0x15: Prt.WriteTmdr(1, true, v); break;
            case 0x16: Prt.WriteRldr(1, false, v); break;
            case 0x17: Prt.WriteRldr(1, true, v); break;
            case 0x1A: Asci0.Astc = (ushort)((Asci0.Astc & 0xFF00) | v); break;
            case 0x1B: Asci0.Astc = (ushort)(v << 8 | (Asci0.Astc & 0xFF)); break;
            case 0x1C: Asci1.Astc = (ushort)((Asci1.Astc & 0xFF00) | v); break;
            case 0x1D: Asci1.Astc = (ushort)(v << 8 | (Asci1.Astc & 0xFF)); break;
            case 0x1E: Cmr = (byte)(v & 0xC0); break;
            case 0x1F: Ccr = v; break;
            case >= 0x20 and <= 0x31: _dma[reg - 0x20] = v; break;
            case 0x32: Dcntl = v; break;
            case 0x33: Cpu.IL = (byte)(v & 0xE0); break;
            case 0x34: Cpu.WriteItc(v); break;
            case 0x36: Rcr = v; break;
            case 0x38: Cbr = v; UpdateMmu(); break;
            case 0x39: Bbr = v; UpdateMmu(); break;
            case 0x3A: Cbar = v; UpdateMmu(); break;
            case 0x3E: Omcr = v; break;
            case 0x3F: Icr = v; break;
        }
    }

    private void WriteCntr(byte v)
    {
        // EF is read-only; a write with TE or RE starts a transfer which (simplified) completes at once
        Cntr = (byte)((Cntr & 0x80) | (v & 0x77));
        if ((v & 0x30) != 0)
        {
            byte received = CsioTransfer?.Invoke(Trdr) ?? 0xFF;
            if ((v & 0x20) != 0) Trdr = received;
            Cntr = (byte)((Cntr & ~0x30) | 0x80);
        }
    }

    // ---- interrupts -----------------------------------------------------------------------

    /// <summary>INT1/INT2 external inputs (not connected on the SC126; usable by tests).</summary>
    public bool Int1Request, Int2Request;

    private int PendingInternalInterrupt()
    {
        byte itc = Cpu.Itc;
        if (Int1Request && (itc & Z180Cpu.ItcIte1) != 0) return 0x00;
        if (Int2Request && (itc & Z180Cpu.ItcIte2) != 0) return 0x02;
        if (Prt.InterruptRequest(0)) return 0x04;
        if (Prt.InterruptRequest(1)) return 0x06;
        if ((Cntr & 0xC0) == 0xC0) return 0x0C;
        if (Asci0.InterruptRequest) return 0x0E;
        if (Asci1.InterruptRequest) return 0x10;
        return -1;
    }
}
