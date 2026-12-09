using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 59 on the Start tab: a mod with more than one plugin gets a tick per plugin. Ticking the mod ticks them all
/// and clicking again clears them; some ticked is the mod box's mixed state; a mod with one plugin has no plugin ticks; the
/// scan's entry carries the choice and the page names it. The run engine is a stand-in that exits at once: what is checked
/// is the entry the scan is planned with.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class PluginChoiceLauncherTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-p59-" + Guid.NewGuid().ToString("N"));
    string Inst => Path.Combine(_root, "inst");

    public PluginChoiceLauncherTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/Multi/meshes", "inst/mods/One", "inst/overwrite", "inst/Data" }) Directory.CreateDirectory(Path.Combine(_root, d));
        foreach (var f in new[] { "Multi/Main.esp", "Multi/Extra.esp", "Multi/Lib.esm", "Multi/Main.bsa", "Multi/meshes/rock.nif", "One/One.esp" })
            File.WriteAllText(Path.Combine(Inst, "mods", f), "");
        File.WriteAllText(Path.Combine(Inst, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Multi", "+One" });
        File.WriteAllText(Path.Combine(_root, "fake_runcontrol.cmd"), "@echo off\r\nexit /b 0\r\n");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    Launcher Open(Launcher? into = null)
    {
        var l = into ?? new Launcher();
        l.SettingsPath = Path.Combine(_root, "settings.json");
        l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
        return l;
    }

    static LauncherMod Mod(Launcher l, string name) => l.Mods.Single(m => m.Name == name);

    [Fact]
    public void Ticking_a_mod_ticks_all_its_plugins_and_some_ticked_is_the_mixed_state()
    {
        var l = Open();
        Assert.Equal(new[] { "Extra.esp", "Lib.esm", "Main.esp" }, Mod(l, "Multi").Plugins);   // plugin files only, by name
        Assert.Equal(new[] { "One.esp" }, Mod(l, "One").Plugins);
        Assert.False(Mod(l, "Multi").Tick);

        l.SelectMods(new[] { "Multi" }, "add");
        Assert.True(Mod(l, "Multi").Tick);
        Assert.Equal(new[] { "Extra.esp", "Lib.esm", "Main.esp" }, Mod(l, "Multi").TickedPlugins);
        Assert.Equal("Multi", l.ScanMod);

        l.SelectPlugins("Multi", new[] { "Extra.esp", "Lib.esm" }, "remove");
        Assert.Null(Mod(l, "Multi").Tick);                                                          // mixed, nothing more
        Assert.Equal(new[] { "Main.esp" }, Mod(l, "Multi").TickedPlugins);
        Assert.Equal("Multi (Main.esp)", l.ScanMod);

        // the mixed box clicked ticks them all (the box asks the model: not all ticked, so add); clicked again clears them
        l.SelectMods(new[] { "Multi" }, "add");
        Assert.True(Mod(l, "Multi").Tick);
        Assert.Empty(Mod(l, "Multi").Unticked);
        l.SelectMods(new[] { "Multi" }, "remove");
        Assert.False(Mod(l, "Multi").Tick);
        Assert.Empty(Mod(l, "Multi").Unticked);

        // a plugin ticked on an unticked mod ticks the mod with only it; the last one unticked unticks the mod
        l.SelectPlugins("Multi", new[] { "Lib.esm" }, "add");
        Assert.Null(Mod(l, "Multi").Tick);
        Assert.Equal(new[] { "Lib.esm" }, Mod(l, "Multi").TickedPlugins);
        l.SelectPlugins("Multi", new[] { "Lib.esm" }, "remove");
        Assert.False(Mod(l, "Multi").Tick);
        Assert.False(Mod(l, "Multi").Selected);

        // set with every plugin is the whole mod, not a choice
        l.SelectPlugins("Multi", new[] { "Main.esp", "Extra.esp", "Lib.esm" }, "set");
        Assert.True(Mod(l, "Multi").Tick);
        Assert.Empty(l.PluginChoice());
    }

    [Fact]
    public void A_mod_with_one_plugin_has_no_plugin_ticks_and_a_wrong_plugin_is_refused()
    {
        var l = Open();
        Assert.Equal("'One' has one plugin; tick the mod itself.",
            Assert.Throws<InvalidOperationException>(() => l.SelectPlugins("One", new[] { "One.esp" }, "set")).Message);
        Assert.Equal("'Nope.esp' is not a plugin of 'Multi'; its plugins are Extra.esp, Lib.esm, Main.esp.",
            Assert.Throws<InvalidOperationException>(() => l.SelectPlugins("Multi", new[] { "Nope.esp" }, "set")).Message);
        Assert.False(Mod(l, "Multi").Selected);                                                     // a refusal changes nothing
    }

    [Fact]
    public void The_scan_entry_carries_the_ticked_plugins_of_a_mod_with_some_unticked()
    {
        var l = Open();
        l.SetOutput(Path.Combine(_root, "out"));
        JsonElement Selection()
        {
            l.RunChecked();
            l.RunTask!.Wait(TimeSpan.FromSeconds(60));
            using var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
            Thread.Sleep(1100);                                                                     // one run folder per second
            return e.RootElement.GetProperty("selection").Clone();
        }
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            l.SelectPlugins("Multi", new[] { "Main.esp" }, "set");
            var some = Selection();
            Assert.Equal(new[] { "Multi" }, some.GetProperty("mods").EnumerateArray().Select(m => m.GetString()));
            Assert.Equal(new[] { "Main.esp" }, some.GetProperty("plugins").GetProperty("Multi").EnumerateArray().Select(m => m.GetString()));
            Assert.Equal("Multi (Main.esp)", l.ScanMod);
            // the scan's words stay with what it checked when the ticks change after the start
            l.SelectMods(new[] { "Multi" }, "add");
            Assert.Equal("Multi (Main.esp)", l.ScanMod);

            var whole = Selection();
            Assert.False(whole.TryGetProperty("plugins", out _), "a whole mod's scan carries no plugin choice");
            Assert.Equal("Multi", l.ScanMod);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
    }

    /// <summary>The Start tab drawn offscreen: the plugin list collapsed by default, opened by its arrow, the mod's box
    /// mixed with some plugins ticked and ticked with all; one PNG per state when WB_RENDER_DIR names a folder.</summary>
    [Fact, Trait("tier", "render")]
    public void The_start_tab_shows_a_plugin_list_under_a_mod_with_more_than_one()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Open(Shell.Launcher);
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                CheckBox Box(string mod) => FindAll<CheckBox>(ui).First(c => c.Tag as string == mod);
                void Shot(string name)
                {
                    LauncherView.Fill();
                    var host = new Border { Width = 520, Height = 760, Background = Theme.Brush(Theme.Back), Child = ui };
                    host.Resources.MergedDictionaries.Add(Theme.Copy());
                    System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                    host.Measure(new Size(520, 760)); host.Arrange(new Rect(0, 0, 520, 760)); host.UpdateLayout();
                    if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
                    {
                        var bmp = new RenderTargetBitmap(520, 760, 96, 96, PixelFormats.Pbgra32);
                        bmp.Render(host);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, $"D59-{name}.png")); enc.Save(fs);
                    }
                    host.Child = null;
                }

                Assert.False(LauncherView.IsExpanded("Multi"));                                    // collapsed by default
                Assert.Equal("'One' has fewer than two plugins, so it has no plugin list to open.",
                    Assert.Throws<InvalidOperationException>(() => LauncherView.Expand("One", true)).Message);
                Shot("collapsed");
                LauncherView.Expand("Multi", true);
                Assert.True(LauncherView.IsExpanded("Multi"));
                Shot("expanded");
                l.SelectPlugins("Multi", new[] { "Main.esp" }, "set");
                LauncherView.Fill();
                Assert.Null(Box("Multi").IsChecked);                                               // the mixed state
                Shot("mixed");
                // and it is drawn as one: the theme's box has a mark for it, not the unticked box (pixels, not the value)
                Assert.True(Lit(Box("Multi")) > 10, "the mixed box is drawn like an unticked one");
                Assert.Equal(0, Lit(Box("One")));
                l.SelectMods(new[] { "Multi" }, "add");
                LauncherView.Fill();
                Assert.True(Box("Multi").IsChecked);
                Shot("all-ticked");
                Assert.True(LauncherView.IsExpanded("Multi"), "a Fill with the same mods keeps the list open");
            }
            catch (Exception ex) { failed = ex; }
        });
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }

    /// <summary>The bright blue or white pixels a check box draws: none when unticked (a dark box with a grey edge).</summary>
    static int Lit(CheckBox box)
    {
        var host = new Border { Background = Theme.Brush(Theme.Back) };
        host.Resources.MergedDictionaries.Add(Theme.Copy());
        var copy = new CheckBox { IsChecked = box.IsChecked, IsThreeState = true };
        host.Child = copy;
        host.Measure(new Size(30, 30)); host.Arrange(new Rect(0, 0, 30, 30)); host.UpdateLayout();
        var bmp = new RenderTargetBitmap(30, 30, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);
        var px = new byte[30 * 30 * 4];
        bmp.CopyPixels(px, 30 * 4, 0);
        int lit = 0;
        for (int i = 0; i < px.Length; i += 4) if (px[i] > 200) lit++;   // blue channel (Bgra): #3D8BFD and white
        return lit;
    }

    static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>(); stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is T t) yield return t;
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) stack.Push(c);
        }
    }
}
