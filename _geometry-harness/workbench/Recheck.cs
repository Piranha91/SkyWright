using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;

namespace Workbench;

/// <summary>One probe run of a re-check: what it wrote, which build made it, how long it took.</summary>
internal sealed record ProbeRun(string Label, string Emit, string BuildDigest, double Seconds, int Exit, string Log);

/// <summary>A re-check's answer for the open conflict row.</summary>
internal sealed record RecheckResult(RowVerdict Row, IReadOnlyList<RowVerdict> New, string Verdict, IReadOnlyList<string> Lines,
                                     string BuildSentence, double WallSeconds, IReadOnlyList<RowVerdict>? Others = null, string? Disabled = null,
                                     string? ContactNote = null, string? Nudged = null, IReadOnlyList<RowVerdict>? ContactNew = null,
                                     RouteArmResult? Route = null, IReadOnlyList<string>? StillTouches = null, string? TouchesWhy = null,
                                     IReadOnlyDictionary<string, RouteArmResult>? RouteEach = null)
{
    /// <summary>What the patch actually changes, read back from the bytes the probes measured (proposal 03 R0, R1).</summary>
    public PatchDelta? Delta { get; init; }
    internal SceneCheck? Scene { get; init; }
    internal string? Refusal => Lines.FirstOrDefault(l => l.Contains("! REFUSED", StringComparison.Ordinal))
        ?? (Verdict.Contains("UNJUDGED", StringComparison.Ordinal) || Verdict.Contains("REFUSED", StringComparison.Ordinal)
            || Verdict.Contains("no verdict line", StringComparison.Ordinal) ? Verdict : null);
    /// <summary>A merged row's re-check (item 34): the sentence for what it holds (<see cref="ClashMerge.Recheck"/>) and,
    /// in the modder's words, what was re-checked ("overlapping objects"); null for a row that holds no other.</summary>
    public string? Held { get; init; }
    public string? Own { get; init; }
    /// <summary>The proof's receipt beside its emits (R1).</summary>
    public string? Receipt { get; init; }
    /// <summary>The proof's coverage counts (R3).</summary>
    public ProofCoverage? Coverage { get; init; }
}

/// <summary>The detector re-run on the touched cell (DESIGN.md section 5, as built in stage 4). The probe that produced the
/// row runs twice on the population of the patch alone (the run engine's <c>population</c>), with the same build: on the arm's order,
/// then on that order with the patch appended, the second with <c>--base</c> the first, so a vanished row carries its
/// re-measured predicate. conflictdiff compares the two; the row's outcome is the frozen rule (<see cref="RecheckRule"/>).
/// The bundle's own emit is never compared with a re-run: its population is the whole plan's, and conflictdiff refuses two
/// populations; and a re-run of another build would read a detector change as the patch's doing (review H2). The probe's
/// command comes from the bundle's own receipt (its adapter: args, population flag, common flags), not from this file.</summary>
internal static class Recheck
{
    internal static readonly Dictionary<string, string> ProbeOfCheck = new()
    {
        [SwitchWords.CheckId] = "stateprobe",
        ["geometry.object-overlap"] = "overlapprobe", ["geometry.placement-contact"] = "contactprobe", ["geometry.fixture-empty-space"] = "contactprobe",
        ["geometry.load-door"] = "doorprobe",
    };

    /// <summary>H2: which build of the probe runs. The bundle's recorded build (by digest, the run engine's package rule) when
    /// a folder holding it is found; else the local build, for BOTH arms, said in the sentence; else refused.</summary>
    internal static (string? Folder, string Digest, string Sentence) ChooseBuild(string probe, string? bundleDigest,
        IEnumerable<string> candidates, string? localFolder, Func<string, string?> digestOf)
    {
        foreach (var c in candidates)
            if (bundleDigest is not null && Directory.Exists(c) && digestOf(c) == bundleDigest)
                return (c, bundleDigest, $"{probe}: the bundle's own build ({Short(bundleDigest)}), found at {c}.");
        if (localFolder is not null && Directory.Exists(localFolder) && digestOf(localFolder) is { } d)
            return (localFolder, d, bundleDigest is null
                ? $"{probe}: the bundle records no build for it; both arms re-run with the local build {Short(d)}."
                : $"{probe}: no folder found holds the bundle's build {Short(bundleDigest)}, so both arms re-run with the local build {Short(d)}; the bundle's own rows are not compared with it.");
        return (null, "", $"{probe}: neither the bundle's build {Short(bundleDigest)} nor a local build is on disk, so the re-check cannot run; build the probe or restore the bundle's.");
    }

    /// <summary>H2's guard: two emits are compared only when one build made both.</summary>
    internal static void SameBuildOrRefuse(ProbeRun a, ProbeRun b)
    {
        if (!string.Equals(a.BuildDigest, b.BuildDigest, StringComparison.Ordinal) || string.IsNullOrEmpty(a.BuildDigest))
            throw new InvalidOperationException($"the {a.Label} and {b.Label} runs were made by different probe builds ({Short(a.BuildDigest)} and {Short(b.BuildDigest)}); a re-check compares one build with itself, so it is refused.");
    }

    static string Short(string? d) => d is null ? "none" : (d.Contains(':') ? d.Split(':', 2)[1] : d)[..Math.Min(12, (d.Contains(':') ? d.Split(':', 2)[1] : d).Length)];

    /// <summary>Compare the two runs: conflictdiff's lines and verdict (a refusal by its gates is the re-check's refusal), then
    /// the row's outcome and every created row by the frozen rule.</summary>
    internal static (RowVerdict Row, IReadOnlyList<RowVerdict> New, string Verdict, List<string> Lines, DifferentialRows.Credited Rows) Compare(ProbeRun unpatched, ProbeRun patched, string rowId, string conflictdiffExe,
        CancellationToken ct = default, FindingRow? selected = null)
    {
        SameBuildOrRefuse(unpatched, patched);
        var psi = RunLogFolder.Start(conflictdiffExe, RunLogFolder.Beside(patched.Emit));   // no log of its own: its run records beside the emits
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        psi.ArgumentList.Add(unpatched.Emit); psi.ArgumentList.Add(patched.Emit);
        var (exit, text) = Run(psi, null, ct);
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        if (exit != 0)
            throw new InvalidOperationException($"conflictdiff refused the comparison (exit {exit}): " + (lines.FirstOrDefault(l => l.Contains("REFUSED") || l.Contains("! ")) ?? lines.LastOrDefault() ?? "no output").Trim());
        var verdict = lines.FirstOrDefault(l => l.TrimStart().StartsWith("verdict :"))?.Trim() ?? "no verdict line";
        var before = ConflictIo.Read(unpatched.Emit);
        var credited = DifferentialRows.Credit(before, ConflictIo.Read(patched.Emit));
        var finding = selected ?? (before.Probe == "stateprobe"
            ? SwitchWords.GroupContacts(BundleConflicts.FindingRowsOf(before, SwitchWords.CheckId, null))
                .FirstOrDefault(f => f.Identity == rowId || f.Conditions.Any(c => c.Identity == rowId || c.SurfaceIdentity == rowId))
            : null);
        var row = finding is null ? RecheckRule.Of(credited, rowId) : RecheckRule.ForFinding(credited, finding);
        return (row, RecheckRule.NewRows(credited), verdict, lines, credited);
    }

