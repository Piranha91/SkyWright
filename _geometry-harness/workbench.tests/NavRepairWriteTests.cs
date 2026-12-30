using System.Text.Json;
using System.Text.Json.Nodes;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The full repair plan and its two corruption arms through the owned writer. This preserves the unique
/// controls from the retired module server test; NavRepairLaneTests also checks the UI's single L5 repair.</summary>
public sealed class NavRepairWriteWorld : IAsyncLifetime
{
    readonly NavRepairWorld _world = new();
    public JsonNode Plan { get; private set; } = null!;
    public (int Exit, JsonNode Doc) Control { get; private set; }
    public (int Exit, JsonNode Doc) VertexArm { get; private set; }
    public (int Exit, JsonNode Doc) NaviArm { get; private set; }
    public JsonNode Rechecked { get; private set; } = null!;
    /// <summary>The patched scan's own answer for each earlier finding, with its reason: what a wrong verdict is traced by.</summary>
    public JsonNode Answers { get; private set; } = null!;

    (int Exit, JsonNode Doc) Run(string name, string output, IEnumerable<string> args)
    {
        var (exit, text) = Recheck.Run(NavRepairWorld.Probe, args.ToArray(), Path.Combine(_world.Root, name + ".log"));
        Assert.True(exit is 0 or 1 && File.Exists(output), $"{name} exited {exit}: {text}");
        return (exit, JsonNode.Parse(File.ReadAllText(output))!);
    }

    public async Task InitializeAsync()
    {
        string planPath = Path.Combine(_world.Root, "plan.json"), baseline = Path.Combine(_world.Root, "nr-plan.json");
        string[] Common(string candidate) => ["--order", candidate, "--instance", _world.Instance,
            "--game", _world.Game, "--profile", "P", "--edge-tolerance", "8,64"];
        Plan = Run("plan", planPath, Common(_world.Candidate).Concat(["--emit", baseline, "--repair-plan", planPath])).Doc;
        Assert.NotEmpty(Plan["ops"]!.AsArray());
        Assert.DoesNotContain(Plan["plans"]!.AsArray(), p => (string?)p!["class"] == "use_version" && (string?)p["status"] != "refused");
        var target = new WriteTarget(_world.Instance, "P", _world.DataDir, _world.Output);

        async Task<(string Patch, int Exit, JsonNode Doc)> Write(string name, JsonObject? extra)
        {
            var opsJson = (JsonArray)Plan["ops"]!.DeepClone();
            if (extra is not null) opsJson.Add(extra);
            var ops = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(opsJson.ToJsonString())!;
            await using var writer = PatchWriter.OpenInProcess(target, Path.Combine(_world.Root, "writer-" + name), TestCorpus.Path, _ => { });
            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            string plugin = name + ".esp";
            var gate = await RepairParentGate.CheckAsync(writer, ops, plugin, _world.Output, cancel.Token);
            RepairParentGate.Refuse(gate, plugin);
            await writer.CallAsync("housecarl_apply", RepairParentGate.Args(ops, plugin, _world.Output, gate.Sent), cancel.Token);
            string patch = Path.Combine(Recheck.PatchFolder(target.PatchRoot, plugin), plugin);
            Assert.True(File.Exists(patch), "the owned apply route did not write " + plugin);
            string output = Path.Combine(_world.Root, name + "-readback.json");
            var read = Run(name + "-readback", output, ["--repair-readback", planPath, patch, output]);
            return (patch, read.Exit, read.Doc);
        }

        // No corrective forward: the first write must carry parents by the current owned parent rule.
        var control = await Write("OwnedNavRepair", null);
        Control = (control.Exit, control.Doc);
        var vertex = await Write("OwnedNavVertexArm", new JsonObject { ["formid"] = "000A05:Skyrim.esm",
            ["field_path"] = "Data.Vertices", ["op"] = "SetAtIndex", ["key"] = "1", ["value"] = "4097,2500,0" });
        VertexArm = (vertex.Exit, vertex.Doc);
        var navi = await Write("OwnedNavNaviArm", new JsonObject { ["formid"] = "000C00:Skyrim.esm",
            ["field_path"] = "MapInfos[0].MergedTo", ["op"] = "Add", ["value"] = "000A16:Skyrim.esm" });
        NaviArm = (navi.Exit, navi.Doc);

        var candidate = JsonNode.Parse(File.ReadAllText(_world.Candidate))!;
        candidate["Plugins"]!.AsArray().Add(Path.GetFileName(control.Patch));
        candidate["Mods"]!.AsArray().Insert(0, JsonValue.Create(Path.GetDirectoryName(control.Patch)));
        candidate["Name"] = "full owned repair";
        string patched = Path.Combine(_world.Root, "candidate-patched.json"), outputRecheck = Path.Combine(_world.Root, "recheck.json");
        File.WriteAllText(patched, candidate.ToJsonString());
        Rechecked = Run("recheck", outputRecheck, Common(patched).Concat(["--emit", Path.Combine(_world.Root, "nr-patched.json"),
            "--base", baseline, "--recheck-plan", planPath, "--recheck-out", outputRecheck])).Doc;
        Answers = JsonNode.Parse(File.ReadAllText(Path.Combine(_world.Root, "nr-patched.json")))!["Predicates"] ?? new JsonArray();
    }

    public Task DisposeAsync() { _world.Dispose(); return Task.CompletedTask; }
}

