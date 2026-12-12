using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The aZ80 VDP emulation (firmware 1.9.9 and 1.9.10) and the vdp.h library.</summary>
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

    // ---- firmware 1.9.10 ------------------------------------------------------------------------

    private static VdpTerminal Feed10(string s) => Feed(s, new VdpTerminal(firmware: VdpFirmware.V1_9_10));

    [Fact]
    public void Firmware_1_9_9_is_the_default_and_can_be_switched()
    {
        var v = new VdpTerminal();
        Assert.Equal(VdpFirmware.V1_9_9, v.Firmware);
        Assert.Equal("aZ80 VDP 1.9.9", v.FirmwareName);
        v.Firmware = VdpFirmware.V1_9_10;
        Assert.Equal("aZ80 VDP 1.9.10", v.FirmwareName);
        Assert.Equal(VdpFirmware.V1_9_10, VdpTerminal.ParseVersion("1.9.10"));
        Assert.Equal(VdpFirmware.V1_9_9, VdpTerminal.ParseVersion("anything"));
        // the switch takes effect with the next byte
        Feed("\e[HX", v);
        Assert.Equal('X', v.CharAt(0, 0));
    }

    [Fact]
    public void Firmware_1_9_10_homes_on_missing_parameters_and_clamps()
    {
        var v = Feed10("\e[HA\e[;HB");
        Assert.Equal("B", v.RowText(0));
        Assert.Equal((1, 0), v.Cursor);
        Feed("\e[99;200H", v);
        Assert.Equal((79, 29), v.Cursor);
        Feed("\e[0;0HZ", v);
        Assert.Equal('Z', v.CharAt(0, 0));
    }

    [Fact]
    public void Firmware_1_9_10_counts_rows_and_columns_from_1()
    {
        var v = Feed10("\e[5d\e[10GZ");
        Assert.Equal('Z', v.CharAt(9, 4));
        var old = Feed("\e[1;1H\e[5d\e[10GZ");
        Assert.Equal('Z', old.CharAt(10, 5));   // 1.9.9: 0-based
    }

    [Fact]
    public void Firmware_1_9_10_stops_the_cursor_at_the_top_and_left_edge()
    {
        var v = Feed10("\e[3;3H\e[5A\e[9DX");
        Assert.Equal('X', v.CharAt(0, 0));
        Feed("\e[2;5H\e[7FY", v);
        Assert.Equal('Y', v.CharAt(0, 0));
        var replies = new List<string>();
        v.Reply += b => replies.Add(Encoding.Latin1.GetString(b));
        Feed("\e[A\e[D\e[6n", v);
        Assert.Equal("\e[000;000R", replies[^1]);
    }

    [Fact]
    public void Firmware_1_9_10_draws_rectangles_width_by_height()
    {
        var v = Feed10("\e[1;100;100g\e[11;25;10;89g");
        Assert.Equal(89, v.GfxPixel(100, 100));
        Assert.Equal(89, v.GfxPixel(124, 109));
        Assert.Equal(0, v.GfxPixel(125, 100));
        Assert.Equal(0, v.GfxPixel(100, 110));
        Assert.Equal((125, 110), v.GfxCursor);   // the cursor still moves to the opposite corner
        Feed("\e[1;10;10g\e[10;20;10;5g", v);
        Assert.Equal(5, v.GfxPixel(29, 19));
        Assert.Equal(0, v.GfxPixel(20, 15));     // outline only
        Assert.Equal(0, v.GfxPixel(30, 10));
    }

    [Fact]
    public void Firmware_1_9_10_stores_palette_entries_as_rgb888()
    {
        var v = Feed10("\e[50;200;255;0;0m\e[50;201;18;52;86m");
        Assert.Equal(0xFF0000u, v.PaletteColor(200));
        Assert.Equal(0x123456u, v.PaletteColor(201));
    }

    [Fact]
    public void Firmware_1_9_10_saves_and_restores_the_cursor_with_esc_7_and_8()
    {
        var v = Feed10("\e[3;5H\e7\e[10;10H\e8X");
        Assert.Equal('X', v.CharAt(4, 2));
        // 1.9.9 drops the 7 and 8 after ESC: X lands at the last position
        var old = Feed("\e[3;5H\e7\e[10;10H\e8X");
        Assert.Equal('X', old.CharAt(9, 9));
    }

    [Fact]
    public void Firmware_1_9_10_loads_a_sprite_image_with_one_bit_a_pixel()
    {
        // 10 x 2: two bytes a row; row 0 = 1100 0000 01.., row 1 empty; set bits colour 3, the rest clear
        var v = Feed10("\e[49;5;4m\e[99g\e[83;5;10;2;0m\e[84;5;3;-1m\xC0\x40\x00\x00\e[81;5;100;50m\e[80;5;1mX");
        var px = v.RenderIndices(0);
        Assert.Equal(3, px[50 * 640 + 100]);
        Assert.Equal(3, px[50 * 640 + 101]);
        Assert.Equal(4, px[50 * 640 + 102]);               // clear: the graphics background
        Assert.Equal(3, px[50 * 640 + 109]);               // bit 6 of the second byte = x 9
        Assert.Equal(4, px[50 * 640 + 110]);               // outside the 10 pixels
        Assert.Equal(4, px[51 * 640 + 100]);
        Assert.Equal('X', v.CharAt(0, 0));                 // the bytes after the image are text again
        Assert.Equal("X", Encoding.Latin1.GetString(new VdpTerminal(firmware: VdpFirmware.V1_9_10)
            .Feed(Encoding.Latin1.GetBytes("\e[83;5;8;1;0m\e[84;5;3;4m\x1BX"))));   // not in the console log
        // clear bits in colour 4 (opaque)
        v = Feed10("\e[99g\e[83;5;8;1;0m\e[84;5;3;9m\x80\e[81;5;0;0m\e[80;5;1m");
        px = v.RenderIndices(0);
        Assert.Equal((3, 9, 9), (px[0], px[1], px[7]));
        Assert.Equal(0, px[8]);
    }

    [Fact]
    public void Firmware_1_9_10_loads_a_wide_sprite_with_one_byte_a_pixel()
    {
        // 2 x 2, colour 0 clear; wide: x in graphics pixels, every pixel 2 screen pixels
        var v = Feed10("\e[49;5;4m\e[99g\e[83;6;2;2;1m\e[85;6;0m\x09\x00\x00\x0A\e[81;6;50;10m\e[82;6;1;0m\e[80;6;1m");
        Assert.Equal((100, 10, 2), (v.SpriteState(6).X, v.SpriteState(6).Y, v.SpriteState(6).Vx));
        var px = v.RenderIndices(0);
        Assert.Equal((9, 9, 4, 4), (px[10 * 640 + 100], px[10 * 640 + 101], px[10 * 640 + 102], px[10 * 640 + 103]));
        Assert.Equal((4, 4, 10, 10), (px[11 * 640 + 100], px[11 * 640 + 101], px[11 * 640 + 102], px[11 * 640 + 103]));
        // a reset makes it 16 x 16 and narrow again
        Feed("\e[c\e[81;6;50;10m", v);
        Assert.Equal(50, v.SpriteState(6).X);
    }

    [Fact]
    public void Firmware_1_9_9_has_no_sprite_images()
    {
        var v = Feed("\e[83;5;8;1;0m\e[84;5;3;4mAB");
        Assert.Equal("AB", v.RowText(0));                  // the "image" is text
    }

    [Fact]
    public void Firmware_1_9_10_takes_negative_numbers()
    {
        var v = Feed10("\e[1;100;50g\e[7;-20;10;37g\e[81;3;-8;20m\e[82;3;-2;1m");
        Assert.Equal((80, 60), v.GfxCursor);
        Assert.Equal(37, v.GfxPixel(80, 60));
        Assert.Equal((-8, 20, -2, 1), (v.SpriteState(3).X, v.SpriteState(3).Y, v.SpriteState(3).Vx, v.SpriteState(3).Vy));
        Assert.Equal("ESC[7;-20;10;37g", Feed10("\e[7;-20;10;37g").LastSequence);
        // 1.9.9 ignores the '-'
        var old = Feed("\e[1;100;50g\e[7;-20;10;37g");
        Assert.Equal((120, 60), old.GfxCursor);
    }

    [Fact]
    public void Firmware_1_9_10_scrolls_the_forty_column_screen()
    {
        // 1.9.9 scrolls all 2400 cells: text written below row 29 (ESC[31;1H) comes up from the hidden part
        const string script = "\e[=40h\e[31;1HHIDDEN\e[30;1HA\r\n";
        var old = Feed(script);
        Assert.Equal("A", old.RowText(28));
        Assert.Equal("HIDDEN", old.RowText(29));
        var v = Feed10("\e[=40h\e[30;1HA\r\n");
        Assert.Equal("A", v.RowText(28));
        Assert.Equal("", v.RowText(29));          // 1.9.10: the new bottom line is empty
    }

    private async Task<BuildResult> BuildDemo(SystemKind system)
    {
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_demo", "vdp_demo.c"), system);
        output.WriteLine($"{system}: {r.Image.Sum(s => s.Data.Length)} bytes");
        return r;
    }

    [Theory]
    [Trait("Category", "Toolchain")]
    [InlineData(VdpFirmware.V1_9_9)]
    [InlineData(VdpFirmware.V1_9_10)]
    public async Task Demo_runs_on_the_az80_simulator_with_the_vdp(VdpFirmware firmware)
    {
        var r = await BuildDemo(SystemKind.Az80);
        var m = new Az80Tests.Machine();
        m.Boot();
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
        var vdp = new VdpTerminal(firmware: firmware);
        string tag = firmware == VdpFirmware.V1_9_9 ? "" : "-1910";
        m.Board.ConsoleOutput += b => vdp.Feed([b]);
        vdp.Reply += bytes => m.Board.ConsoleReceive(bytes);    // the card answers the mouse question
        m.Type($"G {r.EntryPoint:X4}\r");
        m.Board.Acia.HostFlowControl = false;                   // as on the aZ80: no handshake, answers at line speed
        Assert.True(m.RunUntil(() => vdp.RowText(29).Contains("Q quit"), 20), vdp.RowText(0));
        Assert.Contains("aZ80 VDP - text", vdp.RowText(0));
        Assert.True(m.RunUntil(() => vdp.CharAt(4 + 127 % 64, 19) == (char)255, 20));
        Save(vdp, $"vdp-text{tag}.ppm");

        m.Type("2");
        Assert.True(m.RunUntil(() => vdp.RowText(0).Contains("graphics") && vdp.GfxPixel(60, 60) == 1 && vdp.RowText(2).Contains("vdp_box"), 30));
        Assert.Equal(VdpTerminal.ScreenWidth, 640);
        Assert.Equal(16, vdp.GfxPixel(10, 120));          // first rainbow line
        Assert.Equal(6, vdp.GfxPixel(212, 50));           // box outline (cyan)
        Save(vdp, $"vdp-graphics{tag}.ppm");

        m.Type("3");
        Assert.True(m.RunUntil(() => vdp.SpriteState(15).Enabled, 30));
        if (firmware == VdpFirmware.V1_9_10)
        {
            // own images: sprites 0..7 wide balls, x in graphics pixels (even screen x), 8..15 gems
            Assert.Contains("own images", vdp.RowText(0));
            Assert.True(m.RunUntil(() => vdp.RowText(3).Contains("vdp_sprite_pixels"), 10), vdp.RowText(3));
            Assert.Equal(0, vdp.SpriteState(0).X % 2);
        }
        else Assert.DoesNotContain("own images", vdp.RowText(0));
        Save(vdp, $"vdp-sprites{tag}.ppm");

        m.Type("4");
        vdp.SetMouse(200, 100, 1);
        Assert.True(m.RunUntil(() => vdp.RowText(3).Contains("200") && vdp.RowText(3).Contains("100"), 30), vdp.RowText(3));
        Assert.Equal(VdpTerminal.MouseCross, vdp.MousePointer);
        vdp.SetMouse(240, 120, 1);
        Assert.True(m.RunUntil(() => vdp.GfxPixel(110, 110) == 3, 30));   // drawn line (yellow) between the two points
        Save(vdp, $"vdp-mouse{tag}.ppm");

        m.Type("q");
        Assert.True(m.RunUntil(() => vdp.RowText(0).Contains("demo ended"), 10), vdp.RowText(0));
    }

    [Fact]
    [Trait("Category", "Toolchain")]
    public async Task Demo_takes_a_key_typed_while_it_waits_for_the_mouse()
    {
        // The board through Z180 Studio: the card's answer comes back over USB about 20 ms later, so the mouse
        // page spends most of its time waiting for it. A key typed meanwhile must not be lost.
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_demo", "vdp_demo.c"), SystemKind.Az80);
        var m = new Az80Tests.Machine();
        m.Boot();
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++) m.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
        var vdp = new VdpTerminal();
        var late = new List<(double At, byte[] Bytes)>();
        bool typeQ = false, typed = false;
        var tail = new System.Text.StringBuilder();
        m.Board.ConsoleOutput += b =>
        {
            vdp.Feed([b]);
            tail.Append((char)b);
            if (tail.Length > 4) tail.Remove(0, tail.Length - 4);
            if (typeQ && !typed && tail.ToString() == "\x1B[9n")
            {
                typed = true;
                late.Add((m.Board.Seconds + 0.005, "q"u8.ToArray()));    // before the answer
            }
        };
        vdp.Reply += bytes => late.Add((m.Board.Seconds + 0.02, bytes));
        bool Deliver()
        {
            for (int i = 0; i < late.Count; i++)
                if (late[i].At <= m.Board.Seconds) { m.Board.ConsoleReceive(late[i].Bytes); late.RemoveAt(i--); }
            return false;
        }
        m.Type($"G {r.EntryPoint:X4}\r");
        m.Board.Acia.HostFlowControl = false;
        Assert.True(m.RunUntil(() => Deliver() || vdp.RowText(29).Contains("Q quit"), 20), vdp.RowText(0));
        late.Add((m.Board.Seconds, "4"u8.ToArray()));
        vdp.SetMouse(200, 100, 0);
        Assert.True(m.RunUntil(() => Deliver() || vdp.RowText(3).Contains("200"), 20), vdp.RowText(3));
        typeQ = true;
        Assert.True(m.RunUntil(() => Deliver() || vdp.RowText(0).Contains("demo ended"), 5), vdp.RowText(0));
        Assert.True(typed);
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
