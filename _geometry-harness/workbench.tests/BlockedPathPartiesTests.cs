using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>B1 (item 61 (a)): a blocked path has two parties, the object in the way and the ground it stands across. blockprobe
/// writes each row's ground: the navmesh record(s) the tested path is on and every plugin with a version of them
/// (GroundNavmeshes, GroundBy). The app takes those plugins as parties, so a mod's object across another mod's navmesh is a
/// conflict; a row that does not record its ground (a scan made before) cannot be sorted and is never the mod's own.</summary>
[Trait("tier", "unit")]
public sealed class BlockedPathPartiesTests
{
    static IReadOnlyList<string>? Heads(string p) => p switch
    {
        "Mod.esp" => new[] { "Skyrim.esm" },
        "Skyrim.esm" => Array.Empty<string>(),
        "Other.esp" => new[] { "Skyrim.esm" },
        _ => null,
    };

    static object Row(string fk, string[] by, string[]? groundBy) => groundBy is null
        ? new { Verdict = "Blocked", FormKey = fk, Cell = "ModCell", Mesh = "meshes\\x.nif", By = by, Touched = 3, Navcut = false, Why = "w" }
        : new { Verdict = "Blocked", FormKey = fk, Cell = "ModCell", Mesh = "meshes\\x.nif", By = by, Touched = 3, Navcut = false, Why = "w",
                GroundNavmeshes = new[] { "000900:Skyrim.esm" }, GroundBy = groundBy };

