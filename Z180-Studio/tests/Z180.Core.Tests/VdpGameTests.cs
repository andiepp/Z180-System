using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>
/// The games of examples/c/vdp_games (vgfx.h, vgame.h) on the simulated aZ80 with the VDP emulation: title,
/// a few seconds of play with keys and mouse buttons as the card sends them, Q back to the SCM prompt.
/// </summary>
[Trait("Category", "Toolchain")]
public class VdpGameTests(ITestOutputHelper output)
{
    public static TheoryData<string, VdpFirmware> Games()
    {
        var d = new TheoryData<string, VdpFirmware>();
        foreach (string g in new[] { "bits", "glider", "ice", "lander", "lanes", "orbit", "safe", "signal", "spiral", "tower", "trail" })
            d.Add(g, VdpFirmware.V1_9_9);
        d.Add("lanes", VdpFirmware.V1_9_10);
        d.Add("tower", VdpFirmware.V1_9_10);
        return d;
    }

    private sealed class Card
    {
        public readonly Az80Tests.Machine M = new();
        public readonly VdpTerminal Vdp;
        public long Bytes;

        public Card(BuildResult r, VdpFirmware firmware)
        {
            Vdp = new VdpTerminal(firmware: firmware);
            M.Boot();
            foreach (var seg in r.Image)
                for (int i = 0; i < seg.Data.Length; i++) M.Board.Poke((ushort)(seg.Address + i), seg.Data[i]);
            M.Board.ConsoleOutput += b => { Bytes++; Vdp.Feed([b]); };
            Vdp.Reply += bytes => M.Board.ConsoleReceive(bytes);     // answers to ESC[6n and ESC[9n
            M.Type($"G {r.EntryPoint:X4}\r");
        }

        public void Run(double seconds) => M.RunUntil(() => false, seconds);

        /// <summary>A key on the card's keyboard: the bytes it sends.</summary>
        public void Key(string bytes) => M.Board.ConsoleReceive(Encoding.Latin1.GetBytes(bytes));
    }

    [Theory]
    [MemberData(nameof(Games))]
    public async Task Vdp_game_starts_plays_and_quits(string name, VdpFirmware firmware)
    {
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_games", name, name + ".c"), SystemKind.Az80);
        output.WriteLine($"{name}: {r.Image.Sum(s => s.Data.Length)} bytes");
        var card = new Card(r, firmware);
        var vdp = card.Vdp;
        string tag = firmware == VdpFirmware.V1_9_10 ? "-1910" : "";

        Assert.True(card.M.RunUntil(() => vdp.RowText(23).Contains("Press a key"), 15), vdp.RowText(0) + "|" + card.M.Text);
        card.Run(0.3);
        Assert.Equal(40, vdp.Columns);
        Save(vdp, $"vg-{name}{tag}-title.ppm");

        card.Key(" ");
        card.Run(0.3);
        long start = card.Bytes;
        double t0 = card.M.Board.Seconds;
        // play: mouse in the middle, left button held, released, keys, right button
        vdp.SetMouse(320, 120, 0);
        card.Run(0.5);
        vdp.SetMouse(300, 120, 1);
        card.Run(0.6);
        Save(vdp, $"vg-{name}{tag}-play1.ppm");
        vdp.SetMouse(340, 120, 0);
        card.Key("d");
        card.Run(0.5);
        card.Key("\e[D");
        card.Run(0.5);
        vdp.SetMouse(360, 120, 2);
        card.Run(0.6);
        vdp.SetMouse(380, 120, 0);
        card.Run(1.5);
        Save(vdp, $"vg-{name}{tag}-play2.ppm");
        double t = card.M.Board.Seconds - t0;
        output.WriteLine($"{name}: {(card.Bytes - start) / t:F0} bytes/s while playing, {vdp.SequencesExecuted} sequences");

        card.Key("q");
        Assert.True(card.M.RunUntil(() => vdp.Columns == 80, 20), "Q did not end the game: " + vdp.RowText(0));
        Assert.True(card.M.RunUntil(() => card.M.Text.TrimEnd().EndsWith('*'), 5), "no SCM prompt");
    }

    /// <summary>Text of a row of the card's 40 columns, from a column on.</summary>
    private static string Row(VdpTerminal vdp, int row, int from = 0) => vdp.RowText(row).PadRight(40)[from..].TrimEnd();

    /// <summary>The message area under the chess board: columns 0 to 26.</summary>
    private static string Msg(VdpTerminal vdp, int row) => vdp.RowText(row).PadRight(40)[..27].TrimEnd();