    /// <summary>The bundle receipt's adapter for the check on the arm, and the arm's candidate file.</summary>
    internal static (JsonElement Adapter, string Candidate) FromBundle(string bundleDir, string check, string arm)
    {
        var key = new[] { $"{check}__{arm}__arm", $"{check}__{arm}" }.FirstOrDefault(k => File.Exists(Path.Combine(bundleDir, "receipts", k + ".json")))
                  ?? throw new InvalidOperationException($"the bundle has no {check} receipt on arm '{arm}', so the probe's command is not known.");
        using var r = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "receipts", key + ".json")));
        var adapter = r.RootElement.GetProperty("adapter").Clone();
        return (adapter, BundleConflicts.CandidateFile(bundleDir, arm));
    }

    internal static string? BundleDigest(string bundleDir, string probe)
    {
        using var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "plan.json")));
        return plan.RootElement.TryGetProperty("toolIdentity", out var ti) && ti.GetProperty("programs").TryGetProperty("probe:" + probe, out var p)
               && p.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
    }

    internal static string? BundleLocator(string bundleDir, string probe)
    {
        using var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "plan.json")));
        return plan.RootElement.TryGetProperty("toolIdentity", out var ti) && ti.GetProperty("programs").TryGetProperty("probe:" + probe, out var p)
               && p.TryGetProperty("locator", out var d) ? d.GetString() : null;
    }

    /// <summary>The arm's candidate rewritten for the profile the scene was built from (the probes refuse an order whose
    /// BaseProfile differs), and the same with the patch plugin appended and its mod folder at the top of the asset view.</summary>
    internal static (string Unpatched, string Patched) Orders(string candidate, string profile, string patchPlugin, string patchMod, string dir)
    {
        var c = JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
        c["BaseProfile"] = profile;
        c["Name"] = (string?)c["Name"] + " (re-check, unpatched)";
        var un = Path.Combine(dir, "order-unpatched.json");
        File.WriteAllText(un, c.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        c["Name"] = ((string?)c["Name"])!.Replace("unpatched", "with " + patchPlugin);
        c["Plugins"]!.AsArray().Add(patchPlugin);
        if (c["Mods"] is JsonArray mods) mods.Insert(0, patchMod);
        var changes = c["Changes"] as JsonArray ?? new JsonArray();
        changes.Add($"added {patchPlugin} ({patchMod}), written by the workbench");
        c["Changes"] = changes;
        var pa = Path.Combine(dir, "order-patched.json");
        File.WriteAllText(pa, c.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return (un, pa);
    }

    /// <summary>The probe's arguments from the receipt's adapter: its args template with {order}, {emit}, {base}, {out},
    /// {arm} filled ("--base {base}" dropped when there is no base), the population flag, and the common flags.</summary>
    internal static List<string> Args(JsonElement adapter, string order, string emit, string? baseEmit, string outDir, string arm,
                                      string population, string instance, string profile, string game)
    {
        var args = new List<string>();
        var t = adapter.GetProperty("args").EnumerateArray().Select(x => x.GetString()!).ToList();
        for (int i = 0; i < t.Count; i++)
        {
            if (t[i] == "--base" && i + 1 < t.Count && t[i + 1] == "{base}") { if (baseEmit is not null) { args.Add("--base"); args.Add(baseEmit); } i++; continue; }
            args.Add(t[i].Replace("{order}", order).Replace("{emit}", emit).Replace("{base}", baseEmit ?? "").Replace("{out}", outDir).Replace("{arm}", arm));
        }
        if (adapter.TryGetProperty("commonFlags", out var cf) && cf.ValueKind == JsonValueKind.True)
            args.AddRange(new[] { "--instance", instance, "--profile", profile, "--game", game });
        if (adapter.TryGetProperty("populationFlag", out var pf) && pf.GetString() is { Length: > 0 } flag) { args.Add(flag); args.Add(population); }
        return args;
    }

    /// <summary>Run a re-check's program to its end, its run records beside <paramref name="logPath"/>.</summary>
    internal static (int Exit, string Text) Run(string exe, IEnumerable<string> args, string logPath, CancellationToken ct = default)
    {
        var psi = RunLogFolder.Start(exe, RunLogFolder.Beside(logPath));
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Run(psi, logPath, ct);
    }

    /// <summary>Run a prepared command to its end: its exit code and everything it printed.</summary>
    internal static (int Exit, string Text) Run(ProcessStartInfo psi, string? logPath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var exe = psi.FileName; var args = psi.ArgumentList;
        using var p = Process.Start(psi)!;
        // Abort (a nudge's): the running probe is stopped, its process tree with it, and the step says so
        using var stop = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        var text = o.Result + e.Result;
        if (logPath is not null) File.WriteAllText(logPath, "$ " + exe + " " + string.Join(" ", args) + "\n" + text);
        return (p.ExitCode, text);
    }

    /// <summary>A patch folder as an order's Mods entry: its name when it sits directly in the instance's mods folder,
    /// else its full path.</summary>
    internal static string ModsEntry(string patchFolder, string instance)
    {
        var f = SkyWright.Core.OutputFolderPolicy.Full(patchFolder);
        var mods = SkyWright.Core.OutputFolderPolicy.Full(SkyWright.Core.Mo2Instance.Folders(instance).ModsDir);
        return string.Equals(Path.GetDirectoryName(f), mods, StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(f) : f;
    }

    /// <summary>The one folder under <paramref name="patchRoot"/> holding <paramref name="plugin"/>, by its full path; the
    /// re-check needs exactly one.</summary>
    internal static string PatchFolder(string patchRoot, string plugin)
    {
        var holders = Directory.Exists(patchRoot) ? Directory.EnumerateDirectories(patchRoot).Where(d => File.Exists(Path.Combine(d, plugin))).ToList() : new List<string>();
        if (holders.Count != 1)
            throw new InvalidOperationException($"{holders.Count} folders in '{patchRoot}' hold {plugin}, so the re-check cannot tell which one the write made; it needs exactly one.");
        return SkyWright.Core.OutputFolderPolicy.Full(holders[0]);
    }

    /// <summary>The whole re-check, off the UI thread. <paramref name="say"/> gets one line per step.</summary>
    internal static RecheckResult RunAll(string bundleDir, string arm, ConflictRow row, string patchPlugin, string patchFolder,
        string instance, string profile, string game, string workDir, RunEngine engine, string conflictdiffExe,
        IEnumerable<string> buildDirs, string? localProbesRoot, Action<string> say, IReadOnlyList<string>? disabled = null,
        IReadOnlyList<string>? moved = null, CancellationToken ct = default,
        IReadOnlyList<(string Key, SkyWright.Engine.Vec3 Home, SkyWright.Engine.Vec3 At)>? routeAt = null, Action<string>? armReported = null,
        bool batch = false, IReadOnlyList<RequestedEdit>? asked = null, RecheckPairReuse? pairReuse = null,
        IReadOnlyList<RecheckPairReuse.Receipt>? scanPairs = null)
    {
        var clock = Stopwatch.StartNew();
        pairReuse ??= new RecheckPairReuse();
        bool reusePairs = Environment.GetEnvironmentVariable("WB_RECHECK_PAIR_REUSE") != "0";
        if (reusePairs && scanPairs is not null) foreach (var receipt in scanPairs) pairReuse.Offer(receipt);
        var pairJobs = new List<RecheckPairReuse.Job>();
        Directory.CreateDirectory(workDir);
        if (!ProbeOfCheck.TryGetValue(row.CheckId, out var probe)) throw new InvalidOperationException($"a {row.CheckId} row has no probe re-run here.");
        var (adapter, candidate) = FromBundle(bundleDir, row.CheckId, arm);

        var pluginPath = Path.Combine(patchFolder, patchPlugin);
        if (!File.Exists(pluginPath)) throw new InvalidOperationException($"the patch {patchPlugin} is not in '{patchFolder}'; write the patch first.");
        // the probes' view entry for the patch: its folder's name when it is a mod folder of the instance, else its full path (D1 a)
        var patchMod = ModsEntry(patchFolder, instance);
        var population = Path.Combine(workDir, "population.json");
        var (pe, pt) = Run(engine.Population(pluginPath, patchMod, instance, population), Path.Combine(workDir, "population.log"), ct);
        if (pe != 0) throw new InvalidOperationException($"{engine.Controller} population refused the patch: " + pt.Trim());
        say(pt.Trim());

        var (unOrder, paOrder) = Orders(candidate, profile, patchPlugin, patchMod, workDir);
        // Rebuild the switch map independently on each order. The selected issue owns the list of original conditions.
        string? switchBuild = null;
        void StateInputs(List<string> args, string order, string label, string? baseEmit)
        {
            if (row.SwitchFinding is not { Conditions.Count: > 0 } selected)
                throw new InvalidOperationException("The open issue has no saved switch conditions.");
            const string name = "switchprobe";
            var candidates = buildDirs.Select(d => Path.Combine(d, name)).ToList();
            if (BundleLocator(bundleDir, name) is { } loc) candidates.Add(loc);
            var local = localProbesRoot is null ? null : HarnessShared.CheckoutLayout.ProgramFolder(localProbesRoot, name);
            var (folder, digest, explanation) = ChooseBuild(name, BundleDigest(bundleDir, name), candidates, local, f => engine.PackageDigest(f, workDir));
            if (folder is null || string.IsNullOrEmpty(digest)) throw new InvalidOperationException(explanation);
            if (switchBuild != null && switchBuild != digest) throw new InvalidOperationException("The switch reader changed between measurements.");
            switchBuild = digest;
            say(explanation);
            var map = Path.Combine(workDir, label + ".switches.json");
            var log = Path.Combine(workDir, label + ".switches.log");
            var (exit, _) = Run(Path.Combine(folder, name + ".exe"),
                ["--instance", instance, "--profile", profile, "--game", game, "--order", order, "--json", map], log, ct);
            if (exit != 0 || !File.Exists(map) || engine.PackageDigest(folder, workDir) != digest)
                throw new InvalidOperationException($"Could not verify the switches in the {label} load order. See {log}.");
            int i = args.IndexOf("{switchMap}");
            if (i < 0) args.AddRange(["--switch-map", map]);
            else args[i] = map;
            foreach (var state in selected.Conditions.Select(c => c.Kind.Split('@')[1]).Distinct(StringComparer.Ordinal))
                args.AddRange(["--state", state]);
            if (baseEmit != null && !args.Contains("--base")) args.AddRange(["--base", baseEmit]);
            using var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "plan.json")));
            if (plan.RootElement.TryGetProperty("inputs", out var inputs) && inputs.TryGetProperty("primitiveSolidity", out var table)
                && table.TryGetProperty("given", out var given) && given.ValueKind == JsonValueKind.True)
            {
                var file = Path.Combine(bundleDir, "inputs", "primitive-solidity.json");
                // Old bundles retained only the digest. An identical installed copy can supply their bytes.
                if (!File.Exists(file))
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "manifest.json")));
                    if (!manifest.RootElement.TryGetProperty("primitiveSolidity", out _))
                        file = Path.Combine(AppContext.BaseDirectory, "Data", "primitive-solidity.json");
                }
                if (!File.Exists(file) || !RecheckDelta.Sha256Of(file).Equals(table.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The saved marker measurements are missing or have changed. Scan again before checking this repair.");
                args.AddRange(["--primitive-solidity", file]);
            }
        }
        // one probe, both arms, one build (H2): its emits and the sentence naming the build
        (ProbeRun Un, ProbeRun Pa, string Build) Arms(string probe, JsonElement adapter, string prefix)
        {
            var bundleDigest = BundleDigest(bundleDir, probe);
            var candidates = buildDirs.Select(d => Path.Combine(d, probe)).ToList();
            if (BundleLocator(bundleDir, probe) is { } loc) candidates.Add(loc);
            var local = localProbesRoot is null ? null : HarnessShared.CheckoutLayout.ProgramFolder(localProbesRoot, probe);
            var (folder, digest, buildSentence) = ChooseBuild(probe, bundleDigest, candidates, local, f => engine.PackageDigest(f, workDir));
            say(buildSentence);
            if (folder is null) throw new InvalidOperationException(buildSentence);
            var exe = Path.Combine(folder, probe + ".exe");
            ProbeRun Go(string label, string order, string? baseEmit)
            {
                var emit = Path.Combine(workDir, $"{prefix}{label}.json");
                var args = Args(adapter, order, emit, baseEmit, workDir, label, population, instance, profile, game);
                if (probe == "stateprobe") StateInputs(args, order, label, baseEmit);
                var pairJob = reusePairs ? pairReuse.Prepare(probe, folder, local, digest ?? "", workDir, args) : null;
                if (pairJob is not null)
                {
                    pairJobs.Add(pairJob);
                    say($"geometry reuse for {probe} {label}: {pairJob.Inputs.Count} verified pair-result file(s); the current population and attribution are still evaluated");
                }
                var sw = Stopwatch.StartNew();
                var (x, _) = Run(exe, args, Path.Combine(workDir, $"{prefix}{label}.log"), ct);
                sw.Stop();
                say(FormattableString.Invariant($"{probe} {label}: exit {x}, {sw.Elapsed.TotalSeconds:0.0} s"));
                if (x != 0 || !File.Exists(emit)) throw new InvalidOperationException($"{probe} {label} exited {x} without an emit; see {Path.Combine(workDir, prefix + label + ".log")}.");
                // The build that made it, read again after the run: a folder rebuilt mid-run is not the build chosen.
                var after = engine.PackageDigest(folder, workDir) ?? "";
                RecheckPairReuse.VerifyInputs(pairJob);
                pairReuse.Complete(pairJob, x, after);
                return new ProbeRun(label, emit, after, sw.Elapsed.TotalSeconds, x, Path.Combine(workDir, $"{prefix}{label}.log"));
            }
            var u = Go("unpatched", unOrder, null);
            return (u, Go("patched", paOrder, u.Emit), buildSentence);
        }
        var (un, pa, buildSentence) = Arms(probe, adapter, "");
        // R0, R1: the patch read back from its bytes against the winners of the load order the probe measured, and both runs bound
        // to those bytes; the request is checked against it, never taken as the delta
        var unFile = RecheckSnapshot.Emit(un.Emit); var paFile = RecheckSnapshot.Emit(pa.Emit);
        var delta = RecheckDelta.Read(pluginPath, RecheckSnapshot.OrderPaths(unFile));
        if (RecheckSnapshot.Unbound(unFile, paFile, delta, population) is { } unbound) throw new InvalidOperationException(unbound);
        var receipts = new List<ArmReceipt> { RecheckSnapshot.Arm(un, unFile, probe), RecheckSnapshot.Arm(pa, paFile, probe) };
        say($"the patch read back: {delta.Class}; {delta.Refs.Count(r => r.Kind != PatchChange.Unchanged)} changed reference(s), {delta.Containers.Count} parent record(s) carried"
            + (delta.Other.Count > 0 ? $", {delta.Other.Count} other record(s)" : "") + (delta.Navmesh.Count > 0 ? $", of them {delta.Navmesh.Count} navmesh record(s), which this proof does not judge" : "")
            + $" ({delta.Plugin} {delta.Sha256[..12]})");
        if (asked is not null && RecheckDelta.Against(delta, asked) is { Exact: false } off && (off.Missing.Count + off.Displaced.Count > 0 || batch))
            throw new InvalidOperationException(off.Sentence);
        var (rv, news, verdict, lines, primary) = Compare(un, pa, row.Identity, conflictdiffExe, ct, row.SwitchFinding);
        File.WriteAllLines(Path.Combine(workDir, "conflictdiff.txt"), lines);
        armReported?.Invoke("probe");
        // contactprobe's two runs: bound to the same patch bytes, and to the load order the row probe measured
        void Bind(ProbeRun cu, ProbeRun cp)
        {
            var cuFile = RecheckSnapshot.Emit(cu.Emit); var cpFile = RecheckSnapshot.Emit(cp.Emit);
            if ((RecheckSnapshot.Unbound(cuFile, cpFile, delta, population) ?? RecheckSnapshot.SameSnapshot(unFile, cuFile)) is { } why) throw new InvalidOperationException(why);
            receipts.Add(RecheckSnapshot.Arm(cu, cuFile, "contactprobe")); receipts.Add(RecheckSnapshot.Arm(cp, cpFile, "contactprobe"));
        }
        // R1: the patch is the bytes every arm measured until the proof's end, and the receipt says what was measured
        RecheckResult Finish(RecheckResult r, string? routeNote)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var job in pairJobs) RecheckPairReuse.VerifyInputs(job);
            var now = RecheckDelta.Sha256Of(pluginPath);
            if (!string.Equals(now, delta.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{patchPlugin} changed while it was proved (content {delta.Sha256[..12]} read back, {now[..12]} now), so the proof is not of the patch on disk; prove again.");
            var coverage = new ProofCoverage(receipts.Count, 0, receipts.Sum(a => a.Unjudged),
                "no baseline was reused: a probe's population identity names the patch's own bytes, so a baseline measured for another patch is another population")
                { Lost = RecheckSnapshot.Lost(receipts) };
            // R3: an arm that judged less under the patch measured only part of what the patch changed. A proof a nudge words
            // (asked) is refused; a re-check after a commit keeps its rows and its words withhold "resolved" (LostWords)
            if (LostRefusal(asked is not null, coverage, workDir) is { } no) throw new InvalidOperationException(no);
            var routeReceipts = (r.Route?.Receipts ?? Array.Empty<ArmReceipt>()).Concat(
                r.RouteEach?.Values.SelectMany(v => v.Receipts) ?? Enumerable.Empty<ArmReceipt>()).DistinctBy(a => a.Emit).ToArray();
            var path = RecheckSnapshot.WriteReceipt(workDir, delta, unFile, receipts, routeNote, coverage, routeReceipts);
            return r with { Delta = delta, Receipt = path, Coverage = coverage };
        }
        var result = new RecheckResult(rv, news, verdict, lines, buildSentence, clock.Elapsed.TotalSeconds);
        if (disabled is not { Count: > 0 } && moved is not { Count: > 0 })
            return Finish(result, null);

        var edits = SceneEdits.From(delta, moved, disabled, routeAt);
        var added = edits.Moves.Except(moved ?? [], StringComparer.OrdinalIgnoreCase).ToList();
        if (added.Count > 0)
            say($"the patch also moves {string.Join(", ", added)}. The checks include these changes too.");
        string? contactNote = null;
        DifferentialRows.Credited? Support(IReadOnlyList<string> keys)
        {
            var (adapter, why) = ContactArm(bundleDir, arm, keys);
            if (why is not null) { contactNote = why; say(why); return null; }
            var (cu, cp, cbuild) = Arms("contactprobe", adapter!.Value, "contact-");
            Bind(cu, cp);
            var (_, _, cverdict, clines, contact) = Compare(cu, cp, row.Identity, conflictdiffExe, ct);
            File.WriteAllLines(Path.Combine(workDir, "contact-conflictdiff.txt"), clines);
            buildSentence += " " + cbuild;
            verdict += "; contactprobe " + cverdict;
            lines.AddRange(clines.Where(l => l.Contains("! REFUSED", StringComparison.Ordinal)).Select(l => "contactprobe " + l.Trim()));
            return contact;
        }
        IReadOnlyDictionary<string, RouteArmResult> Routes(IReadOnlyList<string> keys)
        {
            armReported?.Invoke("contact");
            if (batch || keys.Count > 1 || edits.Disables.Count > 0)
                return RouteArmBatch(bundleDir, arm, keys, edits.Places, unOrder, paOrder, instance, profile, game, workDir,
                    engine, localProbesRoot, say, ct, unFile.Configuration!, paFile.Configuration!);
            var one = RouteArmAll(bundleDir, arm, keys, edits.Places, unOrder, paOrder, instance, profile, game, workDir,
                engine, buildDirs, localProbesRoot, say, ct, unFile.Configuration!, paFile.Configuration!);
            return new Dictionary<string, RouteArmResult>(StringComparer.OrdinalIgnoreCase) { [keys.Single()] = one };
        }
        result = edits.Check(result, primary, row.CheckId == "geometry.placement-contact", Support, Routes, ct,
            checksOverlap: row.CheckId == "geometry.object-overlap");
        var route = result.Route!;
        if (route.Word != "not run") buildSentence += " blockprobe: one build for both arms.";
        say(FormattableString.Invariant($"route cut: {route.Word}: {route.Sentence} ({route.Seconds:0.0} s)"));
        armReported?.Invoke("route");

        // Check each move against its own old pairs. A crossing between two movers must not disappear
        // from the proof just because both keys would be removed from the list of neighbours.
        var touches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? touchesWhy = null;
        foreach (var key in edits.Moves)
        {
            ct.ThrowIfCancellationRequested();
            var trial = TrialRecheck.ForMove(result, primary, un.Emit, pa.Emit, key, [rv.Id], "");
            touchesWhy ??= NudgeProofRule.NotThereBefore(trial);
            foreach (var id in trial.OthersOfRef.Where(o => o.Word != "resolved").Select(o => o.Id).Concat(trial.StillHolding))
                if (NudgeProofRule.PairOf(id) is { } pair)
                    foreach (var k in pair.Split('|').Where(k => !k.Equals(key, StringComparison.OrdinalIgnoreCase))) touches.Add(k);
        }
        return Finish(result with { Verdict = verdict, BuildSentence = buildSentence, ContactNote = contactNote,
                WallSeconds = clock.Elapsed.TotalSeconds, StillTouches = touches.ToList(), TouchesWhy = touchesWhy },
            route.Word == "not run" ? null : route.Word == "not confirmed"
                ? "route inputs or verdicts were not fully confirmed; see the route result and available routeArms receipts"
                : "route receipts bind configuration, requested positions, consumed assets and one build; route verdict comparison judges lost coverage per reference");
    }

    /// <summary>For each nudged object, where the load order places it and where the session shows it now (the staged or written
    /// place): the two places the route arm judges it at. An object not drawn is left out (its arm then says so).</summary>
    internal static IReadOnlyList<(string Key, SkyWright.Engine.Vec3 Home, SkyWright.Engine.Vec3 At)> RouteTargets(EditSession s, IReadOnlyList<string> keys)
        => keys.Where(k => Mutagen.Bethesda.Plugins.FormKey.TryFactory(k, out var fk) && s.IsDrawn(fk))
               .Select(k => { var fk = Mutagen.Bethesda.Plugins.FormKey.Factory(k); return (k, ViewProbe.RefPlacementEdit.BakedPose(s.RefOf(fk).Ref).Position, s.Current(fk).Position); })
               .ToList();

    /// <summary>The route-cut arm for a nudge: the bundle's receipt for that check on the arm, or, when the scan did not include
    /// it, the one sentence the words say instead.</summary>
    internal static string? RouteArmMissing(string bundleDir, string arm)
    {
        try { FromBundle(bundleDir, "geometry.route-cut", arm); return null; }
        catch (InvalidOperationException) { return RouteCutProof.NotInScan; }
    }

    static string Place(SkyWright.Engine.Vec3 v) => FormattableString.Invariant($"{v.X:R},{v.Y:R},{v.Z:R}");

    /// <summary>The third arm over every nudged object: blockprobe <c>--near</c> on the unpatched order (the object at its load-order
    /// place, also judged at the nudged place) and on the patched order (the other way round), so both runs judge the same set;
    /// one build for both; the first word that is not "held" is the arm's.</summary>
    internal static RouteArmResult RouteArmAll(string bundleDir, string arm, IReadOnlyList<string> moved,
        IReadOnlyList<(string Key, SkyWright.Engine.Vec3 Home, SkyWright.Engine.Vec3 At)>? at, string unOrder, string paOrder,
        string instance, string profile, string game, string workDir, RunEngine engine, IEnumerable<string> buildDirs, string? localProbesRoot,
        Action<string> say, CancellationToken ct, ConfigurationIdentity expectedUn, ConfigurationIdentity expectedPa)
    {
        if (RouteArmMissing(bundleDir, arm) is { } missing) return new("not run", missing, Array.Empty<string>());
        var clock = Stopwatch.StartNew();
        // The local build for both runs: the arm needs --near and the Judged list, which a scan's own (older) build may lack, and
        // it compares its two runs with each other, never with the bundle's rows, so the bundle's build is not needed (H2 holds).
        var local = localProbesRoot is null ? null : HarnessShared.CheckoutLayout.ProgramFolder(localProbesRoot, "blockprobe");
        string? digest = local is not null && Directory.Exists(local) ? engine.PackageDigest(local, workDir) : null;
        if (local is null || digest is null)
            return new("not confirmed", "walking routes could not be checked: blockprobe is not built here; build SkyWright (scripts\\build.ps1)", Array.Empty<string>(), clock.Elapsed.TotalSeconds);
        var folder = local;
        say($"blockprobe: the local build {Short(digest)} for both runs (the route arm compares its own two runs; the scan's build is not used)");
        var exe = Path.Combine(folder, "blockprobe.exe");
        var held = new List<RouteArmResult>();
        var routeReceipts = new List<ArmReceipt>();
        foreach (var key in moved)
        {
            ct.ThrowIfCancellationRequested();
            var t = at?.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
            if (t is not { Key: not null } place)
                return new("not confirmed", $"walking routes could not be checked: where {key} stands was not known to the re-check", Array.Empty<string>(), clock.Elapsed.TotalSeconds);
            var origin = Mutagen.Bethesda.Plugins.FormKey.Factory(key).ModKey.FileName.String;
            var tag = "route-" + string.Concat(key.Split(':')[0].Where(char.IsLetterOrDigit));
            (int Exit, string Rows, string Log, double Seconds) Go(string label, string order, SkyWright.Engine.Vec3 also)
            {
                var rows = Path.Combine(workDir, $"{tag}-{label}.route-cut-rows.json");
                var log = Path.Combine(workDir, $"{tag}-{label}.log");
                var psi = RunLogFolder.Start(exe, RunLogFolder.Beside(log));
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                foreach (var a in new[] { "--order", order, origin, "--near", key, "--also-at", Place(also), "--rows", rows }) psi.ArgumentList.Add(a);
                // blockprobe reads the instance, profile and game from the environment (it takes no --instance)
                psi.Environment["SKYWRIGHT_MO2_INSTANCE"] = instance; psi.Environment["SKYWRIGHT_MO2_PROFILE"] = profile; psi.Environment["SKYWRIGHT_GAME_PATH"] = game;
                var sw = Stopwatch.StartNew();
                var (x, _) = Run(psi, log, ct);
                say(FormattableString.Invariant($"blockprobe {label} (near {key}): exit {x}, {sw.Elapsed.TotalSeconds:0.0} s"));
                return (x, rows, log, sw.Elapsed.TotalSeconds);
            }
            var u = Go("unpatched", unOrder, place.At);
            var p = Go("patched", paOrder, place.Home);
            foreach (var (x, rows, log, _) in new[] { u, p })
                if (x != 0 || !File.Exists(rows))
                    return new("not confirmed", $"walking routes could not be checked: blockprobe exited {x} without its rows; see {log}", Array.Empty<string>(), clock.Elapsed.TotalSeconds);
            if (engine.PackageDigest(folder, workDir) is not { } after || after != digest)
                return new("not confirmed", "walking routes could not be checked: the blockprobe build changed between its two runs", Array.Empty<string>(), clock.Elapsed.TotalSeconds);
            RouteCutQuestion Question(SkyWright.Engine.Vec3 pos) => RouteCutQuestion.ForProof(new[] { origin },
                new[] { new RouteCutNear(key, new[] { new[] { pos.X, pos.Y, pos.Z } }) }, false);
            var ur = ReadBoundRoute(u.Rows, unOrder, Question(place.At), expectedUn, instance, profile, game, ct);
            var pr = ReadBoundRoute(p.Rows, paOrder, Question(place.Home), expectedPa, instance, profile, game, ct);
            if (ur.Refused is null) routeReceipts.Add(RouteCutProof.Receipt(ur, tag + "-unpatched", digest));
            if (pr.Refused is null) routeReceipts.Add(RouteCutProof.Receipt(pr, tag + "-patched", digest));
            var r = RouteCutProof.Judge(ur, pr, key);
            if (r.Word != "held") return r with { Seconds = clock.Elapsed.TotalSeconds, Receipts = routeReceipts.ToArray() };
            held.Add(r);
        }
        return RouteCutProof.HeldTogether(held, string.Join("; ", held.Select(r => r.Sentence)), clock.Elapsed.TotalSeconds, routeReceipts.ToArray());
    }

    /// <summary>Gate D: the route arm of a batch: one blockprobe <c>--near-file</c> run on the unpatched order (each moved object also
    /// at its batch place) and one on the patched order (each also at its load-order place), so both judge the same set; each moved
    /// object's word is read from the two lists over the references its own window admitted (<see cref="RouteCutProof.JudgeOf"/>).
    /// A run that fails gives every object "not confirmed".</summary>
    internal static IReadOnlyDictionary<string, RouteArmResult> RouteArmBatch(string bundleDir, string arm, IReadOnlyList<string> moved,
        IReadOnlyList<(string Key, SkyWright.Engine.Vec3 Home, SkyWright.Engine.Vec3 At)>? at, string unOrder, string paOrder,
        string instance, string profile, string game, string workDir, RunEngine engine, string? localProbesRoot, Action<string> say, CancellationToken ct,
        ConfigurationIdentity expectedUn, ConfigurationIdentity expectedPa)
    {
        Dictionary<string, RouteArmResult> All(RouteArmResult r) => moved.ToDictionary(k => k, _ => r, StringComparer.OrdinalIgnoreCase);
        if (RouteArmMissing(bundleDir, arm) is { } missing) return All(new("not run", missing, Array.Empty<string>()));
        var clock = Stopwatch.StartNew();
        var local = localProbesRoot is null ? null : HarnessShared.CheckoutLayout.ProgramFolder(localProbesRoot, "blockprobe");
        string? digest = local is not null && Directory.Exists(local) ? engine.PackageDigest(local, workDir) : null;
        if (local is null || digest is null)
            return All(new("not confirmed", "walking routes could not be checked: blockprobe is not built here; build SkyWright (scripts\\build.ps1)", Array.Empty<string>(), clock.Elapsed.TotalSeconds));
        foreach (var k in moved)
            if (at?.FirstOrDefault(x => string.Equals(x.Key, k, StringComparison.OrdinalIgnoreCase)) is not { Key: not null })
                return All(new("not confirmed", $"walking routes could not be checked: where {k} stands was not known to the re-check", Array.Empty<string>(), clock.Elapsed.TotalSeconds));
        var places = moved.Select(k => at!.First(x => string.Equals(x.Key, k, StringComparison.OrdinalIgnoreCase))).ToList();
        var targets = moved.Select(k => Mutagen.Bethesda.Plugins.FormKey.Factory(k).ModKey.FileName.String).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var exe = Path.Combine(local, "blockprobe.exe");
        say($"blockprobe: the local build {Short(digest)} for both runs, one run each for {moved.Count} edited object(s) (--near-file)");
        (int Exit, string Rows, string Log) Go(string label, string order, bool atBatch)
        {
            var file = Path.Combine(workDir, $"route-batch-{label}.near.json");
            File.WriteAllText(file, JsonSerializer.Serialize(places.Select(p => new { key = p.Key, alsoAt = new[] { atBatch ? new[] { p.At.X, p.At.Y, p.At.Z } : new[] { p.Home.X, p.Home.Y, p.Home.Z } } })));
            var rows = Path.Combine(workDir, $"route-batch-{label}.route-cut-rows.json");
            var log = Path.Combine(workDir, $"route-batch-{label}.log");
            var psi = RunLogFolder.Start(exe, RunLogFolder.Beside(log));
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            foreach (var a in new[] { "--order", order }.Concat(targets).Concat(new[] { "--near-file", file, "--rows", rows })) psi.ArgumentList.Add(a);
            psi.Environment["SKYWRIGHT_MO2_INSTANCE"] = instance; psi.Environment["SKYWRIGHT_MO2_PROFILE"] = profile; psi.Environment["SKYWRIGHT_GAME_PATH"] = game;
            var sw = Stopwatch.StartNew();
            var (x, _) = Run(psi, log, ct);
            say(FormattableString.Invariant($"blockprobe {label} (near {moved.Count} edited object(s)): exit {x}, {sw.Elapsed.TotalSeconds:0.0} s"));
            return (x, rows, log);
        }
        var u = Go("unpatched", unOrder, atBatch: true);
        var p = Go("patched", paOrder, atBatch: false);
        foreach (var (x, rows, log) in new[] { u, p })
            if (x != 0 || !File.Exists(rows))
                return All(new("not confirmed", $"walking routes could not be checked: blockprobe exited {x} without its rows; see {log}", Array.Empty<string>(), clock.Elapsed.TotalSeconds));
        if (engine.PackageDigest(local, workDir) is not { } after || after != digest)
            return All(new("not confirmed", "walking routes could not be checked: the blockprobe build changed between its two runs", Array.Empty<string>(), clock.Elapsed.TotalSeconds));
        RouteCutQuestion Question(bool atBatch) => RouteCutQuestion.ForProof(targets, places.Select(p =>
        {
            var pos = atBatch ? p.At : p.Home;
            return new RouteCutNear(p.Key, new[] { new[] { pos.X, pos.Y, pos.Z } });
        }).ToArray(), true);
        var ur = ReadBoundRoute(u.Rows, unOrder, Question(true), expectedUn, instance, profile, game, ct);
        var pr = ReadBoundRoute(p.Rows, paOrder, Question(false), expectedPa, instance, profile, game, ct);
        var routeReceipts = new List<ArmReceipt>();
        if (ur.Refused is null) routeReceipts.Add(RouteCutProof.Receipt(ur, "batch-unpatched", digest));
        if (pr.Refused is null) routeReceipts.Add(RouteCutProof.Receipt(pr, "batch-patched", digest));
        var all = moved.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return moved.ToDictionary(k => k, k => RouteCutProof.JudgeOf(ur, pr, k, all) with
            { Seconds = clock.Elapsed.TotalSeconds, Receipts = routeReceipts.ToArray() }, StringComparer.OrdinalIgnoreCase);
    }

    internal static RouteRun ReadBoundRoute(string rows, string order, RouteCutQuestion question, ConfigurationIdentity expected,
        string instance, string profile, string game, CancellationToken ct)
    {
        var run = RouteCutProof.Bind(RouteCutProof.Read(rows), expected, question);
        if (run.Refused is not null) return run;
        try
        {
            ct.ThrowIfCancellationRequested();
            var mo2Folders = SkyWright.Core.Mo2Instance.Folders(instance);
            string mods = mo2Folders.ModsDir, data = Path.Combine(game, "Data"), overwrite = mo2Folders.OverwriteDir;
            var current = HarnessOrderCli.Resolve(profile, Path.Combine(mo2Folders.ProfilesDir, profile), mods, data, overwrite, game, order, null, null);
            if (current.Refused) return run with { Refused = current.RefusedReason };
            var actual = run.Inputs!.Configuration;
            run = RouteCutProof.Bind(run, current.Identity(actual.Population, actual.State), question);
            if (run.Refused is not null) return run;
            RouteCutInputs.ConfirmFiles(actual);
            using var assets = SkyWright.Core.AssetResolver.Build(overwrite, mods, data, current.EnabledMods, current.Archives.Archives);
            new SkyWright.Engine.AssetInputSnapshot(assets).Restore(run.Inputs!.Assets, ct);
            return run;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return run with { Refused = "the route inputs could not be revalidated: " + ex.Message }; }
    }

    /// <summary>The placement-contact arm a disable's re-check adds: the bundle's receipt for that check, or, when the scan
    /// did not include it, no adapter and the one sentence the re-check says instead.</summary>
    internal static (JsonElement? Adapter, string? Why) ContactArm(string bundleDir, string arm, IReadOnlyList<string> disabled)
    {
        try { return (FromBundle(bundleDir, "geometry.placement-contact", arm).Adapter, null); }
        catch (InvalidOperationException)
        {
            return (null, $"what rested on {string.Join(", ", disabled)} was not judged, because this scan did not include placement contact; "
                          + "scan again with the placement-contact check ticked to have it judged.");
        }
    }

    /// <summary>The banner while a re-check runs: what runs, in the modder's words; for a nudge, all three of its arms (the
    /// conflict's own probe, placement contact and walking routes when the scan included the route-cut check).</summary>
    internal static string RunningBanner(string kind, string plugin, bool disabled, bool nudged, bool routeInScan)
        => $"Rechecking {FindingWords.KindTitle(kind)} in this cell with and without {plugin}."
           + (disabled && nudged ? " Checking support and walking paths near the moved and disabled objects."
              : disabled ? " Checking support and nearby walking paths."
              : nudged ? " Checking object support" + (routeInScan ? " and nearby walking routes." : ". The original scan did not check walking routes.")
              : "");

    /// <summary>Which clash a re-check was of, by its two objects: the banner can come after the modder has opened another
    /// row, and a row's number is its place in its section, which no banner repeats (correction 7).</summary>
    static string Which(RecheckResult r, Func<string, string> nameOf) =>
        NudgeProofRule.PairOf(r.Row.Id) is { } p ? "the clash of " + string.Join(" and ", p.Split('|').Select(nameOf)) : "the open clash";

    /// <summary>The banner a finished re-check says: the open row's word, and for a disable every other row naming a
    /// disabled object and, beside the word, the sentence when what rested on it was not judged.</summary>
    internal static string Banner(RecheckResult r, Func<string, string>? nameOf = null)
    {
        if (r.Scene is { Edits.Disables.Count: > 0 } scene)
        {
            var describe = scene.Describe(nameOf ?? (k => k));
            var outcome = NudgeOutcome(r);
            if (scene.Incomplete is not null || scene.Findings.Count > 0 || r.Route?.Word == "cut")
                return $"The changes need attention. {describe}";
            string otherRows = r.Others is { Count: > 0 } rows
                ? $" Other findings for the disabled objects include {string.Join(", ", rows.GroupBy(x => x.Word).Select(g => $"{g.Count()} {g.Key}"))}." : "";
            return $"Re-check of {Which(r, nameOf ?? (k => k))} — {outcome.TrimEnd('.')}. {describe}" + otherRows + (r.Held is { } held ? " " + held : "");
        }
        if (r.Nudged is not null) return NudgeBanner(r, nameOf ?? (k => k));
        string what = r.Disabled is not null ? $"the disabled object(s) {r.Disabled}" : r.Nudged is not null ? $"the nudged object(s) {r.Nudged}" : "the moved reference";
        var created = r.New.Concat(r.ContactNew ?? Array.Empty<RowVerdict>()).ToList();
        string news = created.Count == 0 ? $"no new conflict involving {what}" : $"{created.Count} new conflict(s) involving {what}: " + string.Join("; ", created.Select(n => n.Id));
        string said = ClashMerge.Said(r.Row.Word, r.Own);
        string word = r.ContactNote is { } note ? $"{said} as an overlap, but {note}" : said;
        // the same predicate NudgeBanner and NudgeOutcome use: a merged row's "resolved where re-checked" loses it too
        if (ClashMerge.ResolvedHere(r.Row.Word) && LostWords(r) is { } lost) word += $", but {lost}, so it is not called resolved";
        // R5: the properties proved, stated: an overlap re-check says nothing about navigation over a navmesh the patch changes
        if (r.Delta is { Navmesh.Count: > 0 } nd) word += $" (the patch also changes {nd.Navmesh.Count} navmesh record(s), which this re-check does not judge; navigation is not shown sound by it)";
        if (r.Others is { Count: > 0 } others)
            news += $". The {others.Count} other row(s) naming them: " + string.Join(", ", others.GroupBy(o => o.Word).Select(g => $"{g.Count()} {g.Key}"));
        // what a merged row holds is its own plain sentence after the word, not a clause inside it
        return FormattableString.Invariant($"re-check of {Which(r, nameOf ?? (k => k))}: {word}.{(r.Held is { } h ? " " + h : "")} {news}. ({r.Verdict}; {r.WallSeconds:0.0} s)");
    }

    /// <summary>A nudge's re-check in a few words, for the Edits line (review E2); the same conditions as <see cref="NudgeBanner"/>.</summary>
    internal static string NudgeOutcome(RecheckResult r)
    {
        if (r.Refusal is not null) return "not confirmed. SkyWright could not compare the two checks.";
        if (r.Scene?.Incomplete is { } incomplete) return "not confirmed. " + incomplete;
        if (r.New.Concat(r.ContactNew ?? Array.Empty<RowVerdict>()).Any()) return "not resolved: it made a new conflict or left something in the air";
        if (!ClashMerge.ResolvedHere(r.Row.Word)) return r.Row.Word == "still there" ? "not resolved: the conflict is still there" : $"not resolved: the conflict reads {r.Row.Word}";
        if (r.Route?.Word == "cut") return "not resolved: it blocks a walking route";
        var missing = NudgeMissing(r);
        if (missing.Count == 0 && r.TouchesWhy is null) return r.Row.Word;
        if (missing.Count == 0) return "not called resolved: it touches something not shown to have been there before the move";
        return "not called resolved: " + string.Join(", and ", missing.Select(x => System.Text.RegularExpressions.Regex.Replace(x, @" \(.*\)$", "")));
    }

    /// <summary>R3: the sentence a proof a nudge words (one with a staged request) is refused with when an arm lost judgeability.</summary>
    internal static string? LostRefusal(bool asked, ProofCoverage coverage, string workDir)
        => asked && coverage.Lost.Count > 0
            ? $"not confirmed: {string.Join("; ", coverage.Lost)}, so the proof measured only part of what the patch changed; see the probes' logs in {workDir}."
            : null;

    /// <summary>R3: what an arm could not judge under the patch, in the words a banner says; null when nothing was lost.</summary>
    internal static string? LostWords(RecheckResult r) => r.Coverage is { Lost.Count: > 0 } c ? $"part of what the patch changed was not measured ({string.Join("; ", c.Lost)})" : null;

    /// <summary>R4: a written patch read back by Mutagen against the winners of <paramref name="order"/> and checked against the net
    /// edits the write was asked for. Returns the refusal (null when the patch is exactly the staged change) and the log line.</summary>
    internal static (string? Refusal, string Said) WrittenReadBack(string file, IReadOnlyList<string> order, IReadOnlyList<PendingEdit> net)
    {
        var clock = Stopwatch.StartNew();
        var d = RecheckDelta.Read(file, order);
        var check = RecheckDelta.Against(d, net.Select(Asked).ToList(), "remove the patch (Undo takes the write back) and write again");
        var said = FormattableString.Invariant($"read back by Mutagen from {file} in {clock.Elapsed.TotalSeconds:0.00} s: {d.Class}, {d.Refs.Count(r => r.Kind != PatchChange.Unchanged)} changed reference(s) against {net.Count} staged edit(s)")
                   + (check.Exact ? ", every one written as staged and nothing else changed." : ": " + check.Sentence);
        return (check.Sentence, said);
    }

    /// <summary>A staged edit as a proof's request (R0): the reference, the place it starts from and the place staged.</summary>
    internal static RequestedEdit Asked(PendingEdit e) => new(e.Ref.ToString(), e.Before.Position, e.After.Position, e.After.Rotation, e.Disable);

    /// <summary>What puts a patch outside the placed-reference class, in a few words.</summary>
    internal static string OutsideWhat(PatchDelta d)
    {
        var what = d.Refs.Where(x => x.Kind is PatchChange.OtherFields or PatchChange.Created)
            .Select(x => x.Kind == PatchChange.Created ? $"{x.Key} is a new record" : $"{x.Key} changes {string.Join(", ", x.Fields.Where(f => f != "Placement"))}")
            .Concat(d.Navmesh.Count > 0 ? new[] { $"it changes {d.Navmesh.Count} navmesh record(s), and navigation is not judged by this proof" } : Array.Empty<string>())
            .Concat(d.Other.Except(d.Navmesh).Select(o => $"{o} is another record")).ToList();
        return what.Count <= 2 ? string.Join("; ", what) : $"{string.Join("; ", what.Take(2))} and {what.Count - 2} more";
    }

    /// <summary>What a nudge's re-check did not check, in the order the banner says it.</summary>
    static List<string> NudgeMissing(RecheckResult r)
    {
        var missing = new List<string>();
        if (r.Route?.Word != "held")
            missing.Add(r.Route is null ? "walking routes were not checked" : r.Route.Word == "not run" ? $"walking routes were not checked ({r.Route.Sentence})" : $"walking routes could not be shown uncut ({r.Route.Sentence})");
        if (!(r.ContactNote is null && r.ContactNew is not null)) missing.Add($"what rests on it was not judged ({r.ContactNote ?? "placement contact did not run"})");
        // R0, R2: a patch that changes more than places is outside the class a nudge's proof covers
        if (r.Delta is { Class: PatchClass.Outside } d)
            missing.Add($"the patch changes more than places, which this proof does not cover ({OutsideWhat(d)})");
        if (LostWords(r) is { } lost) missing.Add(lost);
        return missing;
    }

    /// <summary>The banner after a nudge's commit is re-checked (Gate E): two or three plain sentences in the modder's words, with
    /// the probes' lines left to the Log. "Resolved" only when the open row resolved, nothing new was made, placement contact ran
    /// and the route arm held; otherwise it says which was not checked, or what went wrong.</summary>
    internal static string NudgeBanner(RecheckResult r, Func<string, string> nameOf)
    {
        var moved = (r.Nudged ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries);
        string me = string.Join(" and ", moved.Select(nameOf));
        var other = NudgeProofRule.PairOf(r.Row.Id)?.Split('|').FirstOrDefault(k => !moved.Contains(k, StringComparer.OrdinalIgnoreCase));
        string them = other is null ? "the other object" : nameOf(other);
        string head = $"Re-check of {Which(r, nameOf)} after the commit";
        var created = r.New.Concat(r.ContactNew ?? Array.Empty<RowVerdict>()).ToList();
        if (created.Count > 0)
            return $"{head}: not resolved. The nudge of {me} made {created.Count} new conflict(s) or left something in the air; the Log names each.";
        if (!ClashMerge.ResolvedHere(r.Row.Word))
            return $"{head}: not resolved. The conflict between {me} and {them} {(r.Row.Word == "still there" ? "is still there" : $"reads {r.Row.Word}")}; the Log has the probes' lines.";
        if (r.Route?.Word == "cut")
            return $"{head}: not resolved. {me} is clear of {them}, but {r.Route.Sentence}.";
        var touches = r.StillTouches is { Count: > 0 } st
            ? r.TouchesWhy is null ? $", and it still touches {string.Join(" and ", st.Select(nameOf))}, as it did before the move"
                                   : $", but it touches {string.Join(" and ", st.Select(nameOf))}, which is not shown to have been there before the move"
            : "";
        bool contactOk = r.ContactNote is null && r.ContactNew is not null;
        bool routeOk = r.Route?.Word == "held";
        var oldCut = r.Route is { Remains.Count: > 0 } rr ? $"; {string.Join(" and ", rr.Remains.Select(nameOf))} already blocked a walking route before the move and still {(rr.Remains.Count == 1 ? "does" : "do")}" : "";
        if (r.Refusal is not null || r.Scene?.Incomplete is not null) return $"{head} — {NudgeOutcome(r)}";
        if (contactOk && routeOk && r.TouchesWhy is null && r.Delta is not { Class: PatchClass.Outside } && LostWords(r) is null)
            return $"{head}: {ClashMerge.Said(r.Row.Word, r.Own)}. {me} is clear of {them}, nothing is left in the air and no walking route is cut{touches}{oldCut}.{(r.Held is { } h ? " " + h : "")}";
        var missing = NudgeMissing(r);
        string tail = missing.Count == 0 ? "So it is not called resolved." : $"{char.ToUpperInvariant(missing[0][0])}{missing[0][1..]}{string.Concat(missing.Skip(1).Select(m => ", and " + m))}, so it is not called resolved.";
        return $"{head}: {me} is clear of {them}{(contactOk ? " and nothing is left in the air" : "")}{touches}. {tail}";
    }
}
