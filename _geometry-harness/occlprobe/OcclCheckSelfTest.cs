using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

static class OcclCheckSelfTest
{
    internal static void Run(string dir, ResolvedConfiguration cfg, string mods, AssetResolver assets,
        OcclRenderOptions options, Action<string, bool, string> check)
    {
        bool Refuses(Action action)
        { try { action(); return false; } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or JsonException) { return true; } }
        var rule = OcclCheck.HeldRule();
        var crossCell = new OcclMeasuredView("a/1", "a", "north", null, null, null, null, "missing mesh", false);
        var firstCell = crossCell with { ViewId = "a/2", Cell = "south" };
        var replay = new[] { crossCell, firstCell };
        check("OC27 fresh batches and Continue list the same viewpoints in the same order",
            OcclDirectedSearch.ReportViews(replay.Reverse()).SequenceEqual(OcclDirectedSearch.ReportViews(replay)),
            "cell batching can finish the second view first");
        check("OC1 the packaged research rule keeps its explicit evidence limits", OcclusionRule.Load(rule).Rule.Identity.Contains("research", StringComparison.Ordinal)
            && JsonDocument.Parse(rule).RootElement.GetProperty("frozen").GetBoolean() == false, "packaging is not admission");
        check("OC17 selecting a plugin retains the other plugins owned by the same mod", OcclCheck.SelectPlugins(
            new[] { "A1.esp", "A2.esp", "B.esp" }, new[] { "A", "A", "B" }, new[] { "a1.ESP" }).SequenceEqual(new[] { 0, 1 }),
            "scope selection uses the existing mod ownership, not only a plugin filename");
        string path = Path.Combine(dir, "normal-check.json");
        int exit = OcclCheck.Write(cfg, mods, assets, rule, path, new[] { "Search.esp" }, 120, null, Stopwatch.StartNew(), options);
        var result = OcclusionCheckReport.Read(path);
        check("OC2 normal selected check builds its own scope and portable held result", exit == 0 && result.SearchFinished
            && result.Admission == "held" && result.Witnesses.Count == 0 && result.Coverage.CompletedPairs == 2 && result.Coverage.UnassessedPairs == 2
            && result.Checkpoint is not null && result.Artifacts.Select(a => a.Kind).ToHashSet().IsSupersetOf(new[] { "scope", "request", "rule", "search", "checkpoint" }),
            "real prepared synthetic order, no valid render candidates, no GPU");
        string resumed = Path.Combine(dir, "normal-resumed.json");
        exit = OcclCheck.Write(cfg, mods, assets, rule, resumed, new[] { "Search.esp" }, 120,
            OcclusionCheckReport.ResolveArtifact(path, result.Checkpoint!), Stopwatch.StartNew(), options);
        using var repeated = JsonDocument.Parse(File.ReadAllBytes(resumed + ".search.json"));
        check("OC3 normal continuation reuses the portable committed pair prefix", exit == 0
            && repeated.RootElement.GetProperty("costs").GetProperty("freshPairs").GetInt32() == 0
            && repeated.RootElement.GetProperty("costs").GetProperty("resumedPairs").GetInt32() == 2, "one owner for binding and reuse");
        string expired = Path.Combine(dir, "normal-expired.json");
        exit = OcclCheck.Write(cfg, mods, assets, rule, expired, new[] { "Search.esp" }, double.Epsilon, null, Stopwatch.StartNew(), options);
        var partial = OcclusionCheckReport.Read(expired);
        check("OC4 setup expiry is unknown scope and exit3, never an empty success", exit == 3 && !partial.SearchFinished
            && !partial.Coverage.RecordInventoryKnown && partial.Coverage.PotentialPairs is null && partial.Checkpoint is null,
            "same allowance includes scope preparation");
        string absent = Path.Combine(dir, "normal-absent.json");
        exit = OcclCheck.Write(cfg, mods, assets, rule, absent, new[] { "Skyrim.esm" }, 120, null, Stopwatch.StartNew(), options);
        var empty = OcclusionCheckReport.Read(absent);
        check("OC5 absent selected exterior footprints stay unassessed", exit == 3 && !empty.SearchFinished
            && empty.Stop == "no exterior footprint" && empty.ScopeLimits.Count > 0, "base-only master has no placed sections");
        check("OC6 invalid selections and allowance refuse before creating output", Refuses(() => OcclCheck.Write(cfg, mods, assets, rule,
            Path.Combine(dir, "missing-target.json"), new[] { "Absent.esp" }, 120, null, Stopwatch.StartNew(), options))
            && Refuses(() => OcclCheck.Write(cfg, mods, assets, rule, Path.Combine(dir, "bad-allowance.json"), new[] { "Search.esp" },
                double.NaN, null, Stopwatch.StartNew(), options)) && !File.Exists(Path.Combine(dir, "missing-target.json.rule.json")), "no empty selected scan");
        check("OC7 claimed completion with pending views refuses", Refuses(() => (result with
            { Coverage = result.Coverage with { CandidateViews = 1, PendingViews = 1 } }).Validate(path)), "no success from partial measurements");
        var unknownFinished = result with { Stop = OcclusionCheckReport.FinishedWithUnknownInventory,
            Coverage = result.Coverage with { UnknownRecords = 1 } };
        check("OC21 finished finite work retains unknown inventory in the shared contract",
            !Refuses(() => unknownFinished.Validate(path)) && Refuses(() => (unknownFinished with
            { Coverage = unknownFinished.Coverage with { UnknownRecords = 0, MissingDependencies = 0 } }).Validate(path)),
            "new completion wording is bound to nonzero unknown coverage");
        check("OC8 partial result cannot hide unknown inventory behind a zero total", Refuses(() => (partial with
            { Coverage = partial.Coverage with { PotentialPairs = 0, NotAttempted = 0, GeometrySearchFinished = true } }).Validate(expired)), "unknown is not zero");
        check("OC9 escaped and absolute artifact paths refuse", Refuses(() => (result with { Artifacts = new[] {
            new OcclusionArtifact("../outside", new string('a',64), "search") } }).Validate(path, false))
            && Refuses(() => OcclusionCheckReport.ResolveArtifact(path, Path.GetFullPath(path))), "only contained relative package files");
        check("OC10 missing checkpoint and duplicate artifact references refuse", Refuses(() => (result with { Checkpoint = "missing.jsonl" }).Validate(path))
            && Refuses(() => (result with { Artifacts = result.Artifacts.Concat(result.Artifacts.Take(1)).ToArray() }).Validate(path)), "one exact receipt per file");
        string ruleFile = OcclusionCheckReport.ResolveArtifact(path, result.Artifacts.Single(a => a.Kind == "rule").Path);
        byte[] original = File.ReadAllBytes(ruleFile);
        try
        {
            File.WriteAllText(ruleFile, "{}");
            check("OC11 mutated portable evidence refuses on normal read", Refuses(() => OcclusionCheckReport.Read(path)), "hash every consumed artifact");
        }
        finally { File.WriteAllBytes(ruleFile, original); }
        string relocated = Path.Combine(dir, "check-moved"); Directory.CreateDirectory(relocated);
        File.Copy(path, Path.Combine(relocated, Path.GetFileName(path)));
        foreach (var artifact in result.Artifacts)
        {
            string to = OcclusionCheckReport.ResolveArtifact(Path.Combine(relocated, Path.GetFileName(path)), artifact.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(OcclusionCheckReport.ResolveArtifact(path, artifact.Path), to);
        }
        var moved = OcclusionCheckReport.Read(Path.Combine(relocated, Path.GetFileName(path)));
        check("OC12 the complete normal result relocates without source path assumptions", moved.Configuration.Fingerprint == result.Configuration.Fingerprint
            && moved.Coverage == result.Coverage && moved.Checkpoint == result.Checkpoint, "including request, rule, scope and portable checkpoint");
        check("OC13 unadmitted and changed configuration contracts refuse", Refuses(() => (result with { Admission = "admitted" }).Validate(path))
            && Refuses(() => (result with { Configuration = result.Configuration with { Population = "save" } }).Validate(path)), "fixed current contract");
        Cli(dir, options, check);
    }