    /// <summary>A click with the left button at x, y of the 320 x 240 graphics: down, then up (the card is asked about every 30 ms).</summary>
    private static void Click(Card card, int x, int y)
    {
        card.Vdp.SetMouse(2 * x, y, 1);
        card.Run(0.25);
        card.Vdp.SetMouse(2 * x, y, 0);
        card.Run(0.25);
    }

    [Theory]
    [InlineData(VdpFirmware.V1_9_9)]
    [InlineData(VdpFirmware.V1_9_10)]
    public async Task Vdp_chess_plays_with_mouse_and_keys(VdpFirmware firmware)
    {
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_games", "chess", "chess.c"), SystemKind.Az80);
        int end = r.Image.Max(s => s.Address + s.Data.Length);
        output.WriteLine($"program and variables 8000h..{end - 1:X4}h");
        Assert.True(end <= 0xE900, $"ends at {end:X4}h, the tables start at E900h");
        var card = new Card(r, firmware);
        var vdp = card.Vdp;
        string tag = firmware == VdpFirmware.V1_9_10 ? "-1910" : "";

        // the start: 26 KB to download, the board, the first message
        Assert.True(card.M.RunUntil(() => Msg(vdp, 28).Contains("Chess"), 90), string.Join("|", Enumerable.Range(24, 6).Select(i => Row(vdp, i))));
        card.Run(0.5);
        Assert.Equal("Z80 Chess", Row(vdp, 0, 27));
        output.WriteLine($"start screen: {card.Bytes} bytes");
        Assert.StartsWith("White> _", Msg(vdp, 29));
        Assert.Equal("a", Row(vdp, 26, 2)[..1]);
        Save(vdp, $"vgc-start{tag}.ppm");

        // e2-e4 with the mouse: squares of 26 pixels from x = 8, rank 8 at the top
        Click(card, 8 + 4 * 26 + 13, 6 * 26 + 13);
        Save(vdp, $"vgc-picked{tag}.ppm");
        Click(card, 8 + 4 * 26 + 13, 4 * 26 + 13);
        Assert.True(card.M.RunUntil(() => Msg(vdp, 28).StartsWith("Z80: "), 60), Msg(vdp, 27) + "|" + Msg(vdp, 28));
        Assert.Equal("White> e2e4", Msg(vdp, 27));
        Assert.True(card.M.RunUntil(() => Row(vdp, 6, 27).Length >= 11, 10), Row(vdp, 6, 27));   // the answer in the list
        Assert.StartsWith("1 e2e4 " + Msg(vdp, 28)[5..], Row(vdp, 6, 27));
        Assert.StartsWith("White> _", Msg(vdp, 29));

        // a move typed, help and the legal moves in the panel
        card.Key("d2d4\r");
        Assert.True(card.M.RunUntil(() => Msg(vdp, 28).StartsWith("Z80: ") && Msg(vdp, 27) == "White> d2d4", 90), Msg(vdp, 27) + "|" + Msg(vdp, 28));
        Assert.True(card.M.RunUntil(() => Row(vdp, 17, 27) == "White to move", 10), Row(vdp, 17, 27));
        card.Run(0.3);
        Save(vdp, $"vgc-moves{tag}.ppm");
        card.Key("help\r");
        Assert.True(card.M.RunUntil(() => Row(vdp, 6, 27) == "Click piece,", 10), Row(vdp, 6, 27));
        card.Key("moves\r");
        Assert.True(card.M.RunUntil(() => Row(vdp, 15, 27).StartsWith("+"), 10), Row(vdp, 15, 27));
        card.Run(0.5);
        Save(vdp, $"vgc-list{tag}.ppm");
        card.Key("xyz\r");
        Assert.True(card.M.RunUntil(() => Msg(vdp, 28) == "? (help)", 10), Msg(vdp, 28));

        card.Key("quit\r");
        Assert.True(card.M.RunUntil(() => vdp.Columns == 80, 20), "quit did not end the program");
        Assert.True(card.M.RunUntil(() => card.M.Text.TrimEnd().EndsWith('*'), 5), "no SCM prompt");
    }

    private void Save(VdpTerminal vdp, string name)
    {
        var px = new int[VdpTerminal.ScreenWidth * VdpTerminal.ScreenHeight * 2];
        vdp.Render(px, 0);
        string path = Path.Combine(Path.GetTempPath(), "z180studio-tests", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        f.Write(Encoding.ASCII.GetBytes("P6\n640 480\n255\n"));
        foreach (int p in px) { f.WriteByte((byte)(p >> 16)); f.WriteByte((byte)(p >> 8)); f.WriteByte((byte)p); }
        output.WriteLine(path);
    }
}
