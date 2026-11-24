using System.Text.RegularExpressions;
using Z180.Core.Cpu;

namespace Z180.Core.Tests;

/// <summary>The help (from the manual's reference chapter) covers what a program can use.</summary>
public class HelpTests
{
    private static readonly HelpIndex Help =
        HelpIndex.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "help.json")));

    private static string StudioDir()
    {
        string d = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(d, "Z180Studio.slnx"))) d = Path.GetDirectoryName(d)!;
        return d;
    }

    [Fact]
    public void Every_mnemonic_the_disassembler_knows_has_an_entry()
    {
        var mnemonics = new HashSet<string>();
        var pages = new List<byte[]>();
        for (int op = 0; op < 256; op++)
        {
            pages.Add(new[] { (byte)op, (byte)0, (byte)0, (byte)0 });
            pages.Add(new[] { (byte)0xCB, (byte)op });
            pages.Add(new[] { (byte)0xED, (byte)op, (byte)0 });
        }
        foreach (var code in pages)
        {
            var ins = Disassembler.Decode(a => a < code.Length ? code[a] : (byte)0, 0);
            if (ins.Defined) mnemonics.Add(ins.Mnemonic);
        }
        var missing = mnemonics.Where(m => Help.Find(m) == null).OrderBy(m => m).ToList();
        Assert.True(missing.Count == 0, "no help for " + string.Join(", ", missing));
        Assert.True(mnemonics.Count > 75);
    }

    [Fact]
    public void Every_library_function_and_api_call_has_an_entry()
    {
        string lib = Path.Combine(StudioDir(), "lib", "scm");
        var names = new List<string>();
        foreach (string h in new[] { "gfx.h", "scm.h" })
            names.AddRange(Regex.Matches(File.ReadAllText(Path.Combine(lib, h)), @"\b((?:gfx|scm|z180)_\w+)\s*\(").Select(m => m.Groups[1].Value));
        names.AddRange(Regex.Matches(File.ReadAllText(Path.Combine(lib, "gfx.inc")), @"^(Gfx\w+):", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).Where(n => n is not "GfxHead" and not "GfxWords" and not "GfxColor"));
        for (int f = 0; f <= 0x29; f++) names.Add($"API {f:X2}h");
        var missing = names.Distinct().Where(n => Help.Find(n) == null).ToList();
        Assert.True(missing.Count == 0, "no help for " + string.Join(", ", missing));
    }

    [Fact]
    public void Search_finds_by_name_code_and_text()
    {
        Assert.Equal("MLT", Help.Search("mlt")[0].Name);
        Assert.Contains(Help.Search("delay milliseconds").Take(3), e => e.Name == "API 0Ah");
        Assert.Contains(Help.Search("FILLCIRCLE"), e => e.Name == "gfx_fill_circle");
        Assert.Equal("CNTLA0", Help.Find("cntla0")?.Name);
    }
}
