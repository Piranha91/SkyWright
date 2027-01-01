using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using HarnessShared;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Workbench;
using Xunit;

[assembly: Xunit.TestFramework("WorkbenchTests.ShellFirstFramework", "workbench.tests")]

namespace WorkbenchTests;

/// <summary>Tests that set the window's shared state (<see cref="Shell"/>'s statics) run one at a time.</summary>
[CollectionDefinition("Shell", DisableParallelization = true)]
public sealed class ShellCollection
{
    /// <summary>The one STA thread every test that touches the window's shared state runs on: its controls belong to the
    /// thread that first made them.</summary>
    internal static readonly Lazy<Dispatcher> Ui = new(() =>
    {
        Dispatcher? d = null; using var ready = new ManualResetEventSlim();
        var t = new Thread(() => { d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "shell tests" };
        t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
        return d!;
    });

    /// <summary>The app's types that hold window controls in statics (Shell, the Start tab, the views): each builds them in
    /// its type initializer, on whatever thread first touches the type.</summary>
    internal static List<Type> WindowTypes() => typeof(PatchWriter).Assembly.GetTypes()
        .Where(t => !t.ContainsGenericParameters && t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(f => typeof(DispatcherObject).IsAssignableFrom(f.FieldType) && f.IsInitOnly))
        .ToList();

    /// <summary>Runs those type initializers on the shell-tests thread, so the controls are its whichever test (on any thread,
    /// in any order) touches a window type later. Without this the first toucher won, and a test on this thread then failed
    /// with "The calling thread cannot access this object" (H3g, since 24 November). <see cref="ShellFirstFramework"/> calls it
    /// before any test is found or run.</summary>
    internal static void OwnTheWindowControls()
    {
        var types = WindowTypes();
        Ui.Value.Invoke(() => { foreach (var t in types) System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle); });
    }
}

/// <summary>xunit's own framework, which first gives the window's static controls to the shell-tests thread
/// (<see cref="ShellCollection.OwnTheWindowControls"/>): its constructor runs before discovery and before any test, on one
/// thread. A module initializer was tried first and was not enough: a test thread could run while it was still running.</summary>
public sealed class ShellFirstFramework : Xunit.Sdk.XunitTestFramework
{
    public ShellFirstFramework(Xunit.Abstractions.IMessageSink messageSink) : base(messageSink) => ShellCollection.OwnTheWindowControls();
}

