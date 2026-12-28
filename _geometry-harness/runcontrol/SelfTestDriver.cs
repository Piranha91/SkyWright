using SkyWright.Core;
using System.Diagnostics;
using System.Text;
using SkyWright.RunLog;
using SkyWright.Engine;

namespace RunControl;

// The driver loop and the child launch: the cases of tests/test_evalpipeline.py that run the driver over stand-in
// stage bodies (2321, 2323, 2326, 2327) or a stand-in runner (60, 62, 63), and the three built stage bodies run over
// an instance with a stand-in scopeprobe.
public static partial class SelfTest
{
    // A run-log record that writes nothing: a test's run is not a run of this machine.
    internal static Run QuietRun(string mode)
    {
        bool was = RunLog.Enabled;
        RunLog.Enabled = false;
        try { return RunLog.Begin("runcontrol-run", new RunOptions { Mode = mode }); }
        finally { RunLog.Enabled = was; }
    }

    // One driver run with its lines captured: (exit code, standard output, standard error).
    internal static (int exit, string stdout, string stderr) Drive(Driver driver, PipelineArgs args)
    {
        TextWriter o = Report.Out, e = Report.Err;
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Report.Out = stdout;
        Report.Err = stderr;
        try
        {
            int exit;
            try { exit = driver.Run(args); }
            catch (Refusal r)
            {
                stderr.WriteLine(ScanRefusal.Line($"{r.Message}"));
                exit = Exit.Of(r);
            }
            return (exit, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Report.Out = o;
            Report.Err = e;
        }
    }

    // The driver over a stand-in for every stage through bundle: each body records its call, writes one file and
    // accepts, unless `hook` gives it a sentence to refuse with.
    sealed class StandInPipeline(string outDir, PyDict? res = null, PyDict? machine = null, Func<string, RunContext, string, string?>? hook = null)
    {
        public string Out { get; } = outDir;
        public List<string> Calls { get; } = [];

        public (int exit, List<string> ran) Run(PyDict entry)
        {
            Calls.Clear();
            var bodies = new Dictionary<string, StageBody>();
            foreach (string name in Stages.Ported)
                bodies[name] = (ctx, _, sdir) =>
                {
                    Calls.Add(name);
                    if (hook?.Invoke(name, ctx, sdir) is { } why) throw new Refusal(why);
                    string f = PyPath.Join(sdir, name + ".json");
                    File.WriteAllText(f, "{}");
                    return (new PyDict(), [f]);
                };
            var driver = new Driver
            {
                Bodies = bodies, OpenRun = QuietRun, SetsRunLogFolder = false,
                MakeContext = a => new RunContext(entry, machine ?? new PyDict(), a.Out!, "m")
                {
                    ResolveWith = () => D(Py.Copy(res ?? Json("{\"arms\": [], \"subject\": [\"S.esp\"], \"keys\": []}"))),
                },
            };
            int exit = Drive(driver, new PipelineArgs(Entry: "e.json", Out: Out, Through: "bundle")).exit;
            return (exit, Calls.ToList());
        }
    }

    static string Ran(List<string> stages) => string.Join(" ", stages);

    // Three plugins whose headers state 100, 10 and 7 records, and two arms over them.
    static PyDict CountedRes(Temp t)
    {
        var headers = new PyDict();
        foreach (var (name, n) in new[] { ("Base.esm", 100u), ("A.esp", 10u), ("B.esp", 7u) })
        {
            WritePlugin(t.At("plugins/" + name), records: n);
            headers[name] = new PyDict { ["path"] = t.At("plugins/" + name) };
        }
        var res = Json("{\"baseline\": [\"Base.esm\"], \"subject\": [\"A.esp\"], \"keys\": [], \"arms\": [{\"id\": \"subject\", \"plugins\": [\"Base.esm\", \"A.esp\"]}, "
                       + "{\"id\": \"combined\", \"plugins\": [\"Base.esm\", \"A.esp\", \"B.esp\"]}]}");
        res["headers"] = headers;
        return res;
    }

    static void DriverCases()
    {
        Case("case 2321 a patch search change does not rerun the bundle; a mod name change does", () =>
        {
            // the stages from report-plan on are the Python pipeline's, so here a patch search reruns nothing
            using var t = new Temp();
            var p = new StandInPipeline(t.At("run"));
            var basis = Json("{\"evaluation\": {\"budgetMinutes\": 5}, \"modNames\": {\"S.esp\": \"S\"}}");
            var searched = new PyDict(basis) { ["patchSearch"] = "X:/ps.json" };
            var renamed = new PyDict(searched) { ["modNames"] = Json("{\"S.esp\": \"Ess\"}") };
            var (rc1, first) = p.Run(basis);
            var (_, afterSearch) = p.Run(searched);
            var (_, afterNames) = p.Run(renamed);
            if (rc1 != Exit.Ok || Ran(first) != Ran(Stages.Ported.ToList())) return $"the first run ran {Ran(first)} (exit {rc1})";
            if (afterSearch.Count > 0) return $"a patch-search change re-ran {Ran(afterSearch)}";
            return Ran(afterNames) == "bundle" ? null : $"a mod-name change re-ran {Ran(afterNames)}";
        });
        Case("case 2323 a refused stage keeps its accepted receipt so restoring the input restores it", () =>
        {
            using var t = new Temp();
            var p = new StandInPipeline(t.At("run"), hook: (name, _, sdir) =>
            {
                if (name != "bundle") return null;
                if (File.Exists(PyPath.Join(sdir, "made"))) return "bundle/evidence exists from an earlier bundle; move it aside rather than overwrite it.";
                File.WriteAllText(PyPath.Join(sdir, "made"), "1");
                return null;
            });
            var e = Json("{\"evaluation\": {\"budgetMinutes\": 5}, \"modNames\": {\"S.esp\": \"S\"}}");
            var (rc1, first) = p.Run(e);
            var (rc2, changed) = p.Run(new PyDict(e) { ["modNames"] = Json("{\"S.esp\": \"Ess\"}") });
            var (rc3, restored) = p.Run(e);
            if (rc1 != Exit.Ok || Ran(first) != Ran(Stages.Ported.ToList())) return $"the first run ran {Ran(first)} (exit {rc1})";
            if (rc2 != Exit.Refused || Ran(changed) != "bundle") return $"the changed entry ran {Ran(changed)} (exit {rc2})";
            if (rc3 != Exit.Ok || restored.Count > 0) return $"restoring the entry re-ran {Ran(restored)} (exit {rc3})";
            var bundle = D(new StageLedger(p.Out).Doc["stages"]).Get("bundle") as PyDict;
            return bundle?.Get("accepted") is true ? null : "the bundle's accepted receipt is not back in stages.json";
        });
        Case("case 2326 a stage receipt records the bytes it added with each file once", () =>
        {
            using var t = new Temp();
            Directory.CreateDirectory(t.At("u"));
            File.WriteAllBytes(t.At("u/a.bin"), new byte[1000]);
            NativeFile.HardLink(t.At("u/b.bin"), t.At("u/a.bin"));
            File.WriteAllBytes(t.At("u/c.bin"), new byte[500]);
            if (Hashing.UniqueBytes(t.At("u")) != 1500) return $"unique bytes {Hashing.UniqueBytes(t.At("u"))}, expected 1500 (a link is one file)";
            var res = CountedRes(t);
            if (DiskForecast.EvaluatedRecords(res) != 27) return $"evaluated records {DiskForecast.EvaluatedRecords(res)}, expected 10 + 17";
            var p = new StandInPipeline(t.At("run"), res, hook: (name, ctx, sdir) =>
            {
                if (name == "scenes") File.WriteAllBytes(PyPath.Join(sdir, "transcript.bin"), new byte[4000]);
                if (name == "bundle") NativeFile.HardLink(PyPath.Join(sdir, "transcript.bin"), PyPath.Join(ctx.Out, "scenes", "transcript.bin"));
                return null;
            });
            var (rc, _) = p.Run(Json("{\"evaluation\": {}}"));
            if (rc != Exit.Ok) return $"the run did not finish (exit {rc})";
            var stages = D(new StageLedger(p.Out).Doc["stages"]);
            string scenes = PyJson.Dumps(D(stages["scenes"]).Get("disk")), bundle = PyJson.Dumps(D(D(stages["bundle"])["disk"]).Get("addedBytes"));
            return Same("scenes stage disk", scenes, "{\"addedBytes\": 4002, \"evaluatedRecords\": 27}") ?? Same("the bundle's added bytes", bundle, "2");
        });
        Case("case 2327 the disk forecast uses measured figures, names them and keeps the floor", () =>
        {
            using var t = new Temp();
            void FigureRun(string name, long recordsBytes)
            {
                Directory.CreateDirectory(t.At("runs/" + name));
                File.WriteAllText(t.At($"runs/{name}/stages.json"),
                    "{\"schema\": 1, \"history\": [], \"stages\": {\"records\": {\"accepted\": true, \"disk\": {\"addedBytes\": " + recordsBytes
                    + ", \"evaluatedRecords\": 100}}, \"bundle\": {\"accepted\": true, \"disk\": {\"addedBytes\": 500, \"evaluatedRecords\": 100}}}}");
            }
            string outDir = t.At("runs/this");
            Directory.CreateDirectory(outDir);
            FigureRun("older", 2000);
            FigureRun("newer", 3000);
            string drive = Path.GetPathRoot(outDir)!.TrimEnd('\\');
            var (line, shortBy) = DiskForecast.Forecast(new RunContext(new PyDict(), new PyDict(), outDir, "m"), 1000, ["records", "bundle"]);
            if (shortBy != null) return $"a 35 KB forecast refused: {shortBy}";
            if (!line.Contains("about 34.2 KiB") || !line.Contains("newer") || !line.Contains("records") || line.Contains("older"))
                return $"the forecast does not use and name the larger figure (30 B per record, newer): {line}";
            const double gib = 1L << 30;
            double need = 1e9 * 35, free = new DriveInfo(Path.GetPathRoot(outDir)!).AvailableFreeSpace / gib;
            double floor = Math.Max(free - need / gib / 2, 0);
            var slot = new PyDict { ["heavyPrefix"] = Py.Objs(["python", "idle_lock.py", "--min-disk", $"{drive}={PyText.FloatRepr(floor)}"]) };
            (line, shortBy) = DiskForecast.Forecast(new RunContext(new PyDict(), slot, outDir, "m"), 1_000_000_000, ["records", "bundle"]);
            if (shortBy == null || !shortBy.Contains("newer") || !shortBy.Contains($"{PyText.General(floor)} GiB floor") || !shortBy.Contains("32.6 GiB"))
                return $"the floor was not kept, or the refusal does not name the figure's run: {shortBy}";
            string empty = t.At("alone/this");
            Directory.CreateDirectory(empty);
            (line, shortBy) = DiskForecast.Forecast(new RunContext(new PyDict(), new PyDict(), empty, "m"), 1000, ["records"]);
            if (shortBy != null || !line.Contains("no measured per-record figure")) return $"no figure must be said plainly: {line}";
            var figure = Json("{\"diskPerRecord\": {\"bytes\": 17920, \"source\": \"Hroggar 2026-11-15 unique bytes\"}}");
            (line, shortBy) = DiskForecast.Forecast(new RunContext(new PyDict(), figure, empty, "m"), 1000, ["records"]);
            if (shortBy != null || !line.Contains("Hroggar 2026-11-15") || !line.Contains("17.5 KiB")) return $"diskPerRecord not used: {line}";
            var machine = Json("{\"diskPerRecord\": {\"bytes\": 1000000, \"source\": \"a test figure\"}}");
            machine["heavyPrefix"] = Py.Objs(["--min-disk", $"{drive}=1000000000"]);
            var p = new StandInPipeline(t.At("alone/run"), CountedRes(t), machine);
            var (rc, ran) = p.Run(Json("{\"evaluation\": {}}"));
            if (rc != Exit.Choice || ran.Count > 0) return $"a short disk must stop the run before any stage, got exit {rc}, ran {Ran(ran)}";
            var status = D(PyJson.ReadPipelineFile(PyPath.Join(p.Out, "status.json")));
            return (status.Get("sentence") as string ?? "").Contains("a test figure") ? null : $"the refusal does not name its figure: {PyJson.Dumps(status)}";
        });
        Case("driver: a stage with no body stops the run as an unbuilt stage, and report-plan or later is refused", () =>
        {
            using var t = new Temp();
            var entry = Json("{\"evaluation\": {}}");
            var driver = new Driver
            {
                Bodies = new() { ["census"] = (_, _, sdir) => { File.WriteAllText(PyPath.Join(sdir, "c.json"), "{}"); return (null, [PyPath.Join(sdir, "c.json")]); } },
                OpenRun = QuietRun, SetsRunLogFolder = false,
                MakeContext = a => new RunContext(entry, new PyDict(), a.Out!, "m") { ResolveWith = () => Json("{\"arms\": [], \"subject\": [], \"keys\": []}") },
            };
            var (exit, stdout, _) = Drive(driver, new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
            var status = D(PyJson.ReadPipelineFile(t.At("run/status.json")));
            if (exit != Exit.Refused || !stdout.Contains("prepare: not built in this version; the run stops here.") || status.Get("stoppedAt") as string != "prepare")
                return $"exit {exit}, status {PyJson.Dumps(status)}, said {stdout}";
            var (exit2, _, stderr) = Drive(driver, new PipelineArgs(Entry: "e.json", Out: t.At("run2"), Through: null));
            status = D(PyJson.ReadPipelineFile(t.At("run2/status.json")));
            return exit2 == Exit.Refused && stderr.Contains("the AI-driven evaluation") && stderr.Contains("--through bundle") && stderr.Contains("deliver") && status.Get("stoppedAt") as string == "census"
                ? null : $"exit {exit2}: {stderr}";
        });
        Case("driver: a non-blocking refusal lets the run go on and keeps it incomplete; an awaited judgement stops it", () =>
        {
            using var t = new Temp();
            var entry = Json("{\"evaluation\": {}}");
            var ran = new List<string>();
            StageBody Writes(string name) => (_, _, sdir) =>
            {
                ran.Add(name);
                File.WriteAllText(PyPath.Join(sdir, "o.json"), "{}");
                return (null, [PyPath.Join(sdir, "o.json")]);
            };
            Driver With(StageBody prepare) => new()
            {
                Bodies = new() { ["census"] = Writes("census"), ["prepare"] = prepare, ["scope"] = Writes("scope") },
                OpenRun = QuietRun, SetsRunLogFolder = false,
                MakeContext = a => new RunContext(entry, new PyDict(), a.Out!, "m") { ResolveWith = () => Json("{\"arms\": [], \"subject\": [], \"keys\": []}") },
            };
            var args = new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope");
            var (exit, stdout, _) = Drive(With((_, _, _) => throw new NonBlockingRefusal("nothing to prepare here.")), args);
            var status = D(PyJson.ReadPipelineFile(t.At("run/status.json")));
            if (exit != Exit.Ok || Ran(ran) != "census scope" || !stdout.Contains("prepare: refused, not blocking: nothing to prepare here."))
                return $"exit {exit}, ran {Ran(ran)}: {stdout}";
            string? why = Same("status", PyJson.Dumps(WithoutAt(status, [])),
                               "{\"status\": \"incomplete\", \"through\": \"scope\", \"sentence\": \"nothing to prepare here.\", "
                               + "\"refusals\": [{\"stage\": \"prepare\", \"sentence\": \"nothing to prepare here.\"}], "
                               + "\"diskForecast\": \"disk not forecast for census..scope: no measured per-record figure exists (no earlier receipt of these "
                               + "stages carries one, and the machine file names no diskPerRecord).\"}");
            if (why != null) return why;
            ran.Clear();
            (exit, stdout, _) = Drive(With((_, _, _) => throw new Awaiting("waiting for judgement.json.")), args);
            status = D(PyJson.ReadPipelineFile(t.At("run/status.json")));
            var last = D(L(new StageLedger(t.At("run")).Doc["history"])[^1]);
            return exit == Exit.Judgement && ran.Count == 0 && stdout.Contains("prepare: AWAITING: waiting for judgement.json.")
                   && status["status"] as string == "awaiting-judgement" && last["reason"] as string == "awaiting: waiting for judgement.json."
                ? null : $"exit {exit}, ran {Ran(ran)}: {stdout} {PyJson.Dumps(status)}";
        });
        Case("driver: a run folder path too long for the probes is refused before anything is written", () =>
        {
            using var t = new Temp();
            string deep = t.At(string.Join("/", Enumerable.Repeat("a-long-folder-name", 9)));
            var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false }, new PipelineArgs(Entry: "e.json", Out: deep, Through: "scope"));
            // V1-7: the Output Folder is the modder's choice, so this is the scan's answer (exit 4), in the Start tab's words
            string want = $"the scan's folder {PyOrder.Fwd(PyPath.Resolve(deep))} is {PyOrder.Fwd(PyPath.Resolve(deep)).Length} characters long; the checks write deeper "
                          + "files there and Windows refuses paths past 260 characters, so choose an Output Folder with a shorter path.";
            return exit == Exit.Choice && stderr.Contains(want) && !Directory.Exists(deep) ? null : $"exit {exit}: {stderr}";
        });
    }

