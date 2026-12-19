using HarnessShared;
using Workbench;
using SkyWright.Engine;
using Xunit;
using System.Text.Json;

namespace WorkbenchTests;

public sealed class PlacementReportingTests
{
    [Fact]
    public void Only_independent_fields_reach_the_list_even_without_geometry()
    {
        Conflict Row(string field, string kind = "LOST-EDIT") => new(kind, "A.esp", "B.esp", "Scale",
            [new ConflictRecord("000001:A.esp", "record", null)], [new ConflictRecord($"000001:A.esp#{field}#A.esp", "field", field)]) { Field = field };
        var file = new ConflictFile("recordprobe", "", "", [Row("Placement"), Row("Scale"), Row("Placement.Rotation"),
            Row("Base"), Row("EnableParent"), Row("Primitive"), Row("Scale", "MISSING-ASSET")]);
        var rows = BundleConflicts.FindingRowsOf(file, "records.contested-fields", null);
        Assert.Equal(4, rows.Count);
        Assert.Equal(7, file.Conflicts.Count);
        Assert.Contains(rows, r => r.Kind == "MISSING-ASSET");
        Assert.Empty(BundleConflicts.FindingRowsOf(file with { Conflicts = [Row("Scale") with { Field = null }] }, "records.contested-fields", null));
    }

    [Fact]
    public void Legacy_type_and_paths_control_the_decision_even_when_the_summary_says_scale()
    {
        Conflict Row(string type, params string[] paths) => new("LOST-EDIT", "A.esp", "B.esp", "Scale",
            [new ConflictRecord("000001:A.esp", "record", null) { Type = type, Paths = paths }]);
        var file = new ConflictFile("recordprobe", "", "", [Row("Static", "Scale"), Row("REFR", "Rotation.Z"),
            Row("PlacedObject", "Placement.Position", "Placement.Rotation"), Row("REFR", "Scale", "Primitive")]);
        Assert.Equal(new[] { "Scale", "Scale" }, PlacementEvidence.Project(file).Conflicts.Select(c => c.Necessary[0].Paths![0]));
    }

    [Fact]
    public void Inspect_verified_example_when_supplied()
    {
        if (Environment.GetEnvironmentVariable("SW_TRANSFORM_EXAMPLES") is not { } folder) return;
        foreach (var input in File.ReadLines(Path.Combine(folder, "examples.txt")))
        {
            var (name, dir) = (input.Split('|')[0], input.Split('|')[1]);
            if (name is "mark" or "fresh")
            {
                var arm = BundleConflicts.Open(dir, "candidate-02", Path.Combine(folder, name + "-candidate-verify.json"), RunEngine.OfBuiltIn(R3Bundle.Runcontrol));
                foreach (var id in new[] { LostEditRule.CellsCheck, LostEditRule.FieldsCheck })
                {
                    var c = Assert.Single(arm.Checks, c => c.CheckId == id);
                    Assert.Equal("rejected", c.State);
                    Assert.Null(c.Rows);
                    var (words, actOn) = Shell.CheckStateWords(c);
                    Assert.True(actOn);
                    Assert.Contains("No fields compared", words);
                    Assert.Contains(id == LostEditRule.CellsCheck ? "170" : "4,875", words);
                    Assert.Contains(name == "mark" ? "no candidate total" : "All candidate versions", words);
                    Assert.DoesNotContain("re-run", words);
                }
            }
            var b = BundleConflicts.Open(dir, "baseline", Path.Combine(folder, name + "-verify.json"), RunEngine.OfBuiltIn(R3Bundle.Runcontrol));
            foreach (var mode in Enum.GetValues<ReportMode>())
            {
                var view = b.In(mode);
                if (name == "inn" && mode == ReportMode.Everything)
                {
                    Assert.Equal(6, view.Rows.Count);
                    var pair = Assert.Single(view.Rows, r => r.RefKey == "000820:Skyrim.esm" && r.OtherKey == "000830:Inn.esp");
                    Assert.Equal(2, pair.History.Count);
                    Assert.Equal(2, view.Rows.Count(r => r.History.Count == 2));
                    Assert.Equal(4, view.Rows.Count(r => r.History.Count == 0));
                    Assert.Equal(3, view.PlacementHistory.Count);
                    Assert.Single(view.Findings);
                }
                if (name is "one" or "older") Assert.Equal(6, view.Rows.Count);
                if (name == "older")
                {
                    // Hold the verified geometry fixed. Vary only the availability of the old master
                    // comparison for the winning Position on 820. Never mutate a receipt or a plugin.
                    string[] plugins = ["Skyrim.esm", "Near.esm", "Inn.esp", "Later.esp"];
                    var nearer = new LostEditRule.MasterDelta("Near.esm",
                        ["Placement.Position=0,0,0 (Near.esm 0,0,200)"], true, plugins);
                    bool? Owns(bool readable) => LostEditRule.Owns("Placement.Position",
                        [new LostEditRule.MasterDelta("Skyrim.esm", [], readable, plugins), nearer],
                        "PlacedObject", RecordFieldScope.Shipped);
                    Assert.False(Owns(true));
                    Assert.Null(Owns(false));
                    var pairs = view.Rows.Where(r => r.RefKey == "000820:Skyrim.esm").Select(r => r.OtherKey).Order().ToArray();
                    Assert.Equal(new[] { "000830:Inn.esp", "000831:Inn.esp" }, pairs);
                    File.WriteAllText(Path.Combine(folder, $"ownership-{mode}.json"), JsonSerializer.Serialize(new {
                        withOlderMatch = Owns(true), unreadableOlder = Owns(false), pairs }));
                }
                if (name == "partial") Assert.Contains(view.Coverage, c => c.Status == "incomplete");
                if (name == "mark")
                {
                    Assert.Equal(356, view.PlacementHistory.Count);
                    Assert.Contains(view.Coverage, c => c.Status == "skipped");
                }
                File.WriteAllText(Path.Combine(folder, $"{name}-{mode}.json"), JsonSerializer.Serialize(new {
                    mode = mode.ToString(), view.Arm, view.Notes, view.Checks, view.Rows, view.Findings, view.Coverage, view.PlacementHistory,
                    counts = view.Checks.Select(c => new { c.CheckId, c.Rows, c.State, c.Why })
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }
}
