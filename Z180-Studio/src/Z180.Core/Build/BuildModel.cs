namespace Z180.Core.Build;

/// <summary>Where the toolchains live (D8: copied to I:\Z180-Toolchain).</summary>
public sealed record ToolchainSettings
{
    public const string DefaultRoot = @"I:\Z180-Toolchain";

    public string ZmacExe { get; init; } = Path.Combine(DefaultRoot, "zmac", "zmac.exe");
    public string Z88dkRoot { get; init; } = Path.Combine(DefaultRoot, "z88dk");

    /// <summary>Folder with scm.h and scm_runtime.asm (the C runtime for SCM).</summary>
    public string RuntimeDir { get; init; } = FindRuntimeDir();

    /// <summary>Kill a tool that runs longer than this.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    private static string FindRuntimeDir()
    {
        // installed: <app>\lib\scm ; development: walk up to Z180-Studio\lib\scm
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "lib", "scm");
            if (File.Exists(Path.Combine(candidate, "scm.h"))) return candidate;
        }
        return Path.Combine(AppContext.BaseDirectory, "lib", "scm");
    }
}

public enum SourceLanguage
{
    /// <summary>zmac assembler (.z, .asm, .z80, .s).</summary>
    Assembler,

    /// <summary>z88dk with SDCC (.c), extra .asm files in z80asm syntax.</summary>
    C,
}

/// <summary>What to build: a main file, optional further sources (C projects), load address.</summary>
public sealed record BuildProject(string MainFile)
{
    public IReadOnlyList<string> ExtraSources { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The computer the program is for: Z180 instructions only for the SC126; C programs see
    /// __SC126__ or __AZ80__ (scm.h picks the LED and I/O ports).
    /// </summary>
    public Machine.SystemKind System { get; init; } = Machine.SystemKind.Sc126;

    /// <summary>Load and start address for C programs (assembler programs set it with ORG).</summary>
    public ushort Origin { get; init; } = 0x8000;

    public string OutputDirectory { get; init; } = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(MainFile))!, "build");

    public SourceLanguage Language =>
        Path.GetExtension(MainFile).Equals(".c", StringComparison.OrdinalIgnoreCase) ? SourceLanguage.C : SourceLanguage.Assembler;

    public string BaseName => Path.GetFileNameWithoutExtension(MainFile);
}

public enum MessageKind { Error, Warning, Info }

public sealed record BuildMessage(MessageKind Kind, string? File, int Line, string Text)
{
    public override string ToString() => File == null ? $"{Kind}: {Text}" : $"{Path.GetFileName(File)}({Line}): {Kind}: {Text}";
}

public sealed record SourceLocation(string File, int Line)
{
    public override string ToString() => $"{Path.GetFileName(File)}:{Line}";
}

public sealed class BuildResult
{
    public bool Success { get; init; }
    public SourceLanguage Language { get; init; }
    public IReadOnlyList<BuildMessage> Messages { get; init; } = Array.Empty<BuildMessage>();
    public IReadOnlyList<IntelHex.Segment> Image { get; init; } = Array.Empty<IntelHex.Segment>();
    public SourceMap Map { get; init; } = new();

    /// <summary>Start address: ORG of the first code (assembler) or the load address (C).</summary>
    public ushort EntryPoint { get; init; }

    /// <summary>Intel HEX of the image, ready to paste into SCM.</summary>
    public string? HexFile { get; init; }

    /// <summary>Full tool output.</summary>
    public string Log { get; init; } = "";

    public TimeSpan Duration { get; init; }

    public int Size => Image.Sum(s => s.Data.Length);
    public IEnumerable<BuildMessage> Errors => Messages.Where(m => m.Kind == MessageKind.Error);
}
