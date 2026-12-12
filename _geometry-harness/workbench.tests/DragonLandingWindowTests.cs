using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

[Collection("Shell"), Trait("tier", "render")]
public sealed class DragonLandingWindowTests
{
    [Theory]
    [InlineData(1050, 700)]
    [InlineData(650, 450)]
    public void Saved_report_keeps_unknown_fit_visible_and_renders_at_both_sizes(int width, int height)
    {
        var report = Environment.GetEnvironmentVariable("DRAGON_REPORT_FIXTURE") is { Length: > 0 } input
            ? DragonLandingReportIo.Read(input)
            : new DragonLandingReport(1, DragonLandingFit.Version, DateTimeOffset.UtcNow, "Example instance", "Example profile", "fixture",
                [new("10D8CA:Skyrim.esm", "01E595:Skyrim.esm", "Tower perch", "DragonPerchTower", "Skyrim.esm", "Skyrim.esm", "00003C:Skyrim.esm", "00001A:Skyrim.esm", "WhiterunWorld",
                    new(100, 200, 300), new(0, 0, 0), 1, "Enabled at load", null, [], [], ["Skyrim.esm"], false, "MarkerTowerIdle.nif", [])],
                [], [], [], [], DragonLandingFit.UnmeasuredLanding(), ["Example catalog; no live dragon fit measurement."]);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var window = new DragonLandingWindow(Shell.Launcher);
            try
            {
                window.ShowReport(report);
                var content = (FrameworkElement)window.Content; window.Content = null;
                var host = new Border { Width = width, Height = height, Background = Theme.Brush(Theme.Back), Child = content };
                host.Resources.MergedDictionaries.Add(Theme.Copy());
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                host.Measure(new Size(width, height)); host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout();
                var text = Descendants(host).OfType<TextBlock>().Select(t => t.Text).ToArray();
                Assert.Contains(text, t => t.Contains("pairs: not measured"));
                if (report.WingRoof is { } wing)
                    Assert.Contains(text, t => t.Contains(wing.Summary) && t.Contains(wing.Reason));
                Assert.DoesNotContain(Descendants(host).OfType<Button>(), b => Equals(b.Content, "Restrict") || Equals(b.Content, "Disable"));
                if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); image.Render(host);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(Path.Combine(folder, $"dragon-report-{width}.png")); encoder.Save(file);
                }
            }
            finally { window.Close(); }
        });
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Descendants(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
}
