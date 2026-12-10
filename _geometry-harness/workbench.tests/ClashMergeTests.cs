using HarnessShared;
using Workbench;
using Xunit;
using Xunit.Sdk;

namespace WorkbenchTests;

/// <summary>Piranha's item 34, one clash, one row. The switch-on check's rows are Findings rows (the bundle reads only the
/// placed-object checks, lighting and occlusion as conflict rows); a switch-on row that names the same two placed objects in
/// the same cell as an overlap row is the same clash seen again after a switch. It folds into the overlap row, which shows
/// "also after a switch" and holds the switch-on row's own sentence in its tooltip, and every total counts it once.
///
/// The rows are the real ones: <c>fixtures/clash-merge</c> is a cut-down copy of the Skyrim Sewers scan's emit files
/// (run copy C:/hc-runs/2026-12-07-feedback-fixes/runcopy/20261207T081450Z, evidence/sweep/inv-0001/overlapprobe/candidate-01.json
/// and evidence/outputs/state.conditional-geometry/candidate-01.json, and enrichment/names/names.json), trimmed to the
/// Sewers pairs of WhiterunPLainsDistrict03 and the scaffold's one switch-on row with the manhole, read through the
/// bundle's own readers.</summary>
[Trait("tier", "unit")]
public sealed class ClashMergeTests
{
    const string Overlap = "geometry.object-overlap", State = "state.conditional-geometry";
    const string Scaffold = "259CA7:SurWR.esp", Rim = "036228:SkyrimSewers.esp", Manhole = "035CB8:SkyrimSewers.esp";

