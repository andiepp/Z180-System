using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The aZ80 VDP emulation (firmware 1.9.9) and the vdp.h library.</summary>
public class VdpTests(ITestOutputHelper output)
{
    private static VdpTerminal Feed(string s, VdpTerminal? v = null)
    {
        v ??= new VdpTerminal();
        v.Feed(Encoding.Latin1.GetBytes(s));
        return v;
    }

    [Fact]
    public void Text_goes_to_the_buffer_and_plain_bytes_to_the_log()
    {
        var v = new VdpTerminal();
        byte[] plain = v.Feed(Encoding.Latin1.GetBytes("AB\e[31mC\r\nD\e[2;5HE"));
        Assert.Equal("ABC\r\nDE", Encoding.Latin1.GetString(plain));
        Assert.Equal("ABC", v.RowText(0));
        Assert.Equal("D   E", v.RowText(1));
        Assert.Equal(1, v.CellAt(2, 0).Fg);        // C red
        Assert.Equal(7, v.CellAt(0, 0).Fg);
        Assert.Equal((5, 1), v.Cursor);
    }

    [Fact]
    public void Basic_spaces_in_parameters_are_ignored()
    {
        // MS BASIC prints numbers with spaces: PRINT CHR$(27);"[1;";X;";";Y;"g"
        var v = Feed("\e[1; 100 ; 50 g");
        Assert.Equal((100, 50), v.GfxCursor);
    }

    [Fact]
    public void Line_feed_at_the_bottom_scrolls()
    {
        var v = new VdpTerminal();
        var sb = new StringBuilder();
        for (int i = 0; i < 31; i++) sb.Append($"line {i}\r\n");
        Feed(sb.ToString(), v);
        // the LF after line 29 and the one after line 30 scrolled
        Assert.Equal("line 2", v.RowText(0));
        Assert.Equal("line 30", v.RowText(28));
        Assert.Equal("", v.RowText(29));
        Assert.Equal(29, v.Cursor.Y);
    }

    [Fact]
    public void Backspace_clears_the_cell_and_tab_is_stored_as_a_character()
    {
        var v = Feed("ABC\bX\tY");
        Assert.Equal("ABX Y", v.RowText(0));   // 09h is kept in the cell, drawn as nothing
        Assert.Equal('\t', v.CharAt(3, 0));
    }

    [Fact]
    public void Cursor_report_is_zero_based_row_first()
    {
        var v = new VdpTerminal();
        var replies = new List<string>();
        v.Reply += b => replies.Add(Encoding.Latin1.GetString(b));
        Feed("\e[5;12H\e[6n\e[5n", v);
        Assert.Equal(["\e[004;011R\e[0n"], replies);
        v.SetMouse(300, 120, 1);
        Feed("\e[9n", v);
        Assert.Equal("\e[120;300;001R", replies[^1]);
    }

    [Fact]
    public void Cursor_up_past_the_top_wraps_like_the_unsigned_firmware_variable()
    {
        var v = Feed("\e[A");
        Assert.Equal(-1, v.Cursor.Y);          // 0xFFFFFFFF: the card does not stop at the top
        Feed("\nX", v);                         // LF brings it back to row 0
        Assert.Equal("X", v.RowText(0));
        // ESC[H without numbers is row -1, column -1 (m - 1, n - 1 with 0): the text after it lands before the
        // buffer on the card (skipped here) until 81 characters wrapped the row back to 0
        Feed("\e[HAB", v);
        Assert.Equal((1, -1), v.Cursor);
        Assert.Equal("X", v.RowText(0));
        Feed("\e[1;1HAB", v);
        Assert.Equal("AB", v.RowText(0));
    }

    [Fact]
    public void Graphics_commands_draw_like_the_card()
    {
        var v = Feed("\e[99g\e[1;10;20g\e[6;50;20;9g");
        Assert.Equal(9, v.GfxPixel(10, 20));
        Assert.Equal(9, v.GfxPixel(50, 20));
        Assert.Equal((50, 20), v.GfxCursor);
        Feed("\e[4;5;6;77g", v);
        Assert.Equal(77, v.GfxPixel(5, 6));
        // relative line with a negative step: 65535 = -1 in the card's 16-bit cursor
        Feed("\e[1;100;100g\e[7;65526;0;12g", v);
        Assert.Equal(12, v.GfxPixel(91, 100));
        Assert.Equal((90, 100), v.GfxCursor);
        // circle: radius, colour
        Feed("\e[1;200;100g\e[20;10;33g\e[21;4;34g", v);
        Assert.Equal(33, v.GfxPixel(210, 100));
        Assert.Equal(34, v.GfxPixel(200, 100));
        Assert.Equal(0, v.GfxPixel(206, 100));
    }

