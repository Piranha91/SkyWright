namespace Workbench;

/// <summary>One Conflicts row with its decision: the verdict and reason when one is stored, and its standing now.</summary>
internal sealed record ReviewEntry(RankedRow Row, Decision? Decision, DecisionMatch Standing);

/// <summary>One scene as the tab and the scenes part draw it: its rows in list order, how many are hidden, its header.</summary>
internal sealed record SceneView(Scene Scene, IReadOnlyList<ReviewEntry> Rows, int Hidden, string Header)
{
    /// <summary>What the tab's heading says: the scene's cell by name, or its FormKey (item 22); the counts are in <see cref="Header"/>.</summary>
    internal string Title { get; init; } = "";
}

/// <summary>The scenes as drawn, and what is left out: cells holding only Findings rows (behind a toggle) and rows no scene placed.</summary>
internal sealed record ScenesView(IReadOnlyList<SceneView> Scenes, int FindingsOnlyCells, int FindingsOnlyRows, int Unplaced)
{
    /// <summary>Per check, the Findings rows held inside a conflict row (item 34), whatever the switches (W1f, WC-3); every
    /// clash total subtracts these, so a clash two checks find counts once.</summary>
    internal IReadOnlyDictionary<string, int> Held { get; init; } = new Dictionary<string, int>();
    /// <summary>How many of the mod's own rows the list holds inside another row (B5).</summary>
    internal int HeldOwn { get; init; }
    /// <summary>The listed conflict rows that hold Findings rows, by rank (what the state tools write and a re-check reads).</summary>
    internal IReadOnlyDictionary<int, RankedRow> Holding { get; init; } = new Dictionary<int, RankedRow>();
}

/// <summary>One line of the Conflicts tab: a scene header, a section (one kind of clash or one check), a Conflicts row, a
/// Findings row, a fold ("show K more") or a count; <paramref name="Tip"/> is its tooltip.</summary>
internal sealed record ListItem(string Kind, string Text, object? Tag, string? Tip = null)
{
    /// <summary>W1i-3: a few grey words the window draws beside a place's heading (<see cref="ReviewList.HiddenNote"/>); not
    /// part of <see cref="Text"/>, which the state tools write.</summary>
    internal string? Note { get; init; }
}

/// <summary>A folded Findings run's line: clicking it shows the scene's whole run.</summary>
internal sealed record FoldTag(int Scene);

/// <summary>The Conflicts list with decisions, the one model the tab and the <c>conflicts</c> state part both render.</summary>
internal static class ReviewList
{
    /// <summary>A decision was recorded: the window's list redraws.</summary>
    internal static event Action? Changed;
    internal static void RaiseChanged() => Changed?.Invoke();

    /// <summary>The rows in decision order (reconsider, undecided, unsure, real problem, intentional), rows decided
    /// intentional that still apply left out unless <paramref name="includeDecided"/>.</summary>
    internal static IReadOnlyList<ReviewEntry> Build(IReadOnlyList<RankedRow> rows, Func<RankedRow, (Decision? Decision, DecisionMatch Standing)> of, bool includeDecided)
    {
        var entries = rows.Select(r => { var (d, m) = of(r); return new ReviewEntry(r, d, m); }).ToList();
        var ordered = Decisions.Order(entries, e => (e.Standing.Standing, e.Decision?.Verdict));
        return includeDecided ? ordered
            : ordered.Where(e => !(e.Standing.Standing == Standing.Applies && e.Decision?.Verdict == "intentional")).ToList();
    }

    /// <summary>The list for a surface: each row's stored decision, compared on its detector row (no scene, no server),
    /// or the full comparison already made for it in <paramref name="cache"/> when the row half still holds.</summary>
    internal static IReadOnlyList<ReviewEntry> For(IWorkbenchSurface s, IReadOnlyList<RankedRow> rows, Dictionary<string, DecisionMatch> cache, bool includeDecided)
        => Build(rows, StandingOf(s, cache), includeDecided);

