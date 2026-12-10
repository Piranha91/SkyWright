using System.Windows;
using System.Windows.Controls;

namespace Workbench;

/// <summary>RS1e-1 (the owner's choice: the bar scrolls or folds; the window's minimum stays): the 3D view's column. The view
/// keeps at least <see cref="Floor"/> of the column's height; the bar under it takes what it needs while that leaves the
/// view its floor, and past that it scrolls inside its own area (the second child, a <see cref="ScrollViewer"/>). Where the
/// view and the whole bar both fit, this lays them out as the column's DockPanel did: the bar at its own height at the
/// bottom, the view above it.</summary>
internal sealed class ViewColumn : Panel
{
    /// <summary>The view's least height in units: about a third of the column, and never under 150 (a third of the column at
    /// the 780 by 480 window is about 130, too little to aim the camera in).</summary>
    internal const double ViewFloor = 150;

    internal static double Floor(double column) => Math.Min(column, Math.Max(ViewFloor, column / 3));

    /// <summary>The bar's height in a column <paramref name="column"/> units tall, for a bar that wants <paramref name="bar"/>.</summary>
    internal static double BarHeight(double column, double bar) =>
        double.IsInfinity(column) ? bar : Math.Min(bar, Math.Max(0, column - Floor(column)));

    double _barWants;
    bool _measuring;

    UIElement? View => InternalChildren.Count > 0 ? InternalChildren[0] : null;
    UIElement? Bar => InternalChildren.Count > 1 ? InternalChildren[1] : null;

    /// <summary>The bar's rows changed what they need (<see cref="BarHost"/>). A scroller measured at a height keeps that
    /// height when its content grows past it, so the column is told and lays out again; not during its own layout.</summary>
    internal void BarChanged() { if (!_measuring) InvalidateMeasure(); }

    protected override Size MeasureOverride(Size available)
    {
        _measuring = true;
        try { return Measure(available); }
        finally { _measuring = false; }
    }

    Size Measure(Size available)
    {
        double w = available.Width, h = available.Height, barH = 0;
        if (Bar is { } bar)
        {
            bar.Measure(new Size(w, double.PositiveInfinity));
            _barWants = bar.DesiredSize.Height;
            barH = BarHeight(h, _barWants);
            bar.Measure(new Size(w, barH));
        }
        View?.Measure(new Size(w, double.IsInfinity(h) ? ViewFloor : Math.Max(0, h - barH)));
        double vw = View?.DesiredSize.Width ?? 0, vh = View?.DesiredSize.Height ?? 0;
        return new Size(Math.Max(vw, Bar?.DesiredSize.Width ?? 0), vh + (Bar?.DesiredSize.Height ?? 0));
    }

    protected override Size ArrangeOverride(Size final)
    {
        double barH = Bar is null ? 0 : BarHeight(final.Height, _barWants);
        View?.Arrange(new Rect(0, 0, final.Width, Math.Max(0, final.Height - barH)));
        Bar?.Arrange(new Rect(0, Math.Max(0, final.Height - barH), final.Width, barH));
        return final;
    }
}

/// <summary>RS1e-1: the bar inside its scroller. When the bar's rows need another height (a key or a status line that
/// grows or shrinks), it tells the <see cref="ViewColumn"/> above it, which gives the bar that height again while the view
/// keeps its floor.</summary>
internal sealed class BarHost : Decorator
{
    double _last = double.NaN;

    protected override Size MeasureOverride(Size constraint)
    {
        var s = base.MeasureOverride(constraint);
        if (!s.Height.Equals(_last))
        {
            _last = s.Height;
            for (DependencyObject? p = this; p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                if (p is ViewColumn col) { col.BarChanged(); break; }
        }
        return s;
    }
}

/// <summary>RS1e-1: the tabs, the splitter and the 3D view's column side by side. The tabs' column has a width (420), which a
/// grid does not take from when the window is narrower than it and the view's 360 together: at the smallest window (780,
/// about 767 inside its frame) the view's column was left 342 wide and the grid ran past the window. Here the tabs' column
/// gives way, down to its own minimum, to what the window leaves; wider, nothing changes.</summary>
internal sealed class TabsAndView : Grid
{
    protected override Size MeasureOverride(Size available)
    {
        if (ColumnDefinitions.Count == 3 && !double.IsInfinity(available.Width))
        {
            double between = Children.OfType<GridSplitter>().Sum(s => double.IsNaN(s.Width) ? 0 : s.Width);
            var tabs = ColumnDefinitions[0];
            double room = Math.Max(tabs.MinWidth, available.Width - between - ColumnDefinitions[2].MinWidth);
            if (Math.Abs(tabs.MaxWidth - room) > 0.01) tabs.MaxWidth = room;
        }
        return base.MeasureOverride(available);
    }
}

/// <summary>RS1e-1: a bar row laid out as a DockPanel (the controls docked at the right, the last child filling what they
/// leave) while that leaves the filling child at least <see cref="FillMin"/> units; narrower, it folds: the filling child
/// takes the whole width on a line of its own (first or last, <see cref="FillFirst"/>) and the docked controls follow
/// as they read in the wide row, left to right, wrapping onto as many lines as they need. Before, a narrow 3D view's
/// column squeezed the filling child to no width at all (the status line ran one character a line, 4,000 units tall).</summary>
internal sealed class FoldRow : DockPanel
{
    internal double FillMin { get; init; } = 160;
    internal bool FillFirst { get; init; }
    bool _folded;

    /// <summary>Whether the row is folded now (a test reads it).</summary>
    internal bool Folded => _folded;

