using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1e-1: at the smallest window the 3D view keeps its floor and the bar under it scrolls or folds; where both fit,
/// the layout is what the DockPanels it replaced gave.</summary>
[Trait("tier", "unit")]
[Collection("Shell")]
public sealed class BarLayoutTests
{
    static Border Block(double w, double h) => new() { Width = w, Height = h, Background = Brushes.DimGray };

    static void Lay(FrameworkElement e, double w, double h)
    {
        e.Measure(new Size(w, h)); e.Arrange(new Rect(0, 0, w, h)); e.UpdateLayout();
    }

    [Fact]
    public void The_view_keeps_a_third_of_its_column_and_never_under_150()
    {
        Assert.Equal(150, ViewColumn.Floor(394));                // the 780 by 480 window's column: a third is 131
        Assert.Equal(300, ViewColumn.Floor(900));
        Assert.Equal(244, ViewColumn.BarHeight(394, 700));
        Assert.Equal(422, ViewColumn.BarHeight(814, 422));       // 1440 by 900: the whole bar, as before
    }

    [Fact]
    public void A_bar_taller_than_the_column_leaves_the_view_its_floor_and_scrolls()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var view = new Border();
            var scroll = new ScrollViewer { Content = Block(300, 700), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var col = new ViewColumn(); col.Children.Add(view); col.Children.Add(scroll);
            Lay(col, 360, 394);
            Assert.Equal(150, view.ActualHeight, 3);
            Assert.Equal(244, scroll.ActualHeight, 3);
            Assert.Equal(150, scroll.TranslatePoint(new Point(0, 0), col).Y, 3);
            Assert.True(scroll.ScrollableHeight > 400, $"the bar scrolls {scroll.ScrollableHeight:0} units");
            // a bar that fits: its own height at the bottom, the view the rest, as the DockPanel gave
            scroll.Content = Block(300, 200);
            Lay(col, 360, 600);
            Assert.Equal(400, view.ActualHeight, 3);
            Assert.Equal(200, scroll.ActualHeight, 3);
        });
    }

    /// <summary>The bar's rows grow after it was laid out (the key and the status fill in once a scene is shown): the bar takes
    /// its new height, not a scroll bar at the old one (the first after-run at 1440 by 960 showed one).</summary>
    [Fact]
    public void A_bar_that_grows_later_takes_its_new_height_while_it_fits()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var view = new Border(); var rows = Block(300, 100);
            var scroll = new ScrollViewer { Content = new BarHost { Child = rows }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var col = new ViewColumn(); col.Children.Add(view); col.Children.Add(scroll);
            Lay(col, 360, 600);
            Assert.Equal(100, scroll.ActualHeight, 3);
            rows.Height = 300; col.UpdateLayout();
            Assert.Equal(300, scroll.ActualHeight, 3);
            Assert.Equal(300, view.ActualHeight, 3);
            rows.Height = 120; col.UpdateLayout();
            Assert.Equal(120, scroll.ActualHeight, 3);
        });
    }

    [Fact]
    public void A_row_that_fits_is_laid_out_as_the_DockPanel_and_folds_when_it_does_not()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            (Panel Row, List<FrameworkElement> Kids) Make(Panel row)
            {
                var group = new WrapWhenNarrow(); group.Children.Add(Block(220, 24)); group.Children.Add(Block(220, 24));   // as Loaded cells
                var kids = new List<FrameworkElement> { Block(100, 24), Block(170, 24), group, new WrapPanel() };
                foreach (var b in new[] { 300.0, 100, 100 }) ((WrapPanel)kids[3]).Children.Add(Block(b, 24));
                foreach (var k in kids.Take(3)) DockPanel.SetDock(k, Dock.Right);
                foreach (var k in kids) row.Children.Add(k);
                return (row, kids);
            }
            var (dock, dk) = Make(new DockPanel());
            var (fold, fk) = Make(new FoldRow { FillFirst = true, FillMin = 160 });
            Lay(dock, 1000, 200); Lay(fold, 1000, 200);
            Assert.False(((FoldRow)fold).Folded);
            for (int i = 0; i < dk.Count; i++)
            {
                Assert.Equal(dk[i].TranslatePoint(new Point(0, 0), dock), fk[i].TranslatePoint(new Point(0, 0), fold));
                Assert.Equal(dk[i].RenderSize, fk[i].RenderSize);
            }
            // folded at 360: the filling row first and whole width, every docked block inside the width, in reading order
            Lay(fold, 360, 400);
            Assert.True(((FoldRow)fold).Folded);
            Assert.Equal(360, fk[3].ActualWidth, 3);
            Assert.Equal(0, fk[3].TranslatePoint(new Point(0, 0), fold).Y, 3);
            foreach (var k in fk.Take(3)) Assert.True(k.TranslatePoint(new Point(k.ActualWidth, 0), fold).X <= 360.5, "a block runs past the row");
            Assert.True(fk[2].TranslatePoint(new Point(0, 0), fold).Y < fk[1].TranslatePoint(new Point(0, 0), fold).Y, "the innermost block reads first");
        });
    }

    [Fact]
    public void A_button_row_is_a_StackPanel_while_it_fits_and_wraps_when_it_does_not()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var row = new WrapWhenNarrow();
            foreach (var w in new[] { 92.0, 57, 94, 150, 79 }) row.Children.Add(new Border { Width = w, MinHeight = 22 });
            Lay(row, 600, 60);
            Assert.False(row.Wrapped);
            Assert.Equal(60, ((FrameworkElement)row.Children[0]).ActualHeight, 3);   // stretched to the row, as the StackPanel did
            Lay(row, 300, 200);
            Assert.True(row.Wrapped);
            foreach (FrameworkElement b in row.Children) Assert.True(b.TranslatePoint(new Point(b.ActualWidth, 0), row).X <= 300.5);
        });
    }
}
