using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using HousecarlCore;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

static class OcclDirectedSearchSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        var world = FormKey.Factory("000800:Search.esp"); var cell = FormKey.Factory("000801:Search.esp");
        byte[] Request(string state = "load-time") => JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "occlprobe/directed-request/1", state,
            worlds = new[] { new { worldspace = world.ToString(), cells = new[] { cell.ToString() }, childWorldspaces = Array.Empty<string>() } }
        });
        var request = OcclDirectedRequest.Read(Request());
        check("DS1 directed scope keeps explicit cells and child policy", request.Worlds.Single() is { } w
            && w.Worldspace == world && w.Cells.SequenceEqual(new[] { cell }) && w.ChildWorldspaces.Count == 0, "no inferred child inheritance");
        bool Refuses(Action a) { try { a(); return false; } catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException) { return true; } }
        check("DS2 unsupported state refuses instead of silently using load-time", Refuses(() => OcclDirectedRequest.Read(Request("save-state"))), "state is part of the contract");
        check("DS3 repeated request fields refuse", Refuses(() => OcclDirectedRequest.Read(Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(Request()).Replace("\"state\":", "\"state\":\"load-time\",\"state\":")))), "strict scope parsing");
        var contents = Enumerable.Range(0, 17).Select(i => new FormKey(world.ModKey, (uint)(0x900 + i))).ToArray();
        var planes = new[] { new OcclDirectedPlane(new(world.ModKey, 0x810), world, cell.ToString(), contents),
            new OcclDirectedPlane(new(world.ModKey, 0x811), world, cell.ToString(), contents) };
        var order = OcclDirectedOrder.Enumerate(planes).ToArray();
        check("DS4 a dense plane yields after a finite slice without losing or repeating pairs", order.Length == 34
            && order[8].Plane == planes[1] && order.Select(i => i.Id).Distinct().Count() == 34
            && order.Select(i => i.Ordinal).SequenceEqual(Enumerable.Range(0, 34).Select(i => (long)i)), "stable resumable work order");
        var region = OcclDirectedSearch.Region(new HashSet<(int, int)> { (-1, 0) });
        check("DS5 lazy bounds retain giant off-origin and high-storey content", OcclusionPairIndex.MayOverlap(new(contents[0], world,
            new(100000, 100000, 0), new[] { new SphereBound(new(0, 0, 100000), 30) }), region), "unread ground does not prune Z");
        check("DS6 unknown bounds remain potential pairs while complete far bounds exclude", OcclusionPairIndex.MayOverlap(new(contents[0], world,
            new(100000, 100000, 0), null), region) && !OcclusionPairIndex.MayOverlap(new(contents[0], world,
            new(100000, 100000, 0), new[] { new SphereBound(new(100000, 100000, 0), 30) }), region), "same conservative bound owner as indexed search");
        string dir = Path.Combine(Path.GetTempPath(), "occl-directed-search-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        string? priorCache = WorldReadSwitch.CacheOption;
        try
        {
            var binding = new OcclDirectedBinding("schema", "configuration", "request", "rule", "build", "camera", "state", "renderer");
            string journal = Path.Combine(dir, "prefix.jsonl");
            var pair = new OcclDirectedPairResult(0, order[0].Id, order[0].Plane.Key.ToString(), order[0].Content.ToString(),
                "unassessed", "fixture", Array.Empty<OcclDirectedViewResult>());
            using (var writer = new OcclDirectedCheckpoint(journal, binding)) writer.Pair(pair);
            using (var stream = new FileStream(journal, FileMode.Append)) stream.Write(new byte[] { (byte)'{', 0xE2, 0x82 });
            var restored = OcclDirectedCheckpoint.Read(journal, binding).Pairs.Single();
            check("DS7 a torn UTF-8 tail cannot create or erase completed pairs", restored.Id == pair.Id && restored.Ordinal == 0 && restored.Views.Count == 0,
                "only newline-committed events are reusable");
            foreach (var mismatch in new[] { binding with { Configuration = "changed" }, binding with { Request = "changed" },
                binding with { Rule = "changed" }, binding with { Build = "changed" }, binding with { CameraPolicy = "changed" },
                binding with { State = "changed" }, binding with { Renderer = "changed" } })
                check("DS8 changed dependency identity refuses continuation", Refuses(() => OcclDirectedCheckpoint.Read(journal, mismatch)), mismatch.ToString());
            string invalid = Path.Combine(dir, "invalid.jsonl");
            using (var writer = new OcclDirectedCheckpoint(invalid, binding)) { writer.Pair(pair); writer.Invalidate("changed inputs"); }
            check("DS9 a previously invalidated checkpoint cannot be resumed", Refuses(() => OcclDirectedCheckpoint.Read(invalid, binding)), "no reuse of mixed snapshots");
            string duplicate = Path.Combine(dir, "duplicate.jsonl");
            using (var writer = new OcclDirectedCheckpoint(duplicate, binding)) { writer.Pair(pair); writer.Pair(pair); }
            check("DS10 repeated or non-prefix pair completions refuse", Refuses(() => OcclDirectedCheckpoint.Read(duplicate, binding)), "complete accounting");
            Live(dir, check);
        }
        finally { WorldReadSwitch.CacheOption = priorCache; Directory.Delete(dir, recursive: true); }
    }

    static void Live(string dir, Action<string, bool, string> check)
    {
        const SkyrimRelease release = SkyrimRelease.SkyrimSE;
        var master = new SkyrimMod(new ModKey("Skyrim", ModType.Master), release);
        master.Statics.Add(new Static(OcclusionVersion.PlaneMarker, release));
        string masterPath = Path.Combine(dir, "Skyrim.esm");
        master.BeginWrite.ToPath(masterPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
        var mod = new SkyrimMod(new ModKey("Search", ModType.Plugin), release);
        FormKey K(uint key) => new(mod.ModKey, key);
        var ground = new Cell(K(0x801), release) { Grid = new CellGrid { Point = new(0, 0) } };
        var placedPlane = new PlacedObject(K(0x810), release) { Placement = new Placement { Position = new(1000, 1000, 500) },
            Primitive = new PlacedPrimitive { Type = PlacedPrimitive.TypeEnum.Box, Bounds = new(2000, 2, 1000) } };
        placedPlane.Base.SetTo(OcclusionVersion.PlaneMarker); ground.Temporary.Add(placedPlane);
        foreach (uint number in new uint[] { 0x900, 0x901 })
        {
            var baseKey = K(number + 0x100);
            mod.Statics.Add(new Static(baseKey, release) { Model = new Model { File = $"meshes\\search\\{number}.nif" } });
            var content = new PlacedObject(K(number), release) { Placement = new Placement { Position = new(1000, 2000, 0) } };
            content.Base.SetTo(baseKey); ground.Temporary.Add(content);
        }
        mod.Worldspaces.Add(MovedRefFixture.World(K(0x800), null, ground));
        string path = Path.Combine(dir, "Search.esp"); mod.BeginWrite.ToPath(path).WithLoadOrder(new ISkyrimModGetter[] { master }).Write();
        var paths = new[] { masterPath, path };
        var cfg = new ResolvedConfiguration(paths, Array.Empty<string>(), new(Array.Empty<ActiveArchive>(), Array.Empty<string>()), "fixture",
            paths.Select(p => new ConfigPlugin(Path.GetFileName(p), p, ConfigurationIdentity.Sha256File(p), new FileInfo(p).Length,
                "Data", p == masterPath, false, p == masterPath ? Array.Empty<string>() : new[] { "Skyrim.esm" })).ToArray(),
            new[] { new ConfigProvider("Data", "data") }, Array.Empty<ConfigOverlay>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), false, null, 0);
        string request = Path.Combine(dir, "request.json"); File.WriteAllBytes(request, JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = "occlprobe/directed-request/1", state = "load-time",
            worlds = new[] { new { worldspace = K(0x800).ToString(), cells = new[] { K(0x801).ToString() }, childWorldspaces = Array.Empty<string>() } }
        }));
        var rule = Encoding.UTF8.GetBytes("""
            {"identity":"directed-test","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic"]}
            """);
        WorldReadSwitch.CacheOption = Path.Combine(dir, "cache");
        string modsDir = Path.Combine(dir, "mods");
        using var assets = AssetResolver.Build("", "", dir, Array.Empty<string>(), Array.Empty<ActiveArchive>());
        string output = Path.Combine(dir, "fresh.json");
        int result = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, output, Array.Empty<string>(), 120, null, Stopwatch.StartNew());
        using var fresh = JsonDocument.Parse(File.ReadAllBytes(output));
        var coverage = fresh.RootElement.GetProperty("coverage");
        check("DS11 production directed orchestration completes the declared pair inventory", result == 0 && coverage.GetProperty("potentialPairs").GetInt64() == 2
            && coverage.GetProperty("completedPairs").GetInt32() == 2 && coverage.GetProperty("notAttempted").GetInt64() == 0,
            "real plugin sections, missing models are retained");
        check("DS12 missing live geometry cannot become a finding or a sampled negative", coverage.GetProperty("counts").GetProperty("unassessed").GetInt32() == 2
            && coverage.GetProperty("visibleWitnesses").GetInt32() == 0 && fresh.RootElement.GetProperty("costs").GetProperty("contextsBuilt").GetInt32() == 0,
            "no unnecessary floor fields for unread target bounds");
        var lines = File.ReadAllLines(output + ".work.jsonl");
        string interrupted = Path.Combine(dir, "interrupted.jsonl");
        // Leave the final pair uncommitted; preceding model receipt remains a dependency.
        File.WriteAllText(interrupted, string.Join('\n', lines[..^1]) + "\n" + lines[^1][..10]);
        string resumedPath = Path.Combine(dir, "resumed.json");
        result = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, resumedPath, Array.Empty<string>(), 120, interrupted, Stopwatch.StartNew());
        using var resumed = JsonDocument.Parse(File.ReadAllBytes(resumedPath));
        check("DS13 interrupted pair resumes once with identical completed facts", result == 0
            && resumed.RootElement.GetProperty("pairs").GetRawText() == fresh.RootElement.GetProperty("pairs").GetRawText()
            && resumed.RootElement.GetProperty("costs").GetProperty("freshPairs").GetInt32() == 1
            && resumed.RootElement.GetProperty("costs").GetProperty("resumedPairs").GetInt32() == 1, "stable pair identity and prefix");
        string exhausted = Path.Combine(dir, "exhausted.json");
        result = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, exhausted, Array.Empty<string>(), double.Epsilon, null, Stopwatch.StartNew());
        using var timed = JsonDocument.Parse(File.ReadAllBytes(exhausted));
        check("DS14 expired allowance produces explicit partial scope and a non-success exit", result == 3
            && !timed.RootElement.GetProperty("coverage").GetProperty("recordInventoryKnown").GetBoolean()
            && timed.RootElement.GetProperty("coverage").GetProperty("potentialPairs").ValueKind == JsonValueKind.Null,
            "unknown inventory is not an empty complete result");
        string selected = Path.Combine(dir, "selected.json");
        result = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, selected, new[] { "Skyrim.esm" }, 120, null, Stopwatch.StartNew());
        using var targeted = JsonDocument.Parse(File.ReadAllBytes(selected));
        check("DS15 target exclusion avoids model and floor work", result == 0
            && targeted.RootElement.GetProperty("coverage").GetProperty("counts").GetProperty("excluded-target").GetInt32() == 2
            && targeted.RootElement.GetProperty("models").GetArrayLength() == 0, "actual chain owners precede expensive reads");
        Directory.CreateDirectory(Path.Combine(dir, "meshes", "search")); File.WriteAllBytes(Path.Combine(dir, "meshes", "search", "2304.nif"), new byte[] { 1 });
        bool changed = false;
        try { OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, Path.Combine(dir, "stale.json"), Array.Empty<string>(), 120, interrupted, Stopwatch.StartNew()); }
        catch (IOException) { changed = true; }
        check("DS16 resumed work revalidates previously missing winning assets", changed && !File.Exists(Path.Combine(dir, "stale.json")), "changed input refuses publication");
    }
}
