namespace RunControl;

internal static class SelfTestPairs
{
    internal static void Run(Action<string, Func<string?>> Case)
    {
        Case("pair receipt: fresh artifacts only, never an old sidecar", () =>
        {
            var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + SkyWright.Engine.PairResultCache.FileSuffix);
            try
            {
                if (SweepPairResults.Capture(p, null) != null) return "accepted absent file";
                File.WriteAllText(p, "answers");
                var artifact = SweepPairResults.Capture(p, null);
                if (artifact == null || !Ev.Eq(artifact["sha256"], Hashing.Sha256File(p))) return "did not record fresh bytes";
                if (SweepPairResults.Capture(p, SweepFiles.Signature(p)) != null) return "accepted stale sidecar";
                var job = new PyDict { ["outcome"] = "ran", ["exitCode"] = 0L, ["emitWritten"] = true, ["pairResults"] = artifact };
                var (outputs, why) = SweepPairResults.Outputs("emit.json", job);
                if (why != null || !outputs.SequenceEqual(new[] { "emit.json", PyPath.Resolve(p) })) return "did not carry original bytes after primary emit";
                File.WriteAllText(p, "ANSWERS");
                if (SweepPairResults.Outputs("emit.json", job).Changed == null) return "accepted same-length changed bytes";
                File.Delete(p);
                return SweepPairResults.Outputs("emit.json", job).Changed == null ? "accepted deleted bytes" : null;
            }
            finally { File.Delete(p); }
        });
        Case("pair receipt: a failed, reused or unfinished job cannot publish answers", () =>
        {
            var p = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + SkyWright.Engine.PairResultCache.FileSuffix);
            try
            {
                File.WriteAllText(p, "answers"); var artifact = SweepPairResults.Capture(p, null)!;
                foreach (var (outcome, exit, written) in new[] { ("ran", 3L, true), ("stopped", 0L, true), ("reused", 0L, false), ("ran", 0L, false) })
                    if (SweepPairResults.Outputs("emit.json", new() { ["outcome"] = outcome, ["exitCode"] = exit, ["emitWritten"] = written, ["pairResults"] = artifact }).Changed == null)
                        return $"accepted {outcome}/{exit}/{written}";
                return SweepPairResults.Outputs("emit.json", new()).Outputs.SequenceEqual(new[] { "emit.json" }) ? null : "changed old job outputs";
            }
            finally { File.Delete(p); }
        });
    }
}
