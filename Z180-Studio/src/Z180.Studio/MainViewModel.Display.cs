using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Z180.Core.Debugging;
using Z180.Core.Graphics;

namespace Z180.Studio;

/// <summary>
/// The emulated 320 x 240 display: graphics frames from the console (serial A, simulator or board)
/// and from the simulator's serial B (what the WiFi bridge would forward to the CYD).
/// </summary>
public sealed partial class MainViewModel
{
    private readonly GfxDecoder _consoleDecoder = new();
    private readonly GfxDecoder _serialBDecoder = new();
    private readonly object _decoderLock = new();
    private DateTime _lastConsoleData = DateTime.MinValue;
    private int _shownVersion = -1;
    private readonly int[] _pixels = new int[GfxDisplay.Width * GfxDisplay.Height];
    private string _displayInfo = "no frames yet";

    public GfxDisplay Display { get; } = new();

    public WriteableBitmap DisplayBitmap { get; } =
        new(GfxDisplay.Width, GfxDisplay.Height, 96, 96, PixelFormats.Bgra32, null);

    public string DisplayInfo { get => _displayInfo; private set => Set(ref _displayInfo, value); }

    public RelayCommand ClearDisplayCommand { get; private set; } = null!;
    public RelayCommand SaveDisplayCommand { get; private set; } = null!;

    private void InitDisplay()
    {
        _consoleDecoder.Frame += f => Display.Execute(f);
        // clicks are answered on the console: a mouse request on serial B is not for us
        _serialBDecoder.Frame += f => { if (f[0] != GfxProtocol.Mouse) Display.Execute(f); };
        // serial B of the simulated board (the bridge to the CYD on the real one)
        _sc126.Chip.Asci1.Transmitted += b =>
        {
            lock (_decoderLock) _serialBDecoder.Feed(new[] { b });
        };
        ClearDisplayCommand = new RelayCommand(() => Display.Reset());
        SaveDisplayCommand = new RelayCommand(SaveDisplay);
        RefreshDisplay();
    }

    /// <summary>Console bytes from the target (background thread): frames to the display, text to the terminal.</summary>
    private void OnTargetConsole(byte[] data)
    {
        byte[] text;
        lock (_decoderLock)
        {
            text = _consoleDecoder.Feed(data);
            _lastConsoleData = DateTime.UtcNow;
        }
        if (text.Length > 0) _ui.BeginInvoke(() => ConsoleOutput?.Invoke(text));
    }

    /// <summary>20 Hz: a started frame that stays incomplete was text (a typed backspace); redraw if changed.</summary>
    private void PollDisplay()
    {
        byte[]? flushed = null;
        lock (_decoderLock)
        {
            if (_consoleDecoder.HasPending && DateTime.UtcNow - _lastConsoleData > TimeSpan.FromMilliseconds(150))
                flushed = _consoleDecoder.Flush();
        }
        if (flushed is { Length: > 0 }) ConsoleOutput?.Invoke(flushed);
        RefreshDisplay();
    }

    private void RefreshDisplay()
    {
        DisplayCursor = ClickPossible ? Cursors.Hand : Cursors.Arrow;
        if (Display.Version == _shownVersion) return;
        _shownVersion = Display.Version;
        Display.CopyBgra(_pixels);
        DisplayBitmap.WritePixels(new Int32Rect(0, 0, GfxDisplay.Width, GfxDisplay.Height), _pixels, GfxDisplay.Width * 4, 0);
        DisplayInfo = Display.FramesExecuted == 0 ? "no frames yet" : $"{Display.FramesExecuted} frames, last {Display.LastCommand}";
    }

    // ---- mouse ----------------------------------------------------------------------------

    private Cursor _displayCursor = Cursors.Arrow;

    /// <summary>The hand while the program waits for a click on the display.</summary>
    public Cursor DisplayCursor { get => _displayCursor; private set => Set(ref _displayCursor, value); }

    private bool ClickPossible => Display.MouseRequested && Target.State == TargetState.Running;

    /// <summary>A click on the display: console input for the program that asked for it (MOUSE frame).</summary>
    public async void DisplayClick(int x, int y)
    {
        if (!ClickPossible || !Display.TakeMouseRequest()) return;
        var target = Target;
        foreach (byte b in GfxProtocol.Click(x, y))
        {
            // one by one: the program reads them by polling, on the boards without handshake
            target.SendConsole(new[] { b });
            await Task.Delay(5);
        }
    }

    private void SaveDisplay()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = "display.png" };
        if (dlg.ShowDialog() != true) return;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(DisplayBitmap));
        using var f = System.IO.File.Create(dlg.FileName);
        enc.Save(f);
        Status = $"Saved {dlg.FileName}";
    }
}
