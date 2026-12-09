using System.Text;
using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Graphics;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>
/// The games (examples/c/lander, glider) on the simulated systems: a bot reads the variables of the game and
/// plays with the bytes of the button mode.
/// </summary>
[Trait("Category", "Toolchain")]
public class GameTests(ITestOutputHelper output)
{
    private sealed class Game
    {
        public readonly ISimMachine Machine;
        public readonly GfxDisplay Display = new();
        public readonly StringBuilder Text = new();
        public int Bytes;
        public double LongestPause;
        private double _lastByte;
        private readonly GfxDecoder _decoder = new();
        private readonly Func<Func<bool>, double, bool> _runUntil;
        private readonly BuildResult _build;
        private readonly ButtonSender _buttons = new();

        /// <summary>Paddle and dial as a display that knows them (Studio 1.9, HHB) reports them; off by default.</summary>
        public readonly InputReporter Inputs = new();
        public bool Report;
        public readonly List<(int Note, int Ms)> Sounds = new();

        public Game(BuildResult build, SystemKind system)
        {
            _build = build;
            if (system == SystemKind.Az80)
            {
                var m = new Az80Tests.Machine();
                m.Boot();
                Machine = m.Board;
                _runUntil = (stop, seconds) =>
                {
                    double end = m.Board.Seconds + seconds;
                    while (m.Board.Seconds < end) { if (stop()) return true; m.Board.Step(); }
                    return stop();
                };
            }
            else
            {
                var m = new ScmBootTests.Machine();
                m.Boot();
                Machine = m.Board;
                _runUntil = m.Board.RunUntil;
            }
            _decoder.Frame += f => Display.Execute(f);
            Display.Sound += (note, ms) => Sounds.Add((note, ms));
            Machine.ConsoleOutput += b => { Bytes++; if (Display.ButtonMode) LongestPause = Math.Max(LongestPause, Machine.Seconds - _lastByte); _lastByte = Machine.Seconds; Text.Append(Encoding.Latin1.GetString(_decoder.Feed(new[] { b }))); };
            foreach (var seg in build.Image)
                for (int i = 0; i < seg.Data.Length; i++) Machine.Poke((ushort)(seg.Address + i), seg.Data[i]);
            Machine.ConsoleReceive(Encoding.ASCII.GetBytes($"g {build.EntryPoint:X4}\r"));
        }

        private ushort Address(string name) => _build.Map!.Symbols.TryGetValue("_" + name, out ushort a) ? a : _build.Map.Symbols[name];
        public byte Byte(string name, int index = 0) => Machine.Peek((ushort)(Address(name) + index));
        public short Word(string name, int index = 0) =>
            (short)(Machine.Peek((ushort)(Address(name) + 2 * index)) | Machine.Peek((ushort)(Address(name) + 2 * index + 1)) << 8);

        public bool RunUntil(Func<bool> stop, double seconds) => _runUntil(stop, seconds);

        /// <summary>Runs to the next complete picture with these buttons held.</summary>
        public bool Picture(int buttons, double seconds = 3)
        {
            byte? b = _buttons.Next(buttons, Machine.Seconds * 1000);
            if (b != null) Machine.ConsoleReceive(new[] { b.Value });
            if (Report && Inputs.Next(Display.PaddleMode, Display.DialMode, Machine.Seconds * 1000) is { } m) Machine.ConsoleReceive(m);
            long n = Display.Pictures;
            return RunUntil(() => Display.Pictures > n, seconds);
        }
    }

