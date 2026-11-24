using Z180.Core.Build;
using Z180.Core.Cpu;

namespace Z180.Core.Debugging;

/// <summary>CPU registers as seen by the debugger.</summary>
public sealed record CpuRegisters
{
    public ushort AF, BC, DE, HL, AF_, BC_, DE_, HL_, IX, IY, SP, PC;
    public byte I, R;
    public bool IFF1, IFF2;
    public int IM;

    public byte A => (byte)(AF >> 8);
    public byte F => (byte)AF;

    public static CpuRegisters From(Z180Cpu c) => new()
    {
        AF = c.AF, BC = c.BC, DE = c.DE, HL = c.HL,
        AF_ = c.AF_, BC_ = c.BC_, DE_ = c.DE_, HL_ = c.HL_,
        IX = c.IX, IY = c.IY, SP = c.SP, PC = c.PC, I = c.I, R = c.R,
        IFF1 = c.IFF1, IFF2 = c.IFF2, IM = c.IM,
    };

    public void ApplyTo(Z180Cpu c)
    {
        c.AF = AF; c.BC = BC; c.DE = DE; c.HL = HL;
        c.AF_ = AF_; c.BC_ = BC_; c.DE_ = DE_; c.HL_ = HL_;
        c.IX = IX; c.IY = IY; c.SP = SP; c.PC = PC; c.I = I; c.R = R;
        c.IFF1 = IFF1; c.IFF2 = IFF2; c.IM = IM;
    }

    /// <summary>Flags as letters, "-" for clear: S Z Y H X P N C.</summary>
    public static string FlagText(byte f)
    {
        const string names = "SZYHXPNC";
        var chars = new char[8];
        for (int i = 0; i < 8; i++) chars[i] = (f & (0x80 >> i)) != 0 ? names[i] : '-';
        return new string(chars);
    }
}

public enum TargetState { Stopped, Running }

public enum StopReason
{
    None,
    Breakpoint,
    Step,
    Pause,
    /// <summary>Stopped at the first instruction of the program (start with debugging).</summary>
    Entry,
    /// <summary>The CPU fetched an undefined opcode (Z180 TRAP).</summary>
    Trap,
    /// <summary>A step did not finish in time (e.g. an endless loop under step over).</summary>
    Timeout,
    Reset,
    /// <summary>The program returned to the monitor prompt (board target).</summary>
    Exited,
}

/// <summary>
/// What the IDE debugs: the simulator now, the real board (USB or WiFi) in S5. Addresses are logical.
/// </summary>
public interface IDebugTarget : IDisposable
{
    string Name { get; }
    TargetState State { get; }
    StopReason LastStop { get; }

    /// <summary>Line map of the loaded program (used by step out on the board).</summary>
    SourceMap? Map { get; set; }

    /// <summary>Breakpoint addresses (logical). Change them only while stopped or through the methods.</summary>
    IReadOnlyCollection<ushort> Breakpoints { get; }
    void SetBreakpoint(ushort address, bool on);
    void ClearBreakpoints();

    /// <summary>Reset (as the reset button) and wait for the monitor prompt.</summary>
    Task ResetAsync();

    /// <summary>Puts the program into memory (target in the monitor, not running a program).</summary>
    Task LoadAsync(BuildResult build);

    /// <summary>Reset, load and start the program with the monitor's G command; optionally stop at its first instruction.</summary>
    Task StartAsync(BuildResult build, bool stopAtEntry);

    Task<StopReason> ContinueAsync();
    void Pause();
    Task<StopReason> StepInstructionAsync();
    Task<StopReason> StepOverInstructionAsync();
    Task<StopReason> StepOutAsync();
    Task<StopReason> StepLineAsync(SourceMap map, bool over);
    Task<StopReason> RunToAsync(ushort address);

    CpuRegisters ReadRegisters();
    void WriteRegisters(CpuRegisters registers);
    byte[] ReadMemory(ushort address, int count);
    void WriteMemory(ushort address, ReadOnlySpan<byte> data);

    /// <summary>Bytes typed into the console.</summary>
    void SendConsole(ReadOnlySpan<byte> data);

    /// <summary>Console output from the target (raised on a background thread).</summary>
    event Action<byte[]>? ConsoleOutput;

    /// <summary>State changed (raised on a background thread).</summary>
    event Action<TargetState, StopReason>? StateChanged;
}
