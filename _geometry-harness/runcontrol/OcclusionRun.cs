using System.Text.Json;
using HarnessShared;

namespace RunControl;

/// <summary>The held occlusion check's controller contract; no geometry or pixel rules live here.</summary>
internal static class OcclusionRun
{
    internal const string Id = "environment.occlusion";
    internal const string ContinuationKey = "occlusionContinuation";
    /// <summary>On the receipt of a search that had nowhere to look (the ticked mods place nothing outdoors): true. Such a
    /// result is accepted and not a finished search, and there is nothing to continue: no <see cref="ContinuationKey"/>
    /// is kept for it, and the app reads this to say so instead of "search not finished".</summary>
    internal const string NowhereKey = "occlusionNowhere";
    internal static bool Applies(PyDict check, PyDict adapter) => Ev.Eq(check.Get("checkId") ?? check.Get("id"), Id)
        && Ev.Eq(adapter.Get("kind"), "probe-json") && Ev.Eq(adapter.Get("exe"), "occlprobe");

    internal static List<object?> ArtifactOutputs(string primary, OcclusionCheckReport report) => report.Artifacts
        .Select(a => (object?)OcclusionCheckReport.ResolveArtifact(primary, a.Path)).ToList();

    internal static List<object?> Coverage(OcclusionCheckReport report)
    {
        var c = report.Coverage;
        // An exhausted worklist can omit subjects whose records or dependencies were unreadable.
        // Keep those reasons separate from the number of pairs actually visited.
        var unknown = new PyDict { ["unassessed pairs"] = c.UnassessedPairs };
        if (c.UnknownRecords > 0) unknown["unread records"] = (long)c.UnknownRecords;
        if (c.MissingDependencies > 0) unknown["missing dependencies"] = (long)c.MissingDependencies;
        if (c.NotAttempted is { } n) unknown["not attempted pairs"] = n;
        else unknown["unknown inventory"] = 1L;
        return [new PyDict
        {
            ["Population"] = "occlusion pairs in the selected source and holder worlds",
            ["Judged"] = c.CompletedPairs - c.UnassessedPairs, ["Unjudgeable"] = unknown,
            ["Note"] = $"{report.Stop}; finite viewpoint search, held admission; no clear-world conclusion",
        }, new PyDict
        {
            ["Population"] = "exact occlusion views", ["Judged"] = (long)c.MeasuredViews - report.UnassessedViews.Count(v => v.Phase == "measurement"),
            ["Unjudgeable"] = new PyDict { ["pending views"] = (long)c.PendingViews, ["unassessed views"] = (long)report.UnassessedViews.Count },
            ["Note"] = $"{report.Witnesses.Count} possible visible witnesses; behavioral admission remains held",
        }];
    }

    internal static string? TargetMismatch(PyDict plan, OcclusionCheckReport report)
    {
        var targets = Ev.Items(plan.Get("targets")).OfType<PyDict>().Select(t => Ev.Str(t.Get("name")))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return targets.SetEquals(report.Targets) ? null : "The occlusion selection differs from the plan; rerun the planned check.";
    }

    static string EvidencePath(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("An occlusion receipt path is absent or absolute; rebuild the result bundle.");
        string path = PyPath.Resolve(PyPath.Join(root, relative));
        if (PyPath.RelativeTo(path, PyPath.Resolve(root)) is null)
            throw new InvalidDataException("An occlusion receipt path leaves its evidence folder; rebuild the result bundle.");
        return path;
    }

    internal static PyDict Marker(string run, string primary) => new()
    { ["report"] = PyPath.RelTo(run, primary), ["sha256"] = Hashing.Sha256File(primary) };

