using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The chess example (examples/c/chess) on the simulated systems.</summary>
[Trait("Category", "Toolchain")]
public class ChessTests(ITestOutputHelper output)
{
    private static readonly string Program = Path.Combine("c", "chess", "chess.c");

    /// <summary>The program running on a simulated board; the display and the text it sent.</summary>
    private sealed class Game
    {
        public readonly ISimMachine Machine;
        public readonly GfxDisplay Display = new();
        public readonly StringBuilder Text = new();
        public readonly List<byte> MouseRequests = new();
        private readonly GfxDecoder _decoder = new();

        public Game(BuildResult build, ISimMachine machine, Func<Func<bool>, double, bool> runUntil)
        {
            Machine = machine;
            RunUntil = runUntil;
            _decoder.Frame += f =>
            {
                Display.Execute(f);
                if (f[0] == GfxProtocol.Mouse) MouseRequests.Add(f[1]);
            };
            machine.ConsoleOutput += b => Text.Append(Encoding.Latin1.GetString(_decoder.Feed(new[] { b })));
            foreach (var seg in build.Image)
                for (int i = 0; i < seg.Data.Length; i++) machine.Poke((ushort)(seg.Address + i), seg.Data[i]);
            Send($"g {build.EntryPoint:X4}\r", "White> ");
        }

        public Func<Func<bool>, double, bool> RunUntil { get; }

        /// <summary>Sends text and waits for the reply ending with the given prompt; returns the reply.</summary>
        public string Send(string text, string prompt, double maxSeconds = 120)
        {
            int start = Text.Length;
            int requests = MouseRequests.Count;
            Machine.ConsoleReceive(Encoding.ASCII.GetBytes(text));
            bool ok = RunUntil(() => Text.Length >= start + prompt.Length && EndsWith(prompt)
                                     && (MouseRequests.Count > requests && MouseRequests[^1] == 1 || prompt == "*"), maxSeconds);
            string reply = Text.ToString(start, Text.Length - start);
            Assert.True(ok, $"no '{prompt}' after '{text}': {reply}");
            return reply;
        }

        public void Click(int x, int y, string prompt = "")
        {
            int requests = MouseRequests.Count;
            int start = Text.Length;
            Machine.ConsoleReceive(Encoding.ASCII.GetBytes($"\x1D{x:X3}{y:X2}"));
            Assert.True(RunUntil(() => MouseRequests.Count > requests && MouseRequests[^1] == 1 && EndsWith(prompt) && (prompt == "" || Text.Length > start + 6), 120),
                Text.ToString(start, Text.Length - start));
        }

        /// <summary>Clicks a square (White at the bottom).</summary>
        public void Click(string square, string prompt = "") =>
            Click(8 + 28 * (square[0] - 'a') + 14, 3 + 28 * ('8' - square[1]) + 14, prompt);

        public ushort Pixel(string square, int dx = 1, int dy = 1) =>
            Display.GetPixel(8 + 28 * (square[0] - 'a') + dx, 3 + 28 * ('8' - square[1]) + dy);

        private bool EndsWith(string s)
        {
            if (Text.Length < s.Length) return false;
            for (int i = 0; i < s.Length; i++) if (Text[Text.Length - s.Length + i] != s[i]) return false;
            return true;
        }
    }

    private static readonly Lazy<Task<BuildResult>> Build = new(() => ScmTargetTests.Build(Program));   // takes about 20 s

    private static async Task<Game> StartSc126()
    {
        var build = await Build.Value;
        var m = new ScmBootTests.Machine();
        m.Boot();
        return new Game(build, m.Board, m.Board.RunUntil);
    }

    /// <summary>The display colour C_PANEL contains the byte 05h, which SCM's console output turns into CR LF.</summary>
    private const ushort PanelColour = 0x1905;

