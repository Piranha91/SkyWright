using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record OcclRenderOptions(string Instance, string Game, string Profile, string? Order, bool ReportOnly = false);
sealed record OcclMeasuredView(string ViewId, string PairId, string Cell, string? Report, string? ReportSha256,
    OcclusionPixelResult? Score, string? SceneDepthSha256, string? Refusal, bool Reused, string? CameraCell = null);

/// <summary>The directed search's child renderer, using the existing worklist, process runner, package identity,
/// report join and pixel owners. It imports only complete immutable reports, even when a later shot is interrupted.</summary>
sealed class OcclDirectedRenderer
{
    const string Policy = "occlprobe/directed-measurement/2";
    readonly OcclRenderOptions options;
    readonly ResolvedConfiguration configuration;
    readonly string folder, logs, renderer, controller, configurationId, packageDigest;
    readonly string rulePath, ruleHash;
    readonly IReadOnlyList<OcclRenderFile> assemblies, plugins;
    readonly AssetInputSnapshot assets;
    readonly Stopwatch elapsed;
    readonly Dictionary<string, OcclMeasuredView> results = new(StringComparer.Ordinal);
    readonly List<ChildResult> children = new();
    int serial;
    internal bool HasMeasurement(string viewId) => results.TryGetValue(viewId, out var view) && view.Reused;
    internal IReadOnlyCollection<OcclMeasuredView> Results => results.Values;
    internal string Identity { get; }
    internal double? FirstVisibleSeconds { get; private set; }
    internal int ChildJobs { get; private set; }
    internal string? Failure { get; private set; }
    internal IReadOnlyList<ChildResult> Children => children;
    internal IReadOnlyCollection<AssetInputSnapshot.Identity> AssetInputs => assets.Identities;