    // ---- cases 60, 62, 63: a heavy child and the machine's slot command, over a stand-in runner

    static void ChildCases()
    {
        var saved = ChildLaunch.RunJob;
        RunContext Slot(Temp t, params string[] prefix) =>
            new(new PyDict(), new PyDict { ["heavyPrefix"] = Py.Objs(prefix), ["lockDir"] = t.Root }, t.Root, "m");
        string After(IReadOnlyList<string> argv, string flag) => argv[argv.ToList().IndexOf(flag) + 1];

        Case("case 60 a heavy child holds the slot for its own hold minutes", () =>
        {
            using var t = new Temp();
            var seen = new List<ChildJob>();
            ChildLaunch.RunJob = (_, _, _, job) => { seen.Add(job); return new ChildResult(job.Id, 0, 0.0, null, 1); };
            try
            {
                var ctx = Slot(t, "python", "idle_lock.py", "hold", "--lock", "{lock}", "--purpose", "{purpose}", "--max-min", "180", "--min-free-gb", "16");
                ChildLaunch.Run(ctx, t.Root, "records-capture", ["x"], heavy: true, holdMin: 460L);
                ChildLaunch.Run(ctx, t.Root, "evaluate-01", ["x"], heavy: true);
            }
            finally { ChildLaunch.RunJob = saved; }
            var a1 = seen[0].Argv;
            var a2 = seen[1].Argv;
            if (After(a1, "--max-min") != "460" || a1.Count(x => x == "--max-min") != 1) return $"the hold is 460 min, once, got {string.Join(" ", a1.Take(12))}";
            if (After(a2, "--max-min") != "180") return "a child with no hold of its own keeps the machine's hold";
            if (After(a1, "--lock") != PyOrder.Fwd(PyPath.Join(t.Root, "HEAVY-LOCK-m-records-capture")) || After(a1, "--purpose") != "records-capture")
                return $"the lock and purpose are not this step's: {string.Join(" ", a1)}";
            return string.Join(" ", a1.Skip(a1.ToList().IndexOf("--") + 1)) == "x" ? null : "the job's own argv follows the prefix";
        });
        Case("case 62 a heavy child stopped from outside leaves no lock when its tree is confirmed gone, and its lock when it is not", () =>
        {
            // the runner is a stand-in here; a real tree stopped at its deadline is the child runner's own case
            using var t = new Temp();
            string lockFile = PyPath.Join(t.Root, "HEAVY-LOCK-m-evaluate-01");
            ChildResult Stopped(ChildJob job, bool treeGone)
            {
                File.WriteAllText(After(job.Argv, "--lock"), "{\"pid\": 999999}");
                return new ChildResult(job.Id, null, 1.0, null, 1, Stopped: "deadline", TreeStopped: treeGone);
            }
            var ctx = Slot(t, "slot", "--lock", "{lock}", "--purpose", "{purpose}", "--max-min", "180");
            TextWriter was = Report.Out;
            Report.Out = new StringWriter();
            try
            {
                ChildLaunch.RunJob = (_, _, _, job) => Stopped(job, treeGone: true);
                var r = ChildLaunch.Run(ctx, PyPath.Join(t.Root, "ledger"), "evaluate-01", ["x"], heavy: true, deadlineMin: 1L);
                if (r.Stopped != "deadline" || File.Exists(lockFile)) return "a lock is left after a confirmed tree stop";
                var log = PyText.SplitLines(File.ReadAllText(PyPath.Join(t.Root, "idle_lock.log"))).Select(Json).ToList();
                if (log.Count != 1 || log[0]["step"] as string != "released" || !S(log[0]["reason"]).Contains("outer-stop") || !Py.Eq(log[0]["heldPid"], 999999L)
                    || S(log[0]["lock"]) != lockFile || log[0]["by"] as string != "runcontrol")
                    return $"idle_lock.log does not hold one release line naming the outer stop: {PyJson.Dumps(log.Cast<object?>().ToList())}";
                if (!Report.Out.ToString()!.Contains("released the stopped slot command's lock")) return "the release was not said";
                ChildLaunch.RunJob = (_, _, _, job) => Stopped(job, treeGone: false);
                string? why = Refuses(() => ChildLaunch.Run(ctx, PyPath.Join(t.Root, "ledger"), "evaluate-01", ["x"], heavy: true, deadlineMin: 1L), "not confirmed");
                return why ?? (File.Exists(lockFile) ? null : "an unconfirmed stop removed the lock");
            }
            finally
            {
                ChildLaunch.RunJob = saved;
                Report.Out = was;
            }
        });
        Case("case 63 the outer deadline sits past the slot command's own bounds", () =>
        {
            using var t = new Temp();
            var deadlines = new List<double?>();
            var argvs = new List<IReadOnlyList<string>>();
            ChildLaunch.RunJob = (_, _, deadline, job) =>
            {
                deadlines.Add(deadline);
                argvs.Add(job.Argv);
                return new ChildResult(job.Id, 0, 0.0, null, 1);
            };
            double now = ChildRunner.Now();
            try
            {
                var ctx = Slot(t, "python", "idle_lock.py", "hold", "--lock", "{lock}", "--purpose", "{purpose}", "--max-min", "180", "--wait-timeout-min", "240",
                               "--min-free-gb", "16");
                ChildLaunch.Run(ctx, t.Root, "records-capture", ["x"], heavy: true, deadlineMin: 460L, holdMin: 460L);
                ChildLaunch.Run(ctx, t.Root, "acquire", ["x"], heavy: true, deadlineMin: 60L);
                ChildLaunch.Run(ctx, t.Root, "plan", ["x"], deadlineMin: 90L);
            }
            finally { ChildLaunch.RunJob = saved; }
            double m1 = (deadlines[0]!.Value - now) / 60, m2 = (deadlines[1]!.Value - now) / 60, m3 = (deadlines[2]!.Value - now) / 60;
            if (After(argvs[0], "--max-min") != "460") return $"the hold is the stage's 460 min, got {string.Join(" ", argvs[0].Take(12))}";
            if (m1 <= 240 + 240 + 460) return $"the outer deadline ({m1:0} min) must sit past slot wait 240 + idle wait 240 + hold 460";
            if (After(argvs[1], "--max-min") != "60") return $"a child with only a deadline holds the slot that long, got {string.Join(" ", argvs[1].Take(12))}";
            if (m2 <= 240 + 240 + 60) return $"capture's outer deadline ({m2:0} min) must sit past its waits and its 60-min hold";
            return m3 is > 89 and <= 90.1 ? null : $"a light child keeps its own deadline, got {m3:0.0} min";
        });
        Case("child: a hold that is not a whole number is passed as Python writes it", () =>
        {
            using var t = new Temp();
            IReadOnlyList<string> argv = [];
            ChildLaunch.RunJob = (_, _, _, job) => { argv = job.Argv; return new ChildResult(job.Id, 0, 0.0, null, 1); };
            try { ChildLaunch.Run(Slot(t, "slot", "{lock}"), t.Root, "evaluate-01", ["x"], heavy: true, deadlineMin: 100.0, holdMin: 100.0); }
            finally { ChildLaunch.RunJob = saved; }
            return Same("argv", string.Join(" ", argv.Skip(2)), "--max-min 100.0 -- x");
        });
    }

