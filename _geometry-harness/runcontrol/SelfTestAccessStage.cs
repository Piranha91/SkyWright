using System.Diagnostics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.RunLog;

namespace RunControl;

// The NPC access check as a scan runs it: the registry's own row planned with its box ticked and not, the arm-orders file runcontrol
// writes for it, one real child process, its receipt, and the bundle's join over what the run left. The child is a stand-in for
// npcaccessprobe (a short PowerShell script, named through the plan's probe command, that writes a saved result to --output): what
// is under test is the wiring, not the check's verdicts.
public static partial class SelfTestFinalize
{
    const string HeldWords = "Off by default: its results have not yet been confirmed in the game on a real load order.";

    enum StandIn { Writes, Fails, Waits }

    sealed class AccessScan : IDisposable
    {
        internal readonly string Root = PyPath.Resolve(Path.Combine(Path.GetTempPath(), "rc-access-scan-" + Guid.NewGuid().ToString("N")[..12]));
        internal string Run => Path.Combine(Root, "run");
        internal string OutDir => Path.Combine(Run, "outputs", AccessJoinBundle.NpcCheck);
        internal string Commands => Path.Combine(Root, "commands.txt");
        internal string PidFile => Path.Combine(Root, "pid.txt");
        internal string Store => Path.Combine(Root, "runlog");
        internal string Selected => Path.Combine(Run, "candidate-01.json");
        internal string Without => Path.Combine(Run, "candidate-00-baseline.json");
        internal readonly PyDict Plan;
        internal readonly Ledger Ledger;
        internal readonly string? NoRow;
        readonly string? _storeBefore = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");

        internal AccessScan(bool ticked, StandIn probe = StandIn.Writes, bool lab = false)
        {
            Directory.CreateDirectory(Run); Directory.CreateDirectory(Store);
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Store);
            string instance = Path.Combine(Root, "instance");
            foreach (string d in new[] { "profiles/fixture", "mods/Town", "mods/Textures", "mods/Base", "overwrite" }) Directory.CreateDirectory(Path.Combine(instance, d));
            File.WriteAllText(Path.Combine(instance, "mods", "Town", "Town.esp"), ""); File.WriteAllText(Path.Combine(instance, "mods", "Town", "Unticked.esp"), "");
            File.WriteAllText(Path.Combine(instance, "mods", "Base", "Base.esp"), "");
            PyDict Arm(string id, string kind, string file, string arm, string[] plugins, string[] mods)
            {
                Candidates.Write(file, new PyDict { ["SchemaVersion"] = 1L, ["Name"] = "fixture: " + arm, ["BaseProfile"] = "fixture", ["Plugins"] = Py.Objs(plugins),
                    ["Mods"] = Py.Objs(mods), ["Changes"] = new List<object?>(), ["Provenance"] = new PyDict { ["arm"] = arm } });
                return new() { ["armId"] = id, ["kind"] = kind, ["candidateFile"] = Path.GetFileName(file), ["candidatePath"] = file,
                    ["candidateSha256"] = ConfigurationIdentity.Sha256File(file), ["requested"] = new PyDict { ["plugins"] = new List<object?>() } };
            }
            var combined = Arm(lab ? "baseline" : "candidate-01", lab ? "baseline" : "candidate", Selected, "combined", ["Skyrim.esm", "Base.esp", "Town.esp"], ["Textures", "Town", "Base"]);
            var arms = lab ? new List<PyDict> { combined } : [Arm("baseline", "baseline", Without, "without-selection", ["Skyrim.esm", "Base.esp"], ["Base"]), combined];
            string scope = Path.Combine(Run, "scope.json"); File.WriteAllText(scope, "{}");

