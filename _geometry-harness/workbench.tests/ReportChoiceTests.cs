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

    static string Plugin(string party) => party.Contains(':') ? party[(party.IndexOf(':') + 1)..] : party;

    /// <summary>Every plugin a row names as taking part, read off the row itself.</summary>
    static IEnumerable<string> PartyPlugins(ConflictRow r) =>
        new[] { r.A, r.B, r.RefKey, r.OtherKey, r.Mesh?.Folder }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Plugin(p!));
    static IEnumerable<string> PartyPlugins(FindingRow r) =>
        new[] { r.A, r.B, r.RefKey, r.OtherKey }.Concat(r.Parties ?? Array.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => Plugin(p!));

    static bool AllTrusted(IEnumerable<string> plugins, HashSet<string> trusted) { var l = plugins.ToList(); return l.Count > 0 && l.All(trusted.Contains); }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysTrustedSetIsTheModAndItsMasters()
    {
        var c = Read();
        Assert.NotNull(c.Whole.Scope);
        Assert.False(c.Whole.Scope!.Blind);
        Assert.Equal(c.Oracle.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), c.Whole.Scope.Trusted.Where(p => p.Contains('.')).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void ByDefaultNoListedRowHasOnlyTrustedParties()
    {
        var c = Read();
        var bad = c.Default.Rows.Where(r => AllTrusted(PartyPlugins(r), c.Oracle)).Select(r => r.Identity)
            .Concat(c.Default.Findings.Where(f => AllTrusted(PartyPlugins(f), c.Oracle)).Select(f => f.Identity)).ToList();
        Assert.True(bad.Count == 0, $"{bad.Count} row(s) listed by default have only the mod and its masters as parties: {string.Join(", ", bad.Take(5))}");
        // and every listed row is about the mod and reaches outside it
        Assert.All(c.Default.Rows, r => Assert.Equal(RowScope.Conflict, r.Standing));
        Assert.All(c.Default.Findings, f => Assert.Equal(RowScope.Conflict, f.Standing));
    }

    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void EverythingListsTheModsOwnIssuesToo()
    {
        var c = Read();
        int own = c.Everything.Rows.Count(r => AllTrusted(PartyPlugins(r), c.Oracle)) + c.Everything.Findings.Count(f => AllTrusted(PartyPlugins(f), c.Oracle));
        Assert.True(own > 0, "Everything lists no row whose parties are all the mod and its masters");
        // everything the default lists, and the mod's own issues besides
        Assert.Subset(c.Everything.Findings.Select(f => f.Identity).ToHashSet(), c.Default.Findings.Select(f => f.Identity).ToHashSet());
        Assert.Subset(c.Everything.Rows.Select(r => r.Identity).ToHashSet(), c.Default.Rows.Select(r => r.Identity).ToHashSet());
        Assert.Equal(c.Default.Rows.Count + c.Default.Findings.Count + own, c.Everything.Rows.Count + c.Everything.Findings.Count);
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
        Assert.Contains("226 not sorted", CheckStatusWords.Short(all));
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
        // open: a check whose rows are all the mod's own (or unsorted) has no clash and no pill
        var per = new Dictionary<string, int> { ["a"] = 4, ["b"] = 0, ["c"] = 0 };
        var open = Finished(new[] { ("a", 5), ("b", 3), ("c", 0) }, per);
        Assert.Equal(1, StartPage.WithClashes(open, (per, 4)));
        Assert.Equal(("4 to review", true), ScanPipeline.DoneWord(open.Checks[0]));
        Assert.Equal(("nothing found", false), ScanPipeline.DoneWord(open.Checks[1]));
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
        var open = Finished(ledger, dflt.Per);
        int with = StartPage.WithClashes(open, dflt)!.Value;
        Assert.Equal(dflt.Per.Count(kv => kv.Value > 0), with);
        Assert.True(with < ledgerFound, $"the ledger has {ledgerFound} checks with rows; the default lists clashes in {with}");
        var route = open.Checks.Single(x => x.Id == "geometry.route-cut");
        Assert.Equal(("nothing found", false), ScanPipeline.DoneWord(route));
        Assert.Equal(ScanPipeline.DoneLine(c.Mod, with, dflt.Total, null), StartPage.FinishedLine(c.Mod, open, with, dflt.Total));
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "b2-finished-line.txt"),
                $"checks with rows in the ledger: {ledgerFound}\nchecks with clashes in the default: {with}\nfinished line, results open: {StartPage.FinishedLine(c.Mod, open, with, dflt.Total)}\n"
                + $"finished line, results not open: {StartPage.FinishedLine(c.Mod, closed, null, null)}\n"
                + string.Join("\n", open.Checks.Select(x => $"{x.Id}: ledger rows {ledger.Single(l => l.CheckId == x.Id).Rows}, pill {ScanPipeline.DoneWord(x)}")));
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
            Assert.Equal("This scan did not record what it reports. Showing only conflicts with your load order.", ReportChoice.Heading(older.Mode!.Value, older.ModeRecorded));
            Assert.True((older.Whole ?? older).In(ReportMode.Everything).ModeRecorded);   // the modder's own choice, as ApplyReport lists it
            ReportChoice.Write(dir, ReportMode.Everything);
            var recorded = ReportChoice.ListIn(whole, bundle, ReportMode.LoadOrder);
            Assert.Equal(ReportMode.Everything, recorded.Mode);
            Assert.True(recorded.ModeRecorded);
            Assert.Equal("Showing everything, the mod's own issues too.", ReportChoice.Heading(recorded.Mode!.Value, recorded.ModeRecorded));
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
        Assert.Equal(0, c.Default.Checks.Sum(x => x.Own));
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
            sb.AppendLine($"headline, default: {lineDefault}");
            sb.AppendLine($"headline, everything: {lineAll}");
            sb.AppendLine("check | section | before (all rows read) | conflict | own | not about the mod | not tested | default lists | everything lists");
            foreach (var g in c.Whole.Rows.Select(r => (r.CheckId, Kind: r.Kind.Split('@')[0], r.Standing))
                         .Concat(c.Whole.Findings.Select(f => (f.CheckId, Kind: FindingWords.KindTitle(f.Kind), f.Standing)))
                         .GroupBy(x => (x.CheckId, x.Kind)).OrderBy(g => g.Key.CheckId, StringComparer.Ordinal).ThenBy(g => g.Key.Kind, StringComparer.Ordinal))
            {
                int n(RowScope s) => g.Count(x => x.Standing == s);
                sb.AppendLine($"{g.Key.CheckId} | {g.Key.Kind} | {g.Count()} | {n(RowScope.Conflict)} | {n(RowScope.Own)} | {n(RowScope.NotAboutMod)} | {n(RowScope.NotTested)} | {n(RowScope.Conflict)} | {n(RowScope.Conflict) + n(RowScope.Own)}");
            }
            sb.AppendLine($"total | | {c.Whole.Rows.Count + c.Whole.Findings.Count} | | | | | {c.Default.Rows.Count + c.Default.Findings.Count} | {c.Everything.Rows.Count + c.Everything.Findings.Count}");
            foreach (var s in c.Everything.Checks) sb.AppendLine($"status {s.CheckId}: {s.State}, rows {s.Rows}, own {s.Own}, not tested {s.NotTested} ({s.NotTestedWhy})");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "report-choice-counts.txt"), sb.ToString());
        }
    }
}