    [Fact]
    public void Rectangles_are_cursor_plus_size_wide_as_in_firmware_1_9_9()
    {
        // gfx.ino: drawRect(curx, cury, curx + x, cury + y): at 100,100 a 25 x 25 request draws 125 x 125
        var v = Feed("\e[1;100;100g\e[11;25;25;89g");
        Assert.Equal(89, v.GfxPixel(100, 100));
        Assert.Equal(89, v.GfxPixel(224, 224));
        Assert.Equal(0, v.GfxPixel(225, 100));
        Assert.Equal((125, 125), v.GfxCursor);
        // at 0,0 the size is right
        var w = Feed("\e[10;20;10;5g");
        Assert.Equal(5, w.GfxPixel(19, 9));
        Assert.Equal(0, w.GfxPixel(20, 9));
    }

    [Fact]
    public void Palette_entry_is_stored_as_rgb565_like_the_firmware()
    {
        var v = Feed("\e[50;200;255;0;0m");
        Assert.Equal(0x00F800u, v.PaletteColor(200));   // red asked for, the card's palette holds 00F800h (green)
        Assert.Equal(0xFF0000u, v.PaletteColor(1));
    }

    [Fact]
    public void Colours_screen_background_and_reset()
    {
        var v = Feed("\e[38;5;200m\e[48;5;17m\e[49;5;3m\e[99g");
        Assert.Equal(200, v.ForegroundColor);
        Assert.Equal(17, v.BackgroundColor);
        Assert.Equal(3, v.GfxPixel(0, 0));
        Feed("\e[0m", v);
        Assert.Equal(200, v.ForegroundColor);           // ESC[0m keeps the text colour
        Assert.Equal(0, v.BackgroundColor);
        Feed("\e[c", v);
        Assert.Equal(7, v.ForegroundColor);
        Assert.Equal(0, v.GfxPixel(0, 0));
    }

    [Fact]
    public void Forty_columns_double_the_character_width()
    {
        var v = Feed("\e[=40hA");
        Assert.Equal(40, v.Columns);
        var px = v.RenderIndices(0);
        // 'A' = 18 3C 66 7E 66 66 66 00? check that the glyph is 16 pixels wide: a set pixel at x and x+1
        int row = Enumerable.Range(0, 8).First(r => Enumerable.Range(0, 16).Any(x => px[r * 640 + x] == 7));
        int first = Enumerable.Range(0, 16).First(x => px[row * 640 + x] == 7);
        Assert.Equal(7, px[row * 640 + first + 1]);
        Assert.True(first % 2 == 0);
        Feed("\e[=80h", v);
        Assert.Equal(80, v.Columns);
        Assert.Equal("", v.RowText(0));                // a mode change resets the card
    }

    [Fact]
    public void Sprites_move_and_bounce_per_frame()
    {
        var v = Feed("\e[81;3;100;50m\e[82;3;2;255m\e[80;3;1m");
        var s = v.SpriteState(3);
        Assert.Equal((100, 50, 2, -1, true), s);
        v.Step();
        Assert.Equal((102, 49), (v.SpriteState(3).X, v.SpriteState(3).Y));
        Feed("\e[81;3;639;0m", v);
        v.Step();
        Assert.Equal(-2, v.SpriteState(3).Vx);         // hit the right edge
        Assert.Equal(1, v.SpriteState(3).Vy);          // and the top
        // sprite 63 does not exist (the firmware would write past its array)
        Feed("\e[80;63;1m", v);
    }

    [Fact]
    public void Sprite_and_text_are_drawn_over_the_graphics()
    {
        var v = Feed("\e[49;5;4m\e[99g\e[81;0;0;0m\e[80;0;1m\e[3;1HX");
        var px = v.RenderIndices(0);
        Assert.Equal(4, px[200 * 640 + 300]);              // graphics background
        Assert.Equal(0xD8, px[1 * 640 + 3]);               // logo sprite, row 1, column 3
        Assert.Contains(px.Skip(16 * 640).Take(8 * 640), b => b == 7);   // X in row 2 (y 16..23)
    }

    [Fact]
    public void Tones_and_bell()
    {
        var v = new VdpTerminal();
        var tones = new List<(int, int)>();
        v.Tone += (hz, ms) => tones.Add((hz, ms));
        Feed("\e[330;250N\a\e[0N", v);
        Assert.Equal([(330, 250), (800, 150), (0, 0)], tones);
    }

