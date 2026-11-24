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
        _vm.ConsoleOutput += Terminal.Write;
        _vm.ShowPane += pane => BottomTabs.SelectedItem = pane switch
        {
            "console" => ConsoleTab,
            "output" => OutputTab,
            "disassembly" => DisassemblyTab,
            _ => BottomTabs.SelectedItem,
        };
        BuildExamplesMenu();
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

    private void BuildExamplesMenu()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "examples");
        if (!Directory.Exists(root)) return;
        foreach (string file in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".c", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".z", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f))
        {
            var item = new MenuItem { Header = Path.GetRelativePath(root, file) };
            item.Click += (_, _) => _vm.Open(file);
            ExamplesMenu.Items.Add(item);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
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
    /// --step N, --over N, --wait MS, --type TEXT (console), --pio A|B HEX, --shot FILE.png, --exit.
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
                case "--port": _vm.BoardPort = Next(); break;   // COM30 or z180.local
                case "--board": await _vm.ConnectBoardAsync(); break;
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
                case "--type": _vm.Target.SendConsole(System.Text.Encoding.ASCII.GetBytes(Next().Replace("\\r", "\r"))); break;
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
                    SaveScreenshot(Next());
                    break;
                case "--exit":
                    Close();
                    return;
            }
        }
    }

    private void SaveScreenshot(string path)
    {
        UpdateLayout();
        var content = (FrameworkElement)Content;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle((Brush)FindResource("AppBackground"), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }
        bmp.Render(visual);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Ports_DropDownOpened(object? sender, EventArgs e) => _vm.RefreshPorts();

    private void EnlargeDisplay_Click(object sender, RoutedEventArgs e)
    {
        var image = new Image { Source = _vm.DisplayBitmap, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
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
        w.Show();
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