[Trait("tier", "integration")]
public sealed class NavRepairWriteTests(NavRepairWriteWorld world) : IClassFixture<NavRepairWriteWorld>
{
    [Fact]
    public void C2494_full_plan_writes_exactly_the_planned_navmeshes()
    {
        var expected = world.Plan["plans"]!.AsArray().Where(p => (string?)p!["status"] != "refused")
            .Select(p => (string)p!["source"]!).Order().ToArray();
        var actual = world.Control.Doc["records"]!.AsArray().Select(r => (string)r!["navmesh"]!).Order().ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.Empty(world.Control.Doc["unplannedNavmeshes"]!.AsArray());
    }

    [Fact]
    public void C2495_first_write_reads_back_with_the_current_parent_rule()
    {
        Assert.True(world.Control.Exit == 0 && (bool)world.Control.Doc["holds"]!, world.Control.Doc.ToJsonString());
        Assert.NotEmpty(world.Control.Doc["carried"]!.AsArray());
        Assert.All(world.Control.Doc["carried"]!.AsArray(), c => Assert.True((bool)c!["holds"]!, c.ToJsonString()));
        var cell = Assert.Single(world.Control.Doc["carried"]!.AsArray().Where(c => (string?)c!["record"] == "000900:Skyrim.esm"));
        Assert.True((bool)cell!["holds"]!, cell.ToJsonString());
        Assert.True((int)cell["compared"]! > 10, cell.ToJsonString());
    }

    [Fact]
    public void C2496_unplanned_vertex_move_fails_only_L5_and_names_the_field()
    {
        Assert.Equal(1, world.VertexArm.Exit);
        var bad = world.VertexArm.Doc["records"]!.AsArray().Where(r => !(bool)r!["holds"]!).ToArray();
        var row = Assert.Single(bad);
        Assert.Equal("000A05:Skyrim.esm", (string)row!["navmesh"]!);
        Assert.Contains(row["differences"]!.AsArray(), d => ((string)d!).Contains("Vertices[1]"));
    }

    [Fact]
    public void C2504_planned_NAVI_retains_every_untouched_entry()
    {
        var row = Assert.Single(world.Control.Doc["carried"]!.AsArray().Where(c => (string?)c!["type"] == "NavigationMeshInfoMap"));
        Assert.True((bool)row!["holds"]!, row.ToJsonString());
        Assert.True((bool)row["planned"]!);
        Assert.Equal("RpA.esp", (string)row["winner"]!);
        Assert.Equal(4, (int)row["compared"]!);
    }

    [Fact]
    public void C2505_unplanned_NAVI_entry_change_is_named_and_refused()
    {
        Assert.Equal(1, world.NaviArm.Exit);
        var row = Assert.Single(world.NaviArm.Doc["carried"]!.AsArray().Where(c => (string?)c!["type"] == "NavigationMeshInfoMap"));
        Assert.False((bool)row!["holds"]!);
        Assert.Contains(row["differences"]!.AsArray(), d => ((string)d!).StartsWith("NAVI entry 0 (000A15:Skyrim.esm", StringComparison.Ordinal));
    }

    [Fact]
    public void C2497_full_recheck_keeps_all_repaired_cut_refused_sets_and_no_new_rows()
    {
        var actual = world.Rechecked["links"]!.AsArray().GroupBy(r => ((string)r!["kind"]!, (string)r["row"]!))
            .ToDictionary(g => g.Key, g => g.Select(r => (string)r!["verdict"]!).ToHashSet(StringComparer.Ordinal));
        var expected = new (string Kind, string Row, string Verdict)[] {
            ("EDGE-IDX", "000A05:Skyrim.esm", "repaired"), ("EDGE-IDX", "000A06:Skyrim.esm", "repaired"), ("EDGE-IDX", "000A0B:Skyrim.esm", "repaired"),
            ("EDGE-NOMATCH", "000A02:Skyrim.esm", "repaired"), ("EDGE-ONEWAY", "000A03:Skyrim.esm", "repaired"), ("EDGE-ONEWAY", "000A12:Skyrim.esm", "repaired"),
            ("EDGE-IDX", "000A07:Skyrim.esm", "cut"), ("EDGE-NAV", "000961:Skyrim.esm", "cut"),
            ("EDGE-NOMATCH", "000A08:Skyrim.esm", "cut"), ("EDGE-NOMATCH", "000A18:Skyrim.esm", "cut"),
            ("EDGE-NOMATCH", "000A04:Skyrim.esm", "refused"), ("EDGE-ONEWAY", "000801:RpA.esp", "refused"), ("EDGE-ONEWAY", "000802:RpA.esp", "refused"),
            ("NAV-GROUND", "000B01:Skyrim.esm", "repaired"), ("NAV-GROUND", "000B04:Skyrim.esm", "repaired"),
            ("NAV-GROUND", "000B05:Skyrim.esm", "repaired"), ("NAV-GROUND", "000B06:Skyrim.esm", "repaired") };
        string Why(string kind, string row) => string.Join(" | ", world.Answers.AsArray()
            .Where(p => (string?)p!["Kind"] == kind && (string?)p["FormKey"] == row)
            .Select(p => $"{(string?)p!["Physical"]}: {(string?)p["Detail"]}"));
        var wrong = expected.Where(e => !(actual.TryGetValue((e.Kind, e.Row), out var got) && got.SetEquals([e.Verdict])))
            .Select(e => $"{e.Kind} {e.Row}: expected only {e.Verdict}, got {string.Join(", ", actual.GetValueOrDefault((e.Kind, e.Row)) ?? [])} [{Why(e.Kind, e.Row)}]").ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.DoesNotContain(world.Rechecked["created"]!.AsArray(), c => ((string)c!["kind"]!).StartsWith("EDGE", StringComparison.Ordinal)
            || ((string)c["kind"]!).StartsWith("NAV-GROUND", StringComparison.Ordinal));
    }
}