    // ---- the three built stages over an instance, scopeprobe stood in for

    // What scopeprobe would write for one launch: the order it was given, each plugin read from the copy that order's own mod
    // folders give it on disk (RB0c-1: never the copy the stages were told to expect), its targets with one interior cell each.
    static ChildResult StandInScopeprobe(PyDict res, ChildJob job, List<string> launched)
    {
        var argv = job.Argv.ToList();
        launched.Add(job.Id);
        string Value(string flag) => argv.IndexOf(flag) is >= 0 and var at ? argv[at + 1] : throw new InvalidOperationException($"the stand-in was given no {flag}");
        if (argv.Contains("--mesh-reach")) return StandInMeshReach(Value("--population"), Value("--mesh-reach"), job);
        PyDict order = argv.Contains("--order")
            ? D(PyJson.ReadPipelineFile(Value("--order")))
            : new PyDict(L(res["arms"]).Select(D).First(a => a["id"] as string == "combined").Select(kv =>
                new KeyValuePair<string, object?>(kv.Key == "plugins" ? "Plugins" : kv.Key == "mods" ? "Mods" : kv.Key, kv.Value)));
        var folders = RunContext.ResolveFolders(Value("--instance"));
        var copies = HarnessShared.HarnessOrderCli.PluginLayerMap(PyPath.Join(folders.ProfilesDir, Value("--profile")), Strings(order["Mods"]), folders.ModsDir,
                                                    PyPath.Join(Value("--game"), "Data"), folders.OverwriteDir);
        var headers = new PyDict();
        foreach (string p in Strings(order["Plugins"]))
            headers[p] = copies.TryGetValue(PyPath.Name(p), out var path)
                ? new PyDict { ["path"] = PyOrder.Fwd(path), ["sha256"] = Hashing.Sha256File(path) }
                : throw new InvalidOperationException($"the stand-in found no copy of {p} in the order's folders");
        var targets = Listed(argv, "--target", "--target-file");
        var alsoScanned = Listed(argv, "--also-scan", "--also-scan-file").Select(p => (object?)new PyDict
        {
            ["name"] = PyPath.Name(p), ["path"] = p, ["footprintCells"] = new List<object?>(), ["ringCells"] = new List<object?>(), ["unreadable"] = null,
        }).ToList();
        var doc = new PyDict
        {
            ["complete"] = true, ["walkFailures"] = new List<object?>(), ["unreadableRecords"] = new List<object?>(),
            ["configuration"] = new PyDict
            {
                ["fingerprint"] = "f",
                ["plugins"] = Strings(order["Plugins"]).Select(p => (object?)new PyDict
                {
                    ["Name"] = p, ["Path"] = D(headers[p])["path"], ["Sha256"] = D(headers[p])["sha256"],
                }).ToList(),
                ["providers"] = Strings(order["Mods"]).Select(m => (object?)new PyDict { ["Name"] = m, ["Kind"] = "mod" })
                    .Append(new PyDict { ["Name"] = "Data", ["Kind"] = "data" }).ToList(),
            },
            ["targets"] = targets.Select(name => (object?)new PyDict
            {
                ["name"] = name, ["sha256"] = D(headers[name])["sha256"],
                ["footprint"] = new PyDict
                {
                    ["placed"] = new PyDict { ["cells"] = new List<object?> { new PyDict { ["cell"] = "000802:Base.esm", ["kind"] = "interior", ["name"] = "Room" } } },
                    ["recordTypes"] = new PyDict { ["CELL"] = 1L },
                },
            }).ToList(),
            ["locationContributors"] = new PyDict { ["complete"] = true, ["locations"] = new List<object?>() },
            ["nearby"] = new PyDict { ["ring"] = 2L, ["plugins"] = new List<object?>(), ["alsoScanned"] = alsoScanned },
        };
        PyJson.WritePipelineFile(Value("--json"), doc);
        return new ChildResult(job.Id, 0, 0.1, null, 1);
    }

