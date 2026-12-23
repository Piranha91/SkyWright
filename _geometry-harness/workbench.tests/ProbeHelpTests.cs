using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The Start tab's "?" help: an entry for every probe tile, in plain words, and the one popup that shows it.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class ProbeHelpTests
{
    static IEnumerable<Launcher.RegistryCheck> Probes() => Launcher.Registry().Where(c => Launcher.ProbeKinds.Contains(c.Kind));

    static int Sentences(string s) => Regex.Matches(s.Trim(), @"[.!?](\s|$)").Count;

    [Fact]
    public void Every_probe_tile_has_help_with_both_sections()
    {
        var missing = new List<string>();
        foreach (var c in Probes())
        {
            var h = ProbeHelp.Of(c.Id);
            if (h is null || string.IsNullOrWhiteSpace(h.What) || h.Paragraphs.Count == 0) missing.Add(c.Id);
        }
        Assert.True(missing.Count == 0, "no help written for: " + string.Join(", ", missing));
    }

    /// <summary>The NPC access check's help before the registry lists it: what it asks, that a walk the game skips for the NPC
    /// is a blocked walk, and what "not settled" means and why. The player check is deferred, and its help says only that.</summary>
    [Fact]
    public void The_NPC_access_checks_help_is_whole_and_the_player_checks_says_it_is_not_in_this_version()
    {
        var npc = ProbeHelp.Of(AccessRows.NpcCheckId);
        Assert.True(npc is not null, "the NPC access check has no help");
        Assert.StartsWith("Asks whether an NPC who could walk to", npc.What);
        Assert.Contains("before a change can still do so after it", npc.What);
        Assert.Contains("over the navmesh", npc.How);
        Assert.Contains(npc.Paragraphs, p => p.StartsWith("A warning means the walk is blocked.", StringComparison.Ordinal) && p.Contains("in a single frame") && p.Contains("still counts that walk as blocked"));
        Assert.Contains(npc.Paragraphs, p => p.StartsWith("\"Not settled\" means ", StringComparison.Ordinal) && p.Contains("The reason is listed"));
        Assert.DoesNotContain("player", npc.What + npc.How, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(ProbeNames.Title(AccessRows.NpcCheckId));

        var player = ProbeHelp.Of(AccessRows.PlayerCheckId);
        Assert.True(player is not null, "the player access check has no help");
        Assert.Equal(("This check is not part of this version of SkyWright.", 0), (player.What, player.Paragraphs.Count));
        Assert.NotNull(ProbeNames.Title(AccessRows.PlayerCheckId));
    }

    [Fact]
    public void Each_summary_is_at_most_two_sentences_and_each_method_is_a_short_read()
    {
        foreach (var (id, h) in ProbeHelp.All)
        {
            int n = Sentences(h.What);
            Assert.True(n is >= 1 and <= 2, $"{id}'s summary has {n} sentences: {h.What}");
            if (id == AccessRows.PlayerCheckId) continue;                       // not in this version: it has no method to tell
            int words = Regex.Matches(h.How, @"\S+").Count;
            Assert.True(words is >= 80 and <= 260, $"{id}'s method is {words} words; it should be roughly 80 to 200");
        }
    }

    [Fact]
    public void Help_text_avoids_the_worst_jargon()
    {
        // tool words a player never meets, record signatures, and file names
        var banned = new[] { "host", "dependent", "emit", "predicate", "provenance", "arm", "REFR", "ACHR", "XESP", "XLKR", "XAPR", "NAVM", "Mutagen", "houseCARL" };
        var files = new[] { ".esp", ".esm", ".esl", ".ini", ".nif" };
        foreach (var (id, h) in ProbeHelp.All)
        {
            var text = h.What + "\n" + h.How;
            foreach (var b in banned) Assert.False(Regex.IsMatch(text, $@"\b{Regex.Escape(b)}\b", RegexOptions.IgnoreCase), $"{id}'s help says '{b}'");
            foreach (var f in files) Assert.DoesNotContain(f, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Review of round 3, must-fix 1: a tube's right-click opens this help on the Start page, so it is in the
    /// modder's words: "check", never "probe" or the tool's own terms, and another check is named by its title
    /// (<see cref="ProbeNames.Of"/>), never by its id's words or a name typed into the help.</summary>
    [Fact]
    public void Help_says_check_and_names_other_checks_by_their_titles()
    {
        var banned = new[] { "probe", "fixture", "piece", "alias", "census", "host", "dependent", "XESP", "workbench" };
        var tails = Launcher.Registry().Select(c => c.Id[(c.Id.IndexOf('.') + 1)..]).Where(t => t.Contains('-')).ToList();
        var old = new[] { "floating-objects", "masters check", "check for changed fields", "registration and dialogue check", "switch probe", "Run all", "selected mod" };   // the page says "ticked" (review of round 5, should-fix 6)
        var bad = new List<string>();
        foreach (var (id, h) in ProbeHelp.All)
        {
            var text = h.What + "\n" + h.How;
            foreach (var b in banned) if (Regex.IsMatch(text, $@"\b{b}", RegexOptions.IgnoreCase)) bad.Add($"{id} says '{b}'");
            foreach (var t in tails.Where(t => !id.EndsWith("." + t, StringComparison.Ordinal)))
                if (text.Contains(t, StringComparison.OrdinalIgnoreCase) || text.Contains(t.Replace('-', ' '), StringComparison.OrdinalIgnoreCase)) bad.Add($"{id} names another check '{t}'");
            foreach (var o in old) if (text.Contains(o, StringComparison.OrdinalIgnoreCase)) bad.Add($"{id} says '{o}'");
        }
        foreach (var b in banned) if (Regex.IsMatch(ProbeHelp.Missing, $@"\b{b}", RegexOptions.IgnoreCase)) bad.Add($"Missing says '{b}'");
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.Contains($"\"{ProbeNames.Of("geometry.placement-contact")}\" check", ProbeHelp.Of("geometry.fixture-empty-space")!.How);
        Assert.Contains($"\"{ProbeNames.Of("state.conditional-geometry")}\" check", ProbeHelp.Of("state.switch-census")!.How);
    }

    /// <summary>Review of round 4, should-fix 6 and the help sentences whose meaning shifted: no "selection" or "setup"
    /// (internal words); Missing points to nothing that can be empty; no "unless you tick it" (a held check has no tick); a
    /// glowing window is not called a lamp; the floating-in-removed-rooms help keeps its old, narrower claim.</summary>
    [Fact]
    public void Help_keeps_to_the_modders_words_and_the_claims_it_made_before()
    {
        var bad = new List<string>();
        foreach (var (id, h) in ProbeHelp.All)
        {
            var text = h.What + "\n" + h.How;
            foreach (var w in new[] { "selection", "setup", "unless you tick it", "lamp here is" })
                if (Regex.IsMatch(text, $@"\b{w}", RegexOptions.IgnoreCase)) bad.Add($"{id} says '{w}'");
        }
        if (ProbeHelp.Missing.Contains("tooltip", StringComparison.OrdinalIgnoreCase)) bad.Add("Missing points to the tooltip");
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.Contains("Objects fixed in place that appear only after a quest", ProbeHelp.Of("geometry.fixture-empty-space")!.How);
        Assert.Contains("off by default", ProbeHelp.Of("loadability.missing-assets")!.How);
        Assert.Contains("any object with such a part", ProbeHelp.Of("environment.lighting")!.How);
    }

    [Fact]
    public void Every_check_on_the_channel_offers_its_help_on_a_right_click()
    {
        // the Advanced tiles are gone (the owner's ruling, decisions row 185): a tube's right-click opens the same help
        Exception? failed = null; var without = new List<string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var plan = new Launcher().Planned();
                PipelineView.Show(ScanPipeline.Ready(plan), "the mod", _ => null);
                foreach (var p in plan)
                {
                    var menu = PipelineView.MenuOf(p.Id);
                    var help = menu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == "About this check");
                    if (help is null) { without.Add(p.Id); continue; }
                    PipelineView.Prepare(menu!);
                    if (!help.IsEnabled) without.Add(p.Id);
                }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the channel did not build: " + failed);
        Assert.True(without.Count == 0, "checks without help on their tube: " + string.Join(", ", without));
    }

    /// <summary>B22 (item 33's mark): a held-back check that ran says "not validated" on its line and gives its reason in the
    /// tooltip; the same check that did not run (it cannot be checked yet) says neither.</summary>
    [Fact]
    public void Only_a_held_back_check_that_ran_is_marked_not_validated()
    {
        Exception? failed = null; string? ran = null, unsupported = null; object? ranTip = null, unsupportedTip = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                string Text(ListBoxItem i) => string.Concat(Descendants(i).OfType<System.Windows.Documents.Run>().Select(r => r.Text)) is { Length: > 0 } t ? t : ((TextBlock)i.Content).Text;
                var r = Shell.CheckItem(new CheckStatus("environment.occlusion", "ran", 2, null)); ran = Text(r); ranTip = r.ToolTip;
                var u = Shell.CheckItem(new CheckStatus("environment.occlusion", "unsupported", null, "no natural-defect occlusion detector exists to adapt."));
                unsupported = Text(u); unsupportedTip = u.ToolTip;
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "a check line did not build: " + failed);
        Assert.NotNull(PipelineView.HeldNote("environment.occlusion"));
        Assert.Contains(" · " + ReviewList.NotValidatedMark, ran);
        Assert.StartsWith(PipelineView.HeldNote("environment.occlusion")!, ranTip as string ?? "");
        Assert.DoesNotContain(ReviewList.NotValidatedMark, unsupported);
        Assert.Equal("No natural-defect occlusion detector exists to adapt.", unsupportedTip);
    }

    [Fact]
    public void A_probe_check_line_on_the_Findings_tab_carries_a_help_button_and_other_checks_do_not()
    {
        Exception? failed = null; string? probeText = null; object? probeTag = null; object? otherContent = null; int otherButtons = -1;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var probe = Shell.CheckItem(new CheckStatus("geometry.object-overlap", "ran", 3, null));
                probeText = string.Concat(Descendants(probe).OfType<System.Windows.Documents.Run>().Select(r => r.Text));
                // CORRECTED (correction 15): the "?" ends the line, after the check's state
                probeTag = ((probe.Content as TextBlock)?.Inlines.LastOrDefault() as System.Windows.Documents.InlineUIContainer)?.Child is Button { Content: "?" } b ? b.Tag : null;
                var other = Shell.CheckItem(new CheckStatus("records.no-such-check", "blocked", null, "it needs the game running") { Execution = "blocked(tool-missing)" });
                otherContent = other.Content is TextBlock ot ? ot.Text : other.Content;
                otherButtons = Descendants(other).OfType<Button>().Count();
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "a check line did not build: " + failed);
        // CORRECTED (r12, defect 4): the check is named in words (ProbeNames), its state in plain words, and the line wraps
        // CORRECTED (item 27): a check that ran says how many it found in a word or two; the counts are its tooltip
        Assert.Contains("Overlapping objects: 3 to review", probeText);   // R64: the tube's word
        Assert.Equal("geometry.object-overlap", probeTag);
        // the owner's rule (2026-12-01): what happened and what to try, in the page's own sentence for the scan's reason
        Assert.Equal("Records: No Such Check: found no program to run: " + CheckEnds.For("blocked(tool-missing)", "Records: No Such Check").Sentence, otherContent);
        Assert.Equal(0, otherButtons);
    }

    /// <summary>r12, defect 4: the Other issues list. Each check line names the check in words and says its state plainly;
    /// red (salmon, the window's colour for something to act on) only when a check that was asked for did not give its
    /// result (refused, blocked, no result, failed); a check that does not apply, is not built or is a manual step is grey,
    /// as a check that ran. Every line, and every row, wraps at the list's width instead of running off its edge.</summary>
    [Fact]
    public void Other_issues_lines_name_the_check_in_words_wrap_and_are_red_only_when_something_must_be_done()
    {
        Exception? failed = null;
        var seen = new List<(string Text, Brush Fore, TextWrapping Wrap)>();
        var tips = new List<object?>(); Visibility? detailShown = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                foreach (var c in new[]
                {
                    new CheckStatus("geometry.bos-overlay", "not-applicable", null, "the configuration lists no overlay (BOS ini) files."),
                    new CheckStatus("environment.occlusion", "unsupported", null, "no natural-defect occlusion detector exists to adapt."),
                    new CheckStatus("environment.generated-output-regeneration", "manual", null, "after a load order change, generate LOD, occlusion and patcher output again yourself (for example with DynDOLOD or Synthesis); SkyWright does not run those tools."),
                    new CheckStatus("geometry.object-overlap", "blocked", null, "it needs the game running") { Execution = "blocked(tool-missing)" },
                    new CheckStatus("geometry.object-overlap", "rejected", null, "exit-nonzero: the emit has no rows") { Execution = "rejected(exit-nonzero)" },
                })
                {
                    var item = Shell.CheckItem(c);
                    var tb = item.Content as TextBlock ?? throw new InvalidOperationException($"{c.CheckId} {c.State}: the line is not a wrapping text block");
                    var text = tb.Inlines.Count > 0 ? string.Concat(Descendants(item).OfType<System.Windows.Documents.Run>().Select(r => r.Text)) : tb.Text;
                    seen.Add((text, item.Foreground, tb.TextWrapping));
                    tips.Add(item.ToolTip);
                }
                var row = new FindingRow("geometry.navmesh-ownership", "NAV-GROUND", "Clockwork.esp", "Mod.esp", new string('x', 300), "100F4B:Skyrim.esm", null, "no cell", "finding", "id");
                var ri = Shell.FindingItem(new RankedFinding(183, row, true, "new on this arm", 0), manual: true, number: 4);
                // CORRECTED (item 28): the row names what takes part; its toggle shows the whole sentence under it, closed at first
                var body = (StackPanel)ri.Content; var label = (TextBlock)((DockPanel)body.Children[0]).Children[1]; var detail = (TextBlock)body.Children[1];
                seen.Add((label.Text, ri.Foreground, label.TextWrapping));
                seen.Add((detail.Text, ri.Foreground, detail.TextWrapping));
                detailShown = detail.Visibility;
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "a line did not build: " + failed);
        // CORRECTED (item 27): a line that needs nothing done says its state in a few words; why is its tooltip
        Assert.Equal("Base Object Swapper swaps: does not apply here", seen[0].Text);
        Assert.Equal("The configuration lists no overlay (BOS ini) files.", tips[0]);
        Assert.Equal("Wrongly hidden objects (experimental): cannot be checked yet", seen[1].Text);
        Assert.Equal("No natural-defect occlusion detector exists to adapt.", tips[1]);
        Assert.Equal("Generated files to rebuild: a step done by hand", seen[2].Text);
        // data/check-registry.json's unsupportedReason, the sentence a real scan shows (correction 8: the made-up
        // "outside the controller's scope" this test used to draw is in no live data)
        Assert.Equal("After a load order change, generate LOD, occlusion and patcher output again yourself (for example with DynDOLOD or Synthesis); SkyWright does not run those tools.", tips[2]);
        // a line to act on keeps its whole sentence (what went wrong and what to try) and has no tooltip
        Assert.Null(tips[3]); Assert.Null(tips[4]);
        Assert.Equal("Overlapping objects: found no program to run: \"Overlapping objects\" could not run because its program is missing from this SkyWright folder. Reinstall SkyWright (or rebuild it, if you built it yourself), then check again.", seen[3].Text);
        Assert.StartsWith("Overlapping objects: ended with an error: \"Overlapping objects\" ended with an error, so it has no result.", seen[4].Text);
        Assert.Equal(new[] { Brushes.DarkGray, Brushes.DarkGray, Brushes.DarkGray, Brushes.Salmon, Brushes.Salmon }, seen.Take(5).Select(x => x.Fore));
        Assert.All(seen, x => Assert.Equal(TextWrapping.Wrap, x.Wrap));
        // correction 13: the row's number is its place in its section, not its overall rank
        Assert.Equal("4. 100F4B:Skyrim.esm  ·  Clockwork.esp / Mod.esp", seen[5].Text);
        Assert.StartsWith("xxx", seen[6].Text);   // correction 14: the detail does not repeat the row's number
        Assert.Equal(Visibility.Collapsed, detailShown);
    }

    [Fact]
    public void A_probe_with_no_help_says_so_in_the_popup()
    {
        string? said = null;
        ShellCollection.Ui.Value.Invoke(() => said = string.Join(" | ", Descendants(ProbeHelpPopup.Content("geometry.no-such-probe")).OfType<TextBlock>().Select(t => t.Text)));
        Assert.Contains(ProbeHelp.Missing, said);
        Assert.DoesNotContain("How it works", said);
    }

    [Fact]
    public void The_help_text_is_not_bold_under_a_bold_button()
    {
        // the popup inherits from the bold "?" it is placed on; its body text keeps the normal weight
        var weights = new List<FontWeight>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var face = ProbeHelpPopup.Content("geometry.object-overlap");
            var holder = new Border { Child = face };
            holder.SetValue(System.Windows.Documents.TextElement.FontWeightProperty, FontWeights.Bold);
            weights.AddRange(Descendants(face).OfType<TextBlock>().Where(t => t.Text.Length > 60).Select(t => t.FontWeight));
        });
        Assert.NotEmpty(weights);
        Assert.All(weights, w => Assert.Equal(FontWeights.Normal, w));
    }

    [Fact]
    public void One_popup_is_open_at_a_time_and_Esc_or_close_shuts_it()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var a = ProbeHelpPopup.Button("geometry.object-overlap");
                var b = ProbeHelpPopup.Button("environment.land-seams");
                var host = new StackPanel(); host.Children.Add(a); host.Children.Add(b);
                var w = new Window { Content = host, Width = 300, Height = 200, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -2000, Top = -2000, ShowActivated = false };
                w.Show();
                try
                {
                    ProbeHelpPopup.Show("geometry.object-overlap", a);
                    Assert.Equal("geometry.object-overlap", ProbeHelpPopup.OpenId);
                    ProbeHelpPopup.Show("environment.land-seams", b);
                    Assert.Equal("environment.land-seams", ProbeHelpPopup.OpenId);
                    ProbeHelpPopup.Close();
                    Assert.Null(ProbeHelpPopup.OpenId);
                    // Esc on the popup's face closes it the same way
                    var closed = false;
                    var face = ProbeHelpPopup.Content("environment.land-seams", () => closed = true);
                    var esc = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                    face.RaiseEvent(esc);
                    Assert.True(closed, "Esc did not close the help");
                }
                finally { ProbeHelpPopup.Close(); w.Close(); }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the popup did not behave: " + failed);
    }

    /// <summary>Each probe's popup face drawn offscreen; with WB_HELP_RENDER_DIR set, each is written there as a PNG.</summary>
    [Fact, Trait("tier", "render")]
    public void Every_popup_draws_its_text_inside_its_frame()
    {
        Exception? failed = null; var clipped = new List<string>();
        var dir = Environment.GetEnvironmentVariable("WB_HELP_RENDER_DIR");
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                foreach (var c in Probes())
                {
                    var face = ProbeHelpPopup.Content(c.Id);
                    var method = Assert.Single(Descendants(face).OfType<Expander>());
                    Assert.False(method.IsExpanded);
                    method.IsExpanded = true;
                    var host = new Border { Background = Theme.Brush(Theme.Back), Padding = new Thickness(10), Child = face };
                    host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var size = host.DesiredSize;
                    host.Arrange(new Rect(size)); host.UpdateLayout();
                    // the scrolling body holds the text: wrapped to the frame's width, never wider
                    var scroll = Descendants(face).OfType<ScrollViewer>().Single();
                    if (scroll.ExtentWidth > scroll.ViewportWidth + 0.5) clipped.Add(c.Id);
                    if (dir is { Length: > 0 })
                    {
                        var bmp = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
                        bmp.Render(host);
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                        Directory.CreateDirectory(dir);
                        using var fs = File.Create(Path.Combine(dir, "help-" + c.Id + ".png")); enc.Save(fs);
                    }
                }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "a popup did not draw: " + failed);
        Assert.True(clipped.Count == 0, "help text wider than its frame: " + string.Join(", ", clipped));
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
