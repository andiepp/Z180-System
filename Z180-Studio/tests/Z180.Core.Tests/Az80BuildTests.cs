using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>Programs built for the aZ80 (Z80 only, __AZ80__) and run on the aZ80 model.</summary>
[Trait("Category", "Toolchain")]
public class Az80BuildTests(ITestOutputHelper output)
{
    private readonly Builder _builder = new(new ToolchainSettings());

    private static string StudioDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Z180Studio.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("Z180-Studio");
    }

    private static string Copy(string relative)
    {
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, Path.GetFileName(relative));
        File.Copy(Path.Combine(StudioDir(), "examples", relative), dst);
        return dst;
    }

    private async Task<BuildResult> Build(string file, SystemKind system = SystemKind.Az80)
    {
        var r = await _builder.BuildAsync(new BuildProject(file) { System = system });
        foreach (var m in r.Messages) output.WriteLine(m.ToString());
        if (!r.Success) output.WriteLine(r.Log);
        return r;
    }

    /// <summary>Boots SCM, loads the image and starts it with G at the entry point.</summary>
    private static Az80Tests.Machine Start(BuildResult r)
    {
        var m = new Az80Tests.Machine();
        m.Boot();
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
        m.Type($"G {r.EntryPoint:X4}\r");
        return m;
    }

    [Fact]
    public async Task Z180_instructions_are_rejected_for_the_az80_only()
    {
        string file = Path.Combine(Path.GetTempPath(), "z180studio-tests", Guid.NewGuid().ToString("N")[..8], "mlt.z");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "\t.org 8000h\n\tld bc,0304h\n\tmlt bc\n\tret\n");
        var z80 = await Build(file, SystemKind.Az80);
        Assert.False(z80.Success);
        Assert.Contains(z80.Errors, e => e.Line == 3);
        var z180 = await Build(file, SystemKind.Sc126);
        Assert.True(z180.Success);
    }

    [Fact]
    public async Task Counter_runs_on_the_dio_leds_and_shows_the_buttons()
    {
        var r = await Build(Copy(Path.Combine("aZ80", "asm", "counter", "counter.z")));
        Assert.True(r.Success);
        var m = Start(r);
        var leds = new List<byte>();
        m.Board.LedsChanged += (v, _) => leds.Add(v);
        m.RunUntil(() => leds.Count >= 3, 2);
        Assert.Equal(new byte[] { 1, 2, 3 }, leds.Take(3).ToArray());
        m.Board.Buttons = 0x80;
        m.RunUntil(() => leds.Count >= 6, 2);
        Assert.Equal(0x80, leds[^1]);
        m.Type("x");
        Assert.True(m.RunUntilEndsWith("*", 2), m.Text);
        Assert.Equal(0, m.Board.Leds);
    }

    [Fact]
    public async Task C_hello_prints_the_az80_text_and_returns_to_scm()
    {
        var r = await Build(Copy(Path.Combine("c", "hello", "hello.c")));
        Assert.True(r.Success);
        var m = Start(r);
        Assert.True(m.RunUntil(() => m.Text.Contains("counter = 3") && m.Text.EndsWith('*'), 5), m.Text);
        output.WriteLine(m.Text);
        Assert.Contains("Hello from C on the aZ80 (Z80)", m.Text);
    }

    [Fact]
    public async Task C_running_light_uses_the_dio_card()
    {
        var r = await Build(Copy(Path.Combine("aZ80", "c", "leds", "leds.c")));
        Assert.True(r.Success);
        var m = Start(r);
        var leds = new List<byte>();
        m.Board.LedsChanged += (v, _) => leds.Add(v);
        m.RunUntil(() => leds.Count >= 3, 3);
        Assert.Equal(new byte[] { 1, 2, 4 }, leds.Take(3).ToArray());
        m.Board.Buttons = 0x0F;
        m.RunUntil(() => leds.Count >= 6, 3);
        Assert.Equal(0x0F, leds[^1]);
        m.Type("x");
        Assert.True(m.RunUntil(() => m.Text.Contains("Stopped") && m.Text.EndsWith('*'), 3), m.Text);
    }

    [Fact]
    public async Task C_graphics_draws_through_the_console()
    {
        var r = await Build(Copy(Path.Combine("c", "graphics", "graphics.c")));
        Assert.True(r.Success);
        var m = Start(r);
        var decoder = new GfxDecoder();
        int frames = 0;
        decoder.Frame += _ => frames++;
        var text = new StringBuilder();
        m.Board.ConsoleOutput += b => text.Append(Encoding.Latin1.GetString(decoder.Feed([b])));
        Assert.True(m.RunUntil(() => text.ToString().TrimEnd().EndsWith('*'), 60), text.ToString());
        output.WriteLine($"{frames} frames, {m.Board.Seconds:F1} s board time");
        Assert.True(frames > 100);
    }
}