    // A list scopeprobe takes one argument at a time (`one`) or from a list file (`file`, one entry a line), in argument order,
    // as the stand-in reads it.
    static List<string> Listed(List<string> argv, string one, string file)
    {
        var got = new List<string>();
        for (int i = 0; i + 1 < argv.Count; i++)
        {
            if (argv[i] == one) got.Add(argv[i + 1]);
            else if (argv[i] == file) got.AddRange(File.ReadAllText(argv[i + 1]).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0));
        }
        return got;
    }

    // The command line a job would have had with its list files written out as one argument per entry (the scope stage's
    // launch before the lists went by file), quoted as the runner quotes it.
    static int UnlistedLength(IReadOnlyList<string> argv)
    {
        var flat = new List<string>();
        for (int i = 0; i < argv.Count; i++)
        {
            if (i + 1 < argv.Count && argv[i] is "--target-file" or "--also-scan-file")
            {
                string one = argv[i] == "--target-file" ? "--target" : "--also-scan";
                foreach (string e in Listed([argv[i], argv[i + 1]], one, argv[i])) flat.AddRange([one, e]);
                i++;
            }
            else flat.Add(argv[i]);
        }
        return ChildRunner.CommandLine(flat).Length;
    }

    // The job started for real (so Windows itself judges its command line), with a small system program in the probe's
    // place; then the stand-in writes what scopeprobe would.
    static ChildResult LaunchedThenStoodIn(PyDict res, string op, string outDir, ChildJob job, List<string> launched)
    {
        var real = job with { Argv = [Path.Combine(Environment.SystemDirectory, "whoami.exe"), .. job.Argv.Skip(1)] };
        bool was = RunLog.Enabled;
        RunLog.Enabled = false;   // a test's launch is not a run of this machine
        try { new ChildRunner(op, outDir).Run(real); }
        finally { RunLog.Enabled = was; }
        return StandInScopeprobe(res, job, launched);
    }

    /// <summary>What overlapprobe --mesh-reach writes, stood in for: the population's folders, each with the numbers
    /// <see cref="StandInReachNumbers"/> gives (none credited by default), and complete.</summary>
    static Func<string, PyDict>? StandInReachNumbers;
    static ChildResult StandInMeshReach(string population, string output, ChildJob job)
    {
        var mods = L(D(PyJson.ReadPipelineFile(population))["mods"]).Select(m => S(D(m)["name"])).ToList();
        var folders = mods.Select(m => (object?)(StandInReachNumbers?.Invoke(m) ?? new PyDict
        {
            ["name"] = m, ["meshFiles"] = 0L, ["textureFiles"] = 0L, ["archives"] = new PyDict { ["held"] = new List<object?>(), ["loaded"] = new List<object?>() },
            ["references"] = 0L, ["credited"] = 0L, ["equalBytes"] = 0L, ["overriddenBy"] = new PyDict(), ["noFallback"] = 0L, ["unreadable"] = 0L,
            ["notLoaded"] = 0L, ["examples"] = new List<object?>(),
        })).ToList();
        long Sum(string k) => folders.Sum(f => (long)PyValue.Int(D(f)[k]));
        PyJson.WritePipelineFile(output, new PyDict
        {
            ["schema"] = 1L, ["complete"] = true, ["why"] = new List<object?>(), ["folders"] = folders,
            ["references"] = Sum("references"), ["credited"] = Sum("credited"),
        });
        return new ChildResult(job.Id, 0, 0.1, null, 1);
    }

    static readonly string[] BuiltStages = ["census", "prepare", "scope"];

    static void StageCases()
    {
        var saved = ChildLaunch.RunJob;
        Case("stages: census, prepare and scope run over an entry carrying every presentation key, and read none", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods.Append(Mod("Idle", "Idle.esp")).ToArray(), ShadowEnabled, ShadowPlugins);
            var entry = InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]);
            entry["modNames"] = Json("{\"Sel.esp\": \"The Selection\"}");
            entry["nexusNames"] = Json("{\"Sel.esp\": \"Sel on Nexus\"}");
            entry["patchSearch"] = "X:/patch-search.json";
            entry["report"] = Json("{\"mode\": \"full\", \"maxPages\": 30}");
            entry["captureSize"] = L(PyJson.Loads("[1920, 1080]"));
            var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, _, _, job) => StandInScopeprobe(res, job, launched);
            try
            {
                Driver Driver(PyDict e) => new()
                {
                    OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(e, new PyDict(), a.Out!),
                };
                var args = new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope");
                var (exit, stdout, stderr) = Drive(Driver(entry), args);
                if (exit != Exit.Ok) return $"exit {exit}: {stderr}{stdout}";
                foreach (string s in BuiltStages)
                    if (!stdout.Contains($"{s}: accepted in ")) return $"{s} was not accepted: {stdout}";
                string? why = Same("children", string.Join(" ", launched), "census-scope scope-candidate-00-baseline scope-candidate-01 mesh-reach")
                              ?? Same("scope line", S(D(PyJson.ReadPipelineFile(t.At("run/scope/scope-line.json")))["line"]),
                                      // V1-2b: Sel's Dup.esp replaces Other's, which loads without Sel too, so only Sel.esp is compared
                                      "Dup.esp of Sel replaces the Dup.esp in Other, which still loads without Sel, so this check compares its objects only in the cells the checked plugins edit. "
                                      + "Sel.esp of Sel edits 1 interior (Room); no other enabled plugin besides the base game touches those cells or the 2 cells around them "
                                      + "(persistent references placed into those cells are not read).")
                              ?? Same("census cells", PyJson.Dumps(D(PyJson.ReadPipelineFile(t.At("run/census/census.json")))["cells"]), "{\"Sel.esp\": [\"000802:Base.esm\"]}")
                              ?? Same("status", S(D(PyJson.ReadPipelineFile(t.At("run/status.json")))["status"]), "through scope");
                if (why != null) return why;
                string scan = File.ReadAllText(t.At("run/preparation-key.json"));
                if (!scan.Contains("idle.esp")) return "the preparation key does not hold the disabled, unticked mod's plugin the scope also reads";
                // other presentation values: no measuring stage is bound to them, so nothing runs again
                launched.Clear();
                var changed = new PyDict(entry) { ["modNames"] = Json("{\"Sel.esp\": \"Renamed\"}"), ["patchSearch"] = "X:/other.json" };
                changed.Pop("captureSize");
                (exit, stdout, stderr) = Drive(Driver(changed), args);
                if (exit != Exit.Ok || launched.Count > 0) return $"a presentation change ran {string.Join(" ", launched)} (exit {exit}): {stderr}";
                foreach (string s in BuiltStages)
                    if (!stdout.Contains($"{s}: reused (inputs and outputs unchanged)")) return $"{s} was not reused: {stdout}";
                // a measuring key: every stage runs again (census, two scopes and the mesh reach)
                var other = new PyDict(entry) { ["evaluation"] = Json("{\"select\": [\"geometry.object-overlap\"], \"depth\": \"deep\"}") };
                (exit, stdout, _) = Drive(Driver(other), args);
                if (exit != Exit.Ok || launched.Count != 4) return $"a changed measuring key ran {launched.Count} children (exit {exit})";
                // a stage reading a presentation key the table does not declare for it is refused by the accessor
                var ctx = new RunContext(entry, new PyDict(), t.At("run"));
                return Rows(BuiltStages, s => Refuses(() => ctx.Entry.Presentation(s, "modNames"), s))
                       ?? Refuses(() => ctx.Entry.Get("patchSearch"), "patchSearch");
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        Case("stages: a second run in the Work Folder takes the first run's preparation over, and a changed file does not", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods, ShadowEnabled, ShadowPlugins);
            var entry = InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]);
            var res = new RunContext(entry, new PyDict(), t.At("work/r1/run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, _, _, job) => StandInScopeprobe(res, job, launched);
            try
            {
                (int exit, string stdout, string stderr) Run(string name) =>
                    Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                          new PipelineArgs(Entry: "e.json", Out: t.At($"work/{name}/run"), Through: "scope", ReusePreparationFrom: t.At("work")));
                var first = Run("r1");
                if (first.exit != Exit.Ok || !first.stdout.Contains("preparation: not reused: no earlier run in the Work Folder recorded its preparation"))
                    return $"the first run: exit {first.exit}: {first.stdout}{first.stderr}";
                launched.Clear();
                var second = Run("r2");
                if (second.exit != Exit.Ok || launched.Count > 0) return $"the second run launched {string.Join(" ", launched)} (exit {second.exit}): {second.stderr}";
                if (!second.stdout.Contains("preparation: reused from r1 (same profile, selection, files and probe build)")) return second.stdout;
                foreach (string s in BuiltStages)
                    if (!second.stdout.Contains($"{s}: reused from an earlier run")) return $"{s} was not taken over: {second.stdout}";
                var scope = D(D(new StageLedger(t.At("work/r2/run")).Doc["stages"])["scope"]);
                string? why = Same("reusedFrom", scope["reusedFrom"] as string, PyOrder.Fwd(t.At("work/r1/run")))
                              ?? (D(scope["outputs"]).Keys.All(k => k.StartsWith(PyOrder.Fwd(t.At("work/r2/run")))) ? null : "a seeded receipt names the earlier run's files")
                              ?? (File.ReadAllText(t.At("work/r2/run/scope/scopes.json")).Contains("/r1/") ? "a seeded file still names the earlier run" : null);
                if (why != null) return why;
                File.AppendAllText(PyPath.Join(inst, "profiles", "P", "modlist.txt"), "# touched\r\n");
                var third = Run("r3");
                return third.exit == Exit.Ok && launched.Count == 4 && third.stdout.Contains("preparation: not reused: r2 used this profile and selection, but a profile file changed")
                    ? null : $"after a profile file changed: exit {third.exit}, {launched.Count} children: {third.stdout}";
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        Case("stages: RB0c-7 a changed copy of a plugin that only the arm without the selection loads is not answered with a reused preparation", () =>
        {
            // Sel's Dup.esp replaces Other's; the without arm loads Other's. Other's copy changes in content, not in size or time.
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods, ShadowEnabled, ShadowPlugins);
            var entry = InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]);
            var res = new RunContext(entry, new PyDict(), t.At("work/r1/run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, _, _, job) => StandInScopeprobe(res, job, launched);
            try
            {
                (int exit, string stdout, string stderr) Run(string name) =>
                    Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                          new PipelineArgs(Entry: "e.json", Out: t.At($"work/{name}/run"), Through: "scope", ReusePreparationFrom: t.At("work")));
                var first = Run("r1");
                if (first.exit != Exit.Ok) return $"the first run: exit {first.exit}: {first.stdout}{first.stderr}";
                string lower = PyPath.Join(inst, "mods", "Other", "Dup.esp");
                var before = (new FileInfo(lower).Length, File.GetLastWriteTimeUtc(lower), Hashing.Sha256File(lower));
                byte[] bytes = File.ReadAllBytes(lower);
                bytes[^1] ^= 0xFF;   // the last byte of a master's DATA: same size, other content
                File.WriteAllBytes(lower, bytes);
                File.SetLastWriteTimeUtc(lower, before.Item2);
                // the fixture: the without arm loads this copy, and only its content changed
                var withoutRow = L(D(PyJson.ReadPipelineFile(t.At("work/r1/run/prepare/preparation.json")))["arms"]).Select(D).First(r => S(r["arm"]) == "without-selection");
                string loaded = S(D(D(withoutRow["headers"])["Dup.esp"])["path"]);
                string? fx = (PyOrder.SamePath(loaded, lower) ? null : $"the fixture: the without arm loads {loaded}, not Other's copy")
                             ?? (new FileInfo(lower).Length == before.Item1 && File.GetLastWriteTimeUtc(lower) == before.Item2 && Hashing.Sha256File(lower) != before.Item3
                                 ? null : "the fixture: the lower copy did not change in content alone");
                if (fx != null) return fx;
                launched.Clear();
                var second = Run("r2");
                return second.exit == Exit.Ok && launched.Count == 4
                       && second.stdout.Contains("preparation: not reused: r1 used this profile and selection, but a file in a mod folder the run loads, the overwrite folder or the game's Data folder changed")
                    ? null : $"after the lower copy changed: exit {second.exit}, {launched.Count} children: {second.stdout}";
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        // a selection with no plugin: the census is skipped, the scope stage measures the combined arm's mesh reach over a
        // population naming the folder, and the scope line is built from that reach (fold-review-fix, finding 3)
        string? AssetOnlyLine(PyDict folder, string expected)
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Tex"), Mod("A", "A.esp")], ["Tex", "A"], ["A.esp"]);
            var entry = InPlaceEntry(inst, game, ["Tex"], ["geometry.object-overlap"]);
            var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, _, _, job) => StandInScopeprobe(res, job, launched);
            StandInReachNumbers = name => new PyDict(folder) { ["name"] = name };
            try
            {
                var (exit, stdout, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                                   new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
                if (exit != Exit.Ok) return $"exit {exit}: {stderr}";
                var pop = D(PyJson.ReadPipelineFile(t.At("run/scope/mesh-population.json")));
                return (stdout.Contains("census: the selection provides no plugin; skipped, and the plan runs without a scope") ? null : stdout)
                       ?? Same("children", string.Join(" ", launched), "scope-candidate-00-baseline scope-candidate-01 mesh-reach")
                       ?? Same("population folders", string.Join(",", L(pop["mods"]).Select(m => S(D(m)["name"]))), "Tex")
                       ?? Same("population plugins", L(pop["plugins"]).Count.ToString(), "0")
                       ?? Same("scope line", S(D(PyJson.ReadPipelineFile(t.At("run/scope/scope-line.json")))["line"]), expected);
            }
            finally { ChildLaunch.RunJob = saved; StandInReachNumbers = null; }
        }
        Case("stages: the machine wait is read from each slot command's taken line and reset per stage", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "rc-wait-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "b.txt"), c = Path.Combine(dir, "c.txt");
                File.WriteAllLines(a, ["$ python idle_lock.py hold", "(exit 0, 5.0s)", "{\"step\": \"slot_taken\", \"t\": \"x\"}",
                                       "{\"step\": \"taken\", \"pid\": 1, \"waitedSeconds\": 120.5, \"t\": \"x\"}", "   held-job  exit 0  2.0s"]);
                File.WriteAllLines(b, ["{\"step\": \"taken\", \"pid\": 2, \"waitedSeconds\": 9.5}"]);
                File.WriteAllLines(c, ["{\"step\": \"taken\", \"pid\": 3}", "not json {\"step\": \"taken\""]);
                ChildLaunch.TakeWaited();
                ChildLaunch.AddWaited(a); ChildLaunch.AddWaited(b); ChildLaunch.AddWaited(c); ChildLaunch.AddWaited(Path.Combine(dir, "missing.txt"));
                double first = ChildLaunch.TakeWaited(), second = ChildLaunch.TakeWaited();
                return first == 130.0 && second == 0 ? null : $"read {first} then {second}; expected 130 then 0";
            }
            finally { Directory.Delete(dir, true); }
        });
        const string notAFault = " With no plugin to read, the two checks cannot be ruled out, so they show as not complete; that is not a fault in the mod.";
        const string unloaded = " The game does not load its archive: an archive loads only beside a loaded plugin of the same name or from the INI's "
                                + "archive list, so what it holds is not measured.";
        PyDict Reach(long meshes = 0, long textures = 0, long refs = 0, long credited = 0, long equal = 0, long notLoaded = 0,
                     string[]? held = null, string[]? loaded = null, PyDict? over = null, PyDict? example = null) => new()
        {
            ["meshFiles"] = meshes, ["textureFiles"] = textures,
            ["archives"] = new PyDict { ["held"] = Py.Objs(held ?? []), ["loaded"] = Py.Objs(loaded ?? []) },
            ["references"] = refs, ["credited"] = credited, ["equalBytes"] = equal, ["overriddenBy"] = over ?? new PyDict(), ["noFallback"] = 0L,
            ["unreadable"] = 0L, ["notLoaded"] = notLoaded, ["examples"] = example is null ? new List<object?>() : new List<object?> { example },
        };
        Case("stages: a selection with only textures says no check can measure it, and why its checks show as not complete", () => AssetOnlyLine(Reach(textures: 1),
            "Tex has no plugin and no mesh (1 texture file), so no check here can measure it: textures, sounds and scripts change nothing these checks read." + notAFault));
        Case("stages: an empty selected folder says no check can measure it", () => AssetOnlyLine(Reach(),
            "Tex has no plugin and no mesh (0 texture files), so no check here can measure it: textures, sounds and scripts change nothing these checks read." + notAFault));
        Case("stages: a selection whose meshes reach placed objects says how many, from the reach", () => AssetOnlyLine(
            Reach(meshes: 2, textures: 2, refs: 3, credited: 2, equal: 1, example: new PyDict { ["model"] = "meshes\\x\\a.nif", ["cell"] = "Room" }),
            "Tex has no plugin, so it places nothing; 2 placed objects use a mesh it provides that wins and differs from the one it replaces (for example "
            + "a.nif in Room). Object overlap and placement contact compare those with and without it. Worn and actor meshes, its textures (2 files) and "
            + "other files are not measured."));
        Case("stages: a selection with a credited mesh and an archive the game does not load names both", () => AssetOnlyLine(
            Reach(meshes: 1, refs: 1, credited: 1, held: ["Tex.bsa"]),
            "Tex has no plugin, so it places nothing; 1 placed object uses a mesh it provides that wins and differs from the one it replaces. Object overlap "
            + "and placement contact compare those with and without it. Worn and actor meshes, its textures (0 files) and other files are not measured." + unloaded));
        Case("stages: a selection with only an archive no plugin loads says the game does not load it", () => AssetOnlyLine(
            Reach(textures: 1, held: ["Tex.BSA"]),
            "Tex has no plugin and no mesh the game loads (1 texture file, 1 archive), so no check here can measure it: textures, sounds and scripts change "
            + "nothing these checks read." + notAFault + unloaded));
        Case("stages: a body replacer whose archive loads: no placed object uses its meshes, and worn meshes are not measured", () => AssetOnlyLine(
            Reach(meshes: 1, held: ["A.bsa"], loaded: ["A.bsa"]),
            "Tex has no plugin, and no placed object uses any of its 1 mesh file, so object overlap and placement contact have nothing of it to compare. "
            + "Worn and actor meshes (body and armour replacers) are not measured, nor are its textures (0 files)." + notAFault));
        Case("stages: a selection whose meshes change nothing says why, folder by folder", () => AssetOnlyLine(
            Reach(meshes: 3, refs: 4, equal: 1, notLoaded: 1, over: new PyDict { ["Strong"] = 2L }),
            "Tex has no plugin, and no placed object uses a mesh it changes: of the 4 placed objects that use one of its meshes, 1 gets the same bytes "
            + "it had without it, 2 get the copy of a stronger folder (Strong), 1 would read it from an archive the game does not load. Worn and actor "
            + "meshes, its textures (0 files) and other files are not measured." + notAFault));
        // GATE-C section 10: a profile listing many disabled mods once crashed the scope stage (Windows error 206), because the
        // combined arm's scopeprobe got one --also-scan per plugin of every disabled mod on its command line. Every launch here
        // is started for real, so Windows itself judges each command line; the probe's output is stood in for.
        Case("stages: a profile with more disabled mods than one command line holds is scoped, every disabled plugin read from a list file", () =>
        {
            using var t = new Temp();
            const int many = 240;
            var disabled = Enumerable.Range(0, many).Select(i => Mod($"Disabled Mod {i:000} With A Name As Long As Real Ones Are",
                                                                     $"Disabled Plugin {i:000} With A Long Name.esp")).ToArray();
            var (inst, game) = World(t, ShadowMods.Concat(disabled).ToArray(), ShadowEnabled, ShadowPlugins);
            var entry = InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]);
            var ctx = new RunContext(entry, new PyDict(), t.At("run"));
            var res = ctx.Resolve();
            var launched = new List<string>();
            var jobs = new Dictionary<string, IReadOnlyList<string>>();
            ChildLaunch.RunJob = (op, outDir, _, job) => { jobs[job.Id] = job.Argv; return LaunchedThenStoodIn(res, op, outDir, job, launched); };
            try
            {
                int exit;
                string stdout, stderr;
                try
                {
                    (exit, stdout, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                                   new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
                }
                catch (System.ComponentModel.Win32Exception w)
                {
                    return $"the scan stopped when Windows would not start a child (error {w.NativeErrorCode}), with no sentence and no stage outcome";
                }
                if (exit != Exit.Ok || !stdout.Contains("scope: accepted in ")) return $"the scope stage was not accepted (exit {exit}): {stderr.Trim()}";
                if (!jobs.TryGetValue("scope-candidate-01", out var argv)) return "the combined arm's scope was never launched";
                int now = ChildRunner.CommandLine(argv).Length, before = UnlistedLength(argv);
                if (before <= 32766)
                    return $"the fixture is too small to test the limit: one argument per plugin would be {before} characters";
                if (now > 2000) return $"the combined arm's command line is {now} characters; it still grows with the disabled mods";
                var want = ScopeRules.DisabledPluginFiles(ctx, res).Select(PyOrder.Fwd).ToList();
                var listed = File.ReadAllText(t.At("run/scope/candidate-01/also-scan.txt")).Split('\n').Where(l => l.Length > 0).ToList();
                var scanned = L(D(D(PyJson.ReadPipelineFile(t.At("run/scope/candidate-01/scope.json")))["nearby"])["alsoScanned"]).Select(x => S(D(x)["name"])).ToList();
                var outputs = D(D(D(new StageLedger(t.At("run")).Doc["stages"])["scope"])["outputs"]).Keys.Select(PyPath.Name).ToList();
                return Same("disabled plugins found", want.Count.ToString(), many.ToString())
                       ?? Same("the list file", string.Join("|", listed), string.Join("|", want))
                       ?? Same("plugins the scope read", string.Join("|", scanned), string.Join("|", want.Select(PyPath.Name)))
                       ?? (outputs.Contains("also-scan.txt") && outputs.Count(o => o == "targets.txt") == 2 ? null
                           : $"the scope receipt does not fingerprint the list files: {string.Join(", ", outputs)}");
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        Case("child launch: a command line Windows would not take is refused in one sentence, and nothing is started", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods, ShadowEnabled, ShadowPlugins);
            var ctx = InPlace(t, inst, game, "Sel");
            var argv = new List<string> { Path.Combine(Environment.SystemDirectory, "whoami.exe") };
            argv.AddRange(Enumerable.Range(0, 3000).Select(i => $"argument-{i:0000}"));
            int length = ChildRunner.CommandLine(argv).Length;
            string want = $"the command line for too-long would be {length.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)} characters, more than the 32,767 Windows allows, so it was not started; "
                          + "this is a fault in SkyWright, not in your mods: report it with the run folder.";
            ChildLaunch.RunJob = saved;
            bool was = RunLog.Enabled;
            RunLog.Enabled = false;
            try
            {
                ChildLaunch.Run(ctx, t.At("logs"), "too-long", argv);
                return "it was started";
            }
            catch (Refusal r) { return Same("sentence", r.Message, want) ?? (File.Exists(t.At("logs/too-long.txt")) ? "a log was written, so something ran" : null); }
            catch (System.ComponentModel.Win32Exception w) { return $"Windows refused it (error {w.NativeErrorCode}) and no sentence was given"; }
            finally { RunLog.Enabled = was; }
        });
        Case("stages: a scope that stops on the order reader's refusal names it for the profile without the selection", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"])), new ModFolder("Uses", ("Uses.esp", ["Base.esm", "Lib.esm"]))],
                                     ["Uses", "Lib"], ["Lib.esm", "Uses.esp"]);
            var entry = InPlaceEntry(inst, game, ["Lib"], ["geometry.object-overlap"]);
            var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, outDir, _, job) =>
            {
                if (job.Id != "scope-candidate-00-baseline") return StandInScopeprobe(res, job, launched);
                Directory.CreateDirectory(outDir);
                File.WriteAllText(PyPath.Join(outDir, job.Id + ".txt"),
                    "$ scopeprobe\n(exit 2, 0.1s)\n\n   ! REFUSED:   MISSING MASTER: 1 plugin names a master the order does not load.\n     - 'Uses.esp' needs 'Lib.esm'\n     next line\n");
                return new ChildResult(job.Id, 2, 0.1, null, 1);
            };
            try
            {
                var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                              new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
                const string want = "scope: REFUSED: without the selected mods, Uses.esp of Uses needs Lib.esm, which only they load; tick Uses too, or pick another mod.";
                return exit == Exit.Choice ? Same("refusal", stderr.Trim(), want) : $"exit {exit}: {stderr}";
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        Case("stages: B-2 each order-reader refusal, in the reader's own words, becomes one plain sentence; one it cannot read is not worded", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"])), new ModFolder("Uses", ("Uses.esp", ["Base.esm", "Lib.esm"]))],
                                     ["Uses", "Lib"], ["Lib.esm", "Uses.esp"]);
            var ctx = new RunContext(InPlaceEntry(inst, game, ["Uses"], ["geometry.object-overlap"]), new PyDict(), t.At("run"));
            var res = ctx.Resolve();
            // RB0-2: the order without the selection is read with its own providers; with Uses ticked it does not load Uses.esp,
            // so that order's refusal is worded over a scan of Lib, where it loads Uses' copy
            var libRes = new RunContext(InPlaceEntry(inst, game, ["Lib"], ["geometry.object-overlap"]), new PyDict(), t.At("run-lib")).Resolve();
            string? Said(string line, bool combined)
            {
                string logs = t.At("logs-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(logs);
                File.WriteAllLines(PyPath.Join(logs, "scope.txt"), ["$ scopeprobe", "(exit 2, 0.1s)", "", "   ! REFUSED:   " + line]);
                return ScopeRules.OrderSentence(logs, combined ? res : libRes, ctx.Folders.ModsDir, combined);
            }
            return Same("missing master (the reader's)", Said("MISSING MASTER - 'Uses.esp' masters 'Lib.esm', which this order does not load; add it.", true),
                        "Uses.esp of Uses needs Lib.esm, which the load order this scan checks does not load; install Lib.esm or check it in MO2's Plugins tab, or untick Uses.")
                ?? Same("missing master (a what-if order's)", Said("MISSING MASTER: disabling 'Lib.esm' orphans 'Uses.esp', which masters it", false),
                        "without the selected mods, Uses.esp of Uses needs Lib.esm, which only they load; tick Uses too, or pick another mod.")
                ?? Same("cannot enable, listed", Said(HarnessShared.HarnessOrderCli.EnableRefusal([new HarnessShared.EnableGap("Uses.esp", true, false)]), true),
                        "Uses.esp of Uses is in the load order this scan checks, but no mod folder, MO2's overwrite folder or the game's Data folder has it; "
                        + "install the mod that provides Uses.esp, or untick Uses.")
                ?? Same("cannot enable, not listed", Said(HarnessShared.HarnessOrderCli.EnableRefusal([new HarnessShared.EnableGap("Lib.esm", false, true)]), true),
                        "Lib.esm of Lib is in the load order this scan checks, but the profile's loadorder.txt does not list it; open the profile in MO2 once so it "
                        + "lists Lib.esm, or uncheck Lib.esm in MO2's Plugins tab.")
                // V1-3: SkyWright's own fault, never worded as the modder's choice (ProbeRuns.LoadOrder words it in the app)
                ?? (Said("PROFILE MISMATCH - candidate BaseProfile 'Q' does not match --profile 'P' ('c.json').", true) is { } pm ? $"a profile mismatch was worded: {pm}" : null)
                ?? (Said("MISSING MASTER: something without names", true) is { } odd ? $"an unreadable refusal was worded: {odd}" : null);
        });
        Case("stages: R101 a scope that stops on the order reader's refusal names it for the load order the scan checks", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"])), new ModFolder("Uses", ("Uses.esp", ["Base.esm", "Lib.esm"]))],
                                     ["Uses", "Lib"], ["Lib.esm", "Uses.esp"]);
            var entry = InPlaceEntry(inst, game, ["Uses"], ["geometry.object-overlap"]);
            var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
            var launched = new List<string>();
            ChildLaunch.RunJob = (_, outDir, _, job) =>
            {
                if (job.Id != "scope-candidate-01") return StandInScopeprobe(res, job, launched);
                Directory.CreateDirectory(outDir);
                File.WriteAllText(PyPath.Join(outDir, job.Id + ".txt"),
                    "$ scopeprobe\n(exit 2, 0.1s)\n\n   ! REFUSED:   MISSING MASTER: 1 plugin names a master the order does not load.\n     - 'Uses.esp' needs 'Lib.esm'\n     next line\n");
                return new ChildResult(job.Id, 2, 0.1, null, 1);
            };
            try
            {
                var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                              new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
                const string want = "scope: REFUSED: Uses.esp of Uses needs Lib.esm, which the load order this scan checks does not load; install Lib.esm or check it "
                                    + "in MO2's Plugins tab, or untick Uses.";
                return exit == Exit.Choice ? Same("refusal", stderr.Trim(), want) : $"exit {exit}: {stderr}";
            }
            finally { ChildLaunch.RunJob = saved; }
        });
        Case("stages: V1-3 a scope that stops on PROFILE MISMATCH is SkyWright's fault: exit 2 with the log, never the modder's choice", () =>
        {
            // the order reader's own two sentences: another profile named, and none named
            foreach (string line in new[] { HarnessShared.HarnessOrderCli.ProfileMismatch("Q", "c.json", "P")!, HarnessShared.HarnessOrderCli.ProfileMismatch(null, "c.json", "P")! })
                if (CombinedScopeFails(line) is var (exit, stderr, run) && (exit != Exit.Refused
                    || stderr.Trim() != $"scope: REFUSED: scope of arm combined did not complete (exit 2); read {PyOrder.Fwd(PyPath.Join(run, "scope", "candidate-01"))}."))
                    return $"'{line}': exit {exit}: {stderr.Trim()}";
            return null;
        });
        Case("stages: V1-8 without the selection, a plugin in MO2's overwrite or the game's Data that needs a ticked master is unchecked in MO2, not ticked", () =>
        {
            foreach (string where in new[] { "overwrite", "Data" })
            {
                using var t = new Temp();
                var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"]))], ["Lib"], ["Lib.esm", "Uses.esp"]);
                WritePlugin(where == "overwrite" ? PyPath.Join(inst, "overwrite", "Uses.esp") : PyPath.Join(game, "Data", "Uses.esp"), ["Base.esm", "Lib.esm"]);
                var entry = InPlaceEntry(inst, game, ["Lib"], ["geometry.object-overlap"]);
                var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
                // the fixture: Uses.esp loads in both arms, from no mod folder
                string? fx = Same($"{where}: without-selection plugins", Plugins(ArmsById(res)["without-selection"]), "Base.esm Uses.esp")
                             ?? Same($"{where}: Uses.esp's mod", D(res["providers"]).Get("Uses.esp") as string ?? "none", "none");
                if (fx != null) return fx;
                var launched = new List<string>();
                var saved = ChildLaunch.RunJob;
                ChildLaunch.RunJob = (_, outDir, _, job) =>
                {
                    if (job.Id != "scope-candidate-00-baseline") return StandInScopeprobe(res, job, launched);
                    Directory.CreateDirectory(outDir);
                    File.WriteAllText(PyPath.Join(outDir, job.Id + ".txt"),
                        "$ scopeprobe\n(exit 2, 0.1s)\n\n   ! REFUSED:   MISSING MASTER: 1 plugin names a master the order does not load.\n     - 'Uses.esp' needs 'Lib.esm'\n");
                    return new ChildResult(job.Id, 2, 0.1, null, 1);
                };
                try
                {
                    var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                                  new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
                    const string want = "scope: REFUSED: without the selected mods, Uses.esp needs Lib.esm, which only they load; uncheck Uses.esp in MO2's Plugins tab, or pick another mod.";
                    string? why = exit == Exit.Choice ? Same($"{where}: refusal", stderr.Trim(), want) : $"{where}: exit {exit}: {stderr}";
                    if (why != null) return why;
                }
                finally { ChildLaunch.RunJob = saved; }
            }
            return null;
        });
        Case("stages: V1-7 a scope child that fails with no refusal of the order reader ends the scan as a fault, exit 2, with its log", () =>
        {
            var (exit, stderr, run) = CombinedScopeFails("Unhandled exception. System.IO.IOException: the device is not ready.");
            string want = $"scope: REFUSED: scope of arm combined did not complete (exit 2); read {PyOrder.Fwd(PyPath.Join(run, "scope", "candidate-01"))}.";
            return exit == Exit.Refused ? Same("refusal", stderr.Trim(), want) : $"exit {exit}: {stderr.Trim()}";
        });
        Case("driver: V1-7 a plugin with no TES4 header in a mod folder is the scan's answer (exit 4), named with where it is", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Bad", "Bad.esp"), Mod("A", "A.esp")], ["Bad", "A"], ["A.esp", "Bad.esp"]);
            string bad = PyPath.Join(inst, "mods", "Bad", "Bad.esp");
            File.WriteAllText(bad, "xyz");
            var entry = InPlaceEntry(inst, game, ["Bad"], ["geometry.object-overlap"]);
            var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                          new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
            string want = $"Bad.esp is not a plugin the game can read (it has no TES4 header); check the file at {PyOrder.Fwd(bad)}, and reinstall the mod it "
                          + "comes from or remove it.";
            return exit == Exit.Choice && stderr.Contains(want) ? null : $"exit {exit}: {stderr.Trim()}";
        });
    }

    // The modder's scan of Uses (master Lib.esm, both enabled) through the scope stage, the combined arm's scopeprobe stood in
    // by one that exits 2 with this line in its log, as the order reader prints its refusal. Returns the driver's exit, its
    // stderr and the run folder.
    static (int exit, string stderr, string run) CombinedScopeFails(string line)
    {
        using var t = new Temp();
        var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"])), new ModFolder("Uses", ("Uses.esp", ["Base.esm", "Lib.esm"]))],
                                 ["Uses", "Lib"], ["Lib.esm", "Uses.esp"]);
        var entry = InPlaceEntry(inst, game, ["Uses"], ["geometry.object-overlap"]);
        var res = new RunContext(entry, new PyDict(), t.At("run")).Resolve();
        var launched = new List<string>();
        var saved = ChildLaunch.RunJob;
        ChildLaunch.RunJob = (_, outDir, _, job) =>
        {
            if (job.Id != "scope-candidate-01") return StandInScopeprobe(res, job, launched);
            Directory.CreateDirectory(outDir);
            File.WriteAllText(PyPath.Join(outDir, job.Id + ".txt"), $"$ scopeprobe\n(exit 2, 0.1s)\n\n   ! REFUSED:   {line}\n");
            return new ChildResult(job.Id, 2, 0.1, null, 1);
        };
        try
        {
            var (exit, _, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                          new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
            return (exit, stderr, t.At("run"));
        }
        finally { ChildLaunch.RunJob = saved; }
    }

    // ---- black box: this program as a child process, with the real scopeprobe when it is built

    static (int exit, string output) Self(string runlog, params string[] args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = runlog;
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout + err.Result);
    }

    static void BlackBoxCases()
    {
        const string b6 = "case b6 a selected master with an active dependent is refused naming it";
        Case("black box: arms prints an in-place entry's two arms", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods, ShadowEnabled, ShadowPlugins);
            PyJson.WritePipelineFile(t.At("entry.json"), InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]));
            var (exit, output) = Self(t.At("runlog"), "arms", "--entry", t.At("entry.json"));
            string want = "baseline (3): Base.esm, A.esp, Dup.esp\n"
                          + "combined".PadRight(40) + " the profile as it is Sel.esp\n"
                          + "".PadRight(40) + " mods: Sel; Other; A\n"
                          + "without-selection".PadRight(40) + " the profile without the selected mods (baseline only)\n"
                          + "".PadRight(40) + " mods: Other; A\n";
            return exit == Exit.Ok ? Same("lines", output.Replace("\r\n", "\n"), want) : $"exit {exit}: {output}";
        });
        Case("black box: a flag the command does not take, and a stage that is not one, are refused in one sentence", () =>
        {
            using var t = new Temp();
            var a = Self(t.At("runlog"), "arms", "--entry", t.At("entry.json"), "--through", "scope");
            var b = Self(t.At("runlog"), "run", "--entry", t.At("entry.json"), "--out", t.At("run"), "--through", "everything");
            var c = Self(t.At("runlog"), "status");
            return a.exit == Exit.Refused && a.output.Contains("does not take --through") && b.exit == Exit.Refused && b.output.Contains("is not a stage")
                   && c.exit == Exit.Refused && c.output.Contains("needs --out") ? null : $"{a.exit} {a.output} | {b.exit} {b.output} | {c.exit} {c.output}";
        });
        const string rb02 = "case rb0-2 without the selection, a lower mod's or Data's copy of a ticked plugin that needs a ticked master is named with its own place";
        const string rb0c1 = "case rb0c-1 a ticked plugin that replaces a lower mod's or the game's Data's copy is scoped against each arm's own copy by the real scopeprobe";
        string? probe = null;
        try { probe = File.Exists(Checkout.ScopeprobeExe) ? null : "scopeprobe is not built in this checkout"; }
        catch (Refusal r) { probe = r.Message; }
        if (probe != null)
        {
            Skip(b6, probe);
            Skip(rb0c1, probe);
            Skip(rb02, probe);
            return;
        }
        Case(rb02, () =>
        {
            // ticked S holds Uses.esp and its master Lib.esm; Uses.esp is also in a lower mod L (or in the game's Data), whose copy
            // loads without S and needs Lib.esm too, which only S has: the real scopeprobe refuses the arm without S
            foreach (string where in new[] { "L", "Data" })
            {
                using var t = new Temp();
                ModFolder s = new("S", ("Uses.esp", ["Base.esm", "Lib.esm"]), ("Lib.esm", ["Base.esm"]));
                var (inst, game) = World(t, where == "L" ? [s, new ModFolder("L", ("Uses.esp", ["Base.esm", "Lib.esm"]))] : [s],
                                         where == "L" ? ["S", "L"] : ["S"], ["Lib.esm", "Uses.esp"]);
                if (where == "Data") WritePlugin(PyPath.Join(game, "Data", "Uses.esp"), ["Base.esm", "Lib.esm"]);
                File.WriteAllText(PyPath.Join(inst, "ModOrganizer.ini"), "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(P)\n");
                // the fixture: two copies of Uses.esp, one of Lib.esm
                string copies = string.Join(" ", Directory.EnumerateFiles(t.Root, "*.es?", SearchOption.AllDirectories)
                    .Where(f => PyPath.Name(f) is "Uses.esp" or "Lib.esm").Select(f => Path.GetRelativePath(t.Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
                string? fx = Same($"{where}: copies", copies, where == "L" ? "instance/mods/L/Uses.esp instance/mods/S/Lib.esm instance/mods/S/Uses.esp"
                                                                           : "game/Data/Uses.esp instance/mods/S/Lib.esm instance/mods/S/Uses.esp");
                if (fx != null) return fx;
                PyJson.WritePipelineFile(t.At("entry.json"), InPlaceEntry(inst, game, ["S"], ["geometry.object-overlap"]));
                var (exit, output) = Self(t.At("runlog"), "run", "--entry", t.At("entry.json"), "--out", t.At("out"), "--through", "scope");
                string want = where == "L"
                    ? "scope: REFUSED: without the selected mods, Uses.esp of L needs Lib.esm, which only they load; tick L too, or pick another mod."
                    : "scope: REFUSED: without the selected mods, Uses.esp needs Lib.esm, which only they load; uncheck Uses.esp in MO2's Plugins tab, or pick another mod.";
                string said = string.Join(" | ", output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("REFUSED")));
                string? why = exit == Exit.Choice ? Same($"{where}: refusal", said, want) : $"{where}: exit {exit}: {said}";
                if (why != null) return why;
            }
            return null;
        });
        Case(rb0c1, () =>
        {
            // Sel ships Dup.esp, which Other (lower, enabled, not ticked) also has, and Upd.esm, which the game's Data also has
            // (a cleaned master); each pair differs in bytes. Both arms load both names, each from its own copy.
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Sel", "Sel.esp", "Dup.esp", "Upd.esm"), Mod("Other", "Dup.esp"), Mod("A", "A.esp")],
                                     ["Sel", "Other", "A"], ["A.esp", "Sel.esp", "Dup.esp"], ["Base.esm", "Upd.esm"]);
            WritePlugin(PyPath.Join(inst, "mods", "Other", "Dup.esp"), ["Base.esm"], records: 7);
            WritePlugin(PyPath.Join(inst, "mods", "Sel", "Upd.esm"), ["Base.esm"], esm: true, records: 3);
            File.WriteAllText(PyPath.Join(inst, "ModOrganizer.ini"), "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(P)\n");
            string Rel(string p) => Path.GetRelativePath(t.Root, p).Replace('\\', '/');
            string Copies(string name) => string.Join(" ", Directory.EnumerateFiles(t.Root, name, SearchOption.AllDirectories).Select(Rel).Order(StringComparer.Ordinal));
            // the fixture: two copies of each name, and they differ
            string? fx = Same("copies of Dup.esp", Copies("Dup.esp"), "instance/mods/Other/Dup.esp instance/mods/Sel/Dup.esp")
                         ?? Same("copies of Upd.esm", Copies("Upd.esm"), "game/Data/Upd.esm instance/mods/Sel/Upd.esm")
                         ?? (Hashing.Sha256File(PyPath.Join(inst, "mods", "Other", "Dup.esp")) == Hashing.Sha256File(PyPath.Join(inst, "mods", "Sel", "Dup.esp"))
                             || Hashing.Sha256File(PyPath.Join(game, "Data", "Upd.esm")) == Hashing.Sha256File(PyPath.Join(inst, "mods", "Sel", "Upd.esm"))
                             ? "the fixture: a pair of copies has the same bytes" : null);
            if (fx != null) return fx;
            PyJson.WritePipelineFile(t.At("entry.json"), InPlaceEntry(inst, game, ["Sel"], ["geometry.object-overlap"]));
            var (exit, output) = Self(t.At("runlog"), "run", "--entry", t.At("entry.json"), "--out", t.At("out"), "--through", "scope");
            if (exit != Exit.Ok)
                return $"exit {exit}: " + string.Join(" | ", output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("REFUSED") || l.Contains(": accepted")));
            // what each arm's real scope read: the plugin, the copy's place and whether its bytes are that copy's
            string Read(string arm) => string.Join(" ", L(D(D(PyJson.ReadPipelineFile(t.At($"out/scope/{arm}/scope.json")))["configuration"])["plugins"]).Select(D)
                .Where(r => S(r["Name"]) is "Dup.esp" or "Upd.esm")
                .Select(r => $"{S(r["Name"])}={Rel(S(r["Path"]))}{(Equals(r["Sha256"], Hashing.Sha256File(S(r["Path"]))) ? "" : " (other bytes)")}"));
            return Same("without the selection, the scope read", Read("candidate-00-baseline"), "Upd.esm=game/Data/Upd.esm Dup.esp=instance/mods/Other/Dup.esp")
                   ?? Same("the scan's load order, the scope read", Read("candidate-01"), "Upd.esm=instance/mods/Sel/Upd.esm Dup.esp=instance/mods/Sel/Dup.esp")
                   ?? Same("scope sentence", S(D(PyJson.ReadPipelineFile(t.At("out/scope/scope-line.json")))["line"]),
                           "Dup.esp of Sel replaces the Dup.esp in Other, which still loads without Sel, so this check compares its objects only in the cells the "
                           + "checked plugins edit. Upd.esm of Sel replaces the Upd.esm in the game's Data folder, which still loads without Sel, so this check "
                           + "compares its objects only in the cells the checked plugins edit. Sel.esp of Sel places nothing "
                           + "in any cell, so no other plugin shares its cells.");
        });
        Case(b6, () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Lib", ("Lib.esm", ["Base.esm"])), new ModFolder("Uses", ("Uses.esp", ["Base.esm", "Lib.esm"]))],
                                     ["Uses", "Lib"], ["Lib.esm", "Uses.esp"]);
            File.WriteAllText(PyPath.Join(inst, "ModOrganizer.ini"), "[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(P)\n");
            PyJson.WritePipelineFile(t.At("entry.json"), InPlaceEntry(inst, game, ["Lib"], ["geometry.object-overlap"]));
            var (exit, output) = Self(t.At("runlog"), "run", "--entry", t.At("entry.json"), "--out", t.At("out"), "--through", "scope");
            if (exit != Exit.Choice) return $"exit {exit}: {(output.Length > 600 ? output[^600..] : output)}";
            if (!output.Contains("REFUSED: without the selected mods, Uses.esp of Uses needs Lib.esm, which only they load; tick Uses too, or pick another mod.")
                || output.Contains("MISSING MASTER"))
                return $"the refusal must come from the order check, said in one sentence naming the dependent Uses.esp: {(output.Length > 600 ? output[^600..] : output)}";
            var status = Self(t.At("runlog"), "status", "--out", t.At("out"));
            return status.exit == Exit.Ok && status.output.Contains("census               accepted ") && status.output.Contains("scope                not accepted (")
                ? null : $"status: {status.output}";
        });
    }
}
