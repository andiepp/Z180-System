namespace Z180.Core.Cpu;

/// <summary>
/// The CPU's view of the outside world. Addresses are logical (16 bit); the system model
/// applies the Z180 MMU and counts wait states per access.
/// </summary>
public interface IZ180Bus
{
    /// <summary>Opcode fetch (M1 cycle) - prefix bytes and the opcode itself.</summary>
    byte Fetch(ushort address);

    /// <summary>Memory read (operands, data, stack, displacement bytes).</summary>
    byte Read(ushort address);

    void Write(ushort address, byte value);

    /// <summary>I/O read; the port is the full 16-bit address bus (A15..A8 = B, A or 00).</summary>
    byte In(ushort port);

    void Out(ushort port, byte value);
}

/// <summary>Instruction set the core executes.</summary>
public enum CpuModel
{
    /// <summary>Z8S180: Z180 instructions; undocumented Z80 opcodes cause a TRAP.</summary>
    Z180,

    /// <summary>Zilog Z80 with the undocumented opcodes and flags (used for the Z80 exercisers).</summary>
    Z80,
}