    private async Task<Game> Start(string name, SystemKind system)
    {
        var build = await ScmTargetTests.Build(Path.Combine("c", name, name + ".c"), system);
        output.WriteLine($"{name} {system}: {build.Size} bytes");
        var g = new Game(build, system);
        Assert.True(g.RunUntil(() => g.Display.ButtonMode && g.Display.Pictures > 2, 5));
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"{name}-{system}-title.ppm"));
        return g;
    }

    /// <summary>Flies to the middle of the next gap. Returns the pictures per second and bytes per picture.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Glider_bot_passes_rocks(SystemKind system)
    {
        var g = await Start("glider", system);
        for (int i = 0; i < 4; i++) g.Picture(3);
        Assert.True(g.RunUntil(() => g.Byte("speed") == 3 && g.Word("rock_x") > 0, 3));
        int rocks = system == SystemKind.Az80 ? 2 : 3;
        double t0 = g.Machine.Seconds, shortest = 9, longest = 0, last = t0;
        long p0 = g.Display.Pictures;
        int b0 = g.Bytes, most = 0;
        bool pictured = false;
        while (g.Byte("crashed") == 0 && g.Word("score") < 25 && g.Machine.Seconds - t0 < 90)
        {
            int next = Enumerable.Range(0, rocks).Where(i => g.Word("rock_x", i) + 24 > 52).OrderBy(i => g.Word("rock_x", i)).First();
            double middle = (g.Byte("rock_top", next) + g.Byte("rock_bottom", next)) / 2.0 - 6;
            double ahead = g.Byte("gy") + g.Word("climb") / 16.0 * 7;
            int bytes = g.Bytes;
            Assert.True(g.Picture(ahead > middle ? 1 : 0));
            most = Math.Max(most, g.Bytes - bytes);
            double now = g.Machine.Seconds;
            if (g.Display.Pictures - p0 > 10) { shortest = Math.Min(shortest, now - last); longest = Math.Max(longest, now - last); }
            last = now;
            if (!pictured && g.Word("score") >= 6)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"glider-{system}.ppm"));
            }
        }
        double seconds = g.Machine.Seconds - t0;
        output.WriteLine($"score {g.Word("score")} in {seconds:F1} s, {(g.Display.Pictures - p0) / seconds:F1} pictures/s ({shortest * 1000:F0}..{longest * 1000:F0} ms), " +
                         $"{(g.Bytes - b0) / (g.Display.Pictures - p0)} bytes per picture, most {most}");
        Assert.True(g.Word("score") >= 25, $"crashed at {g.Word("score")}");
        // let it fall: the end of the game, then a new one, then quit
        Assert.True(g.RunUntil(() => { g.Picture(0); return g.Byte("crashed") != 0; }, 20));
        for (int i = 0; i < 60; i++) g.Picture(0);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"glider-{system}-end.ppm"));
        g.Machine.ConsoleReceive(Encoding.ASCII.GetBytes("q"));
        Assert.True(g.RunUntil(() => g.Text.ToString().TrimEnd().EndsWith('*') && !g.Display.ButtonMode, 5));
        Assert.DoesNotContain('\b', g.Text.ToString()[g.Text.ToString().LastIndexOf("g 8000", StringComparison.OrdinalIgnoreCase)..]);
    }

    /// <summary>Lands on the wide pad: first above it, then down slowly.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Lander_bot_lands(SystemKind system)
    {
        var g = await Start("lander", system);
        for (int i = 0; i < 4; i++) g.Picture(3);
        double t0 = g.Machine.Seconds;
        long p0 = g.Display.Pictures;
        int landings = 0, crashes = 0, score = 0, ships = 3;
        bool pictured = false;
        double last = t0;
        var times = new List<double>();
        short lastY = 0;
        while (landings + crashes < 5 && g.Machine.Seconds - t0 < 150)
        {
            int target = g.Byte("pad_at") * 8 + g.Byte("pad_wide") * 4 - 8;
            double x = g.Word("x") / 64.0, y = g.Word("y") / 64.0, vx = g.Word("vx") / 64.0, vy = g.Word("vy") / 64.0;
            double ground = g.Byte("ground", g.Byte("pad_at")) - 14;
            double wantX = Math.Clamp((target - x) / 30, -1.2, 1.2);
            double wantY = Math.Abs(target - x) > 6 ? 0.1 : y > ground - 25 ? 0.5 : 1.0;
            int buttons = 0;
            if (vy > wantY)
            {
                if (wantX - vx > 0.05) buttons = 1;
                else if (vx - wantX > 0.05) buttons = 2;
                else buttons = 3;
            }
            Assert.True(g.Picture(buttons, 8));
            double now = g.Machine.Seconds;
            if (g.Word("y") != lastY) times.Add((now - last) * 1000);
            lastY = g.Word("y");
            last = now;
            if (!pictured && y > 70)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"lander-{system}.ppm"));
            }
            if (g.Word("score") > score) { landings++; score = g.Word("score"); }
            if (g.Byte("ships") < ships) { crashes++; ships = g.Byte("ships"); }
        }
        double seconds = g.Machine.Seconds - t0;
        output.WriteLine($"{landings} landings, {crashes} crashes, score {score} in {seconds:F0} s, in flight {times.Order().ElementAt(times.Count / 2):F1} ms per picture ({times.Order().ElementAt(times.Count / 20):F1}..{times.Order().ElementAt(times.Count * 19 / 20):F1})");
        Assert.True(landings >= 3, $"{landings} landings");
        output.WriteLine($"longest pause between bytes {g.LongestPause * 1000:F0} ms");
        // no engine: every ship crashes, the game ends
        for (int i = 0; i < 1500 && g.Byte("ships") > 0; i++) g.Picture(0, 8);
        Assert.Equal(0, g.Byte("ships"));
        for (int i = 0; i < 50; i++) g.Picture(0);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"lander-{system}-end.ppm"));
        g.Machine.ConsoleReceive(Encoding.ASCII.GetBytes("q"));
        Assert.True(g.RunUntil(() => g.Text.ToString().TrimEnd().EndsWith('*') && !g.Display.ButtonMode, 5));
    }

    private static (double Median, double Low, double High) Times(List<double> ms)
    {
        var o = ms.Order().ToList();
        return (o[o.Count / 2], o[o.Count / 20], o[o.Count * 19 / 20]);
    }

    private async Task Quit(Game g)
    {
        g.Machine.ConsoleReceive(Encoding.ASCII.GetBytes("q"));
        Assert.True(g.RunUntil(() => g.Text.ToString().TrimEnd().EndsWith('*') && !g.Display.ButtonMode, 5));
        await Task.CompletedTask;
    }

    /// <summary>Drops each block when it is above the tower (with a small error now and then), then misses on purpose.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Tower_bot_builds(SystemKind system)
    {
        var g = await Start("tower", system);
        for (int i = 0; i < 4; i++) g.Picture(3);
        for (int i = 0; i < 8; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("rows"));
        double t0 = g.Machine.Seconds, last = t0;
        var times = new List<double>();
        int cuts = 0, lastWidth = g.Word("w"), narrowest = 999;
        bool pictured = false;
        while (g.Word("height") < 30 && g.Byte("over") == 0 && g.Machine.Seconds - t0 < 120)
        {
            int rows = g.Byte("rows"), target = g.Word("left", rows - 1), before = g.Word("height");
            int x = g.Word("x"), old = x;
            // the press counts one picture later: drop when the next step crosses the target
            g.Picture(0);
            x = g.Word("x");
            int step = x - old;
            times.Add((g.Machine.Seconds - last) * 1000);
            last = g.Machine.Seconds;
            if (step == 0 || Math.Abs(step) > 20) continue;
            if (Math.Abs(x + step - target) <= Math.Abs(step) / 2 + 1 && rows < 9)
            {
                for (int i = 0; i < 40 && g.Word("height") == before && g.Byte("over") == 0; i++) g.Picture(1);
                for (int i = 0; i < 3; i++) g.Picture(0);
                if (g.Word("w") < lastWidth) cuts++;
                lastWidth = g.Word("w");
                narrowest = Math.Min(narrowest, lastWidth);
            }
            if (!pictured && g.Word("height") == 14)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"tower-{system}.ppm"));
            }
        }
        var t = Times(times);
        output.WriteLine($"height {g.Word("height")} in {g.Machine.Seconds - t0:F0} s, {cuts} cuts, width now {g.Word("w")}, narrowest {narrowest}; swinging {t.Median:F1} ms per picture ({t.Low:F1}..{t.High:F1})");
        Assert.True(g.Word("height") >= 15, $"height {g.Word("height")}");
        Assert.True(cuts > 0);
        // press at once, at the edge: beside the tower sooner or later
        for (int i = 0; i < 400 && g.Byte("over") == 0; i++) g.Picture(i % 8 < 4 ? 1 : 0);
        Assert.Equal(1, g.Byte("over"));
        for (int i = 0; i < 70; i++) g.Picture(0);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"tower-{system}-end.ppm"));
        await Quit(g);
    }

    /// <summary>Leaves the orbit when the straight line ahead meets the next planet.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Orbit_bot_hops(SystemKind system)
    {
        var g = await Start("orbit", system);
        for (int i = 0; i < 4; i++) g.Picture(3);
        for (int i = 0; i < 6; i++) g.Picture(0);
        double t0 = g.Machine.Seconds, last = t0;
        var times = new List<double>();
        double sinceHop = t0;
        int level = 1, hops = 0, lostShips = 0, ships = 3, home = 0;
        bool pictured = false;
        while (g.Byte("level") < 16 && g.Byte("ships") > 0 && g.Machine.Seconds - t0 < 400)
        {
            int buttons = 0;
            if (g.Byte("flying") == 0 && g.Byte("home") < 3)
            {
                home = g.Byte("home");
                double a = (ushort)g.Word("angle") / 65536.0 * 2 * Math.PI, turn = g.Word("turn") / 65536.0 * 2 * Math.PI;
                a += 1 * turn;       // the press counts one picture later
                double r = g.Byte("orbit"), px = g.Word("planet_x", home) + r * Math.Cos(a), py = g.Byte("planet_y", home) + r * Math.Sin(a);
                double ux = -Math.Sin(a) * Math.Sign(turn), uy = Math.Cos(a) * Math.Sign(turn);
                double tx = g.Word("planet_x", home + 1) - px, ty = g.Byte("planet_y", home + 1) - py;
                double along = tx * ux + ty * uy, across = Math.Abs(tx * uy - ty * ux);
                bool rock = false;
                for (int i = 0; i < g.Byte("rock_count"); i++)
                {
                    double kx = g.Word("rock_x", i) - px, ky = g.Byte("rock_y", i) - py, k = kx * ux + ky * uy;
                    if (k > 0 && k < along && Math.Abs(kx * uy - ky * ux) < 11) rock = true;
                }
                if (along > 0 && across < g.Byte("ring", home + 1) * 0.6 && !rock) buttons = 1;
            }
            bool was = g.Byte("flying") == 1;
            Assert.True(g.Picture(buttons, 8));
            if (was && g.Byte("flying") == 0 && g.Byte("lost") == 0 && g.Byte("home") != home) { hops++; sinceHop = g.Machine.Seconds; }
            if (g.Byte("ships") < ships) sinceHop = g.Machine.Seconds;
            Assert.True(g.Machine.Seconds - sinceHop < 30, $"no way out of planet {home} in level {level}");
            if (g.Byte("ships") < ships) { lostShips++; ships = g.Byte("ships"); }
            if (g.Byte("level") != level) { level = g.Byte("level"); sinceHop = g.Machine.Seconds; }
            else times.Add((g.Machine.Seconds - last) * 1000);
            last = g.Machine.Seconds;
            if (!pictured && level == 3 && g.Byte("flying") == 1 && g.Byte("trail_n") > 8)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"orbit-{system}.ppm"));
            }
        }
        var t = Times(times);
        output.WriteLine($"level {g.Byte("level")}, {hops} hops, {lostShips} ships lost, score {g.Word("score")} in {g.Machine.Seconds - t0:F0} s; {t.Median:F1} ms per picture ({t.Low:F1}..{t.High:F1})");
        Assert.True(g.Byte("level") >= 8, $"level {g.Byte("level")}");
        // launch at once again and again: the ships get lost
        for (int i = 0; i < 4000 && g.Byte("ships") > 0; i++) g.Picture(i % 8 < 4 ? 1 : 0, 8);
        Assert.Equal(0, g.Byte("ships"));
        for (int i = 0; i < 50; i++) g.Picture(0, 8);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"orbit-{system}-end.ppm"));
        await Quit(g);
    }

    /// <summary>Catches every bit of three words with the right button, then always presses the wrong one.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Bit_catcher_bot_spells_words(SystemKind system)
    {
        var g = await Start("bits", system);
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 6; i++) g.Picture(0);
        double t0 = g.Machine.Seconds, last = t0;
        var times = new List<double>();
        var spelled = new StringBuilder();
        int letters = 0, score = 0, release = 0, count = 0;
        byte leds = 0;
        bool pictured = false;
        while (g.Byte("words_done") < 3 && g.Byte("lives") > 0 && g.Machine.Seconds - t0 < 240)
        {
            int buttons = 0;
            if (release > 0) release--;
            else if (g.Byte("falling") > 0 && g.Word("bit_y") / 16 > 156 && g.Word("bit_y") / 16 < 178)
            {
                buttons = (g.Byte("letter") >> g.Byte("bit_no") & 1) != 0 ? 2 : 1;
                release = 3;
            }
            Assert.True(g.Picture(buttons, 8));
            if (count == g.Byte("falling") && count > 0) times.Add((g.Machine.Seconds - last) * 1000);
            count = g.Byte("falling");
            last = g.Machine.Seconds;
            byte leds1 = system == SystemKind.Az80 ? ((Az80Board)g.Machine).Leds : ((Sc126Board)g.Machine).Leds;
            if (leds1 != 0) leds = leds1;
            if (g.Byte("letters") > letters) { letters = g.Byte("letters"); spelled.Append((char)leds); }
            if (g.Byte("letters") < letters) { letters = 0; spelled.Append(' '); }
            score = Math.Max(score, g.Word("score"));
            if (!pictured && g.Byte("falling") == 3 && g.Byte("letters") > 0 && g.Byte("caught") != 0)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"bits-{system}.ppm"));
            }
        }
        var t = Times(times);
        output.WriteLine($"{g.Byte("words_done")} words, {g.Byte("lives")} lives, score {g.Word("score")} in {g.Machine.Seconds - t0:F0} s: \"{spelled}\"; {t.Median:F1} ms per picture ({t.Low:F1}..{t.High:F1})");
        Assert.Equal(3, g.Byte("words_done"));
        Assert.Equal(5, g.Byte("lives"));
        Assert.All(spelled.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries), w => Assert.Contains(w, new[] { "BIT", "Z80", "CPU", "RAM", "ROM" }));
        // always the wrong button
        for (int i = 0; i < 3000 && g.Byte("lives") > 0; i++)
        {
            bool zone = g.Byte("falling") > 0 && g.Word("bit_y") / 16 > 156;
            g.Picture(!zone || i % 8 > 3 ? 0 : (g.Byte("letter") >> g.Byte("bit_no") & 1) != 0 ? 1 : 2, 8);
        }
        Assert.Equal(0, g.Byte("lives"));
        for (int i = 0; i < 40; i++) g.Picture(0, 8);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"bits-{system}-end.ppm"));
        await Quit(g);
    }

    /// <summary>Plays against the computer, going where the most free cells can be reached.</summary>
    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Light_trail_bot_beats_the_computer(SystemKind system)
    {
        var g = await Start("trail", system);
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 6; i++) g.Picture(0);
        Assert.Equal(0, g.Byte("two_players"));
        double t0 = g.Machine.Seconds, last = t0;
        var times = new List<double>();
        int[] dx = { 0, 1, 0, -1 }, dy = { -1, 0, 1, 0 };
        // how many cells the bot reaches before the computer, minus the other way round, when it moves to x, y
        int Ground(bool[] free, int x, int y)
        {
            if (x is < 0 or >= 80 || y is < 0 or >= 56 || !free[y * 80 + x]) return -9999;
            var owner = new byte[80 * 56];
            int other = g.Byte("light", 11) * 80 + g.Byte("light", 10), balance = 0;
            var queue = new Queue<int>();
            owner[y * 80 + x] = 1;
            queue.Enqueue(y * 80 + x);
            if (g.Byte("light", 10) < 80 && g.Byte("light", 11) < 56) { owner[other] = 2; queue.Enqueue(other); }
            while (queue.Count > 0)
            {
                int c = queue.Dequeue();
                balance += owner[c] == 1 ? 1 : -1;
                for (int d = 0; d < 4; d++)
                {
                    int nx = c % 80 + dx[d], ny = c / 80 + dy[d], n = ny * 80 + nx;
                    if (nx is < 0 or >= 80 || ny is < 0 or >= 56 || !free[n] || owner[n] != 0) continue;
                    owner[n] = owner[c];
                    queue.Enqueue(n);
                }
            }
            return balance;
        }
        int release = 0, cell = -1, crashes = 0;
        bool pictured = false;
        // light_t: at(2) x y dir turn turn2 crashed
        while (g.Word("score") < 2 && g.Byte("lives") > 0 && g.Machine.Seconds - t0 < 400)
        {
            int buttons = 0;
            int x = g.Byte("light", 2), y = g.Byte("light", 3), dir = g.Byte("light", 4), turn = g.Byte("light", 5);
            if (release > 0) release--;
            else if (turn == 0 && y * 80 + x != cell && g.Byte("light", 7) == 0)
            {
                cell = y * 80 + x;
                var free = new bool[80 * 56];
                for (int k = 0; k < free.Length; k++) free[k] = g.Machine.Peek((ushort)(0xC000 + (k / 80 + 1) * 82 + k % 80 + 1)) == 0;
                int ahead = Ground(free, x + dx[dir], y + dy[dir]), l = Ground(free, x + dx[(dir + 3) & 3], y + dy[(dir + 3) & 3]), r = Ground(free, x + dx[(dir + 1) & 3], y + dy[(dir + 1) & 3]);
                if (Math.Max(l, r) > ahead + 8)
                {
                    buttons = l > r ? 1 : 2;
                    release = 1;
                }
            }
            Assert.True(g.Picture(buttons, 8));
            if (g.Byte("phase") != 0 && g.Byte("light", 7) == 0 && g.Byte("light", 15) == 0) times.Add((g.Machine.Seconds - last) * 1000);
            last = g.Machine.Seconds;
            if (!pictured && g.Word("score") == 1 && g.Byte("light", 7) == 0 && Enumerable.Range(0, 82 * 58).Count(i => g.Machine.Peek((ushort)(0xC000 + i)) is 1 or 2) > 160)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"trail-{system}.ppm"));
            }
            crashes = 3 - g.Byte("lives");
        }
        var t = Times(times);
        output.WriteLine($"{g.Word("score")} rounds won, {crashes} lost in {g.Machine.Seconds - t0:F0} s; {t.Median:F1} ms per picture ({t.Low:F1}..{t.High:F1})");
        Assert.True(g.Word("score") >= 1, $"score {g.Word("score")}");
        // straight on: the computer wins the rest
        for (int i = 0; i < 6000 && g.Byte("lives") > 0; i++) g.Picture(0, 8);
        Assert.Equal(0, g.Byte("lives"));
        for (int i = 0; i < 70; i++) g.Picture(0, 8);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"trail-{system}-end.ppm"));
        // back to the title, two players: only the left one presses and turns into its own trail
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 20; i++) g.Picture(0);
        for (int i = 0; i < 4; i++) g.Picture(2);
        for (int i = 0; i < 6; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("two_players"));
        for (int i = 0; i < 3000 && g.Byte("wins", 1) < 5; i++) g.Picture(i % 8 < 4 ? 1 : 0, 8);
        Assert.Equal(5, g.Byte("wins", 1));
        Assert.Equal(0, g.Byte("wins", 0));
        for (int i = 0; i < 60; i++) g.Picture(0, 8);
        await Quit(g);
    }

    /// <summary>Lander with a paddle (Studio 1.9, HHB poti): the paddle is the throttle, the engine sounds, the LED is on.</summary>
    [Fact]
    public async Task Lander_paddle_is_the_throttle()
    {
        var g = await Start("lander", SystemKind.Sc126);
        Assert.True(g.Display.PaddleMode);
        g.Report = true;
        g.Inputs.Paddle = 0;
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 8; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("game_paddled"));
        Assert.Equal(1, g.Byte("game_extras"));
        // engine off: the ship falls
        short y0 = g.Word("y");
        for (int i = 0; i < 10; i++) g.Picture(0);
        Assert.True(g.Word("y") > y0, "falls without throttle");
        Assert.Equal(1, g.Display.LedState);
        // full throttle: it climbs, the engine sounds
        g.Inputs.Paddle = 255;
        for (int i = 0; i < 25; i++) g.Picture(0);
        short vy = g.Word("vy");
        Assert.True(vy < 0, $"climbs at full throttle, vy {vy}");
        Assert.Contains(g.Sounds, s => s.Note == 28 + (255 >> 3) && s.Ms == 0);
        output.WriteLine($"vy {vy}, fuel {g.Word("fuel")}, sounds {string.Join(" ", g.Sounds)}");
        // hover: about a third
        g.Inputs.Paddle = 0;
        for (int i = 0; i < 6; i++) g.Picture(0);
        Assert.Contains(g.Sounds, s => s.Note == 0);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "lander-paddle.ppm"));
        await Quit(g);
        Assert.Equal(0, g.Display.LedState);
    }

    /// <summary>Lander on a display whose paddle nobody touches (Studio's slider stays in the middle): the buttons
    /// are the engines, without a button no flame; the paddle takes over once it moves.</summary>
    [Fact]
    public async Task Lander_buttons_fly_until_the_paddle_moves()
    {
        var g = await Start("lander", SystemKind.Sc126);
        g.Report = true;
        g.Inputs.Paddle = 128;
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 8; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("game_paddled"));
        Assert.Equal(0, g.Byte("use_paddle"));
        Assert.Equal(0, g.Byte("flame_l") + g.Byte("flame_r"));
        for (int i = 0; i < 3; i++) g.Picture(1);
        Assert.Equal(6, g.Byte("flame_l"));
        Assert.Equal(0, g.Byte("flame_r"));
        for (int i = 0; i < 3; i++) g.Picture(0);
        Assert.Equal(0, g.Byte("flame_l"));
        // the player moves the slider: now it is the throttle
        g.Inputs.Paddle = 200;
        for (int i = 0; i < 4; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("use_paddle"));
        Assert.True(g.Byte("flame_l") > 0 && g.Byte("flame_l") == g.Byte("flame_r"), "both flames follow the throttle");
        await Quit(g);
    }

    /// <summary>Lander with a paddle display: after the first crash the second ship still answers the buttons
    /// (user report: "the second ship does not react").</summary>
    [Fact]
    public async Task Lander_second_ship_answers_the_buttons()
    {
        var g = await Start("lander", SystemKind.Sc126);
        g.Report = true;
        g.Inputs.Paddle = 128;
        for (int i = 0; i < 4; i++) g.Picture(1);
        // the first ship falls and crashes
        Assert.True(g.RunUntil(() => { g.Picture(0, 1); return g.Byte("ships") == 2; }, 60), "first ship crashed");
        // the second ship: wait until it flies, then press A
        Assert.True(g.RunUntil(() => { g.Picture(0, 1); return g.Word("y") < 30 * 64; }, 30), "second ship starts");
        short vy0 = g.Word("vy");
        for (int i = 0; i < 8; i++) g.Picture(1);
        output.WriteLine($"ship 2: flame_l {g.Byte("flame_l")}, vy {vy0} -> {g.Word("vy")}, fuel {g.Word("fuel")}, held {g.Byte("game_held")}, quit {g.Byte("game_quit")}");
        Assert.Equal(6, g.Byte("flame_l"));
        await Quit(g);
    }

    /// <summary>Lander played with the paddle: ship 1 climbs, then falls with the throttle closed and crashes;
    /// ship 2 must climb again when the paddle opens.</summary>
    [Fact]
    public async Task Lander_second_ship_answers_the_paddle()
    {
        var g = await Start("lander", SystemKind.Sc126);
        g.Report = true;
        g.Inputs.Paddle = 128;
        for (int i = 0; i < 4; i++) g.Picture(1);
        g.Inputs.Paddle = 200;
        for (int i = 0; i < 30; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("use_paddle"));
        g.Inputs.Paddle = 0;
        Assert.True(g.RunUntil(() => { g.Picture(0, 1); return g.Byte("ships") == 2; }, 60), "first ship crashed");
        Assert.True(g.RunUntil(() => { g.Picture(0, 1); return g.Word("y") < 30 * 64 && g.Word("fuel") == 400; }, 30), "second ship starts");
        for (int i = 0; i < 20; i++) g.Picture(0);                    // falls with the throttle closed
        short vy1 = g.Word("vy");
        g.Inputs.Paddle = 255;
        for (int i = 0; i < 12; i++) g.Picture(0);
        output.WriteLine($"ship 2: paddle {g.Byte("game_paddle")}, use {g.Byte("use_paddle")}, flame_l {g.Byte("flame_l")}, vy {vy1} -> {g.Word("vy")}, y {g.Word("y") >> 6}, fuel {g.Word("fuel")}, in_kind {g.Byte("game_in_kind")}");
        Assert.True(vy1 > 0, "ship 2 falls first");
        Assert.True(g.Word("vy") < vy1, "ship 2 brakes at full throttle");
        await Quit(g);
    }

    /// <summary>Safe Cracker with a dial (Studio 1.9, HHB encoder): the dial turns the pointer to the mark,
    /// the LED lights on it.</summary>
    [Fact]
    public async Task Safe_cracker_dial_turns_the_pointer()
    {
        var g = await Start("safe", SystemKind.Sc126);
        Assert.True(g.Display.DialMode);
        g.Report = true;
        g.Inputs.Dial = 40;
        for (int i = 0; i < 4; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("game_dialed"));
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 8; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("by_dial"));
        ushort a0 = (ushort)g.Word("angle");
        for (int i = 0; i < 10; i++) g.Picture(0);
        Assert.Equal(a0, (ushort)g.Word("angle"));                       // still without the dial
        // turn to the mark, one step per picture
        int steps = 0;
        while (steps < 120)
        {
            int diff = (sbyte)(byte)(((ushort)g.Word("angle") >> 8) - g.Byte("target"));
            if (Math.Abs(diff) <= 1) break;
            g.Inputs.Dial += diff < 0 ? 1 : -1;
            steps++;
            g.Picture(0);
            g.Picture(0);
        }
        for (int i = 0; i < 4; i++) g.Picture(0);
        output.WriteLine($"{steps} steps, angle {(ushort)g.Word("angle") >> 8}, target {g.Byte("target")}, sounds {g.Sounds.Count}");
        Assert.Equal(1, g.Display.LedState);                            // on the mark
        Assert.Contains(g.Sounds, s => s.Note == 84);
        Assert.Contains(g.Sounds, s => s.Note == 96);
        g.Picture(1);
        for (int i = 0; i < 6; i++) g.Picture(0);
        Assert.Equal(1, g.Byte("digit"));
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, "safe-dial.ppm"));
        await Quit(g);
    }

    /// <summary>Plays a game with a bot until done(), then lets it be lost by lose(), then quits. Returns the times of the pictures.</summary>
    private async Task Bot(string name, SystemKind system, Func<Game, int> bot, Func<Game, bool> done, Func<Game, int, int> lose, Func<Game, bool> over,
        Func<Game, string> report, double seconds = 240)
    {
        var g = await Start(name, system);
        for (int i = 0; i < 4; i++) g.Picture(1);
        for (int i = 0; i < 8; i++) g.Picture(0);
        double t0 = g.Machine.Seconds, last = t0;
        var times = new List<double>();
        bool pictured = false;
        while (!done(g) && !over(g) && g.Machine.Seconds - t0 < seconds)
        {
            Assert.True(g.Picture(bot(g), 8));
            times.Add((g.Machine.Seconds - last) * 1000);
            last = g.Machine.Seconds;
            if (!pictured && g.Machine.Seconds - t0 > 12)
            {
                pictured = true;
                output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"{name}-{system}.ppm"));
            }
        }
        var t = Times(times);
        output.WriteLine($"{report(g)} in {g.Machine.Seconds - t0:F0} s; {t.Median:F1} ms per picture ({t.Low:F1}..{t.High:F1})");
        Assert.True(done(g), report(g));
        for (int i = 0; i < 6000 && !over(g); i++) g.Picture(lose(g, i), 8);
        Assert.True(over(g), "not over: " + report(g));
        for (int i = 0; i < 60; i++) g.Picture(0, 8);
        output.WriteLine(GraphicsTests.SaveScreenshot(g.Display, $"{name}-{system}-end.ppm"));
        await Quit(g);
    }

    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Safe_cracker_bot_opens_safes(SystemKind system)
    {
        int release = 0;
        await Bot("safe", system, g =>
        {
            if (release > 0) { release--; return 0; }
            int next = (ushort)(g.Word("angle") + g.Word("speed")) >> 8;
            int d = Math.Abs((int)(sbyte)(byte)(next - g.Byte("target")));
            if (d > (g.Byte("width") >> 1) - 1) return 0;
            release = 3;
            return 1;
        }, g => g.Byte("safes") >= 4, (g, i) => i % 30 == 0 ? 1 : 0, g => g.Byte("tries") == 0,
        g => $"{g.Byte("safes")} safes, {g.Byte("tries")} tries, score {g.Word("score")}");
    }

    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Ice_rider_bot_rides(SystemKind system)
    {
        int release = 0;
        await Bot("ice", system, g =>
        {
            if (release > 0) { release--; return 0; }
            int y = g.Word("y"), r = Math.Clamp((y - 14 + 24) / 20, 0, 11);
            int way = g.Word("way", r), room = g.Byte("room");
            double x = g.Word("x") / 16.0 + 4;
            int dir = (sbyte)g.Byte("dir");
            if (dir > 0 && x > way + room / 3 || dir < 0 && x < way - room / 3) { release = 2; return 1; }
            return 0;
        }, g => g.Byte("slopes") >= 6, (g, i) => 0, g => g.Byte("crashed") != 0,
        g => $"{g.Byte("slopes")} slopes, score {g.Word("score")}");
    }

    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Signal_box_bot_routes_trains(SystemKind system)
    {
        int release = 0;
        await Bot("signal", system, g =>
        {
            if (release > 0) { release--; return 0; }
            // the trains next at the points
            int first = -1, second = -1, bestA = int.MaxValue, bestB = int.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                int d = g.Word("train_d", i);
                if (d < 0) continue;
                int x = d / 16, way = g.Byte("train_way", i);
                if (way == 0 && 90 - x < bestA) { bestA = 90 - x; first = i; }
                if (way == 2 && 170 - x < bestB && x + 8 < 170) { bestB = 170 - x; second = i; }
            }
            int buttons = 0;
            if (first >= 0 && g.Byte("points1") != (g.Byte("train_c", first) == 0 ? 0 : 1)) buttons |= 1;
            if (second < 0 && first >= 0 && g.Byte("train_c", first) != 0) second = first;
            if (second >= 0 && g.Byte("points2") != (g.Byte("train_c", second) == 2 ? 1 : 0)) buttons |= 2;
            if (buttons == 3) buttons = 1;    /* both at once would be Space: one after the other */
            if (buttons != 0) release = 2;
            return buttons;
        }, g => g.Word("score") >= 25, (g, i) => i % 20 == 0 ? 3 : 0, g => g.Byte("lives") == 0,
        g => $"score {g.Word("score")}, {g.Byte("lives")} lives, speed {g.Byte("speed")}", 300);
    }

    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Lane_change_bot_drives(SystemKind system)
    {
        int release = 0;
        await Bot("lanes", system, g =>
        {
            if (release > 0) { release--; return 0; }
            int lane = g.Byte("lane");
            if (g.Byte("px") != 100 + lane * 40 + 8) return 0;
            // per lane: pictures until a car there touches your car (999: none), and whether one is beside it
            int step = Math.Max(1, g.Byte("speed") / 16);
            int[] meet = { 999, 999, 999 };
            bool[] beside = new bool[3];
            for (int i = 0; i < 5; i++)
            {
                int y = g.Word("car_y", i);
                if (y < -1000) continue;
                y /= 16;
                int l = g.Byte("car_lane", i);
                if (y >= 190 + 36) continue;                            /* already past */
                if (y + 36 + 5 * step > 190) beside[l] = true;          /* there within the 4 pictures of a change */
                meet[l] = Math.Min(meet[l], Math.Max(0, (190 + 2 - (y + 36)) / step));
            }
            if (meet[lane] > 40) return 0;
            int target = lane;
            for (int l = 0; l < 3; l++)
            {
                bool way = !beside[l] && (Math.Abs(l - lane) < 2 || !beside[1]);
                if (way && meet[l] > meet[target]) target = l;
            }
            if (target == lane) return 0;
            release = 2;
            return target < lane ? 1 : 2;
        }, g => g.Word("score") >= 20, (g, i) => 0, g => g.Byte("crashed") != 0,
        g => $"score {g.Word("score")}, speed {g.Byte("speed")}");
    }

    [Theory]
    [InlineData(SystemKind.Sc126)]
    [InlineData(SystemKind.Az80)]
    public async Task Spiral_bot_finds_the_gaps(SystemKind system)
    {
        int walls = system == SystemKind.Az80 ? 1 : 2;
        await Bot("spiral", system, g =>
        {
            int near = -1, r = int.MaxValue;
            for (int i = 0; i < walls; i++)
            {
                int w = g.Word("wall_r", i);
                if (w > 0 && w / 16 >= 38 && w < r) { r = w; near = i; }
            }
            if (near < 0) return 0;
            int middle = (byte)(g.Byte("wall_turn", near) + g.Byte("wall_gap", near) * 256 / 6 + 256 / 12);
            int diff = (sbyte)(byte)(middle - g.Byte("you"));
            return Math.Abs(diff) <= 6 ? 0 : diff < 0 ? 1 : 2;
        }, g => g.Word("score") >= 24, (g, i) => 0, g => g.Byte("crashed") != 0,
        g => $"score {g.Word("score")}, speed {g.Byte("shrink")}, spin {g.Byte("spin")}");
    }

    /// <summary>
    /// For the real boards: plays the glider by looking at the picture (colours of the glider and the rocks),
    /// as memory cannot be read while a program runs. Returns the seconds it flew.
    /// </summary>
    internal static async Task<double> PlayGlider(Debugging.ScmTarget target, BuildResult build, double maxSeconds, Action<string> log)
    {
        var display = new GfxDisplay();
        var decoder = new GfxDecoder();
        var text = new StringBuilder();
        var pictures = new List<double>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        target.ConsoleOutput += data =>
        {
            byte[] t = decoder.Feed(data);
            lock (text) text.Append(Encoding.Latin1.GetString(t));
        };
        decoder.Frame += f =>
        {
            display.Execute(f);
            if (f[0] == GfxProtocol.Show) lock (pictures) pictures.Add(sw.Elapsed.TotalMilliseconds);
        };
        _ = target.StartAsync(build, stopAtEntry: false);
        async Task Until(Func<bool> done, double seconds, string what)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (!done()) { Assert.True(DateTime.UtcNow < end, what); await Task.Delay(5); }
        }
        var buttons = new ButtonSender();
        void Hold(int state)
        {
            byte? b = buttons.Next(state, sw.Elapsed.TotalMilliseconds);
            if (b != null) target.SendConsole(new[] { b.Value });
        }
        await Until(() => display.ButtonMode && display.Pictures > 3, 60, "no title");
        ushort rock = GfxProtocol.Rgb(0x70, 0x50, 0x38), craft = GfxProtocol.Rgb(255, 208, 64);
        await Until(() => { Hold(3); return display.GetShownPixel(10, 15) == rock; }, 10, "game not started");
        double start = sw.Elapsed.TotalSeconds;
        int first;
        lock (pictures) first = pictures.Count;
        double lastY = 110, climb = 0, lastTime = sw.Elapsed.TotalMilliseconds;
        double lost = -1;
        while (sw.Elapsed.TotalSeconds - start < maxSeconds)
        {
            long n = display.Pictures;
            while (display.Pictures == n && sw.Elapsed.TotalSeconds - start < maxSeconds) { Hold(buttons.State); await Task.Delay(2); }
            // the glider: its highest pixel in the middle column; the last pixel rows of the wing
            int y = -1;
            for (int i = 20; i < 228 && y < 0; i++) if (display.GetShownPixel(68, i) == craft) y = i;
            if (y < 0)
            {
                // crashed
                if (lost < 0) lost = sw.Elapsed.TotalSeconds;
                if (sw.Elapsed.TotalSeconds - lost > 0.5) break;
                continue;
            }
            lost = -1;
            double now = sw.Elapsed.TotalMilliseconds;
            double dt = Math.Max(1, (now - lastTime) / 40);
            climb = 0.5 * climb + 0.5 * (y - lastY) / dt;
            lastY = y;
            lastTime = now;
            double middle = 118;
            for (int x = 54; x < 320; x += 2)
            {
                if (display.GetShownPixel(x, 24) != rock || display.GetShownPixel(x + 6, 24) != rock) continue;
                int c = Math.Min(x + 11, 318), top = 20, bottom = 227;
                while (top < 227 && display.GetShownPixel(c, top) == rock) top++;
                while (bottom > 20 && display.GetShownPixel(c, bottom) == rock) bottom--;
                if (bottom - top > 40) { middle = (top + bottom) / 2.0 - 4; break; }
            }
            buttons.State = y + climb * 8 > middle ? 1 : 0;
            Hold(buttons.State);
        }
        double flown = sw.Elapsed.TotalSeconds - start;
        List<double> times;
        lock (pictures) times = pictures.Skip(first).Zip(pictures.Skip(first + 1), (a, b) => b - a).ToList();
        log($"flew {flown:F1} s, {times.Count / flown:F1} pictures/s, intervals at the PC: median {times.Order().ElementAt(times.Count / 2):F0} ms, longest {times.Max():F0} ms");
        GraphicsTests.SaveScreenshot(display, $"glider-board-{target.BoardName}.ppm");
        target.SendConsole("q"u8);
        await Until(() => !display.ButtonMode, 10, "button mode still on");
        await Until(() => target.LastStop == Debugging.StopReason.Exited, 10, "did not return to SCM");
        return flown;
    }

    /// <summary>
    /// For the real boards: lets the lander crash again and again (the ground is a long run of frames) and
    /// checks that every byte arrives: nothing but the prompt may remain as text.
    /// </summary>
    internal static async Task<string> WatchLander(Debugging.ScmTarget target, BuildResult build, double seconds, Action<string> log)
    {
        var display = new GfxDisplay();
        var decoder = new GfxDecoder();
        var text = new StringBuilder();
        long bytes = 0;
        var raw = new Queue<byte>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double lastData = 0, gap = 0;
        bool playing = false;
        decoder.Frame += f => display.Execute(f);
        target.ConsoleOutput += data =>
        {
            byte[] t = decoder.Feed(data);
            lock (text)
            {
                double now = sw.Elapsed.TotalMilliseconds;
                if (playing) gap = Math.Max(gap, now - lastData);
                lastData = now;
                bytes += data.Length;
                foreach (byte b in data) { raw.Enqueue(b); if (raw.Count > 120) raw.Dequeue(); }
                if (t.Length > 0)
                {
                    text.Append(Encoding.Latin1.GetString(t));
                    if (playing) log($"{now / 1000:F2} s: text {BitConverter.ToString(t)} after {BitConverter.ToString(raw.ToArray())}");
                }
            }
        };
        _ = target.StartAsync(build, stopAtEntry: false);
        var end = DateTime.UtcNow.AddSeconds(60);
        while (!(display.ButtonMode && display.Pictures > 3)) { Assert.True(DateTime.UtcNow < end, "no title"); await Task.Delay(5); }
        lock (text) { text.Clear(); playing = true; }
        var buttons = new ButtonSender();
        double start = sw.Elapsed.TotalSeconds;
        while (sw.Elapsed.TotalSeconds - start < seconds)
        {
            // a press every 3 s starts the next game
            byte? b = buttons.Next((sw.Elapsed.TotalSeconds % 3) < 0.4 ? 3 : 0, sw.Elapsed.TotalMilliseconds);
            if (b != null) target.SendConsole(new[] { b.Value });
            await Task.Delay(5);
        }
        string leaked;
        lock (text) { leaked = text.ToString(); playing = false; }
        log($"{bytes} bytes, {display.Pictures} pictures, longest pause {gap:F0} ms, {leaked.Length} characters of text");
        target.SendConsole("q"u8);
        end = DateTime.UtcNow.AddSeconds(10);
        while (target.LastStop != Debugging.StopReason.Exited && DateTime.UtcNow < end) await Task.Delay(20);
        return leaked;
    }

    [Fact]
    public void Button_sender_sends_changes_repeats_and_two_releases()
    {
        var s = new ButtonSender();
        Assert.Null(s.Next(0, 0));
        Assert.Equal(0x1D, s.Next(1, 100)!.Value);
        Assert.Null(s.Next(1, 115));
        Assert.Equal(0x1F, s.Next(3, 120)!.Value);
        Assert.Null(s.Next(0, 125));                 // at most one byte in 10 ms
        Assert.Equal(0x1C, s.Next(0, 131)!.Value);
        Assert.Null(s.Next(0, 160));
        Assert.Equal(0x1C, s.Next(0, 181)!.Value);   // released: again, in case the first got lost
        Assert.Null(s.Next(0, 400));
        Assert.Equal(0x1E, s.Next(2, 500)!.Value);
        Assert.Null(s.Next(2, 580));
        Assert.Equal(0x1E, s.Next(2, 601)!.Value);   // held: again
    }

    [Fact]
    public void Show_frame_shows_complete_pictures()
    {
        var g = new GfxDisplay();
        var px = new int[GfxDisplay.Width * GfxDisplay.Height];
        g.Execute(GfxProtocol.Frame(GfxProtocol.Clear, 0xFFFF)[2..]);
        g.Execute(new byte[] { GfxProtocol.Show });
        g.Execute(GfxProtocol.Frame(GfxProtocol.Clear, 0x0000)[2..]);
        g.CopyBgra(px);
        Assert.Equal(-1, px[0]);                     // still the complete, white picture
        g.Execute(new byte[] { GfxProtocol.Show });
        g.CopyBgra(px);
        Assert.Equal(unchecked((int)0xFF000000), px[0]);
        g.Execute(GfxProtocol.Frame(GfxProtocol.Clear, 0xFFFF)[2..]);
        Thread.Sleep(450);
        int version = g.Version;
        g.CheckStale();                              // no SHOW for a while: everything at once
        Assert.NotEqual(version, g.Version);
        g.CopyBgra(px);
        Assert.Equal(-1, px[0]);
        // the decoder accepts the frame without parameters
        var d = new GfxDecoder();
        int n = 0;
        d.Frame += f => { Assert.Equal(new byte[] { 0x1C }, f); n++; };
        Assert.Empty(d.Feed(new byte[] { 0x08, 0x01, 0x1C }));
        Assert.Equal(1, n);
    }
}