            string saved = Path.Combine(Root, "saved.json"), script = Path.Combine(Root, "npcaccessprobe.ps1");
            File.WriteAllText(saved, SelfTestAccessJoin.Npc("000A01"));
            File.WriteAllText(script, $"""
                $PID | Set-Content -LiteralPath '{PidFile}.writing'; Move-Item -LiteralPath '{PidFile}.writing' '{PidFile}' -Force
                Add-Content -LiteralPath '{Commands}' ($args -join '|')
                $out = $args[[array]::IndexOf($args, '--output') + 1]
                New-Item -ItemType Directory -Force $out | Out-Null
                """ + "\r\n" + probe switch
            {
                StandIn.Fails => "[Console]::Error.WriteLine('npcaccessprobe could not finish: the marker table is not readable; check the named input and run it again.'); exit 2",
                StandIn.Waits => "Set-Content (Join-Path $out 'npc-access.md') 'half'; Start-Sleep -Seconds 60; exit 0",
                _ => $"[IO.File]::WriteAllText((Join-Path $out 'npc-access.json'), [IO.File]::ReadAllText('{saved}')); Set-Content (Join-Path $out 'npc-access.md') 'whole'; exit 0",
            });
            string shell = PyOrder.Fwd(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
            var opts = new PyDict { ["harness"] = Checkout.Harness, ["instance"] = instance, ["profile"] = "fixture", ["game"] = Path.Combine(Root, "game"),
                ["probeCmd"] = new PyDict { ["npcaccessprobe"] = $"{shell} -NoProfile -NonInteractive -ExecutionPolicy Bypass -File {PyOrder.Fwd(script)}" } };

            var registry = Registry.Load(Checkout.Registry);
            var row = Registry.CheckById(registry, AccessJoinBundle.NpcCheck);
            NoRow = row is null ? $"the registry has no {AccessJoinBundle.NpcCheck}, so a scan cannot run it" : null;
            var checks = new List<PyDict>();
            if (row is not null)
                (checks, _, _, _, _) = RunControl.Plan.FreezeChecks([row], Registry.Applicability(registry, null), arms, lab ? "baseline" : "candidate-01",
                    ticked ? new HashSet<string> { AccessJoinBundle.NpcCheck } : [], new PyDict(), null, Checkout.Harness, ["unsupported", "manual"]);
            foreach (var c in checks) c["prerequisites"] = new List<object?>();   // the order's own check is not part of this fixture
            Plan = new()
            {
                ["planId"] = "fixture-access", ["arms"] = arms.Cast<object?>().ToList(), ["checks"] = checks.Cast<object?>().ToList(), ["targets"] = new List<object?>(), ["options"] = opts,
                ["budgets"] = new PyDict(), ["configuration"] = new PyDict(), ["tools"] = new PyDict(), ["explicitDecisions"] = new PyDict { ["exclude"] = new PyDict() },
                ["states"] = new PyDict { ["selected"] = new List<object?>() },
                ["registry"] = new PyDict { ["path"] = Checkout.Registry, ["sha256"] = Registry.Sha256(Checkout.Registry), ["registryVersion"] = (long)VerifyBundle.CurrentRegistryVersion },
                ["scope"] = new PyDict { ["path"] = scope, ["sha256"] = Hashing.Sha256File(scope) },
            };
            var programs = new PyDict();
            foreach (string pid in new[] { PlanIdentity.Controller, PlanIdentity.ProgramId("npcaccessprobe") }) programs[pid] = PlanIdentity.Measure(opts, Checkout.Harness, pid);
            Plan["toolIdentity"] = new PyDict { ["programs"] = programs, ["contract"] = 1L };
            Ledger = new Ledger(Run, Plan) { Doc = new PyDict { ["planId"] = Plan["planId"], ["entries"] = new PyDict() } };
        }

        internal string Evaluate() => Captured(() => { EvaluateRun.Execute(new Executor(Run, Plan, Ledger, false), () => { }); return 0; }).stdout;

        // the app's Stop, as Launcher.AbortProbe does it: once the child runs, the mark, then its process tree killed
        internal Task StopOnceRunning() => Task.Run(() =>
        {
            for (int i = 0; i < 600 && !File.Exists(PidFile); i++) Thread.Sleep(50);
            Thread.Sleep(300);
            int pid = int.Parse(File.ReadAllText(PidFile).Trim());
            StopMarks.Write(Store, AccessJoinBundle.NpcCheck);
            using var p = Process.GetProcessById(pid);
            p.Kill(entireProcessTree: true);
        });

        internal string Status(string arm = "candidate-01") => Ev.Str(Ledger.Entry(AccessJoinBundle.NpcCheck, arm, null)?.Get("status") ?? "(none)");
        internal string Detail(string arm = "candidate-01") => PyJson.Dumps(Ledger.Entry(AccessJoinBundle.NpcCheck, arm, null));
        internal string[] Launched => File.Exists(Commands) ? File.ReadAllLines(Commands) : [];

