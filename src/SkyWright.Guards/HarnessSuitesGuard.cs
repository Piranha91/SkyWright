using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using HarnessShared;

namespace SkyWright.Guards;

/// <summary>
/// Runs SkyWright's own known-answer suites that the build and the unit tests do not reach, and fails on any nonzero
/// exit. These are the Python test runners under the geometry harness and planeassess, and the probes' synthetic
/// self-tests. A dedicated wrapper or a larger self-test can cover a dispatch instead of a second direct run.
///
/// Runners are FOUND, not listed: every <c>test_*.py</c> in the named folders, every probe whose Program.cs carries a
/// self-test flag, and the whole-run synthetic suites. A runner that cannot run here is excluded BY NAME, with the
/// reason; one that can run here with stated arguments (its code cases, say) gets an argument row instead, with the
/// reason. An exclusion or argument row that names nothing fails the guard, and so does a folder or flag that finds no runner: either
/// would let a moved file pass by running less. The slow runners run only with <c>--full</c>.
///
/// Runners run side by side, up to <c>--jobs N</c> at once (default 4; <c>--jobs 1</c> runs them one after another in
/// plan order, as before). A runner that cannot share the machine is marked to run alone, BY NAME, with the reason, in
/// the same data as the exclusions; it runs after the others, with nothing beside it. <c>--area app|module|all</c>
/// picks the app's runners (outside integration/housecarl) or the module's (inside it); the header says what the other
/// area holds, so a part is never read as the whole.
///
/// It needs the solution built first (probe exes, conflictdiff), and runs the probes of the build it sits in. It counts
/// nothing and keeps no baseline: a suite's own exit code is its verdict. Every runner gets SKYWRIGHT_REQUIRE_BUILT=1, so
/// a suite that would skip its cases for want of a built program fails instead (buildlayout.require_built).
/// The default viewprobe checks (occlusion query and resident key) need a desktop with OpenGL 3.3.
/// </summary>
internal static class HarnessSuitesGuard
{
    internal sealed record Config(string[] PythonFolders, string[] PythonSingles, string[] RequiredSelfTestFlags,
                                  string[] SuiteProbes, (string Path, string Why)[] Excluded, (string Path, string Why)[] FullOnly,
                                  (string Path, string[] Args, string Why)[]? WithArgs = null, string[]? ProbeRoots = null,
                                  (string Path, string Why)[]? Alone = null, string ModuleRoot = "integration/housecarl",
                                  (string Name, string Runner)[]? CoveredBy = null);

    /// <summary>One runner: <paramref name="Source"/> is the file or probe folder it comes from, relative to the checkout
    /// (its area is read from it); <paramref name="Alone"/> runs it with nothing beside it.</summary>
    internal sealed record Runner(string Name, string Exe, string[] Args, bool FullOnly, string Source = "", bool Alone = false);

    /// <summary>A runner's result: its exit code, its seconds, and the last lines it printed.</summary>
    internal sealed record Outcome(int Code, double Secs, List<string> Tail);

    internal enum Area { All, App, Module }

    const int DefaultJobs = 4;

    /// <summary>The run log (SKYWRIGHT_RUNLOG_DIR) of every runner this guard starts: a folder of this guard run's own, never
    /// the user's shared store, which a probe started bare appends to. runcontrol does the same for a scan's probes, under
    /// the run's folder. Runners side by side share it as probes share the default store: one events file per run, history
    /// appended under the store's cross-process lock (SkyWright.RunLog RunStore.AppendLine shared).</summary>
    internal static readonly string SuiteRunLog = Path.Combine(Path.GetTempPath(), $"skywright-harness-suites-runlog-{Environment.ProcessId}");

    /// <summary>The stand-in user stores (SKYWRIGHT_DATA_DIR) of the runners this guard starts, one folder per runner
    /// (<see cref="DecoyFor"/>). A runner that drops <see cref="SuiteRunLog"/> lands in its own folder here instead of the
    /// user's store, so a record found here names the runner that escaped; no process the guard did not start is given
    /// this folder, so nothing outside can write it.</summary>
    internal static readonly string DecoyRoot = SuiteRunLog + "-data";