    static void Cli(string dir, OcclRenderOptions options, Action<string, bool, string> check)
    {
        string exe = CheckoutLayout.ProgramExe(CheckoutLayout.Resolve(CheckoutLayout.Piece.Harness, "build folder"), "occlprobe");
        string output = Path.Combine(dir, "actual-cli.json"), logs = Path.Combine(dir, "normal-cli-logs");
        var runner = new ChildRunner("occlprobe-normal-cli-control", logs, ChildRunner.Now() + 30);
        var result = runner.Run(new ChildJob("normal", new[] { exe, "--check", "--target", "Search.esp", "--out", output,
            "--instance", options.Instance, "--game", options.Game, "--profile", options.Profile,
            "--world-read-cache", Path.Combine(dir, "cli-cache") }));
        check("OC18 the actual CLI runs the selected measured check with its packaged rule", result.ExitCode == 0
            && result.Stopped is null && File.Exists(output) && OcclusionCheckReport.Read(output) is { SearchFinished: true, Admission: "held" },
            "new process, real parser and synthetic profile, no proven render candidates");
        StopAfterPairs(dir, options, exe, runner, output, check);
        foreach (var (name, args, message) in new[]
        {
            ("no-target", new[] { "--check" }, "needs selected targets"),
            ("mixed-mode", new[] { "--check", "--target", "Search.esp", "--directed", "not-read.json" }, "incompatible modes"),
            ("invalid-budget", new[] { "--check", "--target", "Search.esp", "--allowance-seconds", "NaN" }, "allowance is outside"),
            ("orphan-resume", new[] { "--resume", "not-read.jsonl" }, "continuation options need")
        })
        {
            string refused = Path.Combine(dir, name + ".json");
            var child = runner.Run(new ChildJob(name, new[] { exe, "--out", refused }.Concat(args).ToArray()));
            check("OC19 actual CLI refuses " + name, child.ExitCode == 2 && child.Stopped is null && !File.Exists(refused)
                && File.ReadAllText(Path.Combine(logs, name + ".txt")).Contains(message, StringComparison.Ordinal),
                "refuses before attempting profile resolution or rendering");
        }
    }

