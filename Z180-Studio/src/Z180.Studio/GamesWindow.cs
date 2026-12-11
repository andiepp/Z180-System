using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Z180.Core;

namespace Z180.Studio;

/// <summary>
/// File > Games: the games among the examples as cards - picture, title, controls, description and keys
/// (Z180.Core.Games) - with Play, which opens the game and starts it on the present target. Two sets: the games for
/// the Display card and those for the aZ80 VDP; the set shown first is the one of the display mode.
/// </summary>
public sealed class GamesWindow : Window
{
    private readonly Action<GameInfo> _play;
    private readonly ListBox _list;
    private readonly IReadOnlyList<GameInfo> _games;
    private readonly TextBlock _header = new() { Margin = new Thickness(14, 10, 14, 6), VerticalAlignment = VerticalAlignment.Center };
    private readonly string _target;
    private readonly RadioButton _displayGames = new() { Content = "Display card", Margin = new Thickness(14, 10, 10, 6), VerticalAlignment = VerticalAlignment.Center };
    private readonly RadioButton _vdpGames = new() { Content = "aZ80 VDP", Margin = new Thickness(0, 10, 4, 6), VerticalAlignment = VerticalAlignment.Center };

    public GamesWindow(Window owner, IReadOnlyList<GameInfo> games, string target, Action<GameInfo> play, bool vdp = false)
    {
        _games = games;
        _target = target;
        Owner = owner;
        _play = play;
        Title = "Z180 Studio - Games";
        Icon = owner.Icon;
        Width = 1100;
        Height = 760;
        MinWidth = 560;
        MinHeight = 400;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "AppBackground");
        SetResourceReference(ForegroundProperty, "TextPrimary");

        _header.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        _displayGames.SetResourceReference(ForegroundProperty, "TextPrimary");
        _vdpGames.SetResourceReference(ForegroundProperty, "TextPrimary");
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(_displayGames);
        header.Children.Add(_vdpGames);
        header.Children.Add(_header);
        DockPanel.SetDock(header, Dock.Top);

        _list = new ListBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(8, 0, 8, 8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        var item = new Style(typeof(ListBoxItem));
        item.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        item.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(2)));
        item.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));   // cards of a row equally high
        _list.ItemContainerStyle = item;   // the selection shows as a frame around the card
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is FrameworkElement { Tag: GameInfo g }) { Play(g); e.Handled = true; }
            else if (e.Key == Key.Escape) Close();
        };
        _displayGames.Checked += (_, _) => Show(false);
        _vdpGames.Checked += (_, _) => Show(true);
        if (vdp && games.Any(g => g.Vdp)) _vdpGames.IsChecked = true; else _displayGames.IsChecked = true;

        var dock = new DockPanel();
        dock.Children.Add(header);
        dock.Children.Add(_list);
        Content = dock;
        Loaded += (_, _) => (_list.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
    }

    /// <summary>The games of one set as cards.</summary>
    private void Show(bool vdp)
    {
        _list.Items.Clear();
        foreach (var g in _games.Where(g => g.Vdp == vdp)) _list.Items.Add(Card(g));
        _header.Text = $"{_list.Items.Count} games " + (vdp ? "for the aZ80 VDP (HDMI card with USB keyboard and mouse)" : "for the Display card")
                       + $" - Play opens the game and starts it on: {_target}";
        if (_list.Items.Count > 0)
        {
            _list.SelectedIndex = 0;
            _list.ScrollIntoView(_list.Items[0]);
        }
    }

    private void Play(GameInfo game)
    {
        Close();
        _play(game);
    }

    private FrameworkElement Card(GameInfo g)
    {
        var picture = new Image { Width = 240, Height = 180, Stretch = Stretch.Uniform };
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(g.PictureFile);
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // the file stays free
            bmp.EndInit();
            picture.Source = bmp;
        }
        catch (Exception) { /* no picture: the card without it */ }
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);

        var title = new TextBlock { Text = g.Title, FontSize = 18, FontWeight = FontWeights.SemiBold };
        var controls = new TextBlock { Text = g.Vdp ? g.Controls + " - aZ80 VDP" : g.Controls, Margin = new Thickness(0, 0, 0, 6) };
        controls.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var text = new TextBlock { Text = g.Description, TextWrapping = TextWrapping.Wrap };
        var keys = new TextBlock { Text = g.Keys, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        keys.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        var play = new Button { Content = "Play", Padding = new Thickness(18, 4, 18, 4), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        play.Click += (_, _) => Play(g);

        var words = new StackPanel { Width = 224, Margin = new Thickness(12, 0, 0, 0) };
        words.Children.Add(title);
        words.Children.Add(controls);
        words.Children.Add(text);
        if (g.Keys.Length > 0) words.Children.Add(keys);
        words.Children.Add(play);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Border { Child = picture, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Black });
        ((Border)row.Children[0]).SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        row.Children.Add(words);

        var card = new Border
        {
            Child = row,
            Padding = new Thickness(10),
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            Width = 500,
            Tag = g,
            ToolTip = $"{g.Title}: double-click or Play to start ({System.IO.Path.GetFileName(g.SourceFile)})",
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        card.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { Play(g); e.Handled = true; } };
        return card;
    }

    /// <summary>For the script: the card of a game, in the set shown (a title can be in both sets).</summary>
    public void PlayTitle(string title)
    {
        foreach (var item in _list.Items)
            if (item is FrameworkElement { Tag: GameInfo g } && g.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) { Play(g); return; }
    }
}
