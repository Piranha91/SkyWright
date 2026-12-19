using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using Workbench;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The navmesh repair fixture (<c>navownprobe --write-navrepair-fixture</c>, the one tests/test_navmesh_repair_rules.py
/// reads) laid out as an MO2 instance with one profile, an empty game Data folder, the order as an evaluation candidate,
/// and an Output Folder outside the instance.</summary>
public sealed class NavRepairWorld : IDisposable
{
    internal static readonly string[] Plugins = { "Skyrim.esm", "Dawnguard.esm", "RpA.esp", "RpB.esp", "RpD.esp" };
    public string Root { get; }
    public string Instance => Path.Combine(Root, "instance");
    public string Game => Path.Combine(Root, "game");
    public string DataDir => Path.Combine(Game, "Data");
    public string Output => Path.Combine(Root, "out");
    public string Candidate => Path.Combine(Root, "candidate.json");
    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, HarnessShared.CheckoutLayout.Marker))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("no SkyWright.sln above the test's folder");
    }
    internal static string Probe => NavRepairLane.ProbeExe(TestBuild.Layout.Root);

    public NavRepairWorld()
    {
        Root = Path.Combine(Path.GetTempPath(), "hc-wb-navrepair-" + Guid.NewGuid().ToString("N"));
        var fixture = Path.Combine(Root, "fixture");
        if (!File.Exists(Probe)) throw new InvalidOperationException($"navownprobe is not in the build at {Probe}; build the solution first.");
        Directory.CreateDirectory(Root);
        var (exit, text) = Recheck.Run(Probe, new[] { "--write-navrepair-fixture", fixture }, Path.Combine(Root, "fixture-write.log"));
        if (exit != 0 || !Plugins.All(p => File.Exists(Path.Combine(fixture, p)))) throw new InvalidOperationException($"the fixture was not written (exit {exit}): {text}");
        var profile = Path.Combine(Instance, "profiles", "P");
        Directory.CreateDirectory(profile); Directory.CreateDirectory(Path.Combine(Instance, "overwrite"));
        Directory.CreateDirectory(DataDir); Directory.CreateDirectory(Output);
        foreach (var p in Plugins)
        {
            var d = Path.Combine(Instance, "mods", Path.GetFileNameWithoutExtension(p));
            Directory.CreateDirectory(d);
            File.Copy(Path.Combine(fixture, p), Path.Combine(d, p));
        }
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), string.Concat(Plugins.Select(p => "*" + p + "\n")));
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), string.Concat(Plugins.Select(p => p + "\n")));
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), string.Concat(Enumerable.Reverse(Plugins).Select(p => "+" + Path.GetFileNameWithoutExtension(p) + "\n")));
        File.WriteAllText(Candidate, new JsonObject
        {
            ["SchemaVersion"] = 1, ["Name"] = "nr", ["BaseProfile"] = "P",
            ["Plugins"] = new JsonArray(Plugins.Select(p => (JsonNode)p).ToArray()),
            ["Mods"] = new JsonArray(Enumerable.Reverse(Plugins).Select(p => (JsonNode)Path.GetFileNameWithoutExtension(p)).ToArray()),
            ["Changes"] = new JsonArray(),
        }.ToJsonString());
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { /* best effort */ } }
}

/// <summary>The Workbench's navmesh repair lane through its state tools (C2479, review of Gate C part 1, finding 2):
/// <c>workbench_act repair_preview finding=1</c> then <c>repair_write</c> on the repair fixture's order, with no scene shown
/// (a navmesh row opens none), the preview and write being <see cref="RepairDesk"/>'s and <see cref="NavRepairLane"/>'s own
/// (navownprobe and the houseCARL server this checkout builds), the state read back with <c>workbench_state</c> part
/// <c>repair</c>. The Findings row is L5's broken link (EDGE-IDX L5 -> R5 3, whose unique candidate is R5 1); L5's cell is
/// renamed by RpD.esp, so the write must forward RpD's cell for the read-back to hold.</summary>
[Trait("tier", "integration")]
public sealed class NavRepairLaneTests : IClassFixture<NavRepairWorld>, IAsyncLifetime
{
    const string L5 = "000A05:Skyrim.esm", Cell00 = "000900:Skyrim.esm";
    readonly NavRepairWorld _w;
    public NavRepairLaneTests(NavRepairWorld w) => _w = w;

