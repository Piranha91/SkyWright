using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;
using Xunit.Abstractions;

namespace WorkbenchTests;

/// <summary>W1f (RW1e-1; Codex Q21 and Q19; review-W1f-contract WC-1 to WC-6): the Start tab's count and the In the world list
/// ask one question. Every real-scan bundle the test project holds is opened as the app opens it (verify-bundle through this
/// build's runcontrol, <see cref="BundleConflicts.Read"/>, <see cref="ReportChoice.ListIn"/>, the ranking), in both report
/// choices, and drawn by <see cref="Shell.FillConflicts"/> on the window's own thread with the box, "show clashes marked as
/// intended" and "show places with only other issues" each off and on, with no decision, the best-ranked clash of the mod
/// and of the other plugins marked intended, and every clash marked intended. Drawn items are read by what they are (their
/// tag), never by their words, and compared by row identity:
/// <list type="bullet">
/// <item>N, the Start tab's count (<see cref="Launcher.ClashCounts"/>), is the same under every switch and decision;</item>
/// <item>the clashes N counts are, by identity and once each, the mod's lines drawn, the rows each place hides as marked
/// intended, the other issues folded in their place and those the list counts in a line (places with only other issues,
/// issues not tied to one place);</item>
/// <item>the other plugins' heading "(n)" is the lines under it, those are <see cref="Shell.Others"/> less the ones hidden as
/// intended, never among the mod's, and the box says the same n; no line is drawn twice;</item>
/// <item>each clash section's "(n)" is the lines under it;</item>
/// <item>the state the script and WB_DUMP read (<see cref="Shell.State"/>) says the same not-compared count and other plugins'
/// rows as the screen.</item>
/// </list>
/// The rejected variants are the scan's own object overlap differential receipt set to not accepted after verification and the
/// bundle read again by <see cref="BundleConflicts.Read"/> on that verdict, so the comparison has both verified emits at hand
/// (RW1e-2) and only the rejection makes every row's membership unknown.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1fListAndCountTests
{
    const string Check = "geometry.object-overlap";
    readonly ITestOutputHelper _out;
    public W1fListAndCountTests(ITestOutputHelper output) => _out = output;

    public static IEnumerable<object[]> Scans() =>
        new[]
        {
            "other-mods/others-scan.zip", "other-mods/w1d-scan.zip", "other-mods/runcopy-lighting.zip", "shadow-scan/bundle-P.zip",
            "shadow-scan/bundle-Q.zip", "shadow-scan/switched-on-overwrite.zip", "mesh-scan/xbsa.zip", "mesh-scan/xm.zip", "mesh-scan/xym.zip",
            "other-mods/w1d-scan.zip|rejected", "other-mods/others-scan.zip|rejected",
            // W1g (RW1f-1): a stand-in with held, folded, places-only and unplaced other issues (W1gStandIns.Merged)
            "standin:merged",
        }.SelectMany(s => new[] { "load-order", "everything" }.Select(m => new object[] { s, m }));

    /// <summary>One drawing of the list under one set of switches, by what each item is.</summary>
    internal sealed record Seen(string Switches, int N, List<string> Mine, List<string> Others, int? OthersHeading, string Box, List<string> Lines,
                                List<(string Section, int Said, int Under)> Sections, int NotComparedDrawn, JsonElement State, List<string> SceneTips)
    {
        /// <summary>The words behind the "listed here" line's "?", or null with no such line.</summary>
        internal string? ListedWhy { get; init; }
        /// <summary>The MCP <c>workbench_state</c> "conflicts" part's live account, as an AI client reads it.</summary>
        internal JsonElement Mcp { get; init; }
        /// <summary>W1h (Codex Q26): each drawn row or other issue of the mod's, by identity, with its line's words.</summary>
        internal List<(string Id, string Line)> Tagged { get; init; } = new();
    }

    static (string Text, bool Wraps) Words(object? content) => content switch
    {
        TextBlock { Inlines.Count: > 0 } t when t.Inlines.OfType<System.Windows.Documents.Run>().Any()
            => (string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)), t.TextWrapping == TextWrapping.Wrap),
        TextBlock t => (t.Text, t.TextWrapping == TextWrapping.Wrap),
        string s => (s, false),
        _ => (content?.ToString() ?? "", false),
    };

    internal static string RowId(ConflictRow r) => "row " + r.Identity;
    internal static string FindingId(FindingRow f) => "finding " + f.CheckId + " " + f.Identity;
    /// <summary>A row N counts: a clash with the load order (standing Conflict); an other issue only when its check counts it.</summary>
    static bool Counts(FindingRow f) => f.Standing == RowScope.Conflict && f.Role != "counted, not a clash";

    /// <summary>W1g (RW1f-1): the places whose "more other issues" fold the modder has opened (the list's own set, which a click
    /// on a fold line adds to).</summary>
    internal static HashSet<int> Opened => (HashSet<int>)typeof(Shell).GetField("ExpandedScenes", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    /// <summary>Draw the list once under the switches given, on the window's thread, and read it; with
    /// <paramref name="openFolds"/>, every place's "more other issues" fold opened first, as a click on each opens it.</summary>
    internal static Seen Draw(bool box, bool decided, bool findingsOnly, bool openFolds = false)
    {
        var shell = typeof(Shell);
        var list = (ListBox)shell.GetField("ConflictList", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var boxControl = (CheckBox)shell.GetField("AllRows", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Seen? seen = null; Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                Shell.ShowAll = box; Shell.ShowDecided = decided; Shell.ShowFindingsOnly = findingsOnly;
                Opened.Clear();
                if (openFolds)
                {
                    // the fold lines as drawn, each clicked once: its place's fold opens
                    Shell.FillConflicts();
                    foreach (var fold in list.Items.OfType<ListBoxItem>().Select(i => i.Tag).OfType<FoldTag>().ToList()) Opened.Add(fold.Scene);
                }
                Shell.FillConflicts();
                var items = list.Items.OfType<ListBoxItem>().ToList();
                var lines = items.Select(i => Words(i.Content).Text).ToList();
                int heading = lines.FindIndex(l => l.StartsWith("Clashes between other plugins", StringComparison.Ordinal));
                var mine = new List<string>(); var others = new List<string>();
                var tagged = new List<(string, string)>();
                var sections = new List<(string, int, int)>();
                for (int i = 0; i < items.Count; i++)
                {
                    bool after = heading >= 0 && i > heading;
                    switch (items[i].Tag)
                    {
                        case RankedRow r: (after ? others : mine).Add(RowId(r.Row)); if (!after) tagged.Add((RowId(r.Row), lines[i])); break;
                        case RankedFinding f: mine.Add(FindingId(f.Row)); tagged.Add((FindingId(f.Row), lines[i])); break;
                    }
                    // a section's line (a kind of clash, or the other plugins' heading): bold, not focusable, "… (n)"
                    if (items[i].Tag is null && items[i].FontWeight == FontWeights.SemiBold && !items[i].Focusable
                        && System.Text.RegularExpressions.Regex.Match(lines[i], @"\((\d+)\)") is { Success: true } m)
                    {
                        int under = 0;
                        for (int j = i + 1; j < items.Count && items[j].Tag is RankedRow; j++) under++;
                        // a section of other issues lists findings; only clash sections are compared line for line here
                        if (i + 1 < items.Count && items[i + 1].Tag is RankedFinding) continue;
                        sections.Add((lines[i], int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), under));
                    }
                }
                var nc = lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^([\d,]+) more row\(s\) could not be compared")).FirstOrDefault(x => x.Success);
                int ncDrawn = nc is null ? 0 : int.Parse(nc.Groups[1].Value.Replace(",", ""), System.Globalization.CultureInfo.InvariantCulture);
                int? othersHeading = heading < 0 ? null : int.Parse(System.Text.RegularExpressions.Regex.Match(lines[heading], @"\((\d+)\)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var st = Shell.State(null);
                var conflicts = st.GetType().GetProperty("conflicts")!.GetValue(st);
                var state = JsonDocument.Parse(JsonSerializer.Serialize(conflicts)).RootElement.Clone();
                var tips = items.Where(i => i.Tag is Scene).Select(i => i.ToolTip as string ?? "").ToList();
                seen = new Seen($"box {(box ? "on" : "off")}, intended {(decided ? "shown" : "hidden")}, other-issue places {(findingsOnly ? "shown" : "hidden")}{(openFolds ? ", every fold opened" : "")}",
                    Launcher.ClashCounts(Shell.Bundle!.Checks, Shell.HeldNow()).Total, mine, others, othersHeading, Words(boxControl.Content).Text, lines,
                    sections, ncDrawn, state, tips)
                {
                    ListedWhy = items.Where(i => Equals(i.Tag, "listed here")).Select(i => ((TextBlock)i.Content).Inlines.OfType<System.Windows.Documents.InlineUIContainer>()
                        .Select(c => (c.Child as Button)?.ToolTip as string).FirstOrDefault()).FirstOrDefault(),
                    Mcp = JsonDocument.Parse(JsonSerializer.Serialize(StateTools.Project(new LiveSurface(), new[] { "conflicts" }, 1000, 0, null,
                        new Dictionary<string, DecisionMatch>(StringComparer.OrdinalIgnoreCase), Shell.ShowDecided)["conflicts"])).RootElement.GetProperty("live").Clone(),
                    Tagged = tagged,
                };
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the list did not draw: " + failed);
        return seen!;
    }

    /// <summary>The clashes N counts, by identity: the mod's clash rows and the other issues its checks count, less those held
    /// inside a clash row (one clash, one row: item 34), whatever the switches.</summary>
    static HashSet<string> CountedIds()
    {
        var held = ClashMerge.Fold(Shell.Ranked, Shell.Findings, Shell.ScenePolicy).Rows.SelectMany(r => r.Also).Select(a => FindingId(a.Row)).ToHashSet();
        return Shell.Ranked.Where(r => r.Row.Standing == RowScope.Conflict).Select(r => RowId(r.Row))
            .Concat(Shell.Findings.Where(f => Counts(f.Row)).Select(f => FindingId(f.Row)).Where(id => !held.Contains(id))).ToHashSet();
    }

    /// <summary>What the list as built now states without drawing, by identity: rows each place hides as marked intended, other
    /// issues folded in their place, and other issues the list counts in a line (places with only other issues, issues not tied
    /// to one place), each restricted to what N counts.</summary>
    static (HashSet<string> Hidden, HashSet<string> Folded, HashSet<string> Lined) Stated(HashSet<string> counted)
    {
        var view = Shell.ViewNow()!;
        var byRank = Shell.Ranked.ToDictionary(r => r.Rank);
        var fByRank = Shell.Findings.GroupBy(f => f.Rank).ToDictionary(g => g.Key, g => g.First());
        var hidden = new HashSet<string>(); var folded = new HashSet<string>(); var inScenes = new HashSet<int>();
        foreach (var sv in view.Scenes)
        {
            var shown = sv.Rows.Select(e => e.Row.Rank).ToHashSet();
            foreach (var rank in sv.Scene.Clusters.SelectMany(c => c.Ranks).Where(r => !shown.Contains(r)))
                if (byRank.TryGetValue(rank, out var r)) hidden.Add(RowId(r.Row));
            inScenes.UnionWith(sv.Scene.FindingRanks);
            // an opened fold states nothing: its rows are drawn (W1g, RW1f-1)
            if (Opened.Contains(sv.Scene.Number)) continue;
            foreach (var fr in sv.Scene.FindingRanks.Skip(ReviewList.FindingsFoldAt))
                if (fByRank.TryGetValue(fr, out var f)) folded.Add(FindingId(f.Row));
        }
        var heldRanks = view.Holding.Values.SelectMany(h => h.Also).Select(a => a.Rank).ToHashSet();
        var lined = Shell.Findings.Where(f => !inScenes.Contains(f.Rank) && !heldRanks.Contains(f.Rank)).Select(f => FindingId(f.Row)).ToHashSet();
        hidden.IntersectWith(counted); folded.IntersectWith(counted); lined.IntersectWith(counted);
        return (hidden, folded, lined);
    }

    static string Show(Seen s) => $"[{s.Switches}] count {s.N}, {s.Mine.Count} lines of the mod's, {s.Others.Count} under the other plugins' heading; box '{s.Box}'; lines:\n  "
                                  + string.Join("\n  ", s.Lines);

    /// <summary>Open a real scan as the app opens it, list it in <paramref name="mode"/>, rank it, and run <paramref name="body"/>
    /// with a work folder of its own bound to a made-up instance and profile (so decisions can be stored).</summary>
    internal static void OnScan(string scan, ReportMode mode, Action<string, BundleConflicts> body)
    {
        var parts = scan.Split('|');
        bool rejected = parts.Length > 1 && parts[1] == "rejected", ownVerdict = parts[0].EndsWith("runcopy-lighting.zip", StringComparison.Ordinal);
        var dir = Path.Combine(Path.GetTempPath(), "w1f-" + Guid.NewGuid().ToString("N"));
        // W1g (RW1f-1): "standin:<name>" is a made-up bundle on w1d-scan (W1gStandIns), read on its brought-up-to-date verdict;
        // "runcopy" is a copy of the owner's run copy's bundle (WB_RUNCOPY_BUNDLE, never read in place), on its own verdict
        if (parts[0].StartsWith("standin:", StringComparison.Ordinal)) { W1gStandIns.Make(parts[0]["standin:".Length..], dir); ownVerdict = true; }
        else if (parts[0] == "runcopy") { CopyTree(Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!, dir); ownVerdict = true; }
        else System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", parts[0].Replace('/', Path.DirectorySeparatorChar)), dir);
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        var env = new[] { "WB_WORK", "WB_INSTANCE", "WB_PROFILE", "WB_GAME_DATA" }.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        var work = Path.Combine(dir, "work");
        Directory.CreateDirectory(work);
        Environment.SetEnvironmentVariable("WB_WORK", work);
        Environment.SetEnvironmentVariable("WB_INSTANCE", Path.Combine(dir, "instance"));
        Environment.SetEnvironmentVariable("WB_PROFILE", "W1f");
        Environment.SetEnvironmentVariable("WB_GAME_DATA", Path.Combine(dir, "data"));
        try
        {
            Shell.Severity = ClashMergeTests.Severity();
            var whole = ownVerdict
                ? BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the scan's own verdict")
                : BundleConflicts.Open(dir, "candidate-01", Path.Combine(work, "bundle-verify.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol));
            if (rejected) whole = Rejected(dir, whole);
            Shell.Bundle = ReportChoice.ListIn(whole, dir, mode);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
            body(work, whole);
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            ShellCollection.Ui.Value.Invoke(() => Opened.Clear());
            foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>A copy of a folder, so a run copy is read without anything written into it.</summary>
    internal static void CopyTree(string from, string to)
    {
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)));
    }

    /// <summary>RW1e-2: the scan's own object overlap differential receipt on candidate-01 set to not accepted after the bundle
    /// was verified, and the bundle read again by the app's reader on that verdict: the comparison has both verified arm emits
    /// at hand, so only the rejection leaves every row's membership unknown.</summary>
    internal static BundleConflicts Rejected(string dir, BundleConflicts whole)
    {
        var p = Path.Combine(dir, "receipts", Check + "__candidate-01__diff.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p))!;
        Assert.True(node["validation"]!["accepted"]!.GetValue<bool>(), "what the fixture holds: the scan's comparison was accepted");
        Assert.Contains(whole.Rows.Concat(whole.PlacedBefore), r => r.CheckId == Check && r.NewOnArm is not null);
        node["validation"]!["accepted"] = false;
        File.WriteAllText(p, node.ToJsonString());
        var again = BundleConflicts.Read(dir, "candidate-01", whole.VerifyPath, whole.VerifySummary);
        Assert.All(again.Rows.Concat(again.PlacedBefore).Where(r => r.CheckId == Check), r => Assert.Null(r.NewOnArm));
        return again;
    }

    /// <summary>Mark rows intended, through the app's own decisions file, as the row's detector state reads now (so the mark
    /// applies); <paramref name="stale"/> marks it on a summary that no longer matches (the mark needs reconsideration).</summary>
    internal static void MarkIntended(string work, IEnumerable<RankedRow> rows, bool stale = false)
    {
        var live = new LiveSurface();
        var (inst, prof) = live.Binding!.Value;
        var store = DecisionStore.For(work)!;
        foreach (var r in rows)
        {
            var now = live.RowStateOf(r);
            store.Put(new Decision(inst, prof, r.Row.CheckId, Decisions.RowKey(r.Row), "intentional", "W1f test", DateTimeOffset.Now,
                stale ? now with { Summary = now.Summary + " (as it read before)" } : now, Array.Empty<ObjectState>(), "W1f"));
        }
    }

    /// <summary>RW1e-1 (Codex Q19: "keep the provider-aware count of 3 and draw that row exactly once"): the real w1d-scan with its
    /// comparison rejected; Dup.esp x Third.esp names Dup.esp, whose winning copy S provides. With the box off and on it is
    /// counted, drawn once among S's rows, and bold like them (its ranking reads the same standing).</summary>
    [Fact]
    public void W1f_a_row_counted_as_the_mods_is_drawn_once_with_the_box_off_and_on()
    {
        OnScan("other-mods/w1d-scan.zip|rejected", ReportMode.LoadOrder, (_, _) =>
        {
            var dt = Assert.Single(Shell.Ranked, r => new[] { r.Row.A, r.Row.B }.Order(StringComparer.Ordinal).SequenceEqual(new[] { "Dup.esp", "Third.esp" }));
            Assert.True(dt.InvolvesTarget, "Dup.esp x Third.esp is not ranked (nor drawn bold) as S's");
            foreach (bool box in new[] { false, true })
            {
                var s = Draw(box, false, false);
                Assert.True(s.N == 3 && s.Mine.Count(id => id == RowId(dt.Row)) == 1, $"count {s.N}, {s.Mine.Count} lines, Dup.esp x Third.esp drawn {s.Mine.Count(id => id == RowId(dt.Row))} time(s): " + Show(s));
                Assert.Contains("Overlap (3)", s.Lines);
            }
        });
    }

    /// <summary>Codex Q21's walk on the accepted real w1d-scan: C.esp x D.esp (a clash between two unticked mods' plugins that
    /// appears only with S) marked intended through the app's decisions file. The Start tab still counts 3 found; the list
    /// draws 2 of S's clashes and says "2 of the 3 clashes found are listed here", with why behind its "?"; with "show clashes
    /// marked as intended" ticked, or with the mark needing reconsideration (the row reads differently now), it draws 3 and
    /// says nothing more. The box's section is not changed by any of it.</summary>
    [Fact]
    public void W1f_a_clash_marked_intended_is_still_found_and_said_not_listed()
    {
        OnScan("other-mods/w1d-scan.zip", ReportMode.LoadOrder, (work, _) =>
        {
            var cd = Assert.Single(Shell.Ranked, r => new[] { r.Row.A, r.Row.B }.Order(StringComparer.Ordinal).SequenceEqual(new[] { "C.esp", "D.esp" }));
            MarkIntended(work, new[] { cd });
            var hid = Draw(false, false, false);
            Assert.True(hid.N == 3 && hid.Mine.Count == 2 && !hid.Mine.Contains(RowId(cd.Row)), "marked intended and hidden: " + Show(hid));
            Assert.Contains("2 of the 3 clashes found are listed here", hid.Lines);
            Assert.Equal(new Shell.ListAccount(3, 2, 1, 0, 0, 0), Shell.AccountNow());
            Assert.Equal("The Start tab counts every clash this scan found; switches here do not change that number. "
                         + "Not listed now: 1 marked as intended (tick \"show clashes marked as intended\" to list it).", hid.ListedWhy);
            var boxOn = Draw(true, false, false);
            Assert.True(boxOn.N == 3 && boxOn.Mine.SequenceEqual(hid.Mine) && boxOn.Others.Count == 1, "box on: " + Show(boxOn));
            var shown = Draw(false, true, false);
            Assert.True(shown.N == 3 && shown.Mine.Count == 3 && shown.Mine.Contains(RowId(cd.Row)), "intended shown: " + Show(shown));
            Assert.DoesNotContain(shown.Lines, l => l.EndsWith("listed here", StringComparison.Ordinal));
            File.Delete(Path.Combine(work, DecisionStore.FileName));
            MarkIntended(work, new[] { cd }, stale: true);
            var again = Draw(false, false, false);
            Assert.True(again.N == 3 && again.Mine.Count == 3 && again.Mine.Contains(RowId(cd.Row)), "the mark needs reconsideration: " + Show(again));
            Assert.DoesNotContain(again.Lines, l => l.EndsWith("listed here", StringComparison.Ordinal));
        });
    }

    [Theory]
    [MemberData(nameof(Scans))]
    public void W1f_the_start_count_and_the_list_account_for_the_same_clashes_by_identity(string scan, string report) => Sweep(scan, report, _out);

    /// <summary>W1g (RW1f-1): the sweep on a copy of the owner's run copy (WB_RUNCOPY_BUNDLE, its <c>run/bundle/evidence</c>), a
    /// real scan whose switch-on rows are held in object overlap rows, with other issues in places and tied to no place.
    /// Gated: the run copy is not committed.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void W1g_the_sweep_on_the_owners_run_copy()
    {
        // what the run copy holds of RW1f-1's cases, by the list as drawn with every switch off: switch-on rows held in a
        // clash row (review-W1e: 13), counted other issues under a place, in places with only other issues, and tied to no place
        OnScan("runcopy", ReportMode.LoadOrder, (_, _) =>
        {
            var s = Draw(false, false, false);
            var v = Shell.ViewNow()!;
            int held = v.Holding.Values.Sum(h => h.Also.Count), underPlace = s.Mine.Count(id => id.StartsWith("finding ", StringComparison.Ordinal));
            var acc = Shell.AccountNow()!;
            _out.WriteLine($"run copy, load order: N {s.N}; held in a clash row {held}; other issues drawn under a place {underPlace}; account {acc}; "
                           + $"places with only other issues {v.FindingsOnlyCells} ({v.FindingsOnlyRows} rows); not tied to a place {v.Unplaced}; largest place's other issues {v.Scenes.Select(x => x.Scene.FindingRanks.Count).DefaultIfEmpty(0).Max()}");
            Assert.True(held == 13, $"the run copy holds {held} switch-on rows in clash rows, review-W1e counted 13");
            // read 2026-12-10 (W1g): 1 counted other issue under a place, 16 tied to no place; no place past the fold and no
            // place with only other issues, which the stand-in (W1gStandIns.Merged) holds
            Assert.True(underPlace == 1 && acc.Unplaced == 16 && acc.Folded == 0 && acc.PlacesOnly == 0, $"the run copy's other issues: {underPlace} under a place, {acc}");
        });
        foreach (var report in new[] { "load-order", "everything" }) Sweep("runcopy", report, _out);
    }

    internal static void Sweep(string scan, string report, ITestOutputHelper _out)
    {
        var mode = ReportChoice.Parse(report)!.Value;
        OnScan(scan, mode, (work, whole) =>
        {
            var counted = CountedIds();
            _out.WriteLine($"{scan} ({report}): N counts {counted.Count}: {string.Join("; ", counted.Order(StringComparer.Ordinal))}");
            // W1h (Codex Q26, rule 3): each host and what it holds, by identity, so a sweep before and after compares hosts
            _out.WriteLine($"{scan} ({report}): hosts: " + string.Join("; ", (Shell.ViewNow()?.Holding.Values ?? Enumerable.Empty<RankedRow>()).OrderBy(h => RowId(h.Row), StringComparer.Ordinal)
                .Select(h => RowId(h.Row) + " holds " + string.Join(", ", h.Also.Select(a => FindingId(a.Row)).Order(StringComparer.Ordinal)))));
            var decisions = new (string Name, IReadOnlyList<RankedRow> Rows)[]
            {
                ("no mark", Array.Empty<RankedRow>()),
                ("best-ranked of each marked intended", Shell.Ranked.Take(1).Concat(Shell.Others().Take(1)).ToList()),
                ("every clash marked intended", Shell.Ranked.Concat(Shell.Others()).ToList()),
            };
            int? n = null;
            foreach (var (name, marked) in decisions)
            {
                File.Delete(Path.Combine(work, DecisionStore.FileName));
                MarkIntended(work, marked);
                foreach (bool box in new[] { false, true })
                foreach (bool decided in new[] { false, true })
                foreach (bool places in new[] { false, true })
                foreach (bool open in new[] { false, true })
                {
                    var s = Draw(box, decided, places, open);
                    string where = $"{scan} ({report}), {name}, " + Show(s);
                    _out.WriteLine(where);
                    _out.WriteLine("  drawn, by identity: " + string.Join(" | ", s.Tagged.Select(t => t.Id)));
                    _out.WriteLine("  state: " + s.State.GetRawText());
                    // what the scan found does not move with a switch or a mark (WC-3, Q21)
                    n ??= s.N;
                    Assert.True(s.N == n, $"the Start tab's count moved from {n}: {where}");
                    Assert.True(s.N == counted.Count, $"the Start tab counts {s.N} against {counted.Count} clashes by identity: {where}");
                    // every line once (multiplicity), the mod's and the other plugins' apart
                    Assert.True(s.Mine.Count == s.Mine.Distinct().Count(), "a line of the mod's is drawn twice: " + where);
                    Assert.True(s.Others.Count == s.Others.Distinct().Count(), "a line of the other plugins' is drawn twice: " + where);
                    Assert.Empty(s.Mine.Intersect(s.Others));
                    // the identities N counts are the mod's lines drawn and what the list states it does not draw (WC-4, Q21)
                    var (hidden, folded, lined) = Stated(counted);
                    var drawn = s.Mine.Where(counted.Contains).ToHashSet();
                    var accounted = drawn.Concat(hidden).Concat(folded).Concat(lined).ToList();
                    var missing = counted.Except(accounted).ToList();
                    Assert.True(missing.Count == 0, $"count {s.N}, {drawn.Count} lines: counted and neither drawn nor stated: {string.Join("; ", missing)}: {where}");
                    Assert.True(accounted.Count == accounted.Distinct().Count(), "a clash is both drawn and stated hidden: " + where);
                    Assert.Empty(s.Mine.Except(counted).Where(id => Shell.Ranked.Any(r => RowId(r.Row) == id && r.Row.Standing == RowScope.Conflict)));
                    // the list says how many of N it draws when it draws fewer, by the same identities (Q21's "V listed here")
                    var acc = Shell.AccountNow()!;
                    Assert.True(acc.Found == s.N && acc.Listed == drawn.Count && acc.Intended == hidden.Count && acc.Folded == folded.Count
                                && acc.PlacesOnly + acc.Unplaced == lined.Count, $"the list's account {acc} against {drawn.Count} drawn, {hidden.Count} hidden, {folded.Count} folded, {lined.Count} in a line: {where}");
                    Assert.Equal(drawn.Count < s.N ? $"{drawn.Count} of the {s.N} clashes found are listed here" : null,
                                 s.Lines.FirstOrDefault(l => l.EndsWith("clashes found are listed here", StringComparison.Ordinal)));
                    // the places' hidden counts, said in their headings' tooltips, add up to the hidden identities
                    int saidHidden = s.SceneTips.Sum(t => System.Text.RegularExpressions.Regex.Match(t, @"(\d+) hidden \(decided intentional\)") is { Success: true } h
                        ? int.Parse(h.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0);
                    Assert.True(saidHidden == hidden.Count, $"the places say {saidHidden} hidden as intended against {hidden.Count}: {where}");
                    // the other plugins' section: only with the box; its heading is its lines; they are the box's rows less those hidden as intended
                    if (!box) Assert.True(s.OthersHeading is null && s.Others.Count == 0, "the other plugins' section is drawn with the box off: " + where);
                    else
                    {
                        var hiddenOthers = decided ? new HashSet<string>() : marked.Select(r => RowId(r.Row)).ToHashSet();
                        var want = Shell.Others().Select(r => RowId(r.Row)).Where(id => !hiddenOthers.Contains(id)).ToList();
                        Assert.True(want.ToHashSet().SetEquals(s.Others), $"the other plugins' lines are not their rows: want {string.Join("; ", want)}: {where}");
                        Assert.True((s.OthersHeading ?? 0) == s.Others.Count, $"the other plugins' heading says {s.OthersHeading} over {s.Others.Count} lines: {where}");
                        if (s.Others.Count > 0) Assert.Contains($": {s.Others.Count}, listed last", s.Box);
                    }
                    foreach (var (section, said, under) in s.Sections)
                        Assert.True(said == under, $"'{section}' over {under} lines: {where}");
                    // the state the script reads, and the MCP state an AI client reads, say what the screen says (WC-6, RW1e-3)
                    foreach (var (surface, st) in new[] { ("the script's state", s.State), ("workbench_state", s.Mcp) })
                    {
                        Assert.True(st.GetProperty("notCompared").GetInt32() == s.NotComparedDrawn,
                            $"{surface} says {st.GetProperty("notCompared").GetInt32()} not compared, the screen {s.NotComparedDrawn}: {where}");
                        // the "?" beside that count gives each check's own number: they add up to it
                        if (st.GetProperty("notComparedWhy").GetString() is { } why)
                            Assert.True(System.Text.RegularExpressions.Regex.Matches(why, @"\((\d+)\): ").Sum(m => int.Parse(m.Groups[1].Value)) == s.NotComparedDrawn,
                                $"{surface}'s \"?\" does not add up to the {s.NotComparedDrawn} drawn: {why}: {where}");
                        var stOthers = st.GetProperty("others").EnumerateArray().Select(o => "row " + o.GetProperty("identity").GetString()).ToList();
                        Assert.True(stOthers.SequenceEqual(s.Others), $"{surface} lists other plugins' rows {string.Join("; ", stOthers)}, the screen {string.Join("; ", s.Others)}: {where}");
                        Assert.True(st.GetProperty("found").GetInt32() == s.N && st.GetProperty("listedHere").GetInt32() == drawn.Count,
                            $"{surface} says found {st.GetProperty("found")}, listed here {st.GetProperty("listedHere")}: {where}");
                        var stDrawn = st.GetProperty("drawn").EnumerateArray().Select(x => "row " + x.GetString()).ToList();
                        var mineRows = s.Mine.Where(id => id.StartsWith("row ", StringComparison.Ordinal)).ToList();
                        Assert.True(stDrawn.Count == mineRows.Count && stDrawn.ToHashSet().SetEquals(mineRows),
                            $"{surface} says the mod's rows drawn are {string.Join("; ", stDrawn)}: {where}");
                        Assert.Equal(s.Box, st.GetProperty("box").GetString());
                        // W1g (RW1f-2, Codex Q23): the line above the list, its "?", and the other issues drawn, by check and identity
                        Assert.Equal(s.Lines.FirstOrDefault(l => l.EndsWith("clashes found are listed here", StringComparison.Ordinal)), st.GetProperty("listedLine").GetString());
                        Assert.Equal(s.ListedWhy, st.GetProperty("listedWhy").GetString());
                        var stFindings = st.GetProperty("drawnFindings").EnumerateArray().Select(x => "finding " + x.GetProperty("check").GetString() + " " + x.GetProperty("identity").GetString()).ToList();
                        var mineFindings = s.Mine.Where(id => id.StartsWith("finding ", StringComparison.Ordinal)).ToList();
                        Assert.True(stFindings.Count == mineFindings.Count && stFindings.ToHashSet().SetEquals(mineFindings),
                            $"{surface} says the other issues drawn are {string.Join("; ", stFindings)}, the screen {string.Join("; ", mineFindings)}: {where}");
                    }
                }
            }
        });
    }
}
