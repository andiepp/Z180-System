using System.Diagnostics;
using System.Windows.Threading;

namespace Z180.Studio;

/// <summary>
/// Progress of long operations (connect, build, reset, download, verify, start) in the status bar: the step,
/// a bar (a share when it is known, else running), and the seconds since the operation began.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Stopwatch _progressClock = new();
    private DispatcherTimer? _progressTimer;
    private int _progressDepth;
    private string _progressStep = "";
    private double? _progressShare;
    private bool _progressVisible;
    private string _progressText = "";
    private double _progressValue;
    private bool _progressRunning = true;

    public bool ProgressVisible { get => _progressVisible; private set => Set(ref _progressVisible, value); }

    /// <summary>"Downloading 42 %  7 s".</summary>
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    /// <summary>0..100 when the share is known.</summary>
    public double ProgressValue { get => _progressValue; private set => Set(ref _progressValue, value); }

    /// <summary>The share is not known: the bar runs.</summary>
    public bool ProgressRunning { get => _progressRunning; private set => Set(ref _progressRunning, value); }

    /// <summary>Begins an operation (UI thread); dispose the result when it ends. Operations may nest.</summary>
    public IDisposable BeginProgress(string step)
    {
        if (_progressDepth++ == 0) _progressClock.Restart();
        SetProgress(step, null);
        ProgressVisible = true;
        if (_progressTimer == null)
        {
            _progressTimer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromMilliseconds(250) };
            _progressTimer.Tick += (_, _) => ShowProgress();
        }
        _progressTimer.Start();
        return new ProgressScope(this);
    }

    /// <summary>The present step; share 0..1 or null. Any thread.</summary>
    public void SetProgress(string step, double? share)
    {
        if (!_ui.CheckAccess())
        {
            _ui.BeginInvoke(() => SetProgress(step, share));
            return;
        }
        if (_progressDepth == 0) return;
        _progressStep = step;
        _progressShare = share;
        ShowProgress();
    }

    private void ShowProgress()
    {
        double s = _progressClock.Elapsed.TotalSeconds;
        string share = _progressShare is { } f ? $" {f * 100:F0} %" : "";
        ProgressText = $"{_progressStep}{share}" + (s >= 1 ? $"   {s:F0} s" : "");
        ProgressRunning = _progressShare == null;
        ProgressValue = (_progressShare ?? 0) * 100;
    }

    private void EndProgress()
    {
        if (_progressDepth == 0 || --_progressDepth > 0) return;
        _progressTimer?.Stop();
        ProgressVisible = false;
        _progressStep = "";
    }

    private sealed class ProgressScope(MainViewModel owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (owner._ui.CheckAccess()) owner.EndProgress();
            else owner._ui.BeginInvoke(owner.EndProgress);
        }
    }
}
