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
