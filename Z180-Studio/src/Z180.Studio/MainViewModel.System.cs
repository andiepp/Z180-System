using System.IO;
using Z180.Core.Machine;

namespace Z180.Studio;

/// <summary>
/// The system Z180 Studio works with: the SC126 (Z180, SCM 1.3.1, COM30 115200, DTR reset) or the
/// aZ80 (Z80 at 3.6864 MHz, SCM 1.0.0 R1, COM33 57600, no reset line). Both simulated machines are
/// kept, so switching back finds the other one as it was.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Sc126Board _sc126 = new();
    private readonly Az80Board _az80 = new();
    private SystemProfile _system;

    public IReadOnlyList<SystemProfile> Systems => SystemProfile.All;

    /// <summary>Raised on the UI thread after the system changed (the window rebuilds the examples menu).</summary>
    public event Action? SystemChanged;

    public SystemProfile CurrentSystem => _system;

    /// <summary>Selected in the toolbar; switching disconnects the board and resets the other simulator.</summary>
    public SystemProfile SelectedSystem
    {
        get => _system;
        set
        {
            if (value == null || value == _system) return;
            if (Busy)
            {
                OnPropertyChanged();
                return;
            }
            _ = SwitchSystemAsync(value);
        }
    }

    public bool IsAz80 => _system.Kind == SystemKind.Az80;

    public string BoardLabel => $"{_system.ShortName} board";

    public string CpuTitle => IsAz80 ? "Z80 CPU" : "Z8S180 CPU";

    public string ConsoleTitle => IsAz80 ? "Console (ACIA)" : "Console (ASCI0)";

    private string SimulatorRomText => IsAz80 ? "SCM 1.0.0 R1 + EfexMon (aZ80 ROM)" : "SCM S6 1.3.1";

    public string SimulatorToolTip => $"{_system.ShortName} simulator with {SimulatorRomText}";

    public string BoardToolTip => IsAz80
        ? "The real aZ80 through SCM on the serial port (57600 baud). No reset line: the IDE uses SCM's RESET command, or asks for the reset button"
        : "The real SC126 through SCM on the serial port (DTR resets the board)";

    public string PortToolTip => IsAz80
        ? "COM port of the aZ80's USB adapter (57600 baud)"
        : "COM port of the USB adapter (serial A) or the WiFi bridge, e.g. z180.local (serial B; reset and CONSOLE 2 via COM30)";

    public string RealTimeToolTip => $"Simulator: run at the speed of the board ({_system.ClockHz / 1e6:0.0###} MHz) or as fast as possible";

    private ISimMachine MachineOf(SystemProfile system) => system.Kind == SystemKind.Az80 ? _az80 : _sc126;

    private static string ReadRom(SystemProfile system) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "roms", system.RomFile));

    private string PortSettingOf(SystemProfile system) => system.Kind == SystemKind.Az80 ? _settings.Az80Port : _settings.BoardPort;

    private void SavePortSetting(SystemProfile system, string port)
    {
        if (system.Kind == SystemKind.Az80) _settings.Az80Port = port; else _settings.BoardPort = port;
    }

    /// <summary>aZ80 DIO buttons clicked in the I/O card.</summary>
    private void ApplyButtons()
    {
        byte levels = Io.ButtonLevels;
        Simulator.WithMachine(m => { if (m is Az80Board a) a.Buttons = levels; });
    }

    public async Task SwitchSystemAsync(SystemProfile system)
    {
        if (system == _system) return;
        if (_useBoard) await SwitchTargetAsync(false);
        Busy = true;
        try
        {
            SavePortSetting(_system, BoardPort);
            _system = system;
            _settings.System = system.ShortName;
            RefreshPorts();
            BoardPort = PortSettingOf(system);
            Io.Profile = system;
            _buildStale = true;
            Status = $"Starting the {system.ShortName} simulator...";
            ConsoleOutput?.Invoke(System.Text.Encoding.ASCII.GetBytes($"\n--- {system.Name} simulator ---\n"));
            await Simulator.SwitchMachineAsync(MachineOf(system));
            Status = $"SCM running in the {system.ShortName} simulator";
            WriteLog($"System: {system.Name} - simulator with {SimulatorRomText}; builds {(IsAz80 ? "for the Z80 (zmac -z, __AZ80__)" : "for the Z180 (zmac --z180, __SC126__)")}");
            foreach (string name in new[] { nameof(SelectedSystem), nameof(CurrentSystem), nameof(IsAz80), nameof(BoardLabel), nameof(CpuTitle), nameof(ConsoleTitle),
                                            nameof(SimulatorToolTip), nameof(BoardToolTip), nameof(PortToolTip), nameof(RealTimeToolTip) })
                OnPropertyChanged(name);
            ApplyBreakpoints();
            SystemChanged?.Invoke();
        }
        finally
        {
            Busy = false;
        }
    }
}
