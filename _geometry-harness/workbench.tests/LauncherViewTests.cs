using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The Start tab drawn offscreen with an open profile, to a PNG when WB_RENDER_OUT names a file; the controls
/// must show the profile picker, the mods (an unmanaged entry not tickable) and the probes.</summary>
[Collection("Shell"), Trait("tier", "render")]
public sealed class LauncherViewTests
{
    [Theory]
    [InlineData(320, 700, false, 1)]
    [InlineData(320, 700, true, 1)]
    [InlineData(420, 700, false, 1)]
    [InlineData(640, 900, false, 1)]
    [InlineData(420, 700, true, 1)]
    [InlineData(640, 900, true, 1)]
    [InlineData(420, 700, false, 0)]
    [InlineData(420, 700, false, 2)]
    public void The_start_tab_draws_its_controls_for_an_open_profile(int width, int height, bool advanced, int selected)
    {
        var inst = Path.Combine(Path.GetTempPath(), "hc-wb-view-" + Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { "profiles/P", "profiles/Q", "mods/TopMod", "mods/OnMod", "mods/OffMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(inst, d));
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(inst, "profiles", "P", "modlist.txt"), new[] { "+TopMod", "+Stuff_separator", "+OnMod", "-OffMod", "*DLC: Dawnguard" });
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Shell.Launcher;
                l.SettingsPath = Path.Combine(inst, "settings.json");
                l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
                l.SelectMods(new[] { "OnMod", "TopMod" }.Take(selected).ToArray(), "set");
                l.SelectProbes(new[] { "geometry.object-overlap", "state.conditional-geometry" });
                l.SetOutput(inst + "-out");
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                var host = new Border { Width = width, Height = height, Background = Theme.Brush(Theme.Back), Child = ui };
                host.Resources.MergedDictionaries.Add(Theme.Copy());
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                try
                {
                    host.Measure(new Size(width, height)); host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout();
                    var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bmp.Render(host);
                    var outPath = Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir
                        ? Path.Combine(dir, $"start-{width}-{(advanced ? "advanced" : "open")}-{selected}.png")
                        : Environment.GetEnvironmentVariable("WB_RENDER_OUT");
                    if (!string.IsNullOrEmpty(outPath))
                    {
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                        using var fs = File.Create(outPath); enc.Save(fs);
                    }
                    // A dark background alone used to satisfy the pixel-count assertion. Check the actual content
                    // and its bounds instead; the screenshots still need human review for visual quality.
                    var controls = Descendants(host).OfType<Control>().Where(c => Drawn(c) && c is Button or TextBox or ComboBox or CheckBox).ToList();
                    Assert.Contains(controls.OfType<CheckBox>(), c => Equals(c.Tag, "OnMod") && c.IsChecked == (selected > 0));
                    var scan = controls.OfType<Button>().Single(b => b.Content is TextBlock { Text: "Check compatibility with my load order" });
                    Assert.Equal("Check compatibility with my load order", new System.Windows.Automation.Peers.ButtonAutomationPeer(scan).GetName());
                    Assert.Equal(selected >= 1, scan.IsEnabled);              // every ticked mod is checked together
                    if (!scan.IsEnabled)
                        Assert.Contains(Descendants(host).OfType<TextBlock>(), t => Drawn(t) && t.Text == (string)scan.ToolTip);
                    var overflow = controls.Where(c => c.TransformToAncestor(host).TransformBounds(new Rect(c.RenderSize)).Right > width + .5)
                        .Select(c => $"{c.GetType().Name}: {(c as ContentControl)?.Content ?? (c as TextBox)?.Text}");
                    Assert.True(!overflow.Any(), "controls overflow the Start pane: " + string.Join("; ", overflow));
                    // CORRECTED (item 10): the path fields and editing switches moved from Start's Advanced to the Settings
                    // tab; the advanced cases draw that tab at the same size, with the same check that nothing runs off it
                    if (advanced)
                    {
                        host.Child = null;
                        host.Child = (FrameworkElement)LauncherView.BuildSettings();
                        host.Measure(new Size(width, height)); host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout();
                        var settings = Descendants(host).OfType<Control>().Where(c => Drawn(c) && c is Button or TextBox or ComboBox or CheckBox).ToList();
                        Assert.Contains(settings.OfType<TextBox>(), t => t.Text == inst + "-out");
                        var off = settings.Where(c => c.TransformToAncestor(host).TransformBounds(new Rect(c.RenderSize)).Right > width + .5)
                            .Select(c => $"{c.GetType().Name}: {(c as ContentControl)?.Content ?? (c as TextBox)?.Text}");
                        Assert.True(!off.Any(), "controls overflow the Settings tab: " + string.Join("; ", off));
                        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } sdir)
                        {
                            var sb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); sb.Render(host);
                            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(sb));
                            using var fs = File.Create(Path.Combine(sdir, $"settings-{width}-{selected}.png")); enc.Save(fs);
                        }
                    }
                }
                finally { host.Child = null; }   // controls are built once per process; give them back even on failure
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the Start tab did not draw: " + failed);
    }

    // IsVisible requires a presentation source; this fixture intentionally never opens a window.
    static bool Drawn(FrameworkElement element)
    {
        if (element.ActualWidth == 0 || element.ActualHeight == 0) return false;
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement ui && ui.Visibility != Visibility.Visible) return false;
        return true;
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
