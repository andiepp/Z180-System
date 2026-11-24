using Z180.Core.Cpu;

namespace Z180.Core.Machine;

/// <summary>
/// The aZ80 (Attraktor e.V.) Z80 system: Z80 at 3.6864 MHz, 16 KB ROM at 0000h-3FFFh (SCM 1.0.0 R1
/// in 0000h-1FFFh, EfexMon in 2000h-3FFFh), nothing at 4000h-7FFFh, 32 KB RAM at 8000h-FFFFh,
/// 6850 ACIA at 80h/81h (decoded 10xxxxxA: 80h-BFh) with its IRQ on INT, the Digital I/O card at
/// port 00h (decoded 0000xx00: LEDs on write, buttons on read). No wait states.
/// </summary>
public sealed class Az80Board : ISimMachine, IZ180Bus
{
    public const double ClockHz = 3_686_400;
    public const int RomSize = 0x4000, RamStart = 0x8000;
    public const byte DioPort = 0x00, AciaBase = 0x80;

    private readonly byte[] _rom = new byte[RomSize];
    private byte _lastBus = 0xFF;

    public Az80Board()
    {
        Array.Fill(_rom, (byte)0xFF);
        Cpu = new Z180Cpu(this, CpuModel.Z80);
        Cpu.Int0Vector = () => 0xFF;   // nothing drives the bus in the acknowledge cycle (IM 1 ignores it)
        Reset();
    }

    public SystemProfile Profile => SystemProfile.Az80;
    public Z180Cpu Cpu { get; }
    public Acia6850 Acia { get; } = new();
    public byte[] Ram { get; } = new byte[0x8000];
    public byte[] Rom => _rom;

    /// <summary>Clock states since power on.</summary>
    public long States { get; private set; }

    public double Seconds => States / ClockHz;

    /// <summary>LEDs of the Digital I/O card (port 00h, write).</summary>
    public byte Leds { get; private set; }

    /// <summary>Buttons and joystick of the Digital I/O card (port 00h, read; 1 = pressed).</summary>
    public byte Buttons { get; set; }

    public event Action<byte, double>? LedsChanged;

    public event Action<byte>? ConsoleOutput
    {
        add => Acia.Transmitted += value;
        remove => Acia.Transmitted -= value;
    }

    public void LoadRom(string hexText)
    {
        Array.Fill(_rom, (byte)0xFF);
        foreach (var seg in IntelHex.Parse(hexText))
            for (int i = 0; i < seg.Data.Length; i++)
                if (seg.Address + i < RomSize) _rom[seg.Address + i] = seg.Data[i];
    }

    public void Reset()
    {
        Cpu.Reset();
        Acia.Reset();
        Leds = 0;
    }

    public int Step()
    {
        Cpu.Int0Request = Acia.InterruptRequest;
        int s = Cpu.Step();
        States += s;
        Acia.Tick(s);
        return s;
    }

    public void ConsoleReceive(ReadOnlySpan<byte> data) => Acia.Receive(data);

    public byte Peek(ushort address) => address < RomSize ? _rom[address] : address >= RamStart ? Ram[address - RamStart] : _lastBus;

    public void Poke(ushort address, byte value)
    {
        if (address >= RamStart) Ram[address - RamStart] = value;
    }

    // ---- IZ180Bus -----------------------------------------------------------------------------

    public byte Fetch(ushort address) => Read(address);

    public byte Read(ushort address)
    {
        if (address < RomSize) return _lastBus = _rom[address];
        if (address >= RamStart) return _lastBus = Ram[address - RamStart];
        return _lastBus;   // 4000h-7FFFh: nothing answers, the bus still holds the last byte
    }

    public void Write(ushort address, byte value)
    {
        _lastBus = value;
        if (address >= RamStart) Ram[address - RamStart] = value;
    }

    private static bool IsAcia(int p) => (p & 0xC0) == AciaBase;
    private static bool IsDio(int p) => (p & 0xF3) == DioPort;

    public byte In(ushort port)
    {
        int p = port & 0xFF;
        if (IsAcia(p)) return _lastBus = (p & 1) == 0 ? Acia.Status : Acia.ReadData();
        if (IsDio(p)) return _lastBus = Buttons;
        return _lastBus;
    }

    public void Out(ushort port, byte value)
    {
        _lastBus = value;
        int p = port & 0xFF;
        if (IsAcia(p))
        {
            if ((p & 1) == 0) Acia.WriteControl(value); else Acia.WriteData(value);
        }
        else if (IsDio(p))
        {
            Leds = value;
            LedsChanged?.Invoke(value, Seconds);
        }
    }
}
