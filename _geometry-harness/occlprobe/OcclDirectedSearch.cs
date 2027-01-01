using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Finite live geometry search. Pixel measurement remains a separate, held admission stage.
/// Metadata covers relevant worlds to retain remotely filed and giant content; NIFs and floor fields are lazy.
/// Only planes filed in the explicitly requested cells (including their persistent cell) are investigated.</summary>
static class OcclDirectedSearch
{
    internal const string Schema = "occlprobe/directed-geometry/2";
    // Fresh batches finish by camera cell. Continue imports by pair. Keep a stable order in the saved list.
    internal static IEnumerable<OcclMeasuredView> ReportViews(IEnumerable<OcclMeasuredView> measurements)
        => measurements.OrderBy(v => v.ViewId, StringComparer.Ordinal);
    internal const int RemoteLinksPerPlane = 64;
    internal const float ContentReach = OcclusionCheckReport.ContentReach;
    const long MemoryLimit = 6L * 1024 * 1024 * 1024;
    const string BaseGame = "base game";
    /// <summary>Self-test seam only: called after each saved pair is copied with the copied count and the search's
    /// own stop, so a test can stop a continuation at an exact point. Null outside the self-test.</summary>
    internal static Action<long, CancellationTokenSource>? AfterReplayedPairForTest;
    /// <summary>Self-test seam only: stands in for the modder's Ctrl+C. Called after each saved pair is copied with the
    /// copied count and the search's own cancel-key action. Null outside the self-test.</summary>
    internal static Action<long, Action>? CancelKeyAfterReplayedPairForTest;
    /// <summary>Self-test seam only: a lower memory limit, so the real memory check stops the search. Null outside
    /// the self-test.</summary>
    internal static long? MemoryLimitForTest;
    /// <summary>--stop-after-pairs N, a test aid: the search's own stop is requested once N pairs are done (copied from
    /// the earlier results or searched), and it then ends exactly as when its time allowance runs out there (the same
    /// checkpoint, exit code and sentence), except that the stop is recorded as this request (<see cref="RequestedStop"/>),
    /// in the result and in the checkpoint, so it never reads as an allowance spent. Null (the default): no such stop.</summary>
    internal static long? StopAfterPairs;
    /// <summary>The stop recorded for <see cref="StopAfterPairs"/>.</summary>
    internal static string RequestedStop(long pairs) =>
        $"stopped after {pairs} pair(s) because --stop-after-pairs asked it to (a test aid; no allowance was spent)";

