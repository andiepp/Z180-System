using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Z180.Core.Build;

/// <summary>
/// Builds a program for the SC126 or the aZ80 under SCM: zmac for assembler files, z88dk (classic library,
/// SDCC, plain Z80 code, all-RAM model) for C. Produces the memory image, an Intel HEX file and the
/// address &lt;-&gt; source line map.
/// </summary>
public sealed partial class Builder(ToolchainSettings settings)
{
    public ToolchainSettings Settings { get; } = settings;

    public Task<BuildResult> BuildAsync(BuildProject project, CancellationToken cancel = default) =>
        project.Language == SourceLanguage.C ? BuildCAsync(project, cancel) : BuildAssemblerAsync(project, cancel);

    // ---- zmac -----------------------------------------------------------------------------

    private async Task<BuildResult> BuildAssemblerAsync(BuildProject project, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        string main = Path.GetFullPath(project.MainFile);
        string dir = Path.GetDirectoryName(main)!;
        string outDir = Path.GetFullPath(project.OutputDirectory);
        Directory.CreateDirectory(outDir);
        string bds = Path.Combine(outDir, project.BaseName + ".bds");
        string hex = Path.Combine(outDir, project.BaseName + ".hex");
        foreach (string f in new[] { bds, hex }) if (File.Exists(f)) File.Delete(f);

        if (!File.Exists(Settings.ZmacExe))
            return Fail(SourceLanguage.Assembler, $"zmac not found: {Settings.ZmacExe} - {ToolchainHint}", sw);

        var run = await RunAsync(Settings.ZmacExe,
            $"{(project.System == Machine.SystemKind.Az80 ? "-z" : "--z180")} --oo bds,hex,lst -I \"{Settings.RuntimeDir}\" --od \"{outDir}\" \"{main}\"", dir, null, cancel);

        var messages = ParseZmacMessages(run.Output, dir);
        if (run.ExitCode != 0 && !messages.Any(m => m.Kind == MessageKind.Error))
        {
            // messages without a location, e.g. "Can't open include file: x.z"
            foreach (string line in run.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
                messages.Add(new BuildMessage(MessageKind.Error, null, 0, line));
            if (messages.Count == 0)
                messages.Add(new BuildMessage(MessageKind.Error, null, 0, $"zmac exit code {run.ExitCode}"));
        }
        bool ok = run.ExitCode == 0 && File.Exists(hex) && File.Exists(bds);
        if (!ok)
            return new BuildResult { Success = false, Language = SourceLanguage.Assembler, Messages = messages, Log = run.Output, Duration = sw.Elapsed };

        var image = IntelHex.Parse(await File.ReadAllTextAsync(hex, cancel));
        var map = ParseBds(await File.ReadAllLinesAsync(bds, cancel), dir);
        return new BuildResult
        {
            Success = true,
            Language = SourceLanguage.Assembler,
            Messages = messages,
            Image = image,
            Map = map,
            EntryPoint = image.Count > 0 ? (ushort)image[0].Address : (ushort)0,
            HexFile = hex,
            Log = run.Output,
            Duration = sw.Elapsed,
        };
    }

    [GeneratedRegex(@"^(?<file>.+?)\((?<line>\d+)\)\s*:\s*(?<msg>.*)$")]
    private static partial Regex ZmacMessageRegex();

    internal static List<BuildMessage> ParseZmacMessages(string output, string dir)
    {
        var list = new List<BuildMessage>();
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var m = ZmacMessageRegex().Match(line);
            if (!m.Success) continue;
            string msg = m.Groups["msg"].Value.Trim();
            var kind = msg.Contains("warning", StringComparison.OrdinalIgnoreCase) ? MessageKind.Warning : MessageKind.Error;
            list.Add(new BuildMessage(kind, Path.GetFullPath(Path.Combine(dir, m.Groups["file"].Value)), int.Parse(m.Groups["line"].Value), msg));
        }
        return list;
    }

