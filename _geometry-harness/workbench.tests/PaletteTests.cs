using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;

namespace WorkbenchTests;

[CollectionDefinition("palette", DisableParallelization = true)]
public sealed class PaletteCollection { }

/// <summary>Item 64: the view's colours have one owner, <see cref="Palette"/>. A changed colour is kept in the settings file
/// and read back; an entry that names no role or no colour keeps its default and is said in one sentence; two roles shown
/// together and near the same colour are warned of; and no view colour is written outside the owner.</summary>
[Collection("palette")]
public class PaletteTests
{
    [Fact]
    public void A_changed_colour_is_kept_in_the_settings_file_and_read_back_and_the_defaults_write_nothing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-palette-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Palette.ResetAll();
            var path = Path.Combine(dir, LauncherSettings.FileName);
            var s = new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null);
            Assert.Null(LauncherSettings.Save(path, s with { Colours = Palette.ToSettings() }));
            Assert.DoesNotContain("\"colours\"", File.ReadAllText(path), StringComparison.Ordinal);   // all defaults: nothing written

            Assert.Equal("Navcut box: #11AA22", Palette.Set(Palette.Role.Navcut, "11aa22"));
            Palette.Set(Palette.Role.Navmesh, "#4073FF");                                             // its default: not a change
            Assert.False(Palette.IsChanged(Palette.Role.Navmesh));
            Assert.Null(LauncherSettings.Save(path, s with { Colours = Palette.ToSettings() }));
            var text = File.ReadAllText(path);
            Assert.Contains("\"Navcut\": \"#11AA22\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Navmesh", text, StringComparison.Ordinal);

            Palette.ResetAll();
            Assert.Equal("#1ACCB2", Palette.Hex(Palette.Role.Navcut));
            Assert.Null(Palette.FromSettings(LauncherSettings.Load(path).Settings!.Colours));          // as after a restart
            Assert.Equal("#11AA22", Palette.Hex(Palette.Role.Navcut));
            Assert.Equal(new OpenTK.Mathematics.Vector3(0x11 / 255f, 0xAA / 255f, 0x22 / 255f), Palette.Gl(Palette.Role.Navcut));   // drawn in it
        }
        finally { Palette.ResetAll(); Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void An_entry_that_names_no_role_or_no_colour_keeps_its_default_and_is_said_once()
    {
        try
        {
            var said = Palette.FromSettings(new Dictionary<string, string> { ["Candidate1"] = "#123456", ["Sparkle"] = "#FFFFFF", ["RowBox"] = "green" });
            Assert.Equal("the settings file's colours could not all be used ('Sparkle' names no colour; Object boxes (Patch comparisons) is 'green', "
                       + "not a colour), so those keep their default.", said);
            Assert.Equal("#123456", Palette.Hex(Palette.Role.Candidate1));
            Assert.Equal("#FFFFFF", Palette.Hex(Palette.Role.RowBox));
            Assert.Throws<InvalidOperationException>(() => Palette.Set(Palette.Role.Candidate1, "#12345"));
            Assert.Equal("#123456", Palette.Hex(Palette.Role.Candidate1));                            // a refusal changes nothing
        }
        finally { Palette.ResetAll(); }
    }

    [Fact]
    public void The_markers_colours_are_weighed_against_a_comparison_and_each_other_as_they_share_a_screen()
    {
        try
        {
            // P7: the editor marker's #A673FF is 47.2 from the comparison's violet #8A4DFF (the Markers layer stays on while
            // versions are compared); the dragon landing's #C43B2B is 46.7 from the collision box's #B5651D (both Markers)
            Assert.Equal(47.2f, Palette.Distance("#A673FF", "#8A4DFF"), 1);
            Assert.Equal(46.7f, Palette.Distance("#C43B2B", "#B5651D"), 1);
            Palette.ResetAll();
            Palette.Set(Palette.Role.NavCompareOther, "#8A4DFE");
            Assert.Equal(new[] { Palette.Role.NavCompareOther, Palette.Role.MarkerNoModelRead }, Palette.Warnings().Keys.OrderBy(k => k));
            Palette.ResetAll();
            Palette.Set(Palette.Role.CollisionBox, "#B5651E");
            Assert.Equal(new[] { Palette.Role.CollisionBox, Palette.Role.DragonLanding }, Palette.Warnings().Keys.OrderBy(k => k));
        }
        finally { Palette.ResetAll(); }
    }

    [Fact]
    public void Two_roles_shown_together_and_near_the_same_colour_are_warned_of()
    {
        try
        {
            Palette.ResetAll();
            Assert.Empty(Palette.Warnings());
            Palette.Set(Palette.Role.Candidate3, "#FFE020");                                          // near the overlap's yellow
            var w = Palette.Warnings();
            Assert.True(w.TryGetValue(Palette.Role.Candidate3, out var said), "no warning beside candidate place 3, though it is near the overlap's colour");
            Assert.Equal("close to where the two objects overlap: the crossing band and the buried part, shown with it; they may be hard to tell apart.", said);
            Assert.True(w.ContainsKey(Palette.Role.Overlap));
            Palette.Reset(Palette.Role.Candidate3);                                                   // back to apart
            Assert.Empty(Palette.Warnings());
            Palette.Set(Palette.Role.TriggerVolume, "#A673FF");                                       // the editor marker's violet, shown with it
            // P7: and 47 from the comparison's violet, which the Markers layer can share a screen with
            Assert.Equal(new[] { Palette.Role.NavCompareOther, Palette.Role.TriggerVolume, Palette.Role.MarkerNoModelRead }, Palette.Warnings().Keys.OrderBy(k => k));
        }
        finally { Palette.ResetAll(); }
    }

    /// <summary>The guard: a colour literal (three numbers from 0 to 1, with fractions) built into a vector anywhere in the
    /// workbench but the owner is a view colour defined outside it.</summary>
    [Fact]
    public void No_view_colour_is_defined_outside_the_palette()
    {
        var dir = Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "workbench");
        var hits = ColourLiterals(dir).ToList();
        Assert.True(hits.Count == 0, "view colours defined outside Palette.cs: " + string.Join("; ", hits));
        Assert.Single(ColourLiterals(dir, "class X { static readonly GlVec3 C = new GlVec3(1f, 0.5f, 0.1f); }"));   // the guard sees one
        Assert.Single(ColourLiterals(dir, "internal static readonly GlVec3 SelectedColour = new(0f, 1f, 1f);"));     // and the old target-typed form
        Assert.Empty(ColourLiterals(dir, "var up = new Vector3(0, 0, 1f); var t = (x, y, z) = Mid(0.5f, 0.5f, 2f);"));   // a direction is not a colour
    }

    // a vector type built from three numbers, or a target-typed new(...) on a line that names a colour or a tint
    static readonly Regex Literal = new(@"new\s*(?:\s(?:GlVec3|(?:OpenTK\.Mathematics\.|System\.Numerics\.)?Vector[34])\s*)?\(\s*([-\d.]+f?)\s*,\s*([-\d.]+f?)\s*,\s*([-\d.]+f?)\s*[,)]");

    static IEnumerable<string> ColourLiterals(string dir, string? text = null)
    {
        var files = text is null ? Directory.GetFiles(dir, "*.cs").Where(f => Path.GetFileName(f) != "Palette.cs").Select(f => (f, File.ReadAllLines(f)))
                                 : new[] { ("text", new[] { text }) };
        foreach (var (f, lines) in files)
            for (int n = 0; n < lines.Length; n++)
                foreach (Match m in Literal.Matches(lines[n]))
                {
                    bool typed = m.Value.Contains("Vec", StringComparison.Ordinal);
                    if (!typed && !Regex.IsMatch(lines[n], "Colou?r|Tint", RegexOptions.IgnoreCase)) continue;
                    var g = m.Groups.Cast<Group>().Skip(1).Select(x => x.Value).ToArray();
                    if (g.All(x => float.TryParse(x.TrimEnd('f'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 0 and <= 1)
                        && g.Count(x => x.Contains('.') || x.EndsWith('f')) >= 2)
                        yield return $"{Path.GetFileName(f)}:{n + 1}";
                }
    }

    /// <summary>Through the real path: the launcher's restore at start-up takes the file's colours, says the one it could not
    /// use on the Start line, and the settings it writes back keep the good one.</summary>
    [Fact]
    public async Task The_launchers_restore_takes_the_saved_colours_says_a_bad_one_and_writes_the_good_one_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-palette-restore-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(root, "inst"); var game = Path.Combine(root, "game"); var mods = Path.Combine(root, "mods"); var profiles = Path.Combine(root, "profiles");
        Directory.CreateDirectory(Path.Combine(game, "Data")); Directory.CreateDirectory(Path.Combine(mods, "Example")); Directory.CreateDirectory(Path.Combine(profiles, "Test Drive"));
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(profiles, "Test Drive", "modlist.txt"), "+Example\n");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), $"[General]\nselected_profile=Test Drive\n[Settings]\nmod_directory={mods}\nprofiles_directory={profiles}\n");
        var path = Path.Combine(root, LauncherSettings.FileName);
        try
        {
            Palette.ResetAll();
            Assert.Null(LauncherSettings.Save(path, new LauncherSettings(inst, "Test Drive", game, null, null,
                Colours: new Dictionary<string, string> { ["Navcut"] = "#11AA22", ["Sparkle"] = "#FFFFFF" })));
            var said = await new Launcher { SettingsPath = path }.RestoreAsync();
            Assert.Equal("restored the last session: profile 'Test Drive'; the settings file's colours could not all be used ('Sparkle' names no colour), so that one keeps its default", said);
            Assert.Equal("#11AA22", Palette.Hex(Palette.Role.Navcut));
            var back = LauncherSettings.Load(path).Settings!.Colours;                // opening the profile wrote the settings back
            Assert.True(back is not null, "the settings written back hold no colours");
            Assert.Equal("#11AA22", back!["Navcut"]);
            Assert.False(back.ContainsKey("Sparkle"));
        }
        finally { Palette.ResetAll(); Directory.Delete(root, recursive: true); }
    }

    /// <summary>RDX-3, through the real path: a settings file saved while the branch's Drop had its "what a drop landed on"
    /// colour still loads at start-up without a word about it, its other colours are taken, and the retired entry is not
    /// written back. The Settings tab no longer offers that colour, nor says "or of a drop".</summary>
    [Fact]
    public async Task A_settings_file_holding_the_retired_drop_colour_loads_without_a_word_and_drops_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-palette-retired-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(root, "inst"); var game = Path.Combine(root, "game"); var mods = Path.Combine(root, "mods"); var profiles = Path.Combine(root, "profiles");
        Directory.CreateDirectory(Path.Combine(game, "Data")); Directory.CreateDirectory(Path.Combine(mods, "Example")); Directory.CreateDirectory(Path.Combine(profiles, "Test Drive"));
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(profiles, "Test Drive", "modlist.txt"), "+Example\n");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), $"[General]\nselected_profile=Test Drive\n[Settings]\nmod_directory={mods}\nprofiles_directory={profiles}\n");
        var path = Path.Combine(root, LauncherSettings.FileName);
        try
        {
            Palette.ResetAll();
            Assert.Null(LauncherSettings.Save(path, new LauncherSettings(inst, "Test Drive", game, null, null,
                Colours: new Dictionary<string, string> { ["DropLanded"] = "#11AA22", ["Navmesh"] = "#102030" })));
            Assert.Contains("\"DropLanded\": \"#11AA22\"", File.ReadAllText(path), StringComparison.Ordinal);   // the file really holds it
            var said = await new Launcher { SettingsPath = path }.RestoreAsync();
            Assert.Equal("restored the last session: profile 'Test Drive'", said);
            Assert.Equal("#102030", Palette.Hex(Palette.Role.Navmesh));
            var back = LauncherSettings.Load(path).Settings!.Colours;
            Assert.True(back is not null, "the settings written back hold no colours");
            Assert.Equal("#102030", back!["Navmesh"]);
            Assert.False(back.ContainsKey("DropLanded"));
            Assert.DoesNotContain(Palette.Roles, r => r.Words.Contains("drop", StringComparison.OrdinalIgnoreCase));
        }
        finally { Palette.ResetAll(); Directory.Delete(root, recursive: true); }
    }

    /// <summary>The Settings tab's Colours section, used as a modder would: a colour typed and the box left changes the role,
    /// its swatch and its Reset, and warns beside both roles when it is near one shown with it; a colour that is not one is
    /// refused in a sentence; Reset puts it back. A picture when WB_RENDER_DIR names a folder.</summary>
    [Fact, Trait("tier", "render")]
    public void The_colours_section_changes_a_colour_warns_of_a_near_one_and_resets_it()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                Palette.ResetAll();
                var ui = (FrameworkElement)ColoursSettings.Section();
                var host = new Border { Width = 560, Height = 820, Background = Theme.Brush(Theme.Panel), Child = ui, Padding = new Thickness(12) };   // one host, as one window
                host.Resources.MergedDictionaries.Add(Theme.Copy());
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                TextBox Hex(string words) => Find<TextBox>(ui).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Colour: " + words);
                Button Reset(string words) => Find<Button>(ui).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Reset colour: " + words);
                TextBlock Warning(TextBox hex) => Find<TextBlock>((DependencyObject)((FrameworkElement)hex.Parent).Parent).Last();
                void Type(TextBox box, string text) { box.Text = text; box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent)); }

                var c3 = Hex("Candidate place 3");
                Assert.False(Reset("Candidate place 3").IsEnabled);
                Type(c3, "#ffe020");
                Assert.Equal("#FFE020", Palette.Hex(Palette.Role.Candidate3));
                Assert.Equal("#FFE020", c3.Text);
                Assert.True(Reset("Candidate place 3").IsEnabled);
                Assert.Equal(Visibility.Visible, Warning(c3).Visibility);
                Assert.Equal("close to where the two objects overlap: the crossing band and the buried part, shown with it; they may be hard to tell apart.", Warning(c3).Text);
                Assert.Equal(Visibility.Visible, Warning(Hex("Where the two objects overlap: the crossing band and the buried part")).Visibility);
                Assert.Equal("Candidate place 3: #FFE020.", ColoursSettings.Says.Text);
                Shot(host, ui, "D64-colours-near");

                Type(Hex("The navmesh layer"), "#12345");
                Assert.Equal("'#12345' is not a colour; write it as #RRGGBB, for example #FF8800.", ColoursSettings.Says.Text);
                Assert.Equal("#4073FF", Hex("The navmesh layer").Text);                    // the box shows the colour still in use
                Assert.Equal("#4073FF", Palette.Hex(Palette.Role.Navmesh));

                Reset("Candidate place 3").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("#D9FFFF", Palette.Hex(Palette.Role.Candidate3));
                Assert.Equal(Visibility.Collapsed, Warning(c3).Visibility);
                Assert.Equal("Candidate place 3: back to #D9FFFF.", ColoursSettings.Says.Text);
                Shot(host, ui, "D64-colours-default");
            }
            catch (Exception ex) { failed = ex; }
            finally { Palette.ResetAll(); }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    static void Shot(Border host, FrameworkElement ui, string name)
    {
        host.Measure(new Size(560, 820)); host.Arrange(new Rect(0, 0, 560, 820)); host.UpdateLayout();
        // let the dispatcher run its queued layout, as the app's window would between a click and the next frame
        var frame = new System.Windows.Threading.DispatcherFrame();
        host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        // no row keeps the room of a warning it no longer shows
        foreach (var w in Find<TextBlock>(ui).Where(t => t.Visibility == Visibility.Collapsed)) Assert.Equal(0, w.ActualHeight);
        Assert.All(Find<StackPanel>(ui).Where(s => s.Children.Count == 2 && s.Children[1] is TextBlock { Visibility: Visibility.Collapsed }),
            s => Assert.True(s.ActualHeight <= ((FrameworkElement)s.Children[0]).ActualHeight + 2.5,
                $"a row {s.ActualHeight:0} px tall over {((FrameworkElement)s.Children[0]).ActualHeight:0} px of content keeps the room of a hidden warning"));
        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is { Length: > 0 } dir)
        {
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(560, 820, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(host);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            Directory.CreateDirectory(dir);
            using var fs = File.Create(Path.Combine(dir, name + ".png")); enc.Save(fs);
        }
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }

    [Fact]
    public void Every_role_has_words_a_default_and_a_key_entry_and_the_defaults_are_the_approved_ones()
    {
        Assert.Equal(Enum.GetValues<Palette.Role>().Length, Palette.Roles.Count);
        Assert.All(Palette.Roles, r => { Assert.NotEmpty(r.Words); Assert.NotNull(Palette.Normal(r.Default)); Assert.NotEmpty(r.Key); });
        Assert.Equal("#E69F00", Palette.Info(Palette.Role.NavCompareMine).Default);
        Assert.Equal("#8A4DFF", Palette.Info(Palette.Role.NavCompareOther).Default);
        Assert.Equal("#4073FF", Palette.Info(Palette.Role.Navmesh).Default);
        Assert.Equal("#FFE60D", Palette.Info(Palette.Role.Overlap).Default);
    }
}
