namespace RunControl;

/// <summary>The sweep's optional completed pair answers. A job names freshly written bytes, and the split receipt
/// carries those exact bytes through the existing bundle evidence owner. Old jobs without this artifact stay valid.</summary>
internal static class SweepPairResults
{
    internal const string PriorFile = "prior-pair-results.json";

    // Different selections may share individual geometry questions. Never import an
    // earlier emit, an entire order's classification, or an earlier sweep cache index.
    // Only successful jobs from this manual work folder can offer pair answers.
    internal static List<object?> Earlier(string work, string current, PyDict key)
    {
        var files = new List<object?>();
        if (key.Get("identity") is not PyDict identity || !Directory.Exists(work)) return files;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 32L * 1024 * 1024;
        static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or FormatException or System.Text.Json.JsonException;
        try
        {
            var recent = Directory.EnumerateDirectories(work).Select(d => Path.Combine(d, "run"))
                .Where(r => !PyOrder.SamePath(PyPath.Resolve(r), PyPath.Resolve(current)) && File.Exists(Path.Combine(r, PrepReuse.KeyFile)))
                .OrderByDescending(r => File.GetLastWriteTimeUtc(Path.Combine(r, PrepReuse.KeyFile)))
                .ThenBy(r => r, StringComparer.Ordinal).Take(8);
            foreach (var run in recent)
            {
                try
                {
                    string evaluation = Path.Combine(run, "evaluation");
                    if (!Directory.Exists(Path.Combine(evaluation, "sweep")) || !Plain(Path.GetDirectoryName(run)!) ||
                        !Plain(run) || !Plain(evaluation) || !Plain(Path.Combine(evaluation, "sweep"))) continue;
                    if (PyJson.ReadPipelineFile(Path.Combine(run, PrepReuse.KeyFile)) is not PyDict prior ||
                        prior.Get("identity") is not PyDict other || !new[] { "instance", "game", "profile" }.All(k =>
                            identity.Get(k) is string value && other.Get(k) is string previous && value == previous)) continue;
                    foreach (var inv in Enumerable.Reverse(SweepRows.LaunchFolders(evaluation)).Take(3))
                    {
                        string folder = Path.Combine(inv, "overlapprobe");
                        if (!Directory.Exists(folder) || !Plain(inv) || !Plain(folder)) continue;
                        foreach (var (name, value) in SweepReading.ReadSweepJobs(inv))
                        {
                            if (!name.StartsWith("overlapprobe-", StringComparison.Ordinal) || name != Path.GetFileName(name)
                                || value is not PyDict job || !Ev.Eq(job.Get("outcome"), "ran") || !Ev.Eq(job.Get("exitCode"), 0L)
                                || job.Get("emitWritten") is not true || PyValue.Truthy(job.Get("stopped"))
                                || job.Get("pairResults") is not PyDict pair || pair.Get("path") is not string path
                                || pair.Get("sha256") is not string sha || sha.Length != 64 || !sha.All(Uri.IsHexDigit)) continue;
                            var expected = Path.Combine(folder, name + SkyWright.Engine.PairResultCache.FileSuffix);
                            if (!PyOrder.SamePath(PyPath.Resolve(expected), PyPath.Resolve(path)) || !File.Exists(expected)
                                || !Plain(expected) || seen.Contains(sha)) continue;
                            long size = new FileInfo(expected).Length;
                            if (size <= 0 || size > remaining) continue;
                            // The consumer checks the SHA on its open file handle before decompression.
                            files.Add(new PyDict { ["path"] = PyPath.Resolve(expected), ["sha256"] = sha });
                            seen.Add(sha);
                            remaining -= size;
                            if (files.Count == 8) return files;
                        }
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { /* an unavailable or malformed prior run is a miss */ }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { /* optional work folder */ }
        return files;
    }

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