    /// <summary>
    /// zmac "binary-debuggable-source": 'f' switches the current file, 's' is the next source line of
    /// that file, 'd' records (bytes at an address) belong to the 's' line that follows them,
    /// 'a'/'v' lines at the end are address / value symbols.
    /// </summary>
    internal static SourceMap ParseBds(IEnumerable<string> lines, string dir)
    {
        var map = new SourceMap();
        var lineCounters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? file = null;
        var pending = new List<(ushort Address, int Length, bool IsCode)>();
        foreach (string line in lines)
        {
            if (line.Length >= 11 && line[4] == ' ' && line[9] == ' ' && line.Length > 10 && line[11 - 1] != ' ' && IsHex4(line, 0) && IsHex4(line, 5))
            {
                char type = line[10];
                string rest = line.Length > 12 ? line[12..] : "";
                ushort address = ushort.Parse(line.AsSpan(0, 4), NumberStyles.HexNumber);
                switch (type)
                {
                    case 'f':
                        file = Path.GetFullPath(Path.Combine(dir, rest.Trim()));
                        lineCounters.TryAdd(file, 0);
                        break;
                    case 'd':
                        pending.Add((address, rest.Trim().Length / 2, true));
                        break;
                    case 'u':
                        // usage of the preceding bytes: "03 01" = 3 bytes of code, "01 02" = data
                        if (pending.Count > 0 && pending[^1].Address == address)
                        {
                            var usage = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (usage.Length >= 2) pending[^1] = pending[^1] with { IsCode = usage[1] == "01" };
                        }
                        break;
                    case 's':
                        if (file == null) break;
                        int n = ++lineCounters[file];
                        foreach (var (a, len, code) in pending) map.Add(a, len, file, n, code);
                        pending.Clear();
                        break;
                }
                continue;
            }
            // symbols: "8000 a START" or "0005 v VAL"
            var parts = line.Split(' ', 3);
            if (parts.Length == 3 && parts[0].Length == 4 && parts[1] == "a" && IsHex4(parts[0], 0))
                map.AddSymbol(parts[2], ushort.Parse(parts[0], NumberStyles.HexNumber));
        }
        return map;
    }

    private static bool IsHex4(string s, int start)
    {
        if (s.Length < start + 4) return false;
        for (int i = start; i < start + 4; i++)
            if (!Uri.IsHexDigit(s[i])) return false;
        return true;
    }

    // ---- z88dk ----------------------------------------------------------------------------

