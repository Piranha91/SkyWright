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

    /// <summary>The In the world list as drawn, each line with what it is: a place's heading ("place"), a row, an other issue,
    /// a fold, or any other line ("line").</summary>
    internal static List<(string Kind, string Text)> Drawn(bool decided, bool places)
    {
        var got = new List<(string, string)>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            Shell.ShowAll = false; Shell.ShowDecided = decided; Shell.ShowFindingsOnly = places;
            Opened.Clear();
            Shell.FillConflicts();
            foreach (var i in ListOf("ConflictList").Items.OfType<ListBoxItem>())
                got.Add((i.Tag switch { Scene => "place", RankedRow => "row", RankedFinding => "finding", FoldTag => "fold", _ => "line" },
                         i.Content switch { TextBlock t => t.Text, var c => c?.ToString() ?? "" }));
        });
        return got;
    }

    /// <summary>Rule 3: the headings drawn with no row, other issue or fold under them before the next heading or the list's end.</summary>
    static List<string> EmptyHeadings(List<(string Kind, string Text)> drawn)
    {
        var empty = new List<string>();
        for (int i = 0; i < drawn.Count; i++)
        {
            if (drawn[i].Kind != "place") continue;
            int j = i + 1;
            bool under = false;
            for (; j < drawn.Count && drawn[j].Kind != "place"; j++) under |= drawn[j].Kind is "row" or "finding" or "fold";
            if (!under) empty.Add(drawn[i].Text);
        }
        return empty;
    }

    /// <summary>Rule 3 on a stand-in: with the rows in <paramref name="mark"/> marked intended and hidden, the place
    /// <paramref name="place"/> has nothing left to draw: its heading is not drawn, with places with only other issues hidden
    /// and shown; no heading anywhere is drawn empty; with the marked rows shown again the heading is back.</summary>
    void NoEmptyHeading(string scan, ReportMode mode, string place, Func<RankedRow, bool> mark)
    {
        var wrong = new List<string>();
        OnScan(scan, mode, (work, _) =>
        {
            var before = Drawn(false, true);
            if (!before.Any(d => d.Kind == "place" && d.Text == place)) wrong.Add($"the fixture: {place} is not drawn before any row is marked");
            var marked = Shell.Ranked.Where(mark).ToList();
            if (marked.Count == 0) wrong.Add("the fixture: no row to mark");
            MarkIntended(work, marked);
            foreach (bool places in new[] { false, true })
            {
                var drawn = Drawn(false, places);
                _out.WriteLine($"{scan} {mode}, places {(places ? "shown" : "hidden")}:\n  " + string.Join("\n  ", drawn.Select(d => $"[{d.Kind}] {d.Text}")));
                foreach (var e in EmptyHeadings(drawn)) wrong.Add($"places {(places ? "shown" : "hidden")}: the heading {e} is drawn with nothing under it");
                if (drawn.Any(d => d.Kind == "place" && d.Text == place)) wrong.Add($"places {(places ? "shown" : "hidden")}: {place} is drawn, though its rows are hidden as intended");
            }
            var shown = Drawn(true, true);
            if (!shown.Any(d => d.Kind == "place" && d.Text == place)) wrong.Add($"intended shown: {place} is not drawn");
        });
        Assert.True(wrong.Count == 0, $"W1i rule 3, {scan}, {mode}:\n  " + string.Join("\n  ", wrong));
    }

    /// <summary>Rule 3, the case of the pictures (W1g, <c>merged</c>, on w1d-scan): C.esp x D.esp, the only row in
    /// WhiterunBreezehome under "Only conflicts with my load order" (it holds the switch-on row of the same pair; S's own row
    /// there is not listed in this choice), marked intended: WhiterunBreezehome has no heading.</summary>
    [Fact]
    public void W1i_rule_3_a_place_whose_rows_are_all_marked_intended_has_no_heading()
        => NoEmptyHeading("standin:merged", ReportMode.LoadOrder, "WhiterunBreezehome", r => RowId(r.Row) == "row overlap|000800:c.esp|000800:d.esp");

    /// <summary>Rule 3, W1h (<c>q26-hosts</c>): the two clash rows in the Sleeping Giant Inn marked intended under "Only
    /// conflicts with my load order" (the switch-on row is held by the first of them; the own row is not listed): the place
    /// has no heading.</summary>
    [Fact]
    public void W1i_rule_3_a_place_whose_clashes_and_held_rows_are_hidden_has_no_heading()
        => NoEmptyHeading("standin:q26-hosts", ReportMode.LoadOrder, "RiverwoodSleepingGiantInn", r => r.Row.Standing == RowScope.Conflict);

    /// <summary>Rule 3 on a copy of the owner's run copy (WB_RUNCOPY_BUNDLE): with every row of the scan marked intended and
    /// hidden, each place is drawn only when an other issue of it is drawn, and no heading is empty; with the rows shown again
    /// every place with a row is back. Gated: the run copy is not committed.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void W1i_rule_3_on_the_owners_run_copy()
    {
        var wrong = new List<string>();
        OnScan("runcopy", ReportMode.LoadOrder, (work, _) =>
        {
            ShellCollection.Ui.Value.Invoke(() => { Shell.ShowDecided = true; Shell.ShowFindingsOnly = true; Shell.FillConflicts(); });
            var scenes = Shell.ViewNow()!.Scenes.Select(s => (s.Title, Rows: s.Rows.Count, Findings: s.Scene.FindingRanks.Count)).ToList();
            _out.WriteLine("run copy places: " + string.Join("; ", scenes.Select(s => $"{s.Title} {s.Rows} row(s), {s.Findings} other issue(s)")));
            MarkIntended(work, Shell.Ranked);
            foreach (bool places in new[] { false, true })
            {
                var drawn = Drawn(false, places);
                _out.WriteLine($"places {(places ? "shown" : "hidden")}:\n  " + string.Join("\n  ", drawn.Select(d => $"[{d.Kind}] {d.Text}")));
                foreach (var e in EmptyHeadings(drawn)) wrong.Add($"places {(places ? "shown" : "hidden")}: the heading {e} is drawn with nothing under it");
                foreach (var (title, _, findings) in scenes.Where(s => s.Findings == 0))
                    if (drawn.Any(d => d.Kind == "place" && d.Text == title)) wrong.Add($"places {(places ? "shown" : "hidden")}: {title}, with no other issue, is drawn though its rows are hidden");
            }
            var shown = Drawn(true, true);
            foreach (var (title, rows, _) in scenes.Where(s => s.Rows > 0))
                if (!shown.Any(d => d.Kind == "place" && d.Text == title)) wrong.Add($"intended shown: {title} is not drawn");
        });
        Assert.True(wrong.Count == 0, "W1i rule 3, the owner's run copy:\n  " + string.Join("\n  ", wrong));
    }
}
