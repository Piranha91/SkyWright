using System.Windows;
using System.Windows.Controls;

namespace Workbench;

/// <summary>P3: an edit scene's bar under the 3D view. Its rows (the layer toggles, the key, the status line with the write
/// buttons, and the view tools docked at the bottom) take what they need; the Edits and Context lists get the rest, and never
/// less than a header and three rows each. The bar is <see cref="BaseHeight"/> tall while that leaves the lists their room,
/// and grows past it only when a long key or status line would squeeze them (before, a fixed 270 px left the lists a clipped
/// half line, or nothing at all once the key ran to three lines and the status to four).</summary>
internal sealed class EditBar : Panel
{
    internal const double BaseHeight = 270;
    /// <summary>An expander's header (about 24 px) and three rows of the Edits list, each a line with its Revert button (28 px).</summary>
    internal const double ListsMinHeight = 112;

    UIElement? _lists;

    /// <summary>The Edits and Context lists, the last child: they fill what the rows leave.</summary>
    internal UIElement? Lists
    {
        get => _lists;
        set
        {
            if (_lists is not null) InternalChildren.Remove(_lists);
            _lists = value;
            if (value is not null) InternalChildren.Add(value);
        }
    }

    /// <summary>The lists' height for rows that need <paramref name="rows"/> px between them.</summary>
    internal static double ListsHeight(double rows) => Math.Max(ListsMinHeight, BaseHeight - rows);

    protected override Size MeasureOverride(Size available)
    {
        double w = available.Width, rows = 0, wide = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (ReferenceEquals(c, _lists)) continue;
            c.Measure(new Size(w, double.PositiveInfinity));
            rows += c.DesiredSize.Height; wide = Math.Max(wide, c.DesiredSize.Width);
        }
        double lists = ListsHeight(rows);
        _lists?.Measure(new Size(w, lists));
        return new Size(double.IsInfinity(w) ? Math.Max(wide, _lists?.DesiredSize.Width ?? 0) : w, rows + lists);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double top = 0, bottom = final.Height, w = final.Width;
        foreach (UIElement c in InternalChildren)
        {
            if (ReferenceEquals(c, _lists)) continue;
            double h = c.DesiredSize.Height;
            if (DockPanel.GetDock(c) == Dock.Bottom) { bottom -= h; c.Arrange(new Rect(0, bottom, w, h)); }
            else { c.Arrange(new Rect(0, top, w, h)); top += h; }
        }
        _lists?.Arrange(new Rect(0, top, w, Math.Max(0, bottom - top)));
        return final;
    }
}
