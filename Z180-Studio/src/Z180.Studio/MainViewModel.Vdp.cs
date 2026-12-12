using System.Diagnostics;
using System.IO;
using Z180.Core.Build;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Z180.Core.Graphics;

namespace Z180.Studio;

/// <summary>
/// VDP mode of the Display card: the console is shown the way the aZ80 VDP (HDMI card, Raspberry Pi Pico 2)
/// shows it - ANSI text over a palette graphics layer, sprites, tones, mouse. Instead of graphics frames (08h)
/// the console stream goes to <see cref="VdpTerminal"/>; keys and the mouse on the display are the card's USB
/// keyboard and mouse.
/// </summary>
public sealed partial class MainViewModel
{
    private bool _vdpMode;
    private readonly Stopwatch _vdpClock = Stopwatch.StartNew();
    private long _vdpFrames;
    private readonly int[] _vdpPixels = new int[VdpTerminal.ScreenWidth * VdpTerminal.ScreenHeight * 2];
    private string _vdpInfo = "";

    public VdpTerminal Vdp { get; } = new();

    /// <summary>640 x 480: the card's 640 x 240 picture with every line twice (4:3, as on the monitor).</summary>
    public WriteableBitmap VdpBitmap { get; } =
        new(VdpTerminal.ScreenWidth, VdpTerminal.ScreenHeight * 2, 96, 96, PixelFormats.Bgra32, null);

    /// <summary>The console goes to the VDP emulation instead of the graphics-frame display.</summary>
    public bool VdpMode
    {
        get => _vdpMode;
        set
        {
            if (!Set(ref _vdpMode, value)) return;
            _settings.VdpMode = value;
            lock (_decoderLock)
            {
                _consoleDecoder.Flush();
                _lastConsoleData = DateTime.MinValue;
            }
            foreach (string name in new[] { nameof(ShownDisplay), nameof(DisplayTitle), nameof(DisplayToolTip), nameof(DisplayAspect) })
                OnPropertyChanged(name);
            if (value) RenderVdp(force: true);
            else
            {
                _shownVersion = -1;
                RefreshDisplay();
            }
        }
    }

    public ImageSource ShownDisplay => VdpMode ? VdpBitmap : DisplayBitmap;

    public string DisplayTitle => VdpMode ? "aZ80 VDP  640 x 240" : "Display 320 x 240";

    private RelayCommand? _nextVdpFirmware;

    /// <summary>The firmware button: 1.9.9 and 1.9.10 in turn.</summary>
    public RelayCommand NextVdpFirmwareCommand => _nextVdpFirmware ??= new RelayCommand(() =>
        VdpFirmware = VdpTerminal.VersionText(Vdp.Firmware == Z180.Core.Graphics.VdpFirmware.V1_9_9
            ? Z180.Core.Graphics.VdpFirmware.V1_9_10 : Z180.Core.Graphics.VdpFirmware.V1_9_9));

