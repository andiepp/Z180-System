using Z180.Core.Cpu;

namespace Z180.Core.Tests;

/// <summary>Flat 64 KB memory and a port map for CPU tests.</summary>
internal sealed class TestBus : IZ180Bus
{
    public readonly byte[] Memory = new byte[65536];
    public readonly byte[] Ports = new byte[65536];
    public readonly List<(ushort Port, byte Value)> Outputs = new();
    public readonly List<ushort> InPorts = new();
    public int Fetches;

    public byte Fetch(ushort address) { Fetches++; return Memory[address]; }
    public byte Read(ushort address) => Memory[address];
    public void Write(ushort address, byte value) => Memory[address] = value;
    public byte In(ushort port) { InPorts.Add(port); return Ports[port]; }
    public void Out(ushort port, byte value) { Outputs.Add((port, value)); Ports[port] = value; }

    public void Load(ushort address, params byte[] bytes) => bytes.CopyTo(Memory, address);
}