    (UIElement? Fill, List<UIElement> Docked) Parts()
    {
        var kids = InternalChildren.Cast<UIElement>().ToList();
        if (kids.Count == 0) return (null, new());
        var fill = LastChildFill ? kids[^1] : null;
        var docked = fill is null ? kids : kids.Take(kids.Count - 1).ToList();
        // as they read in the wide row: those docked left in order, then those docked right from the innermost outwards
        var ordered = docked.Where(k => GetDock(k) == Dock.Left).Concat(docked.Where(k => GetDock(k) == Dock.Right).Reverse())
                            .Concat(docked.Where(k => GetDock(k) is Dock.Top or Dock.Bottom)).ToList();
        return (fill, ordered);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (fill, docked) = Parts();
        double sum = 0;
        foreach (var d in docked) { d.Measure(new Size(double.PositiveInfinity, available.Height)); sum += d.DesiredSize.Width; }
        _folded = fill is not null && !double.IsInfinity(available.Width) && available.Width - sum < FillMin;
        if (!_folded) return base.MeasureOverride(available);
        double w = available.Width;
        fill!.Measure(new Size(w, double.PositiveInfinity));
        foreach (var d in docked) d.Measure(new Size(w, double.PositiveInfinity));
        var (flowW, flowH) = Flow(docked, w, 0, arrange: false);
        return new Size(Math.Min(w, Math.Max(fill.DesiredSize.Width, flowW)), fill.DesiredSize.Height + flowH);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (!_folded) return base.ArrangeOverride(final);
        var (fill, docked) = Parts();
        double w = final.Width, fillH = fill!.DesiredSize.Height;
        if (FillFirst)
        {
            fill.Arrange(new Rect(0, 0, w, fillH));
            Flow(docked, w, fillH, arrange: true);
        }
        else
        {
            var (_, flowH) = Flow(docked, w, 0, arrange: true);
            fill.Arrange(new Rect(0, flowH, w, fillH));
        }
        return final;
    }

    /// <summary>The controls left to right from <paramref name="top"/>, a new line when the next does not fit; each line as
    /// tall as its tallest control. Returns the widest line and the lines' height.</summary>
    static (double Width, double Height) Flow(List<UIElement> items, double width, double top, bool arrange)
    {
        double x = 0, y = 0, lineH = 0, widest = 0;
        var line = new List<UIElement>();
        void EndLine()
        {
            if (arrange) { double lx = 0; foreach (var c in line) { c.Arrange(new Rect(lx, top + y, c.DesiredSize.Width, lineH)); lx += c.DesiredSize.Width; } }
            widest = Math.Max(widest, x); y += lineH; x = 0; lineH = 0; line.Clear();
        }
        foreach (var c in items)
        {
            var s = c.DesiredSize;
            if (line.Count > 0 && x + s.Width > width) EndLine();
            line.Add(c); x += s.Width; lineH = Math.Max(lineH, s.Height);
        }
        if (line.Count > 0) EndLine();
        return (widest, y);
    }
}

/// <summary>RS1e-1: rows stacked top to bottom in their order, each at its own height (as the bar's Dock.Top rows are),
/// except that a folded <see cref="Lead"/> comes first: at the smallest window the Undo ... Write patch buttons then sit
/// right under the Show row and Loaded cells, in sight without scrolling, and the key follows them.</summary>
internal sealed class LeadWhenFolded : Panel
{
    internal FoldRow? Lead { get; init; }

    IEnumerable<UIElement> Order()
    {
        var kids = InternalChildren.Cast<UIElement>().ToList();
        return Lead is { Folded: true } lead && kids.Contains(lead) ? kids.Where(k => k == lead).Concat(kids.Where(k => k != lead)) : kids;
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = 0, h = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(available.Width, double.PositiveInfinity));
            w = Math.Max(w, c.DesiredSize.Width); h += c.DesiredSize.Height;
        }
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double top = 0;
        foreach (var c in Order()) { c.Arrange(new Rect(0, top, final.Width, c.DesiredSize.Height)); top += c.DesiredSize.Height; }
        return final;
    }
}

/// <summary>RS1e-1: a row of controls that is a horizontal StackPanel while it has its width, and wraps onto more lines when
/// it does not (the Loaded cells group and the Undo ... Write patch buttons are wider than the 3D view's column at the
/// smallest window). Where it fits it is laid out exactly as the StackPanel it replaced.</summary>
internal sealed class WrapWhenNarrow : StackPanel
{
    bool _wrapped;
    readonly List<(UIElement Child, Rect Place)> _places = new();

    internal WrapWhenNarrow() => Orientation = Orientation.Horizontal;

    /// <summary>Whether the row wraps now (a test reads it).</summary>
    internal bool Wrapped => _wrapped;

    protected override Size MeasureOverride(Size available)
    {
        var natural = base.MeasureOverride(available);   // a horizontal StackPanel measures each child at its own width
        _wrapped = !double.IsInfinity(available.Width) && natural.Width > available.Width + 0.5;
        if (!_wrapped) return natural;
        _places.Clear();
        double x = 0, y = 0, lineH = 0, widest = 0;
        var line = new List<UIElement>();
        void EndLine()
        {
            double lx = 0;
            foreach (var c in line) { _places.Add((c, new Rect(lx, y, c.DesiredSize.Width, lineH))); lx += c.DesiredSize.Width; }
            widest = Math.Max(widest, x); y += lineH; x = 0; lineH = 0; line.Clear();
        }
        foreach (UIElement c in InternalChildren)
        {
            var s = c.DesiredSize;
            if (line.Count > 0 && x + s.Width > available.Width) EndLine();
            line.Add(c); x += s.Width; lineH = Math.Max(lineH, s.Height);
        }
        if (line.Count > 0) EndLine();
        return new Size(Math.Min(widest, available.Width), y);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (!_wrapped) return base.ArrangeOverride(final);
        foreach (var (c, r) in _places) c.Arrange(r);
        return final;
    }
}
