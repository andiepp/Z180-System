using Z180.Core.Cpu;

namespace Z180.Core.Machine;

/// <summary>The computers Z180 Studio works with.</summary>
public enum SystemKind
{
    /// <summary>SC126 Z180 motherboard with SCM 1.3.1 (serial A, 115200 baud).</summary>
    Sc126,

    /// <summary>aZ80 (Attraktor) Z80 system with SCM 1.0.0 R1 + EfexMon (6850 ACIA, 57600 baud).</summary>
    Az80,
}

/// <summary>What the IDE needs to know about a system: CPU, clock, console link, LEDs, ROM image.</summary>
public sealed record SystemProfile
{
    public required SystemKind Kind { get; init; }
    public required string Name { get; init; }
    public required string ShortName { get; init; }
    public required CpuModel Cpu { get; init; }
    public required double ClockHz { get; init; }
    public required int Baud { get; init; }
    public required string DefaultPort { get; init; }
    public required byte LedPort { get; init; }

    /// <summary>ROM image (Intel HEX) in the roms folder of the installation.</summary>
    public required string RomFile { get; init; }

    /// <summary>The USB adapter's DTR line resets the board (SC126 mod); otherwise only the reset button does.</summary>
    public required bool ResetLine { get; init; }

    public static readonly SystemProfile Sc126 = new()
    {
        Kind = SystemKind.Sc126,
        Name = "SC126 (Z180)",
        ShortName = "SC126",
        Cpu = CpuModel.Z180,
        ClockHz = 18_432_000,
        Baud = 115200,
        DefaultPort = "COM30",
        LedPort = Sc126Board.LedPort,
        RomFile = "SCM-S6-2022-10-16-Monitor-v131-BIOS-v131-SC126.hex",
        ResetLine = true,
    };

    public static readonly SystemProfile Az80 = new()
    {
        Kind = SystemKind.Az80,
        Name = "aZ80 (Z80)",
        ShortName = "aZ80",
        Cpu = CpuModel.Z80,
        ClockHz = Az80Board.ClockHz,
        Baud = 57600,
        DefaultPort = "COM33",
        LedPort = Az80Board.DioPort,
        RomFile = "SCM-100-R1-aZ80-EfexMon11.hex",
        ResetLine = false,
    };

    public static IReadOnlyList<SystemProfile> All { get; } = [Sc126, Az80];

    public static SystemProfile Of(SystemKind kind) => kind == SystemKind.Az80 ? Az80 : Sc126;

    public override string ToString() => Name;
}

/// <summary>A simulated computer the simulator session runs: CPU, memory, console serial port, LEDs.</summary>
public interface ISimMachine
{
    SystemProfile Profile { get; }
    Z180Cpu Cpu { get; }

    /// <summary>Board time since reset in seconds.</summary>
    double Seconds { get; }

    /// <summary>Hardware reset (RAM keeps its contents).</summary>
    void Reset();

    /// <summary>One instruction (or interrupt / halt cycle) and the peripherals; returns the clock states used.</summary>
    int Step();

    /// <summary>Memory as the CPU sees it (logical address), without side effects.</summary>
    byte Peek(ushort address);

    void Poke(ushort address, byte value);

    /// <summary>Host to the console serial port.</summary>
    void ConsoleReceive(ReadOnlySpan<byte> data);

    /// <summary>Console serial port to the host.</summary>
    event Action<byte>? ConsoleOutput;

    /// <summary>LED latch as last written.</summary>
    byte Leds { get; }

    /// <summary>LED latch written: value and board time in seconds.</summary>
    event Action<byte, double>? LedsChanged;

    /// <summary>Loads the ROM image (Intel HEX).</summary>
    void LoadRom(string hexText);
}