    private async Task<BuildResult> BuildCAsync(BuildProject project, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        string outDir = Path.GetFullPath(project.OutputDirectory);
        Directory.CreateDirectory(outDir);
        // zcc starts its tools from its own folder, unquoted
        string z88dk = WithoutSpaces(Settings.Z88dkRoot);
        string zcc = Path.Combine(z88dk, "bin", "zcc.exe");
        if (!File.Exists(zcc))
            return Fail(SourceLanguage.C, $"z88dk not found: {Path.Combine(Settings.Z88dkRoot, "bin", "zcc.exe")} - {ToolchainHint}", sw);
        if (z88dk.Contains(' '))
            return Fail(SourceLanguage.C, $"z88dk cannot work in a folder with spaces ({z88dk}), and this drive has no short names: copy the toolchain folder to a path without spaces and set it as ToolchainRoot in the settings file", sw);
        string runtimeAsm = Path.Combine(Settings.RuntimeDir, "scm_runtime.asm");
        if (!File.Exists(runtimeAsm))
            return Fail(SourceLanguage.C, $"SCM runtime not found: {runtimeAsm}", sw);

        // the runtime is compiled from a copy so that its listing does not land in the program folder
        string runtimeCopy = Path.Combine(outDir, "scm_runtime.asm");
        File.Copy(runtimeAsm, runtimeCopy, overwrite: true);

        var sources = new List<string> { Path.GetFullPath(project.MainFile) };
        sources.AddRange(project.ExtraSources.Select(Path.GetFullPath));
        var extraRuntime = new List<string>();
        foreach (string library in RuntimeLibraries.Where(l => sources.Any(src => Includes(src, l + ".h"))))
        {
            // a runtime library (graphics, VDP) is compiled with the program when it includes its header
            string copy = Path.Combine(outDir, library + ".c");
            string source = Path.Combine(Settings.RuntimeDir, library + ".c");
            if (!File.Exists(source))
                return Fail(SourceLanguage.C, $"{(library == "gfx" ? "Graphics" : library == "vdp" ? "VDP" : "VDP graphics")} library not found: {source}", sw);
            File.Copy(source, copy, overwrite: true);
            extraRuntime.Add(copy);
        }
        string bin = Path.Combine(outDir, project.BaseName + ".bin");
        string mapFile = Path.Combine(outDir, project.BaseName + ".map");
        foreach (string f in new[] { bin, mapFile }) if (File.Exists(f)) File.Delete(f);

        var args = new StringBuilder();
        args.Append("+z80 -clib=classic -compiler=sdcc ");
        args.Append(CultureInfo.InvariantCulture, $"-pragma-define:CRT_ORG_CODE=0x{project.Origin:X4} ");
        // all-RAM model; main() returning goes back to the caller (SCM prompt) instead of HALT
        args.Append("-pragma-define:CRT_MODEL=0 -pragma-define:CRT_ON_EXIT=0x10002 -m --list --c-code-in-asm ");
        // -Ca passes the define to the assembler as well (scm_runtime.asm reads the aZ80's ACIA itself)
        args.Append(project.System == Machine.SystemKind.Az80 ? "-D__AZ80__ -Ca-D__AZ80__ " : "-D__SC126__ -Ca-D__SC126__ ");
        // z88dk's preprocessor drops backslashes from paths: pass them with forward slashes. zcc and its
        // tools also fail on spaces ("...\Programs\Z180 Studio\examples"): paths are relative to the
        // build folder (zcc runs there), else the 8.3 short name
        string Arg(string path) => ZccPath(path, outDir);
        args.Append(CultureInfo.InvariantCulture, $"-I\"{Arg(Settings.RuntimeDir)}\" ");
        foreach (string s in sources) args.Append('"').Append(Arg(s)).Append("\" ");
        args.Append('"').Append(Arg(runtimeCopy)).Append("\" ");
        foreach (string r in extraRuntime) args.Append('"').Append(Arg(r)).Append("\" ");
        args.Append("-o \"").Append(Arg(bin)).Append('"');

        var env = new Dictionary<string, string>
        {
            ["ZCCCFG"] = Path.Combine(z88dk, "lib", "config"),
            ["PATH"] = Path.Combine(z88dk, "bin") + ";" + Environment.GetEnvironmentVariable("PATH"),
        };
        var run = await RunAsync(zcc, args.ToString(), outDir, env, cancel);

        // collect the listings (zcc writes <source>.lis next to each source)
        var listings = new List<(string Source, string Lis)>();
        foreach (string src in sources.Append(runtimeCopy).Concat(extraRuntime))
        {
            string lis = src + ".lis";
            if (!File.Exists(lis)) continue;
            string target = Path.Combine(outDir, Path.GetFileName(lis));
            if (!SourceMap.SameFile(lis, target)) File.Move(lis, target, overwrite: true);
            listings.Add((src, target));
        }

        var messages = ParseZ88dkMessages(run.Output, outDir, sources);
        bool ok = run.ExitCode == 0 && File.Exists(bin) && File.Exists(mapFile);
        if (!ok)
        {
            if (!messages.Any(m => m.Kind == MessageKind.Error))
                messages.Add(new BuildMessage(MessageKind.Error, null, 0, $"zcc exit code {run.ExitCode}"));
            return new BuildResult { Success = false, Language = SourceLanguage.C, Messages = messages, Log = run.Output, Duration = sw.Elapsed };
        }

        byte[] code = await File.ReadAllBytesAsync(bin, cancel);
        var image = new List<IntelHex.Segment> { new(project.Origin, code) };
        string hex = Path.Combine(outDir, project.BaseName + ".hex");
        await File.WriteAllTextAsync(hex, IntelHex.Write(image), cancel);

        var symbols = ParseZ88dkMap(await File.ReadAllLinesAsync(mapFile, cancel));
        var map = new SourceMap();
        foreach (var s in symbols.Where(s => s.IsAddress && !s.Name.StartsWith("__", StringComparison.Ordinal)))
            map.AddSymbol(s.Name.StartsWith('_') && s.Scope == "public" ? s.Name[1..] : s.Name, s.Value);
        // every section that is not code (rodata_*, data_*, bss_*, also of the libraries) is data for the
        // disassembly: the map gives __<section>_head/_tail
        static bool Bound(MapSymbol s, string suffix) =>
            s.Name.Length > 2 + suffix.Length && s.Name.StartsWith("__", StringComparison.Ordinal) && s.Name.EndsWith(suffix, StringComparison.Ordinal);
        var heads = new Dictionary<string, ushort>();
        foreach (var s in symbols.Where(s => Bound(s, "_head"))) heads.TryAdd(s.Name[2..^5], s.Value);
        foreach (var s in symbols.Where(s => Bound(s, "_tail")))
        {
            string section = s.Name[2..^5];
            if (section.StartsWith("code", StringComparison.Ordinal) || section.StartsWith("smc", StringComparison.Ordinal)) continue;
            if (section.Any(char.IsUpper)) continue;   // aggregates such as __BSS_head span other sections
            if (heads.TryGetValue(section, out ushort head) && s.Value > head && head >= 0x8000)
                map.AddData((ushort)head, s.Value - head);
        }
        // string constants: ___str_1 is local to each C file -> "hello.str_1" (disassembly label, Go to)
        foreach (var s in symbols.Where(s => s.IsAddress && s.Module.EndsWith("_c", StringComparison.Ordinal)))
        {
            var m = System.Text.RegularExpressions.Regex.Match(s.Name, @"^___str_(\d+)$");
            if (m.Success) map.AddSymbol($"{s.Module[..^2]}.str_{m.Groups[1].Value}", s.Value);
        }
        foreach (var (src, lis) in listings)
        {
            if (SourceMap.SameFile(src, runtimeCopy) || extraRuntime.Any(r => SourceMap.SameFile(src, r))) continue;
            AddListing(map, await File.ReadAllLinesAsync(lis, cancel), src, sources, symbols);
        }

        return new BuildResult
        {
            Success = true,
            Language = SourceLanguage.C,
            Messages = messages,
            Image = image,
            Map = map,
            EntryPoint = project.Origin,
            HexFile = hex,
            Log = run.Output,
            Duration = sw.Elapsed,
        };
    }

