using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;

namespace Z180.Studio;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => execute(parameter);
}

/// <summary>User settings, stored as JSON in %AppData%\Z180 Studio.</summary>
public sealed class AppSettings
{
    public List<string> OpenFiles { get; set; } = [];
    public string? ActiveFile { get; set; }
    public List<string> RecentFiles { get; set; } = [];
    public bool RealTime { get; set; } = true;
    public bool InstructionSteps { get; set; }
    public string MemoryAddress { get; set; } = "8000";
    public double WindowWidth { get; set; } = 1600;
    public double WindowHeight { get; set; } = 950;
    public bool WindowMaximized { get; set; }
    /// <summary>Folder with zmac and z88dk; empty or without zmac: the bundled or installed toolchain.</summary>
    public string ToolchainRoot { get; set; } = "";
    public bool UseBoard { get; set; }

    /// <summary>The Display card emulates the aZ80 VDP (ANSI terminal with graphics) instead of graphics frames.</summary>
    public bool VdpMode { get; set; }

    /// <summary>Emulated VDP firmware: "1.9.9" (as delivered) or "1.9.10" (with the escape sequence fixes).</summary>
    public string VdpFirmware { get; set; } = "1.9.9";

    /// <summary>The selected system: "SC126" or "aZ80".</summary>
    public string System { get; set; } = "SC126";

    /// <summary>Board connection of the SC126 (COM port or WiFi bridge).</summary>
    public string BoardPort { get; set; } = "COM30";

    /// <summary>COM port of the aZ80's USB adapter.</summary>
    public string Az80Port { get; set; } = "COM33";

    /// <summary>The WiFi bridge (ESP32-C3 on serial B), host[:port].</summary>
    public string WifiHost { get; set; } = "z180.local";

    /// <summary>USB adapter used for reset and CONSOLE 2 while debugging over WiFi.</summary>
    public string ResetPort { get; set; } = "COM30";

    /// <summary>Where F1 writes and opens the manual (falls back to %AppData%\Z180 Studio if unusable).</summary>
    public string ManualFolder { get; set; } = "";

    /// <summary>Breakpoint lines per file.</summary>
    public Dictionary<string, List<int>> Breakpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Z180 Studio", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception) { /* corrupt settings: start fresh */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { /* settings are a convenience only */ }
    }
}