        /// <summary>The run as `bundle` holds it (its ledger, plan, receipts, and each receipt's outputs under evidence), with the join step run on it.</summary>
        internal (string Dir, PyDict? Said, AccessJoinSaved? Saved) Bundle()
        {
            string d = Path.Combine(Root, "bundle");
            Directory.CreateDirectory(Path.Combine(d, "receipts"));
            EnrichCommit.Write(PyPath.Join(d, "ledger.json"), Ledger.Doc);
            EnrichCommit.Write(PyPath.Join(d, "plan.json"), Plan);
            EnrichCommit.Write(PyPath.Join(d, "disposition.json"), new PyDict { ["planId"] = Plan["planId"] });
            EnrichCommit.Write(PyPath.Join(d, "manifest.json"), new PyDict { ["evidence"] = new List<object?>(), ["required"] = new List<object?>() });
            foreach (string r in Directory.Exists(Path.Combine(Run, "receipts")) ? Directory.GetFiles(Path.Combine(Run, "receipts"), "*.json") : [])
            {
                File.Copy(r, Path.Combine(d, "receipts", Path.GetFileName(r)));
                foreach (var o in Ev.Items(D(PyJson.LoadEvalFile(r)).Get("outputs")).Select(D).Where(o => o.Get("sha256") is not null))   // null: named, never written
                {
                    string to = Path.Combine(d, VerifyBundle.ReceiptEvidenceRel(PyPath.AsPosix(Ev.Str(o["path"]))));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(Path.Combine(Run, Ev.Str(o["path"])), to);
                }
            }
            var said = AccessJoinBundle.Step(d, null);
            string file = AccessJoinFile.PathIn(d);
            return (d, said, File.Exists(file) ? AccessJoinFile.ReadFile(file).Saved : null);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", _storeBefore);
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal static void RunAccessStage(Action<string, Func<string?>> @case)
    {
        Case = @case;
        Case("access scan: the registry holds the NPC check off with its reason, and has no player check", () =>
        {
            var registry = Registry.Load(Checkout.Registry);
            if (Registry.CheckById(registry, AccessJoinBundle.PlayerCheck) is not null) return "the player check has a row, and it is not part of this version";
            if (Registry.CheckById(registry, AccessJoinBundle.NpcCheck) is not { } row) return "the registry has no NPC access check";
            var errors = Registry.Validate(registry);
            if (errors.Count > 0) return string.Join("; ", errors);
            return row.Get("optIn") is true && Ev.Eq(row.Get("required"), false) ? Same("the reason", Ev.Str(row.Get("heldWhy")), HeldWords) : "the check is not off by default";
        });

        Case("access scan: ticked, the scan writes the two load orders and the selected mods, runs the check once on the scanned order, and the bundle joins its result", () =>
        {
            using var s = new AccessScan(ticked: true);
            if (s.NoRow is { } none) return none;
            string log = s.Evaluate();
            if (s.Status() != "completed") return $"the check is {s.Status()}: {s.Detail()} {log}";
            if (s.Launched.Length != 1) return $"the check was started {s.Launched.Length} time(s)";
            string orders = Path.Combine(s.OutDir, "arm-orders.json"), result = Path.Combine(s.OutDir, "candidate-01");
            var argv = s.Launched[0].Split('|');
            string After(string flag) => Array.IndexOf(argv, flag) is >= 0 and var i && i + 1 < argv.Length ? Path.GetFullPath(argv[i + 1]) : "(none)";
            if (!argv.Contains("--check") || argv.Contains("--order") || argv.Contains("--json")) return "the command line is " + s.Launched[0];
            if (!argv.Contains("--evaluated-rooms")) return "the check is not told to keep to the rooms the selected mods put in question: " + s.Launched[0];
            if ((Same("--arm-orders", After("--arm-orders"), orders) ?? Same("--output", After("--output"), result)
                ?? Same("--saved-results", After("--saved-results"), Path.Combine(s.OutDir, "saved"))) is { } wrong) return wrong;
            var a = AccessArmOrders.Read(orders);
            string mods = string.Join("; ", a.Selection.Select(m => $"{m.Mod} [{string.Join(",", m.Plugins)}] [{string.Join(",", m.Folders)}]"));
            if ((Same("the order without the mods", Path.GetFullPath(a.Previous.Candidate), s.Without) ?? Same("the scanned order", Path.GetFullPath(a.Candidate.Candidate), s.Selected)
                ?? Same("the entry", $"{a.EntryKind}: {a.Previous.Arm} > {a.Candidate.Arm}", "in-place: without-selection > combined")
                ?? Same("the selected mods", mods, "Textures [] [Textures]; Town [Town.esp] [Town]")) is { } bad) return bad;
            var receipt = D(PyJson.LoadEvalFile(Path.Combine(s.Run, "receipts", Ledger.Key(AccessJoinBundle.NpcCheck, "candidate-01", null) + ".json")));
            if (Same("the receipt's files", string.Join(", ", Ev.Items(receipt.Get("outputs")).Select(o => Path.GetFileName(Ev.Str(Ev.G(o, "path"))))), "npc-access.json, npc-access.md, arm-orders.json") is { } files) return files;
            var (_, said, saved) = s.Bundle();
            return saved is null ? "the bundle has no joined file: " + Ev.Str(said?.Get("sentence"))
                : Same("the join", $"{Ev.Str(said!.Get("status"))}, {saved.Receipts[0].State}, {saved.Join.Totals.LostUses} blocked", "one-check, Ran, 1 blocked");
        });

        Case("access scan: resumed with the check kept from before, verify-bundle points to its warnings as after the first run", () =>
        {
            using var s = new AccessScan(ticked: true);
            if (s.NoRow is { } none) return none;
            s.Evaluate(); s.Evaluate();
            var (dir, _, _) = s.Bundle();
            Captured(() => VerifyBundle.Run(dir, quiet: true));
            var counted = Ev.Items(Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks")).Get("counted")).ToList();
            // this fixture's manifest is not a whole bundle's: its results are withheld, and the pointer to them is still given
            var verified = D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json")));
            return Same("the check", s.Status(), "reused") ?? Same("what verify-bundle says of it", counted.Count == 1 ? Ev.Str(counted[0]) : "nothing", AccessJoinBundle.CountedElsewhere(AccessJoinBundle.NpcCheck))
                ?? (Ev.OrEmpty(verified.Get("bundle")).Get("complete") is true ? "the fixture's bundle verifies as whole, so it no longer shows that the results of one that is not are withheld" : null)
                ?? (Ev.OrEmpty(verified.Get("accessChecks")).ContainsKey("results") ? "the results of a bundle that is not whole are given" : null);
        });

        Case("access scan: two scans from one Work Folder keep the judged rooms in the same place, and a scan without one keeps them in its own folder", () =>
        {
            string work = PyPath.Resolve(Path.Combine(Path.GetTempPath(), "rc-access-work-" + Guid.NewGuid().ToString("N")[..12]));
            string? Folder(bool fromWork)
            {
                using var s = new AccessScan(ticked: true);
                if (s.NoRow is { } none) return none;
                if (fromWork) AccessSavedFolder.Note(work, s.Root);
                s.Evaluate();
                var argv = s.Launched[0].Split('|');
                return Path.GetFullPath(argv[Array.IndexOf(argv, "--saved-results") + 1]).Replace(Path.GetFullPath(s.OutDir), "(its own)");
            }
            string shared = Path.GetFullPath(Path.Combine(work, "npc-access-saved"));
            return Same("the first scan", Folder(true), shared) ?? Same("the second scan", Folder(true), shared) ?? Same("without a Work Folder", Folder(false), Path.Combine("(its own)", "saved"));
        });

        Case("access scan: every check of the shipped registry can be planned, whether or not it is selected", () =>
        {
            string? root = HarnessShared.CheckoutLayout.Locate(null, out _)?.Checkout;
            if (root == null) return "this build is not inside a SkyWright checkout, so its registry was not read";
            var checks = PyValue.Iter(Registry.Load(HarnessShared.CheckoutLayout.Registry(root)).Get("checks")).Select(D).ToList();
            return checks.Any(c => S(c["id"]) == AccessJoinBundle.NpcCheck) ? checks.Select(RunControl.Plan.Unfillable).FirstOrDefault(w => w != null) : "the registry has no NPC check";
        });

        Case("access scan: a placeholder nothing fills is refused, and so is one that would reach a probe unfilled inside a longer argument", () =>
        {
            string? Of(string arg) => RunControl.Plan.Unfillable(new PyDict { ["id"] = "x", ["adapter"] = new PyDict { ["args"] = new List<object?> { "--saved-results", arg } } });
            foreach (string whole in new[] { "{savedRooms}", "{out}/{arm}", "{target}" })
                if (Of(whole) is { } why) return $"{whole} was refused: {why}";
            if (Of("{nobody}")?.Contains("{nobody}, which this controller cannot fill") != true) return "an unknown placeholder was not refused";
            foreach (string part in new[] { "{savedRooms}/more", "--saved-results={savedRooms}", "{armOrders}.json", "x{target}" })
                if (Of(part) is not { } said || !said.Contains($"'{part}'")) return $"{part} was not refused, so the probe would be handed it as it is written";
            return null;
        });

        Case("access scan: not ticked, no check process starts, and the bundle has no joined file and says nothing of access", () =>
        {
            using var s = new AccessScan(ticked: false);
            if (s.NoRow is { } none) return none;
            s.Evaluate();
            if (s.Launched.Length != 0) return "the check was started";
            if (Directory.Exists(s.OutDir)) return "the check has an output folder";
            var (dir, said, saved) = s.Bundle();
            var manifest = D(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json")));
            Captured(() => VerifyBundle.Run(dir, quiet: true));
            return Same("the check", s.Status(), "held-back")
                ?? Same("what verify-bundle says of it", Ev.Str(Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks")).Get("off") ?? "nothing"), AccessJoinFile.NotRun(npc: true, player: false))
                ?? (said is not null || saved is not null || Directory.Exists(Path.Combine(dir, "enrichment")) || manifest.ContainsKey("enrichmentStatus") ? "the bundle got an access join" : null);
        });

        Case("access scan: stopped in the middle of the check, nothing it wrote is used, it is not started again, and the bundle says it did not finish", () =>
        {
            using var s = new AccessScan(ticked: true, StandIn.Waits);
            if (s.NoRow is { } none) return none;
            var stop = s.StopOnceRunning();
            s.Evaluate();
            stop.Wait(TimeSpan.FromSeconds(30));
            if (s.Status() != "rejected(stopped-by-you)") return $"the check is {s.Status()}: {s.Detail()}";
            s.Evaluate();
            if (s.Launched.Length != 1) return $"the check was started {s.Launched.Length} time(s)";
            var (_, _, saved) = s.Bundle();
            return saved is null ? "the bundle has no joined file to say so" : Same("the receipt", saved.Receipts[0].State + ": " + saved.Receipts[0].Why, "Stopped: The NPC check did not finish in this run, so its uses are not in this view.")
                ?? (saved.Join.Rows.Count == 0 && saved.CombinedWarnings is null ? null : "a stopped check's uses are in the view");
        });

        Case("access scan: a check that fails is recorded failed with what it said, and the bundle holds one sentence and no result", () =>
        {
            using var s = new AccessScan(ticked: true, StandIn.Fails);
            if (s.NoRow is { } none) return none;
            s.Evaluate();
            if (!s.Status().StartsWith("rejected(", StringComparison.Ordinal)) return $"the check is {s.Status()}: {s.Detail()}";
            var receipt = D(PyJson.LoadEvalFile(Path.Combine(s.Run, "receipts", Ledger.Key(AccessJoinBundle.NpcCheck, "candidate-01", null) + ".json")));
            if (!Ev.Eq(receipt.Get("exitCode"), 2L)) return "the receipt's exit code is " + Ev.Str(receipt.Get("exitCode"));
            string log = receipt.Get("log") is string l ? File.ReadAllText(Path.Combine(s.Run, l)) : "";
            if (!log.Contains("npcaccessprobe could not finish: the marker table is not readable")) return "the check's own sentence is not in its log: " + log;
            var (_, _, saved) = s.Bundle();
            return saved is null ? "the bundle has no joined file to say so" : Same("the receipt", saved.Receipts[0].State + ": " + saved.Receipts[0].Why, "Failed: The NPC check failed in this run, so its uses are not in this view.")
                ?? (saved.Join.Rows.Count == 0 && saved.CombinedWarnings is null ? null : "a failed check's uses are in the view");
        });

        Case("access scan: with no load order without the selected mods to compare, the check is not started and one sentence says what to do", () =>
        {
            using var s = new AccessScan(ticked: true, lab: true);
            if (s.NoRow is { } none) return none;
            s.Evaluate();
            if (s.Launched.Length != 0) return "the check was started";
            var receipt = D(PyJson.LoadEvalFile(Path.Combine(s.Run, "receipts", Ledger.Key(AccessJoinBundle.NpcCheck, "baseline", null) + ".json")));
            return Same("status", s.Status("baseline"), "blocked(access-arms)")
                ?? Same("why", Ev.Str(Ev.OrEmpty(receipt.Get("result")).Get("note")), "The NPC access check compares the load order with and without the selected mods, and this run has no second setup; start it as a scan from the app.");
        });
    }
}
