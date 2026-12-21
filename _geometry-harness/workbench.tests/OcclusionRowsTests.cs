using System.Text.Json;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

[Trait("tier", "unit")]
public sealed class OcclusionRowsTests
{
    internal sealed class Fixture : IDisposable
    {
        internal string Root = Path.Combine(Path.GetTempPath(), "wb-occlusion-" + Guid.NewGuid().ToString("N"));
        internal string Primary => Path.Combine(Root, "outputs", "occlusion", "result.json");
        internal string Verify => Path.Combine(Root, "verify.json");
        internal OcclusionCheckReport Report;
        internal Fixture()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Primary)!);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Primary)!, "checkpoint.jsonl"), "checkpoint bytes");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(Primary)!, "render.json"), "render bytes");
            OcclusionArtifact Artifact(string p, string kind) => new(p, ConfigurationIdentity.Sha256File(Path.Combine(Path.GetDirectoryName(Primary)!, p)), kind);
            Report = new(OcclusionCheckReport.CurrentSchema, "held",
                ConfigurationIdentity.Compute("fixture", [], [], [], "load-time", "baseline"), ["Selected.esp"], "source-holder-worlds", ["interior cells unassessed"],
                "elapsed allowance", "render", false, new(true, 10, 4, 1, 6, false, 3, 1, 2, 2, 1), 120, "checkpoint.jsonl",
                [new("view-1", "000001:Plane.esp", "000002:Selected.esp", "00003C:Skyrim.esm", "000003:Skyrim.esm",
                    [100, 200, 300], [612, 200, 300], 65, "Plane mod", "Selected mod", 1, 10, "occlusion-visible-band/1", "render.json")],
                [new("view-2", "missing blocker mesh")], [Artifact("checkpoint.jsonl", "checkpoint"), Artifact("render.json", "report")]);
            Write();
        }
        internal void Write() => File.WriteAllText(Primary, JsonSerializer.Serialize(Report, OcclusionCheckReport.Json));
        internal void Bundle()
        {
            const string key = "environment.occlusion__candidate-01";
            Directory.CreateDirectory(Path.Combine(Root, "receipts"));
            Directory.CreateDirectory(Path.Combine(Root, "registry"));
            File.Copy(Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "data", "check-registry.json"), Path.Combine(Root, "registry", "check-registry.json"));
            void Put(string p, object o) => File.WriteAllText(Path.Combine(Root, p), JsonSerializer.Serialize(o));
            Put("plan.json", new { planId = "occlusion-review", reviewArm = "candidate-01",
                arms = new[] { new { armId = "baseline", kind = "baseline" }, new { armId = "candidate-01", kind = "candidate" } },
                targets = new[] { new { name = "Selected.esp" } }, checks = new[] { new { checkId = OcclusionRows.CheckId, evidence = new { strength = "calibrated-inference" } } } });
            string[] paths = ["outputs/occlusion/result.json", "outputs/occlusion/render.json", "outputs/occlusion/checkpoint.jsonl"];
            Put("receipts/" + key + ".json", new { checkId = OcclusionRows.CheckId, armId = "candidate-01", result = new { execution = "completed" },
                validation = new { accepted = true }, outputs = paths.Select(p => new { path = p }).ToArray() });
            Put("verify.json", new { bundle = new { structurallyValid = true, complete = true, defects = Array.Empty<string>(), mismatched = Array.Empty<string>(), missing = Array.Empty<string>() },
                toolIdentity = new { guarantee = "verified" }, receiptOutputs = paths.Select(p => new { receipt = key, recordedPath = p, path = p, present = true, matches = true, sha256 = ConfigurationIdentity.Sha256File(Path.Combine(Root, p)) }).ToArray() });
        }
        public void Dispose() => Directory.Delete(Root, true);
    }

    [Fact]
    public void One_pixel_possible_witness_and_unknown_work_are_retained()
    {
        using var f = new Fixture(); var (rows, lines, pending) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        var row = Assert.Single(rows);
        Assert.True(pending); Assert.Null(row.NewOnArm); Assert.Equal(1, row.Occlusion!.InBandPixels);
        Assert.Contains("may hide", row.Summary); Assert.Contains("Check in game", row.Summary);
        Assert.Contains(lines, x => x.Contains("6 not attempted")); Assert.Contains(lines, x => x.Contains("1 unassessed"));
        Assert.Contains(lines, x => x.Contains("missing blocker mesh")); Assert.Contains(lines, x => x.Contains("interior cells unassessed"));
    }

    [Fact]
    public void Multiple_cameras_for_one_object_are_one_possible_problem()
    {
        using var f = new Fixture();
        var w = f.Report.Witnesses.Single();
        var wide = w with { ViewId = "view-3", Eye = [110, 200, 300], InBandPixels = 8 };
        var other = w with { ViewId = "view-4", Content = "000006:Selected.esp" };
        f.Report = f.Report with { Witnesses = [w, wide, other],
            Coverage = f.Report.Coverage with { CandidateViews = 5, MeasuredViews = 4 } };
        f.Write();
        var (rows, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Equal(2, rows.Count);
        Assert.Contains(lines, line => line.Contains("2 possible") && line.Contains("3 viewpoints"));
        var pair = Assert.Single(rows, r => r.RefKey == w.Content);
        Assert.Equal(wide.ViewId, pair.Occlusion!.ViewId);
        Assert.Equal(new[] { wide.ViewId, w.ViewId }, pair.ObserverViews.Select(v => v.ViewId));
        Assert.Equal(w.Eye, OcclusionRows.Request(pair.ObserverViews[1], new("instance", "profile", "game", "order", "fixture")).Camera!.Eye);
        Assert.Equal(2, f.Report.PossiblePairs().Count());
        f.Report = f.Report with { Witnesses = [other, wide, w] };
        f.Write();
        var again = OcclusionRows.Read(f.Primary, "calibrated-inference").Rows;
        Assert.Equal(pair.Identity, Assert.Single(again, r => r.RefKey == w.Content).Identity);
    }

    [Fact]
    public void Each_saved_camera_is_selectable_in_the_viewpoint_menu()
    {
        using var f = new Fixture();
        var w = f.Report.Witnesses.Single();
        var other = w with { ViewId = "view-3", Eye = [110, 200, 300], Cell = "000005:Skyrim.esm" };
        var chosen = new List<OcclusionWitness>();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var menu = OcclusionRows.ViewMenu([w, other], chosen.Add);
                foreach (System.Windows.Controls.MenuItem item in menu.Items)
                    item.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Equal(new[] { w, other }, chosen);
    }

    [Fact]
    public void Observer_camera_is_read_only_and_does_not_land_on_the_hidden_object()
    {
        using var f = new Fixture(); var w = f.Report.Witnesses[0];
        var request = OcclusionRows.Request(w, new("instance", "profile", "game", "order", "fixture"));
        Assert.Equal(w.Cell, request.Cell); Assert.Null(request.LandOn); Assert.True(request.ReadOnly);
        Assert.Equal(w.Eye, request.Camera!.Eye); Assert.Equal(w.LookAt, request.Camera.Look); Assert.Equal(65, request.Camera.Fov);
        var (yaw, pitch) = WorklistIo.Aim(request.Camera); Assert.Equal(90, yaw); Assert.Equal(0, pitch);
    }

    [Fact]
    public void Unknown_inventory_is_not_an_empty_success()
    {
        using var f = new Fixture(); f.Report = f.Report with { Checkpoint = null, Witnesses = [], UnassessedViews = [], Artifacts = [],
            Coverage = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0) }; f.Write();
        var (rows, lines, pending) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Empty(rows); Assert.True(pending); Assert.Contains(lines, x => x.Contains("could not count the plane and object pairs"));
        Assert.Contains(lines, x => x.Contains("choose Continue to find outdoor areas again."));   // round 7: said in words, not "retries scope preparation"
    }

    [Fact]
    public void A_stop_while_listing_pairs_says_so_in_one_sentence()
    {
        using var f = new Fixture(); f.Report = f.Report with { Checkpoint = null, Witnesses = [], UnassessedViews = [], Artifacts = [],
            Coverage = new(true, null, 0, 0, null, false, 0, 0, 0, 0, 0) }; f.Write();
        var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Contains("Pairs: the search stopped while it was still listing which plane and object pairs to look at, so no pair has been looked at yet", lines);
        Assert.DoesNotContain(lines, x => x.Contains("of  visited") || x.Contains(",  not attempted"));
    }

    [Fact]
    public void Control_a_finished_inventory_keeps_its_pair_line()
    {
        using var f = new Fixture(); var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Contains("Plane and object pairs: 4 of 10 visited, 1 unassessed, 6 not attempted", lines);
    }

    static void SetReportField(string path, string name, long? value)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        node.Remove(name);
        if (value is { } v) node[name] = v;
        File.WriteAllText(path, node.ToJsonString());
    }

    [Fact]
    public void Scope_lines_state_the_reach_and_the_pairs_it_left_out()
    {
        using var f = new Fixture(); SetReportField(f.Primary, "pairsBeyondReach", 37);
        var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Contains("Scope limit: the search can leave out objects more than 6,144 units across the ground from a plane's viewing places; "
            + "37 plane and object pairs were left out this way, and a hiding among them would not be found", lines);
    }

    [Fact]
    public void Scope_lines_of_an_older_report_state_the_reach_without_a_count()
    {
        using var f = new Fixture(); SetReportField(f.Primary, "pairsBeyondReach", null);
        var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Contains("Scope limit: the search can leave out objects more than 6,144 units across the ground from a plane's viewing places; "
            + "a plane can hide such an object, and the search might not find it", lines);
    }

    [Fact]
    public void Control_unassessed_views_group_by_the_probe_sentence()
    {
        // The three sentences are occlprobe's (OcclDirectedViews); the app prints what the report carries.
        const string water = "the water level at this viewing place could not be read, so SkyWright cannot tell whether a player would stand in water there";
        const string floor = "no floor was found under the navmesh at this viewing place, so SkyWright cannot tell where a player would stand there";
        const string navmesh = "the navmesh gave no answer about a walkable spot at this viewing place, so SkyWright cannot tell whether a player can stand there";
        using var f = new Fixture(); f.Report = f.Report with { UnassessedViews = [new("view-a", water, "geometry"),
            new("view-b", floor, "geometry"), new("view-c", water, "geometry"), new("view-d", navmesh, "geometry")] }; f.Write();
        var (_, lines, _) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.Contains("Unassessed views: 2 — " + water, lines);
        Assert.Contains("Unassessed views: 1 — " + floor, lines);
        Assert.Contains("Unassessed views: 1 — " + navmesh, lines);
        Assert.DoesNotContain(lines, x => x.Contains("NoNavmeshAnswer") || x.Contains("WaterUnknown") || x.Contains("FloorUnknown"));
    }

    [Fact]
    public void A_possible_view_says_what_was_measured_and_how_to_check_it()
    {
        using var f = new Fixture(); f.Bundle();
        var bundle = BundleConflicts.Read(f.Root, "candidate-01", f.Verify, "fixture verified");
        var row = Assert.Single(bundle.Rows);
        Assert.Contains("1 pixel", row.Summary);
        Assert.Contains("same viewpoint", row.Summary);
        Assert.Contains("without the plane", row.Summary);
        Assert.Contains("Coverage is incomplete", CheckStatusWords.Short(Assert.Single(bundle.Checks)));
    }

    [Theory]
    [InlineData(0, 0, 0, false, "No possible disappearance in the assessed views")]
    [InlineData(1, 0, 0, false, "Coverage is incomplete")]
    [InlineData(0, 1, 0, false, "Coverage is incomplete")]
    [InlineData(0, 0, 1, false, "Coverage is incomplete")]
    [InlineData(0, 0, 0, true, "Coverage is incomplete")]
    public void A_finished_search_distinguishes_assessed_views_from_gaps(int pairs, int records, int dependencies, bool refused, string expected)
    {
        using var f = new Fixture();
        f.Report = f.Report with { SearchFinished = true, Stop = "finite search completed", Witnesses = [],
            Coverage = new(true, 2, 2, pairs, 0, true, 1, 0, 1, records, dependencies),
            UnassessedViews = refused ? [new("view-1", "missing blocker mesh")] : [] };
        f.Write(); f.Bundle();
        var bundle = BundleConflicts.Read(f.Root, "candidate-01", f.Verify, "fixture verified");
        Assert.Empty(bundle.Rows); Assert.False(bundle.OcclusionPending);
        var check = Assert.Single(bundle.Checks);
        foreach (var line in new[] { CheckStatusWords.Short(check), CheckStatusWords.Rows(check) })
        {
            Assert.Contains(expected, line);
            Assert.Contains(refused ? "0 assessed" : "1 assessed", line);
            Assert.DoesNotContain("Finished checking the selected views", line);
            if (refused) Assert.Contains("missing blocker mesh", line);
            if (pairs + records + dependencies > 0 || refused)
                Assert.DoesNotContain("No possible disappearance in the assessed views", line);
        }
    }

    [Fact]
    public void Finished_without_a_render_does_not_claim_a_clear_view()
    {
        using var f = new Fixture();
        f.Report = f.Report with { SearchFinished = true, Stop = "finite search completed", Witnesses = [],
            UnassessedViews = [], Coverage = new(true, 1, 1, 0, 0, true, 0, 0, 0, 0, 0) };
        f.Write();
        var (_, lines, pending) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.False(pending);
        Assert.Contains(lines, x => x.Contains("No view required a pixel check"));
        Assert.DoesNotContain(lines, x => x.Contains("No possible disappearance in the assessed views"));
    }

    [Fact]
    public void Finite_completion_keeps_the_held_limit()
    {
        using var f = new Fixture(); f.Report = f.Report with { SearchFinished = true, Stop = "finite search completed", Coverage = new(true, 10, 10, 1, 0, true, 2, 0, 2, 2, 1) }; f.Write();
        var (_, lines, pending) = OcclusionRows.Read(f.Primary, "calibrated-inference");
        Assert.False(pending); Assert.Contains(lines, x => x.Contains("Other viewpoints may still show problems"));
    }

    [Fact]
    public void Verified_bundle_preserves_partial_rows_and_coverage_on_the_review_arm()
    {
        using var f = new Fixture(); f.Bundle();
        var bundle = BundleConflicts.Read(f.Root, "candidate-01", f.Verify, "fixture verified");
        Assert.True(bundle.OcclusionPending); Assert.Single(bundle.Rows); Assert.NotNull(bundle.Rows[0].Occlusion);
        Assert.Equal(0, bundle.RowsBefore); var check = Assert.Single(bundle.Checks);
        Assert.Contains("6 not attempted", CheckStatusWords.Rows(check)); Assert.Null(check.Before);
    }

    [Theory]
    [InlineData("result.json")]
    [InlineData("render.json")]
    [InlineData("checkpoint.jsonl")]
    public void Changed_evidence_refuses_review(string file)
    {
        using var f = new Fixture(); f.Bundle(); File.AppendAllText(Path.Combine(Path.GetDirectoryName(f.Primary)!, file), " ");
        Assert.ThrowsAny<Exception>(() => BundleConflicts.Read(f.Root, "candidate-01", f.Verify, "old verification"));
    }

    [Fact]
    public void Held_occlusion_requires_explicit_selection_and_other_held_checks_stay_disabled()
    {
        var l = new Launcher(); l.SelectProbes(["all"]); Assert.DoesNotContain(OcclusionRows.CheckId, l.Probes);
        l.SelectProbes([OcclusionRows.CheckId]); Assert.Equal(OcclusionRows.CheckId, Assert.Single(l.Probes));
        using var entry = JsonDocument.Parse(JsonSerializer.Serialize(Launcher.EvaluationSelection(l.Probes, "standard", Path.GetTempPath())));
        Assert.Equal(OcclusionRows.CheckId, Assert.Single(entry.RootElement.GetProperty("optIn").EnumerateArray()).GetString());
        Assert.NotNull(l.WhyNotHere(new("held-fixture", "probe-json", "fixture", "fixture", true, "held for evidence")));
    }
}
