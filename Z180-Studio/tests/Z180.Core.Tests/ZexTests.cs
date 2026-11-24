using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;
using Z180.Core.Cpu;

namespace Z180.Core.Tests;

/// <summary>
/// Frank D. Cringle's Z80 instruction exercisers (zex/README.md), run under a minimal CP/M
/// (BDOS functions 2 and 9). They take minutes: run with --filter Category=Long.
/// </summary>
[Trait("Category", "Long")]
public class ZexTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("zexdoc.com")]
    [InlineData("zexall.com")]
    public void Exerciser_reports_no_errors(string file)
    {
        string text = RunCpm(Path.Combine(AppContext.BaseDirectory, "zex", file), out long instructions, out TimeSpan time);
        output.WriteLine(text);
        output.WriteLine($"{instructions:N0} instructions in {time.TotalSeconds:F1} s ({instructions / time.TotalSeconds / 1e6:F0} M/s)");
        Assert.Contains("Tests complete", text);
        Assert.DoesNotContain("ERROR", text);
    }

    internal static string RunCpm(string path, out long instructions, out TimeSpan time)
    {
        var bus = new TestBus();
        bus.Load(0x100, File.ReadAllBytes(path));
        bus.Memory[0x0005] = 0xC9;                 // BDOS entry: RET (intercepted below)
        bus.Memory[0x0006] = 0x00;                 // top of TPA = F000h (zex sets SP from here)
        bus.Memory[0x0007] = 0xF0;
        var cpu = new Z180Cpu(bus, CpuModel.Z80) { PC = 0x100, SP = 0xF000 };
        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (cpu.PC == 0x0005)
            {
                if (cpu.C == 2) sb.Append((char)cpu.E);
                else if (cpu.C == 9)
                    for (ushort a = cpu.DE; bus.Memory[a] != '$'; a++) sb.Append((char)bus.Memory[a]);
            }
            else if (cpu.PC == 0x0000)
            {
                break;
            }
            cpu.Step();
        }
        time = sw.Elapsed;
        instructions = cpu.Instructions;
        return sb.ToString();
    }
}