    /// <summary>The scenes for a surface, on the same standings as <see cref="For"/>; null when the skill's policy is not found.</summary>
    internal static IReadOnlyList<SceneView>? ScenesFor(IWorkbenchSurface s, Dictionary<string, DecisionMatch> cache, bool includeDecided)
        => ScenesViewFor(s, cache, includeDecided, includeFindingsOnly: true)?.Scenes;

    /// <summary>The scenes view for a surface; findings-only cells counted unless <paramref name="includeFindingsOnly"/>.</summary>
    internal static ScenesView? ScenesViewFor(IWorkbenchSurface s, Dictionary<string, DecisionMatch> cache, bool includeDecided, bool includeFindingsOnly)
        => s.ScenePolicy is { } p ? BuildScenesView(s.Listed, s.Findings, p, StandingOf(s, cache), includeDecided, includeFindingsOnly) : null;

    static Func<RankedRow, (Decision?, DecisionMatch)> StandingOf(IWorkbenchSurface s, Dictionary<string, DecisionMatch> cache)
    {
        var store = DecisionStore.For(s.WorkFolder);
        var binding = s.Binding;
        return r =>
        {
            if (store is null || binding is not { } b) return (null, new DecisionMatch(Standing.Undecided, "undecided"));
            var key = Decisions.RowKey(r.Row);
            if (store.Find(b.Instance, b.Profile, key) is not { } d) return (null, new DecisionMatch(Standing.Undecided, "undecided"));
            var m = Decisions.CompareRow(d, s.RowStateOf(r));
            if (m.Standing != Standing.Reconsider && cache.TryGetValue(key, out var full)) m = full;
            return (d, m);
        };
    }

    /// <summary>The scenes the Conflicts tab and the scenes part draw: each scene's rows in the list's order, intentional
    /// rows that still apply hidden unless asked for, and the count hidden.</summary>
    internal static IReadOnlyList<SceneView> BuildScenes(IReadOnlyList<RankedRow> rows, IReadOnlyList<RankedFinding> findings, SceneKeyPolicy policy,
        Func<RankedRow, (Decision? Decision, DecisionMatch Standing)> standing, bool includeDecided)
        => BuildScenesView(rows, findings, policy, standing, includeDecided, includeFindingsOnly: true).Scenes;

    static readonly System.Text.RegularExpressions.Regex CellName = new(@" in ([A-Za-z0-9_]+) \((?:int|ext)\)");

    /// <summary>A cell's name as its rows' own summaries say it (" in WindhelmExterior02 (ext)"), or null.</summary>
    static string? NameOf(IEnumerable<string?> summaries)
        => summaries.Select(t => t is null ? null : CellName.Match(t)).FirstOrDefault(m => m is { Success: true })?.Groups[1].Value;

    /// <summary>Past this many Findings rows a scene's run folds to a "show" row.</summary>
    internal const int FindingsFoldAt = 20;

    /// <summary>The scenes with what is left out counted: findings-only cells unless asked for, and rows no scene placed.</summary>
    internal static ScenesView BuildScenesView(IReadOnlyList<RankedRow> rows, IReadOnlyList<RankedFinding> findings, SceneKeyPolicy policy,
        Func<RankedRow, (Decision? Decision, DecisionMatch Standing)> standing, bool includeDecided, bool includeFindingsOnly)
    {
        // one clash, one row (item 34): a Findings row is held by the conflict row of the same clash whatever the switches
        // (W1f, WC-3: what the scan found does not move with "show clashes marked as intended"); a row hidden as intended
        // hides the one clash, what it holds with it
        var (foldedAll, left) = ClashMerge.Fold(rows, findings, policy);
        var holding = foldedAll.Where(r => r.Also.Count > 0).ToDictionary(r => r.Rank);
        rows = rows.Select(r => holding.TryGetValue(r.Rank, out var h) ? h : r).ToList();
        findings = left;
        var byRank = rows.GroupBy(r => r.Rank).ToDictionary(g => g.Key, g => g.First());
        var fByRank = findings.GroupBy(f => f.Rank).ToDictionary(g => g.Key, g => g.First());
        var list = Scenes.Build(rows, findings, policy, includeFindingsOnly);
        var views = list.Scenes.Select(sc =>
        {
            var sceneRows = sc.Clusters.SelectMany(c => c.Ranks).OrderBy(r => r).Select(r => byRank[r]).ToList();
            var shown = Build(sceneRows, standing, includeDecided);
            int hidden = sceneRows.Count - shown.Count;
            var name = NameOf(sceneRows.Select(r => (string?)r.Row.Summary).Concat(sc.FindingRanks.Take(5).Select(f => fByRank.TryGetValue(f, out var x) ? x.Row.Summary : null)));
            return new SceneView(sc, shown, hidden, Header(sc, sceneRows.Count, hidden, name)) { Title = name ?? $"cell {sc.Cell}" };
        }).ToList();
        return new ScenesView(views, list.FindingsOnlyCells, list.FindingsOnlyRows, list.UnplacedFindings)
        {
            Held = ClashMerge.FoldedAway(holding.Values.ToList()), HeldOwn = ClashMerge.FoldedOwn(holding.Values.ToList()), Holding = holding,
        };
    }

