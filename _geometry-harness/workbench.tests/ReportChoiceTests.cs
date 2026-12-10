using System.Text;
using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Items 61 (a) and 49: the choice of what a scan reports. The default lists only conflicts with the load order (a
/// row about the checked mod with a party outside the mod and its masters); "Everything" lists the mod's own issues too,
/// counted apart; a place a check could not judge is never a row; a row not about the mod is listed in neither.</summary>
[Trait("tier", "unit")]
public sealed class ReportChoiceTests
{
    static IReadOnlyList<string>? Heads(string p) => p switch
    {
        "Mod.esp" => new[] { "Skyrim.esm", "Lib.esm" },
        "Lib.esm" => new[] { "Base.esm" },
        "Base.esm" or "Skyrim.esm" => Array.Empty<string>(),
        "Other.esp" => new[] { "Skyrim.esm" },
        _ => null,
    };

    [Fact]
    public void TheScopeTrustsTheModAndAllItsMastersAndSortsRowsByTheirParties()
    {
        var s = new ScanScope(new[] { "Mod.esp" }, Heads);
        Assert.Equal(new[] { "Base.esm", "Lib.esm", "Mod.esp", "Skyrim.esm" }, s.Trusted.OrderBy(x => x, StringComparer.Ordinal));
        Assert.False(s.Blind);
        Assert.Equal(RowScope.Conflict, s.Of(new[] { "Mod.esp", "Other.esp" }, null));
        Assert.Equal(RowScope.Own, s.Of(new[] { "000801:Mod.esp", "Base.esm" }, null));          // a master's master is trusted
        Assert.Equal(RowScope.NotAboutMod, s.Of(new[] { "Skyrim.esm", "Other.esp" }, null));     // names no checked plugin
        Assert.Equal(RowScope.Conflict, s.Of(new[] { "Skyrim.esm", "Other.esp" }, true));        // new with the mod
        Assert.Equal(RowScope.NotTested, s.Of(new[] { "Mod.esp", "Other.esp" }, true, notTested: true));
        // B3: a place the check could not judge counts as not tested only when it is about the mod
        Assert.Equal(RowScope.NotTested, s.Of(new[] { "000801:Mod.esp" }, null, notTested: true));
        Assert.Equal(RowScope.NotAboutMod, s.Of(new[] { "Skyrim.esm", "Other.esp" }, null, notTested: true));
        Assert.Equal(RowScope.NotAboutMod, s.Of(new[] { "000802:Skyrim.esm" }, false, notTested: true));
        Assert.True(ScanScope.Listed(RowScope.Conflict, ReportMode.LoadOrder));
        Assert.False(ScanScope.Listed(RowScope.Own, ReportMode.LoadOrder));
        Assert.True(ScanScope.Listed(RowScope.Own, ReportMode.Everything));
        Assert.False(ScanScope.Listed(RowScope.NotAboutMod, ReportMode.Everything));
        Assert.False(ScanScope.Listed(RowScope.NotTested, ReportMode.Everything));
        // a master whose header cannot be read leaves the scope blind (a row of the mod's own may then show as a conflict)
        Assert.True(new ScanScope(new[] { "Mod.esp" }, p => p == "Lib.esm" ? null : Heads(p)).Blind);
    }

    // ---- the run copy: Piranha's Skyrim Sewers 4 scan, read through the app's own reader ----

    static string? RunCopy => Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE");

    sealed record Copy(BundleConflicts Whole, BundleConflicts Default, BundleConflicts Everything, HashSet<string> Oracle, string Mod);
    static Copy? _copy;

    /// <summary>The run copy read as the app reads it, and the trusted set worked out apart from the scope's code: the plan's
    /// checked plugin and the masters its header lists (Skyrim.esm and the four that master only Skyrim.esm).</summary>
    static Copy Read()
    {
        if (_copy is not null) return _copy;
        var dir = RunCopy!;
        var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict");
        using var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "plan.json")));
        var t = plan.RootElement.GetProperty("targets")[0];
        var oracle = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { t.GetProperty("name").GetString()! };
        foreach (var m in t.GetProperty("footprint").GetProperty("masters").EnumerateArray()) oracle.Add(m.GetString()!);
        return _copy = new Copy(whole, whole.In(ReportMode.LoadOrder), whole.In(ReportMode.Everything), oracle, t.GetProperty("provider").GetString()!);
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysTrustedSetIsTheModAndItsMasters()
    {
        var c = Read();
        Assert.NotNull(c.Whole.Scope);
        Assert.False(c.Whole.Scope!.Blind);
        Assert.Equal(c.Oracle.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), c.Whole.Scope.Trusted.Where(p => p.Contains('.')).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>B7 (b): where each section's rows stand on the run copy, as literal counts (conflict, own, not about the mod,
    /// not tested, cannot be sorted), not worked out again by a copy of the scope's own party rule. Read off
    /// counts/report-choice-counts.txt and checked against what is known apart from the rule: the navmesh check's 22 own
    /// rows are its status's own count, the 168 not tested are B3's 162 + 6, and the 226 unsorted are the blocked paths that a
    /// newer scan (B1) finds all Sewers' own.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void EachSectionsRowsStandAsCounted()
    {
        var c = Read();
        var expected = new Dictionary<string, (int Conflict, int Own, int NotAbout, int NotTested, int Unsorted)>
        {
            ["environment.lighting | Not judged: a light behind a wall"] = (0, 0, 4, 0, 0),
            ["geometry.navmesh-ownership | Navmesh changed by two mods"] = (2, 0, 0, 0, 0),
            ["geometry.navmesh-ownership | Navmesh edges linked one way only"] = (7, 0, 0, 0, 0),
            ["geometry.navmesh-ownership | Navmesh edges linked to a triangle that is not there"] = (2, 18, 0, 0, 0),
            ["geometry.navmesh-ownership | Navmesh edges linked where they do not line up"] = (5, 4, 0, 0, 0),
            ["geometry.object-overlap | OVERLAP"] = (14, 0, 0, 0, 0),
            ["geometry.route-cut | Could not be judged"] = (0, 0, 0, 6, 0),
            ["geometry.route-cut | Path blocked"] = (0, 0, 1, 0, 80),
            ["geometry.route-cut | Path likely blocked"] = (0, 0, 1, 0, 146),
            ["geometry.route-cut | Where NPCs walk, blocking not tested"] = (0, 0, 7, 162, 0),
            ["state.conditional-geometry | Clashes after a switch"] = (14, 0, 0, 0, 0),
        };
        var got = c.Whole.Rows.Select(r => (Key: r.CheckId + " | " + r.Kind.Split('@')[0], r.Standing))
            .Concat(c.Whole.Findings.Select(f => (Key: f.CheckId + " | " + FindingWords.KindTitle(f.Kind), f.Standing)))
            .GroupBy(x => x.Key).ToDictionary(g => g.Key, g => (g.Count(x => x.Standing == RowScope.Conflict), g.Count(x => x.Standing == RowScope.Own),
                g.Count(x => x.Standing == RowScope.NotAboutMod), g.Count(x => x.Standing == RowScope.NotTested), g.Count(x => x.Standing == RowScope.Unsorted)));
        Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal), got.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (k, v) in expected) Assert.True(v == got[k], $"{k}: expected {v}, got {got[k]}");
        // each choice lists what its standing allows, and Everything lists all the default does
        Assert.All(c.Default.Rows, r => Assert.Equal(RowScope.Conflict, r.Standing));
        Assert.All(c.Default.Findings, f => Assert.Equal(RowScope.Conflict, f.Standing));
        Assert.Subset(c.Everything.Findings.Select(f => f.Identity).ToHashSet(), c.Default.Findings.Select(f => f.Identity).ToHashSet());
        Assert.Subset(c.Everything.Rows.Select(r => r.Identity).ToHashSet(), c.Default.Rows.Select(r => r.Identity).ToHashSet());
        Assert.Equal(44, c.Default.Rows.Count + c.Default.Findings.Count);                 // rows listed, before one clash, one row merges
        Assert.Equal(44 + 22 + 226, c.Everything.Rows.Count + c.Everything.Findings.Count);  // and the mod's own and the unsorted
    }

    /// <summary>B7 (c): the trusted set is the whole master chain, not the masters the plan records for the checked plugin.
    /// Through the bundle's own scope reader: the plan says Mod.esp masters Lib.esm only; the configuration the checks read says
    /// Lib.esm masters Base.esm. Base.esm is trusted; a plugin's name is matched whatever its case.</summary>
    [Fact]
    public void TheTrustedSetFollowsTheWholeMasterChainInAnyCase()
    {
        using var plan = JsonDocument.Parse("""{ "targets": [ { "name": "Mod.esp", "footprint": { "masters": [ "Lib.esm" ] } } ] }""");
        static HarnessShared.ConfigPlugin P(string name, params string[] masters) => new(name, name, "", 0, "Data", true, false, masters);
        var config = new HarnessShared.ConfigurationIdentity(1, "fp", "test", new[] { P("Lib.esm", "Base.esm"), P("Base.esm") },
            Array.Empty<HarnessShared.ConfigProvider>(), Array.Empty<HarnessShared.ConfigOverlay>(), "load-time", "baseline",
            Array.Empty<string>(), new Dictionary<string, string>());
        var scope = BundleConflicts.ScopeOf(plan.RootElement, new[] { "Mod.esp" }, config);
        Assert.Contains("Base.esm", scope.Trusted);
        Assert.False(scope.Blind);
        Assert.Equal(RowScope.Own, scope.Of(new[] { "000801:Mod.esp", "000900:Base.esm" }, null));
        // the plan's record alone (no configuration) knows only the direct master: Base.esm is unread, and the scope says so
        var direct = BundleConflicts.ScopeOf(plan.RootElement, new[] { "Mod.esp" }, null);
        Assert.DoesNotContain("Base.esm", direct.Trusted);
        Assert.True(direct.Blind);
        // names in any case: a row naming MOD.ESP and base.ESM is the mod's own
        Assert.Equal(RowScope.Own, scope.Of(new[] { "000801:MOD.ESP", "base.ESM" }, null));
    }

    /// <summary>B7 (d): a check that judged nothing, or did not run, says so in either choice, in the same words: the choice
    /// sorts rows, never a check's status. On the run copy every check that did not run reads the same both ways, among them
    /// the contested-fields check, which the scan rejected.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void ACheckWithNoResultSaysSoInEitherChoice()
    {
        var c = Read();
        var notRan = c.Whole.Checks.Where(x => x.State != "ran").Select(x => x.CheckId).ToList();
        Assert.Contains("records.contested-fields", notRan);
        foreach (var id in notRan)
        {
            var d = c.Default.Checks.Single(x => x.CheckId == id);
            var e = c.Everything.Checks.Single(x => x.CheckId == id);
            Assert.Equal(d.State, e.State);
            Assert.Equal(Shell.CheckStateWords(d), Shell.CheckStateWords(e));
        }
        Assert.Equal("rejected", c.Default.Checks.Single(x => x.CheckId == "records.contested-fields").State);
    }

    /// <summary>B8: under "Everything" a section lists its conflicts first and the mod's own rows under a collapsed line of
    /// their own, then rows that cannot be sorted under theirs. On the run copy the navmesh section of edges linked to a
    /// triangle that is not there has 20 rows: 2 conflicts, then "In the mod itself (18)"; each blocked-path section's rows are
    /// all under "Could not be sorted".</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void UnderEverythingASectionListsItsConflictsBeforeTheModsOwn()
    {
        var c = Read();
        var ranked = FindingRanking.Rank(c.Everything.Findings, ClashMergeTests.Severity());
        var section = ranked.Where(f => f.Row.CheckId == "geometry.navmesh-ownership"
                                        && FindingWords.KindTitle(f.Row.Kind) == "Navmesh edges linked to a triangle that is not there").ToList();
        Assert.Equal(20, section.Count);
        var (clashes, own, unsorted) = Shell.BySide(section);
        Assert.Equal(2, clashes.Count);
        Assert.All(clashes, f => Assert.Equal(RowScope.Conflict, f.Row.Standing));
        Assert.Equal(18, own.Count);
        Assert.All(own, f => Assert.Equal(RowScope.Own, f.Row.Standing));
        Assert.Empty(unsorted);
        Assert.Equal("In the mod itself (18)", ScanScope.OwnFoldLine(own.Count));
        // each part keeps the list's rank order
        Assert.Equal(own.Select(f => f.Rank).OrderBy(r => r), own.Select(f => f.Rank));
        var blocked = Shell.BySide(ranked.Where(f => f.Row.CheckId == "geometry.route-cut" && FindingWords.KindTitle(f.Row.Kind) == "Path blocked").ToList());
        Assert.Empty(blocked.Clashes);
        Assert.Empty(blocked.Own);
        Assert.Equal(80, blocked.Unsorted.Count);
        Assert.Equal("Could not be sorted (80)", ScanScope.UnsortedFoldLine(blocked.Unsorted.Count));
        // the default lists conflicts only, so a section there has nothing to fold
        var dflt = Shell.BySide(FindingRanking.Rank(c.Default.Findings, ClashMergeTests.Severity()));
        Assert.Empty(dflt.Own);
        Assert.Empty(dflt.Unsorted);
    }

    /// <summary>B7 (d): the choice file a scan writes as it starts reads back as written, in either choice, from the results'
    /// folder or the two above it; a damaged file reads as no choice recorded.</summary>
    [Fact]
    public void TheChoiceFileReadsBackAsWritten()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"b7-{Guid.NewGuid():N}");
        var evidence = Path.Combine(dir, "run", "bundle");
        Directory.CreateDirectory(evidence);
        try
        {
            Assert.Null(ReportChoice.Of(evidence));
            foreach (var m in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            {
                ReportChoice.Write(dir, m);
                Assert.Equal(m, ReportChoice.Of(evidence));
                Assert.Equal(m, ReportChoice.Of(dir));
            }
            File.WriteAllText(Path.Combine(dir, ReportChoice.FileName), "{ not json");
            Assert.Null(ReportChoice.Of(evidence));
        }
        finally { Directory.Delete(dir, true); }
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void APlaceACheckCouldNotJudgeIsNeverARow()
    {
        var c = Read();
        foreach (var b in new[] { c.Default, c.Everything })
        {
            Assert.DoesNotContain(b.Findings, f => f.Kind is "NoLine" or "Unjudgeable" || f.Role == "incomplete");
            Assert.DoesNotContain(b.Rows, r => r.Light?.Verdict == "not judged");
        }
        // CORRECTED (B3): only places about the checked mod are counted. Before, 179 counted: the lighting check's 4 (none
        // about Sewers) and 7 blocked-path places of Skyrim.esm's alone were among them; 168 are Sewers' places.
        Assert.Equal(0, c.Everything.Checks.Single(x => x.CheckId == "environment.lighting").NotTested);
        // the blocked-path check counts them once, on its own status: 162 with no path to test and 6 with no ground past them
        var route = c.Everything.Checks.Single(x => x.CheckId == "geometry.route-cut");
        Assert.Equal(168, route.NotTested);
        Assert.Contains("162: ", route.NotTestedWhy);
        Assert.Contains("6: ", route.NotTestedWhy);
    }

    /// <summary>B1: the run copy's scan was made before blockprobe wrote whose navmesh each tested path is on, so none of its
    /// blocked-path rows records its second party. None is taken for the mod's own: each is a conflict when a party it does
    /// name is outside the mod and its masters, else it cannot be sorted; the default lists none of those and its check says
    /// how many in one line; "Everything" lists them, counted apart.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void AnOlderScansBlockedPathsAreNeverTakenForTheModsOwn()
    {
        var c = Read();
        var route = c.Whole.Findings.Where(f => f.CheckId == "geometry.route-cut" && !ScanScope.NotTested(f)).ToList();
        Assert.All(route, f => Assert.True(f.SecondPartyUnknown, $"{f.RefKey} records a ground it cannot have"));
        Assert.DoesNotContain(route, f => f.Standing == RowScope.Own);
        Assert.Equal(226, route.Count(f => f.Standing == RowScope.Unsorted));
        Assert.Equal(0, route.Count(f => f.Standing == RowScope.Conflict));
        var dflt = c.Default.Checks.Single(x => x.CheckId == "geometry.route-cut");
        Assert.Equal(226, dflt.Unsorted);
        Assert.False(dflt.UnsortedListed);
        Assert.DoesNotContain(c.Default.Findings, f => f.Standing == RowScope.Unsorted);
        var all = c.Everything.Checks.Single(x => x.CheckId == "geometry.route-cut");
        Assert.True(all.UnsortedListed);
        Assert.Contains("226 could not be sorted", CheckStatusWords.Short(all));   // R64: the line says it in the tube's words
        // the clash count is the conflicts alone, in both choices
        Assert.Equal(Launcher.ClashCounts(new[] { dflt }, null).Total, Launcher.ClashCounts(new[] { all }, null).Total);
    }

    /// <summary>A finished scan as the channel reads it from the run's ledger: each check done, "found something" when it has
    /// any row, and Found (the clashes to review) only when the results are open.</summary>
    static PipeModel Finished(IEnumerable<(string Id, int Rows)> checks, IReadOnlyDictionary<string, int>? found)
    {
        var done = new PipeRun("done");
        var list = checks.Select(c => new PipeCheck(c.Id, c.Id, false, "done", done, done, null, c.Rows > 0 ? "found something" : "nothing found",
            found is null ? null : found.GetValueOrDefault(c.Id))).ToList();
        return new PipeModel("done", 4, "done", list, list.Count, list.Count, null, 900);
    }

    /// <summary>B2: the finished line, Details' tally and each check's pill count only what the report's choice lists. While
    /// the results are not open nothing is counted from the ledger: a check with rows says "done", not "found something".</summary>
    [Fact]
    public void TheFinishedLineAndThePillsNeverCountTheLedgersRows()
    {
        var ledger = Finished(new[] { ("a", 5), ("b", 3), ("c", 0) }, null);
        Assert.Null(StartPage.WithClashes(ledger, null));
        Assert.Equal(StartPage.UncountedLine("Mod"), StartPage.FinishedLine("Mod", ledger, StartPage.WithClashes(ledger, null), null));
        Assert.Equal("Of the 3 checks, 3 finished.", StartPage.TallyLine(ledger, null));
        Assert.Equal(("done", false), ScanPipeline.DoneWord(ledger.Checks[0]));
        Assert.Equal(("nothing found", false), ScanPipeline.DoneWord(ledger.Checks[2]));
        // a scan with no row anywhere is known to have found nothing, results open or not
        var none = Finished(new[] { ("a", 0), ("b", 0) }, null);
        Assert.Equal(0, StartPage.WithClashes(none, null));
        Assert.Equal("No check found anything between Mod and your load order.", StartPage.FinishedLine("Mod", none, 0, null));
        // open: a check whose rows are all the mod's own (or unsorted) has no clash and no pill, and says what its rows
        // are (R1); "nothing found" only for one with no row at all
        var statuses = new[]
        {
            new CheckStatus("a", "ran", 5, null) { Own = 1, OwnShown = 1 }, new CheckStatus("b", "ran", 3, null) { Own = 2, OwnShown = 2, Unsorted = 1, UnsortedListed = true },
            new CheckStatus("c", "ran", 0, null), new CheckStatus("d", "ran", 0, null) { Unsorted = 226 },
        };   // R64: Own counts the mod's own rows in every choice, OwnShown those the choice lists
        var per = Launcher.ClashCounts(statuses, null).Per;
        Assert.Equal(new Dictionary<string, int> { ["a"] = 4, ["b"] = 0, ["c"] = 0, ["d"] = 0 }, per);
        var open = ScanPipeline.WithRest(Finished(new[] { ("a", 5), ("b", 3), ("c", 0), ("d", 0) }, per), Launcher.RestCounts(statuses));
        Assert.Equal(1, StartPage.WithClashes(open, (per, 4)));
        Assert.Equal(("4 to review, 1 in the mod itself", true), ScanPipeline.DoneWord(open.Checks[0]));   // R64: every row said
        Assert.Equal(("2 in the mod itself, 1 could not be sorted", false), ScanPipeline.DoneWord(open.Checks[1]));
        Assert.Equal(("nothing found", false), ScanPipeline.DoneWord(open.Checks[2]));
        Assert.Equal(("226 could not be sorted", false), ScanPipeline.DoneWord(open.Checks[3]));
    }

    /// <summary>B2 on the run copy: in the default choice its blocked paths (226 rows, none sortable as a conflict) give the
    /// blocked-path check no pill and no place in the finished line's count of checks with clashes, and before the results
    /// are open no check is counted at all.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysBlockedPathsAreNotCountedAsAClashInTheDefault()
    {
        var c = Read();
        var ran = c.Default.Checks.Where(x => x.State == "ran").ToList();
        var dflt = Launcher.ClashCounts(ran, null);
        var ledger = ran.Select(x => (x.CheckId, Rows: c.Everything.Checks.Single(e => e.CheckId == x.CheckId).Rows ?? 0)).ToList();
        int ledgerFound = ledger.Count(x => x.Rows > 0);
        var closed = Finished(ledger, null);
        Assert.Null(StartPage.WithClashes(closed, null));
        Assert.DoesNotContain("found something", StartPage.FinishedLine(c.Mod, closed, null, null));
        var open = ScanPipeline.WithRest(Finished(ledger, dflt.Per), Launcher.RestCounts(ran));
        int with = StartPage.WithClashes(open, dflt)!.Value;
        Assert.Equal(dflt.Per.Count(kv => kv.Value > 0), with);
        Assert.True(with < ledgerFound, $"the ledger has {ledgerFound} checks with rows; the default lists clashes in {with}");
        var route = open.Checks.Single(x => x.Id == "geometry.route-cut");
        Assert.Equal(("226 could not be sorted", false), ScanPipeline.DoneWord(route));     // R1: its rows found, said, not "nothing found"
        Assert.Equal(ScanPipeline.DoneLine(c.Mod, with, dflt.Total, null, 226), StartPage.FinishedLine(c.Mod, open, with, dflt.Total));
        Assert.EndsWith(", and 226 rows that could not be sorted.", StartPage.FinishedLine(c.Mod, open, with, dflt.Total));   // R3
        Assert.Contains("1 found no clash to review, only rows ", StartPage.TallyLine(open, with));   // R3; V3-1: the kinds it holds, in its tube's words
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "b2-finished-line.txt"),
                $"checks with rows in the ledger: {ledgerFound}\nchecks with clashes in the default: {with}\nfinished line, results open: {StartPage.FinishedLine(c.Mod, open, with, dflt.Total)}\n"
                + $"finished line, results not open: {StartPage.FinishedLine(c.Mod, closed, null, null)}\n"
                + string.Join("\n", open.Checks.Select(x => $"{x.Id}: ledger rows {ledger.Single(l => l.CheckId == x.Id).Rows}, pill {ScanPipeline.DoneWord(x)}")));
    }

    /// <summary>B21 on the run copy: its Cells check read 5 versions and compared no field ("fields compared 0" in an emit from
    /// before the count had its own key), so its line on Other issues says "nothing compared" with why in the tooltip, never
    /// "nothing found". Its fields check judged none (an emit from before B18), so it is not that case; no other check is.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysRecordChecksSayTheyComparedNothing()
    {
        var c = Read();
        var s = c.Default.Checks.Single(x => x.CheckId == "records.cell-attributes");
        Assert.True(s.ComparedNothing);
        Assert.Equal(CheckCoverage.NothingCompared, CheckStatusWords.Short(s));
        // R32: its line gives the coverage's own counts (75 fields not judged, 197 set aside), not a reason it did not have
        Assert.Contains("it compared no field: 75 fields could not be judged (most: a field the plugins a version was built on hold differently", CheckStatusWords.Rows(s));
        Assert.Contains(", and 197 were set aside", CheckStatusWords.Rows(s));
        Assert.DoesNotContain(CheckCoverage.NothingComparedWhy, CheckStatusWords.Rows(s));
        Assert.Equal(new[] { "records.cell-attributes" }, c.Default.Checks.Where(x => x.ComparedNothing).Select(x => x.CheckId).ToArray());
    }

    /// <summary>B21: a check's line says "nothing compared" whether or not its rows were compared with the setup without the
    /// selected mods; a check with rows says its rows.</summary>
    [Fact]
    public void A_check_that_compared_nothing_never_reads_nothing_found_or_nothing_new()
    {
        var s = new CheckStatus("records.cell-attributes", "ran", 0, null) { ComparedNothing = true };
        Assert.Equal(CheckCoverage.NothingCompared, CheckStatusWords.Short(s));
        Assert.Equal(CheckCoverage.NothingCompared, CheckStatusWords.Short(s with { Before = 0 }));
        Assert.Equal("nothing found", CheckStatusWords.Short(s with { ComparedNothing = false }));
    }

    /// <summary>B4: open results always say which choice they are listed in; a scan whose folder records no choice is listed
    /// in today's and says it did not record one. A choice the modder makes here is theirs, so it is not called unrecorded.</summary>
    [Fact]
    public void OpenResultsSayWhichChoiceTheyAreListedIn()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"b4-{Guid.NewGuid():N}");
        var bundle = Path.Combine(dir, "run", "bundle");
        Directory.CreateDirectory(bundle);
        try
        {
            var whole = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = new[] { "Mod.esp" }, VerifyPath = "v", VerifySummary = "v", Rows = [], Notes = [], EmitsRead = [] };
            var older = ReportChoice.ListIn(whole, bundle, ReportMode.LoadOrder);
            Assert.Equal(ReportMode.LoadOrder, older.Mode);
            Assert.False(older.ModeRecorded);
            Assert.Equal("This scan did not record what it reports. Listing only the mod's clashes with your load order.", ReportChoice.Heading(older.Mode!.Value, older.ModeRecorded));
            Assert.True((older.Whole ?? older).In(ReportMode.Everything).ModeRecorded);   // the modder's own choice, as ApplyReport lists it
            ReportChoice.Write(dir, ReportMode.Everything);
            var recorded = ReportChoice.ListIn(whole, bundle, ReportMode.LoadOrder);
            Assert.Equal(ReportMode.Everything, recorded.Mode);
            Assert.True(recorded.ModeRecorded);
            Assert.Equal("Listing the mod's own issues too, beside its clashes with your load order.", ReportChoice.Heading(recorded.Mode!.Value, recorded.ModeRecorded));   // P13
            Assert.Equal("also list clashes between other plugins", Shell.AllRowsWords);   // P13: the box names its own axis, not "every clash"; W1c: plugins, not mods
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Item 59, R93, R79, R96: results opened later (Earlier results, a folder) say which plugins their scan checked
    /// where they differ from what the profile loads, from the one record of the choice in the bundle's combined candidate
    /// (no entry.json is read): left out, switched on, or both; the loose files only where a plugin was left out of a folder
    /// that holds them; a scan of mods as the profile has them says nothing more.</summary>
    [Fact]
    public void OpenResultsSayWhichPluginsTheirScanChecked()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"p59-{Guid.NewGuid():N}");
        var bundle = Path.Combine(dir, "run", "bundle");
        Directory.CreateDirectory(Path.Combine(bundle, "candidates"));
        string cand = Path.Combine(bundle, "candidates", "candidate-01.json");
        void Record(string? plugins) => File.WriteAllText(cand,
            "{ \"SchemaVersion\": 1, \"Plugins\": [], \"Provenance\": { \"arm\": \"combined\"" + (plugins is null ? "" : ", \"plugins\": " + plugins) + " } }");
        try
        {
            Assert.Null(ReportChoice.PluginsChecked(bundle));   // no plan
            // B0c: the plan as runcontrol writes it for a scan (seen in a real scan's bundle/evidence/plan.json): its arms are
            // baseline and candidate-01, and only the candidate's provenance says which is the combined arm
            File.WriteAllText(Path.Combine(bundle, "plan.json"), """{ "arms": [ { "armId": "baseline", "candidateFile": "candidate-00-baseline.json" }, { "armId": "candidate-01", "candidateFile": "candidate-01.json" } ] }""");
            File.WriteAllText(Path.Combine(bundle, "candidates", "candidate-00-baseline.json"),
                "{ \"SchemaVersion\": 1, \"Plugins\": [], \"Provenance\": { \"arm\": \"without-selection\" } }");
            Record(null);
            Assert.Null(ReportChoice.PluginsChecked(bundle));   // mods as the profile has them
            Record("""[ { "mod": "Multi", "kept": ["Main.esp"], "leftOut": ["Lib.esm"], "switchedOn": [], "modOff": false, "looseFiles": true }, { "mod": "Two", "kept": ["B.esp", "C.esm"], "leftOut": ["D.esp"], "switchedOn": [], "modOff": false, "looseFiles": true } ]""");
            Assert.Equal("Checked only Main.esp of Multi; B.esp and C.esm of Two. The loose files in those mods' folders still load.", ReportChoice.PluginsChecked(bundle));
            Record("""[ { "mod": "Multi", "kept": ["Main.esp"], "leftOut": ["Lib.esm"], "switchedOn": [], "modOff": false, "looseFiles": false } ]""");
            Assert.Equal("Checked only Main.esp of Multi.", ReportChoice.PluginsChecked(bundle));   // R96: no loose files, no clause
            Record("""[ { "mod": "Multi", "kept": ["Extra.esp", "Lib.esm", "Main.esp"], "leftOut": [], "switchedOn": ["Extra.esp"], "modOff": false, "looseFiles": true } ]""");
            Assert.Equal("Checked Multi with Extra.esp, which MO2 has off.", ReportChoice.PluginsChecked(bundle));   // R79
            Record("""[ { "mod": "Multi", "kept": ["Extra.esp", "Main.esp"], "leftOut": ["Lib.esm"], "switchedOn": ["Extra.esp"], "modOff": false, "looseFiles": true } ]""");
            Assert.Equal("Checked only Extra.esp and Main.esp of Multi, with Extra.esp, which MO2 has off. The loose files in the mod's folder still load.", ReportChoice.PluginsChecked(bundle));
            // V1-2: the record runcontrol writes for p59r (Main.esp ticked, its loading copy in MO2's overwrite): not named checked
            Record("""[ { "mod": "Multi", "kept": ["Main.esp"], "leftOut": ["Extra.esp", "Lib.esm"], "switchedOn": [], "modOff": false, "looseFiles": true, "unseen": [ { "plugin": "Main.esp", "where": "overwrite", "replaced": true } ] } ]""");
            Assert.Equal("Checked none of Multi's plugins. Main.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot see it. "
                         + "The loose files in the mod's folder still load.", ReportChoice.PluginsChecked(bundle));
            // B0c: the results' line shows only which plugins were checked; the whole headline is its tooltip
            Assert.Equal("Checked none of Multi's plugins.", ReportChoice.PluginsCheckedParts(bundle).Shown);
            File.WriteAllText(cand, "{ not json");
            Assert.StartsWith("Which plugins this scan checked cannot be read from ", ReportChoice.PluginsChecked(bundle));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>B4 on the run copy, a scan made before the choice existed: opened as the app opens it, it is listed in today's
    /// choice and its results say the scan did not record one.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopySaysItDidNotRecordItsChoice()
    {
        var c = Read();
        Assert.Null(ReportChoice.Of(RunCopy!));
        var listed = ReportChoice.ListIn(c.Whole, RunCopy!, ReportMode.Everything);
        Assert.Equal(ReportMode.Everything, listed.Mode);
        Assert.False(listed.ModeRecorded);
        Assert.StartsWith("This scan did not record what it reports.", ReportChoice.Heading(listed.Mode!.Value, listed.ModeRecorded));
    }

    /// <summary>B6: a mesh row's side is the mod folder whose mesh is used. The trusted set holds the folder each trusted
    /// plugin was read from, so a mesh from a master's own folder is the mod's own; a folder that provides no trusted plugin
    /// (a loose-mesh mod) stays a party outside, a conflict; the overwrite layer is never trusted.</summary>
    [Fact]
    public void AMeshFromAMastersOwnFolderIsTrusted()
    {
        string? Folder(string p) => p switch { "Lib.esm" => "Lib Mod", "Mod.esp" => "The Mod", "Other.esp" => "Other Mod", _ => null };
        var scope = new ScanScope(new[] { "Mod.esp" }, Heads, Folder);
        Assert.Contains("Lib Mod", scope.Trusted);
        Assert.Contains("The Mod", scope.Trusted);
        Assert.DoesNotContain("Other Mod", scope.Trusted);
        Assert.DoesNotContain("Lib Mod", scope.Checked);                 // a master's folder is trusted, not checked
        Assert.Equal(RowScope.Own, scope.Of(new[] { "000801:Mod.esp", "Lib Mod" }, true));
        Assert.Equal(RowScope.Conflict, scope.Of(new[] { "000801:Mod.esp", "Loose Meshes" }, true));
        Assert.Equal(RowScope.Conflict, scope.Of(new[] { "000801:Mod.esp", "Other Mod" }, true));
        // without the folders (an older reader), a master's folder reads as a party outside
        Assert.Equal(RowScope.Conflict, new ScanScope(new[] { "Mod.esp" }, Heads).Of(new[] { "000801:Mod.esp", "Lib Mod" }, true));
    }

    /// <summary>B6 on the run copy, opened by the app's own reader: the trusted set learns its folders from the configuration
    /// the checks read. Sewers' masters are all base-game plugins read from the game's Data, so the folders it trusts are its
    /// own and Data, no other (WB_RUNCOPY_OUT gets the list and any mesh rows; the run copy has none).</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopyTrustsItsOwnFolderAndItsMastersData()
    {
        var c = Read();
        static bool IsPlugin(string t) => Path.GetExtension(t).ToLowerInvariant() is ".esm" or ".esp" or ".esl";
        var folders = c.Whole.Scope!.Trusted.Where(t => !IsPlugin(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
        var mesh = c.Whole.Rows.Where(r => r.Mesh is not null).ToList();
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "b6-mesh-rows.txt"),
                $"mesh rows: {mesh.Count}\ntrusted folders: {string.Join(", ", folders)}\n"
                + string.Join("\n", mesh.Select(r => $"{r.CheckId} {r.RefKey} folder {r.Mesh!.Folder}: {r.Standing}")));
        Assert.Equal(new[] { "Data", "Skyrim Sewers 4" }, folders);
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheCountsAndTheHeadlineFollowTheChoice()
    {
        var c = Read();
        static int Listed(BundleConflicts b) => b.Rows.Count + b.Findings.Count(f => f.Role != "counted, not a clash");
        static int Own(BundleConflicts b) => b.Rows.Count(r => r.Standing == RowScope.Own) + b.Findings.Count(f => f.Standing == RowScope.Own && f.Role != "counted, not a clash");
        var dflt = Launcher.ClashCounts(c.Default.Checks.Where(x => x.State == "ran"), null);
        var all = Launcher.ClashCounts(c.Everything.Checks.Where(x => x.State == "ran"), null);
        // rows of a check that has no status line are listed under their own heading and counted nowhere
        var statused = c.Default.Checks.Select(x => x.CheckId).ToHashSet();
        int listedDefault = c.Default.Rows.Count(r => statused.Contains(r.CheckId)) + c.Default.Findings.Count(f => statused.Contains(f.CheckId) && f.Role != "counted, not a clash");
        Assert.Equal(listedDefault, dflt.Total);
        Assert.Equal(dflt.Total, all.Total);                                      // the clashes are the same in both choices
        int ownAll = c.Everything.Checks.Where(x => x.State == "ran").Sum(x => x.Own);
        Assert.Equal(Own(c.Everything), ownAll);
        // R64: the default lists none of the mod's own rows, but counts them in every choice
        Assert.Equal(0, c.Default.Checks.Sum(x => x.OwnShown));
        Assert.Equal(ownAll, c.Default.Checks.Where(x => x.State == "ran").Sum(x => x.Own));
        Assert.True(Listed(c.Everything) > Listed(c.Default));
        int with = dflt.Per.Count(kv => kv.Value > 0);
        var lineDefault = ScanPipeline.DoneLine(c.Mod, with, dflt.Total, null);
        var lineAll = ScanPipeline.DoneLine(c.Mod, with, all.Total, ownAll);
        Assert.DoesNotContain("itself", lineDefault);
        Assert.EndsWith($"issues in {c.Mod} itself.", lineAll);
        Assert.Contains(ownAll.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " issues", lineAll);
        Assert.Equal($"Review {dflt.Total:N0} clash{(dflt.Total == 1 ? "" : "es")}", StartPage.For(false, true, dflt.Total, true, null).Main);
        // the counts before and after, per check and section, for STATUS (WB_RUNCOPY_OUT names the file's folder)
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"rows listed per choice, before one clash, one row merges: default {dflt.Total}, everything {all.Total} and {ownAll} own (the headline the app shows counts a merged clash once: b7-headline.txt)");
            sb.AppendLine("check | section | before (all rows read) | conflict | own | not about the mod | not tested | cannot be sorted | default lists | everything lists");
            foreach (var g in c.Whole.Rows.Select(r => (r.CheckId, Kind: r.Kind.Split('@')[0], r.Standing))
                         .Concat(c.Whole.Findings.Select(f => (f.CheckId, Kind: FindingWords.KindTitle(f.Kind), f.Standing)))
                         .GroupBy(x => (x.CheckId, x.Kind)).OrderBy(g => g.Key.CheckId, StringComparer.Ordinal).ThenBy(g => g.Key.Kind, StringComparer.Ordinal))
            {
                int n(RowScope s) => g.Count(x => x.Standing == s);
                sb.AppendLine($"{g.Key.CheckId} | {g.Key.Kind} | {g.Count()} | {n(RowScope.Conflict)} | {n(RowScope.Own)} | {n(RowScope.NotAboutMod)} | {n(RowScope.NotTested)} | {n(RowScope.Unsorted)} | {n(RowScope.Conflict)} | {n(RowScope.Conflict) + n(RowScope.Own) + n(RowScope.Unsorted)}");
            }
            sb.AppendLine($"total | | {c.Whole.Rows.Count + c.Whole.Findings.Count} | | | | | | {c.Default.Rows.Count + c.Default.Findings.Count} | {c.Everything.Rows.Count + c.Everything.Findings.Count}");
            foreach (var s in c.Everything.Checks) sb.AppendLine($"status {s.CheckId}: {s.State}, rows {s.Rows}, own {s.Own}, not tested {s.NotTested} ({s.NotTestedWhy})");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "report-choice-counts.txt"), sb.ToString());
        }
    }
}