    /// <summary>The window's surface with no scene shown (a navmesh row opens none): one Findings row, L5's EDGE-IDX, and a
    /// repair desk whose inputs are the fixture's, as Shell's are the open bundle's.</summary>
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
    }

    Dispatcher _ui = null!;
    Surface _surface = null!;
    /// <summary>The navownprobe the desk's inputs name at the next call, when not the build's (the inputs are read at each call).</summary>
    string? _probeAt;
    StateServer _server = null!;
    McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Dispatcher? d = null; using var ready = new ManualResetEventSlim();
        var t = new Thread(() => { d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "fake UI thread" };
        t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
        _ui = d!;
        var row = new FindingRow("geometry.navmesh-ownership", "EDGE-IDX", "Skyrim.esm", "RpA.esp", "L5 links R5 triangle 3, past its table",
                                 L5, null, "the names read did not reach this reference, so its cell is not known", "finding", "edge-idx|" + L5);
        _surface = new Surface
        {
            Rows = new[] { new RankedFinding(1, row, false, "", 0) },
            Desk = new RepairDesk(() => (_w.Candidate, new WriteTarget(_w.Instance, "P", _w.DataDir, _w.Output), _probeAt ?? NavRepairWorld.Probe, Path.Combine(_w.Root, "work")),
                                  t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(_w.Root, "hcdata"), TestCorpus.Path, _ => { }))),
        };
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        _server = await StateServer.StartAsync(port, new StateHub(_ui, _surface));
        _client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(_server.Url + "/"), TransportMode = HttpTransportMode.StreamableHttp }));
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
        await _surface.Desk.DisposeWriterAsync();
        _ui.InvokeShutdown();
    }

    async Task<JsonElement> Ok(string tool, Dictionary<string, object?> args)
    {
        var r = await _client.CallToolAsync(tool, args, cancellationToken: new CancellationTokenSource(TimeSpan.FromMinutes(5)).Token);
        var text = string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.False(r.IsError == true, $"{tool} refused: {text}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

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

    static Dictionary<string, object?> A(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public async Task C2479_repair_preview_then_repair_write_show_the_plan_write_under_the_output_folder_read_back_and_re_check()
    {
        var sw = Stopwatch.StartNew();
        // the preview: L5 re-pointed at R5 triangle 1, nothing written
        var pv = await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        Assert.StartsWith("repair preview, nothing written: the repair of " + L5, P(pv, "said").GetString());
        var rp = P(await Ok("workbench_state", A(("project", new[] { "repair" }))), "repair");
        var plans = P(rp, "plans").EnumerateArray().Select(e => (P(e, "navmesh").GetString()!, P(e, "status").GetString()!)).ToList();
        Assert.Equal(new[] { (L5, "planned") }, plans);
        Assert.True(P(rp, "edits").GetInt32() >= 1, $"the preview shows {P(rp, "edits").GetInt32()} edits");
        Assert.Equal(JsonValueKind.Null, P(rp, "written").ValueKind);
        Assert.Empty(Directory.GetFiles(_w.Output, "*.esp", SearchOption.AllDirectories));
        var outputBefore = Listing(_w.Output);

        // The core carries the cell's own winner in the first write; read-back needs no corrective forward.
        var wr = await Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavRepair")));
        // CORRECTED (r13, wording 1): the outcome first (the re-check's verdicts, whether anything is new), then the plugin and
        // its mod folder, not a path; the read-back detail is in the Log and the state's readBack, not here
        var wsaid = P(wr, "said").GetString()!;
        Assert.Matches(@"^repair written: \d+ findings? repaired(; [^.]+)?; nothing is new with the patch\. Wrote WbNavRepair\.esp in the mod folder 'SkyWright - WbNavRepair' in the Output Folder\. It reads back as planned \(the details are in the Log\)\. Nothing is enabled: the patch loads only when you enable it in Mod Organizer 2\.$", wsaid);
        foreach (var word in new[] { _w.Output, "(s)", "winner", "forwarded" }) Assert.DoesNotContain(word, wsaid);
        var w = P(P(await Ok("workbench_state", A(("project", new[] { "repair" }))), "repair"), "written");
        var esp = Path.GetFullPath(Path.Combine(_w.Output, "SkyWright - WbNavRepair", "WbNavRepair.esp"));
        Assert.Equal(esp, Path.GetFullPath(P(w, "patch").GetString()!), ignoreCase: true);
        Assert.True(File.Exists(esp), $"no patch at {esp}");
        Assert.Equal(NavRepairWorld.Plugins.Length, Directory.GetDirectories(Path.Combine(_w.Instance, "mods")).Length);
        var checkedRecords = P(w, "readBackChecked").EnumerateArray().ToDictionary(e => P(e, "record").GetString()!, e => P(e, "holds").GetBoolean());
        Assert.True(checkedRecords.GetValueOrDefault(L5) && checkedRecords.GetValueOrDefault("Cell " + Cell00),
                    $"the read-back checked {string.Join(", ", checkedRecords.Select(kv => $"{kv.Key} {(kv.Value ? "holds" : "FAILS")}"))}; it must hold {L5} and Cell {Cell00}");
        Assert.True(P(w, "readBackHolds").GetBoolean(), $"the read-back: {P(w, "readBack").GetString()}");
        Assert.Empty(P(w, "forwarded").EnumerateArray());
        var verdicts = P(w, "verdicts").EnumerateArray().Select(e => (P(e, "row").GetString()!, P(e, "kind").GetString()!, P(e, "verdict").GetString()!)).ToList();
        Assert.Contains((L5, "EDGE-IDX", "repaired"), verdicts);
        Assert.Empty(P(w, "created").EnumerateArray().Select(e => e.GetString()).Where(c => c!.StartsWith("EDGE") || c.StartsWith("NAV-GROUND")));
        Assert.True(sw.Elapsed < TimeSpan.FromMinutes(5), $"took {sw.Elapsed}");

        // extended (r12, defect 2): the houseCARL writer's patch is taken back too; what the write made in its own new folder
        // goes, and the Output Folder is byte for byte as before the write
        var tb = await Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.StartsWith("took back the repair: removed WbNavRepair.esp and its mod folder 'SkyWright - WbNavRepair'", P(tb, "said").GetString());
        Assert.Equal(outputBefore, Listing(_w.Output));
    }

    /// <summary>Round 3, point 5: the houseCARL route's repair carries RpD.esp's cell, so its patch masters RpD.esp; written on
    /// a staged order while the real profile has RpD.esp off, the repair's answer says so.</summary>
    [Fact]
    public async Task A_relink_repair_says_when_its_patch_needs_a_plugin_the_profile_has_switched_off()
    {
        var prof = Path.Combine(_w.Instance, "profiles", "P");
        var staged = Path.Combine(_w.Root, "staged-masters", "P"); Directory.CreateDirectory(staged);
        foreach (var f in Directory.EnumerateFiles(prof)) File.Copy(f, Path.Combine(staged, Path.GetFileName(f)), true);
        var output = Path.Combine(_w.Root, "out-masters"); Directory.CreateDirectory(output);
        var desk = new RepairDesk(() => (_w.Candidate, new WriteTarget(_w.Instance, "P", _w.DataDir, output) { OrderProfileDir = staged }, NavRepairWorld.Probe, Path.Combine(_w.Root, "work-masters")),
                                  t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(_w.Root, "hcdata-masters"), TestCorpus.Path, _ => { })));
        try
        {
            await desk.PreviewAsync(_surface.Rows[0]);
            string plugins = File.ReadAllText(Path.Combine(prof, "plugins.txt"));
            try
            {
                File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins.Replace("*RpD.esp", "RpD.esp"));
                var w = await desk.WriteAsync(_surface.Rows[0], "WbNavMs");
                Assert.Contains("RpD.esp", PatchWriter.MastersOf(w.Patch));
                Assert.EndsWith(" The patch needs RpD.esp, which profile 'P' has switched off: enable it in MO2 before playing.", w.Sentence);
            }
            finally { File.WriteAllText(Path.Combine(prof, "plugins.txt"), plugins); }
            await desk.TakeBackAsync();
        }
        finally { await desk.DisposeWriterAsync(); }
    }

    /// <summary>Round 4, point 6: with "SkyWright - WbNavDup" already in the Output Folder the core writes WbNavDup_001; the
    /// repair's read-back, re-check, sentence and take-back follow the file the write's answer names. The older folder's
    /// file (not even a plugin) is never read and is left as it was.</summary>
    [Fact]
    public async Task A_repair_beside_a_folder_of_the_same_name_reads_back_and_takes_back_the_file_it_wrote()
    {
        var output = Path.Combine(_w.Root, "out-dup");
        var oldDir = Path.Combine(output, "SkyWright - WbNavDup"); Directory.CreateDirectory(oldDir);
        File.WriteAllBytes(Path.Combine(oldDir, "WbNavDup.esp"), new byte[] { 1, 2, 3 });
        var desk = new RepairDesk(() => (_w.Candidate, new WriteTarget(_w.Instance, "P", _w.DataDir, output), NavRepairWorld.Probe, Path.Combine(_w.Root, "work-dup")),
                                  t => Task.FromResult(PatchWriter.OpenInProcess(t, Path.Combine(_w.Root, "hcdata-dup"), TestCorpus.Path, _ => { })));
        try
        {
            await desk.PreviewAsync(_surface.Rows[0]);
            var w = await desk.WriteAsync(_surface.Rows[0], "WbNavDup");
            var made = Path.Combine(output, "SkyWright - WbNavDup_001", "WbNavDup_001.esp");
            Assert.Equal(made, w.Patch);
            Assert.True(w.ReadBackHolds, w.Sentence);
            Assert.Contains("Wrote WbNavDup_001.esp in the mod folder 'SkyWright - WbNavDup_001' in the Output Folder.", w.Sentence);
            await desk.TakeBackAsync();
            Assert.False(Directory.Exists(Path.GetDirectoryName(made)));
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(oldDir, "WbNavDup.esp")));
        }
        finally { await desk.DisposeWriterAsync(); }
    }

    async Task<(bool Error, string Text)> Call(string tool, Dictionary<string, object?> args)
    {
        var r = await _client.CallToolAsync(tool, args, cancellationToken: new CancellationTokenSource(TimeSpan.FromMinutes(5)).Token);
        return (r.IsError == true, string.Join("\n", r.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    /// <summary>C2705 (r14, take-back hole): the houseCARL writer writes the patch, then its read-back cannot run (the inputs
    /// name a navownprobe that is not there at write time). The patch is recorded as soon as it is in the Output Folder, said
    /// as written but not checked with the reason, and taken back whole.</summary>
    [Fact]
    public async Task C2705_a_relink_written_whose_read_back_cannot_run_is_recorded_said_as_not_checked_and_taken_back_whole()
    {
        var desk = _surface.Desk;
        int changed = 0; desk.Changed += () => changed++;
        var before = Listing(_w.Output);
        await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        _probeAt = Path.Combine(_w.Root, "no-navownprobe-here", "navownprobe.exe");
        var (err, text) = await Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavRbFail")));
        Assert.True(desk.Made is not null, $"the written patch was not recorded, so Take back has nothing to remove; the answer: {text}");
        Assert.True(changed >= 1, "the desk did not raise Changed, so the window's Take back button stays off");
        Assert.False(err, $"the write of a patch now in the Output Folder was answered as a refusal: {text}");
        var said = P(JsonDocument.Parse(text).RootElement, "said").GetString()!;
        Assert.Equal($"repair written, not checked: WbNavRbFail.esp was written in the mod folder 'SkyWright - WbNavRbFail' in the Output Folder, but its check could not finish (navownprobe is not built at '{_probeAt}'; build _geometry-harness/navownprobe in Release first); use Take back repair to remove it.", said);
        var w = P(P(await Ok("workbench_state", A(("project", new[] { "repair" }))), "repair"), "written");
        Assert.Equal(Path.GetFullPath(Path.Combine(_w.Output, "SkyWright - WbNavRbFail", "WbNavRbFail.esp")), Path.GetFullPath(P(w, "patch").GetString()!), ignoreCase: true);
        Assert.False(P(w, "checkFinished").GetBoolean());
        Assert.StartsWith("navownprobe is not built at", P(w, "checkNotFinished").GetString());
        var tb = P(await Ok("workbench_act", A(("verb", "repair_take_back"))), "said").GetString()!;
        Assert.StartsWith("took back the repair: removed WbNavRbFail.esp and its mod folder 'SkyWright - WbNavRbFail'", tb);
        Assert.Equal(before, Listing(_w.Output));
    }

    [Fact]
    public async Task A_relink_can_be_taken_back_after_reopening_without_starting_a_writer()
    {
        var before = Listing(_w.Output);
        await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        await Ok("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "Reopen")));
        Assert.Equal("Reopen.esp", _surface.Desk.Made?.Plugin);
        await _surface.Desk.DisposeWriterAsync();
        _surface.Desk = new RepairDesk(() => (_w.Candidate, new WriteTarget(_w.Instance, "P", _w.DataDir, _w.Output),
            NavRepairWorld.Probe, Path.Combine(_w.Root, "work")), _ => throw new InvalidOperationException("No writer needed"));
        Assert.Equal("Reopen.esp", _surface.Desk.Made?.Plugin);
        await Ok("workbench_act", A(("verb", "repair_take_back")));
        Assert.Equal(before, Listing(_w.Output));
        Assert.Null(_surface.Desk.Made);
    }

    /// <summary>C2706: the read-back holds, then the re-check cannot run (a stand-in probe passes only read-back).
    /// The recorded first write includes RpD's cell, and Take back removes the patch whole.</summary>
    [Fact]
    public async Task C2706_a_relink_unable_to_re_check_is_recorded_and_taken_back_whole()
    {
        var desk = _surface.Desk;
        int changed = 0; desk.Changed += () => changed++;
        var before = Listing(_w.Output);
        await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        var stub = Path.Combine(_w.Root, "navownprobe-readback-only.cmd");
        File.WriteAllText(stub, "@echo off\r\nif not \"%~1\"==\"--repair-readback\" goto refuse\r\n\"" + NavRepairWorld.Probe + "\" %*\r\nexit /b %errorlevel%\r\n:refuse\r\necho stand-in navownprobe: no re-check here\r\nexit /b 3\r\n");
        _probeAt = stub;
        var (err, text) = await Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavRcFail")));
        Assert.True(desk.Made is not null, $"the written patch was not recorded; the answer: {text}");
        Assert.True(changed >= 1, "the desk did not raise Changed");
        Assert.False(err, $"answered as a refusal: {text}");
        var said = P(JsonDocument.Parse(text).RootElement, "said").GetString()!;
        Assert.StartsWith("repair written, not checked: WbNavRcFail.esp was written in the mod folder 'SkyWright - WbNavRcFail' in the Output Folder, but its check could not finish (the re-check could not run (exit 3); its log is ", said);
        Assert.EndsWith(": stand-in navownprobe: no re-check here); use Take back repair to remove it.", said);
        // The first write already has the right parent; no second write or corrective read-back is made.
        var dir = Directory.GetDirectories(Path.Combine(_w.Root, "work"), "repair-write-*").OrderBy(d => d, StringComparer.Ordinal).Last();
        Assert.True(File.Exists(Path.Combine(dir, "readback-applied.json")), $"no read-back in {dir}");
        Assert.False(File.Exists(Path.Combine(dir, "readback.json")));
        var esp = Path.Combine(_w.Output, "SkyWright - WbNavRcFail", "WbNavRcFail.esp");
        var recorded = desk.Made!.Files.Single(f => string.Equals(Path.GetFullPath(f.Path), Path.GetFullPath(esp), StringComparison.OrdinalIgnoreCase)).Sha256;
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(esp))), recorded, ignoreCase: true);
        var tb = P(await Ok("workbench_act", A(("verb", "repair_take_back"))), "said").GetString()!;
        Assert.StartsWith("took back the repair: removed WbNavRcFail.esp and its mod folder 'SkyWright - WbNavRcFail'", tb);
        Assert.Equal(before, Listing(_w.Output));
    }

    /// <summary>Re-review must-fix 3: a choice for the repaired navmesh's cell that no longer fits (it names an element the
    /// cell does not have) refuses the repair in one sentence whose way out is the repair bar's own "Parent records", and the
    /// desk then lists that cell for it (the button is enabled on it); nothing is written.</summary>
    [Fact]
    public async Task A_stale_choice_refuses_the_repair_with_the_repair_bars_own_way_out_and_lists_the_record()
    {
        var desk = _surface.Desk;
        var target = new WriteTarget(_w.Instance, "P", _w.DataDir, _w.Output);
        var cell = FormKey.Factory(Cell00);
        var before = Listing(_w.Output);
        await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        ParentChoices.Offer(target, cell, new[] { new ParentTake(cell, "NoSuchElement", "Skyrim.esm") });
        try
        {
            var refused = await Assert.ThrowsAsync<RepairParentsOpen>(() => desk.WriteAsync(_surface.Rows[0], "WbNavStale"));
            Assert.Contains("not written", refused.Message);
            Assert.Contains("NoSuchElement", refused.Message);
            Assert.Contains("\"Parent records\" beside Write repair", refused.Message);
            Assert.DoesNotContain("Write patch", refused.Message);
            Assert.DoesNotContain("\n", refused.Message);
            var o = desk.OpenParents;
            Assert.NotNull(o);
            Assert.Equal((target, "WbNavStale.esp"), (o!.Value.Target, o.Value.Plugin));
            Assert.Equal(new[] { cell }, o.Value.Open.Select(x => x.Record).Distinct());
            Assert.Null(desk.Made);
            Assert.Equal(before, Listing(_w.Output));
        }
        finally { ParentChoices.Offer(target, cell, Array.Empty<ParentTake>()); }
    }

    /// <summary>C2707 (r14): a write the houseCARL writer refuses before it writes (the preview's first edit names a record
    /// no plugin has) leaves nothing, so nothing is recorded and the Output Folder is as it was.</summary>
    [Fact]
    public async Task C2707_a_relink_write_the_writer_refuses_leaves_nothing_and_records_nothing()
    {
        var desk = _surface.Desk;
        var before = Listing(_w.Output);
        await Ok("workbench_act", A(("verb", "repair_preview"), ("finding", 1)));
        desk.Preview!.Ops[0]!["formid"] = "FFF123:NoSuchPlugin.esp";
        var (err, text) = await Call("workbench_act", A(("verb", "repair_write"), ("finding", 1), ("patch", "WbNavRefused")));
        Assert.True(err, $"the write was not refused: {text}");
        Assert.Null(desk.Made);
        Assert.Equal(before, Listing(_w.Output));
    }

    static SortedDictionary<string, string> Listing(string dir) => new(Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => File.Exists(f) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))) : "<dir>"), StringComparer.OrdinalIgnoreCase);
}
