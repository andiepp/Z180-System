using System.IO;
using System.Text;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;

namespace Z180.Studio.Editor;

/// <summary>
/// One open source file: its text, breakpoints (anchored so they move with edits), the execution
/// line and error lines. The editor control is created once per document and kept, so undo and
/// scroll position survive tab switches.
/// </summary>
public sealed class SourceDocument : ObservableObject
{
    private readonly List<TextAnchor> _breakpoints = new();
    private bool _dirty;
    private int? _executionLine;
    private TextEditor? _editor;

    public SourceDocument(string path)
    {
        FilePath = Path.GetFullPath(path);
        Document = new TextDocument(File.Exists(FilePath) ? File.ReadAllText(FilePath) : "");
        Document.UndoStack.ClearAll();
        Document.TextChanged += (_, _) =>
        {
            IsDirty = true;
            if (ErrorLines.Count > 0) { ErrorLines.Clear(); Redraw(); }
            Changed?.Invoke(this);
        };
    }

    public string FilePath { get; private set; }
    public string FileName => Path.GetFileName(FilePath);
    public TextDocument Document { get; }

    public string Title => FileName + (IsDirty ? " ●" : "");

    public bool IsDirty
    {
        get => _dirty;
        private set { if (Set(ref _dirty, value)) OnPropertyChanged(nameof(Title)); }
    }

    /// <summary>Text changed (after a build this makes the build stale).</summary>
    public event Action<SourceDocument>? Changed;

    /// <summary>Breakpoint set or cleared by the user (line).</summary>
    public event Action<SourceDocument, int, bool>? BreakpointToggled;

    public TextEditor Editor => _editor ??= CreateEditor();

    // ---- breakpoints ------------------------------------------------------------------------

    public IReadOnlyList<int> BreakpointLines =>
        _breakpoints.Where(a => !a.IsDeleted).Select(a => a.Line).Distinct().OrderBy(l => l).ToList();

    public bool HasBreakpoint(int line) => _breakpoints.Any(a => !a.IsDeleted && a.Line == line);

    public void ToggleBreakpoint(int line)
    {
        bool on = !HasBreakpoint(line);
        SetBreakpoint(line, on);
        BreakpointToggled?.Invoke(this, line, on);
    }

    public void SetBreakpoint(int line, bool on)
    {
        if (line < 1 || line > Document.LineCount) return;
        _breakpoints.RemoveAll(a => a.IsDeleted || a.Line == line);
        if (on)
        {
            var anchor = Document.CreateAnchor(Document.GetLineByNumber(line).Offset);
            anchor.MovementType = AnchorMovementType.BeforeInsertion;
            _breakpoints.Add(anchor);
        }
        Redraw();
    }

    public void ClearBreakpoints()
    {
        _breakpoints.Clear();
        Redraw();
    }

    // ---- execution and errors -----------------------------------------------------------------

    /// <summary>Line where the CPU is stopped, or null.</summary>
    public int? ExecutionLine
    {
        get => _executionLine;
        set
        {
            if (!Set(ref _executionLine, value)) return;
            Redraw();
            if (value is int line && _editor != null && line <= Document.LineCount)
            {
                _editor.ScrollTo(line, 0);
            }
        }
    }

    public HashSet<int> ErrorLines { get; } = new();

    public void SetErrors(IEnumerable<int> lines)
    {
        ErrorLines.Clear();
        foreach (int l in lines) ErrorLines.Add(l);
        Redraw();
    }

    public void GoTo(int line)
    {
        if (_editor == null || line < 1 || line > Document.LineCount) return;
        _editor.ScrollTo(line, 0);
        _editor.TextArea.Caret.Line = line;
        _editor.TextArea.Caret.Column = 1;
        _editor.Focus();
    }

    public int CaretLine => _editor?.TextArea.Caret.Line ?? 1;

    // ---- file ---------------------------------------------------------------------------------

    public void Save() => SaveAs(FilePath);

    public void SaveAs(string path)
    {
        File.WriteAllText(path, Document.Text, new UTF8Encoding(false));
        FilePath = Path.GetFullPath(path);
        IsDirty = false;
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(Title));
        if (_editor != null) _editor.SyntaxHighlighting = Syntax.For(FilePath);
    }

    public void ReloadIfUnchanged()
    {
        if (IsDirty || !File.Exists(FilePath)) return;
        string text = File.ReadAllText(FilePath);
        if (text == Document.Text) return;
        Document.Text = text;
        IsDirty = false;
    }

    private void Redraw() => _editor?.TextArea.TextView.Redraw();

    private TextEditor CreateEditor()
    {
        var editor = new TextEditor
        {
            Document = Document,
            SyntaxHighlighting = Syntax.For(FilePath),
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 14,
            ShowLineNumbers = true,
            Background = new SolidColorBrush(Color.FromRgb(0x17, 0x1A, 0x20)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xE3, 0xE7, 0xED)),
            LineNumbersForeground = new SolidColorBrush(Color.FromRgb(0x5C, 0x64, 0x70)),
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            Padding = new System.Windows.Thickness(4, 2, 0, 0),
        };
        editor.Options.ConvertTabsToSpaces = true;
        editor.Options.IndentationSize = 4;
        editor.Options.EnableHyperlinks = false;
        editor.Options.HighlightCurrentLine = true;
        editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        editor.TextArea.SelectionBrush = new SolidColorBrush(Color.FromArgb(0x60, 0x26, 0x4F, 0x78));
        editor.TextArea.SelectionForeground = null;
        editor.TextArea.Caret.CaretBrush = Brushes.White;
        editor.TextArea.LeftMargins.Insert(0, new BreakpointMargin(this));
        editor.TextArea.TextView.BackgroundRenderers.Add(new LineHighlighter(this));
        return editor;
    }
}
