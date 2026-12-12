using System.Text;
using Xunit.Abstractions;
using Z180.Core.Cpu;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>The aZ80 model (Z80 at 3.6864 MHz, 6850 ACIA, DIO card) running the ROM read from the board.</summary>
public class Az80Tests(ITestOutputHelper output)
{
    internal const string Rom = "SCM-100-R1-aZ80-EfexMon11.hex";

    internal sealed class Machine
    {
        public readonly Az80Board Board = new();
        public readonly StringBuilder Console = new();

        public Machine()
        {
            Board.LoadRom(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", Rom)));
            Board.ConsoleOutput += b => Console.Append((char)b);
            Board.Reset();
        }

        public string Text => Console.ToString();

        public bool RunUntil(Func<bool> stop, double seconds)
        {
            double end = Board.Seconds + seconds;
            while (Board.Seconds < end)
            {
                Board.Step();
                if (stop()) return true;
            }
            return false;
        }

        public bool RunUntilEndsWith(string tail, double maxSeconds = 5)
        {
            int start = Console.Length;
            return RunUntil(() => Console.Length > start && Text.EndsWith(tail, StringComparison.Ordinal), maxSeconds);
        }

        public void Type(string text) => Board.ConsoleReceive(Encoding.ASCII.GetBytes(text));

        public string Command(string command)
        {
            int start = Console.Length;
            Type(command + "\r");
            Assert.True(RunUntilEndsWith("\r\n*", 10), $"no prompt after '{command}': {Text[start..]}");
            return Text[start..];
        }

        public void Boot() => Assert.True(RunUntilEndsWith("*", 5), "no SCM prompt: " + Text);

        public void Load(ushort address, params byte[] code)
        {
            string hex = IntelHex.Write([new IntelHex.Segment(address, code)], 16).Replace("\r\n", "\r").TrimEnd('\r');
            int start = Console.Length;
            Type(hex);
            Assert.True(RunUntil(() => Text[start..].Contains("Ready") && Text.EndsWith('*'), 5), Text[start..]);
        }
    }

    [Fact]
    public void Scm_1_0_boots_with_the_banner_of_the_board()
    {
        var m = new Machine();
        m.Boot();
        output.WriteLine(m.Text);
        output.WriteLine($"boot time {m.Board.Seconds:F3} s");
        Assert.Contains("Small Computer Monitor - RC2014", m.Text);
        string help = m.Command("?");
        output.WriteLine(help);
        Assert.Contains("Version 1.0.0 configuration R1 for Attraktor aZ80 system", help);
        string devices = m.Command("devices");
        Assert.Contains("6850 ACIA #1   (@80)", devices);
    }

    [Fact]
    public void Z80_clock_states_and_the_acia_character_time()
    {
        var m = new Machine();
        Assert.Equal(CpuModel.Z80, m.Board.Cpu.Model);
        // 57600 baud 8N1 from 3.6864 MHz / 64: 640 states per character
        m.Board.Acia.WriteControl(0x03);
        m.Board.Acia.WriteControl(0x16);
        Assert.Equal(640, m.Board.Acia.CharacterStates);

        // LD B,10 / loop: DJNZ loop / HALT : 7 + 9*13 + 8 + 4 = 136 states
        m.Board.Ram[0] = 0x06; m.Board.Ram[1] = 10; m.Board.Ram[2] = 0x10; m.Board.Ram[3] = 0xFE; m.Board.Ram[4] = 0x76;
        var cpu = m.Board.Cpu;
        cpu.PC = 0x8000;
        long s0 = cpu.States;
        while (!cpu.Halted) m.Board.Step();
        Assert.Equal(136, cpu.States - s0);
    }

    [Fact]
    public void Acia_overrun_as_in_the_mc6850_data_sheet()
    {
        // three bytes while nobody reads: 'a' stays, 'b' and 'c' are lost. OVRN shows only after 'a' has been
        // read; RDRF stays set and the next read returns 'a' again (the CPU sees "aa"), then all is clear.
        var a = new Acia6850 { HostFlowControl = false };
        a.WriteControl(0x03);
        a.WriteControl(0x16);
        a.Receive("abc"u8);
        for (int i = 0; i < 4 * 64; i++) a.Tick(a.CharacterStates / 64 + 1);      // a little over 3 characters
        Assert.Equal(Acia6850.StatRdrf, a.Status & (Acia6850.StatRdrf | Acia6850.StatOvrn));
        Assert.Equal((byte)'a', a.ReadData());
        Assert.Equal(Acia6850.StatRdrf | Acia6850.StatOvrn, a.Status & (Acia6850.StatRdrf | Acia6850.StatOvrn));
        Assert.Equal((byte)'a', a.ReadData());
        Assert.Equal(0, a.Status & (Acia6850.StatRdrf | Acia6850.StatOvrn));
        a.Receive("d"u8);
        for (int i = 0; i < 2 * 64; i++) a.Tick(a.CharacterStates / 64 + 1);
        Assert.Equal((byte)'d', a.ReadData());
        Assert.Equal(0, a.Status & (Acia6850.StatRdrf | Acia6850.StatOvrn));
    }

