using System.Diagnostics;
using HarnessShared;
using SkyWright.Engine;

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
                ["configuration"] = new PyDict(),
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