    // "hello.c:5: error 20: Undefined identifier 'x'", "x.asm:3: error: undefined symbol: y",
    // "hello.c:7: warning 112: function 'f' implicit declaration", "hello.c:9: syntax error: token -> ..."
    [GeneratedRegex(@"^(?<file>(?:[A-Za-z]:)?[^:]+):(?<line>\d+):\s*(?<kind>(?:syntax )?error|warning)\b[^:]*:?\s*(?<msg>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Z88dkMessageRegex();

    internal static List<BuildMessage> ParseZ88dkMessages(string output, string dir, IReadOnlyList<string> sources)
    {
        var list = new List<BuildMessage>();
        foreach (string raw in output.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            var m = Z88dkMessageRegex().Match(line);
            if (!m.Success) continue;
            string file = m.Groups["file"].Value.Trim();
            string? full = sources.FirstOrDefault(s => Path.GetFileName(s).Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase))
                           ?? (Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(dir, file)));
            var kind = m.Groups["kind"].Value.Contains("error", StringComparison.OrdinalIgnoreCase) ? MessageKind.Error : MessageKind.Warning;
            string msg = m.Groups["msg"].Value.Trim();
            if (m.Groups["kind"].Value.StartsWith("syntax", StringComparison.OrdinalIgnoreCase)) msg = "syntax error: " + msg;
            list.Add(new BuildMessage(kind, full, int.Parse(m.Groups["line"].Value), msg));
        }
        return list;
    }

    internal sealed record MapSymbol(string Name, ushort Value, bool IsAddress, string Scope, string Module, string Section);

    // "_main                           = $8130 ; addr, public, , hello_c, code_compiler, hello.c:336"
    [GeneratedRegex(@"^(?<name>\S+)\s+=\s+\$(?<value>[0-9A-Fa-f]+)\s*;\s*(?<kind>\w+),\s*(?<scope>\w+),\s*[^,]*,\s*(?<module>[^,]*),\s*(?<section>[^,]*),")]
    private static partial Regex MapLineRegex();

