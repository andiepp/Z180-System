using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Z180.Core.Build;

namespace Z180.Studio;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly bool _scripted;

    public MainWindow(string[] args)
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;
        if (_settings.WindowMaximized) WindowState = WindowState.Maximized;

        _vm = new MainViewModel(_settings, Dispatcher);
        DataContext = _vm;
        Terminal.Input += data => _vm.Target.SendConsole(data);
        Terminal.AnsiKeys = () => _vm.VdpMode;
        _vm.ConsoleOutput += Terminal.Write;
        _vm.ShowPane += pane => BottomTabs.SelectedItem = pane switch
        {
            "console" => ConsoleTab,
            "output" => OutputTab,
            "disassembly" => DisassemblyTab,
            _ => BottomTabs.SelectedItem,
        };
        BuildExamplesMenu();
        _vm.SystemChanged += BuildExamplesMenu;
        // files come before the first --option (later plain arguments belong to options)
        var files = args.TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).Where(File.Exists).ToArray();
        _scripted = args.Any(a => a.StartsWith("--", StringComparison.Ordinal));
        if (_scripted) ShowActivated = false;   // a scripted check must not take the keyboard focus
        App.Scripted = _scripted;
        Loaded += async (_, _) =>
        {
            await _vm.StartupAsync(files);
            Terminal.Focus();
            if (args.Any(a => a.StartsWith("--", StringComparison.Ordinal))) await RunScriptAsync(args);
        };
        Closing += (_, e) =>
        {
            if (!_scripted && !_vm.ConfirmClose()) { e.Cancel = true; return; }
            if (!_scripted) _vm.SaveSettings(this);
            _vm.Dispose();
        };
    }

    /// <summary>
    /// Examples of the selected system: aZ80\... for the aZ80, the others for the SC126; examples whose
    /// first line says "(SC126 and aZ80)" for both.
    /// </summary>
    private void BuildExamplesMenu()
    {
        ExamplesMenu.Items.Clear();
        string root = Path.Combine(AppContext.BaseDirectory, "examples");
        if (!Directory.Exists(root)) return;
        bool az80 = _vm.IsAz80;
        static bool Shared(string file)
        {
            try { return File.ReadLines(file).FirstOrDefault()?.Contains("(SC126 and aZ80)", StringComparison.Ordinal) == true; }
            catch (IOException) { return false; }
        }
        foreach (string file in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".c", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".z", StringComparison.OrdinalIgnoreCase))
                     .Where(f => Path.GetRelativePath(root, f).StartsWith("aZ80", StringComparison.OrdinalIgnoreCase) == az80 || Shared(f))
                     .OrderBy(f => f))
        {
            var item = new MenuItem { Header = Path.GetRelativePath(root, file) };
            item.Click += (_, _) => _vm.Open(file);
            ExamplesMenu.Items.Add(item);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F1) { OpenManual(); e.Handled = true; return; }
        if (e.Key == Key.F2) { OpenHelp(); e.Handled = true; return; }
        if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control) { OpenGames(); e.Handled = true; return; }
        if (Terminal.IsKeyboardFocusWithin && GameKey(e, true)) { e.Handled = true; return; }
        // F10 arrives as a system key in WPF
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.F10)
        {
            var command = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? _vm.RunToCursorCommand : _vm.StepOverCommand;
            if (command.CanExecute(null)) command.Execute(null);
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>
    /// Command-line script for checks without mouse or keyboard:
    /// --bp N (breakpoint at line N of the active file), --build, --start, --entry, --continue,
    /// --step N, --over N, --wait MS, --type TEXT (console), --pio A|B HEX, --shot FILE.png, --exit,
    /// --system sc126|az80, --buttons HEX (aZ80 DIO buttons), --click X Y (display),
    /// --pad N (button mode: 1 = A, 2 = B, 3 = both, 0 = none), --width N (window), --games, --gamesshot FILE, --play TITLE,
    /// --vdp on|off (VDP mode), --vdpfw 1.9.9|1.9.10 (VDP firmware), --vdpmouse X Y BUTTONS, --displayshot FILE.png (the display alone).
    /// </summary>
    private async Task RunScriptAsync(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : "";
            switch (a)
            {
                case "--bp": _vm.ActiveDocument?.ToggleBreakpoint(int.Parse(Next(), CultureInfo.InvariantCulture)); break;
                case "--build": await _vm.BuildAsync(); break;
                case "--toolchain": _vm.ToolchainRootOverride = Next(); break;   // folder with zmac and z88dk
                case "--system":   // sc126 | az80
                    {
                        string name = Next();
                        var system = Z180.Core.Machine.SystemProfile.All.FirstOrDefault(x => x.ShortName.Equals(name, StringComparison.OrdinalIgnoreCase));
                        if (system != null) await _vm.SwitchSystemAsync(system);
                        break;
                    }
                case "--buttons":   // aZ80 DIO buttons, hex
                    {
                        byte v = byte.Parse(Next(), NumberStyles.HexNumber);
                        foreach (var b in _vm.Io.Buttons) b.Input = (v & 1 << b.Index) != 0;
                        _vm.SetButtonsCommand.Execute(null);
                        break;
                    }
                case "--port": _vm.BoardPort = Next(); break;   // COM30, COM33 or z180.local
                case "--board": await _vm.ConnectBoardAsync(); break;
                case "--dis": _vm.DisassemblyAddressText = Next(); break;   // disassembly from an address or symbol
                case "--start": _vm.StartCommand.Execute(null); break;
                case "--entry": _vm.StartAtEntryCommand.Execute(null); break;
                case "--continue": _vm.StartCommand.Execute(null); break;
                case "--step":
                    for (int n = int.Parse(Next(), CultureInfo.InvariantCulture); n > 0; n--) { _vm.StepIntoCommand.Execute(null); await Task.Delay(300); }
                    break;
                case "--over":
                    for (int n = int.Parse(Next(), CultureInfo.InvariantCulture); n > 0; n--) { _vm.StepOverCommand.Execute(null); await Task.Delay(300); }
                    break;
                case "--wait": await Task.Delay(int.Parse(Next(), CultureInfo.InvariantCulture)); break;
                case "--type":   // as typed by hand: the boards have no handshake and hold 1 to 4 characters
                    foreach (byte b in System.Text.Encoding.ASCII.GetBytes(Next().Replace("\\r", "\r")))
                    {
                        _vm.Target.SendConsole(new[] { b });
                        await Task.Delay(5);
                    }
                    break;
                case "--click": _vm.DisplayClick(int.Parse(Next(), CultureInfo.InvariantCulture), int.Parse(Next(), CultureInfo.InvariantCulture)); break;
                case "--vdp": _vm.VdpMode = Next() is "on" or "1"; break;   // VDP mode of the display
                case "--vdpfw": _vm.VdpFirmware = Next(); break;   // emulated VDP firmware: 1.9.9 or 1.9.10
                case "--vdpmouse":   // VDP mouse: x y (0..639, 0..239) buttons
                    _vm.Vdp.SetMouse(int.Parse(Next(), CultureInfo.InvariantCulture), int.Parse(Next(), CultureInfo.InvariantCulture), int.Parse(Next(), CultureInfo.InvariantCulture));
                    break;
                case "--displayshot":   // the display's picture alone
                    {
                        await Task.Delay(100);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)_vm.ShownDisplay));
                        using var fs = File.Create(Next());
                        enc.Save(fs);
                        break;
                    }
                case "--width": WindowState = WindowState.Normal; Width = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--games": OpenGames(); break;
                case "--cardfiles": await WriteCardFilesAsync(Next()); break;   // every VDP game as a .hex file for the card
                case "--cardfile": { string f = Next(); await _vm.WriteCardFileAsync(_ => f); break; }   // the open program as a card file
                case "--play": OpenGames(); _gamesWindow?.PlayTitle(Next()); break;   // a game by its title
                case "--gamesshot":
                    await Task.Delay(600);
                    if (_gamesWindow != null) SaveScreenshot(_gamesWindow, Next());
                    break;
                case "--pad": _vm.ScriptButtons = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--pio":
                    {
                        var port = Next() == "A" ? _vm.Io.PioA : _vm.Io.PioB;
                        byte v = byte.Parse(Next(), NumberStyles.HexNumber);
                        foreach (var b in port.Bits) b.Input = (v & 1 << b.Index) != 0;
                        _vm.SetPioInputCommand.Execute(port);
                        break;
                    }
                case "--tab":
                    BottomTabs.SelectedIndex = int.Parse(Next(), CultureInfo.InvariantCulture);
                    break;
                case "--shot":
                    await Task.Delay(400);
                    SaveScreenshot(this, Next());
                    break;
                case "--help":
                    {
                        string topic = Next();
                        if (_helpWindow is null || !_helpWindow.IsLoaded)
                        {
                            _helpWindow = new HelpWindow(this, _ => _vm.ActiveDocument != null, InsertFromHelp) { ShowActivated = false };
                            _helpWindow.Closed += (_, _) => _helpWindow = null;
                            _helpWindow.Show();
                        }
                        _helpWindow.ShowTopic(topic);
                        break;
                    }
                case "--helpshot":
                    await Task.Delay(400);
                    if (_helpWindow != null) SaveScreenshot(_helpWindow, Next());
                    break;
                case "--exit":
                    Close();
                    return;
            }
        }
    }

    private static void SaveScreenshot(Window window, string path)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(window);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)window.FindResource("AppBackground"), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }
        bmp.Render(visual);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // ---- help (F2) and manual (F1) -----------------------------------------------------------

    private HelpWindow? _helpWindow;

    private void Help_Click(object sender, RoutedEventArgs e) => OpenHelp();

    private void Games_Click(object sender, RoutedEventArgs e) => OpenGames();

    private GamesWindow? _gamesWindow;

    /// <summary>File > VDP games for the card: every VDP game as a .hex file for the card's file manager.</summary>
    private async void CardFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for the VDP game files (for example a USB stick)" };
        if (dlg.ShowDialog(this) == true) await WriteCardFilesAsync(dlg.FolderName);
    }

    /// <summary>Build > Card file for this program: the open program for the aZ80 as a .hex file for the card.</summary>
    private async void CardFile_Click(object sender, RoutedEventArgs e) =>
        await _vm.WriteCardFileAsync(name =>
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Card file for the aZ80 VDP (for example on a USB stick)",
                FileName = name,
                DefaultExt = ".hex",
                Filter = "Card file (*.hex)|*.hex",
            };
            return dlg.ShowDialog(this) == true ? dlg.FileName : null;
        });

    private Task<int> WriteCardFilesAsync(string folder) =>
        _vm.WriteCardFilesAsync(folder, [.. Z180.Core.Games.Find(Path.Combine(AppContext.BaseDirectory, "examples")).Where(g => g.Vdp)]);

    /// <summary>File > Games: the games among the examples; Play opens one and starts it.</summary>
    public void OpenGames()
    {
        if (_gamesWindow is { IsLoaded: true }) { _gamesWindow.Activate(); return; }
        var games = Z180.Core.Games.Find(Path.Combine(AppContext.BaseDirectory, "examples"));
        string target = _vm.UseBoard ? $"{_vm.SelectedSystem.ShortName} board on {_vm.BoardPort}" : $"{_vm.SelectedSystem.ShortName} simulator";
        _gamesWindow = new GamesWindow(this, games, target, PlayGame, _vm.VdpMode) { ShowActivated = !_scripted };
        _gamesWindow.Closed += (_, _) => _gamesWindow = null;
        _gamesWindow.Show();
    }

    private async void PlayGame(Z180.Core.GameInfo game)
    {
        _vm.VdpMode = game.Vdp;           // a VDP game draws with escape sequences, the others with graphics frames
        _vm.Open(game.SourceFile);
        // just after the start of Z180 Studio or a connect the target may still be busy: wait up to 15 s
        for (int i = 0; i < 150 && !_vm.StartWithoutDebuggingCommand.CanExecute(null); i++) await Task.Delay(100);
        // always a fresh start (Run would only continue a stopped target), without breakpoints: it is played, not debugged
        if (_vm.StartWithoutDebuggingCommand.CanExecute(null)) _vm.StartWithoutDebuggingCommand.Execute(null);
        else _vm.Status = $"{game.Title} is open; the target is busy - start it with Run (F5)";
    }

    private void Manual_Click(object sender, RoutedEventArgs e) => OpenManual();

    /// <summary>The word at the cursor in the editor (a mnemonic, function, register, ...).</summary>
    private string? WordAtCaret()
    {
        var editor = _vm.ActiveDocument?.Editor;
        if (editor == null) return null;
        var doc = editor.Document;
        int offset = editor.CaretOffset;
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'';
        int start = offset, end = offset;
        while (start > 0 && Part(doc.GetCharAt(start - 1))) start--;
        while (end < doc.TextLength && Part(doc.GetCharAt(end))) end++;
        return end > start ? doc.GetText(start, end - start) : null;
    }

    /// <summary>Opens the help on the word at the cursor (or keeps the current topic).</summary>
    public void OpenHelp()
    {
        string? topic = WordAtCaret();
        if (_helpWindow is null || !_helpWindow.IsLoaded)
        {
            _helpWindow = new HelpWindow(this, _ => _vm.ActiveDocument != null, InsertFromHelp);
            _helpWindow.Closed += (_, _) => _helpWindow = null;
            _helpWindow.Show();
        }
        if (!string.IsNullOrWhiteSpace(topic) && HelpWindow.Help.Find(topic) is not null) _helpWindow.ShowTopic(topic);
        else _helpWindow.Activate();
    }

    private void InsertFromHelp(Z180.Core.HelpEntry entry)
    {
        var editor = _vm.ActiveDocument?.Editor;
        if (editor == null) return;
        string word = WordAtCaret() ?? "";
        if (word.Equals(entry.Name, StringComparison.OrdinalIgnoreCase)) return;
        editor.Document.Insert(editor.CaretOffset, entry.Name);
        editor.Focus();
    }

    /// <summary>Writes the embedded manual to the manual folder (next to the settings if none is set) and opens it.</summary>
    public void OpenManual()
    {
        try
        {
            using Stream manual = typeof(MainWindow).Assembly.GetManifestResourceStream("Z180.Studio.Manual.pdf")
                ?? throw new FileNotFoundException("This build contains no manual.");
            var content = new byte[manual.Length];
            manual.ReadExactly(content);
            var folder = _settings.ManualFolder;
            try { Directory.CreateDirectory(folder); }   // empty or on a missing drive: next to the settings
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Z180 Studio");
                Directory.CreateDirectory(folder);
            }
            var path = Path.Combine(folder, "Z180 Studio Manual.pdf");
            // a manual already open in a viewer is locked: write a numbered copy then
            for (int n = 2; File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(content); n++)
            {
                try { File.WriteAllBytes(path, content); }
                catch (IOException) when (n < 10) { path = Path.Combine(folder, $"Z180 Studio Manual ({n}).pdf"); }
            }
            if (!File.Exists(path)) File.WriteAllBytes(path, content);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, $"The manual could not be opened: {ex.Message}", "Z180 Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var asm = typeof(MainWindow).Assembly;
        MessageBox.Show(this,
            $"Z180 Studio {asm.GetName().Version?.ToString(3)}\n\n" +
            "Editor, assembler (zmac), C compiler (z88dk/SDCC), simulator and debugger for the\n" +
            "SC126 (Z180, SCM 1.3.1; USB or WiFi) and the aZ80 (Z80, SCM 1.0.0; USB) - simulators and real boards.\n\n" +
            "Dr. Andreas Eppinger",
            "About Z180 Studio", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Ports_DropDownOpened(object? sender, EventArgs e) => _vm.RefreshPorts();

    private void EnlargeDisplay_Click(object sender, RoutedEventArgs e)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        image.SetBinding(Image.SourceProperty, new Binding(nameof(MainViewModel.ShownDisplay)) { Source = _vm });
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        image.MouseDown += Display_MouseDown;
        image.MouseUp += Display_MouseUp;
        image.LostMouseCapture += Display_LostCapture;
        image.MouseWheel += Display_MouseWheel;
        image.MouseMove += Display_MouseMove;
        image.SetBinding(CursorProperty, new Binding(nameof(MainViewModel.DisplayCursor)) { Source = _vm });
        var w = new Window
        {
            Title = "Z180 Studio - Display",
            Content = new Border { Background = Brushes.Black, Child = image },
            Width = 2 * 320 + 16,
            Height = 2 * 240 + 39,
            Owner = this,
            ShowInTaskbar = false,
            ThemeMode = ThemeMode.Dark,
        };
        w.PreviewKeyDown += (_, e) => e.Handled = VdpKey(e) || GameKey(e, true);
        w.PreviewTextInput += (_, e) => e.Handled = VdpText(e);
        w.PreviewKeyUp += (_, e) => e.Handled = GameKey(e, false);
        w.Deactivated += (_, _) => _vm.KeyButtons = 0;
        w.Show();
    }

    private void Display_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Image { ActualWidth: > 0, ActualHeight: > 0 } image) return;
        if (_vm.VdpMode)
        {
            // the card's USB mouse; the click also gives the card's keyboard the focus
            if (Window.GetWindow(image) == this) DisplayFrame.Focus();
            image.CaptureMouse();
            VdpMouse(image, e);
            e.Handled = true;
            return;
        }
        if (_vm.ButtonMode)
        {
            _vm.MouseButtons |= ButtonBit(e);
            image.CaptureMouse();
            if (Window.GetWindow(image) == this) Terminal.Focus();     // for the keys
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        Point p = e.GetPosition(image);
        _vm.DisplayClick((int)(p.X * 320 / image.ActualWidth), (int)(p.Y * 240 / image.ActualHeight));
        e.Handled = true;
    }

    /// <summary>The mouse wheel turns the dial (MOUSE bit 8): one notch = one step, right = up.</summary>
    private void Display_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_vm.DialMode) return;
        _vm.DialStep(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private static int ButtonBit(MouseButtonEventArgs e) => e.ChangedButton switch { MouseButton.Left => 1, MouseButton.Right => 2, _ => 0 };

    private void Display_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm.VdpMode && sender is Image vdpImage)
        {
            VdpMouse(vdpImage, e);
            if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
                vdpImage.ReleaseMouseCapture();
            return;
        }
        _vm.MouseButtons &= ~ButtonBit(e);
        if (_vm.MouseButtons == 0 && sender is Image { IsMouseCaptured: true } image) image.ReleaseMouseCapture();
    }

    private void Display_LostCapture(object sender, MouseEventArgs e) => _vm.MouseButtons = 0;

    private void Display_MouseMove(object sender, MouseEventArgs e)
    {
        if (_vm.VdpMode && sender is Image image) VdpMouse(image, e);
    }

    /// <summary>The mouse over the picture is the VDP's USB mouse: position and HID buttons (1 left, 2 right, 4 middle).</summary>
    private void VdpMouse(Image image, MouseEventArgs e)
    {
        if (image.ActualWidth <= 0 || image.ActualHeight <= 0) return;
        Point p = e.GetPosition(image);
        int buttons = (e.LeftButton == MouseButtonState.Pressed ? 1 : 0) | (e.RightButton == MouseButtonState.Pressed ? 2 : 0)
                      | (e.MiddleButton == MouseButtonState.Pressed ? 4 : 0);
        _vm.VdpMouse(p.X / image.ActualWidth, p.Y / image.ActualHeight, buttons);
    }

    /// <summary>VDP mode: a key on the picture is a key on the card's USB keyboard. The card sends a key once,
    /// without repeat: a repeat is swallowed here (handled, so no text input follows either).</summary>
    private bool VdpKey(KeyEventArgs e)
    {
        if (!_vm.VdpMode) return false;
        if (e.IsRepeat) return true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TerminalBox.VdpKeyBytes(key, Keyboard.Modifiers) is not { } bytes) return false;
        _vm.VdpKey(bytes);
        return true;
    }

    private bool VdpText(TextCompositionEventArgs e)
    {
        if (!_vm.VdpMode || e.Text.Length == 0 || e.Text == "\r") return false;
        _vm.VdpKey(System.Text.Encoding.Latin1.GetBytes(e.Text));
        return true;
    }

    private void DisplayFrame_KeyDown(object sender, KeyEventArgs e)
    {
        if (VdpKey(e)) e.Handled = true;
    }

    private void DisplayFrame_TextInput(object sender, TextCompositionEventArgs e)
    {
        if (VdpText(e)) e.Handled = true;
    }

    /// <summary>Button mode: Left = A, Right = B, Space or Up = both, held as long as the key.</summary>
    private bool GameKey(KeyEventArgs e, bool down)
    {
        int bit = e.Key switch { Key.Left => 1, Key.Right => 2, Key.Space or Key.Up => 3, _ => 0 };
        if (bit == 0) return false;
        if (!down)
        {
            bool held = _vm.KeyButtons != 0;
            // the keys still held: after Space the arrows count again
            _vm.KeyButtons = (Keyboard.IsKeyDown(Key.Left) ? 1 : 0) | (Keyboard.IsKeyDown(Key.Right) ? 2 : 0)
                             | (Keyboard.IsKeyDown(Key.Space) || Keyboard.IsKeyDown(Key.Up) ? 3 : 0);
            return held;
        }
        if (!_vm.ButtonMode) return false;
        _vm.KeyButtons |= bit;
        return true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (GameKey(e, false) && Terminal.IsKeyboardFocusWithin) e.Handled = true;
        base.OnPreviewKeyUp(e);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        _vm.KeyButtons = 0;
        base.OnDeactivated(e);
    }

    private void OutputBox_TextChanged(object sender, TextChangedEventArgs e) => OutputBox.ScrollToEnd();

    private void Problems_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox { SelectedItem: BuildMessage m }) _vm.GoTo(m);
    }
}

public sealed class BoolToBrushConverter : IValueConverter
{
    public Brush On { get; set; } = Brushes.White;
    public Brush Off { get; set; } = Brushes.Gray;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? On : Off;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool on = value switch
        {
            bool b => b,
            int i => i != 0,
            _ => value != null,
        };
        return on ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
