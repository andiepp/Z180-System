using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Z180.Core.Build;
using Z180.Core.Debugging;
using Z180.Core.Machine;
using Z180.Studio.Editor;

namespace Z180.Studio;

/// <summary>Files, build and the overall state of the window. Debugging is in MainViewModel.Debug.cs.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings _settings;
    private readonly Dispatcher _ui;
    private SourceDocument? _active;
    private BuildResult? _lastBuild;
    private bool _buildStale = true;
    private bool _busy;
    private string _status = "Ready";
    private string _buildSummary = "";
    private string _log = "";

    public MainViewModel(AppSettings settings, Dispatcher ui)
    {
        _settings = settings;
        _ui = ui;
        RealTime = settings.RealTime;
        InstructionSteps = settings.InstructionSteps;
        MemoryAddressText = settings.MemoryAddress;
        _system = settings.System.Equals(SystemProfile.Az80.ShortName, StringComparison.OrdinalIgnoreCase) ? SystemProfile.Az80 : SystemProfile.Sc126;
        _sc126.LoadRom(ReadRom(SystemProfile.Sc126));
        _az80.LoadRom(ReadRom(SystemProfile.Az80));
        Simulator = new SimulatorSession(MachineOf(_system)) { RealTime = RealTime };
        Target = Simulator;
        AttachTarget(Simulator);
        Io.Profile = _system;
        _boardPort = PortSettingOf(_system);
        RefreshPorts();
        InitDebugViews();
        InitDisplay();
        CreateCommands();
    }

    public SimulatorSession Simulator { get; }
    public IDebugTarget Target { get; private set; }

    /// <summary>Console bytes for the terminal (UI thread).</summary>
    public event Action<byte[]>? ConsoleOutput;

    /// <summary>The window should show a pane: "console", "output", "disassembly".</summary>
    public event Action<string>? ShowPane;

    public ObservableCollection<SourceDocument> Documents { get; } = new();
    public ObservableCollection<BuildMessage> Messages { get; } = new();

    public SourceDocument? ActiveDocument
    {
        get => _active;
        set
        {
            if (Set(ref _active, value)) OnPropertyChanged(nameof(WindowTitle));
        }
    }

    public string WindowTitle => ActiveDocument == null ? "Z180 Studio" : $"{ActiveDocument.FileName} - Z180 Studio";

    public string Status { get => _status; set => Set(ref _status, value); }
    public string BuildSummary { get => _buildSummary; set => Set(ref _buildSummary, value); }

    /// <summary>Output pane text (build log and messages of the IDE).</summary>
    public string Log { get => _log; private set => Set(ref _log, value); }

    public bool Busy
    {
        get => _busy;
        private set { Set(ref _busy, value); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    }

    public BuildResult? LastBuild => _lastBuild;

    public IReadOnlyList<string> RecentFiles => _settings.RecentFiles;

    public void WriteLog(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  {text}\n";
        Log = (Log.Length > 100_000 ? Log[^50_000..] : Log) + line;
    }

    // ---- startup / shutdown -----------------------------------------------------------------

    public async Task StartupAsync(string[] args)
    {
        WriteLog($"Z180 Studio - {_system.Name}: simulator with {SimulatorRomText}, zmac and z88dk builds.");
        foreach (string f in args.Length > 0 ? args : _settings.OpenFiles.ToArray())
            if (File.Exists(f)) Open(f);
        if (Documents.Count == 0)
        {
            string example = Path.Combine(AppContext.BaseDirectory, "examples", "c", "hello", "hello.c");
            if (File.Exists(example)) WriteLog($"Examples: {Path.Combine(AppContext.BaseDirectory, "examples")}");
        }
        var active = Documents.FirstOrDefault(d => string.Equals(d.FilePath, _settings.ActiveFile, StringComparison.OrdinalIgnoreCase));
        ActiveDocument = active ?? Documents.FirstOrDefault();
        Status = "Starting the simulator...";
        await Simulator.ResetAsync();
        Status = $"SCM running in the {_system.ShortName} simulator";
        // a scripted check connects only with --board: it must not reset or switch the board on its own
        if (_settings.UseBoard && !App.Scripted) await SwitchTargetAsync(true);
    }

    public void SaveSettings(Window window)
    {
        _settings.OpenFiles = Documents.Select(d => d.FilePath).ToList();
        _settings.ActiveFile = ActiveDocument?.FilePath;
        _settings.RealTime = RealTime;
        _settings.InstructionSteps = InstructionSteps;
        _settings.MemoryAddress = MemoryAddressText;
        _settings.Breakpoints = Documents.Where(d => d.BreakpointLines.Count > 0)
            .ToDictionary(d => d.FilePath, d => d.BreakpointLines.ToList(), StringComparer.OrdinalIgnoreCase);
        _settings.WindowMaximized = window.WindowState == WindowState.Maximized;
        if (window.WindowState == WindowState.Normal)
        {
            _settings.WindowWidth = window.Width;
            _settings.WindowHeight = window.Height;
        }
        _settings.Save();
    }

    /// <summary>Script option --toolchain (not saved).</summary>
    public string? ToolchainRootOverride { get; set; }

    public bool ConfirmClose()
    {
        var dirty = Documents.Where(d => d.IsDirty).ToList();
        if (dirty.Count == 0) return true;
        var answer = MessageBox.Show($"Save changes to {string.Join(", ", dirty.Select(d => d.FileName))}?",
            "Z180 Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) foreach (var d in dirty) d.Save();
        return true;
    }

    public void Dispose()
    {
        _board?.Dispose();
        Simulator.Dispose();
    }

    // ---- files --------------------------------------------------------------------------------

    public SourceDocument Open(string path)
    {
        path = Path.GetFullPath(path);
        var doc = Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (doc == null)
        {
            doc = new SourceDocument(path);
            doc.Changed += _ => MarkStale();
            doc.BreakpointToggled += OnBreakpointToggled;
            if (_settings.Breakpoints.TryGetValue(path, out var lines))
                foreach (int l in lines) doc.SetBreakpoint(l, true);
            Documents.Add(doc);
            AddRecent(path);
        }
        ActiveDocument = doc;
        return doc;
    }

    private void AddRecent(string path)
    {
        _settings.RecentFiles.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        _settings.RecentFiles.Insert(0, path);
        if (_settings.RecentFiles.Count > 10) _settings.RecentFiles.RemoveAt(10);
        OnPropertyChanged(nameof(RecentFiles));
    }

    private void OpenDialog()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Z180 sources (*.z;*.asm;*.z80;*.c;*.h;*.inc)|*.z;*.asm;*.z80;*.c;*.h;*.inc|All files (*.*)|*.*",
            InitialDirectory = ActiveDocument != null ? Path.GetDirectoryName(ActiveDocument.FilePath) : Path.Combine(AppContext.BaseDirectory, "examples"),
        };
        if (dlg.ShowDialog() == true) Open(dlg.FileName);
    }

    private void NewFile(string extension)
    {
        var dlg = new SaveFileDialog
        {
            Filter = extension == ".c" ? "C program (*.c)|*.c" : "Assembler program (*.z)|*.z",
            FileName = "program" + extension,
            InitialDirectory = ActiveDocument != null ? Path.GetDirectoryName(ActiveDocument.FilePath) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog() != true) return;
        string template = extension == ".c" ? NewCTemplate : IsAz80 ? NewAz80AsmTemplate : NewAsmTemplate;
        File.WriteAllText(dlg.FileName, template);
        Open(dlg.FileName);
    }

    private const string NewCTemplate = """
        /* C program, started from SCM with  g 8000 */
        #include <stdio.h>
        #include "scm.h"

        int main(void)
        {
            printf("Hello " SCM_SYSTEM "\n");
            LEDS = 0x55;
            return 0;   /* back to the SCM prompt */
        }

        """;

    private const string NewAsmTemplate = """
        ; Z180 program, started from SCM with  g 8000 ; RET returns to the monitor

                    .ORG 8000h
        start:      ld   a,55h
                    out  (0Dh),a        ; SC126 LEDs
                    ret

        """;

    private const string NewAz80AsmTemplate = """
        ; aZ80 program (Z80), started from SCM with  g 8000 ; RET returns to the monitor

                    .ORG 8000h
        start:      ld   a,55h
                    out  (00h),a        ; LEDs of the Digital I/O card; IN A,(00h) reads the buttons
                    ret

        """;

    private void Save(SourceDocument? doc)
    {
        if (doc == null) return;
        doc.Save();
        Status = $"Saved {doc.FileName}";
    }

    private void SaveAs()
    {
        var doc = ActiveDocument;
        if (doc == null) return;
        var dlg = new SaveFileDialog { FileName = doc.FileName, InitialDirectory = Path.GetDirectoryName(doc.FilePath) };
        if (dlg.ShowDialog() != true) return;
        doc.SaveAs(dlg.FileName);
        AddRecent(doc.FilePath);
        OnPropertyChanged(nameof(WindowTitle));
        MarkStale();
    }

    public void Close(SourceDocument? doc)
    {
        if (doc == null) return;
        if (doc.IsDirty)
        {
            var answer = MessageBox.Show($"Save changes to {doc.FileName}?", "Z180 Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.Yes) doc.Save();
        }
        _settings.Breakpoints[doc.FilePath] = doc.BreakpointLines.ToList();
        int i = Documents.IndexOf(doc);
        Documents.Remove(doc);
        if (ActiveDocument == doc) ActiveDocument = Documents.Count == 0 ? null : Documents[Math.Min(i, Documents.Count - 1)];
    }

    // ---- build --------------------------------------------------------------------------------

    /// <summary>The program to build: the active document, or the main file of the last build when the active one is an include.</summary>
    private string? ProgramFile()
    {
        var doc = ActiveDocument;
        if (doc == null) return null;
        string ext = Path.GetExtension(doc.FilePath).ToLowerInvariant();
        if (ext is ".h" or ".inc" && _lastBuildMain != null) return _lastBuildMain;
        return doc.FilePath;
    }

    private string? _lastBuildMain;

    private void MarkStale()
    {
        if (_buildStale) return;
        _buildStale = true;
        BuildSummary = _lastBuild?.Success == true ? "changed since build" : BuildSummary;
    }

    public async Task<BuildResult?> BuildAsync()
    {
        string? main = ProgramFile();
        if (main == null) return null;
        foreach (var d in Documents.Where(d => d.IsDirty)) d.Save();
        Busy = true;
        using var progress = BeginProgress($"Building {Path.GetFileName(main)}");
        Status = $"Building {Path.GetFileName(main)}...";
        Messages.Clear();
        try
        {
            var settings = new ToolchainSettings(ToolchainRootOverride ?? _settings.ToolchainRoot);
            var result = await new Builder(settings).BuildAsync(new BuildProject(main) { System = _system.Kind });
            _lastBuild = result.Success ? result : _lastBuild;
            _lastBuildMain = main;
            foreach (var m in result.Messages) Messages.Add(m);
            foreach (var d in Documents)
                d.SetErrors(result.Messages.Where(m => m.Kind == MessageKind.Error && m.File != null && SourceMap.SameFile(m.File, d.FilePath)).Select(m => m.Line));
            if (result.Success)
            {
                _buildStale = false;
                BuildSummary = $"Built ✓  {result.Size} bytes at {result.EntryPoint:X4}h";
                Status = $"Built {Path.GetFileName(main)}: {result.Size} bytes, {result.Map.Symbols.Count} symbols, {result.Duration.TotalSeconds:F1} s";
                WriteLog(Status + $"  ({result.HexFile})");
                Target.Map = result.Map;
                ApplyBreakpoints();
            }
            else
            {
                int errors = result.Errors.Count();
                BuildSummary = $"{errors} error{(errors == 1 ? "" : "s")}";
                Status = $"Build failed: {result.Errors.FirstOrDefault()}";
                WriteLog($"Build of {Path.GetFileName(main)} failed:\n{result.Log}");
                ShowPane?.Invoke("output");
                var first = result.Errors.FirstOrDefault(e => e.File != null);
                if (first != null) GoTo(first);
            }
            return result.Success ? result : null;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Opens the file of a message (or a source location) and puts the caret on the line.</summary>
    public void GoTo(BuildMessage message)
    {
        if (message.File == null || !File.Exists(message.File)) return;
        var doc = Open(message.File);
        _ui.BeginInvoke(DispatcherPriority.Background, () => doc.GoTo(message.Line));
    }

    private async Task<BuildResult?> EnsureBuiltAsync()
    {
        if (_lastBuild != null && !_buildStale && !Documents.Any(d => d.IsDirty) && _lastBuildMain == ProgramFile())
            return _lastBuild;
        return await BuildAsync();
    }
}
