using System.Text;
using Xunit.Abstractions;
using Z180.Core.Graphics;

namespace Z180.Core.Tests;

public class GraphicsTests(ITestOutputHelper output)
{
    [Fact]
    public void Decoder_separates_frames_from_text_and_keeps_backspaces()
    {
        var d = new GfxDecoder();
        var frames = new List<byte[]>();
        d.Frame += frames.Add;
        byte[] clear = GfxProtocol.Frame(GfxProtocol.Clear, 0x001F);
        var stream = Encoding.ASCII.GetBytes("ab").Concat(clear).Concat(new byte[] { 0x08, 0x20, 0x08 })
            .Concat(Encoding.ASCII.GetBytes("c")).ToArray();
        // in two pieces, split inside the frame
        string text = Encoding.Latin1.GetString(d.Feed(stream.AsSpan(0, 4))) + Encoding.Latin1.GetString(d.Feed(stream.AsSpan(4)))
                      + Encoding.Latin1.GetString(d.Flush());   // the trailing 08h waits for a possible frame
        Assert.Equal("ab\b \bc", text);
        Assert.Single(frames);
        Assert.Equal(new byte[] { 0x10, 0x1F, 0x00 }, frames[0]);
    }

    [Fact]
    public void Decoder_rejects_wrong_lengths_and_unknown_commands()
    {
        var d = new GfxDecoder();
        int n = 0;
        d.Frame += _ => n++;
        byte[] text = d.Feed(new byte[] { 0x08, 0x05, 0x10, 0x00, 0x08, 0x03, 0x7F, 0x41 });
        Assert.Equal(0, n);
        Assert.Equal(new byte[] { 0x08, 0x05, 0x10, 0x00, 0x08, 0x03, 0x7F, 0x41 }, text);
    }

    [Fact]
    public void Decoder_waits_longer_for_the_rest_of_a_frame_than_after_a_backspace()
    {
        var d = new GfxDecoder();
        d.Feed(new byte[] { 0x08 });
        Assert.Equal(150, d.PatienceMs(drawing: false));
        Assert.True(d.PatienceMs(drawing: true) >= 2000);
        d.Feed(new byte[] { 0x0B, 0x12, 0xB0 });     // LINE: length and command fit
        Assert.True(d.PatienceMs(drawing: false) >= 2000);
    }

    [Fact]
    public void Mouse_request_is_taken_once_and_draws_nothing()
    {
        var g = new GfxDisplay();
        int version = g.Version;
        Assert.False(g.TakeMouseRequest());
        Assert.True(g.Execute(new byte[] { GfxProtocol.Mouse, 1 }));
        Assert.True(g.MouseRequested);
        Assert.True(g.TakeMouseRequest());
        Assert.False(g.TakeMouseRequest());
        g.Execute(new byte[] { GfxProtocol.Mouse, 1 });
        g.Execute(new byte[] { GfxProtocol.Mouse, 0 });
        Assert.False(g.MouseRequested);
        Assert.Equal(version, g.Version);
        Assert.Equal(new byte[] { 0x1D, 0x30, 0x41, 0x30, 0x45, 0x46 }, GfxProtocol.Click(160, 300));   // y limited to 239
    }

