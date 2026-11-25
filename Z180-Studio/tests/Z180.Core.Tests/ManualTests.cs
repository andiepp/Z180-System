using System.Text.RegularExpressions;
using Xunit.Abstractions;
using Z180.Core.Build;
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
