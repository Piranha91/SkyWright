using System.Text.Json;
using HarnessShared;

namespace RunControl;

/// <summary>The held occlusion check's controller contract; no geometry or pixel rules live here.</summary>
internal static class OcclusionRun
{
    internal const string Id = "environment.occlusion";
    internal static bool Applies(PyDict check, PyDict adapter) => Ev.Eq(check.Get("checkId") ?? check.Get("id"), Id)
        && Ev.Eq(adapter.Get("kind"), "probe-json") && Ev.Eq(adapter.Get("exe"), "occlprobe");

    internal static List<object?> ArtifactOutputs(string primary, OcclusionCheckReport report) => report.Artifacts
        .Select(a => (object?)OcclusionCheckReport.ResolveArtifact(primary, a.Path)).ToList();

    internal static List<object?> Coverage(OcclusionCheckReport report)
    {
        var c = report.Coverage;
        var unknown = new PyDict { ["unassessed pairs"] = c.UnassessedPairs };
        if (c.NotAttempted is { } n) unknown["not attempted pairs"] = n;
        else unknown["unknown inventory"] = 1L;
        return [new PyDict
        {
            ["Population"] = "occlusion pairs in the selected source and holder worlds",
            ["Judged"] = c.CompletedPairs - c.UnassessedPairs, ["Unjudgeable"] = unknown,
            ["Note"] = $"{report.Stop}; finite viewpoint search, held admission; no clear-world conclusion",
        }, new PyDict
        {
            ["Population"] = "exact occlusion views", ["Judged"] = (long)c.MeasuredViews - report.UnassessedViews.Count,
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

    /// <summary>Verify transitive artifact membership in the receipt. The calling integrity owner hashes
    /// every receipted file once; this walk never adopts freshly computed hashes for missing receipt entries.</summary>
    internal static string? ReceiptClosure(string evidenceRoot, PyDict receipt)
    {
        if (!Applies(receipt, Ev.OrEmpty(receipt.Get("adapter")))) return null;
        try
        {
            string At(string relative)
            {
                if (Path.IsPathRooted(relative)) throw new InvalidDataException("An occlusion receipt path is absolute; rebuild the result bundle.");
                string path = PyPath.Resolve(PyPath.Join(evidenceRoot, relative));
                if (PyPath.RelativeTo(path, PyPath.Resolve(evidenceRoot)) is null)
                    throw new InvalidDataException("An occlusion receipt path leaves its evidence folder; rebuild the result bundle.");
                return path;
            }
            var outputs = Ev.Items(receipt.Get("outputs")).Select(PyValue.Dict).ToArray();
            if (outputs.Length == 0) return "The occlusion receipt has no primary result; rerun the check.";
            string primary = At(Ev.Str(outputs[0].Get("path")));
            var report = OcclusionCheckReport.Read(primary, verifyArtifacts: false);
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
