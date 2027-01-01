using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

static class OcclDirectedSearchSelfTest
{
    internal static void Run(Action<string, bool, string> check, bool renderDriver = false)
    {
        var child = new ChildResult("render-fixture", 0, 1, null, 1);
        check("DR8 failed renderer is not a spent allowance", OcclDirectedRenderer.ChildFailure(child with { ExitCode = 17 }, false)
            is { } failure && failure.Contains("exit 17") && !failure.Contains("allowance"), "preserve child failure even without a report directory");
        check("DR9 successful renderer missing reports is an explicit failure", OcclDirectedRenderer.ChildFailure(child, false) is not null
            && OcclDirectedRenderer.ChildFailure(child, true) is null, "exit zero alone does not supply measurements");
        check("DR10 real runner stops retain their deadline or cancellation meaning",
            OcclDirectedRenderer.ChildFailure(child with { ExitCode = null, Stopped = "deadline", TreeStopped = true }, false) is null
            && OcclDirectedRenderer.ChildFailure(child with { ExitCode = null, Stopped = "cancellation", TreeStopped = true }, false) is null
            && OcclDirectedRenderer.ChildFailure(child with { Attempt = 0, Stopped = "before-launch" }, false) is null, "no invented crash on a stopped child");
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
        var manyContents = Enumerable.Range(0, 257).Select(i => new FormKey(world.ModKey, (uint)(0x1000 + i))).ToArray();
        var manyPlanes = Enumerable.Range(0, 128).Select(i => new OcclDirectedPlane(new(world.ModKey, (uint)(0x2000 + i)),
            world, cell.ToString(), manyContents)).ToArray();
        manyPlanes[^1] = manyPlanes[^1] with { Content = manyContents.ToArray() }; // distinct list, same reference keys
        var targetKeys = manyPlanes.Where((_, i) => i % 7 == 0).Select(p => p.Key)
            .Concat(manyContents.Where((_, i) => i % 11 == 0)).ToHashSet();
        // Independent oracle: enumerate the old full product, then apply the owner answer.
        var oracle = OcclDirectedOrder.Enumerate(manyPlanes).Where(w => targetKeys.Contains(w.Plane.Key) || targetKeys.Contains(w.Content))
            .Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        int questions = 0;
        var selectedWork = OcclDirectedOrder.SelectTargets(manyPlanes, k => { questions++; return targetKeys.Contains(k); });
        var reduced = OcclDirectedOrder.Enumerate(selectedWork.Planes).ToArray();
        check("DS24 selected construction preserves every eligible pair from the exhaustive product", oracle.SetEquals(reduced.Select(w => w.Id))
            && reduced.Length == oracle.Count && selectedWork.ExcludedPairs + reduced.Length == 128L * 257,
            "no duplicate, omitted or invented selected pair");
        check("DS25 owner questions and filtered content storage scale with records, not pairs", questions == 128 + 257
            && selectedWork.OwnerQueries == questions && ReferenceEquals(selectedWork.Planes[1].Content, selectedWork.Planes[2].Content)
            && ReferenceEquals(selectedWork.Planes[0].Content, manyContents), "one closure answer per key, one filtered list per shared world population");
        check("DS26 selected work keeps deterministic dense continuation ordinals", reduced.Select(w => w.Ordinal)
            .SequenceEqual(Enumerable.Range(0, reduced.Length).Select(i => (long)i))
            && reduced.Select(w => w.Id).SequenceEqual(OcclDirectedOrder.Enumerate(selectedWork.Planes).Select(w => w.Id)), "repeated enumeration is identical");
        bool targetCancelled = false;
        try { OcclDirectedOrder.SelectTargets(manyPlanes, _ => true, new CancellationToken(true)); }
        catch (OperationCanceledException) { targetCancelled = true; }
        check("DS27 cancelled target construction publishes no reduced inventory", targetCancelled, "caller retains unknown total until construction completes");
        var boundFacts = manyContents.Select((key, i) => new OcclusionContentBounds(key, world,
            new(i * 2000, 0, 0), i % 19 == 0 ? null : new[] { new SphereBound(new(i * 2000, 0, 50000), i % 13 == 0 ? 300000 : 10) }))
            .ToDictionary(b => b.Key);
        Aabb? Envelope(OcclDirectedPlane p) => p == manyPlanes[^1] ? null : OcclDirectedSearch.Region(new HashSet<(int, int)> { (0, 0) });
        var boundOracle = OcclDirectedOrder.Enumerate(manyPlanes).Where(w => Envelope(w.Plane) is not { } box
            || OcclusionPairIndex.MayOverlap(boundFacts[w.Content], box)).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        int boundReads = 0;
        var shortlist = OcclDirectedShortlist.Select(manyPlanes, k => { boundReads++; return boundFacts[k]; }, Envelope);
        var shortWork = OcclDirectedOrder.Enumerate(shortlist.Planes).ToArray();
        check("DS32 spatial construction equals exhaustive pair bounds including unknowns and unplanned planes",
            boundOracle.SetEquals(shortWork.Select(w => w.Id)) && shortWork.Length == boundOracle.Count
            && shortlist.ExcludedPairs + shortWork.Length == 128L * 257, "exact conservative exclusion count and pair set");
        check("DS33 shared populations and station envelopes are indexed once", boundReads == 257 && shortlist.BoundReads == boundReads
            && shortlist.Indexes == 1 && shortlist.Regions == 1
            && ReferenceEquals(shortlist.Planes[0].Content, shortlist.Planes[126].Content)
            && ReferenceEquals(shortlist.Planes[^1].Content, manyPlanes[^1].Content), "no Cartesian bounds work; unplanned plane kept intact");
        check("DS34 shortlist ordinals are dense and known bounds precede retained unknowns", shortWork.Select(w => w.Ordinal)
            .SequenceEqual(Enumerable.Range(0, shortWork.Length).Select(i => (long)i))
            && shortlist.Planes[0].Content.ToHashSet().SetEquals(manyContents.Where(k => OcclusionPairIndex.MayOverlap(boundFacts[k], Envelope(manyPlanes[0])!.Value)))
            && shortlist.Planes[0].Content.Select(k => boundFacts[k].Spheres is null).SequenceEqual(
                shortlist.Planes[0].Content.Select(k => boundFacts[k].Spheres is null).Order()),
            "no unknown pair is lost");
        // Square (0, 0) has its middle at (2048, 2048). By hand: radius over distance, at least 1024.
        (FormKey Key, System.Numerics.Vector3 At, float Radius)[] sized = { (manyContents[0], new(2048, 7048, 0), 100), (manyContents[1], new(2048, 2148, 0), 50),
            (manyContents[2], new(2048, 2048, 0), 200), (manyContents[3], new(2048, 2548, 9000), 50) };
        var ordered = OcclDirectedShortlist.Select(new[] { manyPlanes[0] with { Content = sized.Select(s => s.Key).ToArray() } },
            k => { var s = sized.First(x => x.Key == k); return new(k, world, s.At, new[] { new SphereBound(s.At, s.Radius) }); }, Envelope);
        check("DS60 large and near objects come first, and equal ones keep their order", ordered.Planes[0].Content
            .SequenceEqual(new[] { manyContents[2], manyContents[1], manyContents[3], manyContents[0] }), "100 units across at 5000 is smaller than 50 close by");
        bool boundsCancelled = false;
        using (var stopIndex = new CancellationTokenSource())
        {
            try { OcclDirectedShortlist.Select(manyPlanes, k => { stopIndex.Cancel(); return boundFacts[k]; }, Envelope, stopIndex.Token); }
            catch (OperationCanceledException) { boundsCancelled = true; }
        }
        check("DS35 interrupted bound construction cannot publish a partial shortlist", boundsCancelled, "unknown count until the complete index and worklist exist");
        var partitioned = shortlist.Planes.Where(p => p.KnownBoundsCount is not null).ToArray();
        var knownPairs = partitioned.SelectMany(p => p.Content.Take(p.KnownBoundsCount!.Value).Select(k => $"{p.Key}/{k}")).ToHashSet();
        var partitionedWork = OcclDirectedOrder.Enumerate(partitioned).ToArray();
        check("DS38 readable work globally precedes unknown-only plane work", partitioned.Length > 0 && knownPairs.Count > 0
            && partitionedWork.Length > knownPairs.Count && partitionedWork.Take(knownPairs.Count).All(w => knownPairs.Contains(w.Id))
            && partitionedWork.Skip(knownPairs.Count).All(w => !knownPairs.Contains(w.Id))
            && partitionedWork.Length == partitioned.Sum(p => p.Content.Count), "bounded slices within each phase, complete unknown suffix");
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
            var inventory = new OcclDirectedInventory(planes);
            string partitionedPath = Path.Combine(dir, "partitioned.jsonl");
            using (var writer = new OcclDirectedCheckpoint(partitionedPath, binding))
            {
                writer.Inventory(new(partitioned));
                foreach (var item in partitionedWork)
                    writer.Pair(new(item.Ordinal, item.Id, item.Plane.Key.ToString(), item.Content.ToString(), "unassessed", "fixture", Array.Empty<OcclDirectedViewResult>()));
            }
            var partitionedSaved = OcclDirectedCheckpoint.Read(partitionedPath, binding);
            check("DS39 checkpoint preserves the readable and unknown scheduling partition", partitionedSaved.Pairs.Select(p => p.Id)
                .SequenceEqual(partitionedWork.Select(p => p.Id)) && partitionedSaved.Inventory!.Planes.Zip(partitioned)
                .All(p => p.First.KnownBoundsCount == p.Second.KnownBoundsCount), "same order on replay and continuation");
            string invalidPartition = Path.Combine(dir, "invalid-partition.jsonl");
            using (var writer = new OcclDirectedCheckpoint(invalidPartition, binding))
                writer.Inventory(new(new[] { planes[0] with { KnownBoundsCount = contents.Length + 1 } }));
            check("DS40 invalid bounds partitions cannot forge a completed inventory", Refuses(() => OcclDirectedCheckpoint.Read(invalidPartition, binding)),
                "known prefix must lie inside the full content list");
            using (var writer = new OcclDirectedCheckpoint(journal, binding)) { writer.Inventory(inventory); writer.Pair(pair); }
            using (var stream = new FileStream(journal, FileMode.Append)) stream.Write(new byte[] { (byte)'{', 0xE2, 0x82 });
            var restored = OcclDirectedCheckpoint.Read(journal, binding).Pairs.Single();
            check("DS7 a torn UTF-8 tail cannot create or erase completed pairs", restored.Id == pair.Id && restored.Ordinal == 0 && restored.Views.Count == 0,
                "only newline-committed events are reusable");
            foreach (var mismatch in new[] { binding with { Configuration = "changed" }, binding with { Request = "changed" },
                binding with { Rule = "changed" }, binding with { Build = "changed" }, binding with { CameraPolicy = "changed" },
                binding with { State = "changed" }, binding with { Renderer = "changed" } })
                check("DS8 changed dependency identity refuses continuation", Refuses(() => OcclDirectedCheckpoint.Read(journal, mismatch)), mismatch.ToString());
            string invalid = Path.Combine(dir, "invalid.jsonl");
            using (var writer = new OcclDirectedCheckpoint(invalid, binding)) { writer.Inventory(inventory); writer.Pair(pair); writer.Invalidate("changed inputs"); }
            check("DS9 a previously invalidated checkpoint cannot be resumed", Refuses(() => OcclDirectedCheckpoint.Read(invalid, binding)), "no reuse of mixed snapshots");
            string duplicate = Path.Combine(dir, "duplicate.jsonl");
            using (var writer = new OcclDirectedCheckpoint(duplicate, binding)) { writer.Inventory(inventory); writer.Pair(pair); writer.Pair(pair); }
            check("DS10 repeated or non-prefix pair completions refuse", Refuses(() => OcclDirectedCheckpoint.Read(duplicate, binding)), "complete accounting");
            var view = new OcclDirectedViewResult(binding.CameraPolicy + "/" + pair.Id + "/0", "Candidate", "exact eye", cell.ToString(), world.ToString(), new[] { 1f, 2, 3 },
                new[] { 4f, 5, 3 }, 65, "A", "B", false);
            var candidate = pair with { Status = "render-candidate", Refusal = null, Views = new[] { view } };
            var batch = new OcclRenderBatch();
            batch.Add(pair, 0);
            check("DB1 noncandidate pairs start no batch", batch.Take(10).Count == 0, "no renderer setup for a refused pair");
            batch.Add(candidate, 10);
            check("DB2 first candidate is measured immediately", batch.Take(10).SequenceEqual(new[] { candidate }), "no collection delay before first witness");
            for (int i = 1; i <= 7; i++) batch.Add(candidate with { Ordinal = i, Id = "batch/" + i }, 11);
            check("DB3 later candidates wait within the count and time bounds", batch.Take(12.99).Count == 0, "amortize one scene setup");
            batch.Add(candidate with { Ordinal = 8, Id = "batch/8" }, 12.99);
            check("DB4 eight candidate pairs flush in input order", batch.Take(12.99).Select(p => p.Ordinal).SequenceEqual(Enumerable.Range(1, 8).Select(i => (long)i)), "bounded batch, stable camera order");
            batch.Add(candidate, 20);
            check("DB5 sparse work flushes at the two-second boundary", batch.Take(21.99).Count == 0 && batch.Take(22).SequenceEqual(new[] { candidate }),
                "not postponed until another candidate arrives");
            batch.Add(candidate, 30);
            check("DB6 finite completion flushes its tail once", batch.Take(30, finish: true).SequenceEqual(new[] { candidate }) && batch.Take(31, finish: true).Count == 0,
                "no lost or duplicate completed candidate");
            string report = Path.Combine(dir, "view-planes.json"); File.WriteAllText(report, "{\"schema\":\"fixture\"}");
            var readReport = OcclRenderEvidence.ReadFile(report, null);
            var measurement = new OcclDirectedMeasurement(view.Id, report, readReport.Sha256);
            string measuredPath = Path.Combine(dir, "measured.jsonl");
            using (var writer = new OcclDirectedCheckpoint(measuredPath, binding)) { writer.Inventory(inventory); writer.Pair(candidate); writer.Measurement(measurement); }
            check("DS17 complete measurement receipts survive a later interrupted write", OcclDirectedCheckpoint.Read(measuredPath, binding).Measurements[view.Id] == measurement,
                "the report bytes are separate immutable evidence");
            using (var stream = new FileStream(measuredPath, FileMode.Append)) stream.Write(Encoding.UTF8.GetBytes("{\"kind\":\"view\""));
            check("DS18 a torn measurement tail cannot change completed views", OcclDirectedCheckpoint.Read(measuredPath, binding).Measurements.Count == 1, "newline commits");
            OcclPortableSelfTest.Run(dir, measuredPath, binding, candidate, measurement, check);
            string unknownView = Path.Combine(dir, "unknown-view.jsonl");
            using (var writer = new OcclDirectedCheckpoint(unknownView, binding)) { writer.Inventory(inventory); writer.Pair(pair); writer.Measurement(measurement); }
            check("DS19 a measurement needs a previously completed candidate", Refuses(() => OcclDirectedCheckpoint.Read(unknownView, binding)), "a refused/missing station cannot be promoted by a report");
            string duplicateView = Path.Combine(dir, "duplicate-view.jsonl");
            using (var writer = new OcclDirectedCheckpoint(duplicateView, binding)) { writer.Inventory(inventory); writer.Pair(candidate); writer.Measurement(measurement); writer.Measurement(measurement); }
            check("DS20 repeated measured views refuse", Refuses(() => OcclDirectedCheckpoint.Read(duplicateView, binding)), "no repeated score or contradictory report");
            check("DS21 unchanged completed report bytes validate against their receipt", OcclRenderEvidence.ReadFile(report, measurement.ReportSha256).Sha256 == measurement.ReportSha256,
                "content identity, not timestamp");
            File.WriteAllText(report, "{\"schema\":\"changed\"}");
            check("DS22 changed report bytes refuse reuse", Refuses(() => OcclRenderEvidence.ReadFile(report, measurement.ReportSha256)), "no trusted stale score");
            File.Copy(report, report + ".writing");
            check("DS23 a temporary renderer file cannot be imported as complete", Refuses(() => OcclRenderEvidence.ReadFile(report + ".writing", null)), "ReportSink's completion boundary");
            OcclCheckpointStreamingSelfTest.Run(dir, binding, inventory, candidate, check);
            Live(dir, check);
            OcclTargetScopeSelfTest.Run(Path.Combine(dir, "target-scope"), check);
            if (renderDriver) Driver(dir, check);
        }
        finally { WorldReadSwitch.CacheOption = priorCache; Directory.Delete(dir, recursive: true); }
    }

    static string PairFacts(JsonElement summary)
    {
        var binding = summary.GetProperty("binding").Deserialize<OcclDirectedBinding>()!;
        return JsonSerializer.Serialize(OcclDirectedCheckpoint.Read(summary.GetProperty("checkpoint").GetString()!, binding).Pairs);
    }

    static void Driver(string dir, Action<string, bool, string> check)
    {
        string instance = Path.Combine(dir, "instance"), game = Path.Combine(dir, "game"), data = Path.Combine(game, "Data");
        string profile = Path.Combine(instance, "profiles", "fixture"), mods = Path.Combine(instance, "mods"), overwrite = Path.Combine(instance, "overwrite");
        foreach (string path in new[] { profile, mods, overwrite, data }) Directory.CreateDirectory(path);
        foreach (string name in new[] { "Skyrim.esm", "Search.esp" }) File.Copy(Path.Combine(dir, name), Path.Combine(data, name));
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# synthetic fixture\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Skyrim.esm\n*Search.esp\n");
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "Skyrim.esm\nSearch.esp\n");
        var cfg = HarnessOrderCli.Resolve("fixture", profile, mods, data, overwrite, game, null, null, null);
        if (cfg.Refused) throw new InvalidDataException(cfg.RefusedReason);
        using var assets = AssetResolver.Build(overwrite, mods, data, cfg.EnabledMods, cfg.Archives.Archives);
        var rule = Encoding.UTF8.GetBytes("""
            {"identity":"driver-fixture","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic"]}
            """);
        string output = Path.Combine(dir, "measured.json");
        var options = new OcclRenderOptions(instance, game, "fixture", null);
        // Exercise the actual parser. The deliberate stations/depth incompatibility is checked after
        // worklist and selection parsing, before the load walk or graphics initialization. Checking
        // just our own argv shape previously repeated the false assumption this control detects.
        string shots = Path.Combine(dir, "parser work list.json"), selection = Path.Combine(dir, "parser selection.json");
        File.WriteAllText(shots, """
            {"Cells":[{"Cell":"000801:Search.esp","Shots":[{"Label":"parser control","Eye":[0,0,0],"Look":[0,1,0]}]}]}
            """);
        File.WriteAllText(selection, """
            {"schema":"occlusion-report-selection/1","planes":[],"subjects":[]}
            """);
        string renderer = CheckoutLayout.ProgramExe(CheckoutLayout.Resolve(CheckoutLayout.Piece.Harness, "build folder"), "viewprobe");
        string parserRule = Path.Combine(dir, "parser rule.json");
        File.WriteAllBytes(parserRule, rule);
        var launch = OcclDirectedRenderer.Arguments(renderer, shots, Path.Combine(dir, "not rendered"), selection,
            parserRule, options, null).Concat(new[] { "--stations", "not read stations.json" }).ToArray();
        int ring = Array.IndexOf(launch, "--ring");
        check("DR11 directed rendering includes the outer loaded cells", ring >= 0 && ring + 1 < launch.Length
            && launch[ring + 1] == RingReach.EdgeRadius.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "an eye in MarkarthKeep must not lose subjects in the second cell south to the diagnostic 3x3 default");
        string parserLogs = Path.Combine(dir, "parser logs");
        var parsed = new ChildRunner("occlprobe-render-parser-control", parserLogs, ChildRunner.Now() + 20)
            .Run(new ChildJob("parser", launch));
        string parserLog = File.ReadAllText(Path.Combine(parserLogs, "parser.txt"));
        check("DR6 actual renderer parser consumes the selection and boolean switch", parsed.ExitCode == 1 && parsed.Stopped is null
            && parserLog.Contains("--depth-measurement does nothing in --stations mode", StringComparison.Ordinal)
            && !Directory.Exists(Path.Combine(dir, "not rendered")), "expected post-parse refusal, no data walk or GPU; " + parserLog);
        string map = Path.Combine(dir, "parser selection map.json");
        File.WriteAllBytes(map, JsonSerializer.SerializeToUtf8Bytes(new { schema = "occlusion-report-selection-map/1",
            views = new[] { new { view = "parser control", selection = Path.GetFileName(selection), sha256 = ConfigurationIdentity.Sha256File(selection) } } }));
        var mapLaunch = OcclDirectedRenderer.Arguments(renderer, shots, Path.Combine(dir, "not rendered map"), map,
            parserRule, options with { ReportOnly = true }, null, selectionMap: true).Concat(new[] { "--stations", "not read stations.json" }).ToArray();
        check("scan measurements request only reports while diagnostics keep their frames",
            mapLaunch.Contains("--occlusion-report-only") && !launch.Contains("--occlusion-report-only"), "separate scan and diagnostic outputs");
        var mapParsed = new ChildRunner("occlprobe-render-map-parser-control", parserLogs, ChildRunner.Now() + 20)
            .Run(new ChildJob("map-parser", mapLaunch));
        string mapLog = File.ReadAllText(Path.Combine(parserLogs, "map-parser.txt"));
        check("DR7 actual renderer parser binds a per-view selection map", mapParsed.ExitCode == 1 && mapParsed.Stopped is null
            && mapLog.Contains("--depth-measurement does nothing in --stations mode", StringComparison.Ordinal)
            && !Directory.Exists(Path.Combine(dir, "not rendered map")), "map files parsed before deliberate no-GPU refusal; " + mapLog);
        var mixed = new ChildRunner("occlprobe-render-mixed-control", parserLogs, ChildRunner.Now() + 20)
            .Run(new ChildJob("mixed", mapLaunch[..^2].Append("--keep-all-masks").ToArray()));
        string mixedLog = File.ReadAllText(Path.Combine(parserLogs, "mixed.txt"));
        check("a request for masks cannot silently lose them", mixed.ExitCode == 2 && mixed.Stopped is null
            && mixedLog.Contains("--occlusion-report-only cannot produce", StringComparison.Ordinal)
            && !Directory.Exists(Path.Combine(dir, "not rendered map")), "incompatible output modes refused before rendering; " + mixedLog);
        int result = OcclDirectedSearch.Write(cfg, mods, assets, Path.Combine(dir, "request.json"), rule, output,
            Array.Empty<string>(), 120, null, Stopwatch.StartNew(), options);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(output)); var root = doc.RootElement;
        check("DR1 the actual measured driver binds the package and preserves unknown geometry", result == 0
            && root.GetProperty("schema").GetString() == "occlprobe/directed-measured/2"
            && root.GetProperty("coverage").GetProperty("counts").GetProperty("unassessed").GetInt32() == 2
            && root.GetProperty("measurement").GetProperty("Identity").GetString()!.StartsWith("occlprobe/directed-measurement/2:", StringComparison.Ordinal),
            "real ToolIdentity.Package JSON, synthetic configuration, no valid render candidates");
        check("DR2 the driver starts no renderer without a proven candidate", root.GetProperty("measurement").GetProperty("ChildJobs").GetInt32() == 0
            && !Directory.EnumerateFiles(output + ".renders", "*-planes.json", SearchOption.AllDirectories).Any(), "no GPU or game");
        string resumed = Path.Combine(dir, "measured-resumed.json");
        result = OcclDirectedSearch.Write(cfg, mods, assets, Path.Combine(dir, "request.json"), rule, resumed,
            Array.Empty<string>(), 120, output + ".work.jsonl", Stopwatch.StartNew(), options);
        using var next = JsonDocument.Parse(File.ReadAllBytes(resumed));
        check("DR3 measured continuation reuses only the completed matching geometry", result == 0
            && next.RootElement.GetProperty("costs").GetProperty("freshPairs").GetInt32() == 0
            && PairFacts(next.RootElement) == PairFacts(root), "same package/configuration, new output folder");
        bool refuses = false;
        try { new OcclDirectedRenderer(options, cfg, assets, rule, output, Stopwatch.StartNew()); }
        catch (IOException) { refuses = true; }
        check("DR4 an existing render directory refuses before writing evidence", refuses, "never overwrite an earlier run");
        string changedOutput = Path.Combine(dir, "changed-rule.json");
        var changed = new OcclDirectedRenderer(options, cfg, assets, rule, changedOutput, Stopwatch.StartNew());
        File.WriteAllText(Path.Combine(changedOutput + ".renders", "rule.json"), "{}");
        refuses = false;
        try { changed.ConfirmUnchanged(); } catch (IOException) { refuses = true; }
        check("DR5 changed rule bytes invalidate the driver before publication", refuses, "mandatory final revalidation");
        OcclCheckSelfTest.Run(dir, cfg, mods, assets, options, check);
        OcclStopSelfTest.Check(dir, cfg, mods, assets, options, check);
        InterruptedReplay(dir, check);
    }

    /// <summary>A measured continuation stopped after its last saved pair is copied and before the render batch has
    /// handed the saved measurements back. Real entry (OcclDirectedSearch.Write with the real renderer package and the
    /// real report reader); the stop itself is the test-only seam AfterReplayedPairForTest.</summary>
    static void InterruptedReplay(string root, Action<string, bool, string> check)
    {
        const SkyrimRelease release = SkyrimRelease.SkyrimSE;
        string dir = Path.Combine(root, "interrupted-replay");
        string instance = Path.Combine(dir, "instance"), game = Path.Combine(dir, "game"), data = Path.Combine(game, "Data");
        string profile = Path.Combine(instance, "profiles", "fixture"), mods = Path.Combine(instance, "mods"), overwrite = Path.Combine(instance, "overwrite");
        foreach (string folder in new[] { profile, mods, overwrite, Path.Combine(data, "meshes", "replay") }) Directory.CreateDirectory(folder);
        var master = new SkyrimMod(new ModKey("Skyrim", ModType.Master), release);
        master.Statics.Add(new Static(OcclusionVersion.PlaneMarker, release));
        master.BeginWrite.ToPath(Path.Combine(data, "Skyrim.esm")).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
        var mod = new SkyrimMod(new ModKey("Replay", ModType.Plugin), release);
        FormKey K(uint key) => new(mod.ModKey, key);
        var ground = new Cell(K(0x801), release) { Grid = new CellGrid { Point = new(0, 0) } };
        var plane = new PlacedObject(K(0x810), release) { Placement = new Placement { Position = new(1000, 1000, 500) },
            Primitive = new PlacedPrimitive { Type = PlacedPrimitive.TypeEnum.Box, Bounds = new(2000, 2, 1000) } };
        plane.Base.SetTo(OcclusionVersion.PlaneMarker); ground.Temporary.Add(plane);
        foreach (uint number in new uint[] { 0x900, 0x901, 0x902 })
        {
            mod.Statics.Add(new Static(K(number + 0x100), release) { Model = new Model { File = $"meshes\\replay\\{number}.nif" } });
            var content = new PlacedObject(K(number), release) { Placement = new Placement { Position = new(1000, 2000, 0) } };
            content.Base.SetTo(K(number + 0x100)); ground.Temporary.Add(content);
            // Undecodable bytes: every pair stays geometry-unassessed, so nothing here starts a render.
            File.WriteAllBytes(Path.Combine(data, "meshes", "replay", $"{number}.nif"), new byte[] { 1, (byte)number });
        }
        mod.Worldspaces.Add(MovedRefFixture.World(K(0x800), null, ground));
        mod.BeginWrite.ToPath(Path.Combine(data, "Replay.esp")).WithLoadOrder(new ISkyrimModGetter[] { master }).Write();
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# synthetic fixture\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Skyrim.esm\n*Replay.esp\n");
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "Skyrim.esm\nReplay.esp\n");
        var cfg = HarnessOrderCli.Resolve("fixture", profile, mods, data, overwrite, game, null, null, null);
        if (cfg.Refused) throw new InvalidDataException(cfg.RefusedReason);
        using var assets = AssetResolver.Build(overwrite, mods, data, cfg.EnabledMods, cfg.Archives.Archives);
        var rule = Encoding.UTF8.GetBytes("""
            {"identity":"replay-fixture","minimumEyeDistance":42,"maximumAbsNormalZ":0.001,
             "frozen":false,"boxSilhouette":true,"evidence":["synthetic"]}
            """);
        string request = Path.Combine(dir, "request.json");
        File.WriteAllBytes(request, JsonSerializer.SerializeToUtf8Bytes(new { schema = "occlprobe/directed-request/1", state = "load-time",
            worlds = new[] { new { worldspace = K(0x800).ToString(), cells = new[] { K(0x801).ToString() }, childWorldspaces = Array.Empty<string>() } } }));
        var options = new OcclRenderOptions(instance, game, "fixture", null);
        string freshPath = Path.Combine(dir, "fresh.json");
        int freshExit = OcclDirectedSearch.Write(cfg, mods, assets, request, rule, freshPath, Array.Empty<string>(), 120, null, Stopwatch.StartNew(), options);
        using var fresh = JsonDocument.Parse(File.ReadAllBytes(freshPath));
        var binding = fresh.RootElement.GetProperty("binding").Deserialize<OcclDirectedBinding>()!;
        var geometry = OcclDirectedCheckpoint.Read(freshPath + ".work.jsonl", binding);
        var pairs = geometry.Pairs.ToArray();

        // The earlier segment: pairs 0 and 1 are measured candidates, pair 2 is still to do. Each report is a complete
        // planes file for exactly the request the renderer derives for that view.
        var read = WorldRead.Open(cfg.OrderedPaths, Path.Combine(dir, "read-cache"));
        var snapshot = OcclusionSnapshot.Read(read, new[] { K(0x801) }, Array.Empty<FormKey>(), read.PluginNames,
            new IReadOnlyCollection<string>[] { Array.Empty<string>(), new[] { read.PluginNames[0] } });
        var cells = new OcclRenderCells(read.AllCells.Where(c => c.Worldspace == K(0x800)));
        var primitive = snapshot.Chains.Version(K(0x810), null)!.Primitive!.Value;
        string rendererDir = Path.GetDirectoryName(CheckoutLayout.ProgramExe(CheckoutLayout.Resolve(CheckoutLayout.Piece.Harness, "build folder"), "viewprobe"))!;
        var inputs = new AssetInputSnapshot(assets);
        string Lower(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        float[] Xyz(System.Numerics.Vector3 v) => new[] { v.X, v.Y, v.Z };
        string savedPath = Path.Combine(dir, "earlier.jsonl");
        var viewIds = new List<string>();
        using (var writer = new OcclDirectedCheckpoint(savedPath, binding))
        {
            writer.Inventory(geometry.Inventory!);
            foreach (var asset in geometry.Assets) writer.Asset(asset);
            for (int i = 0; i < 2; i++)
            {
                var view = new OcclDirectedViewResult(binding.CameraPolicy + "/" + pairs[i].Id + "/0", "Candidate", "exact eye", K(0x801).ToString(),
                    K(0x800).ToString(), new[] { 1000f, 1500, 100 }, new[] { 1000f, 2000, 0 }, 65, "Replay.esp", "Replay.esp", false);
                var pair = pairs[i] with { Status = "render-candidate", Refusal = null, Views = new[] { view } };
                writer.Pair(pair);
                var plan = OcclRenderPlan.Create(pair, view, cells);
                var content = snapshot.Chains.Version(FormKey.Factory(pair.Content), null)!;
                var asset = inputs.Read(OcclModelSources.PathOf(snapshot.Bases[content.Base!.Value]!.Model!)).Identity;
                string selection = Lower(JsonSerializer.SerializeToUtf8Bytes(new { schema = "occlusion-report-selection/1",
                    planes = new[] { pair.Plane }, subjects = new[] { pair.Content } }));
                string report = Path.Combine(dir, $"earlier-{i}-planes.json");
                File.WriteAllBytes(report, JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schema = OcclusionReport.Schema, cellFormKey = plan.Cell, worldspace = plan.Worldspace, viewLabel = plan.ViewId,
                    eye = Xyz(plan.Eye), look = Xyz(plan.Look), fov = plan.Shot.Fov, aspect = 1, rasterSize = 1200, rasterHeight = 1200, nearClip = 15, farClip = 131072,
                    configurationFingerprint = cfg.Identity("load-time", EnablePopulation.BaselineStateName).Fingerprint, ruleSha256 = Lower(rule),
                    state = "load-time", stateView = "on", bosMode = "on", control = false,
                    plugins = cfg.Plugins.Select(p => new { file = p.Name, sha256 = p.Sha256 }).ToArray(),
                    assemblies = new[] { "viewprobe.dll", "SkyWright.Engine.dll", "SkyRender.dll" }.Select(name =>
                        new { file = name, sha256 = ConfigurationIdentity.Sha256File(Path.Combine(rendererDir, name)) }).ToArray(),
                    reportSelection = new { schema = "occlusion-report-selection/1", sha256 = selection, requestedPlanes = new[] { plan.Plane }, requestedSubjects = new[] { plan.Subject } },
                    appearance = new { measurementMode = new { name = "depth-measurement",
                        visibleBand = new { policy = OcclusionPixelScore.Policy, width = 1200, height = 1200, firstRow = OcclusionPixelScore.FirstRow, endRow = OcclusionPixelScore.EndRow },
                        measurementSelection = new { schema = "occlusion-measurement-selection/1", selectionSha256 = selection, planes = new[] { plan.Plane }, subjects = new[] { plan.Subject } },
                        depthInputs = new { schema = "occlusion-depth-inputs/1", verified = true, complete = true, assets = new[] { asset }, issues = Array.Empty<string>() } } },
                    sceneScope = new { edgeRadius = 2, largeRadius = 5 },
                    depthScene = new { schema = "occlusion-depth-scene/2", policy = "authored-static-loaded-grid/2", complete = true, issues = Array.Empty<string>(), unreadBase = 0 },
                    unreadableAssets = (object?)null, terrainLayersUnreadable = (object?)null, sceneDepthSha256 = new string('2', 64), inputSha256 = new string('3', 64),
                    candidateBodies = Array.Empty<object>(),
                    planes = new[] { new { formKey = plan.Plane, kind = primitive.Kind.ToString(), bounds = Xyz(primitive.Bounds), position = Xyz(primitive.Position),
                        rotationDeg = new[] { float.RadiansToDegrees(primitive.Rotation.X), float.RadiansToDegrees(primitive.Rotation.Y), float.RadiansToDegrees(primitive.Rotation.Z) },
                        scale = primitive.Scale, candidates = Array.Empty<object>() } }
                }));
                writer.Measurement(new(view.Id, report, OcclRenderEvidence.ReadFile(report, null).Sha256));
                viewIds.Add(view.Id);
            }
        }
        byte[] earlier = File.ReadAllBytes(savedPath);
        int SavedViews(string checkpoint) => OcclDirectedCheckpoint.Read(checkpoint, binding).Measurements.Keys.Count(viewIds.Contains);

        // Stop once the second (last) saved pair is copied; the next pair's first check sees the stop.
        string stoppedPath = Path.Combine(dir, "stopped.json"); int? stoppedExit = null; string? stoppedMessage = null;
        OcclDirectedSearch.AfterReplayedPairForTest = (count, stop) => { if (count == 2) stop.Cancel(); };
        try { stoppedExit = OcclDirectedSearch.Write(cfg, mods, assets, request, rule, stoppedPath, Array.Empty<string>(), 120, savedPath, Stopwatch.StartNew(), options); }
        catch (IOException ex) { stoppedMessage = ex.Message; }
        finally { OcclDirectedSearch.AfterReplayedPairForTest = null; }
        int? publishedViews = File.Exists(stoppedPath) ? SavedViews(stoppedPath + ".work.jsonl") : null;
        check("DS46 a measured continuation stopped after its last saved pair publishes both saved measurements",
            freshExit == 0 && pairs.Length == 3 && stoppedExit == 3 && publishedViews == 2 && earlier.SequenceEqual(File.ReadAllBytes(savedPath)),
            $"exit {stoppedExit?.ToString() ?? "none"}, saved views in the published checkpoint {publishedViews?.ToString() ?? "none"} of 2 {stoppedMessage}");
        // Control: the same continuation without a stop.
        string resumedPath = Path.Combine(dir, "resumed.json");
        int resumedExit = OcclDirectedSearch.Write(cfg, mods, assets, request, rule, resumedPath, Array.Empty<string>(), 120, savedPath, Stopwatch.StartNew(), options);
        using var resumed = JsonDocument.Parse(File.ReadAllBytes(resumedPath));
        var resumedCosts = resumed.RootElement.GetProperty("costs");
        check("DS47 control: an uninterrupted measured continuation keeps every saved pair and measurement", resumedExit == 0
            && SavedViews(resumedPath + ".work.jsonl") == 2 && resumedCosts.GetProperty("resumedPairs").GetInt32() == 2
            && resumedCosts.GetProperty("freshPairs").GetInt32() == 1
            && resumed.RootElement.GetProperty("coverage").GetProperty("pendingViews").GetInt32() == 0
            && resumed.RootElement.GetProperty("measurement").GetProperty("ChildJobs").GetInt32() == 0,
            $"exit {resumedExit}, two copied pairs with their two measurements, one fresh pair, no render");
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
            && PairFacts(resumed.RootElement) == PairFacts(fresh.RootElement)
            && resumed.RootElement.GetProperty("costs").GetProperty("freshPairs").GetInt32() == 1
            && resumed.RootElement.GetProperty("costs").GetProperty("resumedPairs").GetInt32() == 1, "stable pair identity and prefix");
        string stoppedResume = Path.Combine(dir, "stopped-resume.json");
        byte[] originalPrefix = File.ReadAllBytes(interrupted); bool prefixRefused = false;
        try { OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, stoppedResume, Array.Empty<string>(), double.Epsilon, interrupted, Stopwatch.StartNew()); }
        catch (IOException ex) { prefixRefused = ex.Message.Contains("keep the previous checkpoint", StringComparison.Ordinal); }
        check("DS30 an expired continuation cannot replace its previous completed prefix", prefixRefused
            && !File.Exists(stoppedResume) && originalPrefix.SequenceEqual(File.ReadAllBytes(interrupted)), "old work stays reusable after an early stop");
        const string otherInputs = "The directed checkpoint belongs to different inputs or code; start a new search.";
        bool NoPairCopied(string summary) => !File.Exists(summary)
            && !File.ReadLines(summary + ".work.jsonl").Any(l => l.StartsWith("{\"kind\":\"pair\"", StringComparison.Ordinal));
        // A byte-identical plugin moved into an MO2 mod folder changes its owner; no target is selected, so the
        // selected owners are the same empty set.
        string ownerFolder = Path.Combine(modsDir, "Different owner");
        Directory.CreateDirectory(ownerFolder);
        string relocated = Path.Combine(ownerFolder, "Search.esp");
        File.Copy(path, relocated);
        string ownerOutput = Path.Combine(dir, "other-owner.json"); string? ownerMessage = null;
        try { OcclDirectedSearch.Write(cfg with { OrderedPaths = new[] { masterPath, relocated } }, modsDir, assets, request, rule, ownerOutput,
            Array.Empty<string>(), 120, interrupted, Stopwatch.StartNew()); }
        catch (InvalidDataException ex) { ownerMessage = ex.Message; }
        check("DS41 a plugin moved to another owner refuses the checkpoint before any pair is copied",
            ownerMessage == otherInputs && NoPairCopied(ownerOutput), "selected owners unchanged; got " + (ownerMessage ?? "a published resume"));
        // The saved worklist agrees with today's on the visited pair and differs after it.
        var freshBinding = fresh.RootElement.GetProperty("binding").Deserialize<OcclDirectedBinding>()!;
        var freshSaved = OcclDirectedCheckpoint.Read(output + ".work.jsonl", freshBinding);
        var savedPlane = freshSaved.Inventory!.Planes.Single();
        string changedSuffix = Path.Combine(dir, "changed-suffix.jsonl");
        using (var writer = new OcclDirectedCheckpoint(changedSuffix, freshBinding))
        {
            writer.Inventory(new(new[] { savedPlane with { Content = new[] { savedPlane.Content[0], K(0x9FF) } } }));
            foreach (var asset in freshSaved.Assets) writer.Asset(asset);
            writer.Pair(freshSaved.Pairs.First());
        }
        string suffixOutput = Path.Combine(dir, "changed-suffix.json"); string? suffixMessage = null;
        try { OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, suffixOutput, Array.Empty<string>(), 120, changedSuffix, Stopwatch.StartNew()); }
        catch (InvalidDataException ex) { suffixMessage = ex.Message; }
        check("DS42 a changed unvisited suffix refuses the resume through the search", suffixMessage == otherInputs && NoPairCopied(suffixOutput),
            "same visited pair, different second content; got " + (suffixMessage ?? "a published resume"));
        // Control: the same inputs replay every saved pair and compute nothing new.
        string replayedPath = Path.Combine(dir, "replayed.json");
        int replayedExit = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, replayedPath, Array.Empty<string>(), 120,
            output + ".work.jsonl", Stopwatch.StartNew());
        using (var replayed = JsonDocument.Parse(File.ReadAllBytes(replayedPath)))
            check("DS43 control: unchanged inputs replay every saved pair", replayedExit == 0
                && PairFacts(replayed.RootElement) == PairFacts(fresh.RootElement)
                && replayed.RootElement.GetProperty("costs").GetProperty("freshPairs").GetInt32() == 0
                && replayed.RootElement.GetProperty("costs").GetProperty("resumedPairs").GetInt32() == 2, "two of two pairs copied");
        // Binding-string check, not independent: the reader identity and the NIF decoder cannot be varied through
        // the real entry without a stand-in, so this repeats the binding's formula and shows both are in it.
        string H(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        check("DS44 binding unit check: the reader identity and the NIF decoder are bound", freshBinding.Request == H(JsonSerializer.SerializeToUtf8Bytes(new {
                request = H(File.ReadAllBytes(request)), owners = new[] { "base game", "Search.esp" }, reader = WorldRead.ReaderVersion,
                targets = Array.Empty<string>(), pairPolicy = OcclDirectedShortlist.Policy }))
            && freshBinding.Build == H(JsonSerializer.SerializeToUtf8Bytes(new[] {
                ConfigurationIdentity.Sha256File(typeof(OcclDirectedSearch).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(OcclusionRule).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(NiflySharp.NifFile).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(AssetResolver).Assembly.Location) })), "formula repeated, labelled as such");
        // A continuation whose time runs out before its automatic scope is rebuilt: the actual outer check.
        string expiredCheck = Path.Combine(dir, "expired-check.json"); string? expiredMessage = null; int? expiredExit = null;
        try { expiredExit = OcclCheck.Write(cfg, modsDir, assets, rule, expiredCheck, new[] { "Search.esp" }, double.Epsilon, interrupted,
            Stopwatch.StartNew(), new("", "", "", null)); }
        catch (IOException ex) { expiredMessage = ex.Message; }
        check("DS45 a continuation out of time before its scope fails plainly and keeps the previous checkpoint", expiredMessage ==
            "The time allowed ran out before the check could pick up its earlier results again; those results are kept, so run the check again or give it more time."
            && !File.Exists(expiredCheck) && originalPrefix.SequenceEqual(File.ReadAllBytes(interrupted)),
            $"exit {expiredExit?.ToString() ?? "none"}, report written {File.Exists(expiredCheck)}, {expiredMessage ?? "no failure"}");
        OcclStopSelfTest.Directed(dir, cfg, modsDir, assets, request, rule, output, interrupted, check);
        check("DS31 search summaries do not duplicate the completed pair history", !fresh.RootElement.TryGetProperty("pairs", out _)
            && fresh.RootElement.GetProperty("pairDetails").GetString()!.Contains("checkpoint"), "full negative and unknown details stay in the journal");
        string? oldSelector = Environment.GetEnvironmentVariable("WB_OCCL_PAIR_INDEX");
        try
        {
            Environment.SetEnvironmentVariable("WB_OCCL_PAIR_INDEX", OcclDirectedShortlist.Enabled ? "0" : "1");
            bool policyRefused = false;
            try { OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, Path.Combine(dir, "wrong-policy.json"),
                Array.Empty<string>(), 120, interrupted, Stopwatch.StartNew()); }
            catch (InvalidDataException) { policyRefused = true; }
            check("DS36 continuation cannot cross pair scheduling policies", policyRefused, "same binary, different request binding");
            string referencePath = Path.Combine(dir, "reference-policy.json");
            int referenceExit = OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, referencePath,
                Array.Empty<string>(), 120, null, Stopwatch.StartNew());
            using var reference = JsonDocument.Parse(File.ReadAllBytes(referencePath));
            check("DS37 production reference selector retains exact unknown pair facts", referenceExit == 0
                && PairFacts(reference.RootElement) == PairFacts(fresh.RootElement), "same finite facts from real plugin input");
        }
        finally { Environment.SetEnvironmentVariable("WB_OCCL_PAIR_INDEX", oldSelector); }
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
            && targeted.RootElement.GetProperty("coverage").GetProperty("excludedTargetPairs").GetInt32() == 2
            && targeted.RootElement.GetProperty("coverage").GetProperty("potentialPairs").GetInt32() == 0
            && targeted.RootElement.GetProperty("coverage").GetProperty("completedPairs").GetInt64() == 0
            && targeted.RootElement.GetProperty("models").GetArrayLength() == 0, "actual chain owners precede expensive reads");
        Directory.CreateDirectory(Path.Combine(dir, "meshes", "search")); File.WriteAllBytes(Path.Combine(dir, "meshes", "search", "2304.nif"), new byte[] { 1 });
        bool changed = false;
        try { OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, Path.Combine(dir, "stale.json"), Array.Empty<string>(), 120, interrupted, Stopwatch.StartNew()); }
        catch (IOException) { changed = true; }
        check("DS16 resumed work revalidates previously missing winning assets", changed && !File.Exists(Path.Combine(dir, "stale.json")), "changed input refuses publication");
        OcclStopSelfTest.ChangedAsset(dir, cfg, modsDir, assets, request, rule, output, interrupted, check);

        var unread = new PlacedObject(K(0x902), release); // nondeleted header without a readable placement
        unread.Base.SetTo(K(0xA00)); ground.Temporary.Add(unread);
        mod.BeginWrite.ToPath(path).WithLoadOrder(new ISkyrimModGetter[] { master }).Write();
        var unknownCfg = cfg with { Plugins = cfg.Plugins.Select(p => p with
            { Sha256 = ConfigurationIdentity.Sha256File(p.Path), Bytes = new FileInfo(p.Path).Length }).ToArray() };
        string unknownPath = Path.Combine(dir, "unknown-inventory.json");
        result = OcclDirectedSearch.Write(unknownCfg, modsDir, assets, request, rule, unknownPath, Array.Empty<string>(), 120, null, Stopwatch.StartNew());
        using var unknown = JsonDocument.Parse(File.ReadAllBytes(unknownPath));
        var unknownCoverage = unknown.RootElement.GetProperty("coverage");
        check("DI1 finished available work does not claim a complete record inventory", result == 0
            && unknownCoverage.GetProperty("geometrySearchFinished").GetBoolean()
            && !unknownCoverage.GetProperty("pairInventoryComplete").GetBoolean()
            && unknownCoverage.GetProperty("unknownRecords").GetArrayLength() > 0
            && unknown.RootElement.GetProperty("stop").GetString()!.Contains("record inventory remains incomplete"),
            "terminal finite queue, explicit unknown population, no clean visibility conclusion");
    }
}