    internal OcclDirectedRenderer(OcclRenderOptions options, ResolvedConfiguration configuration, AssetResolver resolver,
        byte[] ruleBytes, string outputPath, Stopwatch elapsed)
    {
        this.options = options; this.configuration = configuration; this.elapsed = elapsed;
        folder = Path.GetFullPath(outputPath + ".renders"); logs = Path.Combine(folder, "logs");
        if (Directory.Exists(folder)) throw new IOException("The render folder already exists; choose a new output path.");
        Directory.CreateDirectory(logs);
        using var reservation = new FileStream(Path.Combine(folder, ".owner"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var harness = CheckoutLayout.Resolve(CheckoutLayout.Piece.Harness, "build folder");
        renderer = CheckoutLayout.ProgramExe(harness, "viewprobe");
        controller = CheckoutLayout.Resolve(CheckoutLayout.Piece.Runcontrol, "run controller");
        if (!File.Exists(renderer) || !File.Exists(controller))
            throw new IOException("The renderer or run controller is missing; build the complete SkyWright package and retry.");
        var package = Package(); packageDigest = package.Digest;
        assemblies = new[] { "viewprobe.dll", "SkyWright.Engine.dll", "SkyRender.dll" }.Select(name =>
            new OcclRenderFile(name, package.Files.GetValueOrDefault(name)
                ?? throw new InvalidDataException($"The renderer package lacks {name}; rebuild SkyWright and retry."))).ToArray();
        if (!string.Equals(assemblies.Single(a => a.File == "SkyWright.Engine.dll").Sha256,
            ConfigurationIdentity.Sha256File(typeof(OcclusionRule).Assembly.Location), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The renderer and probe use different engine builds; rebuild one complete package and retry.");
        rulePath = Path.Combine(folder, "rule.json"); File.WriteAllBytes(rulePath, ruleBytes); ruleHash = Hash(ruleBytes);
        configurationId = configuration.Identity("load-time", EnablePopulation.BaselineStateName).Fingerprint;
        plugins = configuration.Plugins.Select(p => new OcclRenderFile(p.Name, p.Sha256)).ToArray();
        assets = new(resolver);
        Identity = Policy + ":" + Hash(JsonSerializer.SerializeToUtf8Bytes(new { packageDigest,
            controller = ConfigurationIdentity.Sha256File(Path.ChangeExtension(controller, ".dll")),
            camera = OcclDirectedViews.Policy, band = OcclusionPixelScore.Policy,
            scene = "authored-static-loaded-grid/2", raster = 1200, aspect = 1, msaa = 0, visibilityBudget = 4096,
            bos = "on", state = "load-time", measurement = "selected depth", options.ReportOnly, batching = OcclRenderBatch.Policy }));
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    (string Digest, Dictionary<string, string> Files) Package()
    {
        // ToolIdentity.Package is already the controller's rule. Capture its JSON through ChildRunner,
        // not by scraping a log or duplicating its runtime-file selection and digest algorithm.
        string id = "package-" + serial++;
        var answer = new ChildRunner("occlprobe-render-package", logs, ChildRunner.Now() + 30)
            .Run(new ChildJob(id, new[] { controller, "identity", Path.GetDirectoryName(renderer)! }) { CaptureOutput = true });
        if (answer is not { ExitCode: 0, Stopped: null, StandardOutput: { } json })
            throw new IOException("The renderer package could not be identified; inspect its child log and retry.");
        var doc = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("The package identity is empty; rebuild SkyWright and retry.");
        string? digest = (string?)doc["digest"];
        if ((string?)doc["kind"] != "package" || (string?)doc["state"] != "present"
            || digest is not { Length: 71 } || !digest.StartsWith("folder:", StringComparison.Ordinal)
            || !digest[7..].All(Uri.IsHexDigit) || doc["files"] is not JsonArray files)
            throw new InvalidDataException("The renderer package identity is incomplete; rebuild SkyWright and retry.");
        return (digest, files.ToDictionary(f => (string)f!["path"]!, f => (string)f!["sha256"]!, StringComparer.OrdinalIgnoreCase));
    }

    internal void Measure(IReadOnlyList<OcclDirectedPairResult> pairs, OcclRenderCells cells, OcclusionSnapshot snapshot,
        OcclModelSources models, OcclDirectedCheckpoint checkpoint, OcclDirectedCheckpoint.Saved? saved,
        double deadline, CancellationToken cancellation, bool restoreOnly = false)
    {
        var plans = new Dictionary<string, OcclRenderPlan>(StringComparer.Ordinal);
        var owners = new Dictionary<string, (OcclDirectedPairResult Pair, OcclRenderExpected Expected, byte[] Selection)>(StringComparer.Ordinal);
        foreach (var pair in pairs)
        {
            var candidates = pair.Views.Where(v => v.Disposition == "Candidate" && !results.ContainsKey(v.Id)
                && (!restoreOnly || saved!.Measurements.ContainsKey(v.Id))).ToArray();
            if (candidates.Length == 0) continue;
            var primitive = snapshot.Chains.Version(FormKey.Factory(pair.Plane), null)?.Primitive
                ?? throw new InvalidDataException("The completed candidate lost its plane geometry; start a new search.");
            var content = snapshot.Chains.Version(FormKey.Factory(pair.Content), null);
            if (content?.Base is not { } baseKey || snapshot.Bases.GetValueOrDefault(baseKey)?.Model is not { } mesh)
                throw new InvalidDataException("The completed candidate lost its base model; start a new search.");
            var model = models.Identities.Single(m => m.Mesh == OcclModelSources.PathOf(mesh));
            if (model.Sha256 is null) throw new InvalidDataException("The completed candidate has no model identity; start a new search.");
            var selectionBytes = JsonSerializer.SerializeToUtf8Bytes(new { schema = "occlusion-report-selection/1",
                planes = new[] { pair.Plane }, subjects = new[] { pair.Content } });
            var expected = new OcclRenderExpected(configurationId, ruleHash, Hash(selectionBytes), plugins, assemblies, primitive,
                new(baseKey.ToString(), mesh, model.Sha256, content.Position, content.Rotation, content.Scale));
            foreach (var view in candidates)
            {
                try
                {
                    plans.Add(view.Id, OcclRenderPlan.Create(pair, view, cells));
                    owners.Add(view.Id, (pair, expected, selectionBytes));
                }
                catch (InvalidDataException ex) { results.Add(view.Id, PlanRefusal(pair, view, ex.Message)); }
            }
        }
        void Import(OcclRenderPlan plan, string path, string? wantedHash, bool reused)
        {
            var owner = owners[plan.ViewId];
            var (doc, hash) = OcclRenderEvidence.ReadFile(path, wantedHash);
            var evidence = OcclRenderEvidence.Read(doc, plan, owner.Expected, inputs => assets.Restore(inputs));
            checkpoint.Measurement(new(plan.ViewId, Path.GetFullPath(path), hash));
            results.Add(plan.ViewId, new(plan.ViewId, owner.Pair.Id, plan.AnchorCell, Path.GetFullPath(path), hash, evidence.Score,
                evidence.SceneDepthSha256, null, reused, plan.Cell));
            if (evidence.Score.VisibleHiding && FirstVisibleSeconds is null) FirstVisibleSeconds = elapsed.Elapsed.TotalSeconds;
        }
        foreach (var plan in plans.Values.ToArray())
            if (saved?.Measurements.GetValueOrDefault(plan.ViewId) is { } prior)
            { Import(plan, prior.ReportPath, prior.ReportSha256, reused: true); plans.Remove(plan.ViewId); }
        if (restoreOnly || plans.Count == 0 || cancellation.IsCancellationRequested || ChildRunner.Now() >= deadline) return;
        string batchId = "batch-" + (serial++).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string batch = Path.Combine(folder, batchId);
        Directory.CreateDirectory(batch);
        string selection = Path.Combine(batch, "selection-map.json"), shots = Path.Combine(batch, "views.json"), rendered = Path.Combine(batch, "reports");
        var selections = new Dictionary<long, string>();
        foreach (var plan in plans.Values)
        {
            var owner = owners[plan.ViewId];
            if (selections.ContainsKey(owner.Pair.Ordinal)) continue;
            string file = "pair-" + owner.Pair.Ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-selection.json";
            File.WriteAllBytes(Path.Combine(batch, file), owner.Selection); selections.Add(owner.Pair.Ordinal, file);
        }
        File.WriteAllBytes(selection, JsonSerializer.SerializeToUtf8Bytes(new { schema = "occlusion-report-selection-map/1",
            views = plans.Values.Select(p => new { view = p.ViewId, selection = selections[owners[p.ViewId].Pair.Ordinal],
                sha256 = owners[p.ViewId].Expected.Selection }).ToArray() }));
        WorklistIo.Write(shots, new("Directed occlusion candidates", plans.Values.GroupBy(p => p.Cell)
            .Select(g => new WorklistCell(g.Key, g.Select(p => p.Shot).ToArray())).ToArray(), Probe: "occlprobe"));
        var argv = Arguments(renderer, shots, rendered, selection, rulePath, options, WorldReadSwitch.CacheOption, selectionMap: true);
        var result = new ChildRunner("occlprobe-directed-render", logs, deadline, null, cancellation)
            .Run(new ChildJob("render-" + batchId, argv), echo: true);
        children.Add(result);
        ChildJobs += result.Attempt;
        if (result.Attempt == 0) return;
        if (result.Stopped is not null && result.TreeStopped != true)
            throw new IOException("The renderer's process tree was not confirmed stopped; inspect the child log before continuing.");
        // Each file acquires its final name only after ReportSink.Flush/Move. A later stopped shot cannot erase
        // preceding completed measurements. Malformed/mismatched files are refusals, never successful zeroes.
        bool hasReports = Directory.Exists(rendered);
        Failure ??= ChildFailure(result, hasReports);
        if (!hasReports) return;
        foreach (string path in Directory.EnumerateFiles(rendered, "*-planes.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string? id = null;
            try
            {
                if (new FileInfo(path).Length > 32L * 1024 * 1024) throw new InvalidDataException("A compact render report exceeds its size limit; keep its view unassessed.");
                using (var doc = JsonDocument.Parse(File.ReadAllBytes(path))) id = doc.RootElement.GetProperty("viewLabel").GetString();
                if (id is null || !plans.TryGetValue(id, out var plan) || results.ContainsKey(id))
                    throw new InvalidDataException("The renderer returned an unexpected or repeated view; start a new search.");
                Import(plan, path, null, reused: false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
            {
                if (id is null || !plans.TryGetValue(id, out var plan) || results.ContainsKey(id)) throw;
                results.Add(id, new(id, owners[id].Pair.Id, plan.AnchorCell, path, null, null, null, ex.Message, false, plan.Cell));
            }
        }
        Failure ??= ChildFailure(result, plans.Keys.All(results.ContainsKey));
    }

    internal static OcclMeasuredView PlanRefusal(OcclDirectedPairResult pair, OcclDirectedViewResult view, string reason)
        => new(view.Id, pair.Id, view.Cell, null, null, null, null, reason, false);

    internal static string? ChildFailure(ChildResult result, bool reportsComplete)
    {
        if (result.Attempt == 0 || result.Stopped is not null) return null; // runner's explicit deadline/cancellation owner
        if (result.ExitCode != 0) return $"renderer failed with exit {result.ExitCodeUnsigned?.ToString() ?? "unknown"}; inspect the render child log and retry";
        return reportsComplete ? null : "renderer ended without every requested report; inspect the render child log and retry";
    }

    internal static IReadOnlyList<string> Arguments(string renderer, string shots, string rendered, string selection,
        string rulePath, OcclRenderOptions options, string? cache, bool selectionMap = false)
    {
        var argv = new List<string> { renderer, "--worklist", shots, "--instance", options.Instance, "--game", options.Game,
            "--profile", options.Profile, "--config-identity", "--out", rendered, "--planes-report", "--occlusion-rule", rulePath,
            "--depth-measurement", "--occlusion-band-counts", selectionMap ? "--planes-report-selection-map" : "--planes-report-selection", selection, "--planes-measure-selection",
            // A directed eye can look into the outer loaded cell. The renderer's diagnostic default
            // is only 3x3, which omitted such requested subjects and failed the whole render batch.
            // Use the shared inferred loaded-grid owner; this remains finite static-scene evidence.
            "--ring", RingReach.EdgeRadius.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--size", "1200", "--aspect", "1", "--msaa", "0", "--nav", "off", "--bos", "on", "--visibility-budget", "4096" };
        if (options.ReportOnly) argv.Add("--occlusion-report-only");
        if (options.Order is not null) argv.AddRange(new[] { "--order", options.Order });
        if (cache is not null) argv.AddRange(new[] { "--world-read-cache", cache });
        return argv;
    }

    internal void ConfirmUnchanged()
    {
        var mo2Folders = HarnessTarget.Folders(options.Instance);
        string profileDir = Path.Combine(mo2Folders.ProfilesDir, options.Profile), mods = mo2Folders.ModsDir;
        var current = HarnessOrderCli.Resolve(options.Profile, profileDir, mods, Path.Combine(options.Game, "Data"),
            mo2Folders.OverwriteDir, options.Game, options.Order, null, null);
        if (current.Refused || current.Identity("load-time", EnablePopulation.BaselineStateName).Fingerprint != configurationId)
            throw new IOException("The rendered configuration changed; start a new search with stable inputs.");
        OcclAudit.ConfirmUnchanged(configuration);
        assets.ConfirmUnchanged();
        if (ConfigurationIdentity.Sha256File(rulePath) != ruleHash || Package().Digest != packageDigest)
            throw new IOException("The renderer package or rule changed; rebuild one complete package and start a new search.");
    }
}