/// <summary>H3's fixture: a hand-built bundle with a verify-bundle verdict of its own, so the
/// reader, the ranking and the state tools are tested without the controller. Arms baseline and candidate-01 (the review
/// arm). Overlap rows (Conflicts): 7 created on the review arm, of which the differential's capped examples name 2. Findings:
/// navmesh-ownership rows (calibrated-inference), one water row (record-fact) and two switch-census json entries.</summary>
public sealed class FindingsBundle : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "hc-wb-findings-" + Guid.NewGuid().ToString("N"));
    public string Dir => Path.Combine(Root, "bundle");
    public string Verify => Path.Combine(Root, "verify.json");
    public const string Sel = "HcSel.esp", Other = "HcOther.esp", Base = "HcBase.esm";
    public const string CellA = "000A01:HcBase.esm";
    readonly JsonArray _outputs = new();

    static string Sha(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();

    static Conflict Nav(string a, string b, string fk, PhysicalState? ph = PhysicalState.Holds) =>
        new("CLOBBERED", a, b, "a navmesh row", new[] { new ConflictRecord(fk, "placed-ref", null, ph) });

    void Receipt(string key, string check, string output, string relOut, object? file, string adapterOutput)
    {
        var full = Path.Combine(Dir, relOut.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (file is ConflictFile cf) ConflictIo.Write(full, cf); else File.WriteAllText(full, (string)file!);
        File.WriteAllText(Path.Combine(Dir, "receipts", key + ".json"), JsonSerializer.Serialize(new
        {
            checkId = check, result = new { execution = "completed" }, validation = new { accepted = true, sentence = "accepted" },
            outputs = new[] { new { path = relOut } }, adapter = new { output = adapterOutput },
        }));
        _outputs.Add(new JsonObject { ["receipt"] = key, ["recordedPath"] = relOut, ["path"] = relOut, ["present"] = true, ["matches"] = true, ["sha256"] = Sha(full) });
    }

    /// <summary>Puts <paramref name="rows"/> in place of the navmesh check's result on <paramref name="arm"/>, its receipt and the verdict kept true.</summary>
    internal void Navmesh(string arm, params Conflict[] rows)
    {
        string rel = $"outputs/nav/{arm}.json", full = Path.Combine(Dir, rel.Replace('/', Path.DirectorySeparatorChar));
        ConflictIo.Write(full, new ConflictFile("navownprobe", "i", "2026-11-15T00:00:00Z", rows));
        var v = JsonNode.Parse(File.ReadAllText(Verify))!;
        v["receiptOutputs"]!.AsArray().Single(o => (string)o!["path"]! == rel)!["sha256"] = Sha(full);
        File.WriteAllText(Verify, v.ToJsonString());
    }

    /// <summary>Adds a check the plan then lists, with one accepted result on <paramref name="arm"/>.</summary>
    internal void Add(string check, string arm, ConflictFile file, bool placed = false)
    {
        var plan = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, "plan.json")))!;
        if (!plan["checks"]!.AsArray().Any(c => (string)c!["checkId"]! == check))
            plan["checks"]!.AsArray().Add(new JsonObject { ["checkId"] = check, ["evidence"] = new JsonObject { ["strength"] = "calibrated-inference" } });
        File.WriteAllText(Path.Combine(Dir, "plan.json"), plan.ToJsonString());
        int had = _outputs.Count;
        Receipt($"{check}__{arm}" + (placed ? "__arm" : ""), check, "conflict-file", $"outputs/{check}/{arm}.json", file, "conflict-file");
        var v = JsonNode.Parse(File.ReadAllText(Verify))!;
        v["receiptOutputs"]!.AsArray().Add(_outputs[had]!.DeepClone());
        File.WriteAllText(Verify, v.ToJsonString());
    }

    /// <param name="variant">full; findingsOnly (no overlap rows); unclickable (navmesh and water rows only, and no
    /// names, so no row opens the viewer); clean (every receipt accepted, no row anywhere).</param>
    /// <param name="manual">a manual run's plan (its review arm named), whose bundle leaves out the rows the baseline has too;
    /// false: an evaluation plan with no review arm, every row listed.</param>
    public FindingsBundle(bool findingsOnly = false, string variant = "full", bool manual = true)
    {
        Directory.CreateDirectory(Path.Combine(Dir, "receipts"));
        var checks = new JsonArray(
            new JsonObject { ["checkId"] = "geometry.object-overlap", ["evidence"] = new JsonObject { ["strength"] = "calibrated-inference" } },
            new JsonObject { ["checkId"] = "geometry.navmesh-ownership", ["evidence"] = new JsonObject { ["strength"] = "calibrated-inference" } },
            new JsonObject { ["checkId"] = "environment.water-boundaries", ["evidence"] = new JsonObject { ["strength"] = "record-fact" } },
            new JsonObject { ["checkId"] = "state.switch-census", ["evidence"] = new JsonObject { ["strength"] = "record-fact" } });
        File.WriteAllText(Path.Combine(Dir, "plan.json"), new JsonObject
        {
            ["planId"] = "findings-fixture", ["reviewArm"] = manual ? "candidate-01" : null,
            ["arms"] = new JsonArray(new JsonObject { ["armId"] = "baseline", ["kind"] = "baseline" }, new JsonObject { ["armId"] = "candidate-01", ["kind"] = "candidate" }),
            ["targets"] = new JsonArray(new JsonObject { ["name"] = Sel }), ["checks"] = checks,
        }.ToJsonString());
        string T = "2026-11-15T00:00:00Z";
        bool clean = variant == "clean", unclickable = variant == "unclickable";
        if (clean || unclickable) findingsOnly = true;
        if (!findingsOnly)
        {
            var created = Enumerable.Range(0, 7).Select(i => new Conflict("OVERLAP", Sel, Base, "an overlap",
                new[] { new ConflictRecord($"0008{i:X2}:{Sel}", "placed-ref", null, PhysicalState.Holds) },
                new[] { new ConflictRecord("000900:" + Base, "placed-ref", null) })).ToList();
            Receipt("geometry.object-overlap__baseline__arm", "geometry.object-overlap", "conflict-file", "outputs/ov/baseline.json", new ConflictFile("overlapprobe", "i", T, Array.Empty<Conflict>(),
                DoorReach: variant == "motion" ? new("policy", 36, 36, 35, [new("04816B:Skyrim.esm", "041247:Skyrim.esm", CellA)]) : null,
                MotionCache: variant == "motion" ? new(true, 8, 0, 0, 0) : null), "conflict-file");
            Receipt("geometry.object-overlap__candidate-01__arm", "geometry.object-overlap", "conflict-file", "outputs/ov/candidate-01.json", new ConflictFile("overlapprobe", "i", T, created,
                DoorReach: variant == "motion" ? new("policy", 6, 5, 4, [new("04816B:Skyrim.esm", "041247:Skyrim.esm", CellA)]) : null,
                MotionCache: variant == "motion" ? new(true, 3, 2, 2, 0) : null), "conflict-file");
            var ids = created.Take(2).Select(c => ConflictIo.RowIdentity(c.Kind, c.Necessary[0].FormKey, c.Alternative![0].FormKey, c.A, null)).ToArray();
            File.WriteAllText(Path.Combine(Dir, "receipts", "geometry.object-overlap__candidate-01__diff.json"), JsonSerializer.Serialize(new
            { validation = new { accepted = true }, orderEvaluation = new { created = new { created = 7, newDefect = 7, unmeasured = 0, newExamples = ids } } }));
        }
        // navmesh: N1 target vs N2 not (key 1); N3 created vs N4 in both (key 2); N6 Holds vs N7 unmeasured (key 4);
        // N8 a Static base vs N9 unread (key 5)
        var navBase = new[] { Nav(Other, Base, "000B00:" + Other), Nav(Other, Base, "000B04:" + Other), Nav(Other, Base, "000B06:" + Other), Nav(Other, Base, "000B07:" + Other, null),
                              Nav(Other, Base, "000B08:" + Other), Nav(Other, Base, "000B09:" + Other) };
        if (clean) navBase = Array.Empty<Conflict>();
        var navCand = clean ? navBase : navBase.Concat(new[] { Nav(Sel, Base, "000B01:" + Sel), Nav(Other, Base, "000B02:" + Other), Nav(Other, Base, "000B03:" + Other) }).ToArray();
        // N1 and N2 are created too; N1 is the only one naming a target
        Receipt("geometry.navmesh-ownership__baseline__arm", "geometry.navmesh-ownership", "conflict-file", "outputs/nav/baseline.json", new ConflictFile("navownprobe", "i", T, navBase), "conflict-file");
        Receipt("geometry.navmesh-ownership__candidate-01__arm", "geometry.navmesh-ownership", "conflict-file", "outputs/nav/candidate-01.json", new ConflictFile("navownprobe", "i", T, navCand), "conflict-file");
        var water = clean ? Array.Empty<Conflict>() : new[] { new Conflict("WATER", Other, Base, "a water row", new[] { new ConflictRecord("000C01:" + Other, "placed-ref", null, PhysicalState.Holds) }) };
        Receipt("environment.water-boundaries__baseline__arm", "environment.water-boundaries", "conflict-file", "outputs/water/baseline.json", new ConflictFile("waterprobe", "i", T, water), "conflict-file");
        Receipt("environment.water-boundaries__candidate-01__arm", "environment.water-boundaries", "conflict-file", "outputs/water/candidate-01.json", new ConflictFile("waterprobe", "i", T, water), "conflict-file");
        Receipt("state.switch-census__candidate-01", "state.switch-census", "json", "outputs/switch/candidate-01.json",
                clean || unclickable ? """{"summary":{},"perPlugin":[],"unreadable":[],"switches":[],"jointFlips":[]}""" : """{"summary":{},"perPlugin":[],"unreadable":[],"switches":[{"key":"000D02:HcOther.esp","edid":"HcSw2","cell":"HcCell (int)","cellKey":"000A01:HcBase.esm","position":"(0, 0, 0)","owner":"HcOther.esp"},{"key":"000D01:HcOther.esp","edid":"HcSw1","cell":"HcCell (int)","cellKey":"000A01:HcBase.esm","position":"(0, 0, 0)","owner":"HcOther.esp"}],"jointFlips":[]}""", "json");
        if (variant == "full")
        {
            // a ticked check that was rejected, and one that was not ticked (the plan lists every check)
            foreach (var (key, exec, acc) in new[] { ("geometry.route-cut__candidate-01", "rejected(exit-nonzero)", false), ("environment.land-seams__candidate-01", "skipped-user", false) })
                File.WriteAllText(Path.Combine(Dir, "receipts", key + ".json"), JsonSerializer.Serialize(new
                {
                    checkId = key.Split("__")[0], armId = "candidate-01", outputs = Array.Empty<object>(), result = new { execution = exec },
                    validation = new { accepted = acc, rejections = new[] { new { cause = "exit-nonzero", detail = "exit code 1" } } },
                }));
        }
        // names: the navmesh references sit in CellA; N8's base is a Static
        var refs = new JsonObject();
        foreach (var fk in new[] { "000B00:" + Other, "000B01:" + Sel, "000B02:" + Other, "000B03:" + Other, "000B04:" + Other, "000B06:" + Other, "000B07:" + Other, "000B08:" + Other, "000B09:" + Other, "000C01:" + Other })
            refs[fk] = new JsonObject { ["base"] = fk.EndsWith("B08:" + Other) ? "000E01:" + Base : null, ["carriedBy"] = new JsonArray(fk.Split(':')[1]), ["cells"] = new JsonObject { [fk.Split(':')[1]] = CellA } };
        if (unclickable) refs = new JsonObject();               // the names read reached none of these references
        if (variant == "persistent")
        {
            // the first overlap row's reference is filed in its worldspace's persistent cell and its partner in CellA; navmesh
            // N1's reference is persistent with no partner cell (the shape that made the workbench exit, 2026-11-16)
            foreach (var i in Enumerable.Range(0, 7))
                refs[$"0008{i:X2}:{Sel}"] = new JsonObject { ["carriedBy"] = new JsonArray(Sel), ["cells"] = new JsonObject { [Sel] = "000D74:HcBase.esm!persistent" } };
            refs["000900:" + Base] = new JsonObject { ["carriedBy"] = new JsonArray(Base), ["cells"] = new JsonObject { [Base] = CellA } };
            refs["000B01:" + Sel] = new JsonObject { ["carriedBy"] = new JsonArray(Sel), ["cells"] = new JsonObject { [Sel] = "000D74:HcBase.esm!persistent" } };
        }
        Directory.CreateDirectory(Path.Combine(Dir, "enrichment", "names"));
        File.WriteAllText(Path.Combine(Dir, "enrichment", "names", "names.json"), new JsonObject
        {
            ["refs"] = refs, ["bases"] = new JsonObject { ["000E01:" + Base] = new JsonObject { ["type"] = "Static", ["editorId"] = "HcStatic" } },
        }.ToJsonString());
        File.WriteAllText(Verify, new JsonObject
        {
            ["bundle"] = new JsonObject { ["structurallyValid"] = true, ["complete"] = true, ["defects"] = new JsonArray(), ["mismatched"] = new JsonArray(), ["missing"] = new JsonArray() },
            ["toolIdentity"] = new JsonObject { ["guarantee"] = "verified" }, ["receiptOutputs"] = _outputs,
        }.ToJsonString());
        File.WriteAllText(Path.Combine(Root, "severity.json"), """{ "unread": 25, "default": 25, "weights": { "*": { "Static": 50 } } }""");
        // a stand-in for runcontrol's verify-bundle that hands back this fixture's verdict (OpenBundle's own verify step):
        // a Python script, started by a .cmd beside it because the built-in engine starts a program
        File.WriteAllText(Path.Combine(Root, "fake_verify.py"),
            "import shutil, sys\nshutil.copy(sys.argv[0].replace('fake_verify.py', 'verify.json'), sys.argv[sys.argv.index('--out') + 1])\nprint('verify: fixture verdict')\n");
        File.WriteAllText(Path.Combine(Root, "fake_runcontrol.cmd"), "@echo off\r\npython \"%~dp0fake_verify.py\" %*\r\n");
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
}

