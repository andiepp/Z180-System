namespace Z180.Core.Machine;

/// <summary>Which flash chip sits at physical address 0 (jumper P3 / the U1-U2 selection).</summary>
public enum BootRom
{
    /// <summary>U1: Small Computer Monitor (P3 removed).</summary>
    Scm,

    /// <summary>U2: RomWBW with CP/M (P3 fitted).</summary>
    RomWbw,
}

/// <summary>
/// The SC126 Z180 motherboard with the RCBus cards of this system: Z8S180 at 18.432 MHz, 512 KB
/// flash (physical 00000h-7FFFFh), 512 KB RAM (80000h-FFFFFh), diagnostic LEDs at port 0Dh,
/// RTC/SPI latch at 0Ch (stub), SC717 PIO at 68h, SC718 CTC at 88h. Ports are decoded on A7..A0.
/// </summary>
public sealed class Sc126Board : IPhysicalBus, ISimMachine
{
    public const int RomSize = 0x80000, RamSize = 0x80000;
    public const byte LedPort = 0x0D, RtcPort = 0x0C, PioBase = 0x68, CtcBase = 0x88;

    private readonly byte[][] _flash = { new byte[RomSize], new byte[RomSize] };
    private readonly DaisyChain _chain = new();
    private byte _lastBus = 0xFF;

    public Sc126Board()
    {
        Array.Fill(_flash[0], (byte)0xFF);
        Array.Fill(_flash[1], (byte)0xFF);
        Chip = new Z180Chip(this);
        _chain.Add(Ctc.InterruptSources);
        _chain.Add(Pio.InterruptSources);
        Chip.Cpu.Int0Vector = _chain.Acknowledge;
        Chip.Cpu.Reti += _chain.Reti;
    }

    public Z180Chip Chip { get; }
    public Z80Pio Pio { get; } = new();
    public Z80Ctc Ctc { get; } = new();
    public byte[] Ram { get; } = new byte[RamSize];

    public BootRom BootRom { get; set; } = BootRom.Scm;

    public byte[] Flash(BootRom rom) => _flash[(int)rom];

    /// <summary>Diagnostic LED latch (port 0Dh).</summary>
    public byte Leds { get; private set; }

    /// <summary>RTC/SPI latch (port 0Ch) as last written.</summary>
    public byte RtcLatch { get; private set; }

    /// <summary>LED latch written: value and board time in seconds.</summary>
    public event Action<byte, double>? LedsChanged;

    /// <summary>Console (ASCI0) output byte.</summary>
    public event Action<byte>? ConsoleOutput
    {
        add => Chip.Asci0.Transmitted += value;
        remove => Chip.Asci0.Transmitted -= value;
    }

    // ---- ISimMachine ------------------------------------------------------------------------

    public SystemProfile Profile => SystemProfile.Sc126;
    public global::Z180.Core.Cpu.Z180Cpu Cpu => Chip.Cpu;
    public double Seconds => Chip.Seconds;
    public byte Peek(ushort address) => Chip.Peek(address);
    public void Poke(ushort address, byte value) => Chip.Poke(address, value);
    public void ConsoleReceive(ReadOnlySpan<byte> data) => Chip.Asci0.Receive(data);
    public void LoadRom(string hexText) => LoadFlash(BootRom.Scm, hexText);

    /// <summary>Loads an Intel HEX image into a flash chip (addresses are physical).</summary>
    public void LoadFlash(BootRom rom, string hexText)
    {
        var flash = _flash[(int)rom];
        Array.Fill(flash, (byte)0xFF);
        foreach (var seg in IntelHex.Parse(hexText))
            seg.Data.CopyTo(flash, seg.Address);
    }

    /// <summary>Hardware reset (the RESET button or the RTS line); RAM keeps its contents.</summary>
    public void Reset()
    {
        Chip.Reset();
        Ctc.Reset();
        Pio.Reset();
        Leds = 0;
    }

    /// <summary>One instruction; returns the clock states used.</summary>
    public int Step()
    {
        Chip.Cpu.Int0Request = _chain.Request;
        int s = Chip.Step();
        Ctc.Tick(s);
        return s;
    }

    /// <summary>Runs until <paramref name="stop"/> returns true or the time limit (board seconds) passes. Returns true if stopped by the condition.</summary>
    public bool RunUntil(Func<bool> stop, double maxSeconds)
    {
        double end = Chip.Seconds + maxSeconds;
        while (Chip.Seconds < end)
        {
            Step();
            if (stop()) return true;
        }
        return false;
    }

    public void RunFor(double seconds) => RunUntil(() => false, seconds);

    // ---- IPhysicalBus -----------------------------------------------------------------------

    public byte ReadMemory(int address) =>
        _lastBus = address < RomSize ? _flash[(int)BootRom][address] : Ram[address - RomSize];

    public void WriteMemory(int address, byte value)
    {
        _lastBus = value;
        if (address >= RomSize) Ram[address - RomSize] = value;
        // flash writes need the program/erase command sequence - not modelled (write protected)
    }

    public byte ReadIo(ushort port)
    {
        int p = port & 0xFF;
        if (p >= PioBase && p < PioBase + 4) return Pio.Read(p - PioBase);
        if (p >= CtcBase && p < CtcBase + 4) return Ctc.Read(p - CtcBase);
        return _lastBus;   // nothing drives the bus: it still holds the last byte (SCM's floating-bus test relies on it)
    }

    public void WriteIo(ushort port, byte value)
    {
        int p = port & 0xFF;
        if (p == LedPort)
        {
            Leds = value;
            LedsChanged?.Invoke(value, Chip.Seconds);
        }
        else if (p == RtcPort) RtcLatch = value;
        else if (p >= PioBase && p < PioBase + 4) Pio.Write(p - PioBase, value);
        else if (p >= CtcBase && p < CtcBase + 4) Ctc.Write(p - CtcBase, value);
    }
}
