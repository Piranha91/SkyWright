using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

/// <summary>A continuation whose time ran out before it could pick up its earlier results. The message is the whole
/// line the modder reads; the earlier checkpoint stays the continuation.</summary>
sealed class OcclContinuationOutOfTime() : IOException(Sentence)
{
    internal const string Sentence = "The time allowed ran out before the check could pick up its earlier results again; those results are kept, so run the check again or give it more time.";
}

/// <summary>A continuation that stopped inside the search before it had its earlier results back, or could not read
/// them all back. <see cref="Sentence"/> is the whole line the modder reads; the message is the search's own record of
/// the stop and is not printed. The earlier checkpoint is left as it was.</summary>
sealed class OcclContinuationStopped(string message, string sentence) : IOException(message)
{
    internal string Sentence { get; } = sentence;
    /// <summary>A stop (time, memory, the keyboard) ends with the code that says the earlier results are kept; results that
    /// could not all be read back are a failure (exit 2), which the scan records as the check's own result in place of
    /// the earlier one, so that sentence promises nothing about them and sends the modder to a new search.</summary>
    internal int ExitCode => Sentence == NotAllReadBack ? 2 : OcclusionCheckReport.StoppedKeptExit;
    internal const string OutOfMemory = "The check reached its memory limit before it could pick up its earlier results again; those results are kept, so run the check again.";
    internal const string Cancelled = "The check was stopped before it could pick up its earlier results again; nothing was lost, so run the check again to continue.";
    internal const string NotAllReadBack = "The check could not read back all of its earlier results, so it cannot go on from them; start a new search.";
}

/// <summary>A continuation refused because its earlier results belong to other inputs: their binding, the worklist
/// rebuilt today, or a mesh or texture they were made from, is provably not the saved one. <see cref="Sentence"/> is the
/// whole line the modder reads, and the refusal ends with an exit code of its own, which the controller reads. The
/// exception stays its thrower's own (its type, and its message, which is a record and is not printed); the mark put on
/// it tells <see cref="OcclCheck.Report"/>, which never reads the message. Earlier results that are damaged, or that
/// could not be read, are not marked: nothing proves a change.</summary>
static class OcclContinuationRefused
{
    internal const string Sentence = "The load order, the mods or SkyWright itself changed since this check's earlier results, so it cannot go on from them; start a new search.";
    const string Mark = "occlprobe.continuation-refused";
    internal static InvalidDataException Refusal() => Marked(new InvalidDataException(OcclDirectedCheckpoint.OtherInputs));
    /// <summary>The same exception, marked as this refusal.</summary>
    internal static T Marked<T>(T refusal) where T : Exception
    {
        refusal.Data[Mark] = true;
        return refusal;
    }
    internal static bool Is(Exception ex) => ex.Data.Contains(Mark);
}

/// <summary>One selected-mod command and allowance. The directed search, pixel scorer and checkpoint
/// remain their existing owners; this class supplies scope and projects their facts into the app contract.</summary>
static class OcclCheck
{
    internal static byte[] HeldRule()
    {
        using var stream = typeof(OcclCheck).Assembly.GetManifestResourceStream("occlprobe.held-rule.json")
            ?? throw new InvalidDataException("The packaged occlusion rule is missing; rebuild the probe.");
        using var bytes = new MemoryStream(); stream.CopyTo(bytes); return bytes.ToArray();
    }

    /// <summary>The one place a check or search that failed becomes the line the modder reads and the exit code.
    /// <paramref name="what"/> names the command in the line for a fault in what it was given.</summary>
    internal static int Report(string what, Func<int> run, TextWriter error)
    {
        try { return run(); }
        // the inputs are not at fault in these two; a stop that kept the earlier results says so by its exit code
        catch (OcclContinuationOutOfTime ex) { error.WriteLine("occlprobe: " + ex.Message); return OcclusionCheckReport.StoppedKeptExit; }
        catch (OcclContinuationStopped ex) { error.WriteLine("occlprobe: " + ex.Sentence); return ex.ExitCode; }
        // not a fault to correct and retry: the earlier results are of other inputs, said by an exit code of its own
        catch (Exception ex) when (OcclContinuationRefused.Is(ex)) { error.WriteLine("occlprobe: " + OcclContinuationRefused.Sentence); return OcclusionCheckReport.InputsChangedExit; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException or WorldReadException)
        { error.WriteLine($"occlprobe: {what} failed; correct the inputs and retry: " + ex.Message); return 2; }
    }

