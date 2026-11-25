using System.Text;
using Xunit.Abstractions;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The SC126 model running the real SCM S6 1.3.1 ROM (the version on the board).</summary>
public class ScmBootTests(ITestOutputHelper output)
{
    internal const string ScmRom = "SCM-S6-2022-10-16-Monitor-v131-BIOS-v131-SC126.hex";

    internal sealed class Machine
    {
        public readonly Sc126Board Board = new();
        public readonly StringBuilder Console = new();

        public Machine()
        {
            Board.LoadFlash(BootRom.Scm, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", ScmRom)));
            Board.ConsoleOutput += b => Console.Append((char)b);
            Board.Reset();
        }

        public string Text => Console.ToString();

        /// <summary>Runs until the console text ends with <paramref name="tail"/>.</summary>
        public bool RunUntilEndsWith(string tail, double maxSeconds = 5)
        {
            int start = Console.Length;
            return Board.RunUntil(() => Console.Length > start && Text.EndsWith(tail, StringComparison.Ordinal), maxSeconds);
        }

        public void Type(string text) => Board.Chip.Asci0.Receive(Encoding.ASCII.GetBytes(text));

        public string Command(string command)
        {
            int start = Console.Length;
            Type(command + "\r");
            Assert.True(RunUntilEndsWith("\r\n*", 10), $"no prompt after '{command}': {Text[start..]}");
            return Text[start..];
        }

        public void Boot()
        {
            Assert.True(RunUntilEndsWith("*", 5), "no SCM prompt: " + Text);
        }
    }

    [Fact]
    public void Scm_boots_to_the_prompt_with_the_sc126_banner()
    {
        var m = new Machine();
        m.Boot();
        output.WriteLine(m.Text);
        output.WriteLine($"boot time {m.Board.Chip.Seconds:F3} s board time, phi {m.Board.Chip.PhiHz / 1e6:F3} MHz");
        Assert.Contains("Small Computer Monitor - SC126", m.Text);
        Assert.Equal(18.432e6, m.Board.Chip.PhiHz);
        Assert.Equal(0xC0, m.Board.Chip.InternalBase);
        Assert.Equal(0x88000, m.Board.Chip.Translate(0x8000));

        // speed of the whole model while SCM waits for input
        var sw = System.Diagnostics.Stopwatch.StartNew();
        m.Board.RunFor(2.0);
        output.WriteLine($"2.0 s board time in {sw.Elapsed.TotalSeconds:F2} s: {2.0 / sw.Elapsed.TotalSeconds:F1}x real time");
    }

    [Fact]
    public void Help_shows_the_same_version_as_the_board()
    {
        var m = new Machine();
        m.Boot();
        string help = m.Command("help");
        output.WriteLine(help);
        Assert.Contains("Configuration S6 20221016, Monitor 1.3.1, SCZ180 BIOS 1.3.1", help);
    }

    /// <summary>
    /// Z180 registers read with SCM's I command on the real board after power-up (2026-11-24);
    /// registers with read side effects (RDR, TCR, TMDR) are left out.
    /// </summary>
    [Fact]
    public void Z180_registers_read_back_like_the_board()
    {
        const string board = "c0=64 c1=64 c2=A0 c3=80 c4=02 c5=02 d2=60 d3=60 da=FF db=FF dc=FF dd=FF de=3F df=80 " +
                             "f2=30 f3=00 f4=39 f6=3C f8=80 f9=00 fa=80 fe=5F ff=DF";
        var m = new Machine();
        m.Boot();
        var sim = new List<string>();
        foreach (string pair in board.Split(' '))
        {
            string reg = pair[..2];
            string reply = m.Command("i " + reg);
            sim.Add($"{reg}={reply.Split("\r\n")[1]}");
        }
        output.WriteLine(string.Join(' ', sim));
        Assert.Equal(board, string.Join(' ', sim));
    }

    [Fact]
    public void Devices_detects_asci_ctc_and_leds_like_the_board()
    {
        var m = new Machine();
        m.Boot();
        string devices = m.Command("devices");
        output.WriteLine(devices);
        Assert.Contains("Z180 ASCI        @ C0  detected", devices);
        Assert.Contains("Z80 CTC          @ 88  detected", devices);
        Assert.Contains("Diagnostic LEDs  @ 0D  detected", devices);
        Assert.DoesNotContain("Z80 SIO          @ 80  detected", devices);
        Assert.DoesNotContain("CF Card          @ 10  detected", devices);
    }

    [Fact]
    public void Hex_download_and_go_runs_the_led_light_show_at_board_speed()
    {
        var m = new Machine();
        m.Boot();
        var leds = new List<(byte Value, double Time)>();
        m.Board.LedsChanged += (v, t) => leds.Add((v, t));

        // LED_Lights.Z80: count on the LEDs, 200 ms on (SCM API 10 = delay DE ms), 10 ms off
        string sample = Path.Combine(AppContext.BaseDirectory, "samples", "LED_Lights.Z80.hex");
        if (!File.Exists(sample)) { output.WriteLine("not run: the sample is not on this PC"); return; }
        string hex = File.ReadAllText(sample);
        m.Type(hex.Replace("\r\n", "\r").Replace("\n", "\r"));
        Assert.True(m.Board.RunUntil(() => m.Text.Contains("Ready") && m.Text.EndsWith('*'), 5), m.Text);
        output.WriteLine(m.Text);
        Assert.DoesNotContain("Error", m.Text);
        Assert.Equal(0x3A, m.Board.Ram[0x08000]);   // logical 8000h = physical 88000h

        leds.Clear();
        m.Type("g 8000\r");
        m.Board.RunFor(2.2);
        var on = leds.Where(l => l.Value != 0).ToList();
        foreach (var l in leds.Take(8)) output.WriteLine($"{l.Time:F4} s  {l.Value:X2}");
        Assert.True(on.Count >= 9, $"{on.Count} LED patterns in 2.2 s");
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, on.Take(4).Select(l => l.Value).ToArray());
        double period = (on[8].Time - on[0].Time) / 8;
        output.WriteLine($"period {period * 1000:F1} ms (200 ms on + 10 ms off)");
        Assert.InRange(period, 0.200, 0.220);
    }
}