    [Fact]
    public void Display_draws_primitives_and_text()
    {
        var g = new GfxDisplay();
        var d = new GfxDecoder();
        d.Frame += f => Assert.True(g.Execute(f));
        d.Feed(GfxProtocol.Frame(GfxProtocol.Clear, 0x0000));
        d.Feed(GfxProtocol.Frame(GfxProtocol.FillRect, 10, 20, 5, 4, 0xF800));
        d.Feed(GfxProtocol.Frame(GfxProtocol.Circle, 100, 100, 10, 0x07E0));
        d.Feed(GfxProtocol.Frame(GfxProtocol.Line, 0, 239, 319, 0, 0x001F));
        d.Feed(GfxProtocol.TextFrame(200, 200, 0xFFFF, 0x0000, 2, "A"));
        Assert.Equal(0xF800, g.GetPixel(10, 20));
        Assert.Equal(0xF800, g.GetPixel(14, 23));
        Assert.Equal(0x0000, g.GetPixel(15, 23));
        Assert.Equal(0x07E0, g.GetPixel(110, 100));
        Assert.Equal(0x07E0, g.GetPixel(100, 90));
        Assert.Equal(0x0000, g.GetPixel(100, 100));
        Assert.Equal(0x001F, g.GetPixel(0, 239));
        Assert.Equal(0x001F, g.GetPixel(319, 0));
        // 'A' = 7C 12 11 12 7C: column 0 has rows 2..6 set, size 2
        Assert.Equal(0x0000, g.GetPixel(200, 200));
        Assert.Equal(0xFFFF, g.GetPixel(200, 204));
        Assert.Equal(0xFFFF, g.GetPixel(201, 205));
        Assert.Equal(5, g.FramesExecuted);
    }

    /// <summary>The C example in the simulator: frames on the console reach the display, text stays text.</summary>
    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task C_graphics_example_draws_in_the_simulator()
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", "graphics", "graphics.c"));
        var (display, text) = RunOnSimulator(build);
        output.WriteLine(text);
        Assert.Contains("Drawing on the display...\r\nDone.", text);
        Assert.True(display.FramesExecuted > 80, $"{display.FramesExecuted} frames");
        Assert.Equal(0xF800, display.GetPixel(50, 60));                       // red rectangle
        Assert.Equal(GfxProtocol.Rgb(0, 255, 0) & 0x07E0, display.GetPixel(160, 65) & 0x07E0);   // green circle
        Assert.Equal(0x000F, display.GetPixel(5, 5));                          // navy background
        SaveScreenshot(display, "graphics-c.ppm");
    }

    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task Assembler_graphics_example_draws_in_the_simulator()
    {
        var build = await ScmTargetTests.Build(Path.Combine("asm", "graphics", "graphics.z"));
        var (display, text) = RunOnSimulator(build);
        output.WriteLine(text);
        Assert.True(display.FramesExecuted >= 11, $"{display.FramesExecuted} frames");
        Assert.Equal(0xF81F, display.GetPixel(160, 170));   // magenta circle
        Assert.Equal(0xFFE0, display.GetPixel(20, 30));     // first rectangle corner
    }

    internal static (GfxDisplay Display, string Text) RunOnSimulator(Build.BuildResult build)
    {
        var display = new GfxDisplay();
        var decoder = new GfxDecoder();
        decoder.Frame += f => display.Execute(f);
        var text = new StringBuilder();
        var m = new ScmBootTests.Machine();
        m.Boot();
        foreach (var seg in build.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Chip.Poke((ushort)(seg.Address + i), seg.Data[i]);
        m.Board.ConsoleOutput += b => text.Append(Encoding.Latin1.GetString(decoder.Feed(new[] { b })));
        m.Type($"g {build.EntryPoint:X4}\r");
        Assert.True(m.Board.RunUntil(() => text.ToString().TrimEnd().EndsWith('*'), 30), text.ToString());
        return (display, text.ToString());
    }

    /// <summary>Writes the screen as a PPM image into the test output folder (for looking at it).</summary>
    internal static string SaveScreenshot(GfxDisplay display, string name)
    {
        var px = new int[GfxDisplay.Width * GfxDisplay.Height];
        display.CopyBgra(px);
        string path = Path.Combine(Path.GetTempPath(), "z180studio-tests", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        var header = Encoding.ASCII.GetBytes($"P6\n{GfxDisplay.Width} {GfxDisplay.Height}\n255\n");
        f.Write(header);
        foreach (int p in px) { f.WriteByte((byte)(p >> 16)); f.WriteByte((byte)(p >> 8)); f.WriteByte((byte)p); }
        return path;
    }
}
