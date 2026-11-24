using Xunit.Abstractions;

namespace Z180.Core.Tests;

/// <summary>Shows SCM's replies to the commands the board target uses (exploration, kept as documentation).</summary>
public class ScmProtocolExplore(ITestOutputHelper output)
{
    private static string Show(string s) => s.Replace("\r", "<CR>").Replace("\n", "<LF>\n").Replace("\x1B", "<ESC>");

    [Fact]
    public void Show_scm_replies()
    {
        var m = new ScmBootTests.Machine();
        m.Boot();
        // program: 8000 LD A,12h ; 8002 RST 28h (planted) ; 8003 LD B,34h ; 8005 CALL 8010 ; 8008 JR 8008 ; 8010 INC C ; RET
        string hex = IntelHex.Write(new[]
        {
            new IntelHex.Segment(0x8000, new byte[] { 0x3E, 0x12, 0xEF, 0x06, 0x34, 0xCD, 0x10, 0x80, 0x18, 0xFE }),
            new IntelHex.Segment(0x8010, new byte[] { 0x0C, 0xC9 }),
        });
        m.Type(hex.Replace("\r\n", "\r"));
        string Run(string what, string send, double seconds = 0.3)
        {
            int start = m.Console.Length;
            m.Type(send);
            m.Board.RunFor(seconds);
            string r = m.Text[start..];
            output.WriteLine($"==== {what}: {Show(send)}\n{Show(r)}");
            return r;
        }
        Run("hex", "");
        Run("memory", "m 8000\r");
        Run("go", "g 8000\r");
        Run("registers", "r\r");
        Run("step", "s\r");
        Run("step more (CR)", "\r");
        Run("step more (CR)", "\r");
        Run("step end (ESC)", "\x1B");
        Run("register edit", "r hl\r");
        Run("register value", "1234\r");
        Run("registers", "r\r");
        Run("breakpoint", "b 8010\r");
        Run("go on", "g\r");
        Run("in port", "i 0d\r");
    }
}