    internal static int Write(ResolvedConfiguration cfg, string modsDir, AssetResolver assets, string requestPath,
        byte[] ruleBytes, string outputPath, IReadOnlyList<string> targets, double allowanceSeconds,
        string? resumePath, Stopwatch elapsed, OcclRenderOptions? renderOptions = null, StationSceneSource? preparedSource = null)
    {
        if (!double.IsFinite(allowanceSeconds) || allowanceSeconds <= 0 || allowanceSeconds > 3600)
            throw new ArgumentException("The directed allowance must be between zero and 3600 seconds; choose a finite allowance.");
        if (File.Exists(outputPath)) throw new IOException("The directed output already exists; choose a new path.");
        if (preparedSource is not null && !preparedSource.Paths.SequenceEqual(cfg.OrderedPaths.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("The prepared occlusion scope belongs to another order; restart the check.");
        var requestBytes = File.ReadAllBytes(requestPath); var request = OcclDirectedRequest.Read(requestBytes);
        var rule = OcclusionRule.Load(ruleBytes).Rule;
        var renderer = renderOptions is null ? null : new OcclDirectedRenderer(renderOptions, cfg, assets, ruleBytes, outputPath, elapsed);
        var configuration = cfg.Identity("load-time", EnablePopulation.BaselineStateName);
        string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        var names = cfg.OrderedPaths.Select(p => Path.GetFileName(p)!).ToArray();
        var owners = names.Select((name, p) => OcclMods.Of(name, cfg.OrderedPaths[p], modsDir, false, BaseGame)).ToArray();
        var modOf = names.Select((name, p) => (name, owner: owners[p])).ToDictionary(x => x.name, x => x.owner, StringComparer.OrdinalIgnoreCase);
        if (targets.Any(t => !modOf.ContainsKey(t))) throw new ArgumentException("A directed target plugin is absent; name plugins in the selected order.");
        var targetMods = targets.Select(t => modOf[t]).ToHashSet(StringComparer.Ordinal);
        var binding = new OcclDirectedBinding("occlprobe/directed-checkpoint/2", configuration.Fingerprint,
            // Which plugin belongs to which owner, the world reader and the NIF decoder all decide a replayed pair.
            Hash(JsonSerializer.SerializeToUtf8Bytes(new { request = Hash(requestBytes), owners, reader = WorldRead.ReaderVersion, targets = targetMods.OrderBy(m => m, StringComparer.Ordinal).ToArray(), pairPolicy = OcclDirectedShortlist.Policy })),
            Hash(ruleBytes), Hash(JsonSerializer.SerializeToUtf8Bytes(new[] {
                ConfigurationIdentity.Sha256File(typeof(OcclDirectedSearch).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(OcclusionRule).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(NiflySharp.NifFile).Assembly.Location),
                ConfigurationIdentity.Sha256File(typeof(AssetResolver).Assembly.Location) })),
            OcclDirectedViews.Policy, "load-time", renderer?.Identity ?? "none: geometry candidates only");
        OcclDirectedCheckpoint.Saved? saved = null;
        bool savedPrefixCopied = resumePath is null;
        string checkpointPath = outputPath + ".work.jsonl";
        using var checkpoint = new OcclDirectedCheckpoint(checkpointPath, binding);
        var modelSources = new OcclModelSources(assets) { FirstRead = checkpoint.Asset };
        var shapes = new OcclShapes(modelSources); var floorModels = new StationFloorModels(modelSources.Inputs);
        using var cancel = new CancellationTokenSource();
        using var process = Process.GetCurrentProcess();
        bool userCancelled = false, memoryExceeded = false, stopRequested = false;
        object? memoryStop = null;
        object Memory()
        {
            process.Refresh(); var gc = GC.GetGCMemoryInfo();
            return new { privateBytes = process.PrivateMemorySize64, managedBytes = GC.GetTotalMemory(false),
                gc.HeapSizeBytes, gc.TotalCommittedBytes, gc.FragmentedBytes, allocatedBytes = GC.GetTotalAllocatedBytes(),
                gen2Collections = GC.CollectionCount(2), serverGc = System.Runtime.GCSettings.IsServerGC };
        }
        void CancelKey() { userCancelled = true; cancel.Cancel(); }
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; CancelKey(); };
        Console.CancelKeyPress += onCancel;
        if (elapsed.Elapsed.TotalSeconds >= allowanceSeconds) cancel.Cancel();
        else cancel.CancelAfter(TimeSpan.FromSeconds(allowanceSeconds - elapsed.Elapsed.TotalSeconds));
        long memoryCheckAt = 0;
        void Tick()
        {
            cancel.Token.ThrowIfCancellationRequested();
            if (elapsed.ElapsedTicks >= memoryCheckAt)
            {
                process.Refresh(); memoryCheckAt = elapsed.ElapsedTicks + Stopwatch.Frequency / 4;
                if (process.PrivateMemorySize64 > (MemoryLimitForTest ?? MemoryLimit))
                {
                    memoryStop = Memory();
                    memoryExceeded = true; cancel.Cancel();
                }
                cancel.Token.ThrowIfCancellationRequested();
            }
        }
        var completed = new OcclDirectedProgress();
        StationSceneSource? source = preparedSource; OcclusionSnapshot? snapshot = null;
        var planes = new List<OcclDirectedPlane>(); var unknownRecords = new List<string>();
        var contexts = new Dictionary<FormKey, OcclDirectedStationContext>();
        var stationFacts = new Dictionary<FormKey, OcclDirectedStationMemo>();
        long? total = null; string phase = "prepared inputs", stop = "finite search completed";
        int graphReads = 0, contextsBuilt = 0, fieldsBuilt = 0; long freshPairs = 0;
        long excludedTargetPairs = 0; int targetOwnerQueries = 0;
        long excludedBoundsPairs = 0; OcclDirectedShortlist.Result? shortlist = null;
        double? shortlistSeconds = null;
        long snapshotAllocated = 0, contextAllocated = 0, environmentAllocated = 0, floorModelAllocated = 0;
        double snapshotSeconds = 0, contextSeconds = 0, environmentSeconds = 0, floorModelSeconds = 0;
        T Track<T>(ref long allocated, ref double seconds, Func<T> action)
        {
            long before = GC.GetAllocatedBytesForCurrentThread(), at = Stopwatch.GetTimestamp();
            try { return action(); }
            finally { allocated += GC.GetAllocatedBytesForCurrentThread() - before; seconds += Stopwatch.GetElapsedTime(at).TotalSeconds; }
        }
        double? firstCandidateSeconds = null;
        try
        {
            Tick();
            if (resumePath is not null)
            {
                phase = "checkpoint validation";
                saved = OcclDirectedCheckpoint.Read(resumePath, binding, cancel.Token);
                savedPrefixCopied = saved.PairCount == 0;
            }
            source ??= StationSceneSource.Open(cfg.OrderedPaths, WorldReadSwitch.CacheFolder);
            Tick();
            var read = source.Read;
            var tables = Enumerable.Range(0, names.Length).SelectMany(read.PluginCells).ToArray();
            foreach (var world in request.Worlds)
                foreach (var cell in world.Cells)
                    if (!tables.Any(c => c.Cell == cell && !c.Interior && c.Worldspace == world.Worldspace))
                        throw new InvalidDataException($"The requested cell {cell} does not belong to {world.Worldspace}; correct the scope.");
            var worlds = request.Worlds.Select(w => w.Worldspace).ToHashSet();
            var masters = cfg.OrderedPaths.Select((path, p) => (IReadOnlyCollection<string>)(PluginHeader.TryRead(path)
                ?? throw new InvalidDataException($"The header of {names[p]} could not be read; repair the plugin and retry."))
                .Masters.Select(m => modOf.TryGetValue(m, out var owner) ? owner
                    : throw new InvalidDataException($"The master {m} is absent; restore the load order and retry."))
                .Where(m => m != owners[p]).ToArray()).ToArray();
            phase = "record inventory";
            // Unknown/giant content outside a plane's filed cell cannot be ruled out from placement origins.
            // Read only relevant worlds' lightweight records, with global versions/parents; no all-model preload.
            snapshot = Track(ref snapshotAllocated, ref snapshotSeconds, () => OcclusionSnapshot.Read(read, tables.Where(c => !c.Interior && worlds.Contains(c.Worldspace))
                .Select(c => c.Cell), Array.Empty<FormKey>(), owners, masters, cancel.Token));
            var content = worlds.ToDictionary(w => w, _ => new List<FormKey>());
            var selected = request.Worlds.ToDictionary(w => w.Worldspace, w => w.Cells.ToHashSet());
            foreach (var cell in tables.Where(c => c.IsPersistentCell && worlds.Contains(c.Worldspace))) selected[cell.Worldspace].Add(cell.Cell);
            var planeFacts = new List<(FormKey Key, FormKey World, string Cell)>();
            foreach (var key in snapshot.Inventory)
            {
                Tick();
                var win = snapshot.Chains.Version(key, null);
                if (win is null || !win.FactsComplete) { unknownRecords.Add(key.ToString()); continue; }
                if (win.Deleted || !snapshot.Locations.TryGetValue(key, out var locations)) continue;
                var at = locations[^1];
                if (at.Interior || !worlds.Contains(at.Worldspace)) continue;
                if (win.Primitive is not null)
                {
                    if (locations.Any(l => l.Worldspace == at.Worldspace && selected[at.Worldspace].Contains(l.Cell)))
                        planeFacts.Add((key, at.Worldspace, at.Cell.ToString()));
                }
                else if (!(win.Base is { } b && snapshot.Bases.GetValueOrDefault(b) is { IsMarker: true })
                    && snapshot.MayInvolveMod(key, BaseGame)) content[at.Worldspace].Add(key);
            }
            // Prioritize content filed in requested cells, preserving all other world content for later work.
            var orderedContent = content.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<FormKey>)kv.Value
                .OrderByDescending(k => snapshot.Locations[k].Any(l => selected[kv.Key].Contains(l.Cell)))
                .ThenBy(k => k.ToString(), StringComparer.Ordinal).ToArray());
            // Planes the checked mods (or any mod) add or change come first: that is where a new clash can be.
            planes = planeFacts.OrderByDescending(p => targetMods.Count > 0 ? snapshot.MayInvolveAnyMod(p.Key, targetMods) : snapshot.MayInvolveMod(p.Key, BaseGame))
                .ThenBy(p => p.Key.ToString(), StringComparer.Ordinal)
                .Select(p => new OcclDirectedPlane(p.Key, p.World, p.Cell, orderedContent[p.World])).ToList();
            if (targetMods.Count > 0)
            {
                var selectedWork = OcclDirectedOrder.SelectTargets(planes,
                    key => snapshot.MayInvolveAnyMod(key, targetMods), cancel.Token);
                planes = selectedWork.Planes.ToList();
                excludedTargetPairs = selectedWork.ExcludedPairs; targetOwnerQueries = selectedWork.OwnerQueries;
            }
            phase = "resume validation";
            // A saved mesh that provably differs today makes the earlier results those of other inputs, as a changed
            // binding does; one that could not be read today, or was not read then, stays the read fault it is.
            if (saved is not null)
                try { modelSources.Restore(saved.Assets, cancel.Token); }
                catch (IOException changed) when (AssetInputSnapshot.SavedAssetChanged(changed)) { OcclContinuationRefused.Marked(changed); throw; }
            // Spheres are proof bounds (null for a model read only in part), used to exclude pairs; Nominees may also come
            // from a partial model and only nominate views.
            IReadOnlyList<SphereBound>? Spheres(OcclusionVersion version)
            {
                Tick();
                if (!version.FactsComplete || version.Base is not { } b || snapshot.Bases.GetValueOrDefault(b)?.Model is not { } mesh) return null;
                return shapes.Place(mesh, version);
            }
            IReadOnlyList<SphereBound>? Nominees(OcclusionVersion version)
            {
                Tick();
                if (!version.FactsComplete || version.Base is not { } b || snapshot.Bases.GetValueOrDefault(b)?.Model is not { } mesh) return null;
                return shapes.Nominate(mesh, version);
            }
            bool Partial(OcclusionVersion version)
                => version.Base is { } b && snapshot.Bases.GetValueOrDefault(b)?.Model is { } mesh && shapes.Partial(mesh);
            var plans = new Dictionary<FormKey, OcclDirectedStationPlan>();
            if (OcclDirectedShortlist.Enabled)
            {
                phase = "spatial pair inventory"; var indexing = Stopwatch.StartNew();
                shortlist = OcclDirectedShortlist.Select(planes, key =>
                {
                    Tick(); var win = snapshot.Chains.Version(key, null)!;
                    return new(key, snapshot.Locations[key][^1].Worldspace,
                        new(win.Position.X, win.Position.Y, win.Position.Z), Spheres(win));
                }, plane =>
                {
                    Tick();
                    try
                    {
                        if (!plans.TryGetValue(plane.Key, out var plan))
                            plans[plane.Key] = plan = OcclDirectedStationContext.PlanFor(read, snapshot, plane.Key);
                        return Region(plan.Squares);
                    }
                    catch (StationSceneUnreadable) { return null; } // the pair retains its existing explicit refusal
                }, cancel.Token);
                planes = shortlist.Planes.ToList(); excludedBoundsPairs = shortlist.ExcludedPairs;
                shortlistSeconds = indexing.Elapsed.TotalSeconds;
            }
            var inventory = new OcclDirectedInventory(planes);
            // The whole rebuilt worklist, not only the visited prefix, must be the saved one before any pair is copied.
            if (saved?.Inventory is { } priorInventory && !inventory.SameWork(priorInventory, cancel.Token))
                throw OcclContinuationRefused.Refusal();
            checkpoint.Inventory(inventory, cancel.Token);
            total = planes.Sum(p => (long)p.Content.Count); // publish a known count only after the complete inventory
            var renderCells = renderer is null ? null : new OcclRenderCells(read.AllCells.Where(c => c.Worldspace is { } w && worlds.Contains(w)));
            var renderBatch = new OcclRenderBatch();
            void Measure(OcclDirectedPairResult? pair, bool finish = false)
            {
                if (renderer is null) return;
                if (pair is not null) renderBatch.Add(pair, elapsed.Elapsed.TotalSeconds);
                var ready = renderBatch.Take(elapsed.Elapsed.TotalSeconds, finish);
                if (ready.Count == 0) return;
                phase = "directed measurements";
                renderer.Measure(ready, renderCells!, snapshot, modelSources, checkpoint, saved,
                    ChildRunner.Now() + Math.Max(0, allowanceSeconds - elapsed.Elapsed.TotalSeconds), cancel.Token);
                phase = "directed pairs";
            }
            var contextOrder = new LinkedList<FormKey>();
            OcclDirectedStationContext Context(OcclDirectedStationPlan plan)
            {
                if (contexts.TryGetValue(plan.Plane, out var hit)) { contextOrder.Remove(plan.Plane); contextOrder.AddLast(plan.Plane); return hit; }
                while (contexts.Count >= 2)
                {
                    var old = contextOrder.First!.Value; fieldsBuilt += contexts[old].Reader.FieldsBuilt;
                    contexts.Remove(old); contextOrder.RemoveFirst();
                }
                var children = request.Worlds.Single(w => w.Worldspace == plan.Worldspace).ChildWorldspaces;
                Tick();
                var context = Track(ref contextAllocated, ref contextSeconds, () => new OcclDirectedStationContext(source, snapshot, plan, children,
                    mesh => { Tick(); return Track(ref floorModelAllocated, ref floorModelSeconds, () => floorModels.Read(mesh, cancel.Token)); }, maxFields: 2, cancel.Token));
                contextsBuilt++; contexts.Add(plan.Plane, context); contextOrder.AddLast(plan.Plane); return context;
            }
            var loaded = new Dictionary<(FormKey World, int X, int Y), IReadOnlySet<FormKey>>();
            // The renderer draws what the game loads around the camera; an object outside that cannot be hidden there.
            OcclDirectedView IfLoaded(OcclDirectedView view, FormKey content, OcclDirectedStationPlan plan)
            {
                if (view.Disposition != OcclDirectedDisposition.Candidate) return view;
                var (x, y) = StationLookup.GridOf(view.Pose.Eye.X, view.Pose.Eye.Y);
                if (!loaded.TryGetValue((plan.Worldspace, x, y), out var there))
                    loaded[(plan.Worldspace, x, y)] = there = Context(plan).LoadedAt((x, y));
                return there.Contains(content) ? view
                    : view with { Disposition = OcclDirectedDisposition.NotCandidate, Reason = "the game does not load this object from here" };
            }
            phase = "directed pairs";
            using var previousPairs = saved?.EnumeratePairs(cancel.Token).GetEnumerator();
            foreach (var work in OcclDirectedOrder.Enumerate(planes))
            {
                // --stop-after-pairs: the search's own stop, requested as its timer requests it when the allowance ends
                if (StopAfterPairs is { } stopAt && completed.Count >= stopAt && !cancel.IsCancellationRequested) { stopRequested = true; cancel.Cancel(); }
                Tick();
                if (saved is not null && work.Ordinal < saved.PairCount)
                {
                    if (!previousPairs!.MoveNext()) throw new InvalidDataException("The checkpoint prefix ended early; restore the complete checkpoint.");
                    var previous = previousPairs.Current;
                    if (previous.Id != work.Id || previous.Plane != work.Plane.Key.ToString() || previous.Content != work.Content.ToString())
                        throw new InvalidDataException("The checkpoint's pair inventory changed; start a new search.");
                    completed.Add(previous); checkpoint.Pair(previous);
                    // Saved measurements are restored and journalled at once, never left in the render batch: the
                    // prefix counts as copied only when every old pair and every old measurement is in this checkpoint.
                    if (renderer is not null && previous.Views.Any(v => saved.Measurements.ContainsKey(v.Id)))
                        renderer.Measure([previous], renderCells!, snapshot, modelSources, checkpoint, saved, 0,
                            cancel.Token, restoreOnly: true);
                    if (completed.Count == saved.PairCount)
                    {
                        saved.RequireRestoredMeasurements(renderer is null ? null : renderer.HasMeasurement);
                        savedPrefixCopied = true;
                        // Old candidates without a measurement still go to the render batch.
                        if (renderer is not null && completed.CandidateViews > renderer.Results.Count)
                            foreach (var prior in saved.EnumeratePairs(cancel.Token)) Measure(prior);
                    }
                    AfterReplayedPairForTest?.Invoke(completed.Count, cancel);
                    CancelKeyAfterReplayedPairForTest?.Invoke(completed.Count, CancelKey);
                    continue;
                }
                OcclDirectedPairResult Result(string status, string? refusal = null, IReadOnlyList<OcclDirectedViewResult>? views = null)
                    => new(work.Ordinal, work.Id, work.Plane.Key.ToString(), work.Content.ToString(), status, refusal,
                        views ?? Array.Empty<OcclDirectedViewResult>());
                OcclDirectedPairResult result;
                try
                {
                    if (!plans.TryGetValue(work.Plane.Key, out var plan)) plans[work.Plane.Key] = plan = OcclDirectedStationContext.PlanFor(read, snapshot, work.Plane.Key);
                    var win = snapshot.Chains.Version(work.Content, null)!;
                    var spheres = Spheres(win);
                    var region = Region(plan.Squares);
                    if (!OcclusionPairIndex.MayOverlap(new(work.Content, work.Plane.Worldspace,
                        new(win.Position.X, win.Position.Y, win.Position.Z), spheres), region))
                        result = Result("excluded-bounds", "complete winning bounds outside all proposed station squares and content reach");
                    else if (Nominees(win) is not { Count: > 0 })
                        result = Result("unassessed", win.Base is { } wb && snapshot.Bases.GetValueOrDefault(wb)?.Model is { } winMesh
                            ? shapes.UnreadReason(winMesh) : OcclusionAttribution.ModelUnread);
                    else
                    {
                        if (!stationFacts.TryGetValue(plan.Plane, out var memo))
                        {
                            OcclStationValidation Validate(StationPose pose)
                            {
                                Tick(); var context = Context(plan); var proof = context.Validate(pose, cancel.Token);
                                // Same deterministic prefix after eviction/resume. A preceding content pair
                                // cannot extend another pair's proof allowance or alter a cached answer.
                                if (!proof.Complete && proof.Reason == StationRejection.Unreachable
                                    && context.Navmeshes.Closure.Pending > 0 && context.GraphExpansionReads < RemoteLinksPerPlane)
                                {
                                    graphReads += context.ExpandGraph(RemoteLinksPerPlane - context.GraphExpansionReads, cancel.Token);
                                    proof = context.Validate(pose, cancel.Token);
                                }
                                return proof;
                            }
                            memo = new(plan.Plane.ToString(), plan.Worldspace.ToString(),
                                (x, y) => { Tick(); return Track(ref environmentAllocated, ref environmentSeconds, () => Context(plan).Environment(x, y, cancel.Token)); }, Validate);
                            stationFacts.Add(plan.Plane, memo);
                        }
                        var answer = OcclDirectedViews.Compose(work.Plane.Key, work.Content, plan.Worldspace.ToString(), plan.Cell,
                            rule, snapshot.Chains, Nominees, (x, y) => { Tick(); return memo.Environment(x, y); },
                            pose => { Tick(); return memo.Validate(pose); }, BaseGame, Partial);
                        var views = answer.Views.Select(v => View(IfLoaded(v, work.Content, plan), targetMods)).ToArray();
                        string status = OcclDirectedProgress.Status(answer.FactsRefusal, views);
                        result = Result(status, answer.FactsRefusal, views);
                    }
                }
                catch (Exception ex) when (ex is StationSceneUnreadable or StationFloorUnreadable)
                { result = Result("unassessed", ex.Message); }
                Tick(); // an interrupted pair has no committed result, even if some of its views were evaluated
                completed.Add(result); checkpoint.Pair(result); freshPairs++;
                if (firstCandidateSeconds is null && result.Views.Any(v => v.Disposition == "Candidate")) firstCandidateSeconds = elapsed.Elapsed.TotalSeconds;
                Measure(result);
            }
            Measure(null, finish: true);
            if (saved is not null && saved.PairCount > completed.Count)
                throw new InvalidDataException("The checkpoint contains pairs outside this inventory; start a new search.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            stop = userCancelled ? "cancelled" : memoryExceeded ? "memory allowance reached"
                : stopRequested ? RequestedStop(StopAfterPairs!.Value) : "time allowance reached";
            // Publishing a shorter continuation would replace the last accepted prefix with less work.
            // The controller keeps its previous accepted checkpoint when this segment cannot validate/copy it.
            if (!savedPrefixCopied)
            {
                checkpoint.Invalidate(stop);
                throw new OcclContinuationStopped("The continuation stopped before its saved work was revalidated; keep the previous checkpoint and retry.",
                    userCancelled ? OcclContinuationStopped.Cancelled : memoryExceeded ? OcclContinuationStopped.OutOfMemory : OcclContinuationOutOfTime.Sentence);
            }
            if (stopRequested) checkpoint.Stopped(stop);
        }
        catch (Exception ex)
        { checkpoint.Invalidate(ex.Message); throw; }
        finally { Console.CancelKeyPress -= onCancel; }
        fieldsBuilt += contexts.Values.Sum(c => c.Reader.FieldsBuilt);
        // Verification is mandatory cleanup after cooperative budget expiry. It is reported in total cost and
        // may extend wall time; no completed pair is trusted merely because its process reached a time boundary.
        try { source?.Read.ConfirmUnchanged(); OcclAudit.ConfirmUnchanged(cfg); modelSources.ConfirmUnchanged(); renderer?.ConfirmUnchanged(); }
        catch (Exception ex) { checkpoint.Invalidate(ex.Message); throw; }
        int candidateViews = completed.CandidateViews;
        int? pendingViews = renderer is null ? null : candidateViews - renderer.Results.Count;
        if (pendingViews is > 0 && stop == "finite search completed")
            stop = "render allowance exhausted";
        if (renderer?.Failure is { } failure && !userCancelled)
            stop = failure + (stop is "finite search completed" or "render allowance exhausted" ? "" : "; " + stop);
        bool finished = total is not null && completed.Count == total && stop == "finite search completed" && pendingViews is not > 0;
        bool inventoryComplete = snapshot is not null && unknownRecords.Count == 0 && snapshot.Missing.Count == 0;
        if (finished && !inventoryComplete) stop = OcclusionCheckReport.FinishedWithUnknownInventory;
        var counts = completed.Counts;
        OcclAudit.WriteDocument(outputPath, new
        {
            schema = renderer is null ? Schema : "occlprobe/directed-measured/2", binding, configuration, checkpoint = checkpointPath, stop, phase,
            coverage = new { recordInventoryKnown = snapshot is not null, inventoryPairs = total + excludedTargetPairs + excludedBoundsPairs,
                excludedTargetPairs, excludedBoundsPairs, potentialPairs = total, completedPairs = completed.Count,
                pairInventoryComplete = inventoryComplete,
                notAttempted = total - completed.Count, counts, unknownRecords, missingDependencies = snapshot?.Missing.Select(k => k.ToString()).ToArray(),
                geometrySearchFinished = total is not null && completed.Count == total,
                candidateViews, pendingViews, visibleWitnesses = renderer?.Results.Count(v => v.Score?.VisibleHiding == true) ?? 0,
                statement = renderer is null ? "finite viewpoint search; geometry candidates require rendering; no exhaustive clear-world conclusion"
                    : "finite exact-eye measurements in the declared static renderer population; unattempted and unassessed views retained; held admission, no exhaustive clear-world or general game-visibility conclusion" },
            costs = new { totalSeconds = elapsed.Elapsed.TotalSeconds, allowanceSeconds, firstGeometryCandidateSeconds = firstCandidateSeconds,
                freshPairs, resumedPairs = completed.Count - freshPairs, targetOwnerQueries, contextsBuilt, fieldsBuilt, graphReads,
                pairPolicy = OcclDirectedShortlist.Policy, shortlistSeconds, shortlistBoundReads = shortlist?.BoundReads,
                shortlistIndexes = shortlist?.Indexes, shortlistRegions = shortlist?.Regions, shortlistQueries = shortlist?.Queries,
                memoryStop, memoryAtCompletion = Memory(), stationAcquisition = source?.Costs.Totals,
                navDirectoryPolicy = System.Environment.GetEnvironmentVariable("WB_OCCL_NAV_DIRECTORY") == "0" ? "per-context" : "per-source",
                acquisition = new { snapshotSeconds, snapshotAllocated, contextSeconds, contextAllocated,
                    environmentSeconds, environmentAllocated, floorModelSeconds, floorModelAllocated,
                    statement = "current-thread managed allocation; nested/inclusive costs, not additive phase totals" },
                stationEnvironmentReads = stationFacts.Values.Sum(m => m.EnvironmentReads),
                stationEnvironmentHits = stationFacts.Values.Sum(m => m.EnvironmentHits),
                stationProofReads = stationFacts.Values.Sum(m => m.ProofReads), stationProofHits = stationFacts.Values.Sum(m => m.ProofHits),
                floorModels.Decodes, floorModels.Evictions, floorModels.Hits, floorModels.Oversized, floorModels.RetainedModels, floorModels.RetainedBytes, modelSources.ByteReads,
                metadataPluginReads = source?.MetadataPluginReads, worldMetadataPluginReads = source?.WorldMetadataPluginReads,
                records = snapshot?.Cost, prepared = source?.Read.Prepared, reused = source?.Read.Reused },
            measurement = renderer is null ? null : new { renderer.Identity, renderer.FirstVisibleSeconds, renderer.ChildJobs,
                children = renderer.Children, views = ReportViews(renderer.Results), assets = renderer.AssetInputs },
            scope = "planes filed in requested/persistent cells; lightweight content records from relevant worlds retain giant/remote candidates; load-time authored models and existing station/floor policies; record-chain removal retains winning bases/assets and is not a loadable-order counterfactual",
            models = modelSources.Identities, pairDetails = "all newline-committed pair and view details are in the checkpoint"
        });
        Console.WriteLine($"occlprobe: {completed.Count} of {total?.ToString() ?? "unknown"} potential pairs completed, {counts.GetValueOrDefault("render-candidate")} need rendering; {stop}; wrote {outputPath}");
        return finished ? 0 : userCancelled ? 130 : 3;
    }