    /// <summary>The rows as the app reads them, from a rows file of the shape blockprobe writes.</summary>
    static Dictionary<string, FindingRow> ReadRows(params object[] rows)
    {
        var path = Path.Combine(Path.GetTempPath(), $"b1-rows-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { Probe = "blockprobe", Schema = "route-cut-rows/1", Rows = rows }));
        try { return FindingReaders.Read("geometry.route-cut", path, _ => null).Where(f => f.RefKey is not null).ToDictionary(f => f.RefKey!); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ABlockedPathsGroundIsItsSecondParty()
    {
        var scope = new ScanScope(new[] { "Mod.esp" }, Heads);
        var r = ReadRows(
            Row("000801:Mod.esp", new[] { "Mod.esp" }, new[] { "Skyrim.esm", "Other.esp" }),   // the mod's object on another mod's navmesh
            Row("000802:Mod.esp", new[] { "Mod.esp" }, new[] { "Skyrim.esm", "Mod.esp" }),     // on its own and its master's
            Row("000803:Mod.esp", new[] { "Mod.esp" }, null),                                   // a scan made before: ground not recorded
            Row("000804:Other.esp", new[] { "Other.esp" }, null));                              // not recorded, but a party is outside
        Assert.Equal(new[] { "Skyrim.esm", "Other.esp" }, r["000801:Mod.esp"].GroundParties);
        Assert.False(r["000801:Mod.esp"].SecondPartyUnknown);
        Assert.True(r["000803:Mod.esp"].SecondPartyUnknown);
        Assert.Equal(RowScope.Conflict, scope.Of(r["000801:Mod.esp"]));
        Assert.Equal(RowScope.Own, scope.Of(r["000802:Mod.esp"]));
        Assert.Equal(RowScope.Unsorted, scope.Of(r["000803:Mod.esp"]));
        Assert.Equal(RowScope.NotAboutMod, scope.Of(r["000804:Other.esp"]));
        // a row that cannot be sorted is listed under "Everything" only; the default says it in one line
        Assert.False(ScanScope.Listed(RowScope.Unsorted, ReportMode.LoadOrder));
        Assert.True(ScanScope.Listed(RowScope.Unsorted, ReportMode.Everything));
        Assert.Equal("3 row(s) could not be sorted; scan again", ScanScope.UnsortedLine(3));
    }

    /// <summary>B30: the ground's party is the plugin that wins the navmesh in the checked load order (GroundBy), never every
    /// plugin with a version of it; the others (GroundEditors) are named in the row's tooltip. Three cases for the checked
    /// Mod.esp: it wins the navmesh (its own issue, though Other.esp also edited it), its master wins it (its own issue), another
    /// mod wins it (a conflict).</summary>
    [Fact]
    public void A_blocked_paths_ground_party_is_the_navmeshs_winner()
    {
        var scope = new ScanScope(new[] { "Mod.esp" }, Heads);
        object R(string fk, string winner, string[] editors) => new
        {
            Verdict = "Blocked", FormKey = fk, Cell = "ModCell", Mesh = "meshes\\x.nif", By = new[] { "Mod.esp" }, Touched = 3, Navcut = false, Why = "w",
            GroundNavmeshes = new[] { "000900:Skyrim.esm" }, GroundBy = new[] { winner }, GroundEditors = editors,
        };
        var r = ReadRows(R("000811:Mod.esp", "Mod.esp", new[] { "Skyrim.esm", "Other.esp" }),
                         R("000812:Mod.esp", "Skyrim.esm", new[] { "Other.esp" }),
                         R("000813:Mod.esp", "Other.esp", new[] { "Skyrim.esm", "Mod.esp" }));
        Assert.Equal(RowScope.Own, scope.Of(r["000811:Mod.esp"]));
        Assert.Equal(RowScope.Own, scope.Of(r["000812:Mod.esp"]));
        Assert.Equal(RowScope.Conflict, scope.Of(r["000813:Mod.esp"]));
        Assert.Equal(new[] { "Skyrim.esm", "Other.esp" }, r["000811:Mod.esp"].GroundEditors);
        var tip = FindingWords.Line(new RankedFinding(0, r["000811:Mod.esp"], true, "", 0), manual: false);
        Assert.Contains("the navmesh is also edited by Skyrim.esm, Other.esp, but Mod.esp wins it", tip);
    }

    /// <summary>B13: an object beside a navcut box, on a triangle the cut took out whole, is a row of its own the check could not
    /// judge, with its reason in a modder's words; the app lists it as not tested and says that reason, never the verdict's
    /// generic one.</summary>
    [Fact]
    public void AnObjectBesideANavcutBoxIsNotTestedWithItsOwnReason()
    {
        const string why = "a navcut box cuts part of the navmesh triangle it stands on, and SkyWright takes that whole triangle out, so it was not tested";
        var r = ReadRows(new { Verdict = "Unjudgeable", FormKey = "000805:Mod.esp", Cell = "ModCell", Mesh = "meshes\\fence.nif", By = new[] { "Mod.esp" },
                               Touched = 0, Navcut = false, Why = why, NotTested = why, GroundNavmeshes = new[] { "000900:Skyrim.esm" }, GroundBy = new[] { "Skyrim.esm" } },
                         new { Verdict = "Unjudgeable", FormKey = "000806:Mod.esp", Cell = "ModCell", Mesh = "meshes\\x.nif", By = new[] { "Mod.esp" },
                               Touched = 0, Navcut = false, Why = "w", GroundNavmeshes = new[] { "000900:Skyrim.esm" }, GroundBy = new[] { "Skyrim.esm" } });
        Assert.True(ScanScope.NotTested(r["000805:Mod.esp"]));
        Assert.Equal(why, ScanScope.NotTestedWhy(r["000805:Mod.esp"]));
        Assert.Equal(FindingReaders.RouteNotJudged("Unjudgeable"), ScanScope.NotTestedWhy(r["000806:Mod.esp"]));
    }

    /// <summary>A rows file blockprobe wrote since B1 (WB_ROUTE_ROWS, on the run copy's order), read by the app's own reader
    /// and sorted by the run copy's own scope (WB_RUNCOPY_BUNDLE): every row records its ground, so none is left unsorted, and
    /// each row's ground plugins are the plugins with a version of the navmesh it names.</summary>
    [WhenSetFact("WB_ROUTE_ROWS", "WB_RUNCOPY_BUNDLE")]
    public void ANewScanRecordsEveryBlockedPathsGround()
    {
        var path = Environment.GetEnvironmentVariable("WB_ROUTE_ROWS")!;
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        var scope = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict").Scope!;
        var rows = FindingReaders.Read("geometry.route-cut", path, _ => null).Where(f => f.RefKey is not null).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, f => Assert.False(f.SecondPartyUnknown, $"{f.RefKey} does not record its ground"));
        Assert.All(rows, f => Assert.NotEmpty(f.GroundParties!));
        var standing = rows.Where(f => !ScanScope.NotTested(f)).GroupBy(f => scope.Of(f)).ToDictionary(g => g.Key, g => g.Count());
        Assert.False(standing.ContainsKey(RowScope.Unsorted));
        if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
            File.WriteAllText(Path.Combine(outDir, "blocked-path-parties.txt"),
                string.Join("\n", standing.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: {kv.Value}"))
                + "\n\nground plugins of each conflict row:\n"
                + string.Join("\n", rows.Where(f => !ScanScope.NotTested(f) && scope.Of(f) == RowScope.Conflict).Select(f => $"{f.RefKey} {f.Cell}: by {string.Join(", ", f.Parties ?? Array.Empty<string>())}; ground {string.Join(", ", f.GroundParties!)}")));
        // Sewers' blocked paths (2026-12-08, blockprobe at B1 on the run copy's order): all 226 are on navmesh only Sewers and its
        // masters edit (225 in its own interiors, one in Windhelm on Skyrim.esm's navmesh that Dragonborn.esm and Sewers edit)
        Assert.Equal(226, standing.GetValueOrDefault(RowScope.Own));
        Assert.Equal(0, standing.GetValueOrDefault(RowScope.Conflict));
    }
}
