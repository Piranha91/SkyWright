using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The channel drawn from models in the three states (before, while scanning, finished) at the mock-up's width and
/// at the narrowest the Start page supports. Drawn to PNGs under WB_RENDER_DIR when it is set (the lane's proof pictures of
/// the finished state, replayed from a model of the recorded scan's shape, not a scan run to the end).</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class PipelineViewRenderTests
{
    static IReadOnlyList<PipePlanned> Plan(params string[] off) =>
        ScanPipeline.RegistryOrder(Launcher.Registry()).Where(c => Launcher.ProbeKinds.Contains(c.Kind) && !c.Held)
            .Select(c => new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe,
                c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : off.Contains(c.Id) ? "switched off" : null)).ToList();

    static PipeModel Finished()
    {
        var found = new Dictionary<string, int> { ["geometry.placement-contact"] = 12, ["geometry.object-overlap"] = 9, ["geometry.route-cut"] = 4, ["environment.lighting"] = 2 };
        var ready = ScanPipeline.Ready(Plan());
        var done = new PipeRun("done", 30);
        var checks = ready.Checks.Select(c => c.Bypass is not null ? c : c with { State = "done", Without = done, With = done, Result = found.ContainsKey(c.Id) ? "found something" : "nothing found", Found = found.GetValueOrDefault(c.Id) }).ToList();
        return new PipeModel("done", 4, "done", checks, 15, 15, null, 812);
    }

    static PipeModel Scanning()
    {
        var ready = ScanPipeline.Ready(Plan());
        var done = new PipeRun("done", 30);
        int i = 0;
        var checks = ready.Checks.Select(c =>
        {
            if (c.Bypass is not null) return c;
            i++;
            return i < 5 ? c with { State = "done", Without = done, With = done }
                : c.Id == "environment.land-seams" ? c with { State = "running", Without = done, With = new PipeRun("running", 2, Exe: "seamprobe", Pass: "pass 1 of 3") }
                : c.Id == "environment.water-boundaries" ? c with { Without = done } : c;
        }).ToList();
        return new PipeModel("checking", 4, "waiting", checks, 4, 15, "Gaps in the landscape", 294);
    }

    [Fact]
    public void TheChannelDrawsEachStateAtTheMockUpsWidthAndWhenNarrow()
    {
        Exception? failed = null;
        var said = new List<string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            // the Start tab is built once per process; its channel is lent to this test and handed back
            var el0 = (FrameworkElement)PipelineView.Element;
            var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
            owner?.Children.Remove(el0);
            try
            {
                foreach (var (name, model) in new[] { ("ready", ScanPipeline.Ready(Plan("functional.quest-alias-split", "environment.land-seams"))), ("scanning", Scanning()), ("finished", Finished()) })
                    foreach (var width in new[] { 708, 360 })
                    {
                        PipelineView.Show(model, "JK's Skyrim", exe => exe == "seamprobe" ? 22 : null);
                        var el = (FrameworkElement)PipelineView.Element;
                        var host = new Border { Width = width, Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Child = el, Padding = new Thickness(0, 0, 0, 12) };
                        host.Measure(new Size(width, double.PositiveInfinity)); host.Arrange(new Rect(host.DesiredSize)); host.UpdateLayout();
                        said.AddRange(Texts(el));
                        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                        {
                            var bmp = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                            bmp.Render(host);
                            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                            Directory.CreateDirectory(dir);
                            using var fs = File.Create(Path.Combine(dir, $"channel-{name}-{width}.png")); enc.Save(fs);
                        }
                        host.Child = null;
                    }
            }
            catch (Exception ex) { failed = ex; }
            finally { if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
        });
        Assert.True(failed is null, "the channel did not draw: " + failed);
        Assert.Contains("12 to review", said);
        Assert.Contains("Base Object Swapper swaps · not needed, no swap files here", said);
        Assert.Contains("Quest markers and objects moved apart · switched off", said);
        Assert.Contains("with JK's Skyrim · pass 1 of 3 · 0:02 · usually about 0:22", said);
    }

    static IEnumerable<string> Texts(DependencyObject d)
    {
        if (d is TextBlock t && t.Text.Length > 0) yield return t.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var s in Texts(VisualTreeHelper.GetChild(d, i))) yield return s;
    }
}
