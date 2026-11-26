using System.Collections.ObjectModel;
using Z180.Core.Debugging;
using Z180.Core.Machine;

namespace Z180.Studio;

/// <summary>Choosing the debug target: the simulator or the real board (SC126 or aZ80) on a serial port.</summary>
public sealed partial class MainViewModel
{
    private bool _useBoard;
    private string _boardPort = "COM30";
    private string _connection = "";
    private ScmTarget? _board;

    public ObservableCollection<string> Ports { get; } = new();

    public bool IsSimulator => !_useBoard;

    /// <summary>Debug the real board (true) or the simulator.</summary>
    public bool UseBoard
    {
        get => _useBoard;
        set
        {
            if (_useBoard == value || Busy) return;
            _ = SwitchTargetAsync(value);
        }
    }

    public string BoardPort
    {
        get => _boardPort;
        set => Set(ref _boardPort, value == null ? "" : IsWifiAddress(value) ? value.Trim() : value.Trim().ToUpperInvariant());
    }

    /// <summary>Connection text in the toolbar beside the port box ("SCM answers").</summary>
    public string Connection { get => _connection; private set => Set(ref _connection, value); }

    public Task ConnectBoardAsync() => _useBoard ? Task.CompletedTask : SwitchTargetAsync(true);
    /// <summary>"COM30" is the USB adapter; anything else ("z180.local", "192.168.0.80:2323") the WiFi bridge.</summary>
    public static bool IsWifiAddress(string text) =>
        !System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^COM\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static (string Host, int Port) ParseHost(string text)
    {
        text = text.Trim();
        int colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out int port)) return (text[..colon], port);
        return (text, TcpLink.DefaultPort);
    }

    public void RefreshPorts()
    {
        Ports.Clear();
        foreach (string p in SerialPortLink.PortNames()) Ports.Add(p);
        if (!IsAz80) Ports.Add(_settings.WifiHost);   // the ESP32-C3 bridge on serial B of the SC126
        OnPropertyChanged(nameof(BoardPort));   // the editable box loses its text when the list is rebuilt
    }

    private void AttachTarget(IDebugTarget target)
    {
        Target = target;
        target.ConsoleOutput += OnTargetConsole;
        if (target is ScmTarget board) board.Progress += SetProgress;
        target.StateChanged += OnTargetState;
        if (target is ScmTarget scm) scm.Log += OnTargetLog;
        target.Map = UsableMap();
        OnPropertyChanged(nameof(Target));
    }

    private void DetachTarget(IDebugTarget target)
    {
        Display.ClearMouse();
        target.ConsoleOutput -= OnTargetConsole;
        if (target is ScmTarget board) board.Progress -= SetProgress;
        target.StateChanged -= OnTargetState;
        if (target is ScmTarget scm) scm.Log -= OnTargetLog;
    }

    private void OnTargetState(TargetState state, StopReason reason)
    {
        // decided when the event is raised: a simulator event still queued after switching to the
        // board must not count as an answer of the board
        bool fromBoard = _board != null && ReferenceEquals(Target, _board);
        _ui.BeginInvoke(() => OnTargetStateOnUi(state, reason, fromBoard));
    }

    private void OnTargetStateOnUi(TargetState state, StopReason reason, bool fromBoard)
    {
        // every state change of the board target comes from an SCM answer (banner, prompt, Trap, step)
        if (fromBoard && reason != StopReason.Timeout) SetConnection(true);
        OnTargetStateChanged(state, reason);
    }

    /// <summary>Toolbar text: refreshed by every board operation, not only the probe when connecting.</summary>
    private void SetConnection(bool answers)
    {
        if (!_useBoard || _board == null) return;
        Connection = answers ? "SCM answers" : "no SCM prompt";   // the port is in the box beside it
    }

    private string _connectedPort = "";
    private void OnTargetLog(string text) => _ui.BeginInvoke(() => WriteLog(text));

    private async Task SwitchTargetAsync(bool board)
    {
        Busy = true;
        using var progress = BeginProgress(board ? $"Connecting to {BoardPort}" : "Simulator");
        try
        {
            if (board)
            {
                ScmTarget target;
                var system = _system;
                bool wifi = IsWifiAddress(BoardPort);
                TcpLink? tcp = null;
                try
                {
                    ISerialLink link;
                    if (wifi && system.Kind == SystemKind.Az80)
                        throw new InvalidOperationException("the aZ80 is connected with its USB adapter (COM port); there is no WiFi bridge");
                    if (wifi)
                    {
                        Status = $"Connecting to {BoardPort} ...";
                        var (host, port) = ParseHost(BoardPort);
                        // reset and CONSOLE 2 go through the USB adapter when it is plugged in
                        ISerialLink? usb = null;
                        try { usb = new SerialPortLink(_settings.ResetPort); } catch (Exception) { usb = null; }
                        tcp = await Task.Run(() => new TcpLink(host, port, usb));
                        link = tcp;
                    }
                    else
                    {
                        link = new SerialPortLink(BoardPort, system.Baud, system.ResetLine);
                    }
                    target = new ScmTarget(link, $"{system.ShortName} on {BoardPort}")
                    {
                        Baud = system.Baud,
                        Cpu = system.Cpu,
                        BoardName = system.ShortName,
                        SoftReset = !system.ResetLine,
                    };
                    target.ResetButtonNeeded += () => _ui.BeginInvoke(() =>
                    {
                        Status = $"Press the RESET button of the {system.ShortName} - a running program cannot be stopped otherwise";
                        ShowPane?.Invoke("output");
                    });
                }
                catch (Exception ex)
                {
                    Status = $"{BoardPort} cannot be opened: {ex.Message}";
                    WriteLog(Status);
                    OnPropertyChanged(nameof(UseBoard));
                    return;
                }
                // the simulator keeps running in the background; its console is not shown
                DetachTarget(Simulator);
                _board = target;
                _connectedPort = BoardPort;
                _useBoard = true;
                AttachTarget(target);
                ConsoleOutput?.Invoke(System.Text.Encoding.ASCII.GetBytes($"\n--- {system.ShortName} board on {BoardPort} ---\n"));
                SetProgress("Asking SCM", null);
                bool answers = await target.ProbeAsync();
                if (!answers && tcp is { HasUsb: true, BridgeReset: false })
                {
                    // SCM listens on serial A after a reset: move it to serial B (WiFi)
                    await Task.Run(tcp.SwitchConsoleToSerialB);
                    answers = await target.ProbeAsync();
                }
                SetConnection(answers);
                Status = answers
                    ? $"Connected to the {system.ShortName} on {BoardPort} (SCM prompt) - F5 resets the board, loads and starts the program"
                    : wifi
                        ? tcp is { BridgeReset: true } ? $"{BoardPort} is connected but SCM does not answer (a program runs?) - Shift+F5 resets the board over WiFi" : $"{BoardPort} is connected but SCM does not answer - bridge on serial A: press the reset button; on serial B: plug in the USB cable ({_settings.ResetPort}) and press Shift+F5, or type CONSOLE 2 on serial A"
                        : system.ResetLine
                            ? $"{BoardPort} is open but SCM does not answer - Shift+F5 resets the board (DTR)"
                            : $"{BoardPort} is open but SCM does not answer - press the RESET button of the {system.ShortName}";
                WriteLog(Status);
                SavePortSetting(system, BoardPort);
            }
            else
            {
                if (_board != null)
                {
                    DetachTarget(_board);
                    _board.Dispose();
                    _board = null;
                }
                _useBoard = false;
                AttachTarget(Simulator);
                Connection = "";
                ConsoleOutput?.Invoke(System.Text.Encoding.ASCII.GetBytes("\n--- simulator ---\n"));
                Status = "Simulator";
            }
            _settings.UseBoard = _useBoard;
            OnPropertyChanged(nameof(UseBoard));
            OnPropertyChanged(nameof(IsSimulator));
            TargetState = Target.State;
            StateText = Target.State == TargetState.Running ? "Running" : "Stopped";
            ApplyBreakpoints();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Runs a debugger action and reports failures (board timeouts, port errors) instead of crashing.</summary>
    private async Task Guard(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
            WriteLog($"{Target.Name}: {ex.Message}");
            if (ex is TimeoutException) SetConnection(false);
            ShowPane?.Invoke("output");
        }
    }
}
