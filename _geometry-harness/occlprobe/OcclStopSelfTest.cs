using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

/// <summary>What the modder reads, and the exit code, when a continuation stops before its earlier results are picked up
/// again. Every case runs the real check or search and passes through OcclCheck.Report, the function Program.cs calls
/// for --check and --directed; only the argument parsing before it is not run. What stands in for the cause of a stop
/// is said at its case.</summary>
static class OcclStopSelfTest
{
    const string OutOfTime = "occlprobe: The time allowed ran out before the check could pick up its earlier results again; those results are kept, so run the check again or give it more time.";

    const string InputsChanged = "occlprobe: The load order, the mods or SkyWright itself changed since this check's earlier results, so it cannot go on from them; start a new search.";

    static (int Exit, string Said) Reported(string what, Func<int> run)
    {
        using var said = new StringWriter();
        int exit = OcclCheck.Report(what, run, said);
        return (exit, said.ToString().TrimEnd('\r', '\n'));
    }

    /// <summary>The --check route, continued from the two-pair checkpoint the normal check left (OC2).</summary>
    internal static void Check(string dir, ResolvedConfiguration cfg, string mods, AssetResolver assets, OcclRenderOptions options,
        Action<string, bool, string> check)
    {
        var rule = OcclCheck.HeldRule();
        string earlier = Path.Combine(dir, "normal-check.json");
        string checkpoint = OcclusionCheckReport.ResolveArtifact(earlier, OcclusionCheckReport.Read(earlier).Checkpoint!);
        byte[] before = File.ReadAllBytes(checkpoint);
        void Case(string name, string file, string resume, byte[] resumeBytes, int exit, string line, Action arm, double allowance = 120)
        {
            string output = Path.Combine(dir, file);
            (int Exit, string Said) got;
            try
            {
                arm();
                got = Reported("the check", () => OcclCheck.Write(cfg, mods, assets, rule, output, new[] { "Search.esp" }, allowance, resume,
                    Stopwatch.StartNew(), options));
            }
            finally
            {
                OcclDirectedSearch.AfterReplayedPairForTest = null; OcclDirectedSearch.CancelKeyAfterReplayedPairForTest = null;
                OcclDirectedSearch.MemoryLimitForTest = null;
            }
            bool kept = resumeBytes.SequenceEqual(File.ReadAllBytes(resume));
            check(name, got == (exit, line) && !File.Exists(output) && kept,
                $"exit {got.Exit}, report written {File.Exists(output)}, earlier checkpoint unchanged {kept}, said: {got.Said}");
        }
        // Exit 4 (O4-2): a stop that kept the earlier results, which the controller tells from a failure by that code.
        // The stop: the search's own stop is requested after the first of two saved pairs, as its timer does when the
        // allowance ends (neither the cancel key nor the memory check asked for it).
        Case("DS48 a continuation out of time inside the search says so plainly and keeps the earlier checkpoint", "stop-time.json",
            checkpoint, before, 4, OutOfTime,
            () => OcclDirectedSearch.AfterReplayedPairForTest = (count, stop) => { if (count == 1) stop.Cancel(); });
        // The stop: the real memory check against a limit of zero bytes, at the search's first look.
        Case("DS49 a continuation over its memory limit says so plainly and keeps the earlier checkpoint", "stop-memory.json",
            checkpoint, before, 4,
            "occlprobe: The check reached its memory limit before it could pick up its earlier results again; those results are kept, so run the check again.",
            () => OcclDirectedSearch.MemoryLimitForTest = 0);
        // The stop: the search's own cancel-key action, called after the first of two saved pairs in place of Ctrl+C.
        Case("DS50 a cancelled continuation says nothing was lost and keeps the earlier checkpoint", "stop-cancel.json",
            checkpoint, before, 4,
            "occlprobe: The check was stopped before it could pick up its earlier results again; nothing was lost, so run the check again to continue.",
            () => OcclDirectedSearch.CancelKeyAfterReplayedPairForTest = (count, press) => { if (count == 1) press(); });
        // No stand-in: the allowance itself is spent before the check has rebuilt what it searches (O1's stop).
        Case("DS54 a continuation out of time before the search starts ends with the same sentence and exit code", "stop-early.json",
            checkpoint, before, 4, OutOfTime, () => { }, allowance: double.Epsilon);
        // Exit 6 (O4b-1): earlier results that belong to other inputs (here the geometry search's checkpoint, from another
        // configuration) are refused with a sentence and an exit code of their own. No stand-in.
        string foreign = Path.Combine(dir, "interrupted.jsonl");
        Case("DS52 earlier results of other inputs are refused with a plain sentence and their own exit code", "stop-foreign.json",
            foreign, File.ReadAllBytes(foreign), 6, InputsChanged, () => { });
        // Control: a fault in what the check was given (a target plugin that is not in the load order) keeps the
        // correct-the-inputs wording and exit 2. No stand-in.
        string absent = Path.Combine(dir, "stop-absent.json");
        var fault = Reported("the check", () => OcclCheck.Write(cfg, mods, assets, rule, absent, new[] { "Absent.esp" }, 120, checkpoint,
            Stopwatch.StartNew(), options));
        bool faultKept = before.SequenceEqual(File.ReadAllBytes(checkpoint));
        check("DS55 control: a fault in what the check was given keeps the correct-the-inputs wording and exit 2",
            fault == (2, "occlprobe: the check failed; correct the inputs and retry: An occlusion target is absent; choose plugins in this load order.")
            && !File.Exists(absent) && faultKept,
            $"exit {fault.Exit}, report written {File.Exists(absent)}, earlier checkpoint unchanged {faultKept}, said: {fault.Said}");
    }

