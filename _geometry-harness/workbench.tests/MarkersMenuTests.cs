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
                // the Markers arrow by name: Cell borders' and Occlusion's (item 60) are arrows on the bar too
                var arrow = bar.MarkerArrow!;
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

    [Fact]
    public void Grouped_layers_follow_the_scene_and_route_choices_to_the_existing_switch()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            bool? showMarks = null;
            var switches = new LayerSwitches(_ => { }, _ => { }, _ => { }, _ => { }, on => showMarks = on,
                _ => { }, _ => { }, (_, _) => { });
            var facts = new LayerFacts(false, false, false, false, 0, 0, 0, new Dictionary<string, List<SkyRender.GlMesh>>(), Array.Empty<ViewProbe.RefOcclusion>(), null);
            var scene = SceneLayers.From(facts, switches);
            var bar = new LayerBar(() => scene, (layer, on) => scene.Set(layer, on), (_, _) => { });
            var row = Assert.IsType<WrapPanel>(bar.Element);
            Button Menu(string name) => row.Children.OfType<Button>().Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == name);
            MenuItem Item(Button b, string label) => b.ContextMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, label));
            Assert.False(Item(Menu("Scenery"), "Grass").IsEnabled);
            var marks = Item(Menu("Issue highlights"), "Marks");
            bool initial = ViewLayers.IsOn(Layer.Marks);
            try
            {
                Assert.True(marks.IsEnabled);
                marks.IsChecked = !initial;
                marks.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal(!initial, showMarks);
                bar.Refresh();
                Assert.Equal(!initial, marks.IsChecked);
            }
            finally { scene.Set(Layer.Marks, initial); }
        });
    }

    /// <summary>P11: the Navmesh button's arrow wrapped alone to the start of the next line. Laid out at widths that wrap
    /// the row, every arrow stays on its button's line, beside it.</summary>
    [Fact]
    public void A_layer_buttons_arrow_never_wraps_apart_from_it()
    {
        var parted = new List<string>(); int arrows = 0; Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var bar = new LayerBar(() => new SceneLayers(), (_, _) => { }, (_, _) => { }, () => new List<(string, int)> { ("map marker", 2) }, (_, _) => { }, _ => { });
                var row = (System.Windows.Controls.Panel)bar.Element;
                foreach (double width in new[] { 260.0, 340, 420, 520, 640, 760 })
                {
                    row.Measure(new Size(width, double.PositiveInfinity)); row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height)); row.UpdateLayout();
                    foreach (var holder in row.Children.OfType<StackPanel>())
                    {
                        var toggle = holder.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single();
                        var arrow = holder.Children.OfType<Button>().Single(); arrows++;
                        var t = toggle.TranslatePoint(new Point(0, 0), row); var a = arrow.TranslatePoint(new Point(0, 0), row);
                        if (Math.Abs(t.Y - a.Y) > 0.5 || a.X < t.X) parted.Add($"{toggle.Content} at {width}");
                    }
                    if (row.Children.OfType<Button>().Any(b => Equals(b.Content, "\u25BE"))) parted.Add($"an arrow alone in the row at {width}");
                }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the bar did not build: " + failed);
        Assert.True(arrows >= 6 * 2, $"expected at least two arrows per width, saw {arrows}");
        Assert.Empty(parted);
    }
}
