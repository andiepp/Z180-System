using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private DateTime _lastConsoleData = DateTime.MinValue, _lastFrame = DateTime.MinValue;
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
        InitVdp();
        _consoleDecoder.Frame += f =>
        {
            Display.Execute(f);
            _lastFrame = DateTime.UtcNow;
        };
        // clicks are answered on the console: a mouse request on serial B is not for us
        _serialBDecoder.Frame += f => { if (f[0] != GfxProtocol.Mouse) Display.Execute(f); };
        // serial B of the simulated board (the bridge to the CYD on the real one)
        _sc126.Chip.Asci1.Transmitted += b =>
        {
            lock (_decoderLock) _serialBDecoder.Feed(new[] { b });
        };
        ClearDisplayCommand = new RelayCommand(() => { if (VdpMode) ResetVdp(); else Display.Reset(); });
        SaveDisplayCommand = new RelayCommand(SaveDisplay);
        RefreshDisplay();
        // pictures and buttons of games: much faster than the 20 Hz of the other cards
        _displayTimer = new DispatcherTimer(DispatcherPriority.Render, _ui) { Interval = TimeSpan.FromMilliseconds(15) };
        _displayTimer.Tick += (_, _) =>
        {
            if (VdpMode) RenderVdp();
            else RefreshDisplay();
            SendButtons();
            SendExtras();
            ShowLed();
        };
        Display.Sound += (note, ms) => { if (SoundOn) _tone.Play(note, ms); };
        _displayTimer.Start();
    }

    private DispatcherTimer? _displayTimer;

    /// <summary>Console bytes from the target (background thread): frames to the display, text to the terminal.</summary>
    private void OnTargetConsole(byte[] data)
    {
        byte[] text;
        if (VdpMode)
        {
            // the VDP has no graphics frames: 08h is a backspace there
            text = Vdp.Feed(data);
            if (text.Length > 0) _ui.BeginInvoke(() => ConsoleOutput?.Invoke(text));
            return;
        }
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
            // drawing: the last frame came shortly before the silence
            bool drawing = _lastConsoleData - _lastFrame < TimeSpan.FromSeconds(1);
            if (_consoleDecoder.HasPending && DateTime.UtcNow - _lastConsoleData > TimeSpan.FromMilliseconds(_consoleDecoder.PatienceMs(drawing)))
                flushed = _consoleDecoder.Flush();
        }
        if (flushed is { Length: > 0 }) ConsoleOutput?.Invoke(flushed);
        Display.CheckStale();
    }

    private void RefreshDisplay()
    {
        if (VdpMode) return;
        DisplayCursor = ClickPossible || ButtonMode ? Cursors.Hand : Cursors.Arrow;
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

    // ---- button mode ----------------------------------------------------------------------

    private readonly ButtonSender _buttons = new();
    private int _mouseButtons, _keyButtons, _scriptButtons;

    /// <summary>The program wants the state of the buttons A and B (MOUSE frame 2).</summary>
    public bool ButtonMode => Display.ButtonMode && Target.State == TargetState.Running;

    /// <summary>Buttons held with the mouse, the keys, by the script: bit 0 = A (left), bit 1 = B (right).</summary>
    public int MouseButtons { get => _mouseButtons; set { _mouseButtons = value; SendButtons(); } }
    public int KeyButtons { get => _keyButtons; set { _keyButtons = value; SendButtons(); } }
    public int ScriptButtons { get => _scriptButtons; set { _scriptButtons = value; SendButtons(); } }

    private void SendButtons()
    {
        if (!ButtonMode)
        {
            _buttons.Reset();
            return;
        }
        if (_extrasBusy) return;                         // a paddle or dial message is going out byte by byte
        byte? b = _buttons.Next(_mouseButtons | _keyButtons | _scriptButtons, Environment.TickCount64);
        if (b != null) Target.SendConsole(new[] { b.Value });
    }

    // ---- paddle, dial, LED, sound (MOUSE bits 4 and 8, LED and SOUND frames) ----------------

    private readonly InputReporter _inputs = new();
    private readonly SquareTone _tone = new();
    private bool _extrasBusy, _paddleMode, _dialMode, _ledOn, _soundOn = true;

    /// <summary>The program wants the paddle: the slider under the display.</summary>
    public bool PaddleMode { get => _paddleMode; private set => Set(ref _paddleMode, value); }

    /// <summary>The program wants the dial: the mouse wheel over the display.</summary>
    public bool DialMode { get => _dialMode; private set => Set(ref _dialMode, value); }

    /// <summary>The paddle, 0..255 (the HHB's poti).</summary>
    public int PaddleValue
    {
        get => _inputs.Paddle;
        set { _inputs.Paddle = Math.Clamp(value, 0, 255); OnPropertyChanged(nameof(PaddleValue)); }
    }

    /// <summary>The dial's position (the HHB's encoder), changed by the mouse wheel.</summary>
    public int DialPosition => _inputs.Dial;

    public void DialStep(int steps)
    {
        if (!DialMode) return;
        _inputs.Dial += steps;
        OnPropertyChanged(nameof(DialPosition));
    }

    /// <summary>The LED frame's lamp, lit now (blinking included).</summary>
    public bool LedOn { get => _ledOn; private set => Set(ref _ledOn, value); }

    /// <summary>SOUND frames are played.</summary>
    public bool SoundOn
    {
        get => _soundOn;
        set { if (Set(ref _soundOn, value) && !value) _tone.Play(0, 0); }
    }

    private async void SendExtras()
    {
        bool running = Target.State == TargetState.Running;
        PaddleMode = running && Display.PaddleMode;
        DialMode = running && Display.DialMode;
        if (_extrasBusy) return;
        if (!PaddleMode && !DialMode)
        {
            _inputs.Reset();
            return;
        }
        byte[]? message = _inputs.Next(PaddleMode, DialMode, Environment.TickCount64);
        if (message == null) return;
        _extrasBusy = true;
        try
        {
            var target = Target;
            foreach (byte b in message)
            {
                // one by one, as the click: the program reads them by polling, the boards have no handshake
                target.SendConsole(new[] { b });
                await Task.Delay(5);
            }
        }
        finally { _extrasBusy = false; }
    }

    private void ShowLed()
    {
        long t = Environment.TickCount64;
        LedOn = Display.LedState switch { 1 => true, 2 => t % 1000 < 500, 3 => t % 250 < 125, _ => false };
    }

    private void SaveDisplay()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG image (*.png)|*.png", FileName = "display.png" };
        if (dlg.ShowDialog() != true) return;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create((BitmapSource)ShownDisplay));
        using var f = System.IO.File.Create(dlg.FileName);
        enc.Save(f);
        Status = $"Saved {dlg.FileName}";
    }
}
