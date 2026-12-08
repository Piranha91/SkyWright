using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 53: the arrow beside Markers opens Show all and Hide all above the per-kind ticks; each sets every kind
/// in one call and ticks or unticks the kinds in the open menu. Drawn under WB_RENDER_DIR when it is set.</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class MarkersMenuTests
{
    [Fact]
    public void TheMarkerKindsMenuHasShowAllAndHideAllAboveTheKinds()
    {
        Exception? failed = null;
        var headers = new List<string>();
        var calls = new List<bool>();
        bool afterHide = false, afterShow = false;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            ContextMenu? menu = null;
            try
            {
                var kinds = new List<(string, int)> { ("dragon landing", 3), ("map marker", 2), ("editor marker", 12) };
                var bar = new LayerBar(() => new SceneLayers(), (_, _) => { }, (_, _) => { }, () => kinds, (_, _) => { }, on => calls.Add(on));
                // the Markers arrow is the last arrow on the bar (Cell borders' comes first)
                var arrow = ((Panel)bar.Element).Children.OfType<Button>().Last();
                arrow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                menu = arrow.ContextMenu!;
                headers = menu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();
                MenuItem Item(string h) => menu.Items.OfType<MenuItem>().First(m => (string)m.Header == h);
                Item("Hide all").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                afterHide = menu.Items.OfType<MenuItem>().Where(m => m.IsCheckable).All(m => !m.IsChecked);
                Item("Show all").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                afterShow = menu.Items.OfType<MenuItem>().Where(m => m.IsCheckable).All(m => m.IsChecked);
                if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                {
                    // drawn as the control it is, laid out on its own (a test process shows no popup)
                    menu.IsOpen = false;
                    menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); menu.Arrange(new Rect(menu.DesiredSize)); menu.UpdateLayout();
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * 1.5), (int)Math.Ceiling(menu.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
                    bmp.Render(menu);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                    Directory.CreateDirectory(dir);
                    using var fs = File.Create(Path.Combine(dir, "item-53-markers-menu.png")); enc.Save(fs);
                }
            }
            catch (Exception ex) { failed = ex; }
            finally { if (menu is not null) menu.IsOpen = false; }
        });
        Assert.True(failed is null, "the menu did not open: " + failed);
        Assert.Equal(new[] { "Show all", "Hide all", "dragon landing (3)", "map marker (2)", "editor marker (12)" }, headers);
        Assert.Equal(new[] { false, true }, calls);                  // one call each, every kind at once
        Assert.True(afterHide, "Hide all left a kind ticked in the open menu");
        Assert.True(afterShow, "Show all left a kind unticked in the open menu");
    }
}
