using System.Collections.ObjectModel;
using Z180.Core.Debugging;

namespace Z180.Studio;

/// <summary>Choosing the debug target: the simulator or the real SC126 on a serial port.</summary>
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
        set => Set(ref _boardPort, value?.Trim().ToUpperInvariant() ?? "");
    }

    /// <summary>Connection text in the toolbar ("COM30: SCM answers").</summary>
    public string Connection { get => _connection; private set => Set(ref _connection, value); }

    public Task ConnectBoardAsync() => _useBoard ? Task.CompletedTask : SwitchTargetAsync(true);

    public void RefreshPorts()
    {
        Ports.Clear();
        foreach (string p in SerialPortLink.PortNames()) Ports.Add(p);
    }

    private void AttachTarget(IDebugTarget target)
    {
        Target = target;
        target.ConsoleOutput += OnTargetConsole;
        target.StateChanged += OnTargetState;
        if (target is ScmTarget scm) scm.Log += OnTargetLog;
        target.Map = UsableMap();
        OnPropertyChanged(nameof(Target));
    }

    private void DetachTarget(IDebugTarget target)
    {
        target.ConsoleOutput -= OnTargetConsole;
        target.StateChanged -= OnTargetState;
        if (target is ScmTarget scm) scm.Log -= OnTargetLog;
    }

    private void OnTargetConsole(byte[] data) => _ui.BeginInvoke(() => ConsoleOutput?.Invoke(data));
    private void OnTargetState(TargetState state, StopReason reason) => _ui.BeginInvoke(() => OnTargetStateChanged(state, reason));
    private void OnTargetLog(string text) => _ui.BeginInvoke(() => WriteLog(text));

    private async Task SwitchTargetAsync(bool board)
    {
        Busy = true;
        try
        {
            if (board)
            {
                ScmTarget target;
                try
                {
                    target = new ScmTarget(new SerialPortLink(BoardPort), $"SC126 on {BoardPort}");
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
                _useBoard = true;
                AttachTarget(target);
                ConsoleOutput?.Invoke(System.Text.Encoding.ASCII.GetBytes($"\n--- SC126 board on {BoardPort} ---\n"));
                bool answers = await target.ProbeAsync();
                Connection = answers ? $"{BoardPort}: SCM answers" : $"{BoardPort}: no SCM prompt";
                Status = answers
                    ? $"Connected to the SC126 on {BoardPort} (SCM prompt) - F5 resets the board, loads and starts the program"
                    : $"{BoardPort} is open but SCM does not answer - Shift+F5 resets the board (DTR)";
                WriteLog(Status);
                _settings.BoardPort = BoardPort;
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
            ShowPane?.Invoke("output");
        }
    }
}