    /// <summary>The Conflicts tab's lines for these scenes: each header, its rows, its Findings rows up to
    /// <paramref name="foldAt"/> and a fold for the rest unless the scene is expanded, then the count of what is left out.</summary>
    internal static IReadOnlyList<ListItem> Items(ScenesView v, IReadOnlyDictionary<int, RankedFinding> findings, int foldAt, IReadOnlySet<int> expanded, bool manual = false,
        SceneKeyPolicy? policyOf = null)
    {
        static string S(int n, string one, string many) => n == 1 ? one : many;
        var items = new List<ListItem>();
        foreach (var sv in v.Scenes)
        {
            // the heading names the scene only; its counts are its tooltip (item 22)
            int at = items.Count;
            items.Add(new ListItem("header", sv.Title, sv.Scene, sv.Header));
            // one section per kind of clash, each row naming only what takes part (item 26), numbered within its section
            // (correction 13: both lists number their rows the same way)
            foreach (var g in sv.Rows.GroupBy(e => e.Row.Row.Kind))
            {
                var check = g.First().Row.Row.CheckId;
                items.Add(new ListItem("section", $"{FindingWords.KindTitle(g.Key)} ({g.Count()}){NotValidated(check)}", null, PipelineView.HeldNote(check)));
                // a merged row (item 34) carries its other check's note; that row's own words are in the tooltip
                var es = g.ToList();
                var lines = FindingWords.Lines(es, (e, ids) => Shell.RowObjects(e.Row, ids));
                // W1i (rule 2): after the objects, the plugin the clash rests on when the line does not name it
                for (int i = 0; i < es.Count; i++) items.Add(new ListItem("row", $"{i + 1}. {lines[i]}{Shell.ClashWith(es[i].Row.Row.Standing, ScanScope.Parties(es[i].Row.Row), lines[i])}{ClashMerge.Tag(es[i].Row, policyOf)}", es[i],
                    ClashMerge.Tip(es[i].Row, policyOf)));
            }
            var fr = sv.Scene.FindingRanks;
            int show = expanded.Contains(sv.Scene.Number) ? fr.Count : Math.Min(fr.Count, foldAt);
            // the other issues here, one section per check; a row's sentence is its tooltip
            var perCheck = fr.Select(r => findings.TryGetValue(r, out var x) ? x.Row.CheckId : null).Where(c => c is not null)
                             .GroupBy(c => c!).ToDictionary(g => g.Key, g => g.Count());
            foreach (var g in fr.Take(show).Select(r => findings.TryGetValue(r, out var f) ? f : null).OfType<RankedFinding>().GroupBy(f => f.Row.CheckId))
            {
                items.Add(new ListItem("section", $"{ProbeNames.Of(g.Key)} ({perCheck.GetValueOrDefault(g.Key)}){NotValidated(g.Key)}", null, PipelineView.HeldNote(g.Key)));
                var fs = g.ToList();
                var lines = FindingWords.Lines(fs, (f, ids) => FindingWords.Participants(f.Row, ids));
                for (int i = 0; i < fs.Count; i++) items.Add(new ListItem("finding", $"   {i + 1}. {lines[i]}{Shell.ClashWith(fs[i].Row.Standing, ScanScope.Parties(fs[i].Row), lines[i])}", fs[i], FindingWords.Line(fs[i], manual)));
            }
            if (show < fr.Count)
                items.Add(new ListItem("fold", $"   {fr.Count - show} more other issues in this place (click to show them)", new FoldTag(sv.Scene.Number)));
            // W1i-3: a place with no line under it because its rows are hidden as marked intended says so beside its heading
            // (the heading, its tooltip and every count stay as they are)
            if (items.Count == at + 1 && sv.Hidden > 0) items[at] = items[at] with { Note = HiddenNote(sv.Hidden) };
        }
        if (v.FindingsOnlyCells > 0)
            items.Add(new ListItem("count", $"{v.FindingsOnlyCells} more {S(v.FindingsOnlyCells, "place has", "places have")} only other issues ({v.FindingsOnlyRows} {S(v.FindingsOnlyRows, "row", "rows")}).", null,
                                   "Tick \"show places with only other issues\" to list them here."));
        if (v.Unplaced > 0)
            items.Add(new ListItem("count", $"{v.Unplaced} other {S(v.Unplaced, "issue is", "issues are")} not tied to one place.", null,
                                   $"{S(v.Unplaced, "It names", "They name")} no cell or no reference; the Other issues tab lists {S(v.Unplaced, "it", "them")}."));
        return items;
    }