    internal static List<MapSymbol> ParseZ88dkMap(IEnumerable<string> lines)
    {
        var list = new List<MapSymbol>();
        foreach (string line in lines)
        {
            var m = MapLineRegex().Match(line);
            if (!m.Success) continue;
            int value = int.Parse(m.Groups["value"].Value, NumberStyles.HexNumber);
            list.Add(new MapSymbol(m.Groups["name"].Value, (ushort)value, m.Groups["kind"].Value == "addr",
                m.Groups["scope"].Value, m.Groups["module"].Value.Trim(), m.Groups["section"].Value.Trim()));
        }
        return list;
    }

    // listing line with code: "   342  0006  7b                	ld	a, e"
    [GeneratedRegex(@"^\s*(?<n>\d+)\s+(?<addr>[0-9a-f]{4})\s+(?<bytes>[0-9a-f]+)(?:\s+(?<src>.*))?$")]
    private static partial Regex LisCodeRegex();

    // continuation of a long DEFM: "              6f19004300006e20  "
    [GeneratedRegex(@"^\s{8,}(?<bytes>(?:[0-9a-f]{2})+)\s*$")]
    private static partial Regex LisContinuationRegex();

    // listing line without code: "   340                          l_main_00102:"
    [GeneratedRegex(@"^\s*(?<n>\d+)\s{2,}(?<src>.*)$")]
    private static partial Regex LisTextRegex();

    [GeneratedRegex(@"^\s*;(?<file>[^;]+?\.[ch]):(?<line>\d+):")]
    private static partial Regex CLineCommentRegex();

    [GeneratedRegex(@"^\s*(?<label>[A-Za-z_.$][\w.$]*):")]
    private static partial Regex LabelRegex();

    [GeneratedRegex(@"^\s*SECTION\s+(?<name>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex SectionRegex();

    /// <summary>
    /// Adds the lines of one module listing. Listing addresses are offsets within each section of
    /// the module; a label whose final address is in the map gives the section's base.
    /// C files: code belongs to the last ";file.c:N:" comment. Assembler files: to the listing line.
    /// </summary>
    internal static void AddListing(SourceMap map, IReadOnlyList<string> lis, string source, IReadOnlyList<string> sources, List<MapSymbol> symbols)
    {
        bool isC = source.EndsWith(".c", StringComparison.OrdinalIgnoreCase);
        string module = Path.GetFileName(source).Replace('.', '_');
        var byName = symbols.Where(s => s.Module.Equals(module, StringComparison.OrdinalIgnoreCase) || s.Scope == "public")
                            .GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First());

        var location = new Dictionary<string, int>();     // section -> current offset
        var bases = new Dictionary<string, int>();        // section -> address of offset 0
        var blocks = new List<(string Section, int Offset, int Length, string File, int Line)>();
        var dataBlocks = new List<(string Section, int Offset, int Length)>();
        string section = "code_compiler";
        string? cFile = null;
        int cLine = 0;

        foreach (string line in lis)
        {
            // a long DEFM continues its bytes on lines without line number and address
            var more = LisContinuationRegex().Match(line);
            if (more.Success && isC && dataBlocks.Count > 0 && !section.StartsWith("code", StringComparison.Ordinal))
            {
                int extra = more.Groups["bytes"].Value.Length / 2;
                var last = dataBlocks[^1];
                dataBlocks[^1] = last with { Length = last.Length + extra };
                location[section] = last.Offset + last.Length + extra;
                continue;
            }
            var code = LisCodeRegex().Match(line);
            string src;
            if (code.Success)
            {
                int offset = int.Parse(code.Groups["addr"].Value, NumberStyles.HexNumber);
                int length = code.Groups["bytes"].Value.Length / 2;
                src = code.Groups["src"].Value;
                location[section] = offset + length;
                if (isC)
                {
                    // only the code: string constants and variables (rodata_, data_, bss_ sections)
                    // must not become line starts (stepping on the board plants RST 28 there)
                    if (section.StartsWith("code", StringComparison.Ordinal))
                    {
                        if (cFile != null) blocks.Add((section, offset, length, cFile, cLine));
                    }
                    else
                    {
                        dataBlocks.Add((section, offset, length));   // shown as DB in the disassembly
                    }
                }
                else
                {
                    blocks.Add((section, offset, length, source, int.Parse(code.Groups["n"].Value)));
                }
                CheckLabel(src, offset);
                continue;
            }
            var text = LisTextRegex().Match(line);
            if (!text.Success) continue;
            src = text.Groups["src"].Value;
            var sec = SectionRegex().Match(src);
            if (sec.Success)
            {
                section = sec.Groups["name"].Value;
                continue;
            }
            var c = CLineCommentRegex().Match(src);
            if (c.Success)
            {
                string name = c.Groups["file"].Value.Trim();
                cFile = sources.FirstOrDefault(s => Path.GetFileName(s).Equals(Path.GetFileName(name), StringComparison.OrdinalIgnoreCase))
                        ?? Path.Combine(Path.GetDirectoryName(source)!, name);
                cLine = int.Parse(c.Groups["line"].Value);
                continue;
            }
            CheckLabel(src, location.GetValueOrDefault(section));
        }

        foreach (var b in blocks)
            if (bases.TryGetValue(b.Section, out int baseAddress))
                map.Add((ushort)(baseAddress + b.Offset), b.Length, b.File, b.Line, b.Section.StartsWith("code", StringComparison.Ordinal));
        foreach (var d in dataBlocks)
            if (bases.TryGetValue(d.Section, out int baseAddress))
                map.AddData((ushort)(baseAddress + d.Offset), d.Length);

        void CheckLabel(string src, int offset)
        {
            if (bases.ContainsKey(section)) return;
            var l = LabelRegex().Match(src);
            if (l.Success && byName.TryGetValue(l.Groups["label"].Value, out var sym) && sym.IsAddress)
                bases[section] = sym.Value - offset;
        }
    }

    // ---- helpers --------------------------------------------------------------------------

    /// <summary>Libraries in lib/scm whose .c file is added to a program that includes their .h.</summary>
    public static readonly string[] RuntimeLibraries = ["gfx", "vdp", "vgfx"];

    private static bool Includes(string source, string header) =>
        File.Exists(source) && System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(source),
            @"#\s*include\s*[<""]" + System.Text.RegularExpressions.Regex.Escape(header) + @"[>""]");

