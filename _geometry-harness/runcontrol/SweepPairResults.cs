namespace RunControl;

/// <summary>The sweep's optional completed pair answers. A job names freshly written bytes, and the split receipt
/// carries those exact bytes through the existing bundle evidence owner. Old jobs without this artifact stay valid.</summary>
internal static class SweepPairResults
{
    internal static PyDict? Capture(string? path, (long mtime, long size)? before)
    {
        if (path is null || SweepFiles.Signature(path) is not { size: > 0 } after || after == before) return null;
        return new() { ["path"] = PyPath.Resolve(path), ["sha256"] = Hashing.Sha256File(path) };
    }

    internal static (List<string> Outputs, string? Changed) Outputs(string emit, PyDict job)
    {
        var outputs = new List<string> { emit };
        if (job.Get("pairResults") is not PyDict pair) return (outputs, null);
        if (!Ev.Eq(job.Get("outcome"), "ran") || !Ev.Eq(job.Get("exitCode"), 0L) || !PyValue.Truthy(job.Get("emitWritten")))
            return (outputs, "The sweep offered geometry answers from an unfinished job; run the check again.");
        if (pair.Get("path") is not string path || !path.EndsWith(SkyWright.Engine.PairResultCache.FileSuffix, StringComparison.Ordinal)
            || pair.Get("sha256") is not string sha || !Ev.Eq(Hashing.Sha256FileOrNull(path), sha))
            return (outputs, "The sweep's stored geometry answers changed or are missing; run the check again.");
        outputs.Add(path);
        return (outputs, null);
    }
}