    [Fact]
    public async Task Runs_on_the_aZ80()
    {
        var build = await ScmTargetTests.Build(Program, SystemKind.Az80);
        var m = new Az80Tests.Machine();
        m.Boot();
        var g = new Game(build, m.Board, (stop, seconds) =>
        {
            double end = m.Board.Seconds + seconds;
            while (m.Board.Seconds < end) { if (stop()) return true; m.Board.Step(); }
            return stop();
        });
        Assert.Equal(PanelColour, g.Display.GetPixel(234, 100));
        Assert.Contains("nodes 400\r", g.Send("perft 2\r", "White> "));
        Assert.Contains("Z80: ", g.Send("b1c3\r", "White> "));
        double t = g.Machine.Seconds;
        output.WriteLine(g.Send("hint\r", "White> ") + $" {g.Machine.Seconds - t:F1} s");
        g.Click("d2");
        g.Click("d4", "White> ");
        // as Az80BoardTests.Chess_plays_on_the_board: the same times on the real board
        g.Send("new\r", "White> ");
        t = g.Machine.Seconds;
        Assert.Contains("nodes 8902\r", g.Send("perft 3\r", "White> "));
        output.WriteLine($"perft 3: {g.Machine.Seconds - t:F1} s");
        g.Send("fen r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - -\r", "White> ");
        foreach (int level in new[] { 3, 4 })
        {
            g.Send($"level {level}\r", "White> ");
            t = g.Machine.Seconds;
            g.Send("hint\r", "White> ");
            output.WriteLine($"level {level}: {g.Machine.Seconds - t:F1} s");
        }
        Assert.Contains("White> d2d4", g.Text.ToString());
        g.Send("quit\r", "*");
    }

    [Fact]
    public async Task Program_stays_below_its_tables()
    {
        var build = await Build.Value;
        Assert.True(build.Success, build.Log);
        Assert.DoesNotContain(build.Messages, m => m.Kind == MessageKind.Error);
        int end = build.Image.Max(s => s.Address + s.Data.Length);
        output.WriteLine($"program and variables 8000h..{end - 1:X4}h");
        Assert.True(end <= 0xE900, $"ends at {end:X4}h, the tables start at E900h");
    }

    [Theory]
    [InlineData("rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq -", 3, 8902)]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq -", 2, 2039)]
    [InlineData("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - -", 3, 2812)]
    [InlineData("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq -", 3, 9467)]
    [InlineData("rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ -", 2, 1486)]
    public async Task Move_generator_counts_the_known_numbers(string fen, int depth, int expected)
    {
        var g = await StartSc126();
        g.Send($"fen {fen}\r", "White> ");
        double t = g.Machine.Seconds;
        string reply = g.Send($"perft {depth}\r", "White> ");
        output.WriteLine($"{reply.Trim()}  {g.Machine.Seconds - t:F2} s on the board");
        Assert.Contains($"nodes {expected}\r", reply);
    }

