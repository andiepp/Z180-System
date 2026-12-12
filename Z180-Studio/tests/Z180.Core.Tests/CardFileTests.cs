using System.Text;
using Xunit.Abstractions;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>
/// A VDP game as a .hex file for the card's file manager (CardFiles, firmware 1.9.10 fix 13), sent the way the card
/// sends it: HEX data records back to back at 57600 baud, after every other line a pause of 100 ms. SCM loads it
/// and the start command starts the game, with no "Bad command" on the way.
/// </summary>
[Trait("Category", "Toolchain")]
public class CardFileTests(ITestOutputHelper output)
{
    [Fact]
    public void File_name_is_8_3_in_capitals()
    {
        Assert.Equal("ICE.HEX", CardFiles.FileName(@"x\ice\ice.c"));
        Assert.Equal("SPACERUN.HEX", CardFiles.FileName("space_runner.c"));
    }

    [Fact]
    public Task A_card_file_loads_and_starts_the_game_at_line_speed() => LoadAndStart("ice");

    /// <summary>Chess: 74 KB, 13 s of serial traffic simulated at full load - long, left out of the publish.</summary>
    [Fact]
    [Trait("Category", "Long")]
    public Task A_card_file_loads_and_starts_chess_at_line_speed() => LoadAndStart("chess");

    private async Task LoadAndStart(string name)
    {
        var r = await ScmTargetTests.Build(Path.Combine("c", "vdp_games", name, name + ".c"), SystemKind.Az80);
        Assert.True(r.Success, r.Log);
        string text = CardFiles.Text(r.Image, r.EntryPoint);
        Assert.StartsWith("\r:", text);
        Assert.EndsWith(":00000001FF\rG 8000\r", text);

        var m = new Az80Tests.Machine();
        m.Boot();
        m.Board.Acia.HostFlowControl = false;                 // as on the aZ80: the card's bytes come at line speed
        var vdp = new VdpTerminal(firmware: VdpFirmware.V1_9_10);
        m.Board.ConsoleOutput += b => vdp.Feed([b]);
        vdp.Reply += bytes => m.Board.ConsoleReceive(bytes);
        int start = m.Console.Length;
        m.Type("x");                                          // something typed at the prompt before: the empty line ends it

        // the card: a burst of lines up to (and with) a line that is not a data record, then 100 ms
        double t0 = m.Board.Seconds;
        var burst = new StringBuilder();
        foreach (string line in text.Split('\r')[..^1])
        {
            burst.Append(line).Append('\r');
            bool data = line.Length >= 9 && line[0] == ':' && line[7] == '0' && line[8] == '0';
            if (data) continue;
            m.Type(burst.ToString());
            m.RunUntil(() => m.Board.Acia.PendingInput == 0, 60);          // the card's flush(): all bytes are out
            m.RunUntil(() => false, 0.1);
            burst.Clear();
        }
        double seconds = m.Board.Seconds - t0;
        bool started = m.RunUntil(() => m.Text[start..].Contains("\e["), 3);
        output.WriteLine(Visible(m.Text[start..][..Math.Min(400, m.Text.Length - start)]));
        Assert.True(started);
        string reply = m.Text[start..];
        output.WriteLine($"{name}: {text.Length} bytes, sent in {seconds:F1} s");
        output.WriteLine(reply[..Math.Min(200, reply.Length)].Replace("\r", "\\r").Replace("\n", "\\n").Replace("\e", "<ESC>"));
        Assert.Equal(1, Count(reply, "Bad command"));           // only for the "x" typed before
        Assert.StartsWith("x\r\nBad command\r\n*", reply);
        Assert.Contains("Ready", reply);
        Assert.Contains("G 8000\r\n\e[=40h", reply);          // the game started: vgfx_start
        Assert.InRange(seconds, 0.5, text.Length * 11.0 / 57600 + 1);    // 11 bits a character as SCM sets the 6850
        // the code arrived intact (its first bytes; variables change once the game runs)
        var first = r.Image[0];
        for (int i = 0; i < 64; i++) Assert.Equal(first.Data[i], m.Board.Peek((ushort)(first.Address + i)));
    }

    private static string Visible(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\e", "<ESC>");

    private static int Count(string s, string part)
    {
        int n = 0;
        for (int i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}