    /// <summary>The --directed route on the live geometry fixture: the real allowance, and the restore guard.</summary>
    internal static void Directed(string dir, ResolvedConfiguration cfg, string modsDir, AssetResolver assets, string request, byte[] rule,
        string freshSummary, string interrupted, Action<string, bool, string> check)
    {
        // No stand-in: the allowance itself is spent before the saved pair is read.
        byte[] before = File.ReadAllBytes(interrupted);
        string expired = Path.Combine(dir, "stop-expired.json");
        var timed = Reported("the directed search", () => OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, expired,
            Array.Empty<string>(), double.Epsilon, interrupted, Stopwatch.StartNew()));
        bool kept = before.SequenceEqual(File.ReadAllBytes(interrupted));
        check("DS53 a continuation whose allowance is spent says so plainly through the search's own entry",
            timed == (4, OutOfTime) && !File.Exists(expired) && kept,
            $"exit {timed.Exit}, summary written {File.Exists(expired)}, earlier checkpoint unchanged {kept}, said: {timed.Said}");

        // Exit 6 (O4b-1) through the search's own entry: DS42's checkpoint, whose worklist differs from today's after the
        // visited pair, is refused with the same sentence and exit code. Stand-in: that hand-written checkpoint.
        string changedSuffix = Path.Combine(dir, "changed-suffix.jsonl"), refusedSuffix = Path.Combine(dir, "stop-suffix.json");
        byte[] suffixBefore = File.ReadAllBytes(changedSuffix);
        var refused = Reported("the directed search", () => OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, refusedSuffix,
            Array.Empty<string>(), 120, changedSuffix, Stopwatch.StartNew()));
        bool suffixKept = suffixBefore.SequenceEqual(File.ReadAllBytes(changedSuffix));
        check("DS56 earlier results whose worklist changed are refused with the same sentence and exit code through the search's own entry",
            refused == (6, InputsChanged) && !File.Exists(refusedSuffix) && suffixKept,
            $"exit {refused.Exit}, summary written {File.Exists(refusedSuffix)}, earlier checkpoint unchanged {suffixKept}, said: {refused.Said}");

        // The restore guard. Stand-in: a hand-written checkpoint under the geometry search's own binding whose first pair
        // is a candidate with a saved measurement; a search without a renderer cannot read that measurement back.
        using var fresh = JsonDocument.Parse(File.ReadAllBytes(freshSummary));
        var binding = fresh.RootElement.GetProperty("binding").Deserialize<OcclDirectedBinding>()!;
        var saved = OcclDirectedCheckpoint.Read(freshSummary + ".work.jsonl", binding);
        var pairs = saved.Pairs.ToArray();
        string unreadable = Path.Combine(dir, "stop-unreadable.jsonl");
        var view = new OcclDirectedViewResult(binding.CameraPolicy + "/" + pairs[0].Id + "/0", "Candidate", "exact eye", "000801:Search.esp",
            "000800:Search.esp", new[] { 1000f, 1500, 100 }, new[] { 1000f, 2000, 0 }, 65, "Search.esp", "Search.esp", false);
        using (var writer = new OcclDirectedCheckpoint(unreadable, binding))
        {
            writer.Inventory(saved.Inventory!);
            foreach (var asset in saved.Assets) writer.Asset(asset);
            writer.Pair(pairs[0] with { Status = "render-candidate", Refusal = null, Views = new[] { view } });
            writer.Measurement(new(view.Id, Path.Combine(dir, "stop-unreadable-planes.json"), new string('a', 64)));
            writer.Pair(pairs[1]);
        }
        byte[] unreadableBefore = File.ReadAllBytes(unreadable);
        string guarded = Path.Combine(dir, "stop-guard.json");
        var guard = Reported("the directed search", () => OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, guarded,
            Array.Empty<string>(), 120, unreadable, Stopwatch.StartNew()));
        bool guardKept = unreadableBefore.SequenceEqual(File.ReadAllBytes(unreadable));
        // O6-2 (RO4-3): this ends with exit 2, a failure, so the scan does not keep the earlier results as the check's own
        // and the line must not say they are kept; the file itself is still left as it was.
        check("DS51 earlier results that cannot all be read back are said plainly, with no promise that they are kept",
            pairs.Length == 2 && guard == (2, "occlprobe: The check could not read back all of its earlier results, so it cannot go on from them; start a new search.")
            && !File.Exists(guarded) && guardKept,
            $"exit {guard.Exit}, summary written {File.Exists(guarded)}, earlier checkpoint unchanged {guardKept}, said: {guard.Said}");
    }

    /// <summary>O6-1, the --directed route on the live geometry fixture, called once the mesh the earlier results found
    /// missing (meshes/search/2304.nif) has been added: a saved asset that provably differs today is a changed input
    /// (exit 6); a read fault and a damaged checkpoint each keep their own outcome (exit 2, their own words).</summary>
    internal static void ChangedAsset(string dir, ResolvedConfiguration cfg, string modsDir, AssetResolver assets, string request, byte[] rule,
        string freshSummary, string interrupted, Action<string, bool, string> check)
    {
        const string Failed = "occlprobe: the directed search failed; correct the inputs and retry: ";
        void Case(string name, string file, string resume, int exit, string line, Func<IDisposable?>? hold = null)
        {
            string output = Path.Combine(dir, file); byte[] before = File.ReadAllBytes(resume);
            (int Exit, string Said) got;
            using (hold?.Invoke())
                got = Reported("the directed search", () => OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, output,
                    Array.Empty<string>(), 120, resume, Stopwatch.StartNew()));
            bool kept = before.SequenceEqual(File.ReadAllBytes(resume));
            check(name, got == (exit, line) && !File.Exists(output) && kept,
                $"exit {got.Exit}, summary written {File.Exists(output)}, earlier checkpoint unchanged {kept}, said: {got.Said}");
        }
        // No stand-in: the earlier results recorded the mesh as missing, and it is there now (DS16's change).
        Case("DS57 earlier results made without a mesh that is there now are refused as changed inputs, with their own exit code",
            "asset-added.json", interrupted, 6, InputsChanged);
        // Control, a read fault: a search made with the mesh present, continued while another program holds the mesh
        // open so that it cannot be read. Nothing proves the mesh changed, so this is not the changed-input outcome.
        string mesh = Path.Combine(dir, "meshes", "search", "2304.nif"), present = Path.Combine(dir, "asset-present.json");
        OcclDirectedSearch.Write(cfg, modsDir, assets, request, rule, present, Array.Empty<string>(), 120, null, Stopwatch.StartNew());
        Case("DS58 control: a saved mesh that cannot be read today keeps the correct-the-inputs wording and exit 2",
            "asset-locked.json", present + ".work.jsonl", 2,
            Failed + @"The saved asset meshes\search\2304.nif or its provider changed; start a new measurement.",
            () => new FileStream(mesh, FileMode.Open, FileAccess.Read, FileShare.None));
        // A damaged checkpoint: its first line is not its identity (the first two lines of a whole one, swapped). That
        // is damage, not a change of the load order, and is not said as one.
        var lines = File.ReadAllLines(freshSummary + ".work.jsonl");
        string swapped = Path.Combine(dir, "asset-swapped.jsonl");
        File.WriteAllText(swapped, string.Join('\n', new[] { lines[1], lines[0] }.Concat(lines[2..])) + "\n");
        Case("DS59 earlier results whose first line is not their identity are damage, not changed inputs",
            "asset-swapped.json", swapped, 2, Failed + "The checkpoint does not begin with its identity; start a new search.");
        // Control, a damaged checkpoint of another kind: its last pair written twice.
        string repeated = Path.Combine(dir, "asset-repeated.jsonl");
        File.WriteAllText(repeated, string.Join('\n', lines.Append(lines[^1])) + "\n");
        Case("DS60 control: earlier results with a repeated pair keep the correct-the-inputs wording and exit 2",
            "asset-repeated.json", repeated, 2, Failed + "The checkpoint pair order is incomplete or repeated; start a new search.");
    }
}