    /// <summary>W1i-3: the words beside a place's heading when every row of it is hidden as marked intended, in the words of
    /// the box above the list ("show clashes marked as intended").</summary>
    internal static string HiddenNote(int hidden) => $"{hidden} {(hidden == 1 ? "clash" : "clashes")} marked as intended, hidden";

    /// <summary>The short mark a held-back check's rows carry in the results (item 33); its reason is the section's tooltip.</summary>
    internal static string NotValidated(string checkId) => PipelineView.HeldNote(checkId) is null ? "" : " · " + NotValidatedMark;
    internal const string NotValidatedMark = "not validated";

    /// <summary>A scene's header: its cell, its rows, clusters and groups, the Findings rows listed with it, and how many are hidden.</summary>
    internal static string Header(Scene sc, int rows, int hidden, string? name = null)
    {
        var bits = new List<string>();
        if (rows > 0)
        {
            int groups = sc.Clusters.Sum(c => c.Groups.Count);
            bits.Add($"{rows} conflict{(rows == 1 ? "" : "s")}" + (sc.Clusters.Count > 1 ? $" in {sc.Clusters.Count} clusters" : "")
                     + (groups < rows ? $", {groups} group{(groups == 1 ? "" : "s")} of one problem" : ""));
        }
        if (sc.FindingRanks.Count > 0) bits.Add($"{sc.FindingRanks.Count} finding{(sc.FindingRanks.Count == 1 ? "" : "s")}");
        if (hidden > 0) bits.Add($"{hidden} hidden (decided intentional)");
        return $"scene {sc.Number}, {(name is null ? "cell " + sc.Cell : $"{name} ({sc.Cell})")}: {string.Join(", ", bits)}";
    }

    /// <summary>The row a "next undecided" opens after <paramref name="currentRank"/>: a reconsider row first, then an
    /// undecided one, each in rank order after the current row and then from the top.</summary>
    internal static RankedRow? NextUndecided(IReadOnlyList<ReviewEntry> entries, int currentRank)
    {
        IEnumerable<ReviewEntry> After(Standing st) => entries.Where(e => e.Row.Rank != currentRank && e.Standing.Standing == st)
                                                            .OrderBy(e => e.Row.Rank <= currentRank ? 1 : 0).ThenBy(e => e.Row.Rank);
        return (After(Standing.Reconsider).FirstOrDefault() ?? After(Standing.Undecided).FirstOrDefault())?.Row;
    }
}