    [Fact]
    public void Download_go_leds_and_a_planted_rst28_stop_with_registers()
    {
        var m = new Machine();
        m.Boot();
        var leds = new List<byte>();
        m.Board.LedsChanged += (v, _) => leds.Add(v);
        // LD A,55h / OUT (0),A / RST 28h / LD A,0AAh / OUT (0),A / RET
        m.Load(0x8000, 0x3E, 0x55, 0xD3, 0x00, 0xEF, 0x3E, 0xAA, 0xD3, 0x00, 0xC9);
        Assert.Equal(0x3E, m.Board.Ram[0]);
        int start = m.Console.Length;
        m.Type("G 8000\r");
        Assert.True(m.RunUntilEndsWith("\r\n*", 3), m.Text[start..]);
        string stop = m.Text[start..];
        output.WriteLine(stop);
        // SCM 1.0 reports an unexpected RST 28h as "Trap" with the PC of the RST itself
        Assert.Contains("Trap\r\nPC:8004 AF:55", stop);
        Assert.Equal(new byte[] { 0x55 }, leds.ToArray());
        // continue after the RST
        start = m.Console.Length;
        m.Type("G 8005\r");
        Assert.True(m.RunUntilEndsWith("*", 3), m.Text[start..]);
        Assert.Equal(new byte[] { 0x55, 0xAA }, leds.ToArray());
    }

    [Fact]
    public void Scm_delay_api_runs_at_board_speed()
    {
        var m = new Machine();
        m.Boot();
        var times = new List<double>();
        m.Board.LedsChanged += (_, t) => times.Add(t);
        // loop: INC A / OUT (0),A / PUSH AF / LD DE,100 / LD C,0Ah / RST 30h / POP AF / JR loop
        m.Load(0x8000, 0x3C, 0xD3, 0x00, 0xF5, 0x11, 100, 0, 0x0E, 0x0A, 0xF7, 0xF1, 0x18, 0xF3);
        m.Type("G 8000\r");
        m.RunUntil(() => times.Count >= 6, 2);
        double period = (times[5] - times[1]) / 4;
        output.WriteLine($"period {period * 1000:F2} ms");
        // SCM 1.0 R1 is calibrated for the RC2014's 7.3728 MHz: on the 3.6864 MHz aZ80 a delay of
        // 100 lasts 200 ms (board measurement 2026-11-24: 500 -> 998 ms)
        Assert.InRange(period, 0.195, 0.210);
    }

    /// <summary>The program the board check uses to measure SCM's delay: a '.' after every 500 ms delay, a key ends it.</summary>
    internal static readonly byte[] DotsProgram =
        [0x11, 0xF4, 0x01, 0x0E, 0x0A, 0xF7, 0x3E, 0x2E, 0x0E, 0x02, 0xF7, 0x0E, 0x03, 0xF7, 0x28, 0xF0, 0x0E, 0x01, 0xF7, 0xC9];

    [Fact]
    public void Board_check_program_prints_dots_and_ends_on_a_key()
    {
        var m = new Machine();
        m.Boot();
        m.Load(0x8000, DotsProgram);
        int start = m.Console.Length;
        m.Type("G 8000\r");
        m.RunUntil(() => m.Text[start..].Count(c => c == '.') >= 3, 5);
        double t = m.Board.Seconds;
        Assert.Equal(3, m.Text[start..].Count(c => c == '.'));
        m.Type("x");
        Assert.True(m.RunUntilEndsWith("*", 3), m.Text[start..]);
        output.WriteLine($"3 dots after {t:F2} s");
    }

    [Fact]
    public void Dio_buttons_read_on_port_0()
    {
        var m = new Machine();
        m.Boot();
        m.Board.Buttons = 0x81;
        string reply = m.Command("I 0");
        Assert.Contains("81", reply);
        m.Command("O 0 3C");
        Assert.Equal(0x3C, m.Board.Leds);
    }
}
