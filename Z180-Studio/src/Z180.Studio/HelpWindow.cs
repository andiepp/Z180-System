using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Z180.Core;

namespace Z180.Studio;

/// <summary>
/// Help on every instruction, register, port, SCM command and API function, library function and key, from the
/// manual's reference chapter (tools/make_help.py): a search over names, codes and descriptions,
/// an area filter, and the selected entry with its code, description, section, related entries and
/// examples. Modelled on the help window of ZYNQ-DualCore-FORTH32. The window stays open beside the
/// main window and keeps its place in %AppData%\Z180 Studio\help-window.txt.
/// </summary>
public sealed class HelpWindow : Window
{
    private static HelpIndex? _help;

    private readonly TextBox _search;
    private readonly ComboBox _area;
    private readonly ListBox _list;
    private readonly StackPanel _detail;
    private readonly TextBlock _count;
    private readonly Button _insertButton;
    private readonly Func<HelpEntry, bool> _canInsert;
    private readonly Action<HelpEntry> _insert;
    private HelpEntry? _shown;

    private static string PlaceFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Z180 Studio", "help-window.txt");

    public static HelpIndex Help
    {
        get
        {
            if (_help is null)
            {
                using Stream? s = typeof(HelpWindow).Assembly.GetManifestResourceStream("Z180.Studio.Help.json");
                _help = s is null ? new HelpIndex([]) : HelpIndex.Parse(new StreamReader(s).ReadToEnd());
            }
            return _help;
        }
    }

    private sealed record Item(HelpEntry Entry)
    {
        public override string ToString() => Entry.Code.Length > 0 ? $"{Entry.Name,-14} {Entry.Code}" : Entry.Name;
    }

    public HelpWindow(Window owner, Func<HelpEntry, bool> canInsert, Action<HelpEntry> insert)
    {
        Owner = owner;
        _canInsert = canInsert;
        _insert = insert;
        Title = "Z180 Studio Help";
        Icon = owner.Icon;
        Width = 820;
        Height = 580;
        MinWidth = 520;
        MinHeight = 320;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "AppBackground");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        RestorePlace();