    /// <summary>O7b-1, through the actual CLI on the two-pair fixture: a check stopped by --stop-after-pairs 1 keeps one
    /// pair with the request recorded; its continuation stopped before that pair is copied ends with exit 4 and the
    /// allowance's sentence, the earlier checkpoint unchanged; continued to the end it equals the uninterrupted run
    /// (<paramref name="whole"/>, OC18). Before the option existed the first command was refused with exit 2
    /// ("unknown argument --stop-after-pairs").</summary>
    static void StopAfterPairs(string dir, OcclRenderOptions options, string exe, ChildRunner runner, string whole, Action<string, bool, string> check)
    {
        const string requested = "stopped after 1 pair(s) because --stop-after-pairs asked it to (a test aid; no allowance was spent)";
        const string outOfTime = "occlprobe: The time allowed ran out before the check could pick up its earlier results again; those results are kept, so run the check again or give it more time.";
        string[] Command(string output, params string[] more) => new[] { exe, "--check", "--target", "Search.esp", "--out", output,
            "--instance", options.Instance, "--game", options.Game, "--profile", options.Profile,
            "--world-read-cache", Path.Combine(dir, "cli-cache") }.Concat(more).ToArray();
        static string[] Lines(string report) => OcclusionCheckReport.Read(report) is { Checkpoint: { } c }
            ? File.ReadAllLines(OcclusionCheckReport.ResolveArtifact(report, c)) : Array.Empty<string>();
        static string[] PairLines(string report) => Lines(report).Where(l => l.StartsWith("{\"kind\":\"pair\"", StringComparison.Ordinal)).ToArray();
        string logs = Path.Combine(dir, "normal-cli-logs");

        string stopped = Path.Combine(dir, "stop-after-1.json");
        var first = runner.Run(new ChildJob("stop-after-1", Command(stopped, "--stop-after-pairs", "1")));
        var report = File.Exists(stopped) ? OcclusionCheckReport.Read(stopped) : null;
        bool noted = report is not null && Lines(stopped).Count(l =>
        {
            using var e = JsonDocument.Parse(l);
            return e.RootElement.GetProperty("kind").GetString() == "stopped" && e.RootElement.GetProperty("value").GetString() == requested;
        }) == 1;
        int kept = report is null ? -1 : PairLines(stopped).Length;
        check("OC22 a check stopped by --stop-after-pairs 1 ends as a spent allowance does (exit 3, one of two pairs kept to continue from), with the request recorded in its result and checkpoint",
            first.ExitCode == 3 && report is { SearchFinished: false, Coverage.CompletedPairs: 1, Coverage.PotentialPairs: 2 } && report.Stop == requested
            && report.CanContinue && kept == 1 && noted,
            $"exit {first.ExitCode}, stop {report?.Stop ?? "(no result)"}, pairs kept {kept}, request in the checkpoint {noted}, said: "
            + File.ReadAllText(Path.Combine(logs, "stop-after-1.txt")).Trim());
        if (report?.Checkpoint is not { } saved) return;
        string checkpoint = OcclusionCheckReport.ResolveArtifact(stopped, saved);
        byte[] before = File.ReadAllBytes(checkpoint);

        string early = Path.Combine(dir, "stop-after-0.json");
        var second = runner.Run(new ChildJob("stop-after-0", Command(early, "--resume", checkpoint, "--stop-after-pairs", "0")));
        string said = File.ReadAllText(Path.Combine(logs, "stop-after-0.txt"));
        bool unchanged = before.SequenceEqual(File.ReadAllBytes(checkpoint));
        check("OC23 its continuation stopped before the saved pair is copied ends with exit 4 and the allowance's sentence, the earlier checkpoint unchanged",
            second.ExitCode == 4 && !File.Exists(early) && unchanged && said.Contains(outOfTime, StringComparison.Ordinal),
            $"exit {second.ExitCode}, result written {File.Exists(early)}, earlier checkpoint unchanged {unchanged}, said: {said.Trim()}");

        string end = Path.Combine(dir, "stop-after-end.json");
        var third = runner.Run(new ChildJob("stop-after-end", Command(end, "--resume", checkpoint)));
        string[] mine = File.Exists(end) ? PairLines(end) : Array.Empty<string>(), theirs = PairLines(whole);
        check("OC24 continued to the end, it is finished and its pairs are the uninterrupted check's",
            third.ExitCode == 0 && File.Exists(end) && OcclusionCheckReport.Read(end).SearchFinished && mine.Length == 2 && mine.SequenceEqual(theirs),
            $"exit {third.ExitCode}, {mine.Length} pair(s) against {theirs.Length}");

        // O8-3 (RO7-5): N = 0 on a first search stops before any pair, with the request recorded
        const string none = "stopped after 0 pair(s) because --stop-after-pairs asked it to (a test aid; no allowance was spent)";
        string zero = Path.Combine(dir, "stop-after-0-first.json");
        var fourth = runner.Run(new ChildJob("stop-after-0-first", Command(zero, "--stop-after-pairs", "0")));
        var zeroReport = File.Exists(zero) ? OcclusionCheckReport.Read(zero) : null;
        int zeroKept = zeroReport is null ? -1 : PairLines(zero).Length;
        check("OC25 a first search with --stop-after-pairs 0 ends with exit 3 before any pair, two pairs known, the request recorded",
            fourth.ExitCode == 3 && zeroReport is { SearchFinished: false, Coverage.CompletedPairs: 0, Coverage.PotentialPairs: 2 }
            && zeroReport.Stop == none && zeroKept == 0,
            $"exit {fourth.ExitCode}, stop {zeroReport?.Stop ?? "(no result)"}, completed {zeroReport?.Coverage.CompletedPairs}, "
            + $"potential {zeroReport?.Coverage.PotentialPairs}, pairs kept {zeroKept}");

        // O8-3 (RO7-5): a negative or non-numeric N is refused with exit 2, nothing written, and exactly this sentence
        const string refusal = "occlprobe: --stop-after-pairs needs a whole number of pairs, 0 or more.";
        foreach (var (name, value) in new[] { ("stop-after-negative", "-1"), ("stop-after-word", "one") })
        {
            string refused = Path.Combine(dir, name + ".json");
            var child = runner.Run(new ChildJob(name, Command(refused, "--stop-after-pairs", value)));
            var parts = File.ReadAllText(Path.Combine(logs, name + ".txt")).Split("\r\n---- stderr ----\r\n");
            bool quietOut = parts.Length == 2 && parts[0].Split("\r\n").Skip(2).All(l => l.Length == 0);
            string sentence = parts.Length == 2 ? parts[1].Trim() : "(no stderr part)";
            check($"OC26 --stop-after-pairs {value} is refused with exit 2 and the one sentence",
                child.ExitCode == 2 && child.Stopped is null && !File.Exists(refused) && quietOut && sentence == refusal,
                $"exit {child.ExitCode}, result written {File.Exists(refused)}, stdout empty {quietOut}, said: {sentence}");
        }
    }
}
