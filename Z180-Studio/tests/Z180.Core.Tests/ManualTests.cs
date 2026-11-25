using System.Text.RegularExpressions;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The programs printed in the manual build for the systems they are written for.</summary>
[Trait("Category", "Toolchain")]
public class ManualTests(ITestOutputHelper output)
{
    private static string Manual()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Z180Studio.slnx"))) return File.ReadAllText(Path.Combine(d.FullName, "docs", "Manual.md")).Replace("\r\n", "\n");
        throw new DirectoryNotFoundException("Z180-Studio");
    }

    /// <summary>
    /// Ports and drives differ on every PC. The one allowed path is the D:\\Tools example of a settings entry.
    /// </summary>
    [Fact]
    public void The_manual_names_no_com_port_numbers_and_no_folders_of_one_pc()
    {
        Assert.DoesNotMatch(@"\bCOM ?\d+\b", Manual());
        Assert.DoesNotMatch(@"\b[A-Z]:[\\/]", Manual().Replace(@"D:\\Tools\\Z180-Toolchain", ""));
    }

    /// <summary>The program with two buttons in appendix A.2: clicks count on the LEDs, Quit ends it.</summary>
    [Fact]
    public async Task The_button_program_of_the_appendix_answers_clicks()
    {
        string code = Regex.Matches(Manual(), "\n```\n(.*?)\n```\n", RegexOptions.Singleline)
            .Select(x => x.Groups[1].Value).Single(c => c.Contains("int main(void)") && c.Contains("gfx_get_click"));
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "m-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "buttons.c");
        File.WriteAllText(file, code + "\n");
        var build = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file));
        Assert.True(build.Success, string.Join("\n", build.Messages));

        var m = new ScmBootTests.Machine();
        m.Boot();
        foreach (var seg in build.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
        var display = new GfxDisplay();
        var decoder = new GfxDecoder();
        decoder.Frame += f => display.Execute(f);
        m.Board.ConsoleOutput += b => decoder.Feed(new[] { b });
        m.Type($"g {build.EntryPoint:X4}\r");

        void Click(int x, int y)
        {
            Assert.True(m.Board.RunUntil(() => display.MouseRequested, 5));
            Assert.True(display.TakeMouseRequest());
            m.Board.ConsoleReceive(GfxProtocol.Click(x, y));
        }
        Click(60, 115);
        Click(60, 50);      // not on a button
        Click(60, 115);
        Click(160, 115);    // Quit
        Assert.True(m.RunUntilEndsWith("*"));
        Assert.Equal(2, m.Board.Leds);
        Assert.Equal(0x07E0, display.GetPixel(25, 105));
    }

    [Fact]
    public async Task Programs_of_the_manual_build_for_both_systems()
    {
        var programs = Regex.Matches(Manual(), "\n```\n(.*?)\n```\n", RegexOptions.Singleline)
            .Select(m => m.Groups[1].Value)
            .Where(c => c.Contains("int main(void)") || c.Contains(".ORG 8000h"))
            .ToList();
        Assert.True(programs.Count >= 4, $"{programs.Count} programs found");
        foreach (string code in programs)
        {
            bool c = code.Contains("int main(void)");
            foreach (var system in new[] { SystemKind.Sc126, SystemKind.Az80 })
            {
                string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", "m-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, c ? "manual.c" : "manual.z");
                File.WriteAllText(file, code + "\n");
                var r = await new Builder(new ToolchainSettings()).BuildAsync(new BuildProject(file) { System = system });
                output.WriteLine($"{system}: {(r.Success ? $"{r.Size} bytes" : "FAILED")}  {code.Split('\n')[0]}");
                Assert.True(r.Success, string.Join("\n", r.Messages) + "\n" + code);
            }
        }
    }
}
