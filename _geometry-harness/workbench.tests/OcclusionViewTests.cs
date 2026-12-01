using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Native WPF layout capture of the new review controls; no scene or visibility claim.</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class OcclusionViewTests
{
    [Fact]
    public void Experimental_tile_continue_and_partial_coverage_fit_the_review_width()
    {
        using var f = new OcclusionRowsTests.Fixture();
        foreach (var dir in new[] { "profiles/P", "mods/Selected", "Data", "overwrite" }) Directory.CreateDirectory(Path.Combine(f.Root, dir));
        File.WriteAllText(Path.Combine(f.Root, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllText(Path.Combine(f.Root, "profiles/P/modlist.txt"), "+Selected\n");
        File.WriteAllText(Path.Combine(f.Root, "profiles/P/plugins.txt"), "");
        File.WriteAllText(Path.Combine(f.Root, "profiles/P/loadorder.txt"), "");
        var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        ShellCollection.Ui.Value.Invoke(() =>
        {
            Shell.Launcher.SettingsPath = Path.Combine(f.Root, "ui-settings.json");
            Shell.Launcher.OpenProfileAsync("free", f.Root, "P", f.Root).GetAwaiter().GetResult();
            var panel = new StackPanel { Margin = new Thickness(18) };
            LauncherView.Fill();
            // Continue lives beside the main button on the page now: lent to this panel and given back
            var home = LauncherView.ContinueRun.Parent as Panel;
            int at = home?.Children.IndexOf(LauncherView.ContinueRun) ?? -1;
            home?.Children.Remove(LauncherView.ContinueRun);
            var shown = LauncherView.ContinueRun.Visibility;
            LauncherView.ContinueRun.Visibility = Visibility.Visible;
            panel.Children.Add(LauncherView.ContinueRun);
            panel.Children.Add(Shell.CheckItem(new(OcclusionRows.CheckId, "ran", 1, null) { Lines = lines }));
            panel.Children.Add(Shell.CheckItem(new(OcclusionRows.CheckId, "ran", 0, null)
            { Lines = ["Experimental: game behavior is not confirmed", "Pair inventory is unknown; an empty result supplies no visibility conclusion", "Continue retries scope preparation"] }));
            var host = new Border { Width = 640, Background = Theme.Brush(Theme.Back), Child = panel };
            host.Resources.MergedDictionaries.Add(Theme.Dark);
            System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
            host.Measure(new Size(640, double.PositiveInfinity));
            double height = Math.Ceiling(host.DesiredSize.Height);
            host.Arrange(new Rect(0, 0, 640, height)); host.UpdateLayout();
            Assert.InRange(height, 200, 1000);
            if (Environment.GetEnvironmentVariable("WB_OCCLUSION_RENDER") is { Length: > 0 } path)
            {
                var bmp = new RenderTargetBitmap(640, (int)height, 96, 96, PixelFormats.Pbgra32); bmp.Render(host);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!); using var file = File.Create(path); png.Save(file);
            }
            panel.Children.Remove(LauncherView.ContinueRun); host.Child = null;
            LauncherView.ContinueRun.Visibility = shown;
            if (home is not null) home.Children.Insert(at, LauncherView.ContinueRun);
        });
    }
}
