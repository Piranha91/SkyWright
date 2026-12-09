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

    /// <summary>R17: which files of a mod folder are its plugins is one rule in SkyWright.Core (PluginFile.NamesIn), which the
    /// Start tab and the scan both call: the files directly in the folder that end in .esp, .esm or .esl, whatever the case;
    /// not a backup, not a text file, not a folder named like a plugin.</summary>
    [Fact]
    public void A_mods_plugins_are_the_files_in_its_folder_that_end_in_a_plugin_extension()
    {
        Directory.CreateDirectory(Path.Combine(Inst, "mods", "Odd", "Sub.esp"));
        foreach (var f in new[] { "A.esp", "B.ESM", "c.esl", "notes.esp.bak", "x.txt" }) File.WriteAllText(Path.Combine(Inst, "mods", "Odd", f), "");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Odd", "+Multi", "+One" });
        Assert.Equal(new[] { "A.esp", "B.ESM", "c.esl" }, Mod(Open(), "Odd").Plugins);
    }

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
        Assert.Equal("Main.esp of Multi", l.ScanMod);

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

        // set with every plugin is the whole mod; the entry names what is ticked (R83), and the scan keeps it as no choice
        l.SelectPlugins("Multi", new[] { "Main.esp", "Extra.esp", "Lib.esm" }, "set");
        Assert.True(Mod(l, "Multi").Tick);
        Assert.Equal(new[] { "Extra.esp", "Lib.esm", "Main.esp" }, Assert.Single(l.PluginChoice()).Value.Order());
    }

    [Fact]
    public void A_mod_with_one_plugin_has_no_plugin_ticks_and_a_wrong_plugin_is_refused()
    {
        var l = Open();
        // V4-6: the arrow's sentence; this fixture has no loadorder.txt or plugins.txt, so what MO2 checks is not known
        Assert.Equal("'One' has one plugin, so the mod's own box is its tick.",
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
            Assert.Equal("Main.esp of Multi", l.ScanMod);
            // the scan's words stay with what it checked when the ticks change after the start
            l.SelectMods(new[] { "Multi" }, "add");
            Assert.Equal("Main.esp of Multi", l.ScanMod);

            var whole = Selection();
            // R83: the entry names the shown ticks of every ticked mod; runcontrol keeps the whole mod's list as no choice
            Assert.Equal(new[] { "Extra.esp", "Lib.esm", "Main.esp" },
                         whole.GetProperty("plugins").GetProperty("Multi").EnumerateArray().Select(m => m.GetString()).Order());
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
                // V4-6: no loadorder.txt or plugins.txt here, so what MO2 checks is not known and the sentence does not say it
                Assert.Equal("'One' has one plugin, so the mod's own box is its tick.",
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
                // R85: the mixed box clicked, through its own handler, ticks every plugin of the mod
                Box("Multi").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(Mod(l, "Multi").Tick);
                Assert.Empty(Mod(l, "Multi").Unticked);
                LauncherView.Fill();
                Assert.True(Box("Multi").IsChecked);
                Shot("all-ticked");
                Assert.True(LauncherView.IsExpanded("Multi"), "a Fill with the same mods keeps the list open");
                // and clicked when all are ticked, it unticks the mod
                Box("Multi").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(Mod(l, "Multi").Selected);
            }
            catch (Exception ex) { failed = ex; }
        });
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }

    /// <summary>V4-6: why a mod shows no plugin list is one sentence per case, said the same by the arrow (expand_mod) and by
    /// SelectPlugins: one plugin MO2 has checked, one in a mod MO2 has disabled, no plugin, and a folder that cannot be read
    /// (Core's R94 sentence, not "no plugins").</summary>
    [Fact]
    public void V4_6_a_mod_without_a_plugin_list_says_why_the_same_on_the_arrow_and_its_ticks()
    {
        foreach (var d in new[] { "Off", "Empty", "Locked" }) Directory.CreateDirectory(Path.Combine(Inst, "mods", d));
        File.WriteAllText(Path.Combine(Inst, "mods", "Off", "Off.esp"), "");
        File.WriteAllText(Path.Combine(Inst, "mods", "Locked", "Locked.esp"), "");
        // Locked is disabled: an enabled folder that cannot be read stops the Start tab's check list before this (WhyNotHere
        // lists every enabled folder; reported to the coordinator, B-13's area)
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Multi", "+One", "-Off", "+Empty", "-Locked" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Lib.esm", "Main.esp", "Extra.esp", "One.esp", "Off.esp", "Locked.esp" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "plugins.txt"), new[] { "*Lib.esm", "*Main.esp", "*Extra.esp", "*One.esp", "Off.esp", "*Locked.esp" });
        string locked = Path.Combine(Inst, "mods", "Locked");
        var info = new DirectoryInfo(locked);
        var sec = info.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        sec.AddAccessRule(deny);
        info.SetAccessControl(sec);
        Exception? failed = null;
        try
        {
            ShellCollection.Ui.Value.Invoke(() =>
            {
                try
                {
                    var l = Open(Shell.Launcher);
                    LauncherView.Build();
                    LauncherView.Fill();                                                           // the arrows of this profile's mods only
                    // the fixture: what each mod holds as the Start tab read it
                    Assert.Empty(Mod(l, "Locked").Plugins);
                    Assert.NotNull(Mod(l, "Locked").Unreadable);
                    Assert.False(Mod(l, "Off").Enabled);
                    Assert.Empty(Mod(l, "Off").NotLoaded);                                         // R13: none for a mod MO2 has off
                    void Says(string mod, string sentence)
                    {
                        Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => LauncherView.Expand(mod, true)).Message);
                        Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => l.SelectPlugins(mod, new[] { mod + ".esp" }, "set")).Message);
                    }
                    Says("One", "'One' has one plugin and MO2 has it checked, so the mod's own box is its tick.");
                    Says("Off", "'Off' has one plugin and MO2 has the mod disabled, so the mod's own box is its tick; ticked, it is scanned as if enabled.");
                    Says("Empty", "'Empty' has no plugins, so it has no plugin list to open.");
                    var unreadable = Mod(l, "Locked").Unreadable!;
                    Assert.StartsWith($"the folder {locked} cannot be read (", unreadable);
                    Assert.EndsWith("); check that Windows lets you open it, then try again.", unreadable);
                    Says("Locked", unreadable);
                }
                catch (Exception ex) { failed = ex; }
            });
        }
        finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }

    // R13: the profile's own lists: Extra.esp of Multi and One.esp (One's only plugin) unchecked in plugins.txt
    void Mo2Lists()
    {
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Lib.esm", "Main.esp", "Extra.esp", "One.esp" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "plugins.txt"), new[] { "*Lib.esm", "*Main.esp", "Extra.esp", "One.esp" });
    }

    [Fact]
    public void R13_a_plugin_MO2_has_unchecked_starts_unticked_and_ticked_it_is_a_choice_the_scan_carries()
    {
        Mo2Lists();
        var l = Open();
        Assert.Equal(new[] { "Extra.esp" }, Mod(l, "Multi").NotLoaded.Order());
        Assert.Equal(new[] { "One.esp" }, Mod(l, "One").NotLoaded);

        // ticked, the mod starts as MO2 has it: mixed, Extra.esp unticked, and that is no choice (the default scan)
        l.SelectMods(new[] { "Multi" }, "add");
        Assert.Null(Mod(l, "Multi").Tick);
        Assert.Equal(new[] { "Lib.esm", "Main.esp" }, Mod(l, "Multi").TickedPlugins);
        Assert.Equal(new[] { "Lib.esm", "Main.esp" }, Assert.Single(l.PluginChoice()).Value);   // R83: the shown ticks
        Assert.Equal("Multi", Mod(l, "Multi").Words);   // R79: as the profile has it, the mod's own name

        // the mixed box clicked ticks them all: Extra.esp is now ticked, so the scan carries the choice that loads it
        l.SelectMods(new[] { "Multi" }, "add");
        Assert.True(Mod(l, "Multi").Tick);
        var all = Assert.Single(l.PluginChoice());
        Assert.Equal("Multi", all.Key);
        Assert.Equal(new[] { "Extra.esp", "Lib.esm", "Main.esp" }, all.Value);
        Assert.Equal("Multi with Extra.esp, which MO2 has off", Mod(l, "Multi").Words);   // R79: by the record's rule
        l.SelectPlugins("Multi", new[] { "Extra.esp", "Main.esp" }, "set");
        Assert.Equal("Extra.esp and Main.esp of Multi, with Extra.esp, which MO2 has off", Mod(l, "Multi").Words);

        // MO2's own checked plugins ticked by hand is again the profile as it is
        l.SelectPlugins("Multi", new[] { "Main.esp", "Lib.esm" }, "set");
        Assert.True(Mod(l, "Multi").AsProfileLoads);
        Assert.Equal(new[] { "Lib.esm", "Main.esp" }, Assert.Single(l.PluginChoice()).Value);

        // R77 (decision i): a mod whose only plugin MO2 has unchecked starts as the profile has it, so its box switches
        // nothing on; it shows its plugin, flagged, with a box of its own, and that tick loads it
        var refused = Assert.Throws<InvalidOperationException>(() => l.SelectMods(new[] { "One" }, "add"));
        Assert.Equal("MO2 has One.esp of One unchecked, so the profile loads none of One; tick One.esp under One to scan it as if checked, "
                     + "or check it in MO2's Plugins tab.", refused.Message);
        Assert.False(Mod(l, "One").Selected);
        Assert.True(Mod(l, "One").HasPluginList);
        l.SelectPlugins("One", new[] { "One.esp" }, "add");
        Assert.True(Mod(l, "One").Tick);
        Assert.Equal(new[] { "One.esp" }, l.PluginChoice()["One"]);
    }

    /// <summary>R80 (decision iii): a plugin the game loads whatever MO2's Plugins tab says (a mod's cleaned Update.esm: in
    /// loadorder.txt, never in plugins.txt) is ticked while its mod is, and cannot be unticked.</summary>
    [Fact]
    public void R80_a_plugin_the_game_always_loads_is_ticked_and_cannot_be_unticked()
    {
        Directory.CreateDirectory(Path.Combine(Inst, "mods", "Patched"));
        foreach (var f in new[] { "Update.esm", "Fix.esp" }) File.WriteAllText(Path.Combine(Inst, "mods", "Patched", f), "");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Patched", "+Multi", "+One" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Update.esm", "Lib.esm", "Main.esp", "Extra.esp", "One.esp", "Fix.esp" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "plugins.txt"), new[] { "*Lib.esm", "*Main.esp", "Extra.esp", "One.esp", "*Fix.esp" });
        var l = Open();
        var m = Mod(l, "Patched");
        Assert.Equal(new[] { "Update.esm" }, m.AlwaysLoaded);
        l.SelectMods(new[] { "Patched" }, "add");
        Assert.True(m.Tick);
        const string said = "Update.esm is loaded by the game whatever MO2's Plugins tab says, so it cannot be left out; untick Patched to leave the whole mod out.";
        Assert.Equal(said, Assert.Throws<InvalidOperationException>(() => l.SelectPlugins("Patched", new[] { "Update.esm" }, "remove")).Message);
        Assert.Equal(said, Assert.Throws<InvalidOperationException>(() => l.SelectPlugins("Patched", new[] { "Fix.esp" }, "set")).Message);
        Assert.True(m.Tick);
        l.SelectPlugins("Patched", new[] { "Update.esm", "Fix.esp" }, "remove");   // no plugin left: the whole mod is unticked
        Assert.False(m.Selected);
    }

    /// <summary>R13 on the Start tab: a plugin MO2 has unchecked is flagged beside its box, which starts unticked; one PNG
    /// when WB_RENDER_DIR names a folder.</summary>
    [Fact, Trait("tier", "render")]
    public void R13_the_start_tab_flags_a_plugin_MO2_has_unchecked()
    {
        Mo2Lists();
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var l = Open(Shell.Launcher);
                var ui = (FrameworkElement)LauncherView.Build();
                LauncherView.Fill();
                LauncherView.Expand("Multi", true);
                l.SelectMods(new[] { "Multi" }, "add");
                LauncherView.Fill();
                var labels = FindAll<TextBlock>(ui).Select(t => t.Text).ToList();
                Assert.Contains("Extra.esp  (off in MO2)", labels);
                Assert.Contains("Main.esp", labels);
                // R77: One, whose only plugin MO2 has off, shows that plugin flagged with its own box
                LauncherView.Expand("One", true);
                LauncherView.Fill();
                Assert.Contains("One.esp  (off in MO2)", FindAll<TextBlock>(ui).Select(t => t.Text));
                var extra = FindAll<CheckBox>(ui).Single(c => c.ToolTip is string s && s.StartsWith("MO2 has Extra.esp unchecked"));
                Assert.False(extra.IsChecked);
                // R15: a plugin's own tip says what leaving it out keeps in
                Assert.Contains(FindAll<CheckBox>(ui), c => c.ToolTip as string
                    == "check Main.esp with the mod; unticked, it is left out of the scan's load order with its archives, but the loose files in the mod's folder still load");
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
                    using var fs = File.Create(Path.Combine(dir, "R13-off-in-MO2.png")); enc.Save(fs);
                }
                host.Child = null;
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
