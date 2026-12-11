using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench;
using Xunit;
using Xunit.Abstractions;
using static WorkbenchTests.W1fListAndCountTests;
using static WorkbenchTests.W1gProofTests;

namespace WorkbenchTests;

/// <summary>W1i: how the In the world list's lines look (never what it lists or counts), on the W1g and W1h made-up bundles
/// (<see cref="W1gStandIns"/>) and on a copy of the owner's scan, read through the app's real reader and drawn by the
/// window's own fill. Expected lines are written out by hand from what each stand-in holds.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1iDisplayTests
{
    readonly ITestOutputHelper _out;
    public W1iDisplayTests(ITestOutputHelper output) => _out = output;

    static ListBox ListOf(string field) => (ListBox)typeof(Shell).GetField(field, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    /// <summary>How each drawn row or other issue of a list looks, by identity: its weight and whether it is greyed.</summary>
    internal static Dictionary<string, (FontWeight Weight, bool Grey)> Looks(string list, Action fill)
    {
        var got = new Dictionary<string, (FontWeight, bool)>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            fill();
            foreach (var i in ListOf(list).Items.OfType<ListBoxItem>())
            {
                bool grey = ReferenceEquals(i.ReadLocalValue(Control.ForegroundProperty), Brushes.DarkGray);
                switch (i.Tag)
                {
                    case RankedRow r: got[RowId(r.Row)] = (i.FontWeight, grey); break;
                    case RankedFinding f: got[FindingId(f.Row)] = (i.FontWeight, grey); break;
                }
            }
        });
        return got;
    }

    static Dictionary<string, (FontWeight Weight, bool Grey)> World(bool decided, bool places) =>
        Looks("ConflictList", () => { Shell.ShowAll = false; Shell.ShowDecided = decided; Shell.ShowFindingsOnly = places; Shell.FillConflicts(); });

    static Dictionary<string, (FontWeight Weight, bool Grey)> OtherIssues() => Looks("FindingList", Shell.FillFindings);

    /// <summary>Rule 1 on a stand-in: each other issue <paramref name="want"/> names (by identity) is drawn In the world once,
    /// semi-bold and not grey, as the Other issues tab draws it; every other issue drawn In the world is in the weight the
    /// Other issues tab gives it; and the rows in <paramref name="rowsBold"/> keep their semi-bold.</summary>
    void Weight(string scan, ReportMode mode, string[] want, string[] rowsBold)
    {
        var wrong = new List<string>();
        OnScan(scan, mode, (_, _) =>
        {
            var world = World(false, true);
            var other = OtherIssues();
            _out.WriteLine($"{scan} {mode}: In the world " + string.Join("; ", world.Select(kv => $"{kv.Key} {kv.Value.Weight}{(kv.Value.Grey ? " grey" : "")}")));
            foreach (var id in want)
            {
                if (!world.TryGetValue(id, out var w)) { wrong.Add($"{id} is not drawn In the world"); continue; }
                if (w.Weight != FontWeights.SemiBold || w.Grey) wrong.Add($"{id} is drawn In the world {w.Weight}{(w.Grey ? ", grey" : "")}, expected SemiBold, not grey");
                if (!other.TryGetValue(id, out var o)) wrong.Add($"{id} is not drawn on Other issues");
                else if (o.Weight != FontWeights.SemiBold) wrong.Add($"{id} is drawn on Other issues {o.Weight}, expected SemiBold");
            }
            foreach (var (id, w) in world.Where(kv => kv.Key.StartsWith("finding ", StringComparison.Ordinal)))
                if (other.TryGetValue(id, out var o) && o.Weight != w.Weight) wrong.Add($"{id}: In the world {w.Weight}, Other issues {o.Weight}");
            foreach (var id in rowsBold)
                if (!world.TryGetValue(id, out var w) || w.Weight != FontWeights.SemiBold) wrong.Add($"the row {id} is not drawn SemiBold In the world");
        });
        Assert.True(wrong.Count == 0, $"W1i rule 1, {scan}, {mode}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>Rule 1, the owner's example (W1g, <c>q23-mixed</c>) under "Everything": the mod's own overlap row stays
    /// semi-bold (it is the mod's), and the clash after a switch, crediting the vanilla object to Third.esp, which was plain
    /// grey, is semi-bold as on the Other issues tab. Under "Only conflicts with my load order" (places shown) too.</summary>
    [Fact]
    public void W1i_rule_1_the_clash_after_a_switch_is_bold_beside_the_mods_own_row()
    {
        Weight("standin:q23-mixed", ReportMode.Everything, new[] { F + "000801:s.esp|012345:skyrim.esm" }, new[] { "row overlap|000801:s.esp|012345:skyrim.esm" });
        Weight("standin:q23-mixed", ReportMode.LoadOrder, new[] { F + "000801:s.esp|012345:skyrim.esm" }, Array.Empty<string>());
    }

    /// <summary>Rule 1, Codex Q23 case 1 (W1g, <c>q23-standalone</c>): the only clash, a switch-on row between C.esp and D.esp
    /// that appears only with S, is semi-bold on both tabs.</summary>
    [Fact]
    public void W1i_rule_1_a_clash_that_only_appears_with_the_mod_is_bold_on_both_tabs()
        => Weight("standin:q23-standalone", ReportMode.LoadOrder, new[] { F + "000800:c.esp|000800:d.esp" }, Array.Empty<string>());

    /// <summary>Rule 1, W1h's folded case (<c>q26-folded</c>): the 20 switch-on rows drawn before the fold, each a clash, are
    /// semi-bold.</summary>
    [Fact]
    public void W1i_rule_1_folded_other_issues_drawn_are_bold()
        => Weight("standin:q26-folded", ReportMode.LoadOrder,
                  Enumerable.Range(0x80, 20).Select(i => F + $"000800:d.esp|0008{i:x2}:c.esp").ToArray(), Array.Empty<string>());

    /// <summary>Rule 1 on a copy of the owner's run copy (WB_RUNCOPY_BUNDLE): every other issue drawn In the world, places shown,
    /// is in the weight the Other issues tab draws it, and each one that is a clash with the load order (the "Clashes after a
    /// switch" line among them) is semi-bold and not grey. Gated: the run copy is not committed.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void W1i_rule_1_on_the_owners_run_copy()
    {
        var wrong = new List<string>();
        OnScan("runcopy", ReportMode.LoadOrder, (_, _) =>
        {
            var world = World(false, true);
            var other = OtherIssues();
            var clashes = Shell.Findings.Where(f => f.Row.Standing == RowScope.Conflict).Select(f => FindingId(f.Row)).ToHashSet();
            var drawn = world.Where(kv => kv.Key.StartsWith("finding ", StringComparison.Ordinal)).ToList();
            _out.WriteLine("run copy, other issues In the world: " + string.Join("; ", drawn.Select(kv => $"{kv.Key} {kv.Value.Weight}{(kv.Value.Grey ? " grey" : "")}")));
            if (!drawn.Any(kv => clashes.Contains(kv.Key))) wrong.Add("no other issue that is a clash is drawn In the world");
            foreach (var (id, w) in drawn)
            {
                if (other.TryGetValue(id, out var o) && o.Weight != w.Weight) wrong.Add($"{id}: In the world {w.Weight}, Other issues {o.Weight}");
                if (clashes.Contains(id) && (w.Weight != FontWeights.SemiBold || w.Grey)) wrong.Add($"{id}, a clash, is drawn {w.Weight}{(w.Grey ? ", grey" : "")}");
            }
        });
        Assert.True(wrong.Count == 0, "W1i rule 1, the owner's run copy:\n  " + string.Join("\n  ", wrong));
    }

    const string With = " · clashes with ";

    /// <summary>Rule 2's property on any drawing: every line of the mod's clash with the load order names, in its words, a
    /// plugin outside the mod and its masters (the scan's own trusted set); no other line carries the words.</summary>
    static List<string> ClashLinesNameTheirPlugin(Seen s)
    {
        var wrong = new List<string>();
        var trusted = Shell.Bundle!.Scope!.Trusted;
        var rows = Shell.Ranked.Select(r => (Id: RowId(r.Row), r.Row.Standing, Parties: ScanScope.Parties(r.Row)))
            .Concat(Shell.Findings.Select(f => (Id: FindingId(f.Row), f.Row.Standing, Parties: ScanScope.Parties(f.Row))))
            .GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var (id, line) in s.Tagged)
        {
            var (_, st, parties) = rows[id];
            var first = line.Split('\n')[0];
            if (st != RowScope.Conflict) { if (first.Contains(With, StringComparison.Ordinal)) wrong.Add($"{id} ({st}) carries the words: {first.Trim()}"); continue; }
            var outside = parties.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => ScanScope.PluginOf(p!)).Where(p => !trusted.Contains(p)).Distinct().ToList();
            if (!outside.Any(p => first.Contains(p, StringComparison.OrdinalIgnoreCase)))
                wrong.Add($"{id}, a clash, names none of its parties outside the mod and its masters ({string.Join(", ", outside)}): {first.Trim()}");
        }
        return wrong;
    }

    /// <summary>Rule 2 on a stand-in: the lines whose identity is in <paramref name="words"/> carry those words after their
    /// objects, last or before a tag such as " · also after a switch" (by hand);
    /// every other drawn line carries none; and the property above holds.</summary>
    void Words(string scan, ReportMode mode, Dictionary<string, string> words)
    {
        var wrong = new List<string>();
        OnScan(scan, mode, (_, _) =>
        {
            var s = Draw(false, false, true);
            _out.WriteLine($"{scan} {mode}:\n  " + string.Join("\n  ", s.Tagged.Select(t => $"{t.Id}: {t.Line.Trim()}")));
            foreach (var (id, line) in s.Tagged)
            {
                var first = line.Split('\n')[0];
                if (words.TryGetValue(id, out var w)) { if (!first.EndsWith(w, StringComparison.Ordinal) && !first.Contains(w + " · ", StringComparison.Ordinal)) wrong.Add($"{id}: \"{first.Trim()}\" does not carry \"{w}\" after its objects"); }
                else if (first.Contains(With, StringComparison.Ordinal)) wrong.Add($"{id}: \"{first.Trim()}\" carries the words");
            }
            foreach (var id in words.Keys.Where(k => !s.Tagged.Any(t => t.Id == k))) wrong.Add($"{id} is not drawn");
            wrong.AddRange(ClashLinesNameTheirPlugin(s));
        });
        Assert.True(wrong.Count == 0, $"W1i rule 2, {scan}, {mode}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>Rule 2, the owner's example (W1g, <c>q23-mixed</c>): the clash after a switch names S.esp's and Skyrim.esm's
    /// objects; Third.esp, whose change of the vanilla object makes it a clash, is named at its end: " · clashes with
    /// Third.esp". The mod's own overlap row beside it (under "Everything") has no such words.</summary>
    [Fact]
    public void W1i_rule_2_the_clash_after_a_switch_names_third_esp()
    {
        var want = new Dictionary<string, string> { [F + "000801:s.esp|012345:skyrim.esm"] = With + "Third.esp" };
        Words("standin:q23-mixed", ReportMode.Everything, want);
        Words("standin:q23-mixed", ReportMode.LoadOrder, want);
    }

    /// <summary>Rule 2, W1h (<c>q26-reversed</c>): the clash is the object overlap row, Third.esp's side against S.esp, on S.esp's
    /// and Skyrim.esm's objects: it says " · clashes with Third.esp" (under "Everything" before " · also after a switch", the
    /// own switch-on row it holds); that own row is never drawn with the words. On <c>q23-standalone</c> the clash names both its plugins (C.esp, D.esp): no words.</summary>
    [Fact]
    public void W1i_rule_2_words_only_where_the_line_misses_the_plugin()
    {
        Words("standin:q26-reversed", ReportMode.Everything, new() { ["row overlap|000801:s.esp|012345:skyrim.esm"] = With + "Third.esp" });
        Words("standin:q26-reversed", ReportMode.LoadOrder, new() { ["row overlap|000801:s.esp|012345:skyrim.esm"] = With + "Third.esp" });
        Words("standin:q23-standalone", ReportMode.LoadOrder, new());
        Words("standin:merged", ReportMode.Everything, new());
    }

    /// <summary>Rule 2 on a copy of the owner's run copy (WB_RUNCOPY_BUNDLE), both choices: every clash line names a plugin
    /// outside the mod and its masters, no other line carries the words; the lines that gained them are written to the test's
    /// output. Gated: the run copy is not committed.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void W1i_rule_2_on_the_owners_run_copy()
    {
        var wrong = new List<string>();
        foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            OnScan("runcopy", mode, (_, _) =>
            {
                var s = Draw(false, false, true);
                _out.WriteLine($"run copy {mode}, lines with the words:\n  " + string.Join("\n  ", s.Tagged.Where(t => t.Line.Contains(With, StringComparison.Ordinal)).Select(t => $"{t.Id}: {t.Line.Trim()}")));
                _out.WriteLine($"run copy {mode}, every line:\n  " + string.Join("\n  ", s.Tagged.Select(t => $"{t.Id}: {t.Line.Trim()}")));
                wrong.AddRange(ClashLinesNameTheirPlugin(s).Select(w => $"{mode}: {w}"));
            });
        Assert.True(wrong.Count == 0, "W1i rule 2, the owner's run copy:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>The words " · clashes with …" a line carries, up to the next " · " tag or the line's end; null with none.</summary>
    static string? ClashWords(string line)
    {
        int i = line.IndexOf(With, StringComparison.Ordinal);
        if (i < 0) return null;
        int end = line.IndexOf(" · ", i + With.Length, StringComparison.Ordinal);
        return end < 0 ? line[i..] : line[i..end];
    }

    /// <summary>Each other issue's line on the Other issues tab, by identity: the row's words as drawn (its label, not the
    /// details under its toggle).</summary>
    static Dictionary<string, string> OtherIssueLines()
    {
        var got = new Dictionary<string, string>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            Shell.FillFindings();
            foreach (var i in ListOf("FindingList").Items.OfType<ListBoxItem>())
                if (i.Tag is RankedFinding f && i.Content is StackPanel body && body.Children.OfType<DockPanel>().FirstOrDefault() is { } head
                    && head.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
                    got[FindingId(f.Row)] = label.Text;
        });
        return got;
    }

    /// <summary>RW1i-4 and RW1i-2 on a stand-in: every other issue drawn on both tabs carries the same clash words on each (the
    /// one owner, <see cref="Shell.ClashWith(RankedFinding, string)"/>), and the lines in <paramref name="want"/> carry those
    /// words (written out by hand); every other line carries none.</summary>
    void BothTabs(string scan, ReportMode mode, Dictionary<string, string> want)
    {
        var wrong = new List<string>();
        OnScan(scan, mode, (_, _) =>
        {
            var world = Draw(false, false, true).Tagged.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().Line.Split('\n')[0]);
            var other = OtherIssueLines();
            _out.WriteLine($"{scan} {mode}, Other issues:\n  " + string.Join("\n  ", other.Select(kv => $"{kv.Key}: {kv.Value}")));
            _out.WriteLine($"{scan} {mode}, In the world:\n  " + string.Join("\n  ", world.Select(kv => $"{kv.Key}: {kv.Value.Trim()}")));
            if (other.Count == 0) wrong.Add("the fixture: no other issue is drawn on Other issues");
            foreach (var (id, line) in other)
            {
                var said = ClashWords(line);
                if (want.TryGetValue(id, out var w) ? said != w : said is not null) wrong.Add($"Other issues, {id}: \"{line}\" carries \"{said}\", expected \"{(want.TryGetValue(id, out var x) ? x : null)}\"");
                if (world.TryGetValue(id, out var wl) && ClashWords(wl) != said) wrong.Add($"{id}: In the world \"{wl.Trim()}\", Other issues \"{line}\": the words differ");
            }
            foreach (var id in want.Keys.Where(k => !other.ContainsKey(k))) wrong.Add($"{id} is not drawn on Other issues");
        });
        Assert.True(wrong.Count == 0, $"RW1i-4, {scan}, {mode}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>RW1i-4, the owner's example (<c>q23-mixed</c>), both choices: the clash after a switch reads " · clashes with
    /// Third.esp" on Other issues as In the world.</summary>
    [Fact]
    public void RW1i_4_the_clash_words_are_the_same_on_both_tabs()
    {
        var want = new Dictionary<string, string> { [F + "000801:s.esp|012345:skyrim.esm"] = With + "Third.esp" };
        BothTabs("standin:q23-mixed", ReportMode.Everything, want);
        BothTabs("standin:q23-mixed", ReportMode.LoadOrder, want);
        // a clash whose line names both its plugins: no words on either tab
        BothTabs("standin:q23-standalone", ReportMode.LoadOrder, new());
    }

    /// <summary>RW1i-2, two plugins outside the mod (<c>k1-two-outside</c>): the switch-on row's sides are Third.esp and C.esp,
    /// its objects S.esp's and Skyrim.esm's; both tabs say " · clashes with Third.esp and C.esp", in the row's order.</summary>
    [Fact]
    public void RW1i_2_two_plugins_outside_the_mod_are_both_named_on_both_tabs()
        => BothTabs("standin:k1-two-outside", ReportMode.LoadOrder,
                    new() { [F + "000801:s.esp|012345:skyrim.esm"] = With + "Third.esp and C.esp" });

    /// <summary>The In the world list's place headings as drawn: the heading's whole text (its runs; TextBlock.Text keeps
    /// only the first), the grey words beside it (the runs
    /// after the first, each checked to be drawn grey, not bold), its tooltip, and whether a row, other issue or fold is drawn
    /// under it before the next heading.</summary>
    static List<(string Text, string? Grey, string Tip, bool Under)> Headings(bool decided, bool places)
    {
        var got = new List<(string, string?, string, bool)>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            Shell.ShowAll = false; Shell.ShowDecided = decided; Shell.ShowFindingsOnly = places;
            Shell.FillConflicts();
            var items = ListOf("ConflictList").Items.OfType<ListBoxItem>().ToList();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Tag is not Scene) continue;
                var t = (TextBlock)items[i].Content;
                var runs = t.Inlines.OfType<System.Windows.Documents.Run>().ToList();
                string? grey = null;
                foreach (var r in runs.Skip(1))
                {
                    Assert.True(ReferenceEquals(r.Foreground, Brushes.DarkGray) && r.FontWeight == FontWeights.Normal, $"the words beside {runs[0].Text} are not drawn grey and plain");
                    grey += r.Text;
                }
                bool under = false;
                for (int j = i + 1; j < items.Count && items[j].Tag is not Scene; j++) under |= items[j].Tag is RankedRow or RankedFinding or FoldTag;
                got.Add((string.Concat(runs.Select(r => r.Text)), grey, items[i].ToolTip as string ?? "", under));
            }
        });
        return got;
    }

    /// <summary>W1i-3 on a stand-in: with the rows <paramref name="mark"/> picks marked intended and hidden, the place
    /// <paramref name="place"/> keeps its heading and its tooltip; when nothing is drawn under it (<paramref name="empty"/>) the
    /// heading has, beside it in grey, <paramref name="note"/>, and when lines are still drawn under it, no words; with places
    /// with only other issues hidden and shown. With the marked rows shown again, no heading has the words.</summary>
    void HiddenWords(string scan, string place, Func<RankedRow, bool> mark, bool empty, string note, string tipHidden)
    {
        var wrong = new List<string>();
        OnScan(scan, ReportMode.LoadOrder, (work, _) =>
        {
            var marked = Shell.Ranked.Where(mark).ToList();
            if (marked.Count == 0) wrong.Add("the fixture: no row to mark");
            MarkIntended(work, marked);
            foreach (bool places in new[] { false, true })
            {
                var hs = Headings(false, places);
                _out.WriteLine($"{scan}, places {(places ? "shown" : "hidden")}:\n  " + string.Join("\n  ", hs.Select(h => $"{h.Text} | grey: {h.Grey} | under: {h.Under} | tip: {h.Tip}")));
                var at = hs.Where(h => h.Text.StartsWith(place, StringComparison.Ordinal)).ToList();
                if (at.Count != 1) { wrong.Add($"places {(places ? "shown" : "hidden")}: {place} is drawn {at.Count} times"); continue; }
                var h = at[0];
                if (!h.Tip.Contains(tipHidden, StringComparison.Ordinal)) wrong.Add($"{place}'s tooltip lost \"{tipHidden}\": {h.Tip}");
                if (h.Under == empty) wrong.Add($"the fixture: {place} has {(h.Under ? "a line" : "no line")} under it");
                string? want = empty ? " · " + note : null;
                if (h.Grey != want) wrong.Add($"places {(places ? "shown" : "hidden")}: {place} has beside it \"{h.Grey}\", expected \"{want}\"");
                if (h.Text != place + (want ?? "")) wrong.Add($"the heading reads \"{h.Text}\"");
                foreach (var other in hs.Where(x => x.Grey is not null && !x.Text.StartsWith(place, StringComparison.Ordinal)))
                    if (other.Under) wrong.Add($"{other.Text} has the words with a line under it");
            }
            foreach (var h in Headings(true, true).Where(h => h.Grey is not null)) wrong.Add($"intended shown: {h.Text} still has the words");
        });
        Assert.True(wrong.Count == 0, $"W1i-3, {scan}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>W1i-3, the case of the pictures (W1g, <c>merged</c>, on w1d-scan): C.esp x D.esp, the only row in
    /// WhiterunBreezehome under "Only conflicts with my load order", marked intended: the heading stays, its tooltip still says
    /// "1 hidden (decided intentional)", and beside it in grey: "· 1 clash marked as intended, hidden".</summary>
    [Fact]
    public void W1i_3_a_place_whose_rows_are_all_marked_intended_says_so_beside_its_heading()
        => HiddenWords("standin:merged", "WhiterunBreezehome", r => RowId(r.Row) == "row overlap|000800:c.esp|000800:d.esp",
                       empty: true, "1 clash marked as intended, hidden", "1 hidden (decided intentional)");

    /// <summary>W1i-3, W1h (<c>q26-hosts</c>): one of the Sleeping Giant Inn's two clash rows marked intended: a line is still
    /// drawn under the place, so its heading has no words beside it (its tooltip says 1 hidden).</summary>
    [Fact]
    public void W1i_3_a_place_with_lines_and_hidden_rows_is_unchanged()
        => HiddenWords("standin:q26-hosts", "RiverwoodSleepingGiantInn", r => r.Row.Standing == RowScope.Conflict && r.Rank == Shell.Ranked.Where(x => x.Row.Standing == RowScope.Conflict).Min(x => x.Rank),
                       empty: false, "", "1 hidden (decided intentional)");
}
