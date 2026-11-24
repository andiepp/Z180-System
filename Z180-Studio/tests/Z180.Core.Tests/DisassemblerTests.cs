using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Cpu;

namespace Z180.Core.Tests;

public class DisassemblerTests(ITestOutputHelper output)
{
    private static Instruction Dis(params byte[] code) => Disassembler.Decode(a => a < code.Length ? code[a] : (byte)0, 0);

    [Theory]
    [InlineData("LD A,(IX+05h)", "DD7E05")]
    [InlineData("LD (IY-02h),0FFh", "FD36FEFF")]
    [InlineData("MLT BC", "ED4C")]
    [InlineData("IN0 A,(0C4h)", "ED38C4")]
    [InlineData("OUT0 (0C6h),B", "ED01C6")]
    [InlineData("TSTIO (0Fh)", "ED740F")]
    [InlineData("OTIMR", "ED93")]
    [InlineData("SET 7,(IX+01h)", "DDCB01FE")]
    [InlineData("RST 30h", "F7")]
    [InlineData("JR 0000h", "18FE")]
    [InlineData("DB 0DDh", "DD24")]   // INC IXH: TRAP on the Z180
    [InlineData("DB 0EDh", "ED54")]
    [InlineData("DB 0CBh", "CB30")]   // SLL
    public void Decodes_z180_mnemonics(string text, string hex)
    {
        Assert.Equal(text, Dis(Convert.FromHexString(hex)).Text);
    }

    [Fact]
    public void Calls_and_targets_are_marked()
    {
        var call = Dis(0xCD, 0x34, 0x12);
        Assert.True(call.IsCall);
        Assert.Equal((ushort?)0x1234, call.Target);
        Assert.Equal(3, call.Length);
        Assert.Equal("CALL main", Disassembler.Decode(a => new byte[] { 0xCD, 0x00, 0x80 }[a], 0, a => a == 0x8000 ? "main" : null).Text);
        Assert.False(Dis(0xC3, 0, 0).IsCall);
    }

    /// <summary>
    /// Every defined opcode of every page is disassembled, reassembled with zmac --z180 and must give
    /// the same bytes; every undefined one must show as DB and TRAP in the CPU core.
    /// </summary>
    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task All_defined_opcodes_reassemble_to_the_same_bytes()
    {
        var cases = new List<byte[]>();
        for (int op = 0; op < 256; op++)
        {
            if (op is 0xCB or 0xDD or 0xED or 0xFD) continue;
            cases.Add(new byte[] { (byte)op, 0x34, 0x12 });
        }
        for (int op = 0; op < 256; op++) cases.Add(new byte[] { 0xCB, (byte)op });
        for (int op = 0; op < 256; op++) cases.Add(new byte[] { 0xED, (byte)op, 0x56, 0x34 });
        foreach (byte prefix in new byte[] { 0xDD, 0xFD })
        {
            for (int op = 0; op < 256; op++)
                if (op != 0xCB) cases.Add(new byte[] { prefix, (byte)op, 0x85, 0x12, 0x34 });
            for (int op = 0; op < 256; op++) cases.Add(new byte[] { prefix, 0xCB, 0x07, (byte)op });
        }

        var src = new StringBuilder("  .ORG 0\n");
        var expected = new List<byte>();
        int defined = 0, undefined = 0;
        foreach (var code in cases)
        {
            ushort at = (ushort)expected.Count;
            var ins = Disassembler.Decode(a => (ushort)(a - at) < code.Length ? code[a - at] : (byte)0, at);
            if (!ins.Defined)
            {
                undefined++;
                Assert.True(Traps(code), $"{Convert.ToHexString(code)} shown as DB but executes on the Z180");
                continue;
            }
            defined++;
            // zmac 18oct2022 rejects these valid Z180 forms
            if (ins.Text is "MLT SP" or "IN (C)") continue;
            // ED 63 / ED 6B are LD (nn),HL / LD HL,(nn): zmac picks the shorter 22h / 2Ah encoding
            if (code[0] == 0xED && code[1] is 0x63 or 0x6B) continue;
            Assert.False(Traps(code), $"{Convert.ToHexString(code)} = {ins.Text} traps in the core");
            // relative jumps: the displacement must survive reassembly at the same address
            src.Append("  ").Append(ins.Text).Append('\n');
            expected.AddRange(code.Take(ins.Length));
        }
        output.WriteLine($"{defined} defined, {undefined} undefined (TRAP)");

        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "dis-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "all.z");
        File.WriteAllText(file, src.ToString());
        var r = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file));
        foreach (var m in r.Messages.Take(20)) output.WriteLine(m.ToString());
        Assert.True(r.Success);
        byte[] assembled = r.Image.SelectMany(s => s.Data).ToArray();
        for (int i = 0; i < expected.Count; i++)
            Assert.True(expected[i] == assembled[i], $"byte {i:X4}: expected {expected[i]:X2}, zmac {assembled[i]:X2} ({r.Map.Locate((ushort)i)})");
        Assert.Equal(expected.Count, assembled.Length);
    }

    private static bool Traps(byte[] code)
    {
        var bus = new TestBus();
        bus.Load(0x8000, code);
        var cpu = new Z180Cpu(bus) { PC = 0x8000, SP = 0xF000, Itc = 0 };
        cpu.Step();
        return (cpu.Itc & Z180Cpu.ItcTrap) != 0;
    }
}