/// <summary>H3: routing, order, the projection, a click and the open of a Findings-only
/// bundle, and the Conflicts tab marking every created row new.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class FindingsTests
{
    [Fact]
    public void Motion_diagnostics_preserve_comparison_counts_and_measured_rows()
    {
        using var fixture = new FindingsBundle(variant: "motion");
        var bundle = BundleConflicts.Read(fixture.Dir, "candidate-01", fixture.Verify, "verify: fixture verdict");
        var overlap = bundle.Checks.Single(c => c.CheckId == "geometry.object-overlap");
        Assert.Equal(7, overlap.Rows);
        Assert.Equal(0, overlap.Before);
        Assert.Equal(7, bundle.Rows.Count(r => r.CheckId == overlap.CheckId));
        string status = CheckStatusWords.Rows(overlap);
        Assert.DoesNotContain("Inspect 04816B", status);
        Assert.DoesNotContain("may reach", status);
        Assert.Contains("not assessed", status);
        Assert.Contains("Without the selected mods", status);
        Assert.Contains("8 reused, 0 missed", status);
        Assert.Contains("With the selected mods", status);
        Assert.Contains("5 of 6 doors", status);
        Assert.Contains("3 reused, 2 missed, 2 saved", CheckStatusWords.Rows(overlap));
    }

    [Fact]
    public void Only_an_added_cross_mod_crossing_is_shown_once()
    {
        ConfigPlugin P(string name, string folder) => new(name, "", "hash", 10, folder, false, false, []);
        var old = new ConfigurationIdentity(1, "old", "", [P("B.esp", "B")], [], [], "pop", "baseline", [], new Dictionary<string, string>());
        var now = old with { Plugins = [P("A.esp", "A"), P("B.esp", "B"), P("Frame.esp", "A")] };
        var pair = new DoorCrossing("000800:A.esp", "000801:B.esp", "cell", "A.esp", "B.esp", "Open", 0, .5f);
        ConflictFile FileOf(ConfigurationIdentity cfg, params DoorCrossing[] hits) =>
            new("overlapprobe", "", "", [], Configuration: cfg, DoorReach: new("p", 1, 1, 1, [], hits, 3),
                MotionCache: new(false, 0, 0, 0, 0));
        string Read(ConflictFile file, ConflictFile? baseline, string selected = "A.esp") =>
            string.Join(" ", DoorMovement.Lines(file, baseline, new ScanScope([selected], _ => [],
                p => now.Plugins.FirstOrDefault(x => x.Name == p)?.Provider), true, "With the selected mods"));
        var current = FileOf(now, pair, pair, pair with { Other = "000802:Frame.esp", OtherPlugin = "Frame.esp" });
        var text = Read(current, FileOf(old));
        Assert.Equal(2, text.Split("Inspect ").Length);
        Assert.Contains("000801:B.esp", text);
        Assert.Contains("Motion cache off", text);
        Assert.DoesNotContain("Frame.esp", text);
        Assert.DoesNotContain("Inspect", Read(current, FileOf(old, pair)));
        Assert.DoesNotContain("Inspect", Read(current, FileOf(now)));
        Assert.DoesNotContain("Inspect", Read(current, FileOf(old), "C.esp"));
        Assert.Contains("not assessed", Read(current, null));
        Assert.Contains("No new crossing", Read(FileOf(now), FileOf(old)));
        Assert.Contains("not assessed", Read(current, FileOf(old with { State = "other" })));
        Assert.Contains("not assessed", Read(current, FileOf(old with { Population = "other" })));
        Assert.Contains("not assessed", Read(current, FileOf(old) with { DoorReach = null }));
        // Older files have nearby boxes but no list of sampled crossings. They cannot be
        // treated as a measured, empty baseline even when the candidate has a real hit.
        var legacy = FileOf(old) with { DoorReach = new("p", 1, 1, 1, [new(pair.Door, pair.Other, pair.Cell)]) };
        var unassessed = Read(current, legacy);
        Assert.Contains("New door crossings not assessed", unassessed);
        Assert.DoesNotContain("Inspect", unassessed);
        Assert.DoesNotContain("No new crossing", unassessed);
        var empty = FileOf(now) with { DoorReach = new("p", 3, 3, 2, [], [], 0) };
        Assert.Contains("No eligible", Read(empty, FileOf(old)));
        Assert.DoesNotContain("No new crossing", Read(empty, FileOf(old)));
        var refused = FileOf(now) with { DoorReach = new("p", 3, 2, 2, [], [], 1, 1) };
        Assert.Contains("not assessed", Read(refused, FileOf(old)));
        Assert.DoesNotContain("No new crossing", Read(refused, FileOf(old)));
    }

    [Theory]
    [InlineData("A", "04816B:Skyrim.esm")]
    [InlineData("", "000800:A.esp")]
    [InlineData("overwrite", "000800:A.esp")]
    [InlineData("B", "000800:A.esp")]
    public void Unattributed_crossings_are_counted_once_even_alongside_an_inspection(string folder, string door)
    {
        ConfigPlugin P(string name, string provider) => new(name, "", "hash", 10, provider, false, false, []);
        var old = new ConfigurationIdentity(1, "old", "", [P("B.esp", "B"), P("Skyrim.esm", "Data")],
            [], [], "pop", "baseline", [], new Dictionary<string, string>());
        var now = old with { Plugins = [.. old.Plugins, P("A.esp", folder), P("C.esp", "C")] };
        using var plan = JsonDocument.Parse("""{"targets":[{"name":"A.esp"},{"name":"C.esp"}]}""");
        var scope = BundleConflicts.ScopeOf(plan.RootElement, ["A.esp", "C.esp"], now);
        var hit = new DoorCrossing(door, "000801:B.esp", "cell", "A.esp", "B.esp", "Open", 0, .5f);
        var duplicate = hit with { Door = door.ToUpperInvariant(), Animation = "Close" };
        var other = hit with { Other = "000802:B.esp" };
        var lead = hit with { Door = "000803:C.esp", DoorPlugin = "C.esp" };
        var unchanged = hit with { Door = "04816C:Skyrim.esm" };
        ConflictFile FileOf(ConfigurationIdentity cfg, params DoorCrossing[] hits) =>
            new("overlapprobe", "", "", [], Configuration: cfg, DoorReach: new("p", 3, 3, 3, [], hits, 5, 1));
        List<string> Read(params DoorCrossing[] hits) => DoorMovement.Lines(FileOf(now, hits),
            FileOf(old, unchanged), scope, true, "With the selected mods");

        var single = Read(hit, duplicate, unchanged);
        Assert.Contains(single, s => s.StartsWith("1 door crossing seen.") && s.Contains("could not confirm"));
        Assert.DoesNotContain(single, s => s.Contains("Inspect") || s.Contains("No new crossing"));
        var mixed = Read(unchanged, hit, lead, other, duplicate, lead);
        Assert.Contains(mixed, s => s.StartsWith("2 other door crossings seen.") && s.Contains("could not confirm"));
        Assert.Single(mixed, s => s.StartsWith("Inspect 000803:C.esp"));
        Assert.DoesNotContain(mixed, s => s.Contains("No new crossing"));
        Assert.Contains(mixed, s => s.Contains("incomplete poses"));
        Assert.DoesNotContain(Read(unchanged), s => s.Contains("could not confirm") || s.Contains("Inspect"));
    }

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    static Dispatcher UiThread()
    {
        Dispatcher? d = null; using var ready = new ManualResetEventSlim();
        var t = new Thread(() => { d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
        return d!;
    }

    /// <summary>A surface over an opened bundle and no scene, as the window has before a cell is built. Its public
    /// <c>Open</c> and <c>Severity</c> are the bundle and the table the state tools read the Findings from.</summary>
    sealed class BundleSurface : IWorkbenchSurface
    {
        public BundleSurface(BundleConflicts b, SeverityTable sev) { Open = b; Severity = sev; Listed = ConflictRanking.Rank(b.Rows, sev); }
        public BundleConflicts? Open { get; }
        public SeverityTable? Severity { get; }
        public object? Bundle => new { planId = Open!.PlanId, arm = Open.Arm };
        public IReadOnlyList<RankedRow> Listed { get; }
        public int Total => Listed.Count;
        public RankedRow? OpenRow => null;
        public string Banner => "fixture";
        public string? Loading => null;
        public IWorkbenchScene? Scene => null;
        public string OpenConflict(RankedRow row) => "opened " + row.Rank;
    }

    /// <summary>The fixture opened as the window opens a bundle (BundleConflicts.Read on its verdict), served on the wire.</summary>
    static async Task<(JsonElement State, Func<Dictionary<string, object?>, Task<(bool, string)>> Act, IAsyncDisposable Stop)> Serve(FindingsBundle f, Dictionary<string, object?> args)
    {
        var sev = SeverityTable.Load(Path.Combine(f.Root, "severity.json"));
        var b = BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
        var ui = UiThread();
        var server = await StateServer.StartAsync(FreePort(), new StateHub(ui, new BundleSurface(b, sev)) { Wait = TimeSpan.FromSeconds(5) });
        var c = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(server.Url + "/"), TransportMode = HttpTransportMode.StreamableHttp }));
        async Task<(bool, string)> Call(string tool, Dictionary<string, object?> a)
        {
            var r = await c.CallToolAsync(tool, a);
            return (r.IsError == true, string.Join("\n", r.Content.OfType<TextContentBlock>().Select(x => x.Text)));
        }
        var (err, text) = await Call("workbench_state", args);
        Assert.False(err, "workbench_state refused: " + text);
        using var d = JsonDocument.Parse(text);
        return (d.RootElement.Clone(), a => Call("workbench_act", a), new Stopper(async () => { await c.DisposeAsync(); await server.DisposeAsync(); ui.InvokeShutdown(); }));
    }

    sealed class Stopper(Func<Task> f) : IAsyncDisposable { public async ValueTask DisposeAsync() => await f(); }

    static JsonElement P(JsonElement e, params string[] path)
    {
        foreach (var n in path)
        {
            JsonElement v = default;
            Assert.True(e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out v), $"no '{n}' in {e.GetRawText()[..Math.Min(300, e.GetRawText().Length)]}");
            e = v;
        }
        return e;
    }

    static List<JsonElement> FindingRows(JsonElement s) => P(s, "findings", "rows").EnumerateArray().ToList();
    static int RankOf(List<JsonElement> rows, string refKey) => P(rows.Single(r => r.TryGetProperty("ref", out var x) && x.GetString() == refKey), "rank").GetInt32();

    [Fact]
    public void P1_a_row_in_a_persistent_cell_opens_in_its_partners_cell_or_says_it_cannot_and_no_worklist_cell_is_persistent()
    {
        using var f = new FindingsBundle(variant: "persistent");
        var b = BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
        var overlap = b.Rows.Where(r => r.CheckId == "geometry.object-overlap").ToList();
        Assert.NotEmpty(overlap);
        Assert.All(overlap, r => Assert.Equal(FindingsBundle.CellA, r.Cell));
        var n1 = b.Findings.Single(x => x.RefKey == "000B01:" + FindingsBundle.Sel);
        Assert.Null(n1.Cell);
        Assert.False(n1.Clickable);
        Assert.Contains("persistent cell", n1.WhyNot);
        var cells = SessionCells.From(b.Rows.Select(r => r.Cell), b.Findings.Where(x => x.Clickable).Select(x => x.Cell));
        Assert.DoesNotContain(cells, c => c.EndsWith("!persistent", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void P2_a_manual_runs_bundle_leaves_out_the_rows_the_profile_without_the_selection_has_too_and_counts_them()
    {
        // Piranha: conflicts A and B have among themselves, the selection not involved, are not the selection's. The
        // fixture's navmesh N0, N4, N6, N7, N8, N9 and its water row are on both arms; N1, N2, N3 are new on the review arm
        using var f = new FindingsBundle();
        var b = BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
        Assert.True(b.Manual, "a plan whose review arm is the opened arm is a manual run's bundle");
        var nav = b.Findings.Where(x => x.CheckId == "geometry.navmesh-ownership").Select(x => x.RefKey!.Split(':')[0]).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "000B01", "000B02", "000B03" }, nav);
        Assert.DoesNotContain(b.Findings, x => x.CheckId == "environment.water-boundaries");
        Assert.DoesNotContain(b.Findings, x => x.NewOnArm == false);
        var navStatus = b.Checks.Single(c => c.CheckId == "geometry.navmesh-ownership");
        Assert.Equal(3, navStatus.Rows); Assert.Equal(6, navStatus.Before);
        Assert.Equal("3 new with the selected mods; 6 already there without them (not listed)", CheckStatusWords.Rows(navStatus));   // CORRECTED (item 27): shorter
        var water = b.Checks.Single(c => c.CheckId == "environment.water-boundaries");
        Assert.Equal(0, water.Rows); Assert.Equal(1, water.Before);
        // rows the arms were not compared on (no baseline output) stay listed: nothing says they were there before
        Assert.Equal(2, b.Findings.Count(x => x.CheckId == "state.switch-census"));
    }

    [Fact]
    public async Task H3a_Findings_take_every_check_but_the_three_placed_ones_and_Conflicts_take_only_those()
    {
        using var f = new FindingsBundle(manual: false);
        var (s, _, stop) = await Serve(f, new() { ["project"] = new[] { "conflicts", "findings" }, ["limit"] = 100 });
        await using var _s = stop;
        Assert.All(P(s, "conflicts", "rows").EnumerateArray(), r => Assert.Equal("OVERLAP", P(r, "kind").GetString()));
        var checks = FindingRows(s).Select(r => P(r, "checkId").GetString()).ToHashSet();
        Assert.Equal(new[] { "environment.water-boundaries", "geometry.navmesh-ownership", "state.switch-census" }, checks.OrderBy(x => x));
        Assert.Equal(9 + 1 + 2, FindingRows(s).Count);
    }

    [Fact]
    public async Task H3b_Findings_are_ranked_by_the_six_keys_one_pair_per_key()
    {
        using var f = new FindingsBundle(manual: false);
        var (s, _, stop) = await Serve(f, new() { ["project"] = new[] { "findings" }, ["limit"] = 100 });
        await using var _s = stop;
        var rows = FindingRows(s);
        string O(string id) => id + ":" + FindingsBundle.Other;
        Assert.True(RankOf(rows, "000B01:" + FindingsBundle.Sel) < RankOf(rows, O("000B02")), "key 1: a row naming a target ranks first");
        Assert.True(RankOf(rows, O("000B03")) < RankOf(rows, O("000B00")), "key 2: a row new on the review arm ranks before one that is not, whose identity sorts first");
        Assert.True(RankOf(rows, O("000C01")) < RankOf(rows, O("000B04")), "key 3: record-fact before calibrated-inference");
        Assert.True(RankOf(rows, O("000B06")) < RankOf(rows, O("000B07")), "key 4: holds before unmeasured");
        Assert.True(RankOf(rows, O("000B08")) < RankOf(rows, O("000B09")), "key 5: the heavier base type first");
        Assert.True(RankOf(rows, O("000D01")) < RankOf(rows, O("000D02")), "key 6: identity breaks the tie");
    }

    [Fact]
    public async Task H3c_the_findings_projection_pages_and_filters_by_check()
    {
        using var f = new FindingsBundle(manual: false);
        var (s, _, stop) = await Serve(f, new() { ["project"] = new[] { "findings" }, ["limit"] = 2, ["offset"] = 1, ["check"] = "geometry.navmesh-ownership" });
        await using var _s = stop;
        Assert.Equal(9, P(s, "findings", "matched").GetInt32());
        Assert.Equal(12, P(s, "findings", "total").GetInt32());
        var rows = FindingRows(s);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("geometry.navmesh-ownership", P(r, "checkId").GetString()));
    }

    [Fact]
    public async Task H3d_a_Findings_row_is_clickable_at_its_reference_and_cell_and_a_row_that_is_not_says_why_when_selected()
    {
        using var f = new FindingsBundle();
        var (s, act, stop) = await Serve(f, new() { ["project"] = new[] { "findings" }, ["limit"] = 100 });
        await using var _s = stop;
        var rows = FindingRows(s);
        var nav = rows.Single(r => P(r, "ref").GetString() == "000B01:" + FindingsBundle.Sel);
        Assert.True(P(nav, "clickable").GetBoolean());
        Assert.Equal(FindingsBundle.CellA, P(nav, "cell").GetString());
        var (err, text) = await act(new() { ["verb"] = "select", ["finding"] = 999 });
        Assert.True(err && text.Contains("999"), "selecting a finding that is not listed was not refused naming it: " + text);
    }

    [Fact]
    public void H3e_every_row_the_review_arm_created_is_marked_new_not_only_the_differentials_examples()
    {
        using var f = new FindingsBundle();
        var b = BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
        var overlap = b.Rows.Where(r => r.CheckId == "geometry.object-overlap").ToList();
        Assert.Equal(7, overlap.Count);
        Assert.True(overlap.All(r => r.NewOnArm == true), $"{overlap.Count(r => r.NewOnArm == true)} of 7 created rows are marked new");
    }

    /// <summary>R62: a start with --bundle opens no saved profile, and it used not to read the saved choices either, while the
    /// first change saved afterwards wrote every choice from memory: the saved colours, controls and layers were replaced by
    /// the defaults. Through the start Main makes for --bundle (Program.StartOnBundle) and the save the view makes when the
    /// weather changes (RememberWeather): the choices are this session's after the start, and still in the file after the
    /// save.</summary>
    [Fact]
    public void R62_a_start_on_a_bundle_restores_the_saved_choices_and_a_later_save_keeps_them()
    {
        static void Defaults() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }
        using var f = new FindingsBundle();
        var file = Path.Combine(f.Root, LauncherSettings.FileName);
        var was = Shell.Launcher.SettingsPath;
        try
        {
            // what an earlier session saved: a colour, a control and a layer of the modder's own
            Defaults();
            ViewLayers.Choose(Layer.Markers, true);
            Palette.Set(Palette.Role.Navmesh, "#123456");
            ViewGestures.Set(ViewGestures.Act.Undo, "Ctrl+U");
            new Launcher { SettingsPath = file }.RememberView();
            Defaults();                                                    // as after a restart
            Assert.NotEqual("#123456", Palette.Hex(Palette.Role.Navmesh));

            Shell.Launcher.SettingsPath = file;
            var (_, failed) = OpenOnSta(f, "StartOnBundle");
            Assert.Null(failed);
            Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
            Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
            Assert.True(ViewLayers.IsOn(Layer.Markers));

            ShellCollection.Ui.Value.Invoke(() => Shell.Launcher.RememberWeather());   // one change saved, as the Clouds toggle does
            Assert.Null(Shell.Launcher.SettingsNote);
            var kept = LauncherSettings.Load(file).Settings!;
            Defaults();
            Assert.Null(Palette.FromSettings(kept.Colours));
            Assert.Null(ViewGestures.FromSettings(kept.Controls));
            Assert.Null(ViewChoices.FromSettings(kept.View));
            Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
            Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
            Assert.True(ViewLayers.IsOn(Layer.Markers));
        }
        finally { Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); Defaults(); }
    }

    /// <summary>Opens a bundle as the window does (OpenBundle, on an STA thread) and returns its answer or the failure.</summary>
    static (string[]? Args, Exception? Failed) OpenOnSta(FindingsBundle f, string start = "OpenBundle")
    {
        var open = typeof(PatchWriter).Assembly.GetType("Workbench.Program")!.GetMethod(start, BindingFlags.Static | BindingFlags.NonPublic)!;
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(f.Root, "fake_runcontrol.cmd"));
        Environment.SetEnvironmentVariable("WB_SEVERITY", Path.Combine(f.Root, "severity.json"));
        Environment.SetEnvironmentVariable("WB_OUT", Path.Combine(f.Root, "work"));
        string[]? args = null; Exception? failed = null;
        try
        {
            ShellCollection.Ui.Value.Invoke(() =>
            {
                try { args = (string[]?)open.Invoke(null, new object[] { new[] { "--bundle", f.Dir, "--arm", "candidate-01" } }); }
                catch (TargetInvocationException ex) { failed = ex.InnerException ?? ex; }
            });
        }
        finally { foreach (var v in new[] { "WB_RUNCONTROL", "WB_SEVERITY", "WB_OUT" }) Environment.SetEnvironmentVariable(v, null); }
        return (args, failed);
    }

    /// <summary>H3g's intermittent: a window type's static controls belong to the thread that ran its type initializer, which
    /// was whichever test thread touched any of its statics first, so a test on the shell-tests thread could find them owned by
    /// another. Here another thread touches each such type first; every static control must still be the shell-tests thread's.</summary>
    [Fact]
    public void H3g0_the_window_controls_belong_to_the_shell_tests_thread_whichever_thread_touches_them_first()
    {
        var types = ShellCollection.WindowTypes();
        Assert.Contains(types, t => t.FullName == "Workbench.Shell");
        var first = new Thread(() => { foreach (var t in types) System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle); });
        first.SetApartmentState(ApartmentState.STA); first.Start(); first.Join();
        var foreign = types.SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => typeof(DispatcherObject).IsAssignableFrom(f.FieldType))
                .Select(f => (Name: $"{t.Name}.{f.Name}", Value: f.GetValue(null) as DispatcherObject)))
            .Where(x => x.Value is { Dispatcher: { } d } && d != ShellCollection.Ui.Value).Select(x => x.Name).ToList();
        Assert.True(foreign.Count == 0, "owned by another thread: " + string.Join(", ", foreign));
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("unclickable")]
    public void H3g_a_bundle_with_no_row_to_open_is_opened_with_no_scene_and_its_rows_listed(string variant)
    {
        using var f = new FindingsBundle(variant: variant, manual: false);
        var (args, failed) = OpenOnSta(f);
        Assert.True(failed is null, $"the {variant} bundle was not opened: {failed?.Message}");
        Assert.Null(args);                                                   // no scene to build
        var findings = (System.Collections.ICollection)typeof(PatchWriter).Assembly.GetType("Workbench.Shell")!
            .GetField("Findings", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        // opened in the default choice of what a scan reports (items 61 (a) and 49): the three navmesh rows new with the checked
        // plugin (N1, N2, N3); the six there before it and the water row are the rest of the load order's, listed in neither choice
        Assert.Equal(variant == "clean" ? 0 : 3, findings.Count);
    }

    [Fact]
    public void H3f_a_bundle_whose_only_rows_are_Findings_rows_opens_on_a_Findings_cell()
    {
        using var f = new FindingsBundle(findingsOnly: true);
        var open = typeof(PatchWriter).Assembly.GetType("Workbench.Program")!.GetMethod("OpenBundle", BindingFlags.Static | BindingFlags.NonPublic)!;
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(f.Root, "fake_runcontrol.cmd"));
        Environment.SetEnvironmentVariable("WB_SEVERITY", Path.Combine(f.Root, "severity.json"));
        Environment.SetEnvironmentVariable("WB_OUT", Path.Combine(f.Root, "work"));
        try
        {
            string[]? args = null; Exception? failed = null;
            ShellCollection.Ui.Value.Invoke(() =>                      // the window's controls need their one STA thread
            {
                try { args = (string[])open.Invoke(null, new object[] { new[] { "--bundle", f.Dir, "--arm", "candidate-01" } })!; }
                catch (TargetInvocationException ex) { failed = ex.InnerException ?? ex; }
            });
            if (failed is not null) throw new Xunit.Sdk.XunitException("the Findings-only bundle did not open: " + failed.Message);
            var wl = args![Array.IndexOf(args, "--worklist") + 1];
            Assert.Contains(FindingsBundle.CellA, File.ReadAllText(wl));
        }
        finally
        {
            foreach (var v in new[] { "WB_RUNCONTROL", "WB_SEVERITY", "WB_OUT" }) Environment.SetEnvironmentVariable(v, null);
        }
    }

    [Fact]
    public async Task H3h_each_ticked_check_says_whether_it_ran_or_why_not_and_an_unticked_one_is_left_out()
    {
        using var f = new FindingsBundle();
        var (s, _, stop) = await Serve(f, new() { ["project"] = new[] { "findings" }, ["limit"] = 1 });
        await using var _s = stop;
        var checks = P(s, "findings", "checks").EnumerateArray().ToList();
        string? State(string id) => checks.Where(c => P(c, "checkId").GetString() == id).Select(c => P(c, "state").GetString()).SingleOrDefault();
        Assert.Equal("ran", State("geometry.navmesh-ownership"));
        Assert.Equal("rejected", State("geometry.route-cut"));
        Assert.Contains("exit-nonzero", P(checks.Single(c => P(c, "checkId").GetString() == "geometry.route-cut"), "why").GetString());
        Assert.Null(State("environment.land-seams"));
    }
}