    private static string Slash(string path) => path.Replace('\\', '/');

    /// <summary>
    /// A path for zcc's command line, without spaces where possible: relative to <paramref name="workDir"/>
    /// (zcc runs there), or the Windows 8.3 short name when the relative path still has a space.
    /// </summary>
    internal static string ZccPath(string path, string workDir)
    {
        string full = Path.GetFullPath(path);
        string rel = Path.GetRelativePath(workDir, full);
        return Slash(rel.Contains(' ') ? WithoutSpaces(full, rel) : rel);
    }

    /// <summary>The Windows 8.3 short name of a path with spaces (or the path itself if there is none).</summary>
    private static string WithoutSpaces(string full, string? otherwise = null)
    {
        if (full.Contains(' ') && OperatingSystem.IsWindows())
        {
            var buffer = new StringBuilder(1024);
            if (GetShortPathName(full, buffer, buffer.Capacity) > 0 && !buffer.ToString().Contains(' '))
                return buffer.ToString();
        }
        return otherwise ?? full;
    }

    private const string ToolchainHint =
        "the toolchain folder (zmac, z88dk) is in the repository (Z180-Studio\\toolchain) or set as ToolchainRoot in the settings file (manual, section 2)";

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "GetShortPathNameW")]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);

    private static BuildResult Fail(SourceLanguage language, string text, Stopwatch sw) => new()
    {
        Success = false,
        Language = language,
        Messages = new[] { new BuildMessage(MessageKind.Error, null, 0, text) },
        Log = text,
        Duration = sw.Elapsed,
    };

    private sealed record RunResult(int ExitCode, string Output);

    private async Task<RunResult> RunAsync(string exe, string args, string workDir, IDictionary<string, string>? env, CancellationToken cancel)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
        var output = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Settings.Timeout);
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancel.IsCancellationRequested) throw;
            lock (output) output.AppendLine($"{Path.GetFileName(exe)} did not finish within {Settings.Timeout.TotalSeconds:F0} s and was stopped");
            return new RunResult(-1, output.ToString());
        }
        p.WaitForExit();   // flush the async output readers
        lock (output) return new RunResult(p.ExitCode, output.ToString());
    }
}
