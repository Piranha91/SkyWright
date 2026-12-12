namespace RunControl;

internal static class SelfTestPairs
{
    internal static void Run(Action<string, Func<string?>> Case)
    {
        Case("prior pairs: changed selection may offer only the successful job's own verified file", () =>
        {
            var work = Directory.CreateTempSubdirectory("sw-selections-");
            try
            {
                string earlier = Path.Combine(work.FullName, "first", "run");
                string current = Path.Combine(work.FullName, "second", "run");
                string inv = Path.Combine(earlier, "evaluation", "sweep", "inv-0001");
                string folder = Path.Combine(inv, "overlapprobe");
                Directory.CreateDirectory(folder);
                PyDict Key(string selection, string profile = "profile") => new()
                {
                    ["identity"] = new PyDict { ["instance"] = "instance", ["profile"] = profile, ["game"] = "game", ["selection"] = selection }
                };
                PyJson.WritePipelineFile(Path.Combine(earlier, PrepReuse.KeyFile), Key("old"));
                const string job = "overlapprobe-baseline";
                string path = Path.Combine(folder, job + SkyWright.Engine.PairResultCache.FileSuffix);
                File.WriteAllText(path, "bytes");
                var pair = SweepPairResults.Capture(path, null)!;
                void Record(string outcome, string recorded)
                {
                    pair["path"] = recorded;
                    var row = new PyDict { ["job"] = job, ["outcome"] = outcome, ["exitCode"] = 0L, ["emitWritten"] = true, ["pairResults"] = pair };
                    File.WriteAllText(Path.Combine(inv, "jobs.jsonl"), PyJson.Dumps(row, compact: true) + "\n");
                }
                Record("ran", path);
                var eligible = SweepPairResults.Earlier(work.FullName, current, Key("new"));
                if (eligible.Count != 1 || eligible[0] is not PyDict file || !Ev.Eq(file.Get("sha256"), pair.Get("sha256"))) return "lost eligible pair receipt";
                if (SweepPairResults.Earlier(work.FullName, earlier, Key("new")).Count != 0) return "imported own run";
                if (SweepPairResults.Earlier(work.FullName, current, Key("new", "other")).Count != 0) return "crossed profile";
                Record("stopped", path);
                if (SweepPairResults.Earlier(work.FullName, current, Key("new")).Count != 0) return "accepted stopped job";
                Record("ran", Path.Combine(earlier, Path.GetFileName(path)));
                if (SweepPairResults.Earlier(work.FullName, current, Key("new")).Count != 0) return "accepted redirected receipt";
                return null;
            }
            finally { work.Delete(true); }
        });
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