    /// <summary>Emulated firmware, "1.9.9" or "1.9.10"; changes how escape sequences behave from the next byte on.</summary>
    public string VdpFirmware
    {
        get => VdpTerminal.VersionText(Vdp.Firmware);
        set
        {
            var firmware = VdpTerminal.ParseVersion(value);
            if (firmware == Vdp.Firmware) return;
            Vdp.Firmware = firmware;
            _settings.VdpFirmware = VdpTerminal.VersionText(firmware);
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayToolTip));
        }
    }

    /// <summary>Height / width of the picture (the card shows 4:3).</summary>
    public double DisplayAspect => 0.75;

    public string DisplayToolTip => VdpMode
        ? $"Emulated {Vdp.FirmwareName} on the console: ANSI escape sequences, graphics (ESC[..g), sprites (ESC[8x..m), tones (ESC[..N). " +
          "Click the picture to type on the card's keyboard; the mouse over it is the card's mouse (ESC[9n)."
        : "Graphics frames (08h LEN CMD ...) from the console and the simulator's serial B; hand cursor: the program waits for a click or uses the mouse buttons and the keys Left, Right, Space; mouse wheel: the dial when the program uses it";

    private void InitVdp()
    {
        _vdpMode = _settings.VdpMode;
        Vdp.Firmware = VdpTerminal.ParseVersion(_settings.VdpFirmware);
        // answers (cursor and mouse position, status) go back at once, as the card sends them at 57600 baud
        Vdp.Reply += bytes => _ui.BeginInvoke(() => Target.SendConsole(bytes));
        Vdp.Tone += (hz, ms) => _ui.BeginInvoke(() => { if (SoundOn) _tone.PlayHz(hz, ms); });
    }

    /// <summary>
    /// The card's main loop at 60 frames per second (sprites move per frame, colours 248..255 cycle), drawn when
    /// the display timer ticks.
    /// </summary>
    private void RenderVdp(bool force = false)
    {
        if (!VdpMode) return;
        long due = (long)(_vdpClock.Elapsed.TotalSeconds * VdpTerminal.FramesPerSecond);
        if (due - _vdpFrames > 30) _vdpFrames = due - 30;   // after a pause: no catching up for long
        bool stepped = due > _vdpFrames;
        while (_vdpFrames < due)
        {
            Vdp.Step();
            _vdpFrames++;
        }
        if (!stepped && !force) return;
        Vdp.Render(_vdpPixels, _vdpClock.ElapsedMilliseconds);
        VdpBitmap.WritePixels(new Int32Rect(0, 0, VdpTerminal.ScreenWidth, VdpTerminal.ScreenHeight * 2), _vdpPixels, VdpTerminal.ScreenWidth * 4, 0);
        string info = Vdp.SequencesExecuted == 0 ? $"{Vdp.Columns} x {Vdp.Rows}" : $"{Vdp.Columns} x {Vdp.Rows}, last {Vdp.LastSequence}";
        if (info != _vdpInfo)
        {
            _vdpInfo = info;
            DisplayInfo = info;
        }
    }

    /// <summary>The mouse over the picture: x, y as fractions of its size; buttons as HID bits (1 left, 2 right, 4 middle).</summary>
    public void VdpMouse(double fx, double fy, int buttons) =>
        Vdp.SetMouse((int)(fx * VdpTerminal.ScreenWidth), (int)(fy * VdpTerminal.ScreenHeight), buttons);

    /// <summary>A key on the card's USB keyboard: the bytes go to the computer's console.</summary>
    public void VdpKey(byte[] bytes)
    {
        if (bytes.Length > 0) Target.SendConsole(bytes);
    }

    public void ResetVdp()
    {
        Vdp.Reset();
        RenderVdp(force: true);
    }
    /// <summary>
    /// File > VDP games for the card: builds every VDP game for the aZ80 and writes it as a .hex file for the card's
    /// file manager (firmware 1.9.10) into a folder, e.g. a USB stick. Returns the number of files written.
    /// </summary>
    /// <summary>Builds a program for the aZ80 (in a folder of its own, the program's build folder stays as it is) and
    /// writes it as a card file; false and the messages in the output if the build fails.</summary>
    private async Task<bool> BuildCardFileAsync(string source, string file)
    {
        var settings = new ToolchainSettings(ToolchainRootOverride ?? _settings.ToolchainRoot);
        var result = await new Builder(settings).BuildAsync(new BuildProject(source)
        {
            System = Z180.Core.Machine.SystemKind.Az80,
            OutputDirectory = Path.Combine(Path.GetTempPath(), "Z180Studio-card-files", Path.GetFileNameWithoutExtension(source)),
        });
        if (!result.Success)
        {
            foreach (var m in result.Messages) Messages.Add(m);
            WriteLog($"Build of {Path.GetFileName(source)} for the aZ80 failed:\n{result.Log}");
            ShowPane?.Invoke("output");
            return false;
        }
        File.WriteAllText(file, Z180.Core.CardFiles.Text(result.Image, result.EntryPoint), System.Text.Encoding.ASCII);
        WriteLog($"{Path.GetFileName(source)}: {file} ({result.Size} bytes at {result.EntryPoint:X4}h)");
        return true;
    }

    /// <summary>Build > Card file for this program: the open program, built for the aZ80, as a .hex file for the
    /// card's file manager. Returns the file, or null.</summary>
    public async Task<string?> WriteCardFileAsync(Func<string, string?> chooseFile)
    {
        string? main = ProgramFile();
        if (main == null) { Status = "Open a program first"; return null; }
        foreach (var d in Documents.Where(d => d.IsDirty)) d.Save();
        string? file = chooseFile(Z180.Core.CardFiles.FileName(main));
        if (file == null) return null;
        Busy = true;
        Messages.Clear();
        using var progress = BeginProgress($"Building {Path.GetFileName(main)} for the card");
        try
        {
            bool ok = await BuildCardFileAsync(main, file);
            Status = ok ? $"Card file written: {file}" : $"Build of {Path.GetFileName(main)} for the aZ80 failed";
            return ok ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Writing the card file failed: {ex.Message}";
            return null;
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task<int> WriteCardFilesAsync(string folder, IReadOnlyList<Z180.Core.GameInfo> games)
    {
        Busy = true;
        using var progress = BeginProgress("Building the VDP games");
        Messages.Clear();
        int written = 0;
        try
        {
            Directory.CreateDirectory(folder);
            for (int i = 0; i < games.Count; i++)
            {
                var game = games[i];
                SetProgress($"Building {game.Title}", (double)i / games.Count);
                Status = $"Building {game.Title}...";
                string file = Path.Combine(folder, Z180.Core.CardFiles.FileName(game.SourceFile));
                if (await BuildCardFileAsync(game.SourceFile, file)) written++;
            }
            Status = written == games.Count
                ? $"{written} VDP games written to {folder}"
                : $"{written} of {games.Count} VDP games written to {folder}; see the output for the others";
            return written;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Writing the card files failed: {ex.Message}";
            WriteLog(Status);
            return written;
        }
        finally
        {
            Busy = false;
        }
    }
}
