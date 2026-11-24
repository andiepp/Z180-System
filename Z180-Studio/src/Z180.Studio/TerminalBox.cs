using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Z180.Studio;

/// <summary>
/// A simple serial terminal: shows what the target sends (LF = new line, CR ignored, BS deletes) and
/// turns key presses into bytes (Enter = CR, Backspace = 08h, Esc = 1Bh, Ctrl+V pastes with CR line ends).
/// </summary>
public sealed class TerminalBox : TextBox
{
    private const int MaxText = 200_000;

    public TerminalBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = true;
        AcceptsReturn = true;
        TextWrapping = TextWrapping.Wrap;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x12, 0x16));
        Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xF0, 0xC0));
        BorderThickness = new Thickness(0);
        Padding = new Thickness(8, 6, 8, 6);
    }

    /// <summary>Bytes typed by the user.</summary>
    public event Action<byte[]>? Input;

    public void Write(byte[] data)
    {
        if (!data.Any(b => b is 0x08 or 0x0C))
        {
            // fast path: append only
            var add = new StringBuilder(data.Length);
            foreach (byte b in data)
            {
                if (b == 0x0A) add.Append('\n');
                else if (b >= 0x20 && b < 0x7F || b >= 0xA0) add.Append((char)b);
            }
            AppendText(add.ToString());
            if (Text.Length > MaxText) Text = Text[^(MaxText / 2)..];
            CaretIndex = Text.Length;
            ScrollToEnd();
            return;
        }
        var sb = new StringBuilder(Text);
        foreach (byte b in data)
        {
            switch (b)
            {
                case 0x0A: sb.Append('\n'); break;
                case 0x0D: break;
                case 0x08:
                    if (sb.Length > 0 && sb[^1] != '\n') sb.Length--;
                    break;
                case 0x0C: sb.Clear(); break;   // form feed: clear screen
                default:
                    if (b >= 0x20 && b < 0x7F) sb.Append((char)b);
                    else if (b >= 0xA0) sb.Append((char)b);
                    break;
            }
        }
        if (sb.Length > MaxText) sb.Remove(0, sb.Length - MaxText / 2);
        Text = sb.ToString();
        CaretIndex = Text.Length;
        ScrollToEnd();
    }

    public new void Clear() => Text = "";

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (e.Text.Length > 0 && e.Text != "\r")
            Input?.Invoke(Encoding.Latin1.GetBytes(e.Text));
        e.Handled = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        byte? code = e.Key switch
        {
            Key.Enter => 0x0D,
            Key.Back => 0x08,
            Key.Escape => 0x1B,
            Key.Tab => 0x09,
            _ => null,
        };
        if (code != null)
        {
            Input?.Invoke(new[] { code.Value });
            e.Handled = true;
            return;
        }
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText().Replace("\r\n", "\r").Replace('\n', '\r');
                Input?.Invoke(Encoding.Latin1.GetBytes(text));
            }
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space)
        {
            Input?.Invoke(new byte[] { 0x20 });
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }
}