        _search = new TextBox { Margin = new Thickness(0, 0, 8, 0), ToolTip = "Names, codes and descriptions; several terms must all appear" };
        _search.SetResourceReference(FontFamilyProperty, "Mono");
        _search.TextChanged += (_, _) => Refresh();
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list!.Items.Count > 0) { _list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1); e.Handled = true; }
            else if (e.Key == Key.Up && _list!.Items.Count > 0) { _list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0); e.Handled = true; }
            else if (e.Key == Key.Enter) { InsertShown(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };

        _area = new ComboBox { Width = 250, ItemsSource = Help.Areas, SelectedIndex = 0, ToolTip = "Only the entries of one section of the reference" };
        _area.SelectionChanged += (_, _) => Refresh();

        var onTop = new CheckBox { Content = "Keep on top", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Stay above other programs too" };
        onTop.Click += (_, _) => Topmost = onTop.IsChecked == true;

        var find = new TextBlock { Text = "Find", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        find.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        var top = new DockPanel { Margin = new Thickness(10, 10, 10, 6) };
        DockPanel.SetDock(find, Dock.Left);
        DockPanel.SetDock(onTop, Dock.Right);
        DockPanel.SetDock(_area, Dock.Right);
        top.Children.Add(find);
        top.Children.Add(onTop);
        top.Children.Add(_area);
        top.Children.Add(_search);

        _list = new ListBox { Margin = new Thickness(10, 0, 4, 0) };
        _list.SetResourceReference(FontFamilyProperty, "Mono");
        _list.SetResourceReference(BackgroundProperty, "PanelBackground");
        _list.SelectionChanged += (_, _) => Show((_list.SelectedItem as Item)?.Entry);
        _list.MouseDoubleClick += (_, _) => InsertShown();

        _detail = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        var scroll = new ScrollViewer { Content = _detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(4, 0, 10, 0) };
        scroll.SetResourceReference(BackgroundProperty, "CardBackground");

        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 180 });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 240 });
        Grid.SetColumn(scroll, 1);
        middle.Children.Add(_list);
        middle.Children.Add(scroll);

        _count = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        Button Make(string caption, string tip, Action click)
        {
            var b = new Button { Content = caption, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0), MinWidth = 86, Padding = new Thickness(10, 4, 10, 4) };
            b.Click += (_, _) => click();
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _insertButton = Make("Insert", "Insert the name at the cursor in the editor (Enter, double-click)", InsertShown);
        buttons.Children.Add(_insertButton);
        buttons.Children.Add(Make("Copy", "Copy the entry to the clipboard", () => { if (_shown is not null) Clipboard.SetText(AsText(_shown)); }));
        buttons.Children.Add(Make("Manual", "Open the manual (F1)", () => (Owner as MainWindow)?.OpenManual()));
        buttons.Children.Add(Make("Close", "Close the help (F2 opens it again)", Close));
        var bottom = new DockPanel { Margin = new Thickness(10, 8, 10, 10) };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(_count);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(middle);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.F1) { (Owner as MainWindow)?.OpenManual(); e.Handled = true; } };
        Closing += (_, _) => SavePlace();
        Loaded += (_, _) => _search.Focus();
        Refresh();
    }

    /// <summary>Show the entry of a name (or of the first word of an instruction), else search for it.</summary>
    public void ShowTopic(string? text)
    {
        text = (text ?? "").Trim();
        var exact = Help.Find(text);
        _area.SelectedIndex = 0;
        _search.Text = exact?.Name ?? text;
        _search.CaretIndex = _search.Text.Length;
        if (exact is not null)
        {
            foreach (var o in _list.Items)
            {
                if (o is Item i && i.Entry == exact) { _list.SelectedItem = o; _list.ScrollIntoView(o); break; }
            }
        }
        Activate();
        _search.Focus();
    }

    private void InsertShown()
    {
        if (_shown is not null && _canInsert(_shown)) _insert(_shown);
    }

    private void Refresh()
    {
        string a = _area.SelectedItem as string ?? HelpIndex.AllAreas;
        var hits = Help.Search(_search.Text, a);
        _list.ItemsSource = hits.Select(h => new Item(h)).ToList();
        _count.Text = _search.Text.Trim().Length == 0 && a == HelpIndex.AllAreas
            ? $"{Help.Entries.Count} entries"
            : $"{hits.Count} of {Help.Entries.Count} entries";
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        else Show(null);
    }

    private void Show(HelpEntry? e)
    {
        _shown = e;
        _detail.Children.Clear();
        _insertButton.IsEnabled = e is not null && _canInsert(e);
        if (e is null)
        {
            _detail.Children.Add(Text("Nothing matches. Try fewer or other terms, or open the manual (F1).", "TextDim"));
            return;
        }

        _detail.Children.Add(Text(e.Name, "Accent", 22, bold: true, code: true));
        if (e.Code.Length > 0) _detail.Children.Add(Text(e.Code, "TextPrimary", 15, code: true));
        _detail.Children.Add(Text("Manual " + e.Section, "TextDim", 12));
        var body = Text(e.Text, "TextPrimary", 14);
        body.Margin = new Thickness(0, 10, 0, 8);
        _detail.Children.Add(body);

        if (e.Related.Count > 0)
        {
            _detail.Children.Add(Text("Related", "TextDim", 12, bold: true));
            var wrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 10) };
            foreach (var r in e.Related)
            {
                var link = new Hyperlink(new Run(r));
                link.SetResourceReference(TextElement.ForegroundProperty, "Accent");
                link.Click += (_, _) => ShowTopic(r);
                var t = new TextBlock(link) { Margin = new Thickness(0, 0, 14, 3) };
                t.SetResourceReference(TextBlock.FontFamilyProperty, "Mono");
                wrap.Children.Add(t);
            }
            _detail.Children.Add(wrap);
        }

        if (e.Examples.Count > 0)
        {
            _detail.Children.Add(Text("Examples from the manual", "TextDim", 12, bold: true));
            var ex = Text(string.Join("\n", e.Examples), "TextPrimary", 12.5, code: true);
            ex.TextWrapping = TextWrapping.NoWrap;
            var box = new Border { Child = ex, Padding = new Thickness(8), Margin = new Thickness(0, 4, 0, 4), CornerRadius = new CornerRadius(6) };
            box.SetResourceReference(Border.BackgroundProperty, "PanelBackground");
            _detail.Children.Add(new ScrollViewer { Content = box, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
    }

    private static TextBlock Text(string text, string brush, double size = 14, bool bold = false, bool code = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (code) t.SetResourceReference(TextBlock.FontFamilyProperty, "Mono");
        return t;
    }

    private static string AsText(HelpEntry e) =>
        $"{e.Name}  {e.Code}\n{e.Text}\n(Manual {e.Section})" + (e.Examples.Count > 0 ? "\n\n" + string.Join("\n", e.Examples) : "");

    private void RestorePlace()
    {
        try
        {
            var n = File.ReadAllText(PlaceFile).Split(' ').Select(double.Parse).ToArray();
            if (n.Length == 4 && n[2] >= MinWidth && n[3] >= MinHeight &&
                n[0] > SystemParameters.VirtualScreenLeft - 50 && n[0] < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
                n[1] > SystemParameters.VirtualScreenTop - 50 && n[1] < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                (Left, Top, Width, Height) = (n[0], n[1], n[2], n[3]);
                return;
            }
        }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { }
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    private void SavePlace()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlaceFile)!);
            File.WriteAllText(PlaceFile, string.Join(' ', new[] { Left, Top, Width, Height }.Select(x => ((int)x).ToString())));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