    static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "clash-merge", name);
    static SceneKeyPolicy Policy() => SceneKeyPolicy.Load(ReviewSpeedPart2Tests.ScenePolicy());
    static (Decision?, DecisionMatch) Undecided(RankedRow r) => (null, new DecisionMatch(Standing.Undecided, "undecided"));

    internal static SeverityTable Severity()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, CheckoutLayout.Marker))) root = root.Parent;
        return SeverityTable.Load(CheckoutLayout.Severity(root!.FullName));
    }

    /// <summary>The bundle's rows for the cut-down files, as the app reads them: overlap rows as conflict rows, switch-on rows as
    /// Findings rows, each ranked as the app ranks them, then folded.</summary>
    internal static (IReadOnlyList<RankedRow> Ranked, IReadOnlyList<RankedFinding> Findings, IReadOnlyList<RankedRow> Rows, IReadOnlyList<RankedFinding> All) Read(
        Func<IReadOnlyList<FindingRow>, IReadOnlyList<FindingRow>>? alter = null, string? namesJson = null)
    {
        var names = BundleConflicts.Names.Load(namesJson ?? Fixture("names.json"));
        Assert.NotNull(names);
        var overlap = BundleConflicts.PlacedRowsOf(ConflictIo.Read(Fixture("overlap-candidate-01.json")), Overlap, names, "calibrated-inference", null).ToList();
        IReadOnlyList<FindingRow> state = BundleConflicts.FindingRowsOf(ConflictIo.Read(Fixture("switch-on-candidate-01.json")), State, names);
        if (alter is not null) state = alter(state);
        var sev = Severity();
        var rows = ConflictRanking.Rank(overlap, sev);
        var all = FindingRanking.Rank(state, sev);
        var (ranked, findings) = ClashMerge.Fold(rows, all, Policy());
        return (ranked, findings, rows, all);
    }

    static IReadOnlyList<ListItem> Items(IReadOnlyList<RankedRow> ranked, IReadOnlyList<RankedFinding> findings)
    {
        var v = ReviewList.BuildScenesView(ranked, findings, Policy(), Undecided, false, includeFindingsOnly: true);
        return ReviewList.Items(v, findings.ToDictionary(f => f.Rank), ReviewList.FindingsFoldAt, new HashSet<int>(), false, Policy());
    }

    /// <summary>The acceptance this item is held to, on the real rows: 14 overlap rows, 13 tagged, the manhole rim's row
    /// untagged, one switch-on row left (the scaffold with the manhole), and the button's total equal to the rows listed.</summary>
    static void AssertTheSewersCell(IReadOnlyList<RankedRow> ranked, IReadOnlyList<RankedFinding> findings, IReadOnlyList<RankedRow> rows, IReadOnlyList<RankedFinding> all)
    {
        Assert.Equal(14, all.Count);                                                  // what the switch-on check found here
        Assert.Equal(14, ranked.Count);
        Assert.All(ranked, r => Assert.Equal(Overlap, r.Row.CheckId));
        Assert.Equal(13, ranked.Count(r => r.Also.Count == 1));
        var rim = ranked.Single(r => r.Row.RefKey == Rim);
        Assert.Empty(rim.Also);
        Assert.Equal("", ClashMerge.Tag(rim, Policy()));
        Assert.All(ranked.Where(r => r.Row.RefKey != Rim), r => Assert.Equal(" · also after a switch", ClashMerge.Tag(r, Policy())));
        var left = Assert.Single(findings);
        Assert.Equal(Scaffold, left.Row.RefKey);
        Assert.Equal(Manhole, left.Row.OtherKey);
        Assert.Equal("SSewersSolitudeManhole", left.Row.OtherBaseEditorId);

        // the app's own path: the bundle's rows as read, folded by the list against the rows it shows
        var v = ReviewList.BuildScenesView(rows, all, Policy(), Undecided, false, includeFindingsOnly: true);
        var items = ReviewList.Items(v, all.ToDictionary(f => f.Rank), ReviewList.FindingsFoldAt, new HashSet<int>(), false, Policy());
        var listed = items.Count(i => i.Kind is "row" or "finding");
        Assert.Equal(15, listed);
        var checks = new[] { new CheckStatus(Overlap, "ran", 14, null), new CheckStatus(State, "ran", 14, null) };
        Assert.Equal(listed, Launcher.ClashCounts(checks, v.Held).Total);             // the "Review N clashes" button
        // the switch-on section lists only the row that did not fold, and its header counts it
        var section = Assert.Single(items, i => i.Kind == "section" && i.Text.StartsWith(ProbeNames.Of(State), StringComparison.Ordinal));
        Assert.StartsWith($"{ProbeNames.Of(State)} (1)", section.Text);
    }

    [Fact]
    public void The_real_sewers_rows_fold_into_the_overlap_rows_and_the_totals_agree_with_the_lists()
    {
        var (ranked, findings, rows, all) = Read();
        AssertTheSewersCell(ranked, findings, rows, all);
        // the bundle's rows are not changed: folding reads them, and folding again changes nothing
        Assert.All(rows, r => Assert.Empty(r.Also));
        var again = ClashMerge.Fold(ranked, findings, Policy());
        Assert.Equal(ranked.Select(r => (r.Rank, r.Also.Count)), again.Rows.Select(r => (r.Rank, r.Also.Count)));
        Assert.Same(findings, again.Findings);
        // with no grouping data nothing is folded
        var none = ClashMerge.Fold(rows, all, null);
        Assert.Same(rows, none.Rows);
        Assert.Same(all, none.Findings);
    }

    /// <summary>W1f (WC-3; Codex Q21: "hiding an applicable intended decision cannot change what the scan found"), replacing
    /// round 6's 34 point 5 (a switch-on row held only by a row the list shows, which made the Start tab's count move with
    /// "show clashes marked as intended"): on the real cut-down rows a switch-on row is held by the conflict row of the same
    /// clash whatever the switches. In each filter state every switch-on row is held (by a row drawn, or by a row hidden as
    /// intended, with it) or listed in its own section, never both, never neither; the count is the same with the mark hidden
    /// and shown; and the place says how many it hides.</summary>
    [Fact]
    public void A_switch_on_row_is_held_by_its_clash_in_every_filter_state()
    {
        var (_, _, rows, all) = Read();
        var intended = rows.Single(r => r.Row.RefKey == "06AABB:SkyrimSewers.esp");
        (Decision?, DecisionMatch) MarkedIntended(RankedRow r) => r.Rank == intended.Rank
            ? (new Decision("i", "p", r.Row.CheckId, Decisions.RowKey(r.Row), "intentional", "r", DateTimeOffset.UtcNow, new RowState(null, "", ""), Array.Empty<ObjectState>(), ""),
               new DecisionMatch(Standing.Applies, "applies"))
            : Undecided(r);
        var states = new (string Name, IReadOnlyList<RankedRow> Rows, Func<RankedRow, (Decision?, DecisionMatch)> Standing, bool Decided, int Drawn, int Hidden)[]
        {
            ("every row shown", rows, Undecided, false, 13, 0),
            ("no conflict row", Array.Empty<RankedRow>(), Undecided, false, 0, 0),
            ("one row marked as intended and hidden", rows, MarkedIntended, false, 12, 1),
            ("rows marked as intended shown", rows, MarkedIntended, true, 13, 0),
        };
        var checks = new[] { new CheckStatus(Overlap, "ran", 14, null), new CheckStatus(State, "ran", 14, null) };
        var totals = new List<string>();
        foreach (var (name, listedRows, standing, decided, drawn, hidden) in states)
        {
            var v = ReviewList.BuildScenesView(listedRows, all, Policy(), standing, decided, includeFindingsOnly: true);
            var items = ReviewList.Items(v, all.ToDictionary(f => f.Rank), ReviewList.FindingsFoldAt, new HashSet<int>(), false, Policy());
            var inSection = items.Where(i => i.Kind == "finding").Select(i => ((RankedFinding)i.Tag!).Rank).ToList();
            var heldDrawn = items.Where(i => i.Kind == "row").SelectMany(i => ((ReviewEntry)i.Tag!).Row.Also).Select(a => a.Rank).ToList();
            var heldAll = v.Holding.Values.SelectMany(h => h.Also).Select(a => a.Rank).ToList();
            Assert.True(drawn == heldDrawn.Count, $"{name}: {heldDrawn.Count} held in a row drawn, {drawn} expected");
            Assert.True(heldAll.Count == heldAll.Distinct().Count() && !heldAll.Intersect(inSection).Any(), $"{name}: a switch-on row is held twice, or held and listed");
            Assert.True(all.Select(f => f.Rank).OrderBy(r => r).SequenceEqual(inSection.Concat(heldAll).OrderBy(r => r)), $"{name}: a switch-on row is in neither list or in both");
            Assert.True(hidden == v.Scenes.Sum(s => s.Hidden), $"{name}: the places hide {v.Scenes.Sum(s => s.Hidden)} rows, {hidden} expected");
            Assert.True(inSection.Count == Launcher.ClashCounts(checks, v.Held).Per[State], $"{name}: the switch-on total is not the rows its section lists");
            if (listedRows.Count > 0) totals.Add($"{name}: {Launcher.ClashCounts(checks, v.Held).Total}");
            if (inSection.Count > 0)
                Assert.Contains(items, i => i.Kind == "section" && i.Text.StartsWith($"{ProbeNames.Of(State)} ({inSection.Count})", StringComparison.Ordinal));
        }
        Assert.True(totals.Select(t => t.Split(": ")[1]).Distinct().Count() == 1, "the count moved with a switch: " + string.Join("; ", totals));
    }

    /// <summary>The same two objects in another cell is another clash: a switch-on row whose pair is in another exterior
    /// cell keeps its own row.</summary>
    [Fact]
    public void The_same_two_objects_in_another_cell_keep_their_own_row()
    {
        var moved = Read(state => state.Select(f => f.OtherKey == "06AABB:SkyrimSewers.esp" ? f with { Cell = "01A27B:Skyrim.esm", PairCells = "01a27b:skyrim.esm" } : f).ToList());
        Assert.Equal(12, moved.Ranked.Count(r => r.Also.Count == 1));
        Assert.Equal(2, moved.Findings.Count);
        Assert.Contains(moved.Findings, f => f.Row.OtherKey == "06AABB:SkyrimSewers.esp");
    }

    /// <summary>Review of round 6, 34 point 7: one cell rule for both kinds of row. With the scaffold filed in the worldspace's
    /// persistent cell, the switch-on row's own cell is the persistent one while the overlap row's is the drawable one; the
    /// pair is still in one place, so each is still one clash. The manhole row stays on its own (no overlap row names it).</summary>
    [Fact]
    public void A_pair_with_one_object_in_the_persistent_cell_is_one_clash()
    {
        var path = Path.Combine(Path.GetTempPath(), "clash-merge-names-" + Guid.NewGuid().ToString("N") + ".json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Fixture("names.json")))!;
        node["refs"]![Scaffold]!["cells"] = new System.Text.Json.Nodes.JsonObject { ["SurWR.esp"] = "01A270:Skyrim.esm!persistent" };
        File.WriteAllText(path, node.ToJsonString());
        try
        {
            var (ranked, findings, _, all) = Read(namesJson: path);
            Assert.All(all, f => Assert.EndsWith("!persistent", f.Row.Cell));             // the switch-on rows' own cell
            Assert.Equal(13, ranked.Count(r => r.Also.Count == 1));
            Assert.Equal(Manhole, Assert.Single(findings).Row.OtherKey);
        }
        finally { File.Delete(path); }
    }

    /// <summary>Sabotage arm: a key that ignores the cell folds the moved row too. The arm must fail on the cell assertion
    /// itself (13 tagged where 12 belong), not by a crash.</summary>
    [Fact]
    public void Sabotage_a_key_that_ignores_the_cell_is_caught()
    {
        ClashMerge.KeyCellSeam.Value = _ => "any cell";
        try
        {
            var ex = Assert.ThrowsAny<XunitException>(The_same_two_objects_in_another_cell_keep_their_own_row);
            Assert.Contains("Expected: 12", ex.Message);
            Assert.Contains("Actual:   13", ex.Message);
        }
        finally { ClashMerge.KeyCellSeam.Value = null; }
    }

    [Fact]
    public void A_merged_rows_line_and_tooltip_say_both_facts_in_the_modders_words()
    {
        var (ranked, findings, _, _) = Read();
        var items = Items(ranked, findings);
        var merged = ranked.First(r => r.Also.Count == 1);
        var line = items.Single(i => i.Kind == "row" && ((ReviewEntry)i.Tag!).Row.Rank == merged.Rank);
        Assert.EndsWith(" · also after a switch", line.Text);
        Assert.StartsWith(Shell.RowText(merged), line.Tip);                         // the overlap row's own words first
        // then the switch-on row as the list names it, after its part's name; never the probe's raw sentence
        Assert.EndsWith($"\n\nAfter a switch: {FindingWords.Participants(merged.Also[0].Row)}", line.Tip);
        Assert.DoesNotContain(merged.Also[0].Row.Summary, line.Tip);
        Assert.DoesNotContain("StateConditional", line.Tip);
        Assert.Single(items, i => i.Kind == "row" && ((ReviewEntry)i.Tag!).Row.Rank == merged.Rank);   // the clash has one line
        Assert.DoesNotContain(items, i => i.Kind == "finding" && ClashMerge.Key(((RankedFinding)i.Tag!).Row) == ClashMerge.Key(merged.Row));
    }

    /// <summary>A merged row's re-check reads in two parts: the overlap part as re-checked, the switch-on part not re-checked
    /// here (a Findings row has no re-check). Nothing said names a check id, a row or a probe.</summary>
    [Fact]
    public void A_merged_rows_recheck_reads_in_two_parts()
    {
        var merged = Read().Ranked.First(r => r.Also.Count == 1);
        var (word, held, said) = ClashMerge.Recheck(merged, "resolved", Policy());
        Assert.Equal(ClashMerge.ResolvedWhereRechecked, word);
        Assert.Equal("After a switch, it is not re-checked here; scan again to confirm.", held);
        Assert.Equal(new[] { "re-check: after a switch, it is not re-checked here; scan again to confirm." }, said);
        foreach (var text in said.Append(held!).Append(word))
            Assert.DoesNotMatch(@"state\.|geometry\.|\brow\b|probe", text);
        Assert.True(ClashMerge.ResolvedHere(word));
        // any word but resolved stands as it is
        Assert.Equal("still there", ClashMerge.Recheck(merged, "still there", Policy()).Word);
        // a row that holds nothing re-checks as before
        var rim = Read().Ranked.Single(r => r.Row.RefKey == Rim);
        Assert.Equal(("resolved", (string?)null), (ClashMerge.Recheck(rim, "resolved", Policy()).Word, ClashMerge.Recheck(rim, "resolved", Policy()).Held));
        // the banner: two plain sentences, the word naming what was re-checked, then what it holds (review of round 6, 34 point 10)
        string own = ProbeNames.Of(Overlap).ToLowerInvariant();
        var r = new RecheckResult(new RowVerdict("row-1", word, "", ""), Array.Empty<RowVerdict>(), "v", Array.Empty<string>(), "b", 1) { Held = held, Own = own };
        Assert.StartsWith($"re-check of the open clash: resolved for {own}. After a switch, it is not re-checked here; scan again to confirm. no new conflict", Recheck.Banner(r));
        Assert.DoesNotContain("not resolved", Recheck.Banner(r));
    }

    /// <summary>Review of round 6, 34 point 6 (a "resolved" claim): a merged row whose re-check lost coverage is not called
    /// resolved, on the same predicate as a nudge's banner, and no part of the banner says it is.</summary>
    [Fact]
    public void A_merged_recheck_that_lost_coverage_is_not_called_resolved()
    {
        var merged = Read().Ranked.First(r => r.Also.Count == 1);
        var (word, held, _) = ClashMerge.Recheck(merged, "resolved", Policy());
        var r = new RecheckResult(new RowVerdict("row-1", word, "", ""), Array.Empty<RowVerdict>(), "v", Array.Empty<string>(), "b", 1)
        {
            Held = held, Own = ProbeNames.Of(Overlap).ToLowerInvariant(), Coverage = new ProofCoverage(3, 0, 0, null) { Lost = new[] { "2 cells" } },
        };
        var banner = Recheck.Banner(r);
        Assert.Contains("but part of what the patch changed was not measured (2 cells), so it is not called resolved", banner);
        Assert.DoesNotContain(": resolved.", banner);
        Assert.DoesNotContain("resolved for overlapping objects.", banner);
        // a plain row's resolved word keeps the caveat it always had
        var plain = r with { Row = r.Row with { Word = "resolved" }, Held = null, Own = null };
        Assert.Contains("resolved, but part of what the patch changed was not measured", Recheck.Banner(plain));
    }

    /// <summary>B5: a held row that is itself the mod's own is out of the clash total once (as own), never twice; and the "in
    /// the mod itself" count shows a merged own pair once. The real Sewers fold (13 switch rows held in Overlap rows) with one
    /// held switch row made the mod's own.</summary>
    [Fact]
    public void A_held_row_of_the_mods_own_is_taken_away_once()
    {
        var (ranked, _, _, _) = Read();
        bool first = true;
        var marked = ranked.Select(r =>
        {
            if (r.Also.Count == 0 || !first) return r;
            first = false;
            return r with { Also = r.Also.Select((a, i) => i == 0 ? a with { Row = a.Row with { Standing = RowScope.Own } } : a).ToList() };
        }).ToList();
        Assert.Equal(12, ClashMerge.FoldedAway(marked)[State]);
        Assert.Equal(1, ClashMerge.FoldedOwn(marked));
        // 14 switch rows: 1 the mod's own (the held one), 12 held as clashes in Overlap rows, 1 left on its own
        var checks = new[] { new CheckStatus(Overlap, "ran", 14, null), new CheckStatus(State, "ran", 14, null) { Own = 1, OwnShown = 1 } };
        Assert.Equal(1, Launcher.ClashCounts(checks, ClashMerge.FoldedAway(marked)).Per[State]);
        Assert.Equal(15, Launcher.ClashCounts(checks, ClashMerge.FoldedAway(marked)).Total);
        // the mod's own: the held switch row is shown inside its Overlap row; when that row is the mod's own too, the pair is one
        var ownChecks = new[] { new CheckStatus(Overlap, "ran", 14, null) { Own = 1, OwnShown = 1 }, new CheckStatus(State, "ran", 14, null) { Own = 1, OwnShown = 1 } };
        Assert.Equal(1, Launcher.OwnIssues(ownChecks, ClashMerge.FoldedOwn(marked)));
    }

    /// <summary>The Other issues tab's line for the switch-on check counts only the rows that did not fold, and says where
    /// the others are.</summary>
    [Fact]
    public void Other_issues_counts_only_the_switch_on_rows_that_did_not_fold()
    {
        var (ranked, _, _, _) = Read();
        Assert.Equal(13, ClashMerge.FoldedAway(ranked)[State]);
        Assert.False(ClashMerge.FoldedAway(ranked).ContainsKey(Overlap));
    }
}