    [Fact]
    public async Task Draws_the_board_and_answers_a_typed_move()
    {
        var g = await StartSc126();
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "chess-start.ppm"));
        Assert.Equal(PanelColour, g.Display.GetPixel(234, 100));
        Assert.EndsWith("help shows the commands\r\nWhite> ", g.Text.ToString());
        string reply = g.Send("e2e4\r", "White> ");
        output.WriteLine(reply);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "chess-move.ppm"));
        Assert.Contains("Z180: ", reply);
        Assert.Equal(0xFFFF, g.Pixel("e4", 14, 23));           // the white pawn stands on e4 ...
        Assert.NotEqual(0xFFFF, g.Pixel("e2", 14, 23));        // ... and no longer on e2
        Assert.Contains("Not a legal move", g.Send("e4e6\r", "White> "));
        Assert.Contains("? (help)", g.Send("hello\r", "White> "));
        g.Send("quit\r", "*");
        Assert.Equal(0, g.MouseRequests[^1]);
    }

    [Fact]
    public async Task Plays_moves_by_clicks()
    {
        var g = await StartSc126();
        g.Click("g1");
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "chess-picked.ppm"));
        g.Click("f3", "White> ");
        Assert.Contains("White> g1f3", g.Text.ToString());
        Assert.Contains("Z180: ", g.Text.ToString());
        g.Click(238 + 30, 212);                                 // Undo
        Assert.Equal(0xFFFF, g.Pixel("g1", 14, 23));
        g.Click(238 + 60, 212);                                 // Flip
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "chess-flipped.ppm"));
    }

    [Fact]
    public async Task Finds_mate_castles_promotes_and_captures_en_passant()
    {
        var g = await StartSc126();
        // mate in one for the Z180
        g.Send("fen 6k1/5ppp/8/8/8/8/5PPP/R5K1 w - -\r", "White> ");
        g.Send("go\r", "Chess> ");
        Assert.Contains("Z180: a1a8", g.Text.ToString());
        Assert.Contains("Checkmate: White wins", g.Text.ToString());
        // castling, both notations
        g.Send("fen r3k2r/8/8/8/8/8/8/R3K2R w KQkq -\r", "White> ");
        Assert.Contains("e1c1", g.Send("moves\r", "White> "));
        g.Send("level 1\r", "White> ");
        g.Send("o-o\r", "> ");
        Assert.Equal(0xFFFF, g.Pixel("f1", 14, 23));            // rook
        Assert.Equal(0xFFFF, g.Pixel("g1", 14, 23));            // king
        // en passant
        g.Send("fen 4k3/8/8/3pP3/8/8/8/4K3 w - d6\r", "White> ");
        g.Send("e5d6\r", "> ");
        Assert.NotEqual(0, g.Pixel("d5", 14, 23));
        // underpromotion
        g.Send("fen 8/P6k/8/8/8/8/8/K7 w - -\r", "White> ");
        Assert.Contains("a7a8n", g.Send("moves\r", "White> "));
        g.Send("a7a8r\r", "> ");
        Assert.Contains("a7a8r", g.Text.ToString());
        // stalemate and a wrong position
        Assert.Contains("Stalemate: draw", g.Send("fen 7k/5Q2/6K1/8/8/8/8/8 b - -\r", "Chess> "));
        Assert.Contains("Not a valid position", g.Send("fen 8/8/8/8/8/8/8/8 w - -\r", "White> "));
    }

    /// <summary>Speed of the search, and the stack it needs above the tables (which end at F1FFh).</summary>
    [Fact]
    public async Task Search_speed_and_stack()
    {
        var g = await StartSc126();
        for (int a = 0xF200; a < 0xFB00; a++) g.Machine.Poke((ushort)a, 0xA5);
        foreach (var (fen, level) in new[]
        {
            ("r1bqkbnr/pppp1ppp/2n5/4p3/2B1P3/5N2/PPPP1PPP/RNBQK2R w KQkq -", 5),
            ("r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - -", 5),
            ("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - -", 5),
            ("2rr3k/pp3pp1/1nnqbN1p/3pN3/2pP4/2P3Q1/PPB4P/R4RK1 w - -", 6),
        })
        {
            g.Send($"fen {fen}\r", "White> ");
            g.Send($"level {level}\r", "White> ");
            double t = g.Machine.Seconds;
            var sw = Stopwatch.StartNew();
            string reply = g.Send("hint\r", "White> ", 600);
            Assert.Contains("hint: ", reply);
            output.WriteLine($"{fen}: {reply.Trim().Replace("\r\n", " ")} {g.Machine.Seconds - t:F1} s on the board, {sw.Elapsed.TotalSeconds:F1} s here");
            output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "chess-hint.ppm"));
        }
        int lowest = 0xF200;
        while (g.Machine.Peek((ushort)lowest) == 0xA5) lowest++;
        output.WriteLine($"stack down to {lowest:X4}h");
        Assert.True(lowest > 0xF400, $"the stack reached {lowest:X4}h");
    }
}
