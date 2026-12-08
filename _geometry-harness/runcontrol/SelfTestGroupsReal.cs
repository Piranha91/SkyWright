using System.Diagnostics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.RunLog;

namespace RunControl;

// Item 35, review of round 6 points 1 and 2: the checks run together through the executor's real RunChild path, each
// with a real child process (a short PowerShell script), validated and receipted in a real ledger. The stand-ins of
// SelfTestGroups decide "failed by its exit code" themselves; these cases let the executor decide it.
public static partial class SelfTestFinalize
{
    sealed class RealGroup : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "rc-real-group-" + Guid.NewGuid().ToString("N"));
        internal readonly PyDict Plan, Arm;
        internal readonly Ledger Ledger;
        internal readonly Executor Ex;
        internal readonly string Store;
        readonly string? _storeBefore;

        internal RealGroup()
        {
            Directory.CreateDirectory(Root);
            Store = Path.Combine(Root, "runlog");
            Directory.CreateDirectory(Store);
            _storeBefore = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Store);
            string candidate = Path.Combine(Root, "fixture.json"); File.WriteAllText(candidate, "{}");
            string scope = Path.Combine(Root, "scope.json"); File.WriteAllText(scope, "{}");
            Arm = new() { ["armId"] = "baseline", ["kind"] = "baseline", ["candidateFile"] = "fixture.json", ["candidatePath"] = candidate,
                ["candidateSha256"] = ConfigurationIdentity.Sha256File(candidate), ["requested"] = new PyDict { ["plugins"] = new List<object?>() } };
            Plan = new() { ["planId"] = "fixture-real-group", ["arms"] = new List<object?> { Arm }, ["checks"] = new List<object?>(),
                ["targets"] = new List<object?>(), ["options"] = new PyDict { ["harness"] = Checkout.Harness }, ["budgets"] = new PyDict(),
                ["configuration"] = new PyDict(), ["tools"] = new PyDict(),
                ["registry"] = new PyDict { ["path"] = Checkout.Registry, ["sha256"] = Registry.Sha256(Checkout.Registry),
                    ["registryVersion"] = (long)VerifyBundle.CurrentRegistryVersion },
                ["scope"] = new PyDict { ["path"] = scope, ["sha256"] = Hashing.Sha256File(scope) } };
            var opts = Ev.OrEmpty(Plan.Get("options"));
            Plan["toolIdentity"] = new PyDict { ["programs"] = new PyDict { [PlanIdentity.Controller] = PlanIdentity.Measure(opts, Checkout.Harness, PlanIdentity.Controller) },
                ["contract"] = 1L };
            Ledger = new Ledger(Root, Plan) { Doc = new PyDict { ["planId"] = Plan["planId"], ["entries"] = new PyDict() } };
            Ex = new Executor(Root, Plan, Ledger, false);
        }

        // a check whose result is its child's log (adapter output "text"): no program of its own to identify
        internal static PyDict Check(string id) => new()
        {
            ["checkId"] = id, ["status"] = "planned",
            ["adapter"] = new PyDict { ["kind"] = "fixture-text", ["output"] = "text" },
            ["evidence"] = new PyDict { ["strength"] = "calibrated-inference" },
        };

        internal static List<string> Ps(string script) => ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script];

        // runs the checks together (one group) through RunChild, each with its own child's argv
        internal void Run(Dictionary<string, List<string>> argv)
        {
            var checks = argv.Keys.Select(Check).ToList();
            GroupRun.Run(Ex, [checks], c => Ex.RunChild(c, Arm, null, argv[Ev.Str(c["checkId"])], new List<string>()), _ => 0.1);
        }

        internal bool Marked(string id) => File.Exists(Path.Combine(Store, StopMarks.Folder, id + ".txt"));
        internal static int Runs(string countFile) => File.Exists(countFile) ? File.ReadAllLines(countFile).Length : 0;

        // the app's Stop, as Launcher.AbortProbe does it: once the child has written its pid file, the mark, then its tree killed
        internal Task StopWhen(string pidFile, string id) => Task.Run(() =>
        {
            for (int i = 0; i < 400 && !File.Exists(pidFile); i++) Thread.Sleep(50);
            Thread.Sleep(200);
            int pid = int.Parse(File.ReadAllText(pidFile).Trim());
            StopMarks.Write(Store, id);
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
        });

        internal string Status(string id) => Ev.Str(Ledger.Entry(id, "baseline", null)?.Get("status") ?? "(none)");
        internal string Detail(string id) => PyJson.Dumps(Ledger.Entry(id, "baseline", null));

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", _storeBefore);
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static void RunGroupsReal()
    {
        Case("together, real children: a check that fails beside another and succeeds on its own is accepted, not a duplicate receipt", () =>
        {
            using var g = new RealGroup();
            string flag = Path.Combine(g.Root, "a-ran-once");
            var (_, stdout, _) = Captured(() =>
            {
                g.Run(new()
                {
                    // a: exits 3 the first time (while b runs), 0 once it is run again on its own
                    ["a"] = RealGroup.Ps($"if (Test-Path '{flag}') {{ 'a alone'; exit 0 }} else {{ New-Item -ItemType File '{flag}' | Out-Null; Start-Sleep -Milliseconds 300; 'a beside'; exit 3 }}"),
                    ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 2500; 'b'; exit 0"),
                });
                return 0;
            });
            if (!stdout.Contains("check a [baseline] failed while other checks ran beside it (exit 3); running it again on its own")) return $"a was not run again on its own: {stdout}";
            if (g.Status("a") != "completed") return $"a is {g.Status("a")} after its run on its own succeeded: {g.Detail("a")}";
            return g.Status("b") == "completed" ? null : $"b is {g.Status("b")}";
        });

        Case("together, real children: a refusal beside another is recorded as the refusal it is, and not run again", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs");
            var (_, stdout, _) = Captured(() =>
            {
                g.Run(new()
                {
                    ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; Start-Sleep -Milliseconds 300; 'REFUSED: the fixture refuses'; exit 2"),
                    ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 2500; 'b'; exit 0"),
                });
                return 0;
            });
            int runs = File.Exists(count) ? File.ReadAllLines(count).Length : 0;
            if (runs != 1) return $"a ran {runs} time(s); a refusal is not run again";
            return g.Status("a") == "rejected(refused)" ? null : $"a is {g.Status("a")}, not rejected(refused): {g.Detail("a")}";
        });

        Case("together, real children: a check the modder stops mid-group (its probe killed from outside) is recorded stopped by them and not run again", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs"), pidFile = Path.Combine(g.Root, "a-pid");
            // the app's Stop, as Launcher.AbortProbe does it: the mark, then the probe's process tree killed
            var stop = Task.Run(() =>
            {
                for (int i = 0; i < 300 && !File.Exists(pidFile); i++) Thread.Sleep(50);
                Thread.Sleep(200);
                int pid = int.Parse(File.ReadAllText(pidFile).Trim());
                StopMarks.Write(g.Store, "a");
                using var p = Process.GetProcessById(pid);
                p.Kill(entireProcessTree: true);
            });
            var (_, stdout, _) = Captured(() =>
            {
                g.Run(new()
                {
                    ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; Set-Content '{pidFile}' $PID; Start-Sleep -Seconds 20; exit 0"),
                    ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 4000; 'b'; exit 0"),
                });
                return 0;
            });
            stop.Wait();
            int runs = File.Exists(count) ? File.ReadAllLines(count).Length : 0;
            if (runs != 1) return $"a ran {runs} time(s); a check stopped by the modder is not run again: {stdout}";
            if (g.Status("a") != "rejected(stopped-by-you)") return $"a is {g.Status("a")}, not {"rejected(stopped-by-you)"}: {g.Detail("a")}";
            if (!stdout.Contains("check a [baseline] was stopped by you while it ran; it is not run again")) return $"the stop was not said: {stdout}";
            return g.Status("b") == "completed" ? null : $"b is {g.Status("b")}; the other check ends on its own";
        });

        Case("together, real children: a check the modder stopped is not started on a resume, and its mark is used up", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs"), pidFile = Path.Combine(g.Root, "a-pid");
            var stop = g.StopWhen(pidFile, "a");
            var argv = new Dictionary<string, List<string>>
            {
                // the first run is stopped; a later start would find the pid file and crash at once (exit 5)
                ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; if (Test-Path '{pidFile}') {{ exit 5 }}; Set-Content '{pidFile}' $PID; Start-Sleep -Seconds 20; exit 0"),
                ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 4000; 'b'; exit 0"),
            };
            Captured(() => { g.Run(argv); return 0; });
            stop.Wait();
            if (g.Status("a") != "rejected(stopped-by-you)") return $"a is {g.Status("a")} after the stop: {g.Detail("a")}";
            if (g.Marked("a")) return "the mark outlived the result it labelled";
            // Continue: the same run again on the same ledger
            var (_, stdout, _) = Captured(() => { g.Run(argv); return 0; });
            if (RealGroup.Runs(count) != 1) return $"a was started {RealGroup.Runs(count)} time(s); a resume does not start a check the modder stopped: {stdout}";
            if (g.Status("a") != "rejected(stopped-by-you)") return $"a is {g.Status("a")} after the resume, not stopped by you: {g.Detail("a")}";
            return stdout.Contains("check a [baseline] was stopped by you; it is not started again") ? null : $"the resume did not say why a was not started: {stdout}";
        });

        Case("together, real children: a check the modder stops during its run on its own is recorded stopped by them", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs"), flag = Path.Combine(g.Root, "a-beside"), pidFile = Path.Combine(g.Root, "a-alone-pid");
            var stop = g.StopWhen(pidFile, "a");
            var (_, stdout, _) = Captured(() =>
            {
                g.Run(new()
                {
                    // beside b it fails by its exit (3); on its own it runs long, and is stopped there
                    ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; if (Test-Path '{flag}') {{ Set-Content '{pidFile}' $PID; Start-Sleep -Seconds 20; exit 0 }} else {{ New-Item -ItemType File '{flag}' | Out-Null; Start-Sleep -Milliseconds 300; exit 3 }}"),
                    ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 2500; 'b'; exit 0"),
                });
                return 0;
            });
            stop.Wait();
            if (RealGroup.Runs(count) != 2) return $"a ran {RealGroup.Runs(count)} time(s), not beside and then on its own: {stdout}";
            if (g.Status("a") != "rejected(stopped-by-you)") return $"a is {g.Status("a")}, not stopped by you: {g.Detail("a")}";
            if (g.Marked("a")) return "the mark outlived the result it labelled";
            return stdout.Contains("check a [baseline] was stopped by you while it ran; it is not run again") ? null : $"the stop was not said: {stdout}";
        });

        Case("together, real children: a check the modder stopped before it started is never started", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs");
            StopMarks.Write(g.Store, "a");
            Captured(() =>
            {
                g.Run(new()
                {
                    ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; exit 0"),
                    ["b"] = RealGroup.Ps("'b'; exit 0"),
                });
                return 0;
            });
            if (RealGroup.Runs(count) != 0) return $"a was started {RealGroup.Runs(count)} time(s)";
            if (g.Marked("a")) return "the mark outlived the result it labelled";
            if (g.Status("a") != "rejected(stopped-by-you)") return $"a is {g.Status("a")}: {g.Detail("a")}";
            return g.Status("b") == "completed" ? null : $"b is {g.Status("b")}";
        });

        // last corrections, 35 point 3: the swept checks start through one ordersweep child, which runs each probe in turn;
        // the modder's Stop kills one probe and the sweep goes on with the others
        Case("sweep, real children: a probe killed from outside reads failed in the sweep's record, and the other probe still runs", () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "rc-sweep-stop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "cands"));
            try
            {
                string pidFile = Path.Combine(root, "a-pid"), killed = Path.Combine(root, "a-killed");
                // fakea: its first run waits to be stopped; later runs end at once nonzero (the app stops every later pass)
                string fakea = Path.Combine(root, "fakea.cmd");
                File.WriteAllText(fakea, $"@echo off\r\nif exist \"{killed}\" exit /b 1\r\npowershell -NoProfile -NonInteractive -Command \"Set-Content '{pidFile}' $PID; Start-Sleep -Seconds 20\"\r\nexit /b %errorlevel%\r\n");
                // fakeb and the comparison: write an emit with no conflicts wherever --emit points, and exit 0
                string stub = Path.Combine(root, "stub.cmd");
                File.WriteAllText(stub, "@echo off\r\n:loop\r\nif \"%~1\"==\"\" goto end\r\nif \"%~1\"==\"--emit\" echo {\"Conflicts\": []}> \"%~2\"\r\nshift\r\ngoto loop\r\n:end\r\nexit /b 0\r\n");
                foreach (var name in new[] { "candidate-00-baseline.json", "candidate-01.json" })
                    File.WriteAllText(Path.Combine(root, "cands", name), "{\"SchemaVersion\": 1, \"Name\": \"" + name + "\", \"BaseProfile\": \"P\", \"Plugins\": [\"A.esm\"], \"Changes\": []}");
                var stop = Task.Run(() =>
                {
                    for (int i = 0; i < 400 && !File.Exists(pidFile); i++) Thread.Sleep(50);
                    Thread.Sleep(200);
                    File.WriteAllText(killed, "");
                    using var pr = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile).Trim()));
                    pr.Kill(entireProcessTree: true);
                });
                bool was = RunLog.Enabled; RunLog.Enabled = false;
                int code = -99;
                try
                {
                    Captured(() => code = OrderSweep.Sweep(SweepArgs.Parse(new[]
                    {
                        "--candidates", Path.Combine(root, "cands"), "--out", Path.Combine(root, "out"), "--probes", "fakea,fakeb", "--harness", root,
                        "--probe-cmd", "fakea=" + PyOrder.Fwd(fakea), "--probe-cmd", "fakeb=" + PyOrder.Fwd(stub), "--probe-cmd", "conflictdiff=" + PyOrder.Fwd(stub),
                    })));
                }
                catch (SweepExit e) { return $"the sweep stopped as a whole when one probe was killed: {e.Message}"; }
                finally { RunLog.Enabled = was; }
                stop.Wait();
                var jobs = SweepReading.ReadSweepJobs(Path.Combine(root, "out"));
                if (!SweepRows.ProbeFailedHere(jobs, "fakea")) return $"the killed probe does not read failed: {PyJson.Dumps(jobs)}";
                if (SweepRows.ProbeFailedHere(jobs, "fakeb")) return $"the other probe reads failed: {PyJson.Dumps(jobs)}";
                return Ev.Eq(Ev.OrEmpty(jobs.Get("fakeb-candidate-01")).Get("exitCode"), 0L) ? null
                    : $"the sweep did not go on to the other probe's candidate (exit {code}): {PyJson.Dumps(jobs)}";
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        });

        Case("sweep: a swept check the modder stopped is left out of the sweep, recorded stopped by them, and left so on a resume", () =>
        {
            using var g = new RealGroup();
            var check = new PyDict
            {
                ["checkId"] = "geometry.fixture-swept", ["status"] = "planned",
                ["adapter"] = new PyDict { ["kind"] = "ordersweep-probe", ["exe"] = "fakeprobe" },
                ["evidence"] = new PyDict { ["strength"] = "calibrated-inference" },
                ["arms"] = new List<object?> { new PyDict { ["armId"] = "baseline", ["status"] = "planned" } },
            };
            StopMarks.Write(g.Store, "geometry.fixture-swept");
            int steps = 0;
            var (_, said, _) = Captured(() => { SweepRows.Settle(g.Ex, [check], () => steps++); return 0; });
            string Status() => Ev.Str(g.Ledger.Entry("geometry.fixture-swept", "baseline", "arm")?.Get("status") ?? "(none)");
            if (Status() != "rejected(stopped-by-you)") return $"the swept check is {Status()}: {said}";
            if (Directory.Exists(Path.Combine(g.Root, "sweep"))) return "a sweep was started for a check the modder stopped";
            if (g.Marked("geometry.fixture-swept")) return "the mark outlived the result it labelled";
            if (steps != 1) return $"{steps} step(s) counted for one arm";
            string at = Ev.Str(g.Ledger.Entry("geometry.fixture-swept", "baseline", "arm")!.Get("updatedUtc"));
            var (_, again, _) = Captured(() => { SweepRows.Settle(g.Ex, [check], () => steps++); return 0; });
            if (Directory.Exists(Path.Combine(g.Root, "sweep"))) return $"a resume started a sweep for it: {again}";
            if (Status() != "rejected(stopped-by-you)" || Ev.Str(g.Ledger.Entry("geometry.fixture-swept", "baseline", "arm")!.Get("updatedUtc")) != at)
                return $"a resume rewrote its entry: {Status()}";
            return said.Contains("was stopped by you; it is not started again") ? null : $"not said: {said}";
        });

        Case("together, real children: a child killed with no mark (a crash) beside another is still run again on its own", () =>
        {
            using var g = new RealGroup();
            string count = Path.Combine(g.Root, "a-runs"), pidFile = Path.Combine(g.Root, "a-pid");
            var crash = Task.Run(() =>
            {
                for (int i = 0; i < 300 && !File.Exists(pidFile); i++) Thread.Sleep(50);
                Thread.Sleep(200);
                using var p = Process.GetProcessById(int.Parse(File.ReadAllText(pidFile).Trim()));
                p.Kill(entireProcessTree: true);
            });
            Captured(() =>
            {
                g.Run(new()
                {
                    // the first run is killed; the run on its own finds the pid file already there and ends at once
                    ["a"] = RealGroup.Ps($"Add-Content '{count}' 'run'; if (Test-Path '{pidFile}') {{ 'a alone'; exit 0 }}; Set-Content '{pidFile}' $PID; Start-Sleep -Seconds 20; exit 0"),
                    ["b"] = RealGroup.Ps("Start-Sleep -Milliseconds 4000; 'b'; exit 0"),
                });
                return 0;
            });
            crash.Wait();
            int runs = File.Exists(count) ? File.ReadAllLines(count).Length : 0;
            return runs == 2 && g.Status("a") == "completed" ? null : $"a ran {runs} time(s) and is {g.Status("a")}";
        });
    }
}
