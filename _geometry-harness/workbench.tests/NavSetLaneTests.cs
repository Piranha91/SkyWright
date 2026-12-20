using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The repair fixture's set-relink variant (<c>navownprobe --write-mover-fixture DIR set-relink</c>, the one
/// tests/test_navmesh_repair_rules.py's 2689-2691 read) laid out as an MO2 instance with one profile, an empty game Data
/// folder and the order as an evaluation candidate. Mover.esp raises the ground under SA and SB and ships its own re-cuts of
/// both, linked to each other; Revert.esp, later, puts both back and links SA into SN past SN's table (a broken border link
/// whose repair the set supersedes).</summary>
public sealed class NavSetWorld : IDisposable
{
    internal static readonly string[] Plugins = { "Skyrim.esm", "Mover.esp", "Revert.esp" };
    internal const string SA = "000B20:Skyrim.esm", SB = "000B21:Skyrim.esm", SN = "000B2C:Skyrim.esm";
    public string Root { get; }
    public string Fixture => Path.Combine(Root, "fixture");
    public string Instance => Path.Combine(Root, "instance");
    public string Game => Path.Combine(Root, "game");
    public string DataDir => Path.Combine(Game, "Data");
    public string Candidate => Path.Combine(Root, "candidate.json");

    public NavSetWorld() : this("set-relink") { }
    internal NavSetWorld(string variant)
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-navset-" + Guid.NewGuid().ToString("N"));
        var probe = NavRepairWorld.Probe;
        if (!File.Exists(probe)) throw new InvalidOperationException($"navownprobe is not in the build at {probe}; build the solution first.");
        Directory.CreateDirectory(Root);
        var (exit, text) = Recheck.Run(probe, new[] { "--write-mover-fixture", Fixture, variant }, Path.Combine(Root, "fixture-write.log"));
        if (exit != 0 || !Plugins.All(p => File.Exists(Path.Combine(Fixture, p)))) throw new InvalidOperationException($"the fixture was not written (exit {exit}): {text}");
        var profile = Path.Combine(Instance, "profiles", "P");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(Path.Combine(Instance, "overwrite")); Directory.CreateDirectory(DataDir);
        foreach (var p in Plugins)
        {
            var d = Path.Combine(Instance, "mods", Path.GetFileNameWithoutExtension(p));
            Directory.CreateDirectory(d);
            File.Copy(Path.Combine(Fixture, p), Path.Combine(d, p));
        }
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), string.Concat(Plugins.Select(p => "*" + p + "\n")));
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), string.Concat(Plugins.Select(p => p + "\n")));
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), string.Concat(Enumerable.Reverse(Plugins).Select(p => "+" + Path.GetFileNameWithoutExtension(p) + "\n")));
        File.WriteAllText(Candidate, new JsonObject
        {
            ["SchemaVersion"] = 1, ["Name"] = "nr-set", ["BaseProfile"] = "P",
            ["Plugins"] = new JsonArray(Plugins.Select(p => (JsonNode)p).ToArray()),
            ["Mods"] = new JsonArray(Enumerable.Reverse(Plugins).Select(p => (JsonNode)Path.GetFileNameWithoutExtension(p)).ToArray()),
            ["Changes"] = new JsonArray(),
        }.ToJsonString());
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>A navmesh repair whose plan carries a set (the unit after R10, r11-window/GATE-A.md section 3 step 1), through
/// the window's state tools: the preview says in the modder's words which mod's version is used, each navmesh that comes
/// with it and whose version it replaces, and the border-link repair it leaves out (C2693); the write goes through navedit
/// write --repair-plan, never the houseCARL writer, its patch read back raw by tests/navi_bytes.py (C2694); a write navedit
/// refuses shows navedit's own sentence and leaves the Output Folder as it was (C2695). In the "Shell" collection, which
/// runs alone: C2695 sets navedit's test switch NAVEDIT_FAIL_READBACK for the length of one write.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class NavSetLaneTests : IClassFixture<NavSetWorld>
{
    const string SA = NavSetWorld.SA, SB = NavSetWorld.SB, SN = NavSetWorld.SN;
    readonly NavSetWorld _w;
    public NavSetLaneTests(NavSetWorld w) => _w = w;

    const string EntranceMesh = "000B10:Skyrim.esm";

    static RankedFinding EntranceRow() => new(1, new FindingRow("geometry.navmesh-ownership", "NAV-GROUND", "Skyrim.esm", "Mover.esp",
        "The ground has moved", EntranceMesh, null, "the entrance test cell", "finding", "nav-ground|" + EntranceMesh), false, "", 0);

    static RepairDesk EntranceDesk(NavSetWorld w) => new(
        () => (w.Candidate, new WriteTarget(w.Instance, "P", w.DataDir, Path.Combine(w.Root, "output")),
            NavRepairWorld.Probe, Path.Combine(w.Root, "work")),
        t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(w.Root, "core"), TestCorpus.Path, _ => { })),
        () => NavRepairLane.NaveditExe(TestBuild.Layout.Root));

    [Theory]
    [InlineData("doors", "000D32")]
    [InlineData("doors-redirect", "000D33")]
    [InlineData("doors-unreadable", "base record")]
    [InlineData("doors-lost", "remove door")]
    [InlineData("doors-duplicate", "ambiguous")]
    public async Task Damaged_entrance_is_named_and_not_recommended(string fixture, string problem)
    {
        using var w = new NavSetWorld(fixture);
        var desk = EntranceDesk(w);
        var row = EntranceRow();
        var preview = await desk.PreviewAsync(row);
        Assert.Null(preview.Set);
        Assert.Empty(preview.Ops);
        Assert.Contains("000D31", preview.Sentence);
        Assert.Contains(problem, preview.Sentence);
        Assert.DoesNotContain("so carry", preview.Sentence);
        var why = await Assert.ThrowsAsync<InvalidOperationException>(() => desk.WriteAsync(row, "DoNotWrite"));
        Assert.Contains("000D31", why.Message);
        Assert.False(Directory.Exists(Path.Combine(w.Root, "output")));
        await Assert.ThrowsAsync<InvalidOperationException>(EntranceDesk(w).TakeBackAsync);
    }

    [Fact]
    public async Task Stable_entrances_survive_recheck_and_the_reopened_repair_can_be_taken_back()
    {
        using var w = new NavSetWorld("doors-level");
        var desk = EntranceDesk(w);
        var row = EntranceRow();
        var preview = await desk.PreviewAsync(row);
        Assert.NotNull(preview.Set);
        RepairWritten saved;
        try { saved = await desk.WriteAsync(row, "StableEntrances"); }
        finally { await desk.DisposeWriterAsync(); }
        Assert.Null(saved.NotChecked);
        Assert.True(saved.ReadBackHolds, saved.Sentence);
        Assert.Contains(saved.Checked, v => v.Record == EntranceMesh && v.Holds);
        Assert.Contains(saved.Checked, v => v.Record.Contains("NavigationMeshInfoMap") && v.Holds);
        Assert.DoesNotContain("could not compare", saved.Sentence);
        Assert.Empty(saved.Created);
        Assert.True(File.Exists(saved.Patch));
        var reopened = EntranceDesk(w);
        await reopened.TakeBackAsync();
        Assert.False(File.Exists(saved.Patch));
        await Assert.ThrowsAsync<InvalidOperationException>(reopened.TakeBackAsync);
        var original = await reopened.PreviewAsync(row);
        Assert.Equal(preview.Sentence, original.Sentence);
        static JsonNode Evidence(RepairPreview p)
        {
            var result = JsonNode.Parse(File.ReadAllText(p.UnpatchedEmit))!.AsObject();
            result.Remove("GeneratedUtc");
            return result;
        }
        Assert.True(JsonNode.DeepEquals(Evidence(preview), Evidence(original)));
    }

    [Fact]
    public async Task Incoming_only_neighbour_refuses_a_carried_set_that_would_leave_its_border()
    {
        using var w = new NavSetWorld("set-inbound");
        var desk = new RepairDesk(() => (w.Candidate, new WriteTarget(w.Instance, "P", w.DataDir, Path.Combine(w.Root, "out")),
            NavRepairWorld.Probe, Path.Combine(w.Root, "incoming-proof")), _ => throw new InvalidOperationException("a preview started a writer"));
        var preview = await desk.PreviewAsync(Row());
        var plan = JsonNode.Parse(File.ReadAllText(preview.Plan))!;
        var carried = plan["plans"]!.AsArray().Where(p => (string?)p!["class"] == "use_version").ToArray();
        Assert.NotEmpty(carried);
        Assert.All(carried, p => Assert.Equal("refused", (string?)p!["status"]));
        Assert.Contains(SN, string.Join(" ", carried.Select(p => p!.ToJsonString())));
        Assert.Null(preview.Set);
    }

    /// <summary>The window's surface with no scene shown (a navmesh row opens none): one Findings row, SA's NAV-GROUND.</summary>
    sealed class Surface : IWorkbenchSurface
    {
        internal RepairDesk Desk = null!;
        internal IReadOnlyList<RankedFinding> Rows = Array.Empty<RankedFinding>();
        public object? Bundle => null;
        public IReadOnlyList<RankedRow> Listed => Array.Empty<RankedRow>();
        public int Total => 0;
        public RankedRow? OpenRow => null;
        public string Banner => "";
        public string? Loading => null;
        public IWorkbenchScene? Scene => null;
        public string OpenConflict(RankedRow row) => "no rows in this test";
        public IReadOnlyList<RankedFinding> Findings => Rows;
        public Task<RepairPreview> RepairPreviewAsync(RankedFinding row) => Desk.PreviewAsync(row);
        public Task<RepairWritten> RepairWriteAsync(RankedFinding row, string patch) => Desk.WriteAsync(row, patch);
        public RepairPreview? LastRepairPreview => Desk.Preview;
        public RepairWritten? LastRepairWritten => Desk.Written;
        public Task<string> RepairTakeBackAsync() => Desk.TakeBackAsync();
        internal List<int> Shown = new();
        public void ShowFinding(RankedFinding row) => Shown.Add(row.Rank);
    }

    static RankedFinding Row() => new(1, new FindingRow("geometry.navmesh-ownership", "NAV-GROUND", "Skyrim.esm", "Mover.esp",
        "SA lies off the ground Mover.esp moved", SA, null, "the names read did not reach this reference, so its cell is not known", "finding", "nav-ground|" + SA), false, "", 0);

    /// <summary>A desk on the fixture writing under <paramref name="output"/>, counting every houseCARL writer it starts.</summary>
    /// <paramref name="probe"/> and <paramref name="navedit"/>, when given, are read at each call, as the desk reads its inputs.
    (RepairDesk Desk, Func<int> WritersStarted) Desk(string output, string tag, Func<string>? probe = null, Func<string>? navedit = null, string? staged = null, WriteTarget? target = null)
    {
        int started = 0;
        var desk = new RepairDesk(() => (_w.Candidate, target ?? new WriteTarget(_w.Instance, "P", _w.DataDir, output) { OrderProfileDir = staged }, probe?.Invoke() ?? NavRepairWorld.Probe, Path.Combine(_w.Root, "work-" + tag)),
                                  t => { started++; return Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(_w.Root, "hc-" + tag), TestCorpus.Path, _ => { })); },
                                  navedit ?? (() => NavRepairLane.NaveditExe(TestBuild.Layout.Root)));
        return (desk, () => started);
    }

    /// <summary>A stand-in navedit, a batch file under the fixture's root: <paramref name="body"/> runs with navedit's
    /// arguments (write --repair-plan PLAN --out ESP, so %~5 is the patch's path and %~dp5 its folder).</summary>
    string StubNavedit(string name, string body)
    {
        var path = Path.Combine(_w.Root, name + ".cmd");
        File.WriteAllText(path, "@echo off\r\n" + body.Replace("\n", "\r\n"));
        return path;
    }

    sealed class Tools : IAsyncDisposable
    {
        Dispatcher _ui = null!; StateServer _server = null!; internal McpClient Client = null!;
        internal static async Task<Tools> Start(IWorkbenchSurface s)
        {
            var me = new Tools();
            Dispatcher? d = null; using var ready = new ManualResetEventSlim();
            var t = new Thread(() => { d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "fake UI thread" };
            t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
            me._ui = d!;
            var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            me._server = await StateServer.StartAsync(port, new StateHub(me._ui, s));
            me.Client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(me._server.Url + "/"), TransportMode = HttpTransportMode.StreamableHttp }));
            return me;
        }
        internal async Task<(bool Error, string Text)> Call(string tool, Dictionary<string, object?> args)
        {
            var r = await Client.CallToolAsync(tool, args, cancellationToken: new CancellationTokenSource(TimeSpan.FromMinutes(5)).Token);
            return (r.IsError == true, string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text)));
        }
        internal async Task<JsonElement> Ok(string tool, Dictionary<string, object?> args)
        {
            var (err, text) = await Call(tool, args);
            Assert.False(err, $"{tool} refused: {text}");
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        public async ValueTask DisposeAsync() { await Client.DisposeAsync(); await _server.DisposeAsync(); _ui.InvokeShutdown(); }
    }

    static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);
    static JsonElement P(JsonElement e, params string[] path)
    {
        foreach (var name in path)
        {
            JsonElement v = default;
            Assert.True(e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v), $"the answer has no '{name}' where expected: {e.GetRawText()[..Math.Min(600, e.GetRawText().Length)]}");
            e = v;
        }
        return e;
    }

    /// <summary>Every file under <paramref name="dir"/> with its bytes' hash, so a refused write can be shown to leave it as it was.</summary>
    static SortedDictionary<string, string> Listing(string dir) => new(Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => File.Exists(f) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))) : "<dir>"), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public async Task C2693_a_preview_of_a_row_whose_plan_carries_a_set_says_whose_version_is_used_and_what_it_replaces()
    {
        var output = Path.Combine(_w.Root, "out-preview"); Directory.CreateDirectory(output);
        var (desk, started) = Desk(output, "preview");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var pv = await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var said = P(pv, "said").GetString()!;
        Assert.StartsWith("repair preview, nothing written: Mover.esp moved the ground here and has its own version of this navmesh, which Revert.esp, later in the load order, overrides.", said);
        // CORRECTED (r12, defect 3): "1 neighbour(s)" -> "1 neighbour"
        Assert.Contains($"The repair uses Mover.esp's version of {SA} and of 1 neighbour it needs ({SB}): {SA} replaces Revert.esp's version, {SB} replaces Revert.esp's version.", said);
        Assert.DoesNotContain("(s)", said);
        Assert.Contains($"The border-link repair planned for {SA} is left out: Mover.esp's version replaces the links it would mend; check again after writing.", said);
        Assert.Contains($"The border-link repair planned for {SN} is left out: Mover.esp's version replaces the links it would mend; check again after writing.", said);
        foreach (var word in new[] { "use_version", "NAVI", "relink", "refused:", "Carrying" }) Assert.DoesNotContain(word, said);
        var rp = P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair");
        var set = P(rp, "set");
        Assert.Equal("Mover.esp", P(set, "mod").GetString());
        Assert.Equal(new[] { (SA, "Revert.esp"), (SB, "Revert.esp") }, P(set, "members").EnumerateArray().Select(m => (P(m, "navmesh").GetString()!, P(m, "replaces").GetString()!)));
        Assert.Equal(new[] { SA, SN }, P(set, "superseded").EnumerateArray().Select(m => P(m, "navmesh").GetString()!).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        Assert.Equal(0, started());
    }

    [Fact]
    public async Task C2694_a_set_is_written_through_navedit_read_back_and_re_checked_and_its_patch_read_raw_holds_the_members_two_way()
    {
        var sw = Stopwatch.StartNew();
        var output = Path.Combine(_w.Root, "out-write"); Directory.CreateDirectory(output);
        var (desk, started) = Desk(output, "write");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var wr = await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavSet")));
        // CORRECTED (r12, defect 3): the sentence leads with the outcome and names the plugin and its mod folder, not a path;
        // navedit's read-back detail is in the state's repair part (readBack) and the Log, not in the sentence
        var wsaid = P(wr, "said").GetString()!;
        Assert.StartsWith("repair written: the row you opened (ground moved under 000B20:Skyrim.esm) is gone. Wrote WbNavSet.esp in a new mod folder 'SkyWright - WbNavSet' in the Output Folder.", wsaid);
        foreach (var word in new[] { output, "carried ", "fields)", "(s)", "(es)" }) Assert.DoesNotContain(word, wsaid);
        var w = P(P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair"), "written");
        var esp = Path.GetFullPath(Path.Combine(output, "SkyWright - WbNavSet", "WbNavSet.esp"));
        Assert.Equal(esp, Path.GetFullPath(P(w, "patch").GetString()!), ignoreCase: true);
        Assert.Equal("navedit", P(w, "route").GetString());
        Assert.True(P(w, "readBackHolds").GetBoolean(), $"the read-back: {P(w, "readBack").GetString()}");
        var checkedRecords = P(w, "readBackChecked").EnumerateArray().ToDictionary(e => P(e, "record").GetString()!, e => P(e, "holds").GetBoolean());
        Assert.True(checkedRecords.GetValueOrDefault(SA) && checkedRecords.GetValueOrDefault(SB), $"the read-back checked {string.Join(", ", checkedRecords.Select(kv => $"{kv.Key} {(kv.Value ? "holds" : "FAILS")}"))}");
        Assert.Empty(P(w, "created").EnumerateArray().Select(e => e.GetString()).Where(c => c!.StartsWith("EDGE") || c.StartsWith("NAV-GROUND")));
        // the Output Folder holds the patch's own folder, the patch alone in it, and the ledger noting it (round 4, point 1);
        // the houseCARL writer was never started
        Assert.Equal(new[] { RepairLedger.FileName, "SkyWright - WbNavSet", Path.Combine("SkyWright - WbNavSet", "WbNavSet.esp") }.Order(StringComparer.OrdinalIgnoreCase), Listing(output).Keys);
        Assert.Equal(0, started());
        // the second reader, raw bytes (tests/navi_bytes.py, no SkyWright code): exactly SA and SB, every member border two-way
        var tests = Path.Combine(NavRepairWorld.RepoRoot(), "_geometry-harness", "tests");
        const string script = "import json,sys\nsys.path.insert(0, sys.argv[1])\nfrom navi_bytes import Plugin, not_returned\n"
            + "fx, patch = sys.argv[2], sys.argv[3]\ntaken = {}\nfor n in ('Skyrim.esm', 'Mover.esp', 'Revert.esp'): taken.update(Plugin(fx + '/' + n).navmeshes())\n"
            + "pp = Plugin(patch).navmeshes(); taken.update(pp)\nheld = {('skyrim.esm', 0xB20), ('skyrim.esm', 0xB21)}\n"
            + "src = held | {k for k, n in taken.items() if any(l[1] in held for l in n.links)}\n"
            + "print(json.dumps({'held': sorted('%06X:%s' % (k[1], k[0]) for k in pp), 'notReturned': [str(x) for x in not_returned(taken, sorted(src, key=str), held)]}))\n";
        var psi = new ProcessStartInfo("python") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", script, tests, _w.Fixture, esp }) psi.ArgumentList.Add(a);
        var (exit, text) = Recheck.Run(psi, Path.Combine(_w.Root, "raw-read.log"));
        Assert.True(exit == 0, $"the raw reader exited {exit}: {text}");
        var raw = JsonNode.Parse(text.Trim().Split('\n')[^1])!;
        Assert.Equal(new[] { "000B20:skyrim.esm", "000B21:skyrim.esm" }, raw["held"]!.AsArray().Select(x => (string)x!));
        Assert.Empty(raw["notReturned"]!.AsArray());
        Assert.True(sw.Elapsed < TimeSpan.FromMinutes(5), $"took {sw.Elapsed}");
    }

    /// <summary>C2697 (review of Gate C): the written set's re-check says whether it is whole. A set has no links of its own,
    /// so the per-link verdicts are empty; the sentence must give the rows on the navmeshes it carries, gone, remaining and
    /// new, the same counts as the re-check's own file ("sets", RowsAt.Compare's), and the opened row's fate.</summary>
    [Fact]
    public async Task C2697_a_written_set_says_how_many_findings_on_its_navmeshes_are_gone_remain_or_are_new_and_the_opened_rows_fate()
    {
        var output = Path.Combine(_w.Root, "out-recheck"); Directory.CreateDirectory(output);
        var (desk, _) = Desk(output, "recheck");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var said = P(await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavSetRc"))), "said").GetString()!;
        // CORRECTED (r12, defect 3): the outcome first, then what was written and where, the counts in proper number, whether
        // it reads back, and that nothing is enabled
        var m = System.Text.RegularExpressions.Regex.Match(said,
            @"^repair written: the row you opened \(ground moved under 000B20:Skyrim\.esm\) is gone\. Wrote WbNavSetRc\.esp in a new mod folder 'SkyWright - WbNavSetRc' in the Output Folder\. (\d+) findings? on the 2 navmeshes it carries (?:is|are) gone, none remains and none is new\. It reads back as planned \(the details are in the Log\)\. Nothing is enabled: the patch loads only when you enable it in Mod Organizer 2\.$");
        Assert.True(m.Success, $"the written sentence: {said}");
        var rc = Directory.GetFiles(Path.Combine(_w.Root, "work-recheck"), "recheck.json", SearchOption.AllDirectories).Single();
        var gone = JsonNode.Parse(File.ReadAllText(rc))!["sets"]!.AsArray().SelectMany(s => s!["navmeshes"]!.AsArray()).Sum(n => n!["gone"]!.AsArray().Count);
        Assert.True(gone >= 1 && int.Parse(m.Groups[1].Value) == gone, $"the sentence says {m.Groups[1].Value} gone, the re-check's file {gone}");
    }

    [Fact]
    public async Task Restart_takes_back_only_the_original_disabled_repair_through_the_state_tool()
    {
        var output = Path.Combine(_w.Root, "out-restart");
        Directory.CreateDirectory(output);
        var (desk, _) = Desk(output, "restart");
        await desk.PreviewAsync(Row());
        var written = await desk.WriteAsync(Row(), "Restart");
        var extra = Path.Combine(Path.GetDirectoryName(written.Patch)!, "notes.txt");
        File.WriteAllText(extra, "keep");
        var profile = Path.Combine(_w.Instance, "profiles", "P");

        async Task Refused()
        {
            var before = Listing(output);
            var (fresh, _) = Desk(output, "restart");
            await Assert.ThrowsAsync<InvalidOperationException>(fresh.TakeBackAsync);
            Assert.Equal(before, Listing(output));
        }
        foreach (var (name, line) in new[] { ("plugins.txt", "*Restart.esp"), ("modlist.txt", "+SkyWright - Restart") })
        {
            var file = Path.Combine(profile, name);
            var saved = File.ReadAllBytes(file);
            try { File.AppendAllText(file, line + "\n"); await Refused(); }
            finally { File.WriteAllBytes(file, saved); }
        }
        var hold = Path.Combine(output, "original");
        File.Move(written.Patch, hold);
        await Refused();
        File.Copy(hold, written.Patch);
        File.AppendAllText(written.Patch, "different");
        await Refused();
        File.Copy(hold, written.Patch, overwrite: true);
        await Refused();   // same bytes, different file
        File.Delete(written.Patch);
        File.Move(hold, written.Patch);
        var (restart, _) = Desk(output, "restart");
        Assert.Equal("Restart.esp", restart.Made?.Plugin);   // controls the window button
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = restart });
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.False(File.Exists(written.Patch));
        Assert.Equal("keep", File.ReadAllText(extra));
        Assert.Null(restart.Made);
        Assert.Null(Desk(output, "restart").Desk.Made);
    }

    [Fact]
    public async Task Same_bytes_in_a_different_file_are_not_the_repair_even_in_the_same_session()
    {
        var output = Path.Combine(_w.Root, "out-replaced");
        Directory.CreateDirectory(output);
        var (desk, _) = Desk(output, "replaced");
        await desk.PreviewAsync(Row());
        var written = await desk.WriteAsync(Row(), "Replaced");
        File.Move(written.Patch, written.Patch + ".old");
        File.Copy(written.Patch + ".old", written.Patch);
        var before = Listing(output);
        await Assert.ThrowsAsync<InvalidOperationException>(desk.TakeBackAsync);
        Assert.Equal(before, Listing(output));
    }

    [Theory]
    [InlineData("modlist.txt", false)]
    [InlineData("plugins.txt", false)]
    [InlineData("loadorder.txt", false)]
    [InlineData("loadorder.txt", true)]
    public async Task A_restart_must_establish_that_the_profile_does_not_load_the_patch(string list, bool implicitPlugin)
    {
        var output = Path.Combine(_w.Root, "out-profile-" + list);
        Directory.CreateDirectory(output);
        var tag = "profile-" + list;
        var (desk, _) = Desk(output, tag);
        await desk.PreviewAsync(Row());
        await desk.WriteAsync(Row(), "ProfileCheck");
        var path = Path.Combine(_w.Instance, "profiles", "P", list);
        var original = File.ReadAllBytes(path);
        try
        {
            if (implicitPlugin) File.AppendAllText(path, "ProfileCheck.esp\n");
            else File.Delete(path);
            var before = Listing(output);
            await Assert.ThrowsAsync<InvalidOperationException>(Desk(output, tag).Desk.TakeBackAsync);
            Assert.Equal(before, Listing(output));
        }
        finally { File.WriteAllBytes(path, original); }
        await desk.TakeBackAsync();
    }

    [Fact]
    public async Task A_different_order_or_an_unreadable_restart_receipt_cannot_authorize_removal()
    {
        var output = Path.Combine(_w.Root, "out-receipt");
        Directory.CreateDirectory(output);
        var (desk, _) = Desk(output, "receipt");
        await desk.PreviewAsync(Row());
        await desk.WriteAsync(Row(), "Receipt");
        var before = Listing(output);
        var saved = File.ReadAllBytes(_w.Candidate);
        try
        {
            File.AppendAllText(_w.Candidate, " ");
            await Assert.ThrowsAsync<InvalidOperationException>(Desk(output, "receipt").Desk.TakeBackAsync);
        }
        finally { File.WriteAllBytes(_w.Candidate, saved); }
        var file = Path.Combine(_w.Root, "work-receipt", "last-navmesh-repair.dat");
        var receipt = File.ReadAllBytes(file);
        File.WriteAllText(file, "not a receipt");
        await Assert.ThrowsAsync<InvalidOperationException>(Desk(output, "receipt").Desk.TakeBackAsync);
        Assert.Equal(before, Listing(output));
        File.WriteAllBytes(file, receipt);
        await desk.TakeBackAsync();
    }

    /// <summary>C2699 (r12, defect 2): a written repair is taken back from the window's state tools with no scene open: only
    /// the file the write made and the folder it made are removed, everything else under the Output Folder stays byte for
    /// byte, and a second take-back says there is nothing to take back.</summary>
    [Fact]
    public async Task C2699_a_written_set_is_taken_back_removing_only_what_the_write_made()
    {
        var output = Path.Combine(_w.Root, "out-takeback"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        Directory.CreateDirectory(Path.Combine(output, "Other Mod"));
        File.WriteAllBytes(Path.Combine(output, "Other Mod", "Other.esp"), new byte[] { 1, 2, 3 });
        var (desk, _) = Desk(output, "takeback");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var before = Listing(output);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavTb")));
        var made = Path.Combine("SkyWright - WbNavTb", "WbNavTb.esp");
        Assert.Equal(before.Keys.Append("SkyWright - WbNavTb").Append(made).Append(RepairLedger.FileName).Order(StringComparer.OrdinalIgnoreCase), Listing(output).Keys);
        var said = P(await tools.Ok("workbench_act", A(("verb", "repair_take_back"))), "said").GetString()!;
        Assert.Equal($"took back the repair: removed WbNavTb.esp and its mod folder 'SkyWright - WbNavTb' from the Output Folder {output}; nothing else there was touched.", said);
        Assert.Equal(before, Listing(output));
        Assert.True(P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair", "written").ValueKind == JsonValueKind.Null, "the state still shows the patch as written");
        var again = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
        Assert.True(again.Error, $"a second take-back was not refused: {again.Text}");
        Assert.Equal("there is no written repair to take back that can be verified for these results and this Output Folder. Nothing was removed.", again.Text);
        Assert.Equal(before, Listing(output));
    }

    /// <summary>Round 2, point 1: with results open the session reads records on a staged copy of the check's order; the
    /// take-back still asks the profile as MO2 has it now, so a repair ticked in the real profile (not in the copy) is
    /// refused and nothing is removed.</summary>
    [Fact]
    public async Task A_take_back_with_a_staged_order_reads_the_real_profile_and_refuses_an_enabled_repair()
    {
        var output = Path.Combine(_w.Root, "out-tbstaged"); Directory.CreateDirectory(output);
        var prof = Path.Combine(_w.Instance, "profiles", "P");
        // round 3, point 6: the target the app makes when results open (Program.ResultsTarget), on a bundle of the fixture's order
        var bundle = Path.Combine(_w.Root, "bundle-tbstaged");
        Directory.CreateDirectory(Path.Combine(bundle, "candidates"));
        File.Copy(_w.Candidate, Path.Combine(bundle, "candidates", "candidate-00-baseline.json"), true);
        File.WriteAllText(Path.Combine(bundle, "plan.json"), "{\"arms\": [{\"armId\": \"baseline\", \"kind\": \"baseline\", \"candidateFile\": \"candidate-00-baseline.json\"}]}");
        WriteTarget? opened = null;
        ShellCollection.Ui.Value.Invoke(() => opened = Workbench.Program.ResultsTarget(new WriteTarget(_w.Instance, "P", _w.DataDir, output),
            Path.Combine(bundle, "candidates", "candidate-00-baseline.json"), Path.Combine(_w.Root, "work-tbstaged-open")));
        Assert.Null(opened!.WriteRefusal);
        Assert.NotNull(opened.OrderProfileDir);
        var (desk, _) = Desk(output, "tbstaged", target: opened);
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavTr")));
        var written = Listing(output);
        string plugins = File.ReadAllText(Path.Combine(prof, "plugins.txt"));
        try
        {
            File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins + "*WbNavTr.esp\n");   // ticked in MO2, not in the copy
            var r = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
            Assert.True(r.Error, $"a repair enabled in the real profile was taken back: {r.Text}");
            Assert.Equal("WbNavTr.esp is enabled in profile 'P', so the repair was not taken back and nothing was removed; untick it in Mod Organizer 2 first.", r.Text);
            Assert.Equal(written, Listing(output));
        }
        finally { File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins); }
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.Empty(Listing(output).Keys);
    }

    /// <summary>Round 4, point 1: navedit's set repair folder carries no owner mark, yet the modder enabling the repair this
    /// app wrote is no change from the check: the next write goes ahead. A foreign plugin is still refused, and so is the
    /// repair once its bytes change. Take back forgets it, leaving no ledger behind.</summary>
    [Fact]
    public async Task An_enabled_set_repair_this_app_wrote_does_not_block_the_next_write_but_a_foreign_plugin_does()
    {
        var mods = Path.Combine(_w.Instance, "mods");
        var prof = Path.Combine(_w.Instance, "profiles", "P");
        var bundle = Path.Combine(_w.Root, "bundle-gate");
        Directory.CreateDirectory(Path.Combine(bundle, "candidates"));
        File.Copy(_w.Candidate, Path.Combine(bundle, "candidates", "candidate-00-baseline.json"), true);
        File.WriteAllText(Path.Combine(bundle, "plan.json"), "{\"arms\": [{\"armId\": \"baseline\", \"kind\": \"baseline\", \"candidateFile\": \"candidate-00-baseline.json\"}]}");
        WriteTarget? opened = null;
        ShellCollection.Ui.Value.Invoke(() => opened = Workbench.Program.ResultsTarget(new WriteTarget(_w.Instance, "P", _w.DataDir, mods),
            Path.Combine(bundle, "candidates", "candidate-00-baseline.json"), Path.Combine(_w.Root, "work-gate-open")));
        Assert.Null(opened!.WriteRefusal);
        var (desk, _) = Desk(mods, "gate", target: opened);
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavGt")));
        var folder = Path.Combine(mods, "SkyWright - WbNavGt");
        var esp = Path.Combine(folder, "WbNavGt.esp");
        Assert.False(SkyWright.Core.HousecarlOwnerMeta.MarksOwned(folder));          // navedit's folder: no owner mark
        var saved = Directory.EnumerateFiles(prof).ToDictionary(f => f, File.ReadAllText);
        var foreign = Path.Combine(mods, "Foreign");
        try
        {
            // the modder enables the repair in MO2
            File.AppendAllText(Path.Combine(prof, "loadorder.txt"), "WbNavGt.esp\n");
            File.AppendAllText(Path.Combine(prof, "plugins.txt"), "*WbNavGt.esp\n");
            File.WriteAllText(Path.Combine(prof, "modlist.txt"), "+SkyWright - WbNavGt\n" + saved[Path.Combine(prof, "modlist.txt")]);
            Assert.Null(opened.WriteGate());
            // the same repair with other bytes is no longer the one this app wrote
            var bytes = File.ReadAllBytes(esp);
            File.WriteAllBytes(esp, bytes.Append((byte)0).ToArray());
            Assert.Equal("the load order of profile 'P' changed since the check (WbNavGt.esp switched on), so nothing was written; run the check again, then write.", opened.WriteGate());
            File.WriteAllBytes(esp, bytes);
            // a plugin the modder added is still a change
            Directory.CreateDirectory(foreign);
            File.Copy(Path.Combine(_w.Fixture, "Revert.esp"), Path.Combine(foreign, "Foreign.esp"));
            File.AppendAllText(Path.Combine(prof, "loadorder.txt"), "Foreign.esp\n");
            File.AppendAllText(Path.Combine(prof, "plugins.txt"), "*Foreign.esp\n");
            File.WriteAllText(Path.Combine(prof, "modlist.txt"), "+Foreign\n+SkyWright - WbNavGt\n" + saved[Path.Combine(prof, "modlist.txt")]);
            Assert.Equal("the load order of profile 'P' changed since the check (Foreign.esp switched on), so nothing was written; run the check again, then write.", opened.WriteGate());
        }
        finally
        {
            foreach (var (f, text) in saved) File.WriteAllText(f, text);
            if (Directory.Exists(foreign)) Directory.Delete(foreign, true);
        }
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(mods, RepairLedger.FileName)));
    }

    /// <summary>Round 5, point 1: a repair list that cannot be read neither orphans a written repair nor stops its take back.
    /// Written with the list broken: the repair is recorded for Take back and its sentence says what the broken list means.
    /// Broken after the write: Take back still removes the repair and its folder, and the fault is logged.</summary>
    [Fact]
    public async Task A_broken_repair_list_neither_orphans_a_written_repair_nor_stops_its_take_back()
    {
        var output = Path.Combine(_w.Root, "out-ledger"); Directory.CreateDirectory(output);
        var ledger = Path.Combine(output, RepairLedger.FileName);
        var (desk, _) = Desk(output, "ledger");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        // the list is broken before the write
        File.WriteAllText(ledger, "{ not json");
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var said = P(await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavLg1"))), "said").GetString()!;
        Assert.EndsWith(" SkyWright's list of its own repairs (.skywright-repairs.json in the Output Folder) could not be updated, so while WbNavLg1.esp is enabled in MO2 the next write on these results is refused until the check is run again.", said);
        Assert.NotNull(desk.Made);
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.False(Directory.Exists(Path.Combine(output, "SkyWright - WbNavLg1")));
        // the list is broken after the write
        File.Delete(ledger);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavLg2")));
        Assert.True(File.Exists(ledger));
        File.WriteAllText(ledger, "{ not json");
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.False(Directory.Exists(Path.Combine(output, "SkyWright - WbNavLg2")));
        string[] log; lock (WorkbenchHost.Log) log = WorkbenchHost.Log.ToArray();
        Assert.Contains(log, l => l.Contains("could not be updated to forget", StringComparison.Ordinal) && l.Contains("WbNavLg2.esp", StringComparison.Ordinal));
    }

    /// <summary>Round 3, point 5: a set written on a staged order that loads Mover.esp, while the real profile has it off: the
    /// patch masters Mover.esp, and the repair's sentence says the profile has it switched off.</summary>
    [Fact]
    public async Task A_set_repair_says_when_its_patch_needs_a_plugin_the_profile_has_switched_off()
    {
        var output = Path.Combine(_w.Root, "out-masters"); Directory.CreateDirectory(output);
        var prof = Path.Combine(_w.Instance, "profiles", "P");
        var staged = Path.Combine(_w.Root, "staged-masters", "P"); Directory.CreateDirectory(staged);
        foreach (var f in Directory.EnumerateFiles(prof)) File.Copy(f, Path.Combine(staged, Path.GetFileName(f)), true);
        var (desk, _) = Desk(output, "masters", staged: staged);
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        string plugins = File.ReadAllText(Path.Combine(prof, "plugins.txt"));
        try
        {
            File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins.Replace("*Mover.esp", "Mover.esp"));
            var said = P(await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavMs"))), "said").GetString()!;
            Assert.Contains("Mover.esp", PatchWriter.MastersOf(Path.Combine(output, "SkyWright - WbNavMs", "WbNavMs.esp")));
            Assert.EndsWith(" The patch needs Mover.esp, which profile 'P' has switched off: enable it in MO2 before playing.", said);
        }
        finally { File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins); }
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
    }

    /// <summary>C2700 (r12, defect 2): a take-back is refused in one sentence, removing nothing, when the patch changed since
    /// the write, when profile P's plugin list ticks it, and when P's mod list enables its folder; each refusal keeps the
    /// write, so once the cause is gone the take-back goes ahead.</summary>
    [Fact]
    public async Task C2700_a_take_back_is_refused_when_the_patch_changed_or_is_enabled_and_removes_nothing()
    {
        var output = Path.Combine(_w.Root, "out-tbrefused"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        var (desk, _) = Desk(output, "tbrefused");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var none = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
        Assert.True(none.Error && none.Text.StartsWith("there is no written repair to take back"), $"before any write: {none.Text}");
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavTr")));
        var esp = Path.Combine(output, "SkyWright - WbNavTr", "WbNavTr.esp");
        var original = File.ReadAllBytes(esp);
        // 1. the patch changed since the write
        File.WriteAllBytes(esp, original.Append((byte)0).ToArray());
        var changed = Listing(output);
        var r1 = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
        Assert.True(r1.Error, $"a changed patch was taken back: {r1.Text}");
        Assert.Equal($"WbNavTr.esp has changed since the repair wrote it, so the repair was not taken back and nothing was removed; delete it yourself if you mean to.", r1.Text);
        Assert.Equal(changed, Listing(output));
        File.WriteAllBytes(esp, original);
        var written = Listing(output);
        // 2. the plugin is ticked in the profile's plugin list; 3. its folder is enabled in the profile's mod list
        var prof = Path.Combine(_w.Instance, "profiles", "P");
        string plugins = File.ReadAllText(Path.Combine(prof, "plugins.txt")), modlist = File.ReadAllText(Path.Combine(prof, "modlist.txt"));
        try
        {
            File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins + "*WbNavTr.esp\n");
            var r2 = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
            Assert.True(r2.Error, $"an enabled patch was taken back: {r2.Text}");
            Assert.Equal("WbNavTr.esp is enabled in profile 'P', so the repair was not taken back and nothing was removed; untick it in Mod Organizer 2 first.", r2.Text);
            Assert.Equal(written, Listing(output));
            File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins);
            File.WriteAllText(Path.Combine(prof, "modlist.txt"), "+SkyWright - WbNavTr\n" + modlist);
            var r3 = await tools.Call("workbench_act", A(("verb", "repair_take_back")));
            Assert.True(r3.Error, $"a patch whose mod is enabled was taken back: {r3.Text}");
            Assert.Equal("the mod 'SkyWright - WbNavTr' is enabled in profile 'P', so the repair was not taken back and nothing was removed; untick it in Mod Organizer 2 first.", r3.Text);
            Assert.Equal(written, Listing(output));
        }
        finally
        {
            File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins);
            File.WriteAllText(Path.Combine(prof, "modlist.txt"), modlist);
        }
        // the refusals kept the write: with the causes gone it is taken back
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.Equal(new[] { "keep.txt" }, Listing(output).Keys);
    }

    /// <summary>C2701 (r12, defect 5): a preview or write driven through the state tools marks its row in the window's list
    /// (the surface's ShowFinding: the Other issues tab in front, the row selected and scrolled into view), before it runs,
    /// as a click on the row would have.</summary>
    [Fact]
    public async Task C2701_a_preview_and_a_write_through_the_state_tools_mark_their_row_in_the_list()
    {
        var output = Path.Combine(_w.Root, "out-mark"); Directory.CreateDirectory(output);
        var (desk, _) = Desk(output, "mark");
        var surface = new Surface { Rows = new[] { Row() }, Desk = desk };
        await using var tools = await Tools.Start(surface);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        Assert.Equal(new[] { 1 }, surface.Shown);
        await tools.Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavMark")));
        Assert.Equal(new[] { 1, 1 }, surface.Shown);
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
    }

    /// <summary>C2702 (r14, take-back hole): navedit writes the set and reads it back, then the re-check cannot run (the
    /// inputs name a navownprobe that is not there at write time). The patch is recorded as soon as it is in the Output
    /// Folder: the take-back is offered (Changed raised, Made set), the answer and the state say it is written but not
    /// checked and why, and Take back removes exactly what the write made (the read-back navedit left beside the patch was
    /// moved to the work folder, so the record names the patch alone).</summary>
    [Fact]
    public async Task C2702_a_set_written_whose_re_check_cannot_run_is_recorded_said_as_not_checked_and_taken_back_whole()
    {
        var output = Path.Combine(_w.Root, "out-nocheck"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        string probe = NavRepairWorld.Probe;
        var (desk, _) = Desk(output, "nocheck", () => probe);
        int changed = 0; desk.Changed += () => changed++;
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var before = Listing(output);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        probe = Path.Combine(_w.Root, "no-navownprobe-here", "navownprobe.exe");
        var (err, text) = await tools.Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavNoCheck")));
        var esp = Path.GetFullPath(Path.Combine(output, "SkyWright - WbNavNoCheck", "WbNavNoCheck.esp"));
        Assert.True(desk.Made is not null, $"the written patch was not recorded, so Take back has nothing to remove; the answer: {text}");
        Assert.True(changed >= 1, "the desk did not raise Changed, so the window's Take back button stays off");
        Assert.False(err, $"the write of a patch now in the Output Folder was answered as a refusal: {text}");
        Assert.Equal(new[] { esp }, desk.Made!.Files.Select(f => Path.GetFullPath(f.Path)));
        var said = P(JsonDocument.Parse(text).RootElement, "said").GetString()!;
        Assert.Equal($"repair written, not checked: WbNavNoCheck.esp was written in the mod folder 'SkyWright - WbNavNoCheck' in the Output Folder, but its check could not finish (navownprobe is not built at '{probe}'; build _geometry-harness/navownprobe in Release first); use Take back repair to remove it.", said);
        var w = P(P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair"), "written");
        Assert.Equal(esp, Path.GetFullPath(P(w, "patch").GetString()!), ignoreCase: true);
        Assert.False(P(w, "checkFinished").GetBoolean());
        Assert.StartsWith("navownprobe is not built at", P(w, "checkNotFinished").GetString());
        Assert.Equal(before.Keys.Append("SkyWright - WbNavNoCheck").Append(Path.Combine("SkyWright - WbNavNoCheck", "WbNavNoCheck.esp")).Append(RepairLedger.FileName).Order(StringComparer.OrdinalIgnoreCase), Listing(output).Keys);
        var tb = P(await tools.Ok("workbench_act", A(("verb", "repair_take_back"))), "said").GetString()!;
        Assert.Equal($"took back the repair: removed WbNavNoCheck.esp and its mod folder 'SkyWright - WbNavNoCheck' from the Output Folder {output}; nothing else there was touched.", tb);
        Assert.Equal(before, Listing(output));
    }

    /// <summary>C2703 (r14): the read-back is missing beside the patch (a stand-in navedit writes a plugin and exits 0, as a
    /// navedit that lost its read-back would): the patch is recorded, said as not checked, and taken back whole.</summary>
    [Fact]
    public async Task C2703_a_set_written_with_no_read_back_beside_it_is_recorded_and_taken_back()
    {
        var output = Path.Combine(_w.Root, "out-norb"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        var stub = StubNavedit("navedit-norb", "mkdir \"%~dp5\"\necho stand-in plugin> \"%~5\"\necho navedit write: wrote %~5\nexit /b 0\n");
        var (desk, _) = Desk(output, "norb", navedit: () => stub);
        int changed = 0; desk.Changed += () => changed++;
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var before = Listing(output);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var (err, text) = await tools.Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavNoRb")));
        Assert.True(desk.Made is not null, $"the written patch was not recorded; the answer: {text}");
        Assert.True(changed >= 1, "the desk did not raise Changed");
        Assert.False(err, $"answered as a refusal: {text}");
        var said = P(JsonDocument.Parse(text).RootElement, "said").GetString()!;
        Assert.StartsWith("repair written, not checked: WbNavNoRb.esp was written in the mod folder 'SkyWright - WbNavNoRb' in the Output Folder, but its check could not finish (navedit wrote ", said);
        Assert.Contains(" but left no read-back beside it; its log is " + Path.Combine(_w.Root, "work-norb", "repair-write-"), said);
        Assert.EndsWith("); use Take back repair to remove it.", said);
        Assert.False(P(P(P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair"), "written"), "checkFinished").GetBoolean());
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.Equal(before, Listing(output));
    }

    /// <summary>C2704 (r14): a navedit write that stops part-way and leaves its new folder and a partial plugin in the Output
    /// Folder (a stand-in navedit; the real one removes what it staged, C2695): the write is refused in one sentence that says
    /// what it left and that Take back removes it, the state shows nothing written, and Take back leaves the Output Folder as
    /// it was.</summary>
    [Fact]
    public async Task C2704_a_set_write_that_stops_part_way_leaving_its_folder_is_recorded_and_taken_back()
    {
        var output = Path.Combine(_w.Root, "out-partway"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        var stub = StubNavedit("navedit-partway", "mkdir \"%~dp5\"\necho half a plugin> \"%~5\"\necho navedit write: the stand-in stopped here\nexit /b 1\n");
        var (desk, _) = Desk(output, "partway", navedit: () => stub);
        int changed = 0; desk.Changed += () => changed++;
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var before = Listing(output);
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var (err, text) = await tools.Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavPart")));
        Assert.True(desk.Made is not null, $"what the failed write left was not recorded; the answer: {text}");
        Assert.True(changed >= 1, "the desk did not raise Changed");
        Assert.True(err, $"a write that stopped part-way was not refused: {text}");
        Assert.Equal("the write of WbNavPart.esp stopped part-way (navedit write: the stand-in stopped here) and left the mod folder 'SkyWright - WbNavPart' in the Output Folder; use Take back repair to remove it.", text);
        Assert.Equal(JsonValueKind.Null, P(await tools.Ok("workbench_state", A(("project", new[] { "repair" }))), "repair", "written").ValueKind);
        await tools.Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.Equal(before, Listing(output));
    }

    /// <summary>The review of view round 3 (MF3): the set route's own gate, which no fixture reached (the fixture's set plan
    /// has no top-level ops, so the desk never asks it). A plan that carries the set and, beside it, edits of its own (here the
    /// set's edits as top-level ops, handed to the desk by a stand-in navownprobe) reaches it: a choice for one record the
    /// write carries that the load order no longer accepts (it names an element the record does not have) refuses the repair
    /// in one sentence whose way out is the repair bar's own "Parent records", and the desk lists exactly that record for it;
    /// nothing is written and navedit is never run.</summary>
    [Fact]
    public async Task A_stale_choice_refuses_a_set_repair_at_its_gate_with_the_repair_bars_way_out_for_exactly_that_record()
    {
        var output = Path.Combine(_w.Root, "out-stale");
        Directory.CreateDirectory(output);
        var target = new WriteTarget(_w.Instance, "P", _w.DataDir, output);
        // the real plan of the set, with the set's edits also as the plan's own ops
        var (real, _) = Desk(output, "stale-real");
        var plan = JsonNode.Parse(File.ReadAllText((await real.PreviewAsync(Row())).Plan))!;
        var edits = plan["plans"]!.AsArray().First(x => (string?)x!["class"] == "use_version" && x["edits"]!.AsArray().Count > 0)!["edits"]!.AsArray();
        // navedit's spelling of a copy (from_plugin) is the houseCARL writer's from_source
        var own = edits.DeepClone().AsArray();
        foreach (var op in own.Select(o => o!.AsObject()))
            if (op.Remove("from_plugin", out var from)) op["from_source"] = from;
        plan["ops"] = own;
        var prepared = Path.Combine(_w.Root, "plan-set-and-ops.json");
        File.WriteAllText(prepared, plan.ToJsonString());
        var probe = StubNavedit("probe-set-and-ops", $"echo stand-in navownprobe\n:next\nif \"%~1\"==\"\" exit /b 0\nif \"%~1\"==\"--repair-plan\" copy /y \"{prepared}\" \"%~2\" >nul\nshift\ngoto next\n");
        var naveditRan = Path.Combine(_w.Root, "navedit-ran.txt");
        var navedit = StubNavedit("navedit-never", $"echo ran > \"{naveditRan}\"\nexit /b 1\n");
        var (desk, started) = Desk(output, "stale", () => probe, () => navedit);
        var pv = await desk.PreviewAsync(Row());
        Assert.NotNull(pv.Set);
        Assert.NotEmpty(pv.Ops);
        // the records the write carries, as the core names them; one of them gets a choice that no longer fits
        await using var w = PatchWriter.OpenInProcess(target, Path.Combine(_w.Root, "hc-stale-ask"), TestCorpus.Path, _ => { });
        var ops = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(pv.Ops.ToJsonString())!;
        var asked = await RepairParentGate.CheckAsync(w, ops, "WbNavSetStale.esp", output);
        var carried = asked.Bare.Carried.Select(c => c.Record).Distinct().ToList();
        Assert.True(carried.Count > 0, $"the core names no parent this write carries (its refusal: {asked.Bare.Refusal ?? "none"}); ops: {pv.Ops.ToJsonString()[..Math.Min(1500, pv.Ops.ToJsonString().Length)]}");
        var stale = carried[0];
        var before = Listing(output);
        ParentChoices.Offer(target, stale, new[] { new SkyWright.Core.ParentTake(stale, "NoSuchElement", "Skyrim.esm") });
        try
        {
            var refused = await Assert.ThrowsAsync<RepairParentsOpen>(() => desk.WriteAsync(Row(), "WbNavSetStale"));
            Assert.Contains("not written", refused.Message);
            Assert.Contains("NoSuchElement", refused.Message);
            Assert.Contains("\"Parent records\" beside Write repair", refused.Message);
            Assert.DoesNotContain("Write patch", refused.Message);
            Assert.DoesNotContain("\n", refused.Message);
            var o = desk.OpenParents;
            Assert.NotNull(o);
            Assert.Equal((target, "WbNavSetStale.esp"), (o!.Value.Target, o.Value.Plugin));
            Assert.Equal(new[] { stale }, o.Value.Open.Select(x => x.Record).Distinct());   // exactly the record with the stale choice
            Assert.Null(desk.Made);
            Assert.Equal(before, Listing(output));
            Assert.False(File.Exists(naveditRan), "navedit ran although the gate refused the repair");
            Assert.True(started() > 0, "the set route never asked the gate");
        }
        finally { ParentChoices.Offer(target, stale, Array.Empty<SkyWright.Core.ParentTake>()); }
    }

    [Fact]
    public async Task C2695_a_set_write_navedit_refuses_shows_its_sentence_and_leaves_the_output_folder_as_it_was()
    {
        var output = Path.Combine(_w.Root, "out-refused"); Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "keep.txt"), "left as it was\n"u8.ToArray());
        var (desk, started) = Desk(output, "refused");
        await using var tools = await Tools.Start(new Surface { Rows = new[] { Row() }, Desk = desk });
        var before = Listing(output);
        // 1. navedit's read-back fails (its test switch): the patch is staged, then nothing is moved into the Output Folder
        await tools.Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        string? was = Environment.GetEnvironmentVariable("NAVEDIT_FAIL_READBACK");
        (bool Error, string Text) r1;
        Environment.SetEnvironmentVariable("NAVEDIT_FAIL_READBACK", "1");
        try { r1 = await tools.Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavFail"))); }
        finally { Environment.SetEnvironmentVariable("NAVEDIT_FAIL_READBACK", was); }
        Assert.True(r1.Error, $"the write was not refused: {r1.Text}");
        var staged = Path.Combine(output, "SkyWright - WbNavFail");
        Assert.Contains($"navedit write: the patch did not hold, so nothing was written to {staged}; see the lines above.", r1.Text);
        Assert.Equal(before, Listing(output));
        // 2. a plan navedit no longer re-plans the same (one edit of the set's row tampered): refused before anything is staged
        var pv = desk.Preview!;
        var plan = JsonNode.Parse(File.ReadAllText(pv.Plan))!;
        var seed = plan["plans"]!.AsArray().First(x => (string?)x!["class"] == "use_version" && x["edits"]!.AsArray().Count > 0)!;
        seed["edits"]!.AsArray()[^1]!["value"] = "0";
        File.WriteAllText(pv.Plan, plan.ToJsonString());
        var r2 = await tools.Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavStale")));
        Assert.True(r2.Error, $"the tampered write was not refused: {r2.Text}");
        Assert.Contains($"navedit write: carrying Mover.esp's version of {SA} no longer plans the same on this load order", r2.Text);
        Assert.Equal(before, Listing(output));
        Assert.Equal(0, started());
        // extended (r14): a refused write that left nothing records nothing, so there is nothing to take back
        Assert.Null(desk.Made);
    }
}