    internal static OcclusionCheckReport ReadContinuation(string run, PyDict marker, out string primary)
    {
        primary = EvidencePath(run, Ev.Str(marker.Get("report")));
        if (!PlanArms.IsSha256(marker.Get("sha256")) || !File.Exists(primary)
            || !string.Equals(Hashing.Sha256File(primary), Ev.Str(marker.Get("sha256")), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The previous occlusion result changed or is missing; restore it or start a new scan.");
        return OcclusionCheckReport.Read(primary);
    }

    internal static (string status, string why)? Arguments(Executor ex, PyDict plan, PyDict check, PyDict arm, List<string> argv)
    {
        if (!Applies(check, Ev.OrEmpty(check.Get("adapter")))) return null;
        var positions = argv.Select((a, i) => (a, i)).Where(t => t.a == "--out").Select(t => t.i).ToArray();
        if (positions.Length != 1 || positions[0] + 1 >= argv.Count || argv.Contains("--resume"))
            return ("blocked(occlusion-options)", "The occlusion run needs one output and controller-owned continuation; use resume for the existing run.");
        int at = positions[0] + 1;
        var marker = ex.Ledger.Entry(check["checkId"], arm["armId"], null)?.Get(ContinuationKey) as PyDict;
        if (ex.Resume && marker is not null)
        {
            try
            {
                var previous = ReadContinuation(ex.Run, marker, out string primary);
                if (previous.SearchFinished) return ("blocked(occlusion-finished)", "The finite occlusion search already finished; start a new scan to change its inputs.");
                if (TargetMismatch(plan, previous) is { } mismatch) return ("blocked(occlusion-selection)", mismatch);
                if (previous.Checkpoint is not null) argv.AddRange(["--resume", OcclusionCheckReport.ResolveArtifact(primary, previous.Checkpoint)]);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException)
            { return (Damaged, error.Message); }
        }
        // A failed child may have left a checkpoint or render directory before publishing its primary result.
        // Every invocation uses a fresh segment path, so neither an accepted nor interrupted segment is overwritten.
        argv[at] = Segment(argv[at]);
        return null;
    }

    static readonly System.Text.RegularExpressions.Regex SegmentSuffix = new(@"\.segment-[0-9a-f]{32}$");

    // a segment path of its own beside `path`, which may itself be a segment's
    static string Segment(string path)
    {
        string original = Path.GetFullPath(path);
        return Path.Combine(Path.GetDirectoryName(original)!,
            SegmentSuffix.Replace(Path.GetFileNameWithoutExtension(original), "") + ".segment-" + Guid.NewGuid().ToString("N") + ".json");
    }

    /// <summary>The place of a run on its own after a failure beside other checks: a new segment path in the command line
    /// and in the outputs, so what the failed run left (its rule and scope files, a checkpoint) stays as it is and is not in
    /// the new run's way. Nothing is deleted, and the checkpoint the run continues from is unchanged.</summary>
    internal static void OwnSegment(List<string> argv, List<string> outputs)
    {
        int at = argv.IndexOf("--out") + 1;
        string was = argv[at], now = Segment(was);
        argv[at] = now;
        for (int i = 0; i < outputs.Count; i++)
            if (string.Equals(outputs[i], was, StringComparison.OrdinalIgnoreCase)) outputs[i] = now;
    }

    internal static List<string>? Outputs(PyDict plan, PyDict check, List<string> argv, string outDir)
        => Applies(check, Ev.OrEmpty(check.Get("adapter"))) ? [argv[argv.IndexOf("--out") + 1]] : null;

    internal static bool Pending(PyDict receipt) => Applies(receipt, Ev.OrEmpty(receipt.Get("adapter")))
        && receipt.Get(ContinuationKey) is PyDict;

    /// <summary>The ledger entry's record of a continuation that stopped with the earlier results kept, and the folder
    /// (beside <c>receipts</c>, which holds each check's own receipt) the stopped run's receipt is written in.</summary>
    internal const string StoppedKey = "occlusionStopped", StoppedFolder = "occlusion-stopped";

    /// <summary>Where the stopped run's receipt is for a ledger entry that records such a stop (the entry's key gives it:
    /// the executor writes no other path, and the entry's own <c>receipt</c> names the same one), relative to the run
    /// and, the same, to a bundle of it. Null for an entry that records no stop.</summary>
    internal static string? StopReceipt(string key, object? entry) =>
        (entry as PyDict)?.Get(StoppedKey) is PyDict ? $"{StoppedFolder}/{key}.json" : null;

    /// <summary>Whether a run of the check stopped before it had its earlier results back: occlprobe's exit code for
    /// that, and no result written.</summary>
    internal static bool StoppedKept(long? exitCode, bool produced) => !produced && exitCode == OcclusionCheckReport.StoppedKeptExit;

    /// <summary>Whether a run of the check refused to go on from its earlier results because they belong to other inputs
    /// (the load order, the mods or SkyWright itself changed): occlprobe's exit code for that, and no result written.</summary>
    internal static bool InputsChanged(long? exitCode, bool produced) => !produced && exitCode == OcclusionCheckReport.InputsChangedExit;

    /// <summary>The accepted receipt of the earlier results such a stop kept: the receipt on disk under the entry's key,
    /// accepted, whose continuation marker is the entry's. Null when there is none.</summary>
    internal static PyDict? EarlierReceipt(string run, string key, PyDict? entry) =>
        entry?.Get(ContinuationKey) is PyDict marker && PyJson.LoadEvalFile(PyPath.Join(run, "receipts", $"{key}.json")) is PyDict receipt
        && PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted")) && Ev.Eq(receipt.Get(ContinuationKey), marker) ? receipt : null;

    /// <summary>The status of a continuation that cannot go on because the files of its earlier results are missing or
    /// not what they were: before it is launched (<see cref="Arguments"/>), and when it stopped over such files.</summary>
    internal const string Damaged = "blocked(occlusion-continuation)";

    /// <summary>Whether <paramref name="status"/> is a stop of a check from outside it: the modder's Stop, or the scan's
    /// time limit, before the check started or while it ran. Such a stop says nothing about the check's earlier results.</summary>
    internal static bool StoppedFromOutside(string status) => status is "rejected(stopped-by-you)" or "stopped(deadline)" or "skipped-budget";

    /// <summary>The status and cause of a continuation that cannot go on because its earlier results belong to other
    /// inputs. The validator records them from occlprobe's own refusal (<see cref="InputsChanged"/>); the executor records
    /// them when a continuation ends without a result over earlier results that are not today's (<see cref="Earlier"/>).</summary>
    internal const string OtherInputs = "rejected(occlusion-inputs-changed)", OtherInputsCause = "occlusion-inputs-changed";

    /// <summary>What runcontrol records when its own re-check finds the earlier results stale: what changed
    /// (<see cref="Revalidate.ChangedInput"/>'s words, each file named with its path) and what to do.</summary>
    internal static string ChangedSince(string changed) =>
        $"the check's earlier results were made from files that have changed since ({changed}), so it cannot go on from them; a new search is needed";

    /// <summary>Whether a run of the check ended, by its own exit code, refusing its earlier results as made from other
    /// inputs: whatever is seen on that run afterwards (a Stop, the time limit), nothing of those results is kept.</summary>
    internal static bool RefusedOtherInputs(PyDict check, PyDict adapter, long? exitCode) =>
        Applies(check, adapter) && exitCode == OcclusionCheckReport.InputsChangedExit;

    /// <summary>The earlier results a stopped continuation leaves as the check's own, checked: the accepted receipt
    /// (<see cref="EarlierReceipt"/>) when the result its marker names and every file that result lists still hash to what
    /// was recorded, the receipt holds them all, and the results are today's: a resume's own re-check would reuse the
    /// receipt (<see cref="Revalidate.ReuseGap"/> and <see cref="Revalidate.ChangedInput"/>, the same two it asks; a
    /// resume invalidates such an entry and continues it all the same, since the entry still holds what a continuation
    /// starts from). Else no receipt: for results that were there but are damaged, with the sentence that says so (the
    /// continuation's own, <see cref="ReadContinuation"/>); for results made from inputs that have changed since, with
    /// what changed; for a receipt whose inputs cannot be re-checked at all, with neither, as when there is none.</summary>
    internal static (PyDict? Receipt, string? Damage, string? Changed) Earlier(string run, string key, PyDict? entry)
    {
        if (EarlierReceipt(run, key, entry) is not { } receipt) return (null, null, null);
        try { ReadContinuation(run, PyValue.Dict(entry![ContinuationKey]), out _); }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException) { return (null, error.Message, null); }
        if (ReceiptClosure(run, receipt) is { } broken) return (null, broken, null);
        if (Revalidate.ReuseGap(receipt) is not null) return (null, null, null);
        return Revalidate.ChangedInput(run, receipt) is { } changed ? (null, null, changed) : (receipt, null, null);
    }

    /// <summary>Verify transitive artifact membership in the receipt. The calling integrity owner hashes
    /// every receipted file once; this walk never adopts freshly computed hashes for missing receipt entries.</summary>
    internal static string? ReceiptClosure(string evidenceRoot, PyDict receipt)
    {
        if (!Applies(receipt, Ev.OrEmpty(receipt.Get("adapter")))) return null;
        try
        {
            string At(string relative) => EvidencePath(evidenceRoot, relative);
            var outputs = Ev.Items(receipt.Get("outputs")).Select(PyValue.Dict).ToArray();
            if (outputs.Length == 0) return "The occlusion receipt has no primary result; rerun the check.";
            string primary = At(Ev.Str(outputs[0].Get("path")));
            var report = OcclusionCheckReport.Read(primary, verifyArtifacts: false);
            if (receipt.Get(ContinuationKey) is PyDict marker
                && (report.SearchFinished || !string.Equals(At(Ev.Str(marker.Get("report"))), primary, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Ev.Str(marker.Get("sha256")), Ev.Str(outputs[0].Get("sha256")), StringComparison.OrdinalIgnoreCase)))
                return "The occlusion continuation does not identify its accepted result; rebuild the result bundle.";
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in outputs)
                if (!files.TryAdd(At(Ev.Str(row.Get("path"))), Ev.Str(row.Get("sha256"))))
                    return "The occlusion receipt repeats an output; rerun the check.";
            foreach (var artifact in report.Artifacts)
            {
                string full = OcclusionCheckReport.ResolveArtifact(primary, artifact.Path);
                string relative = PyPath.RelTo(evidenceRoot, full);
                if (!files.TryGetValue(At(relative), out var sha) || !string.Equals(sha, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                    return $"The occlusion receipt omits or changes {artifact.Path}; rebuild the complete result bundle.";
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException or PyError)
        { return "The occlusion artifact chain cannot be read; restore the complete result package: " + ex.Message; }
    }
}
