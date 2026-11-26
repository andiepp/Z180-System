using Xunit.Abstractions;
using Z180.Core.Build;
using Z180.Core.Machine;

namespace Z180.Core.Tests;

/// <summary>Build pipeline with the real toolchain (zmac, z88dk) of the repository.</summary>
[Trait("Category", "Toolchain")]
public class BuildTests(ITestOutputHelper output)
{
    private static readonly string StudioDir = FindStudioDir();
    // the folder of earlier work: "History", or "Z180-System" since 2026-11-26
    private static readonly string DemoDir = new[] { "History", "Z180-System" }
        .Select(d => Path.Combine(StudioDir, "..", d, "SC126_Z180_Motherboard", "DemoFiles"))
        .FirstOrDefault(Directory.Exists) ?? Path.Combine(StudioDir, "..", "History", "SC126_Z180_Motherboard", "DemoFiles");
    private readonly Builder _builder = new(new ToolchainSettings());

    private static string FindStudioDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Z180Studio.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("Z180-Studio");
    }

    private string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "z180studio-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string CopyExample(string relative)
    {
        string src = Path.Combine(StudioDir, "examples", relative);
        string dir = TempDir();
        string dst = Path.Combine(dir, Path.GetFileName(src));
        File.Copy(src, dst);
        return dst;
    }

    private void Report(BuildResult r)
    {
        output.WriteLine($"success {r.Success}, {r.Size} bytes, {r.Map.Entries.Count} line blocks, {r.Duration.TotalSeconds:F1} s");
        foreach (var m in r.Messages) output.WriteLine(m.ToString());
        if (!r.Success) output.WriteLine(r.Log);
    }

    // ---- assembler --------------------------------------------------------------------------

    // not programs: LED_On/LED_Off are include fragments of demo3, demo1.z is a saved listing
    private static readonly string[] NotPrograms = { "LED_On.z", "LED_Off.z", "demo1.z" };

    // the demos are not in the repository: without them there is one empty case
    public static IEnumerable<object[]> Demos() => !Directory.Exists(DemoDir) ? [[""]] :
        Directory.GetFiles(DemoDir, "*.z")
            .Select(Path.GetFileName)
            .Where(f => !f!.Contains("Kopie") && !NotPrograms.Contains(f))
            .Select(f => new object[] { f! });

    [Theory]
    [MemberData(nameof(Demos))]
    public async Task Zasmo_demos_assemble_and_match_their_old_listings(string demo)
    {
        if (demo.Length == 0) { output.WriteLine("not run: no demo files on this PC"); return; }
        string dir = TempDir();
        foreach (string f in Directory.GetFiles(DemoDir, "*.z")) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        string file = Path.Combine(dir, demo);
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.True(r.Success);
        Assert.True(r.Size > 0);

        // where ZASMO left a listing, the bytes must be the same
        string oldLst = Path.Combine(DemoDir, Path.ChangeExtension(demo, ".lst"));
        if (!File.Exists(oldLst)) return;
        int compared = 0;
        var memory = new Dictionary<int, byte>();
        foreach (var s in r.Image) for (int i = 0; i < s.Data.Length; i++) memory[s.Address + i] = s.Data[i];
        foreach (string line in File.ReadLines(oldLst))
        {
            // "  43:    0+6	8000  3E02    	            LD A,G_DEV"
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;
            var cols = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 2 || cols[0].Length != 4 || !int.TryParse(cols[0], System.Globalization.NumberStyles.HexNumber, null, out int a)) continue;
            string bytes = cols[1];
            if (bytes.Length % 2 != 0 || !bytes.All(Uri.IsHexDigit)) continue;
            for (int i = 0; i < bytes.Length / 2; i++)
            {
                Assert.Equal(Convert.ToByte(bytes.Substring(i * 2, 2), 16), memory[a + i]);
                compared++;
            }
        }
        output.WriteLine($"{compared} bytes equal to {Path.GetFileName(oldLst)}");
    }

    [Fact]
    public async Task Assembler_line_map_follows_includes_and_symbols()
    {
        string dir = TempDir();
        File.WriteAllText(Path.Combine(dir, "inc.z"), "; inc\nVAL .EQU 5\nsub1: ld a,VAL\n  ret\n");
        string main = Path.Combine(dir, "main.z");
        File.WriteAllText(main, "  .ORG 8000h\nstart: call sub1\n  include inc.z\n  mlt bc\n  jp start\n");
        var r = await _builder.BuildAsync(new BuildProject(main));
        Report(r);
        Assert.True(r.Success);
        Assert.Equal(0x8000, r.EntryPoint);
        Assert.Equal(new SourceLocation(main, 2), r.Map.Locate(0x8000));
        Assert.Equal(new SourceLocation(main, 2), r.Map.Locate(0x8002));
        Assert.Equal(new SourceLocation(Path.Combine(dir, "inc.z"), 3), r.Map.Locate(0x8003));
        Assert.Equal(new SourceLocation(main, 4), r.Map.Locate(0x8006));   // MLT BC (ED 4C)
        Assert.Equal(new ushort[] { 0x8008 }, r.Map.AddressesOf(main, 5));
        Assert.Equal(0x8003, r.Map.Symbols["sub1"]);
        Assert.True(r.Map.IsLineStart(0x8003));
        Assert.Equal("sub1+1", r.Map.SymbolFor(0x8004));
        Assert.True(File.Exists(r.HexFile));
    }

    [Fact]
    public async Task Assembler_data_is_marked_as_data_not_code()
    {
        string dir = TempDir();
        string main = Path.Combine(dir, "data.z");
        File.WriteAllText(main, "  .ORG 8000h\nstart: ld a,(count)\n  ret\ncount: .DB 0\nmsg: .DB \"Hi\",0Dh,0Ah,0\nword: .DW 1234h\n");
        var r = await _builder.BuildAsync(new BuildProject(main));
        Report(r);
        Assert.True(r.Success);
        Assert.Equal(0, r.Map.DataLengthAt(0x8000));          // LD A,(nn)
        Assert.Equal(0, r.Map.DataLengthAt(0x8003));          // RET
        // count, msg and word follow each other: one run of data (labels still start new lines)
        Assert.Equal(8, r.Map.DataLengthAt(r.Map.Symbols["count"]));
        Assert.Equal(7, r.Map.DataLengthAt(r.Map.Symbols["msg"]));
        Assert.Equal(2, r.Map.DataLengthAt(r.Map.Symbols["word"]));
        Assert.False(r.Map.IsLineStart(r.Map.Symbols["count"]));   // never a step target
    }

    [Fact]
    public void Data_lines_show_strings_and_hex()
    {
        Assert.Equal("DB 00h", Z180.Core.Cpu.Disassembler.FormatData(new byte[] { 0 }));
        Assert.Equal("DB \"Hi\",0Dh,0Ah,00h", Z180.Core.Cpu.Disassembler.FormatData("Hi\r\n\0"u8.ToArray()));
        Assert.Equal("DB 41h,0FFh", Z180.Core.Cpu.Disassembler.FormatData(new byte[] { 0x41, 0xFF }));   // one letter stays hex
        Assert.Equal("DB 34h,12h,78h,56h", Z180.Core.Cpu.Disassembler.FormatData(new byte[] { 0x34, 0x12, 0x78, 0x56 }));   // DW 1234h,5678h, not "xV"
        Assert.Equal("DB \"abc\"", Z180.Core.Cpu.Disassembler.FormatData("abc"u8.ToArray()));
    }

    [Fact]
    public async Task Missing_include_is_reported()
    {
        string dir = TempDir();
        string file = Path.Combine(dir, "inc.z");
        File.WriteAllText(file, "  .ORG 8000h\n  include missing.z\n");
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Text.Contains("missing.z"));
    }

    [Fact]
    public async Task Assembler_errors_point_to_file_and_line()
    {
        string dir = TempDir();
        string file = Path.Combine(dir, "bad.z");
        File.WriteAllText(file, "  .ORG 8000h\n  ld a,(ix+)\n  jp nowhere\n");
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Line == 2 && e.File == file && e.Text.Contains("Syntax"));
        Assert.Contains(r.Errors, e => e.Line == 3 && e.Text.Contains("nowhere"));
    }

    // ---- C --------------------------------------------------------------------------------

    [Fact]
    public async Task C_program_builds_maps_lines_and_runs_under_scm()
    {
        string file = CopyExample(Path.Combine("c", "hello", "hello.c"));
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.True(r.Success);
        Assert.Equal(0x8000, r.EntryPoint);
        ushort main = r.Map.Symbols["main"];
        Assert.Equal(file, r.Map.Locate(main)?.File);
        Assert.NotEmpty(r.Map.AddressesOf(file, 13));   // counter += i;
        Assert.NotEmpty(r.Map.AddressesOf(file, 14));   // printf
        Assert.Empty(r.Map.AddressesOf(file, 10));      // blank line
        Assert.False(File.Exists(file + ".lis"));       // listing moved out of the source folder
        Assert.Equal(0, r.Map.DataLengthAt(main));      // code
        // the string constant (rodata) is data for the disassembly
        byte[] text = "Hello from C"u8.ToArray();
        var seg = r.Image.First(s => s.Data.AsSpan().IndexOf(text) >= 0);
        ushort str = (ushort)(seg.Address + seg.Data.AsSpan().IndexOf(text));
        Assert.True(r.Map.DataLengthAt(str) >= text.Length);
        Assert.Equal(str, r.Map.Symbols["hello.str_1"]);   // ___str_1 of hello.c
        Assert.True(r.Map.DataLengthAt(r.Map.Symbols["i_1"]) > 0);   // a library string (puts), from the section bounds

        string console = RunUnderScm(r, out var board);
        output.WriteLine(console);
        Assert.Contains("Hello from C on the Z180\r\ncounter = 0\r\ncounter = 1\r\ncounter = 3\r\n", console);
        Assert.EndsWith("*", console.TrimEnd());
        Assert.Equal(0, board.Chip.Cpu.Itc & Z180.Core.Cpu.Z180Cpu.ItcTrap);   // no undefined opcode in the library
    }

    /// <summary>
    /// The installed examples are under "...\Programs\Z180 Studio\": zcc fails on spaces in its
    /// arguments ("Das System kann die angegebene Datei nicht finden"), so paths go relative.
    /// </summary>
    [Fact]
    public async Task C_graphics_program_builds_in_a_folder_with_spaces()
    {
        string dir = Path.Combine(TempDir(), "Z180 Studio", "examples", "c", "graphics");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "graphics.c");
        File.Copy(Path.Combine(StudioDir, "examples", "c", "graphics", "graphics.c"), file);
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.True(r.Success, r.Log);
        Assert.Equal(file, r.Map.Locate(r.Map.Symbols["main"])?.File);
        Assert.Contains("gfx_", string.Join(" ", r.Map.Symbols.Keys));   // the graphics library was linked
    }

    [Fact]
    public async Task C_program_drives_leds_pio_and_reads_z180_registers()
    {
        string file = CopyExample(Path.Combine("c", "leds", "leds.c"));
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.True(r.Success);
        var leds = new List<(byte, double)>();
        string console = RunUnderScm(r, out var board, b => b.LedsChanged += (v, t) => leds.Add((v, t)));
        output.WriteLine(console);
        Assert.Contains("CNTLA0 = 64", console);   // SCM sets 64h (RE, TE, 8N1)
        Assert.Equal(17, leds.Count);              // 2 x 8 bits + off
        Assert.Equal(0x80, board.Pio.A.PinLevels);
        double step = (leds[8].Item2 - leds[0].Item2) / 8;
        Assert.InRange(step, 0.049, 0.052);   // SCM's delay loop runs a little short (49.99 ms)
    }

    [Fact]
    public async Task C_errors_point_to_file_and_line()
    {
        string dir = TempDir();
        string file = Path.Combine(dir, "bad.c");
        File.WriteAllText(file, "int main(void)\n{\n    return x;\n}\n");
        var r = await _builder.BuildAsync(new BuildProject(file));
        Report(r);
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.File == file && e.Line == 3 && e.Text.Contains('x'));
    }

    /// <summary>Boots SCM, writes the image into RAM, types g, runs until the prompt returns.</summary>
    private static string RunUnderScm(BuildResult r, out Sc126Board board, Action<Sc126Board>? setup = null)
    {
        var m = new ScmBootTests.Machine();
        board = m.Board;
        m.Boot();
        setup?.Invoke(board);   // after boot: SCM's self test flashes the LEDs
        foreach (var seg in r.Image)
            for (int i = 0; i < seg.Data.Length; i++)
                m.Board.Chip.Poke((ushort)(seg.Address + i), seg.Data[i]);
        int start = m.Console.Length;
        m.Type($"g {r.EntryPoint:X4}\r");
        bool back = m.Board.RunUntil(() => m.Console.Length > start + 10 && m.Text.EndsWith('*'), 5);
        var cpu = m.Board.Chip.Cpu;
        Assert.True(back, $"{m.Text} | PC={cpu.PC:X4} {r.Map.SymbolFor(cpu.PC)} {r.Map.Locate(cpu.PC)} SP={cpu.SP:X4} ITC={cpu.Itc:X2} LEDs={m.Board.Leds:X2}");
        return m.Text[start..];
    }
}