    [Fact]
    public void Colours_248_to_255_cycle_every_third_frame()
    {
        var v = new VdpTerminal();
        uint c248 = v.PaletteColor(248), c255 = v.PaletteColor(255);
        v.Step();
        v.Step();
        v.Step();
        Assert.Equal(c248, v.PaletteColor(248));
        v.Step();
        Assert.Equal(c255, v.PaletteColor(248));
        Assert.Equal(c248, v.PaletteColor(249));
    }

    [Fact]
    public void Unknown_character_after_escape_is_dropped_and_os_strings_end_at_semicolon()
    {
        var v = Feed("\eZA\e]dir;B");
        Assert.Equal("AB", v.RowText(0));
        Assert.Equal("dir", v.LastOsCommand);
    }

    // ---- the demo program in the simulators -------------------------------------------------------

    private async Task<BuildResult> BuildDemo(SystemKind system)
    {
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_demo", "vdp_demo.c"), system);
        output.WriteLine($"{system}: {r.Image.Sum(s => s.Data.Length)} bytes");
        return r;
    }

    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task Demo_runs_on_the_az80_simulator_with_the_vdp()
    {
        var r = await BuildDemo(SystemKind.Az80);
        var m = new Az80Tests.Machine();
        m.Boot();
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
        var vdp = new VdpTerminal();
        m.Board.ConsoleOutput += b => vdp.Feed([b]);
        vdp.Reply += bytes => m.Board.ConsoleReceive(bytes);    // the card answers the mouse question
        m.Type($"G {r.EntryPoint:X4}\r");
        Assert.True(m.RunUntil(() => vdp.RowText(29).Contains("Q quit"), 20), vdp.RowText(0));
        Assert.Contains("aZ80 VDP - text", vdp.RowText(0));
        Assert.True(m.RunUntil(() => vdp.CharAt(4 + 127 % 64, 19) == (char)255, 20));
        Save(vdp, "vdp-text.ppm");

        m.Type("2");
        Assert.True(m.RunUntil(() => vdp.RowText(0).Contains("graphics") && vdp.GfxPixel(60, 60) == 1 && vdp.RowText(2).Contains("vdp_box"), 30));
        Assert.Equal(VdpTerminal.ScreenWidth, 640);
        Assert.Equal(16, vdp.GfxPixel(10, 120));          // first rainbow line
        Assert.Equal(6, vdp.GfxPixel(212, 50));           // box outline (cyan)
        Save(vdp, "vdp-graphics.ppm");

        m.Type("3");
        Assert.True(m.RunUntil(() => vdp.SpriteState(15).Enabled, 30));
        Save(vdp, "vdp-sprites.ppm");

        m.Type("4");
        vdp.SetMouse(200, 100, 1);
        Assert.True(m.RunUntil(() => vdp.RowText(3).Contains("200") && vdp.RowText(3).Contains("100"), 30), vdp.RowText(3));
        Assert.Equal(VdpTerminal.MouseCross, vdp.MousePointer);
        vdp.SetMouse(240, 120, 1);
        Assert.True(m.RunUntil(() => vdp.GfxPixel(110, 110) == 3, 30));   // drawn line (yellow) between the two points
        Save(vdp, "vdp-mouse.ppm");

        m.Type("q");
        Assert.True(m.RunUntil(() => vdp.RowText(0).Contains("demo ended"), 10), vdp.RowText(0));
    }

    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task Demo_builds_and_starts_on_the_sc126()
    {
        var r = await BuildDemo(SystemKind.Sc126);
        var m = new ScmBootTests.Machine();
        m.Boot();
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Chip.Poke((ushort)(seg.Address + i), seg.Data[i]);
        var vdp = new VdpTerminal();
        m.Board.ConsoleOutput += b => vdp.Feed([b]);
        m.Type($"g {r.EntryPoint:X4}\r");
        Assert.True(m.Board.RunUntil(() => vdp.RowText(29).Contains("Q quit"), 20), vdp.RowText(0));
    }

    private void Save(VdpTerminal vdp, string name)
    {
        var px = new int[VdpTerminal.ScreenWidth * VdpTerminal.ScreenHeight * 2];
        vdp.Render(px, 0);
        string path = Path.Combine(Path.GetTempPath(), "z180studio-tests", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        f.Write(Encoding.ASCII.GetBytes($"P6\n640 480\n255\n"));
        foreach (int p in px) { f.WriteByte((byte)(p >> 16)); f.WriteByte((byte)(p >> 8)); f.WriteByte((byte)p); }
        output.WriteLine(path);
    }
}