    internal static readonly Config SkyWright = new(
        PythonFolders: new[] { "_geometry-harness/tests", "_geometry-harness/viewprobe/tools", "_geometry-harness/planeassess", "integration/housecarl/tests" },
        PythonSingles: new[] { "scripts/test_runlog.py", "scripts/test_runlog_store.py", "_geometry-harness/workbench.tests/test_real_data_runner.py" },
        // These flags must still exist. Discovery also plans every other self-test dispatch.
        RequiredSelfTestFlags: new[] { "--self-test", "--moved-ref-selftest", "--render-driver-selftest" },
        SuiteProbes: new[] { "crossprobe", "proofprobe" },
        Excluded: new[]
        {
            ("_geometry-harness/tests/test_replay_command.py", "replays a recorded command against a real MO2 instance: needs --exe, --instance, --profile, --game and --cell"),
            ("_geometry-harness/tests/test_run_records.py", "reads a run store given by --store, or renders a fixture given by --render: not a self-contained runner"),
            ("_geometry-harness/tests/test_effect_shapes.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("_geometry-harness/tests/test_effects_path_rule.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("integration/housecarl/tests/test_eye_inside_solid.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("_geometry-harness/tests/test_point_queries_answer_or_refuse.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("_geometry-harness/tests/test_ledge_link_counts.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("_geometry-harness/tests/test_route_solve_ledge_drop.py", "renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
            ("_geometry-harness/tests/test_navgrid_rebuild.py", "its case 2512 reproduces a vanilla navmesh from the game's Data folder (HC_NAVGRID_DATA) and fails by name without it"),
            ("_geometry-harness/tests/test_route_geometry.py","renders the capture fixture over a Skyrim SE game folder's own archives (SKYWRIGHT_FIXTURE_GAME); without them it reports NOT RUN and exits 3 by design, never 0"),
        },
        FullOnly: new[]
        {
            ("_geometry-harness/tests/test_evalrun.py", "about eight minutes"),
            ("proofprobe", "about four minutes"),
        },
        WithArgs: new[]
        {
            ("integration/housecarl/tests/test_capture_fallbacks.py", new[] { "--code-only" }, "its render cases need a Skyrim SE game folder's own archives; its code cases (CF13, CF20-CF24 and on) run here"),
        },
        // the probes: SkyWright's, and the houseCARL integration module's (lookprobe), each run from its own build
        ProbeRoots: new[] { "_geometry-harness", "integration/housecarl" },
        // These wrappers supply scratch paths or check the answers. The navgrid wrapper has a named
        // data exclusion above. The five focused runcontrol switches call subsets of SelfTest.Run().
        CoveredBy: new[]
        {
            ("viewprobe --mask-evidence-selftest", "_geometry-harness/tests/test_mask_evidence.py"),
            ("viewprobe --report-sink-selftest", "_geometry-harness/tests/test_report_sink.py"),
            ("viewprobe --occlusion-rule-selftest", "_geometry-harness/viewprobe/tools/test_occlusion_rule.py"),
            ("viewprobe --resident-key-selftest", "_geometry-harness/viewprobe/tools/test_resident_key.py"),
            ("navedit --selftest", "_geometry-harness/tests/test_navedit.py"),
            ("navownprobe --navrepair-selftest", "_geometry-harness/tests/test_navmesh_repair_rules.py"),
            ("navownprobe --navgrid-selftest", "_geometry-harness/tests/test_navgrid_rebuild.py"),
            ("runcontrol --names-self-test", "runcontrol --self-test"),
            ("runcontrol --doors-self-test", "runcontrol --self-test"),
            ("runcontrol --occlusion-self-test", "runcontrol --self-test"),
            ("runcontrol --pairs-self-test", "runcontrol --self-test"),
            ("runcontrol --groups-self-test", "runcontrol --self-test"),
        },
        Alone: new[]
        {
            ("_geometry-harness/tests/test_contact_memory_route.py", "its case CR-16 needs the unlimited contactprobe run to take the fast memory route, which the probe takes only while the machine's free physical memory covers the fast route's need; a runner beside it that holds memory turns that run lean and the case red"),
            ("runcontrol", "its --self-test went red in 2 of 4 runs of the whole guard at --jobs 4 (2026-11-27) and passed alone and one at a time; the red case was not shown then, and its cases 61 and 63 check deadlines on the real clock within 6 to 12 seconds, which a loaded machine can miss"),
        });

    public static int RunGuard(string[] args)
    {
        bool full = args.Contains("--full");
        if (!TryOptions(args, out int jobs, out var area, out var bad)) { Console.WriteLine($"  FAIL  {bad}"); return 2; }
        Console.WriteLine("================================================================");
        Console.WriteLine($" harness-suites guard — SkyWright's known-answer suites ({(full ? "full" : "default level; --full adds the slow ones")}; {(jobs == 1 ? "one at a time" : $"up to {jobs} at once")})");
        Console.WriteLine("================================================================");
        int fail = 0;
        void Check(bool ok, string label) { Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + label); if (!ok) fail++; }

        // The guard's own rule first, on fixture trees: an empty folder and a stale exclusion must each fail.
        foreach (var (ok, label) in SelfCheck()) Check(ok, "self-check: " + label);
        if (args.Contains("--self-check")) return fail == 0 ? 0 : 1;   // the rule alone, without running the suites

        var repo = CheckoutLayout.FindRoot();
        if (repo is null)
        {
            Console.WriteLine($"  FAIL  no SkyWright checkout ({CheckoutLayout.Marker}) above {AppContext.BaseDirectory}; run the guard from a checkout's build.");
            return 1;
        }
        var build = CheckoutLayout.Locate(null, out var why);
        if (build is null)
        {
            Console.WriteLine($"  FAIL  {why}");
            return 1;
        }
        Console.WriteLine($"  build     {build.Root}");
        var moduleBuild = IntegrationLayout.Root(repo);
        Console.WriteLine($"  module    {moduleBuild}");
        Console.WriteLine($"  run log   {SuiteRunLog}");
        foreach (var (ok, label) in RunLogCheck(repo, build.Root)) Check(ok, "run log: " + label);
        if (args.Contains("--run-log-check"))   // that check alone, without running the suites
        {
            try { Directory.Delete(SuiteRunLog, true); } catch { /* temp cleanup best-effort */ }
            return fail == 0 ? 0 : 1;
        }
        var (runners, problems) = Plan(repo, SkyWright, build.Root, moduleBuild);
        foreach (var p in problems) Check(false, p);
        foreach (var (path, reason) in SkyWright.Excluded) Console.WriteLine($"  excluded  {path} — {reason}");
        foreach (var (path, a, reason) in SkyWright.WithArgs ?? Array.Empty<(string, string[], string)>()) Console.WriteLine($"  with args {path} {string.Join(" ", a)} — {reason}");
        foreach (var (path, reason) in SkyWright.Alone ?? Array.Empty<(string, string)>()) Console.WriteLine($"  alone     {path} — {reason}");

        foreach (var (name, owner) in SkyWright.CoveredBy ?? [])
            Console.WriteLine($"  {(SkyWright.Excluded.Any(e => e.Path == owner) ? "excluded" : "via")}  {name} — {owner}");

        var chosen = InArea(runners, SkyWright, area);
        Console.WriteLine("  area      " + AreaSentence(area, runners, chosen, SkyWright));
        int toRun = chosen.Count(r => full || !r.FullOnly), finished = 0;
        try { Directory.Delete(DecoyRoot, true); } catch { /* absent: nothing has written it */ }
        var userStoreBefore = StoreRuns(UserStoreDir);
        var wall = Stopwatch.StartNew();
        var results = Execute(chosen, jobs, full, r => Run(repo, r),
            (i, o) => Console.WriteLine($"  ..    [{++finished}/{toRun}] {chosen[i].Name}: exit {o.Code} in {o.Secs:0.0}s"));
        wall.Stop();

        Console.WriteLine("\n  results, in plan order:");
        fail += Report(chosen, results, Console.Out);
        var (escaped, userNote) = StoreFindings(DecoyRoot, chosen, UserStoreDir, userStoreBefore);
        Check(escaped.Count == 0, escaped.Count == 0
              ? $"no suite left the run-log folder this guard gives it: every runner's stand-in user store under {DecoyRoot} is empty"
              : $"{escaped.Count} suite(s) left the run-log folder this guard gives it");
        foreach (var e in escaped) Console.WriteLine("        | " + e);
        if (userNote is not null) Console.WriteLine("  note  " + userNote);
        Console.WriteLine($"\n  wall time {wall.Elapsed.TotalSeconds:0.0}s for {toRun} runners {(jobs == 1 ? "one at a time" : $"up to {jobs} at once")}; the runners' own times add up to {results.Sum(o => o?.Secs ?? 0):0.0}s");
        Console.WriteLine(fail == 0 ? "  harness suites: all passed" : $"  harness suites: {fail} failed");
        try { Directory.Delete(SuiteRunLog, true); } catch { /* temp cleanup best-effort */ }
        if (escaped.Count == 0) try { Directory.Delete(DecoyRoot, true); } catch { /* temp cleanup best-effort; kept when a suite escaped, as evidence */ }
        return fail == 0 ? 0 : 1;
    }

    /// <summary>The options --jobs N (1 or more) and --area app|module|all; false with one plain sentence when either is wrong.</summary>
    internal static bool TryOptions(string[] args, out int jobs, out Area area, out string bad)
    {
        jobs = DefaultJobs; area = Area.All; bad = "";
        for (int k = 0; k < args.Length; k++)
        {
            if (args[k] == "--jobs")
            {
                if (k + 1 >= args.Length || !int.TryParse(args[k + 1], out jobs) || jobs < 1)
                { bad = "--jobs needs a whole number of runners at once, 1 or more; try --jobs 4, or --jobs 1 to run them one after another."; return false; }
                k++;
            }
            else if (args[k] == "--area")
            {
                string? v = k + 1 < args.Length ? args[k + 1] : null;
                if (v is "all") area = Area.All;
                else if (v is "app") area = Area.App;
                else if (v is "module") area = Area.Module;
                else { bad = $"--area takes app, module or all, not {(v is null ? "nothing" : $"'{v}'")}; try --area app for the runners outside integration/housecarl."; return false; }
                k++;
            }
        }
        return true;
    }

    /// <summary>Whether a runner is the module's: its source sits under the module's root.</summary>
    static bool InModule(string source, Config cfg) => Norm(source).StartsWith(cfg.ModuleRoot.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The runners of one area, in plan order: app is every runner outside the module's root, module every one inside it.</summary>
    internal static List<Runner> InArea(IReadOnlyList<Runner> runners, Config cfg, Area area) => area switch
    {
        Area.App => runners.Where(r => !InModule(r.Source, cfg)).ToList(),
        Area.Module => runners.Where(r => InModule(r.Source, cfg)).ToList(),
        _ => runners.ToList(),
    };

    /// <summary>One plain sentence for the header: which area runs, and what the other area holds.</summary>
    internal static string AreaSentence(Area area, IReadOnlyList<Runner> all, IReadOnlyList<Runner> chosen, Config cfg)
    {
        int module = all.Count(r => InModule(r.Source, cfg)), app = all.Count - module;
        return area switch
        {
            Area.App => $"app only: the {chosen.Count} runners outside {cfg.ModuleRoot}; the module's {module} runners are not run here, so this is not the whole check (--area all runs both).",
            Area.Module => $"module only: the {chosen.Count} runners under {cfg.ModuleRoot}; the app's {app} runners are not run here, so this is not the whole check (--area all runs both).",
            _ => $"all: {chosen.Count} runners, the app's {app} and the module's {module} (under {cfg.ModuleRoot}).",
        };
    }

    /// <summary>Runs the runners (the --full ones only when <paramref name="full"/>): with one job, one after another in
    /// plan order; with more, up to that many at once in plan order, then the ones marked alone, each with nothing beside
    /// it. <paramref name="done"/> is told of each as it finishes, one at a time. The outcomes come back by plan index,
    /// null for a runner not run.</summary>
    internal static Outcome?[] Execute(IReadOnlyList<Runner> runners, int jobs, bool full, Func<Runner, Outcome> run, Action<int, Outcome> done)
    {
        var results = new Outcome?[runners.Count];
        var gate = new object();
        void One(int i)
        {
            Outcome o;
            try { o = run(runners[i]); }
            catch (Exception ex) { o = new Outcome(-3, 0, new List<string> { $"could not be run: {ex.GetType().Name}: {ex.Message}" }); }
            lock (gate) { results[i] = o; done(i, o); }
        }
        var todo = Enumerable.Range(0, runners.Count).Where(i => full || !runners[i].FullOnly).ToList();
        if (jobs <= 1) { foreach (var i in todo) One(i); return results; }

        var beside = todo.Where(i => !runners[i].Alone).ToList();
        var alone = todo.Except(beside).ToList();
        var queue = new System.Collections.Concurrent.ConcurrentQueue<int>(beside);
        var workers = Enumerable.Range(0, Math.Min(jobs, beside.Count))
            .Select(_ => new Thread(() => { while (queue.TryDequeue(out var i)) One(i); }) { IsBackground = true }).ToList();
        foreach (var w in workers) w.Start();
        foreach (var w in workers) w.Join();
        foreach (var i in alone) One(i);
        return results;
    }

    /// <summary>The verdict lines in plan order, a failing runner's last lines under it; returns how many failed.</summary>
    internal static int Report(IReadOnlyList<Runner> runners, Outcome?[] results, TextWriter w)
    {
        int fail = 0;
        for (int i = 0; i < runners.Count; i++)
        {
            var (r, o) = (runners[i], results[i]);
            if (o is null) { w.WriteLine($"  --full    {r.Name} (not run at the default level)"); continue; }
            w.WriteLine((o.Code == 0 ? "  PASS  " : "  FAIL  ") + $"{r.Name} exited {o.Code} in {o.Secs:0.0}s");
            if (o.Code == 0) continue;
            fail++;
            foreach (var line in o.Tail) w.WriteLine("        | " + line);
        }
        return fail;
    }

    // Aliases share a dispatch branch. Group by syntax, not by the name of the method called:
    // BlockSelfTest.Run() and BlockSelfTest.Run(prepared: true) are different tests.
    static IEnumerable<string[]> SelfTests(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var branches = new Dictionary<SyntaxNode, HashSet<string>>();
        var recognized = new HashSet<int>();
        foreach (var value in ToolIndexRule.ArgumentValues(tree, includeContains: true))
        {
            var branch = value.Ancestors().FirstOrDefault(n => n switch
            {
                IfStatementSyntax i => i.Condition.Span.Contains(value.Span),
                ConditionalExpressionSyntax c => c.Condition.Span.Contains(value.Span),
                SwitchSectionSyntax s => s.Labels.Any(label => label.Span.Contains(value.Span)),
                SwitchExpressionArmSyntax a => a.Pattern.Span.Contains(value.Span),
                _ => false,
            }) ?? value.Ancestors().OfType<BinaryExpressionSyntax>().LastOrDefault(b => b.IsKind(SyntaxKind.LogicalOrExpression))
               ?? value; // a comparison held in a local bool or used as a statement guard
            foreach (var literal in value.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>())
            {
                var flag = literal.Token.ValueText;
                if (!SelfTestFlag(flag)) continue;
                recognized.Add(literal.SpanStart);
                if (!branches.TryGetValue(branch, out var flags)) branches[branch] = flags = new(StringComparer.Ordinal);
                flags.Add(flag);
            }
        }

        // A new parser must never silently drop a probe. Check each occurrence, even when another
        // probe (or another line here) already accounts for the same spelling. Comments are trivia.
        foreach (var literal in tree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>())
        {
            if (recognized.Contains(literal.SpanStart) || !SelfTestFlag(literal.Token.ValueText)) continue;
            if (literal.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                && call.Expression.ToString() is "Console.WriteLine" or "Console.Write" or "Console.Error.WriteLine" or "Console.Error.Write")
                continue;
            int line = literal.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            throw new InvalidDataException($"line {line}: unrecognized self-test flag {literal.Token.ValueText}. Check the dispatch or extend the argument reader.");
        }

        // A second read of an alias (for instance to select quiet output) is not another test.
        // Inconsistent alias sets need a decision, since either guessing or dropping one can hide a test.
        var groups = new List<HashSet<string>>();
        foreach (var group in branches.Values)
        {
            if (branches.Values.Any(group.IsProperSubsetOf) || groups.Any(group.SetEquals)) continue;
            if (groups.Any(group.Overlaps))
                throw new InvalidDataException($"ambiguous self-test aliases: {string.Join(", ", group)}");
            groups.Add(group);
        }
        return groups.Select(g => g.Order(StringComparer.Ordinal).ToArray());

        static bool SelfTestFlag(string text) => text.StartsWith("--", StringComparison.Ordinal)
            && Regex.IsMatch(text, @"\A--[a-zA-Z0-9_-]*self-?test\z");
    }

    /// <summary>The runners a tree holds under a configuration, and every reason the plan itself is unsound.</summary>
    internal static (List<Runner> Runners, List<string> Problems) Plan(string root, Config cfg, string? build = null, string? moduleBuild = null)
    {
        var runners = new List<Runner>();
        var problems = new List<string>();
        var excluded = new HashSet<string>(cfg.Excluded.Select(e => Norm(e.Path)), StringComparer.OrdinalIgnoreCase);
        var fullOnly = new HashSet<string>(cfg.FullOnly.Select(e => Norm(e.Path)), StringComparer.OrdinalIgnoreCase);
        var withArgs = (cfg.WithArgs ?? Array.Empty<(string, string[], string)>()).ToDictionary(e => Norm(e.Item1), e => e.Item2, StringComparer.OrdinalIgnoreCase);

        foreach (var (path, _) in cfg.Excluded)
            if (!File.Exists(Path.Combine(root, path)))
                problems.Add($"the exclusion {path} names no file: a moved or renamed runner would hide behind it");
        foreach (var (path, _, _) in cfg.WithArgs ?? Array.Empty<(string, string[], string)>())
            if (!File.Exists(Path.Combine(root, path)))
                problems.Add($"the argument row {path} names no file: a moved or renamed runner would hide behind it");
        foreach (var (path, _) in cfg.FullOnly)
            if (!File.Exists(Path.Combine(root, path)) && !(cfg.ProbeRoots ?? new[] { "_geometry-harness" }).Any(pr => Directory.Exists(Path.Combine(root, pr, path))))
                problems.Add($"the --full runner {path} names nothing in this tree");
        var alone = new HashSet<string>((cfg.Alone ?? Array.Empty<(string, string)>()).Select(e => Norm(e.Item1)), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, _) in cfg.Alone ?? Array.Empty<(string, string)>())
            if (!File.Exists(Path.Combine(root, path)) && !(cfg.ProbeRoots ?? new[] { "_geometry-harness" }).Any(pr => Directory.Exists(Path.Combine(root, pr, path))))
                problems.Add($"the run-alone mark {path} names no file: a moved or renamed runner would run beside others");

        foreach (var folder in cfg.PythonFolders)
        {
            var dir = Path.Combine(root, folder);
            var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "test_*.py").OrderBy(f => f, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
            if (files.Length == 0) { problems.Add($"no test_*.py runner found under {folder}"); continue; }
            foreach (var f in files)
            {
                var rel = Norm(Path.GetRelativePath(root, f));
                if (excluded.Contains(rel)) continue;
                var extra = withArgs.TryGetValue(rel, out var a) ? a : Array.Empty<string>();
                runners.Add(new Runner(extra.Length > 0 ? rel + " " + string.Join(" ", extra) : rel, "python", new[] { rel }.Concat(extra).ToArray(), fullOnly.Contains(rel), rel, alone.Contains(rel)));
            }
        }
        foreach (var single in cfg.PythonSingles)
        {
            if (!File.Exists(Path.Combine(root, single))) { problems.Add($"the runner {single} does not exist"); continue; }
            runners.Add(new Runner(single, "python", new[] { single }, fullOnly.Contains(Norm(single)), Norm(single), alone.Contains(Norm(single))));
        }

        // probe folders, in root order: the first root is SkyWright's (its build), any other the module's (its own build)
        var probeRoots = cfg.ProbeRoots ?? new[] { "_geometry-harness" };
        var probeDirs = new List<(string Dir, bool Module)>();
        for (int k = 0; k < probeRoots.Length; k++)
        {
            var pr = Path.Combine(root, probeRoots[k]);
            var dirs = Directory.Exists(pr) ? Directory.GetDirectories(pr).OrderBy(d => d, StringComparer.Ordinal).Where(d => File.Exists(Path.Combine(d, "Program.cs"))).ToList() : new List<string>();
            if (dirs.Count == 0) { problems.Add($"no probe (a folder with a Program.cs) found under {probeRoots[k]}"); continue; }
            probeDirs.AddRange(dirs.Select(d => (d, k > 0)));
        }
        var required = cfg.RequiredSelfTestFlags.ToHashSet(StringComparer.Ordinal);
        var covered = (cfg.CoveredBy ?? []).ToDictionary(e => e.Name, e => e.Runner, StringComparer.Ordinal);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var checks = new List<Runner>();
        foreach (var (d, module) in probeDirs)
        {
            var probe = Path.GetFileName(d);
            var source = Norm(Path.GetRelativePath(root, d));
            try
            {
                foreach (var flags in SelfTests(File.ReadAllText(Path.Combine(d, "Program.cs"))))
                {
                    required.ExceptWith(flags);
                    var flag = flags[0];
                    var name = $"{probe} {flag}";
                    if (!found.TryAdd(name, source)) problems.Add($"{name} appears in both {found[name]} and {source}");
                    if (covered.ContainsKey(name)) continue;
                    checks.Add(new Runner(name, module ? ModuleProbeExe(moduleBuild, probe) : ProbeExe(build, probe),
                                          new[] { flag }, fullOnly.Contains(probe), source, alone.Contains(probe)));
                }
            }
            catch (InvalidDataException e) { problems.Add($"{source}/Program.cs: {e.Message}"); }
        }
        foreach (var flag in required) problems.Add($"no probe carries the self-test flag {flag}");

        // Keep the existing flag groups in plan order, then the newly discovered checks in probe order.
        int Group(Runner r)
        {
            int index = Array.IndexOf(cfg.RequiredSelfTestFlags, r.Args[0]);
            return index < 0 ? int.MaxValue : index;
        }
        runners.AddRange(checks.OrderBy(Group));
        foreach (var (name, owner) in covered)
        {
            if (!found.TryGetValue(name, out var source))
            {
                problems.Add($"the coverage row for {name} names no self-test dispatch");
                continue;
            }
            var runner = runners.FirstOrDefault(r => r.Name == owner && !r.FullOnly);
            if (runner is null && !excluded.Contains(owner))
            {
                problems.Add($"the runner covering {name} is missing from the default plan: {owner}");
                continue;
            }
            if (InModule(source, cfg) != InModule(runner?.Source ?? owner, cfg))
                problems.Add($"{owner} covers {name} in a different area");
            if (owner.EndsWith(".py", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(root, owner)))
            {
                // Require the wrapper's actual run([program, "flag", ...]) form. A comment or
                // a mention in a usage message does not establish that the wrapper calls it.
                var flag = name[(name.LastIndexOf(' ') + 1)..];
                var call = @"(?m)^[ \t]*(?:\w+\s*=\s*)?(?:subprocess\.)?run\(\s*\[[^,\]\r\n]+,\s*[""']"
                         + Regex.Escape(flag) + @"[""']\s*[,\]]";
                if (!Regex.IsMatch(File.ReadAllText(Path.Combine(root, owner)), call))
                    problems.Add($"{owner} has no recognized run call for {name}");
            }
        }
        var harness = Path.Combine(root, "_geometry-harness");
        foreach (var probe in cfg.SuiteProbes)
        {
            var d = Path.Combine(harness, probe);
            if (!Directory.Exists(d)) { problems.Add($"the suite probe {probe} does not exist"); continue; }
            runners.Add(new Runner(probe, ProbeExe(build, probe), Array.Empty<string>(), fullOnly.Contains(probe), Norm(Path.GetRelativePath(root, d)), alone.Contains(probe)));
        }
        return (runners, problems);
    }

    /// <summary>The probe's exe in the build, where the build's layout puts it (the run then fails, named, when it is not built).</summary>
    static string ProbeExe(string? build, string probe) =>
        build is null ? Path.Combine("(no build)", probe + ".exe") : CheckoutLayout.ProgramExe(build, probe);

    /// <summary>A module probe's exe in the module's build, where its marker puts it.</summary>
    static string ModuleProbeExe(string? moduleBuild, string probe) =>
        moduleBuild is null ? Path.Combine("(no module build)", probe + ".exe") : IntegrationLayout.ProgramExe(moduleBuild, probe);

    static Outcome Run(string repo, Runner r, IReadOnlyDictionary<string, string>? env = null, string? decoyRoot = null)
    {
        var sw = Stopwatch.StartNew();
        var tail = new Queue<string>();
        var marked = new List<string>();   // a red case's own line, which a long runner's last lines may not reach
        void Keep(string? s)
        {
            if (s is null) return;
            lock (tail)
            {
                var t = s.TrimStart();
                if ((t.StartsWith("FAIL", StringComparison.Ordinal) || t.StartsWith("RED ", StringComparison.Ordinal)) && marked.Count < 40) marked.Add(s);
                tail.Enqueue(s); while (tail.Count > 25) tail.Dequeue();
            }
        }
        List<string> Tail()
        {
            lock (tail)
            {
                var last = tail.ToList();
                var early = marked.Where(m => !last.Contains(m)).ToList();
                return early.Count == 0 ? last : early.Append("...").Concat(last).ToList();
            }
        }
        if (r.Exe != "python" && !File.Exists(r.Exe)) return new Outcome(-1, 0, new List<string> { $"not built: {r.Exe}" });
        var psi = new ProcessStartInfo(r.Exe) { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in r.Args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = SuiteRunLog;
        psi.Environment["SKYWRIGHT_DATA_DIR"] = DecoyFor(decoyRoot ?? DecoyRoot, r);   // a suite that drops the folder lands here, by name
        // a suite whose program is not built fails here instead of skipping (buildlayout.require_built): a skipped run
        // exits 0, so a moved program would otherwise pass this guard by running less
        psi.Environment["SKYWRIGHT_REQUIRE_BUILT"] = "1";
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => Keep(e.Data);
        p.ErrorDataReceived += (_, e) => Keep(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (!p.WaitForExit(TimeSpan.FromMinutes(20)))
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            Keep("stopped after 20 minutes");
            return new Outcome(-2, sw.Elapsed.TotalSeconds, Tail());
        }
        p.WaitForExit();
        return new Outcome(p.ExitCode, sw.Elapsed.TotalSeconds, Tail());
    }

    /// <summary>The user's own run store. It is machine-wide: any program started without a run-log folder writes it,
    /// the lock tool that holds this very job among them, so a change to it during the suites is not a suite's by itself.</summary>
    static string UserStoreDir => global::SkyWright.RunLog.RunPaths.UserStoreDir;

    /// <summary>One runner's stand-in user store under <paramref name="root"/>: its name made safe for a folder, cut short,
    /// with a hash of the whole name so two runners never share one.</summary>
    internal static string DecoyFor(string root, Runner r)
    {
        var safe = new string(r.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        if (safe.Length > 40) safe = safe[..40];
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(r.Name)))[..8].ToLowerInvariant();
        return Path.Combine(root, safe + "-" + hash);
    }

    /// <summary>The run ids a store holds, each with its op: from the events and live-record file names and from the
    /// history lines. Read only, sharing the files with their writers; an unreadable line or file is skipped.</summary>
    internal static Dictionary<string, string> StoreRuns(string storeDir)
    {
        var runs = new Dictionary<string, string>(StringComparer.Ordinal);
        static string OpOf(string runId) { var parts = runId.Split('-'); return parts.Length > 2 ? string.Join("-", parts[..^2]) : runId; }
        foreach (var (sub, ext) in new[] { ("events", "*.jsonl"), ("active", "*.json") })
        {
            var d = Path.Combine(storeDir, sub);
            if (!Directory.Exists(d)) continue;
            try { foreach (var f in Directory.EnumerateFiles(d, ext)) { var id = Path.GetFileNameWithoutExtension(f); runs.TryAdd(id, OpOf(id)); } }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var history = Path.Combine(storeDir, "history.jsonl");
        if (File.Exists(history))
        {
            try
            {
                using var s = new FileStream(history, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var rd = new StreamReader(s);
                for (string? line; (line = rd.ReadLine()) is not null;)
                {
                    if (line.Length == 0) continue;
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(line);
                        if (doc.RootElement.TryGetProperty("runId", out var id) && id.GetString() is { Length: > 0 } rid)
                            runs[rid] = doc.RootElement.TryGetProperty("op", out var op) && op.GetString() is { Length: > 0 } o ? o : OpOf(rid);
                    }
                    catch (System.Text.Json.JsonException) { }
                }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return runs;
    }

    /// <summary>What the stores say after the suites. <c>Escaped</c>: one sentence per runner that wrote its stand-in user
    /// store under <paramref name="decoyRoot"/>, which only a runner that dropped the guard's run-log folder does; each fails
    /// the guard. <c>Note</c>: the ops of the runs that appeared in the user's own store <paramref name="userStore"/> since
    /// <paramref name="userBefore"/>, or null when none did. That store is machine-wide and its records carry nothing that
    /// ties them to this guard (the pid is the writing process's, often a grandchild long gone; a stamp such as a session id
    /// would change the bytes the suites compare, and a suite that cleared its environment would lose it anyway), so it is
    /// said, never failed on.</summary>
    internal static (List<string> Escaped, string? Note) StoreFindings(string decoyRoot, IReadOnlyList<Runner> runners, string userStore, IReadOnlyDictionary<string, string> userBefore)
    {
        var escaped = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static int Files(string d) { try { return Directory.Exists(d) ? Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Count() : 0; } catch { return 0; } }
        static string Ops(IEnumerable<string> ops) { var l = ops.Distinct(StringComparer.Ordinal).OrderBy(o => o, StringComparer.Ordinal).ToList(); return l.Count == 0 ? "no run record readable" : "ops: " + string.Join(", ", l); }
        foreach (var r in runners)
        {
            var d = DecoyFor(decoyRoot, r);
            known.Add(Path.GetFullPath(d));
            int n = Files(d);
            if (n == 0) continue;
            var runs = StoreRuns(Path.Combine(d, "runs"));
            escaped.Add($"{r.Name} wrote {n} file(s) to its stand-in user store {d} ({runs.Count} run(s), {Ops(runs.Values)}): it dropped the run-log folder this guard gives it, so give the suite its own SKYWRIGHT_RUNLOG_DIR, or put back the caller's after changing it");
        }
        if (Directory.Exists(decoyRoot))
            foreach (var d in Directory.EnumerateFileSystemEntries(decoyRoot).Where(e => !known.Contains(Path.GetFullPath(e))).OrderBy(e => e, StringComparer.Ordinal))
                escaped.Add($"something this guard started wrote {d} under the stand-in user stores but in no runner's own folder: a suite dropped the run-log folder and changed SKYWRIGHT_DATA_DIR too, so give it its own SKYWRIGHT_RUNLOG_DIR");
        var added = StoreRuns(userStore).Where(kv => !userBefore.ContainsKey(kv.Key)).ToList();
        string? note = added.Count == 0 ? null
            : $"{added.Count} run(s) appeared in the user's own run store {userStore} during the suites ({Ops(added.Select(kv => kv.Value))}); that store is machine-wide (the lock tool holding this job and any other session's programs write it), so this is not failed on: if an op here is a suite's, that suite cleared its whole environment, so give it its own SKYWRIGHT_RUNLOG_DIR";
        return (escaped, note);
    }

    /// <summary>The run log's known answer: a probe started here, with the user's store moved to a decoy (SKYWRIGHT_DATA_DIR),
    /// writes its run record to <see cref="SuiteRunLog"/> and nothing to the decoy.</summary>
    static IEnumerable<(bool Ok, string Label)> RunLogCheck(string repo, string build)
    {
        var decoy = Path.Combine(Path.GetTempPath(), "skywright-harness-suites-decoy-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            static int Lines(string f) => File.Exists(f) ? File.ReadLines(f).Count(l => l.Length > 0) : 0;
            string ours = Path.Combine(SuiteRunLog, "history.jsonl"), shared = Path.Combine(decoy, "runs", "history.jsonl");
            int before = Lines(ours);
            var probe = new Runner("contactprobe", ProbeExe(build, "contactprobe"),
                                   new[] { "--base", Path.Combine(decoy, "no-such-base.json"), "--emit", Path.Combine(decoy, "e.json") }, false);
            var (code, _, tail) = Run(repo, probe, new Dictionary<string, string> { ["SKYWRIGHT_DATA_DIR"] = decoy });
            int added = Lines(ours) - before, leaked = Lines(shared);
            yield return (code == 2 && added >= 1 && leaked == 0,
                          $"a probe started by the guard (contactprobe refusing a missing --base, exit {code}) wrote {added} run record(s) to the guard's run log and {leaked} to the user's store (a decoy here)"
                          + (code != 2 ? ": " + string.Join(" | ", tail.TakeLast(3)) : ""));

            // a planted runner that drops the run-log folder (as test_records_parallel.py case 20 once did) and starts a
            // probe: started as the guard starts a suite, its run must land in its own stand-in store, by its name
            var stands = Path.Combine(decoy, "stand-ins");
            var script = Path.Combine(decoy, "planted_drop.py");
            Directory.CreateDirectory(decoy);
            File.WriteAllText(script,
                "import os, subprocess, sys\n" +
                "env = dict(os.environ)\n" +
                "env.pop('SKYWRIGHT_RUNLOG_DIR', None)\n" +
                "sys.exit(0 if subprocess.run(sys.argv[1:], env=env).returncode == 2 else 1)\n");
            var planted = new Runner("planted-drops-the-run-log-folder", "python",
                                     new[] { script, ProbeExe(build, "contactprobe"), "--base", Path.Combine(decoy, "no-such-base.json"), "--emit", Path.Combine(decoy, "e2.json") }, false);
            int oursBefore = Lines(ours);
            var (pcode, _, ptail) = Run(repo, planted, null, stands);
            var (escaped, _) = StoreFindings(stands, new[] { planted }, Path.Combine(decoy, "no-user-store"), new Dictionary<string, string>());
            int oursAdded = Lines(ours) - oursBefore;
            yield return (pcode == 0 && oursAdded == 0 && escaped.Count == 1 && escaped[0].StartsWith(planted.Name + " wrote ", StringComparison.Ordinal) && escaped[0].Contains("ops: contactprobe"),
                          $"a planted runner that drops the run-log folder and starts contactprobe (exit {pcode}) wrote {oursAdded} record(s) to the guard's run log and is named by the stand-in store check: "
                          + (escaped.Count == 0 ? "nothing found" : string.Join(" | ", escaped)) + (pcode != 0 ? ": " + string.Join(" | ", ptail.TakeLast(3)) : ""));
        }
        finally { try { Directory.Delete(decoy, true); } catch { /* temp cleanup best-effort */ } }
    }

    /// <summary>The guard's own known answers, on fixture trees in a temp folder.</summary>
    internal static IEnumerable<(bool Ok, string Label)> SelfCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), "hc-harness-suites-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Touch(string rel, string text = "") { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            Touch("t/test_a.py"); Touch("t/test_b.py"); Touch("s/test_one.py");
            Touch("_geometry-harness/probe1/Program.cs", "if (args[0] == \"--self-test\") {}");
            var cfg = new Config(new[] { "t" }, new[] { "s/test_one.py" }, new[] { "--self-test" }, Array.Empty<string>(),
                                 new[] { ("t/test_b.py", "fixture") }, Array.Empty<(string, string)>());

            var (ok, okProblems) = Plan(root, cfg);
            yield return (okProblems.Count == 0 && ok.Select(r => r.Name).SequenceEqual(new[] { "t/test_a.py", "s/test_one.py", "probe1 --self-test" }),
                          "a complete tree plans every runner but the excluded one: " + string.Join(", ", ok.Select(r => r.Name)) + (okProblems.Count > 0 ? " | " + string.Join("; ", okProblems) : ""));

            Directory.CreateDirectory(Path.Combine(root, "empty"));
            var (_, emptyProblems) = Plan(root, cfg with { PythonFolders = new[] { "t", "empty" } });
            yield return (emptyProblems.Any(p => p.Contains("no test_*.py runner found under empty")),
                          "a folder that holds no runner fails the plan: " + string.Join("; ", emptyProblems));

            var (_, staleProblems) = Plan(root, cfg with { Excluded = new[] { ("t/test_gone.py", "fixture") } });
            yield return (staleProblems.Any(p => p.Contains("t/test_gone.py names no file")),
                          "an exclusion that names no file fails the plan: " + string.Join("; ", staleProblems));

            var (argRun, argProblems) = Plan(root, cfg with { WithArgs = new[] { ("t/test_a.py", new[] { "--code-only" }, "fixture") } });
            var argRunner = argRun.FirstOrDefault(r => r.Args.Length > 0 && r.Args[0] == "t/test_a.py");
            yield return (argProblems.Count == 0 && argRunner is not null && argRunner.Args.SequenceEqual(new[] { "t/test_a.py", "--code-only" }),
                          "an argument row runs its runner with those arguments: " + (argRunner is null ? "not planned" : string.Join(" ", argRunner.Args)));

            var (_, staleArgProblems) = Plan(root, cfg with { WithArgs = new[] { ("t/test_gone.py", new[] { "--code-only" }, "fixture") } });
            yield return (staleArgProblems.Any(p => p.Contains("t/test_gone.py names no file")),
                          "an argument row that names no file fails the plan: " + string.Join("; ", staleArgProblems));

            Touch("mod/probe2/Program.cs", "if (args[0] == \"--self-test\") {}");
            var (two, twoProblems) = Plan(root, cfg with { ProbeRoots = new[] { "_geometry-harness", "mod" } }, "B", "M");
            var p2 = two.FirstOrDefault(r => r.Name == "probe2 --self-test");
            yield return (twoProblems.Count == 0 && p2 is not null && p2.Exe.StartsWith("M", StringComparison.Ordinal) && two.Any(r => r.Name == "probe1 --self-test" && r.Exe.StartsWith("B", StringComparison.Ordinal)),
                          "a probe under a second root runs from the module's build, the first root's from SkyWright's: " + string.Join(", ", two.Select(r => r.Name + "=" + r.Exe)) + (twoProblems.Count > 0 ? " | " + string.Join("; ", twoProblems) : ""));
            var (_, noRootProblems) = Plan(root, cfg with { ProbeRoots = new[] { "_geometry-harness", "empty" } });
            yield return (noRootProblems.Any(p => p.Contains("no probe (a folder with a Program.cs) found under empty")),
                          "a probe root that holds no probe fails the plan: " + string.Join("; ", noRootProblems));

            var (_, flagProblems) = Plan(root, cfg with { RequiredSelfTestFlags = new[] { "--no-such-selftest" } });
            yield return (flagProblems.Any(p => p.Contains("no probe carries the self-test flag --no-such-selftest")),
                          "a self-test flag that no probe carries fails the plan: " + string.Join("; ", flagProblems));

            // run-alone marks: by file or probe name, like the --full rows; one that names nothing fails the plan
            var (marked, markProblems) = Plan(root, cfg with { Alone = new[] { ("t/test_a.py", "fixture"), ("probe1", "fixture") } });
            var markedNames = marked.Where(r => r.Alone).Select(r => r.Name).ToList();
            yield return (markProblems.Count == 0 && markedNames.SequenceEqual(new[] { "t/test_a.py", "probe1 --self-test" }),
                          "a run-alone mark marks its runner, by file or by probe: " + string.Join(", ", markedNames) + (markProblems.Count > 0 ? " | " + string.Join("; ", markProblems) : ""));
            var (_, staleMarkProblems) = Plan(root, cfg with { Alone = new[] { ("t/test_gone.py", "fixture") } });
            yield return (staleMarkProblems.Any(p => p.Contains("run-alone mark t/test_gone.py names no file")),
                          "a run-alone mark that names no file fails the plan: " + string.Join("; ", staleMarkProblems));

            // the areas: by root, app outside the module's root and module inside it, together exactly the whole plan
            Touch("mod/tests/test_m.py");
            var areaCfg = cfg with { PythonFolders = new[] { "t", "mod/tests" }, ProbeRoots = new[] { "_geometry-harness", "mod" }, ModuleRoot = "mod" };
            var (whole, areaProblems) = Plan(root, areaCfg, "B", "M");
            var app = InArea(whole, areaCfg, Area.App);
            var module = InArea(whole, areaCfg, Area.Module);
            var both = InArea(whole, areaCfg, Area.All);
            bool sameAsWhole = app.Concat(module).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal)
                                  .SequenceEqual(whole.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal));
            yield return (areaProblems.Count == 0 && app.Count > 0 && module.Count > 0 && sameAsWhole && both.SequenceEqual(whole)
                          && app.All(r => !r.Source.StartsWith("mod/", StringComparison.Ordinal)) && module.All(r => r.Source.StartsWith("mod/", StringComparison.Ordinal))
                          && AreaSentence(Area.App, whole, app, areaCfg).Contains($"the module's {module.Count} runners are not run here"),
                          $"each area selects by root and the two make the whole: app {string.Join(", ", app.Select(r => r.Name))} | module {string.Join(", ", module.Select(r => r.Name))} | whole {whole.Count}"
                          + (areaProblems.Count > 0 ? " | " + string.Join("; ", areaProblems) : ""));

            Touch("_geometry-harness/probe1/Program.cs", """
                // if (args[0] == "--comment-selftest") return 1;
                Console.WriteLine("--help-self-test");
                if (args[0] == "--self-test" || args[0] == "--selftest") return MainCheck();
                if (args[0] == "--fresh-selftest") return AnotherCheck();
                if (args.Contains("--other-self-test")) return LastCheck();
                """);
            var (extra, extraProblems) = Plan(root, cfg);
            var flags = extra.Where(r => r.Source == "_geometry-harness/probe1").Select(r => r.Name).ToList();
            yield return (extraProblems.Count == 0 && flags.Count == 3 && flags.Contains("probe1 --self-test")
                          && flags.Contains("probe1 --fresh-selftest") && flags.Contains("probe1 --other-self-test"),
                          "discover unlisted dispatches, count aliases once and ignore comments and help: " + string.Join(", ", flags));

            Touch("t/test_a.py", "result = subprocess.run([exe, '--fresh-selftest'])");
            var via = cfg with { CoveredBy = [("probe1 --fresh-selftest", "t/test_a.py")] };
            var (wrapped, wrapperProblems) = Plan(root, via);
            var (_, staleFlag) = Plan(root, cfg with { CoveredBy = [("probe1 --gone-selftest", "t/test_a.py")] });
            var (_, staleWrapper) = Plan(root, cfg with { CoveredBy = [("probe1 --fresh-selftest", "t/test_gone.py")] });
            yield return (wrapperProblems.Count == 0 && !wrapped.Any(r => r.Name == "probe1 --fresh-selftest")
                          && staleFlag.Any(p => p.Contains("probe1 --gone-selftest")) && staleWrapper.Any(p => p.Contains("t/test_gone.py")),
                          "a wrapper replaces one direct run and both ends of its coverage row must exist");

            Touch("t/test_a.py", "# run([exe, '--fresh-selftest'])\nprint('--fresh-selftest')");
            var (_, dropped) = Plan(root, via);
            Touch("mod/tests/test_m.py", "result = run([exe, '--fresh-selftest'])");
            var (_, crossed) = Plan(root, areaCfg with { CoveredBy = [("probe1 --fresh-selftest", "mod/tests/test_m.py")] });
            yield return (dropped.Any(p => p.Contains("no recognized run call for probe1 --fresh-selftest"))
                          && crossed.Any(p => p.Contains("different area")),
                          "coverage fails if a wrapper stops calling the flag or runs in the other area");

            Touch("_geometry-harness/probe1/Program.cs", """
                // if (args[0] == "--self-test") return Removed();
                Console.WriteLine("--self-test");
                switch (args[0])
                {
                    case "--selftest": return Primary();
                    case "--another-self-test": return Secondary();
                }
                """);
            var (switched, missing) = Plan(root, cfg);
            yield return (missing.Any(p => p.Contains("no probe carries the self-test flag --self-test"))
                          && switched.Any(r => r.Name == "probe1 --selftest") && switched.Any(r => r.Name == "probe1 --another-self-test"),
                          "switch labels are dispatches and help text cannot satisfy a required flag");

            // A dispatch can be recorded before the branch that uses it. The surrounding switch
            // is unrelated to those two booleans. Re-reading one alias must not schedule another run.
            Touch("_geometry-harness/probe1/Program.cs", """
                if (args[0] == "--self-test" || args[0] == "--selftest") return MainCheck();
                if (args.Contains("--selftest")) quiet = true;
                switch (mode)
                {
                    case 1:
                        bool first = args[0] == "--first-selftest";
                        bool second = args.Contains("--v2-self-test");
                        return first ? First() : second ? Second() : 0;
                }
                """);
            var (held, heldProblems) = Plan(root, cfg);
            var names = held.Where(r => r.Source == "_geometry-harness/probe1").Select(r => r.Args[0]).ToArray();
            yield return (heldProblems.Count == 0 && names.Length == 3 && names.Contains("--self-test")
                          && names.Contains("--first-selftest") && names.Contains("--v2-self-test"),
                          "held flags remain distinct and a repeated alias runs once: " + string.Join(", ", names));

            Touch("_geometry-harness/probe1/Program.cs", """
                if (args[0] == "--self-test" || args[0] == "--selftest") return First();
                if (args[0] == "--selftest" || args[0] == "--other-selftest") return Second();
                """);
            var (_, ambiguous) = Plan(root, cfg);
            yield return (ambiguous.Any(p => p.Contains("ambiguous self-test aliases")),
                          "partly overlapping sets of aliases fail the plan");

            // A good dispatch in a second probe cannot hide an unsupported parser in this one.
            Touch("_geometry-harness/probe1/Program.cs", """if (CustomParser("--self-test")) return Run();""");
            var (_, unknown) = Plan(root, areaCfg);
            yield return (unknown.Any(p => p.Contains("probe1/Program.cs") && p.Contains("--self-test")),
                          "an unrecognized use of a self-test flag names the probe and flag in a plan failure");

            // the run itself, on stand-in runners that each take a moment and note when they ran
            (Outcome?[] Results, List<(string Name, double Start, double End)> Spans, int Most, List<string> Order) Fake(IReadOnlyList<Runner> rs, int jobs, string? failing = null)
            {
                var clock = Stopwatch.StartNew();
                var spans = new List<(string, double, double)>();
                var order = new List<string>();
                int now = 0, most = 0;
                var g = new object();
                var res = Execute(rs, jobs, true, r =>
                {
                    double s;
                    lock (g) { s = clock.Elapsed.TotalMilliseconds; most = Math.Max(most, ++now); }
                    Thread.Sleep(150);
                    lock (g) { now--; spans.Add((r.Name, s, clock.Elapsed.TotalMilliseconds)); }
                    return new Outcome(r.Name == failing ? 1 : 0, 1.5, new List<string> { r.Name == failing ? "the stand-in failed here" : "ok" });
                }, (i, _) => order.Add(rs[i].Name));
                return (res, spans, most, order);
            }
            var six = Enumerable.Range(1, 6).Select(n => new Runner($"r{n}", "python", Array.Empty<string>(), false, $"t/r{n}.py", Alone: n == 3)).ToList();

            var four = Fake(six, 4);
            var a3 = four.Spans.Single(s => s.Name == "r3");
            var beside3 = four.Spans.Where(s => s.Name != "r3" && s.Start < a3.End && a3.Start < s.End).Select(s => s.Name).ToList();
            yield return (beside3.Count == 0 && four.Most >= 2,
                          $"a runner marked alone runs with nothing beside it, the others side by side: beside r3 {(beside3.Count == 0 ? "nothing" : string.Join(", ", beside3))}; most at once {four.Most}");

            var plain = six.Select(r => r with { Alone = false }).ToList();
            var failed = Fake(plain, 4, failing: "r4");
            var text = new StringWriter();
            int failCount = Report(plain, failed.Results, text);
            var lines = text.ToString().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var verdicts = lines.Where(l => l.StartsWith("  PASS  ", StringComparison.Ordinal) || l.StartsWith("  FAIL  ", StringComparison.Ordinal)).Select(l => l[8..].Split(' ')[0]).ToList();
            yield return (failCount == 1 && failed.Most >= 2 && lines.Contains("  FAIL  r4 exited 1 in 1.5s") && lines.Contains("        | the stand-in failed here")
                          && verdicts.SequenceEqual(plain.Select(r => r.Name)),
                          $"a failing runner fails a parallel run, its lines shown, the verdicts in plan order: {failCount} failed, most at once {failed.Most}, order {string.Join(" ", verdicts)}");

            var one = Fake(six, 1);
            var again = Fake(six, 4);
            yield return (one.Order.SequenceEqual(six.Select(r => r.Name)) && one.Most == 1 && again.Most >= 2
                          && again.Order.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(one.Order.OrderBy(n => n, StringComparer.Ordinal)),
                          $"--jobs 1 and --jobs 4 run the same runners, --jobs 1 in plan order one at a time: {string.Join(" ", one.Order)} (most {one.Most}) | {string.Join(" ", again.Order)} (most {again.Most})");

            // the stores, on stand-in runners side by side: one drops the run-log folder and writes its stand-in user store;
            // meanwhile a program the guard did not start (the lock tool holding the job, say) writes the user's own store
            var stands = Path.Combine(root, "stand-ins");
            var userStore = Path.Combine(root, "user-store", "runs");
            void Record(string store, string op, int n)
            {
                var id = $"{op}-20261130T120000{n:000}-0000000{n}";
                Directory.CreateDirectory(Path.Combine(store, "events"));
                File.WriteAllText(Path.Combine(store, "events", id + ".jsonl"), "{}\n");
                File.AppendAllText(Path.Combine(store, "history.jsonl"), $"{{\"schemaVersion\": 1, \"runId\": \"{id}\", \"op\": \"{op}\"}}\n");
            }
            Record(userStore, "earlier-run", 1);
            var userBefore = StoreRuns(userStore);
            var escaper = plain[1];
            Execute(plain, 4, true, r =>
            {
                if (r == escaper) Record(Path.Combine(DecoyFor(stands, r), "runs"), "planted-escape", 2);
                if (r == plain[4]) { Record(userStore, "idle-lock-hold", 3); Record(userStore, "held-job", 4); }
                return new Outcome(0, 0, new List<string>());
            }, (_, _) => { });
            var (esc, note) = StoreFindings(stands, plain, userStore, userBefore);
            yield return (esc.Count == 1 && esc[0].StartsWith($"{escaper.Name} wrote ", StringComparison.Ordinal) && esc[0].Contains("ops: planted-escape") && esc[0].Contains("SKYWRIGHT_RUNLOG_DIR"),
                          $"a runner that drops the run-log folder fails the guard, named with its op: {(esc.Count == 0 ? "nothing found" : string.Join(" | ", esc))}");
            yield return (note is not null && note.Contains("ops: held-job, idle-lock-hold") && note.Contains("2 run(s)") && !esc.Any(e => e.Contains("idle-lock-hold")),
                          $"runs another program writes to the user's own store during the suites are a note, not a failure: {note ?? "no note"}");
            var (none, quiet) = StoreFindings(stands, plain.Where(r => r != escaper).ToList(), userStore, StoreRuns(userStore));
            Directory.CreateDirectory(Path.Combine(stands, "stray"));
            var (stray, _) = StoreFindings(stands, plain, userStore, StoreRuns(userStore));
            yield return (none.Count == 1 && none[0].Contains("in no runner's own folder") && quiet is null && stray.Any(e => e.Contains("stray") && e.Contains("in no runner's own folder")),
                          $"a stand-in store that is no runner's own fails unnamed, and an unchanged user store says nothing: {string.Join(" | ", stray)}");

            bool jobsRefused = !TryOptions(new[] { "--jobs", "0" }, out _, out _, out var jobsWhy) && jobsWhy.StartsWith("--jobs needs", StringComparison.Ordinal);
            bool areaRefused = !TryOptions(new[] { "--area", "apps" }, out _, out _, out var areaWhy) && areaWhy.Contains("not 'apps'");
            bool read = TryOptions(new[] { "--full", "--jobs", "2", "--area", "module" }, out int j2, out var a2, out _) && j2 == 2 && a2 == Area.Module;
            bool dflt = TryOptions(Array.Empty<string>(), out int jd, out var ad, out _) && jd == DefaultJobs && ad == Area.All;
            yield return (jobsRefused && areaRefused && read && dflt,
                          $"--jobs and --area are read, a wrong value refused in one sentence: {jobsWhy} | {areaWhy}");
        }
        finally { try { Directory.Delete(root, true); } catch { /* temp cleanup best-effort */ } }
    }

    static string Norm(string p) => p.Replace('\\', '/');
}
