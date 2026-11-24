using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;

namespace Z180.Studio.Editor;

/// <summary>Left margin with breakpoint dots and the execution arrow; a click toggles a breakpoint.</summary>
public sealed class BreakpointMargin(SourceDocument doc) : AbstractMargin
{
    private static readonly Brush Dot = Frozen(new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B)));
    private static readonly Brush Arrow = Frozen(new SolidColorBrush(Color.FromRgb(0xE8, 0xA3, 0x3D)));
    private static readonly Pen ArrowPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x1C)), 1));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override Size MeasureOverride(Size availableSize) => new(20, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView != null) oldTextView.VisualLinesChanged -= Redraw;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView != null) newTextView.VisualLinesChanged += Redraw;
        InvalidateVisual();
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        var view = TextView;
        if (view == null || !view.VisualLinesValid) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, RenderSize.Width, RenderSize.Height));
        foreach (var line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            double y = line.VisualTop - view.VerticalOffset;
            double h = line.Height;
            if (doc.HasBreakpoint(number))
                dc.DrawEllipse(Dot, null, new Point(10, y + h / 2), 6, 6);
            if (doc.ExecutionLine == number)
            {
                double cy = y + h / 2;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(3, cy - 5), true, true);
                    ctx.LineTo(new Point(11, cy - 5), true, false);
                    ctx.LineTo(new Point(17, cy), true, false);
                    ctx.LineTo(new Point(11, cy + 5), true, false);
                    ctx.LineTo(new Point(3, cy + 5), true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(Arrow, ArrowPen, geo);
            }
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var view = TextView;
        if (view == null) return;
        var pos = e.GetPosition(view);
        var line = view.GetVisualLineFromVisualTop(pos.Y + view.VerticalOffset);
        if (line == null) return;
        doc.ToggleBreakpoint(line.FirstDocumentLine.LineNumber);
        e.Handled = true;
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);
}

/// <summary>Background for the execution line (amber) and lines with build errors (red).</summary>
public sealed class LineHighlighter(SourceDocument doc) : IBackgroundRenderer
{
    private static readonly Brush Exec = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xE8, 0xA3, 0x3D)));
    private static readonly Brush Error = Freeze(new SolidColorBrush(Color.FromArgb(0x38, 0xE5, 0x53, 0x4B)));
    private static readonly Brush BreakLine = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xE5, 0x53, 0x4B)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid) return;
        foreach (var line in textView.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            Brush? brush = doc.ExecutionLine == number ? Exec
                : doc.ErrorLines.Contains(number) ? Error
                : doc.HasBreakpoint(number) ? BreakLine
                : null;
            if (brush == null) continue;
            double y = line.VisualTop - textView.VerticalOffset;
            drawingContext.DrawRectangle(brush, null, new Rect(0, y, textView.ActualWidth, line.Height));
        }
    }
}