    internal static int Write(ResolvedConfiguration cfg, string modsDir, AssetResolver assets, byte[] ruleBytes,
        string output, IReadOnlyList<string> targets, double allowance, string? resume, Stopwatch elapsed,
        OcclRenderOptions render)
    {
        if (!double.IsFinite(allowance) || allowance <= 0 || allowance > 3600)
            throw new ArgumentException("The check allowance must be between zero and 3600 seconds; choose a finite allowance.");
        if (targets.Count == 0 || targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
            throw new ArgumentException("The occlusion check needs distinct target plugins; name the selected plugins.");
        if (File.Exists(output)) throw new IOException("The occlusion output already exists; choose a new path.");
        string[] names = cfg.OrderedPaths.Select(p => Path.GetFileName(p)!).ToArray();
        string[] owners = names.Select((n, i) => OcclMods.Of(n, cfg.OrderedPaths[i], modsDir, false, "base game")).ToArray();
        int[] selected = SelectPlugins(names, owners, targets);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        string rulePath = output + ".rule.json";
        using (var file = new FileStream(rulePath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(ruleBytes);
        var artifacts = new List<OcclusionArtifact> { OcclusionCheckReport.Capture(output, rulePath, "rule") };
        StationSceneSource? source = null; OcclTargetScope? scope = null;
        string stop = "no exterior footprint", phase = "automatic scope";
        bool cancelled = false;
        using (var cancel = new CancellationTokenSource())
        {
            ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancelled = true; cancel.Cancel(); };
            Console.CancelKeyPress += handler;
            try
            {
                if (elapsed.Elapsed.TotalSeconds >= allowance) cancel.Cancel();
                else cancel.CancelAfter(TimeSpan.FromSeconds(allowance - elapsed.Elapsed.TotalSeconds));
                cancel.Token.ThrowIfCancellationRequested();
                source = StationSceneSource.Open(cfg.OrderedPaths, WorldReadSwitch.CacheFolder);
                scope = OcclTargetScope.Build(source.Read, selected, source.Worlds(cancel.Token), cancel.Token);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            { stop = cancelled ? "cancelled" : "time allowance reached"; }
            finally { Console.CancelKeyPress -= handler; }
        }
        string scopePath = output + ".scope.json";
        OcclAudit.WriteDocument(scopePath, new { policy = OcclTargetScope.Policy, selectedPlugins = selected.Select(i => names[i]),
            scope?.SourceCells, scope?.TargetSections, scope?.TargetRecords, scope?.Unassessed });
        artifacts.Add(OcclusionCheckReport.Capture(output, scopePath, "scope"));
        OcclusionCheckReport result; int exit;
        if (scope?.Request is { } request)
        {
            string requestPath = output + ".request.json", searchPath = output + ".search.json";
            using (var file = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(request.ToBytes());
            artifacts.Add(OcclusionCheckReport.Capture(output, requestPath, "request"));
            exit = OcclDirectedSearch.Write(cfg, modsDir, assets, requestPath, ruleBytes, searchPath, targets,
                allowance, resume, elapsed, render with { ReportOnly = true }, source);
            result = FromSearch(output, searchPath, targets, scope.Unassessed, artifacts, exit == 0, elapsed);
        }
        else
        {
            // A continuation that ran out of time before its scope was rebuilt has nothing to replace the previous
            // checkpoint with; failing keeps that checkpoint as the continuation (exit 3 would let runcontrol move past it).
            if (resume is not null && scope is null && !cancelled) throw new OcclContinuationOutOfTime();
            // Scope preparation is bounded too. An unconstructed worklist is unknown, never zero pairs.
            source?.Read.ConfirmUnchanged(); OcclAudit.ConfirmUnchanged(cfg);
            result = new(OcclusionCheckReport.CurrentSchema, "held", cfg.Identity("load-time", EnablePopulation.BaselineStateName),
                targets.ToArray(), OcclTargetScope.Policy, scope?.Unassessed ?? new[] { "the exterior scope was not completed" },
                stop, phase, false, new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0), elapsed.Elapsed.TotalSeconds,
                null, Array.Empty<OcclusionWitness>(), Array.Empty<OcclusionViewIssue>(), artifacts);
            exit = cancelled ? 130 : 3;
        }
        result.Validate(output);
        result = result with { Seconds = elapsed.Elapsed.TotalSeconds };
        OcclAudit.WriteDocument(output, result, OcclusionCheckReport.Json);
        Console.WriteLine($"occlprobe: held check, {result.Witnesses.Count} possible visible witnesses, {result.Coverage.PendingViews} views pending; {result.Stop}; wrote {output}");
        return exit;
    }

    internal static int[] SelectPlugins(IReadOnlyList<string> names, IReadOnlyList<string> owners, IReadOnlyList<string> targets)
    {
        if (names.Count != owners.Count) throw new ArgumentException("The plugin owners do not match the load order; restart the check.");
        var indices = names.Select((n, i) => (n, i)).ToDictionary(t => t.n, t => t.i, StringComparer.OrdinalIgnoreCase);
        if (targets.Any(t => !indices.ContainsKey(t))) throw new ArgumentException("An occlusion target is absent; choose plugins in this load order.");
        var selectedOwners = targets.Select(t => owners[indices[t]]).ToHashSet(StringComparer.Ordinal);
        return Enumerable.Range(0, names.Count).Where(i => selectedOwners.Contains(owners[i])).ToArray();
    }

    internal static OcclusionCheckReport FromSearch(string output, string searchPath, IReadOnlyList<string> targets,
        IReadOnlyList<string> scopeLimits, List<OcclusionArtifact> artifacts, bool finished, Stopwatch elapsed)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(searchPath)); var root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "occlprobe/directed-measured/2")
            throw new InvalidDataException("The check has no measured search result; rerun the measured check.");
        var binding = root.GetProperty("binding").Deserialize<OcclDirectedBinding>()!;
        var measured = root.GetProperty("measurement").GetProperty("views").Deserialize<OcclMeasuredView[]>()!;
        var wanted = measured.Select(v => v.ViewId).ToHashSet(StringComparer.Ordinal);
        if (wanted.Count != measured.Length) throw new InvalidDataException("The search repeats a measured view; rerun the check.");
        var views = new Dictionary<string, (OcclDirectedPairResult p, OcclDirectedViewResult v)>(StringComparer.Ordinal);
        var progress = new OcclDirectedProgress();
        var issues = new List<OcclusionViewIssue>();
        void Visit(OcclDirectedPairResult pair)
        {
            progress.Add(pair);
            foreach (var view in pair.Views)
            {
                if (view.Disposition == "Candidate" && wanted.Contains(view.Id)) views.Add(view.Id, (pair, view));
                else if (view.Disposition is "StationUnassessed" or "AttributionUnassessed")
                    issues.Add(new(view.Id, view.Reason, "geometry"));
            }
        }
        string checkpoint = output + ".resume.work.jsonl";
        foreach (string file in OcclDirectedCheckpoint.Export(root.GetProperty("checkpoint").GetString()!, checkpoint, binding, visit: Visit))
            artifacts.Add(OcclusionCheckReport.Capture(output, file, file == Path.GetFullPath(checkpoint) ? "checkpoint"
                : file.EndsWith(SkyWright.Engine.OcclusionInputs.Suffix, StringComparison.Ordinal) ? "depth-inputs" : "report"));
        artifacts.Add(OcclusionCheckReport.Capture(output, searchPath, "search"));
        var reportFiles = artifacts.Where(a => a.Kind == "report").ToDictionary(a => a.Sha256, a => a.Path, StringComparer.OrdinalIgnoreCase);
        var c = root.GetProperty("coverage");
        var counts = c.GetProperty("counts").Deserialize<Dictionary<string, long>>()!;
        if (progress.Count != c.GetProperty("completedPairs").GetInt64() || progress.CandidateViews != c.GetProperty("candidateViews").GetInt32()
            || progress.Counts.Count != counts.Count || progress.Counts.Any(p => counts.GetValueOrDefault(p.Key, -1) != p.Value))
            throw new InvalidDataException("The search summary differs from its committed checkpoint; restore the complete result.");
        var witnesses = new List<OcclusionWitness>();
        foreach (var value in measured)
        {
            if (!views.TryGetValue(value.ViewId, out var found) || found.p.Id != value.PairId || found.v.Cell != value.Cell)
                throw new InvalidDataException("A measured view does not match its completed pair; rerun the check.");
            var (pair, view) = found;
            if (value.Score?.VisibleHiding == true)
            {
                if (value.ReportSha256 is null || !reportFiles.TryGetValue(value.ReportSha256, out var report))
                    throw new InvalidDataException("A visible witness has no portable report; restore the completed measurement.");
                witnesses.Add(new(view.Id, pair.Plane, pair.Content, view.Worldspace, value.CameraCell ?? view.Cell, view.Eye!, view.LookAt!, view.Fov,
                    view.PlaneMod!, view.ContentMod!, value.Score.InBandPixels, value.Score.NativePixels, OcclusionPixelScore.Policy, report));
            }
            else if (value.Score?.Assessed != true) issues.Add(new(value.ViewId,
                value.Refusal ?? string.Join("; ", value.Score?.Issues ?? new[] { "the view has no valid pixel measurement" })));
        }
        long? Count(string key) => c.GetProperty(key).ValueKind == JsonValueKind.Null ? null : c.GetProperty(key).GetInt64();
        int CountArray(string key) => c.GetProperty(key).ValueKind == JsonValueKind.Null ? 0 : c.GetProperty(key).GetArrayLength();
        // Pairs the content reach left out: those the spatial inventory dropped and those dropped when visited.
        // Unknown until the inventory has been listed, and in a search summary that does not carry the figure.
        long? beyondReach = Count("potentialPairs") is null || !c.TryGetProperty("excludedBoundsPairs", out var listedOut)
            || listedOut.ValueKind != JsonValueKind.Number ? null
            : listedOut.GetInt64() + counts.GetValueOrDefault("excluded-bounds");
        return new(OcclusionCheckReport.CurrentSchema, "held", root.GetProperty("configuration").Deserialize<ConfigurationIdentity>()!,
            targets.ToArray(), OcclTargetScope.Policy, scopeLimits, root.GetProperty("stop").GetString()!, root.GetProperty("phase").GetString()!,
            finished, new(c.GetProperty("recordInventoryKnown").GetBoolean(), Count("potentialPairs"), c.GetProperty("completedPairs").GetInt64(),
                c.GetProperty("counts").TryGetProperty("unassessed", out var unassessed) ? unassessed.GetInt64() : 0,
                Count("notAttempted"), c.GetProperty("geometrySearchFinished").GetBoolean(), c.GetProperty("candidateViews").GetInt32(),
                c.GetProperty("pendingViews").GetInt32(), measured.Length, CountArray("unknownRecords"), CountArray("missingDependencies")),
            elapsed.Elapsed.TotalSeconds, artifacts.Single(a => a.Kind == "checkpoint").Path, witnesses, issues, artifacts, beyondReach);
    }
}