    internal static Aabb Region(IReadOnlySet<(int X, int Y)> squares)
    {
        // The composer owns exact XY positions. Whole grid squares plus the recorded path's content reach
        // are a conservative envelope; unknown ground height leaves Z unpruned.
        float minX = MathF.BitDecrement((float)((double)squares.Min(g => g.X) * 4096 - ContentReach));
        float minY = MathF.BitDecrement((float)((double)squares.Min(g => g.Y) * 4096 - ContentReach));
        float maxX = MathF.BitIncrement((float)(((double)squares.Max(g => g.X) + 1) * 4096 + ContentReach));
        float maxY = MathF.BitIncrement((float)(((double)squares.Max(g => g.Y) + 1) * 4096 + ContentReach));
        return new(new(minX, minY, -float.MaxValue), new(maxX, maxY, float.MaxValue), false);
    }

    internal static OcclDirectedViewResult View(OcclDirectedView view, IReadOnlySet<string> targets)
    {
        static float[]? Xyz(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
            ? new[] { value.X, value.Y, value.Z } : null;
        string disposition = view.Disposition.ToString();
        if (view.Disposition == OcclDirectedDisposition.Candidate && targets.Count > 0
            && !targets.Contains(view.Attribution!.PlaneMod!) && !targets.Contains(view.Attribution.ContentMod!)) disposition = "OutsideTarget";
        return new(view.Id, disposition, view.Reason, view.Pose.Cell, view.Pose.Worldspace, Xyz(view.Pose.Eye), Xyz(view.Pose.LookAt),
            view.Pose.FovDeg, view.Attribution?.PlaneMod, view.Attribution?.ContentMod, view.Attribution?.ViaDependent ?? false);
    }
}
