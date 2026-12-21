using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

internal static partial class SelfTestOcclusion
{
    sealed class Fixture : IDisposable
    {
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "runcontrol-occlusion-" + Guid.NewGuid().ToString("N"));
        internal string Primary { get; }
        internal OcclusionCheckReport Report { get; set; }
        internal PyDict Plan { get; }
        internal PyDict Arm { get; }
        internal PyDict Check { get; }
        internal PyDict Adapter { get; }
        internal Fixture(bool write = true)
        {
            Directory.CreateDirectory(Root);
            Primary = Path.Combine(Root, "outputs", OcclusionRun.Id, "baseline.json"); Directory.CreateDirectory(Path.GetDirectoryName(Primary)!);
            string plugin = Path.Combine(Root, "Selected.esp"); File.WriteAllText(plugin, "synthetic plugin identity");
            string sha = ConfigurationIdentity.Sha256File(plugin);
            var cfg = ConfigurationIdentity.Compute("candidate:fixture.json",
                new[] { new ConfigPlugin("Selected.esp", plugin, sha, 0, "", false, false, Array.Empty<string>()) },
                Array.Empty<ConfigProvider>(), Array.Empty<ConfigOverlay>(), "load-time", "baseline");
            string checkpoint = Primary + ".resume.work.jsonl"; File.WriteAllText(checkpoint, "fixture checkpoint bytes");
            Report = new(OcclusionCheckReport.CurrentSchema, "held", cfg, new[] { "Selected.esp" }, "fixture scope", Array.Empty<string>(),
                "time allowance reached", "views", false, new(true, 10, 2, 1, 8, false, 1, 1, 0, 0, 0), 120,
                Path.GetFileName(checkpoint), Array.Empty<OcclusionWitness>(), Array.Empty<OcclusionViewIssue>(),
                new[] { OcclusionCheckReport.Capture(Primary, checkpoint, "checkpoint") });
            Adapter = new() { ["kind"] = "probe-json", ["exe"] = "occlprobe", ["output"] = "json",
                ["args"] = Py.Objs(new[] { "--check", "--target", "{target}", "--out", "{json}" }),
                ["result"] = new PyDict { ["kind"] = "detector" } };
            Check = new() { ["checkId"] = OcclusionRun.Id, ["adapter"] = Adapter,
                ["evidence"] = new PyDict { ["strength"] = "calibrated-inference" } };
            string candidate = Path.Combine(Root, "fixture.json"); File.WriteAllText(candidate, "{}");
            string scope = Path.Combine(Root, "scope.json"); File.WriteAllText(scope, "{}");
            Arm = new() { ["armId"] = "baseline", ["kind"] = "baseline", ["candidateFile"] = "fixture.json", ["candidatePath"] = candidate,
                ["candidateSha256"] = ConfigurationIdentity.Sha256File(candidate),
                ["requested"] = new PyDict { ["plugins"] = new List<object?> { new PyDict { ["name"] = "Selected.esp", ["path"] = plugin, ["sha256"] = sha } } } };
            Plan = new() { ["planId"] = "fixture-occlusion", ["arms"] = new List<object?> { Arm }, ["checks"] = new List<object?> { Check },
                ["targets"] = new List<object?> { new PyDict { ["name"] = "Selected.esp" } },
                ["options"] = new PyDict { ["harness"] = Checkout.Harness }, ["budgets"] = new PyDict(), ["configuration"] = new PyDict(),
                ["registry"] = new PyDict { ["path"] = Checkout.Registry, ["sha256"] = Registry.Sha256(Checkout.Registry),
                    ["registryVersion"] = (long)VerifyBundle.CurrentRegistryVersion },
                ["scope"] = new PyDict { ["path"] = scope, ["sha256"] = Hashing.Sha256File(scope) }, ["tools"] = new PyDict() };
            if (write) Write();
        }
        internal void Write() => File.WriteAllText(Primary, JsonSerializer.Serialize(Report, OcclusionCheckReport.Json));
        internal (Executor Ex, Ledger Ledger, PyDict Receipt) Start()
        {
            var programs = new PyDict(); var opts = Ev.OrEmpty(Plan.Get("options"));
            foreach (string pid in new[] { PlanIdentity.Controller, PlanIdentity.ProgramId("occlprobe") })
                programs[pid] = PlanIdentity.Measure(opts, Checkout.Harness, pid);
            Plan["toolIdentity"] = new PyDict { ["programs"] = programs, ["contract"] = 1L };
            var ledger = new Ledger(Root, Plan) { Doc = new PyDict { ["planId"] = Plan["planId"], ["entries"] = new PyDict() } };
            var ex = new Executor(Root, Plan, ledger, false) { RunJob = job => { Write(); return new ChildResult(job.Id, 3, 0.0, null, 1); } };
            var receipt = ex.RunChild(Check, Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" }, new List<string> { Primary });
            if (receipt is null || !PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted")))
                throw new InvalidOperationException(receipt is null ? "no initial receipt" : PyJson.Dumps(receipt));
            return (ex, ledger, receipt);
        }
        internal PyDict Validate(int exit = 3) => new Validator(Root, Plan).Validate(Check, Arm, null, Adapter, exit, "",
            new[] { Primary }, new Dictionary<string, string?>(), null);
        internal PyDict Receipt(bool all = true) => new()
        {
            ["checkId"] = OcclusionRun.Id, ["adapter"] = Adapter,
            ["outputs"] = new[] { Primary }.Concat(all ? OcclusionRun.ArtifactOutputs(Primary, Report).Select(Ev.Str) : Array.Empty<string>())
                .Select(p => (object?)new PyDict { ["path"] = PyPath.RelTo(Root, p), ["sha256"] = ConfigurationIdentity.Sha256File(p) }).ToList(),
        };
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    internal static void Run(Action<string, Func<string?>> Case)
    {
        Case("occlusion: registry is held opt-in and schedules one selected-order check", () =>
        {
            var registry = Registry.Load(Checkout.Registry); var check = Registry.CheckById(registry, OcclusionRun.Id)!;
            var errors = Registry.Validate(registry);
            if (errors.Count != 0) return string.Join("; ", errors);
            var arms = new List<PyDict> { new() { ["armId"] = "baseline", ["kind"] = "baseline" } };
            string State(bool opted)
            {
                var (checks, _, _, _, _) = Plan.FreezeChecks([check], Registry.Applicability(registry, null), arms, "baseline",
                    opted ? new HashSet<string> { OcclusionRun.Id } : new HashSet<string>(), new PyDict(), null, Checkout.Harness, ["unsupported", "manual"]);
                return Ev.Str(checks[0].Get("status"));
            }
            return check.Get("optIn") is true && PyValue.Truthy(check.Get("heldWhy")) && State(false) == EvalStore.NotOptedIn
                && State(true) == "planned" && Ev.Eq(Ev.OrEmpty(check.Get("inputs")).Get("arms"), "baseline") ? null : "wrong held planning contract";
        });
        Case("occlusion: valid exit3 retains evidence and stays inconclusive", () =>
        {
            using var f = new Fixture(); var v = f.Validate();
            return PyValue.Truthy(v.Get("accepted")) && Ev.Eq(v.Get("detector"), "inconclusive")
                && Ev.Items(v.Get("artifactOutputs")).Count() == 1 && Ev.Items(v.Get("coverage")).Count() == 2 ? null : PyJson.Dumps(v);
        });
        Case("occlusion: two cameras on the same plane and object count once but both views are assessed", () =>
        {
            using var f = new Fixture();
            string file = Path.Combine(Path.GetDirectoryName(f.Primary)!, "views.json");
            File.WriteAllText(file, "camera evidence");
            var view = new OcclusionWitness("view-1", "000123:Base.esm", "000456:Selected.esp", "00003C:Base.esm",
                "000011:Base.esm", [0, 0, 120], [0, 500, 120], 80, "Base", "Selected", 12, 123, "occlusion-visible-band/1", "views.json");
            f.Report = f.Report with
            {
                Coverage = f.Report.Coverage with { CandidateViews = 3, MeasuredViews = 2 },
                Witnesses = [view, view with { ViewId = "view-2", Eye = [10, 0, 120] }],
                Artifacts = [.. f.Report.Artifacts, OcclusionCheckReport.Capture(f.Primary, file, "report")],
            };
            f.Write();
            var v = f.Validate();
            var views = PyValue.Dict(Ev.Items(v.Get("coverage")).Last());
            return PyValue.Truthy(v.Get("accepted")) && Ev.Eq(v.Get("detector"), "inconclusive")
                && Ev.Eq(v.Get("findings"), 1L) && Ev.Eq(views.Get("Judged"), 2L) ? null : PyJson.Dumps(v);
        });
        Case("occlusion: an unassessed pair is not counted as judged", () =>
        {
            // 3 completed pairs, 1 of them unassessed (for example, unknown water at its only admissible eye):
            // judged = 3 - 1 = 2, with 1 unassessed and 7 not attempted of 10.
            using var f = new Fixture(); f.Report = f.Report with { Coverage = new(true, 10, 3, 1, 7, false, 1, 1, 0, 0, 0) }; f.Write();
            var v = f.Validate(); var pairs = PyValue.Dict(Ev.Items(v.Get("coverage")).First());
            var unknown = Ev.OrEmpty(pairs.Get("Unjudgeable"));
            return PyValue.Truthy(v.Get("accepted")) && Ev.Eq(pairs.Get("Judged"), 2L) && Ev.Eq(unknown.Get("unassessed pairs"), 1L)
                && Ev.Eq(unknown.Get("not attempted pairs"), 7L) ? null : PyJson.Dumps(pairs);
        });
        Case("occlusion: finishing the available pairs retains unread input counts", () =>
        {
            using var f = new Fixture();
            f.Report = f.Report with { SearchFinished = true, Stop = OcclusionCheckReport.FinishedWithUnknownInventory,
                Coverage = new(true, 3, 3, 0, 0, true, 1, 0, 1, 2, 1) };
            f.Write();
            var v = f.Validate(0);
            var pairs = PyValue.Dict(Ev.Items(v.Get("coverage")).First());
            var gaps = Ev.OrEmpty(pairs.Get("Unjudgeable"));
            return PyValue.Truthy(v.Get("accepted")) && Ev.Eq(pairs.Get("Judged"), 3L)
                && Ev.Eq(gaps.Get("unread records"), 2L) && Ev.Eq(gaps.Get("missing dependencies"), 1L)
                ? null : PyJson.Dumps(pairs);
        });
        Case("occlusion: zero exit cannot conceal a partial search", () =>
        { using var f = new Fixture(); return PyValue.Truthy(f.Validate(0).Get("accepted")) ? "accepted partial as zero exit" : null; });
        Case("occlusion: finite completion still has no clean-world credit", () =>
        {
            using var f = new Fixture(); f.Report = f.Report with { SearchFinished = true, Stop = "finite search completed",
                Coverage = new(true, 2, 2, 1, 0, true, 0, 0, 0, 0, 0) }; f.Write(); var v = f.Validate(0);
            return PyValue.Truthy(v.Get("accepted")) && Ev.Eq(v.Get("detector"), "inconclusive") ? null : PyJson.Dumps(v);
        });
        Case("occlusion: another selection or configuration is rejected", () =>
        {
            using var f = new Fixture(); f.Report = f.Report with { Targets = new[] { "Different.esp" } }; f.Write();
            if (PyValue.Truthy(f.Validate().Get("accepted"))) return "accepted wrong targets";
            f.Report = f.Report with { Targets = new[] { "Selected.esp" }, Configuration = f.Report.Configuration with { Fingerprint = new string('a', 64) } }; f.Write();
            return PyValue.Truthy(f.Validate().Get("accepted")) ? "accepted forged fingerprint" : null;
        });
        Case("occlusion: artifact mutation is rejected before receipting", () =>
        {
            using var f = new Fixture(); File.WriteAllText(OcclusionCheckReport.ResolveArtifact(f.Primary, f.Report.Checkpoint!), "changed");
            return PyValue.Truthy(f.Validate().Get("accepted")) ? "accepted changed checkpoint" : null;
        });
        Case("occlusion: valid artifact closure requires every referenced output hash", () =>
        {
            using var f = new Fixture(); var full = f.Receipt();
            if (OcclusionRun.ReceiptClosure(f.Root, full) is { } why) return why;
            if (OcclusionRun.ReceiptClosure(f.Root, f.Receipt(false)) is null) return "accepted omitted checkpoint";
            var rows = Ev.Items(full.Get("outputs")).Select(PyValue.Dict).ToArray(); rows[1]["sha256"] = new string('b', 64);
            return OcclusionRun.ReceiptClosure(f.Root, full) is null ? "accepted mismatched checkpoint receipt" : null;
        });
        Case("occlusion: receipt closure survives bundle relocation", () =>
        {
            using var f = new Fixture(); string evidence = Path.Combine(f.Root, "moved", "evidence");
            var receipt = f.Receipt();
            foreach (var row in Ev.Items(receipt.Get("outputs")).Select(PyValue.Dict))
            {
                string relative = Ev.Str(row.Get("path")), to = Path.Combine(evidence, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Path.Combine(f.Root, relative), to);
            }
            return OcclusionRun.ReceiptClosure(evidence, receipt);
        });
        Case("occlusion: unrelated probes retain nonzero-exit rejection", () =>
        {
            using var f = new Fixture(); f.Check["checkId"] = "environment.other";
            return PyValue.Truthy(f.Validate().Get("accepted")) ? "exit3 escaped to an unrelated check" : null;
        });
        Case("occlusion: executor writes every portable artifact into its real receipt", () =>
        {
            using var f = new Fixture(write: false);
            var (_, ledger, receipt) = f.Start();
            if (Ev.Items(receipt.Get("outputs")).Count() != 2 || OcclusionRun.ReceiptClosure(f.Root, receipt) is not null
                || !Ev.Eq(Ev.OrEmpty(receipt.Get("result")).Get("detector"), "inconclusive")) return "executor lost artifact or held status";
            string key = Ledger.Key(OcclusionRun.Id, "baseline", null); var receipts = new PyDict { [key] = receipt };
            if (!PyValue.Truthy(EvidenceIntegrity.Check(f.Root, f.Plan, ledger, receipts).integrity.Get("ok"))) return "complete real receipt failed integrity";
            var savedOutputs = receipt["outputs"];
            try
            {
                receipt["outputs"] = Ev.Items(savedOutputs).Take(1).ToList();
                if (PyValue.Truthy(EvidenceIntegrity.Check(f.Root, f.Plan, ledger, receipts).integrity.Get("ok"))) return "integrity omitted an artifact silently";
                if (Revalidate.ChangedInput(f.Root, receipt) is null) return "reuse ignored the missing artifact receipt";
            }
            finally { receipt["outputs"] = savedOutputs; }
            return BundleControl(f, ledger, receipt);
        });
        ContinuationCases(Case);
        BesideCases(Case);
        StoppedCases(Case);
        BundleCases(Case);
        NowhereCases(Case);
        RealCases(Case);
    }

    /// <summary>What the scan records of a search that ended accepted and not finished (O6-4): whether it was accepted;
    /// whether the ledger entry and the receipt hold what a continuation starts from; and whether the receipt says the
    /// search had nowhere to look.</summary>
    sealed record Left(bool Accepted, bool EntryContinues, bool ReceiptContinues, bool ReceiptSaysNowhere);

    static void NowhereCases(Action<string, Func<string?>> Case)
    {
        // The executor's own RunChild, Validator and Finish on the fixture's run; the stand-in child writes the result
        // occlprobe writes (exit 3: accepted, not finished). No probe runs.
        Left Record(Func<OcclusionCheckReport, OcclusionCheckReport> result)
        {
            using var f = new Fixture(false);
            f.Report = result(f.Report);
            var (_, ledger, receipt) = f.Start();
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            var own = PyJson.LoadEvalFile(Path.Combine(f.Root, "receipts", Ledger.Key(OcclusionRun.Id, "baseline", null) + ".json")) as PyDict ?? new PyDict();
            return new(PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted")), entry.Get(OcclusionRun.ContinuationKey) is PyDict,
                own.Get(OcclusionRun.ContinuationKey) is PyDict, own.Get("occlusionNowhere") is true);
        }
        string? Differs(Left got, Left want) => got == want ? null : $"got {got}, expected {want}";
        // occlprobe's result when the ticked mods place nothing outdoors: no pair listed, nothing saved, its own stop text
        OcclusionCheckReport NoPairs(OcclusionCheckReport r, string stop) => r with { Stop = stop, Phase = "automatic scope", Checkpoint = null,
            Coverage = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0) };
        Case("occlusion: a search with nowhere to look is ended, so the scan keeps nothing to continue from and its receipt says it had nowhere to look", () =>
            Differs(Record(r => NoPairs(r, "no exterior footprint")), new Left(true, false, false, true)));
        Case("occlusion, control: a search that stopped before it knew where to look can be continued", () =>
            Differs(Record(r => NoPairs(r, "time allowance reached")), new Left(true, true, true, false)));
        Case("occlusion, control: a search that stopped before it had searched everywhere can be continued", () =>
            Differs(Record(r => r), new Left(true, true, true, false)));
    }

    /// <summary>What the real bundle of the fixture's run is (O6-3): the exit codes of `finalize`, `bundle` and
    /// `verify-bundle` (-1: not reached); the file the bundle's own ledger names as the receipt of a stopped continuation
    /// ("(none)" when it records no such stop); and whether the bundle holds that file, its manifest requires it, and its
    /// manifest lists it at the hash the file has.</summary>
    sealed record Bundled(int Finalize, int Bundle, int Verify, string LedgerNames, bool Held, bool Required, bool Listed);

    static readonly string StopReceipt = $"occlusion-stopped/{Ledger.Key(OcclusionRun.Id, "baseline", null)}.json";

    /// <summary>Runs the fixture's check once (accepted, not finished) and, for <paramref name="stopped"/>, continues it
    /// through the executor's own RunChild with a stand-in child that ends with exit 4 (occlprobe's code for a continuation
    /// that stopped with its earlier results kept); then makes the run's bundle for real, with the commands' own code in
    /// this process: `finalize --run`, `bundle --run … --out … --no-names`, `verify-bundle`. No probe runs. The plan is
    /// the fixture's, with the fields `finalize` and `bundle` read and the executor does not, written as `plan` leaves it
    /// (plan.json and its hash). <paramref name="said"/>: what the commands printed.</summary>
    static Bundled RealBundle(Fixture f, bool stopped, out string dir, out string said)
    {
        f.Check["required"] = true; f.Check["applicability"] = "yes"; f.Check["family"] = "environment";
        f.Check["arms"] = new List<object?> { f.Arm };
        f.Arm["loadedInGameNote"] = "Synthetic fixture input"; f.Arm["payload"] = new PyDict();
        f.Plan["schemaVersion"] = (long)EvalStore.SchemaVersion;
        f.Plan["explicitDecisions"] = new PyDict { ["select"] = null, ["exclude"] = null };
        f.Plan["states"] = new PyDict { ["selected"] = new List<object?>(), ["notExplored"] = new List<object?>() };
        PyValue.Dict(f.Plan["budgets"])["candidatesHeldBack"] = new List<object?>();
        f.Plan["search"] = new PyDict { ["absent"] = "synthetic fixture" };
        dir = Path.Combine(f.Root, "portable");
        string key = Ledger.Key(OcclusionRun.Id, "baseline", null);
        string? was = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");
        var (o, e) = (Console.Out, Console.Error);
        var printed = new StringWriter();
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Path.Combine(f.Root, "runlog"));
        Console.SetOut(printed); Console.SetError(printed);
        try
        {
            var (_, ledger, _) = f.Start();
            PyJson.WriteEvalFile(Path.Combine(f.Root, "plan.json"), f.Plan);
            File.WriteAllText(Path.Combine(f.Root, "plan.sha256"), Hashing.Sha256File(Path.Combine(f.Root, "plan.json")));
            if (stopped)
            {
                Revalidate.Run(f.Root, f.Plan, ledger);
                var ex = new Executor(f.Root, f.Plan, ledger, true);
                ex.RunJob = job =>
                {
                    Directory.CreateDirectory(ex.Logs);
                    File.WriteAllText(Path.Combine(ex.Logs, job.Id + ".txt"), "occlprobe: stand-in for a stop that kept the earlier results" + Environment.NewLine);
                    return new ChildResult(job.Id, 4, 0.0, null, 1);
                };
                ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" },
                    new List<string> { Path.Combine(Path.GetDirectoryName(f.Primary)!, "stopped-segment.json") });
            }
            int finalize = EvalCommands.Run(["finalize", "--run", f.Root]);
            int bundle = finalize == 0 ? EvalCommands.Run(["bundle", "--run", f.Root, "--out", dir, "--no-names"]) : -1;
            int verify = bundle == 0 ? VerifyBundle.Run(dir, quiet: true) : -1;
            var entry = Ev.OrEmpty(Ev.OrEmpty(Ev.OrEmpty(PyJson.LoadEvalFile(Path.Combine(dir, "ledger.json"))).Get("entries")).Get(key));
            string names = (entry.Get(OcclusionRun.StoppedKey) as PyDict)?.Get("receipt") as string ?? "(none)";
            var manifest = Ev.OrEmpty(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json")));
            string held = Path.Combine(dir, StopReceipt);
            bool isHeld = File.Exists(held);
            return new(finalize, bundle, verify, names, isHeld, Ev.Items(manifest.Get("required")).Any(r => Ev.Eq(r, StopReceipt)),
                isHeld && Ev.Items(manifest.Get("evidence")).Any(row => Ev.Eq(Ev.G(row, "path"), StopReceipt) && Ev.Eq(Ev.G(row, "sha256"), Hashing.Sha256File(held))));
        }
        finally
        {
            Console.SetOut(o); Console.SetError(e);
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", was);
            said = printed.ToString();
        }
    }

    /// <summary>Takes <paramref name="rel"/> out of the bundle's manifest (its required paths and its evidence rows), and
    /// for <paramref name="listed"/> puts it back at the hash the file has now: every other claim of the manifest stays true.</summary>
    static void Relist(string dir, string rel, bool listed)
    {
        string path = Path.Combine(dir, "manifest.json");
        var manifest = PyValue.Dict(PyJson.LoadEvalFile(path));
        var required = Ev.Items(manifest.Get("required")).Where(r => !Ev.Eq(r, rel)).ToList();
        var evidence = Ev.Items(manifest.Get("evidence")).Where(row => !Ev.Eq(Ev.G(row, "path"), rel)).ToList();
        if (listed)
        {
            required.Add(rel);
            evidence.Add(new PyDict { ["path"] = rel, ["sha256"] = Hashing.Sha256File(Path.Combine(dir, rel)) });
        }
        manifest["required"] = required; manifest["evidence"] = evidence;
        PyJson.WriteEvalFile(path, manifest);
    }

    /// <summary>verify-bundle on <paramref name="dir"/>: its exit code and every defect it names, as "kind path".</summary>
    static (int Exit, string Defects) Verified(string dir)
    {
        int exit = VerifyBundle.Run(dir, quiet: true);
        var verify = Ev.OrEmpty(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json")));
        return (exit, string.Join("; ", Ev.Items(Ev.OrEmpty(verify.Get("bundle")).Get("defects")).Select(d => $"{Ev.Str(Ev.G(d, "kind"))} {Ev.Str(Ev.G(d, "path"))}")));
    }

    static void BundleCases(Action<string, Func<string?>> Case)
    {
        // O6-3. After a continuation stopped with its earlier results kept, the run's ledger names the stopped attempt's
        // own receipt (occlusion-stopped/KEY.json). The bundle carries that ledger, so it carries the receipt, requires
        // it and lists it; and verify-bundle refuses a bundle whose ledger names a stop receipt it does not hold, does
        // not list, or holds as some other file.
        Case("occlusion bundle: the real bundle of a continuation that stopped with its earlier results kept holds the stop's receipt its ledger names, and verifies", () =>
        {
            using var f = new Fixture(false);
            var got = RealBundle(f, stopped: true, out _, out string said);
            var want = new Bundled(0, 0, 0, StopReceipt, Held: true, Required: true, Listed: true);
            return got == want ? null : $"got {got}, expected {want}; the commands said: {said}";
        });
        Case("occlusion bundle, control: the real bundle of a first search names no stop, holds no stop receipt, and verifies", () =>
        {
            using var f = new Fixture(false);
            var got = RealBundle(f, stopped: false, out _, out string said);
            var want = new Bundled(0, 0, 0, "(none)", Held: false, Required: false, Listed: false);
            return got == want ? null : $"got {got}, expected {want}; the commands said: {said}";
        });
        // The three refusals start from the same real bundle. Each changes only the stop's receipt and the manifest's own
        // rows for it, so every other claim the manifest makes is still true and only the ledger's reference is left open.
        string? Refused(Action<Fixture, string, string> change, string defect)
        {
            using var f = new Fixture(false);
            var made = RealBundle(f, stopped: true, out string dir, out string said);
            if ((made.Finalize, made.Bundle, made.LedgerNames) != (0, 0, StopReceipt)) return $"no bundle to check: {made}; the commands said: {said}";
            string held = Path.Combine(dir, StopReceipt);
            Directory.CreateDirectory(Path.GetDirectoryName(held)!);
            change(f, dir, held);
            var got = Verified(dir); var want = (3, $"{defect} {StopReceipt}");
            return got == want ? null : $"got {got}, expected {want}";
        }
        Case("occlusion bundle: verify-bundle refuses a bundle whose ledger names a stop receipt that it does not hold", () =>
            Refused((_, dir, held) => { File.Delete(held); Relist(dir, StopReceipt, listed: false); }, "stop-receipt-missing"));
        Case("occlusion bundle: verify-bundle refuses a stop receipt that is in the bundle and not in its manifest", () =>
            Refused((f, dir, held) => { File.Copy(Path.Combine(f.Root, StopReceipt), held, overwrite: true); Relist(dir, StopReceipt, listed: false); }, "manifest-omits-required"));
        Case("occlusion bundle: verify-bundle refuses another receipt put where the stop's receipt belongs", () =>
            Refused((_, dir, held) =>
            {
                // the check's own accepted receipt under the stop receipt's name, listed at its true hash
                File.Copy(Path.Combine(dir, "receipts", Ledger.Key(OcclusionRun.Id, "baseline", null) + ".json"), held, overwrite: true);
                Relist(dir, StopReceipt, listed: true);
            }, "stop-receipt-mismatch"));
    }

    static void StoppedCases(Action<string, Func<string?>> Case)
    {
        // O4-3. The executor's own RunChild on the fixture's run; the stand-in child only writes its log and ends with
        // exit 4, occlprobe's code for a continuation that stopped before it had its earlier results back.
        Case("occlusion continuation: a continuation stopped with its earlier results kept leaves them the check's result", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            string key = Ledger.Key(OcclusionRun.Id, "baseline", null);
            Revalidate.Run(f.Root, f.Plan, ledger);
            var ex = new Executor(f.Root, f.Plan, ledger, true);
            ex.RunJob = job =>
            {
                Directory.CreateDirectory(ex.Logs);
                File.WriteAllText(Path.Combine(ex.Logs, job.Id + ".txt"), "occlprobe: stand-in for a stop that kept the earlier results" + Environment.NewLine);
                return new ChildResult(job.Id, 4, 0.0, null, 1);
            };
            ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" },
                new List<string> { Path.Combine(Path.GetDirectoryName(f.Primary)!, "stopped-segment.json") });
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            var own = PyJson.LoadEvalFile(Path.Combine(f.Root, "receipts", key + ".json")) as PyDict ?? new PyDict();
            bool resultKept = Ev.Eq(own.Get("receiptId"), first.Get("receiptId")) && PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted"))
                && Ev.Eq(entry.Get("receiptId"), first.Get("receiptId"));
            string status = Ev.Str(entry.Get("status"));
            bool pending = first.Get(OcclusionRun.ContinuationKey) is PyDict && Ev.Eq(entry.Get(OcclusionRun.ContinuationKey), first.Get(OcclusionRun.ContinuationKey));
            bool stopRecorded = entry.Get("occlusionStopped") is PyDict stop && Ev.Eq(stop.Get("exitCode"), 4L)
                && stop.Get("log") is string log && File.Exists(PyPath.Join(f.Root, log))
                && stop.Get("receipt") is string beside && beside.StartsWith("occlusion-stopped/", StringComparison.Ordinal) && File.Exists(PyPath.Join(f.Root, beside));
            if (!(resultKept && status == "reused" && pending && stopRecorded))
                return $"the earlier result is still the check's own {resultKept}, the check is {status}, its continuation is kept {pending}, the stop is recorded {stopRecorded}";
            // (the bundle of the run as it stands is made for real, and verified, in the bundle cases below: O6-3)
            // the journal alone gives the same entry back
            ledger.Rebuild();
            var rebuilt = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            if (!Ev.Eq(rebuilt.Get("status"), "reused") || rebuilt.Get("occlusionStopped") is not PyDict) return "rebuilding the ledger from its journal lost the stop";
            // and the next Continue plans one more search from the same earlier results
            Revalidate.Run(f.Root, f.Plan, ledger);
            return Ev.Eq(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status"), "planned") ? null : "the next Continue did not plan a further search";
        });
        // O6-2. A continued check stopped from outside (the modder's Stop, the scan's time limit), before it started or
        // while it ran: its earlier results stay the check's own, the stopped attempt is recorded beside them, and Continue
        // goes on from them again. Only results whose files are what they were are kept.
        Outside Kept(string cause, string attempt, int runs) => new("reused", true, cause, attempt, runs, "planned");
        string? Differs(Outside got, Outside want) => got == want ? null : $"got {got}, expected {want}";
        ChildResult StopNow(ChildJob job, string store, int exit) { StopMarks.Write(store, OcclusionRun.Id); return new ChildResult(job.Id, exit, 0.0, null, 1); }
        // Codex's reproduction: the mark arrives after the check before the launch, and the continuation itself ends with exit 4
        Case("occlusion continuation: a Stop seen while a continued check ran keeps its earlier results (the check had ended itself, exit 4)", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 4), out _), Kept("stopped-by-you", "rejected(stopped-by-you)", 1));
        });
        Case("occlusion continuation: a Stop seen while a continued check ran keeps its earlier results (its program was ended from outside)", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 1), out _), Kept("stopped-by-you", "rejected(stopped-by-you)", 1));
        });
        Case("occlusion continuation: a Stop that lands before a continued check starts keeps its earlier results, and nothing is started", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, 0, 0.0, null, 1), out _, markBeforeLaunch: true),
                Kept("stopped-by-you", "rejected(stopped-by-you)", 0));
        });
        Case("occlusion continuation: the scan's time limit reached while a continued check ran keeps its earlier results", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, null, 1.0, null, 1, "deadline", true), out _),
                Kept("budget-exhausted", "stopped(deadline)", 1));
        });
        Case("occlusion continuation: the scan's time limit reached before a continued check started keeps its earlier results", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, null, 0.0, null, 0, "before-launch"), out _),
                Kept("budget-exhausted", "skipped-budget", 1));
        });
        // Control: no accepted earlier result to keep (a continuation's program failed first, and that failure is the
        // check's own record), so a Stop still ends as stopped by you, with no result.
        Case("occlusion continuation, control: a Stop with no accepted earlier result to keep still ends stopped by you", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            var failing = new Executor(f.Root, f.Plan, ledger, true) { RunJob = job => new ChildResult(job.Id, 1, 0.0, null, 1) };
            failing.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" },
                new List<string> { Path.Combine(Path.GetDirectoryName(f.Primary)!, "failed-segment.json") });
            return Differs(StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 1), out _, revalidate: false),
                new Outside("rejected(stopped-by-you)", false, "(none)", "(none)", 1, "(not asked)"));
        });
        // Damage: the earlier result's file is changed while the continuation runs (one byte appended). Nothing is kept,
        // Continue is not offered, and the record says the damage, in the words of the check that reads those files.
        const string Damaged = "The previous occlusion result changed or is missing; restore it or start a new scan.";
        Case("occlusion continuation: a Stop over earlier results damaged meanwhile keeps nothing and says the damage", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            var got = StoppedOutside(f, ledger, first, (job, store) => { File.AppendAllText(f.Primary, " "); return StopNow(job, store, 1); }, out string note);
            return got == new Outside("blocked(occlusion-continuation)", false, "(none)", "(none)", 1, "(not asked)") && note.StartsWith(Damaged, StringComparison.Ordinal)
                ? null : $"got {got}, recorded: {note}";
        });
        Case("occlusion continuation: a continued check that stopped itself over earlier results damaged meanwhile keeps nothing and says the damage", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            var got = StoppedOutside(f, ledger, first, (job, _) => { File.AppendAllText(f.Primary, " "); return new ChildResult(job.Id, 4, 0.0, null, 1); }, out string note);
            return got == new Outside("blocked(occlusion-continuation)", false, "(none)", "(none)", 1, "(not asked)") && note.StartsWith(Damaged, StringComparison.Ordinal)
                ? null : $"got {got}, recorded: {note}";
        });
        // O6b (RO6-1). Earlier results are kept only when they are today's: the resume's own re-check (Revalidate) would
        // reuse their receipt. A plugin they were made from changes after the first search (bytes appended), the resume's
        // re-check invalidates the entry, and the check is continued all the same (the entry still holds what a
        // continuation starts from). However that continuation then ends without a result, nothing is kept, the earlier
        // receipt is not the check's own any more, and the record says the inputs changed.
        var nothingKept = new Outside("rejected(occlusion-inputs-changed)", false, "(none)", "(none)", 1, "(not asked)");
        const string ChangedSince = "the check's earlier results were made from files that have changed since "
            + "(plugin Selected.esp changed on disk at <run>\\Selected.esp), so it cannot go on from them; a new search is needed. ";
        string? Invalidated(Fixture f, Ledger ledger)
        {
            File.AppendAllText(Path.Combine(f.Root, "Selected.esp"), " changed after the first search");
            Revalidate.Run(f.Root, f.Plan, ledger);
            string status = Ev.Str(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status")).Replace(f.Root, "<run>");
            return status == "invalidated(plugin Selected.esp changed on disk at <run>\\Selected.esp)" ? null : $"the resume's own re-check left the entry {status}";
        }
        string? Records(Fixture f, Outside got, Outside want, string note, string wantNote) =>
            got == want && note.Replace(f.Root, "<run>") == wantNote ? null : $"got {got}, recorded: {note.Replace(f.Root, "<run>")}; expected {want}, recorded: {wantNote}";
        Case("occlusion continuation: a Stop while a check ran on over earlier results whose plugin has changed keeps nothing and says the inputs changed", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            if (Invalidated(f, ledger) is { } unmet) return unmet;
            var got = StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 1), out string note, revalidate: false);
            return Records(f, got, nothingKept, note, ChangedSince
                + "The stop itself: check environment.occlusion [baseline] was stopped by you in SkyWright while it ran (exit 1); nothing it wrote is used");
        });
        Case("occlusion continuation: a Stop before a check goes on over earlier results whose plugin has changed keeps nothing and says the inputs changed", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            if (Invalidated(f, ledger) is { } unmet) return unmet;
            var got = StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, 0, 0.0, null, 1), out string note, markBeforeLaunch: true, revalidate: false);
            return Records(f, got, nothingKept with { Runs = 0 }, note, ChangedSince
                + "The stop itself: check environment.occlusion [baseline] was not started: you stopped this check in SkyWright");
        });
        Case("occlusion continuation: a continued check that stopped itself over earlier results whose plugin has changed keeps nothing and says the inputs changed", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            if (Invalidated(f, ledger) is { } unmet) return unmet;
            var got = StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, 4, 0.0, null, 1), out string note, revalidate: false);
            return Records(f, got, nothingKept, note, ChangedSince + "The check had stopped itself before it had them back.");
        });
        // The receipt of the earlier results cannot be re-checked (it states no hash for its plugin): the resume's own
        // re-check refuses to reuse it, so a stop keeps nothing. Nothing proves a change, so the stop is recorded as a stop.
        Case("occlusion continuation: a Stop over earlier results whose inputs cannot be re-checked keeps nothing and ends stopped by you", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            string path = Path.Combine(f.Root, "receipts", Ledger.Key(OcclusionRun.Id, "baseline", null) + ".json");
            var receipt = PyValue.Dict(PyJson.LoadEvalFile(path));
            var plugins = Ev.Items(Ev.OrEmpty(Ev.OrEmpty(receipt.Get("consumed")).Get("configuration")).Get("plugins")).Select(PyValue.Dict).ToList();
            if (plugins.Count != 1) return $"the fixture's receipt states {plugins.Count} plugins, not the 1 this case blanks";
            plugins[0]["sha256"] = null;
            File.WriteAllText(path, PyJson.Dumps(receipt));
            Revalidate.Run(f.Root, f.Plan, ledger);
            string status = Ev.Str(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status"));
            if (status != "refused-reuse(consumed plugin Selected.esp has no 64-hex sha256)") return $"the resume's own re-check left the entry {status}";
            return Differs(StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 1), out _, revalidate: false),
                new Outside("rejected(stopped-by-you)", false, "(none)", "(none)", 1, "(not asked)"));
        });
        // The continued check itself refused its earlier results (occlprobe's exit code for other inputs: for example a
        // mesh changed, which the resume's own re-check does not read), and a stop is seen on that same run. Its own
        // answer is the record; nothing of the earlier results is kept.
        const string Refused = "the load order, the mods or SkyWright itself changed since the check's earlier results, so it cannot go on from them; a new search is needed";
        Case("occlusion continuation: a Stop seen on a continued check that had refused its earlier results keeps nothing and records the refusal", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            var got = StoppedOutside(f, ledger, first, (job, store) => StopNow(job, store, 6), out _);
            var own = PyJson.LoadEvalFile(Path.Combine(f.Root, "receipts", Ledger.Key(OcclusionRun.Id, "baseline", null) + ".json")) as PyDict ?? new PyDict();
            string detail = Ev.Items(Ev.OrEmpty(own.Get("validation")).Get("rejections")).Select(PyValue.Dict).Select(r => r.Get("detail") as string).FirstOrDefault() ?? "(none)";
            bool markUsed = !StopMarks.Has(OcclusionRun.Id, Path.Combine(f.Root, "runlog"));
            return got == nothingKept && detail == Refused && markUsed ? null : $"got {got}, recorded: {detail}, the Stop mark was used up {markUsed}; expected {nothingKept}, recorded: {Refused}";
        });
        Case("occlusion continuation: the scan's time limit on a continued check that had refused its earlier results keeps nothing", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            return Differs(StoppedOutside(f, ledger, first, (job, _) => new ChildResult(job.Id, null, 1.0, null, 1, "deadline", true, 6), out _),
                new Outside("stopped(deadline)", false, "(none)", "(none)", 1, "(not asked)"));
        });
    }

    /// <summary>What a continued check left when it stopped (O6-2): the entry's status; whether the earlier accepted
    /// receipt is still the check's own on disk and in the ledger, with its continuation marker; the cause recorded for the
    /// stop and the status in the stopped attempt's own receipt (kept beside); how many times a child was started; and
    /// the status the next Continue gives the entry (asked only when the result was kept).</summary>
    sealed record Outside(string Status, bool ResultKept, string StopCause, string Attempt, int Runs, string Next);

    /// <summary>Continues the fixture's check through the executor's own RunChild on a resume, as Continue does, and reads
    /// what its stop left. No probe runs: <paramref name="child"/> stands in for the runner's result of the child (the
    /// executor's test seam) and is given the folder the app's Stop mark goes in; the mark itself is the app's own
    /// (StopMarks), read by the executor as in a scan. <paramref name="note"/>: the note of the check's own receipt.</summary>
    static Outside StoppedOutside(Fixture f, Ledger ledger, PyDict first, Func<ChildJob, string, ChildResult> child, out string note,
        bool markBeforeLaunch = false, bool revalidate = true)
    {
        string store = Path.Combine(f.Root, "runlog"), key = Ledger.Key(OcclusionRun.Id, "baseline", null);
        string? was = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", store);
        try
        {
            if (revalidate) Revalidate.Run(f.Root, f.Plan, ledger);
            var ex = new Executor(f.Root, f.Plan, ledger, true);
            int runs = 0;
            ex.RunJob = job =>
            {
                runs++;
                Directory.CreateDirectory(ex.Logs);
                File.WriteAllText(Path.Combine(ex.Logs, job.Id + ".txt"), "stand-in for a continuation stopped from outside" + Environment.NewLine);
                return child(job, store);
            };
            if (markBeforeLaunch) StopMarks.Write(store, OcclusionRun.Id);
            ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" },
                new List<string> { Path.Combine(Path.GetDirectoryName(f.Primary)!, "outside-segment.json") });
            PyDict Entry() => ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            var entry = Entry();
            var own = PyJson.LoadEvalFile(Path.Combine(f.Root, "receipts", key + ".json")) as PyDict ?? new PyDict();
            bool resultKept = Ev.Eq(own.Get("receiptId"), first.Get("receiptId")) && PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted"))
                && Ev.Eq(entry.Get("receiptId"), first.Get("receiptId")) && first.Get(OcclusionRun.ContinuationKey) is PyDict
                && Ev.Eq(entry.Get(OcclusionRun.ContinuationKey), first.Get(OcclusionRun.ContinuationKey));
            var stop = entry.Get(OcclusionRun.StoppedKey) as PyDict;
            string cause = stop?.Get("cause") as string ?? "(none)";
            string attempt = stop?.Get("receipt") is string beside && PyJson.LoadEvalFile(PyPath.Join(f.Root, beside)) is PyDict stopped
                ? Ev.OrEmpty(stopped.Get("result")).Get("execution") as string ?? "(no status)" : "(none)";
            string status = entry.Get("status") as string ?? "(none)";
            note = Ev.OrEmpty(own.Get("result")).Get("note") as string ?? "";
            // the journal alone gives the same entry back
            ledger.Rebuild();
            if (!Ev.Eq(Entry().Get("status"), status) || (stop is null) != (Entry().Get(OcclusionRun.StoppedKey) is not PyDict)) status += " (not what the journal rebuilds)";
            string next = "(not asked)";
            if (resultKept) { Revalidate.Run(f.Root, f.Plan, ledger); next = Entry().Get("status") as string ?? "(none)"; }
            return new(status, resultKept, cause, attempt, runs, next);
        }
        finally { Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", was); }
    }

    /// <summary>What a continued occlusion check did when it ran beside another check (O4-2).</summary>
    sealed class Beside
    {
        internal int Runs;
        internal bool MetEarlierFiles;
        internal readonly List<string> Outs = [];
        internal PyDict? Receipt;
    }

    /// <summary>Continues the fixture's check through the executor's own RunChild while another check's child runs beside
    /// it (GroupRun, as `run --together` does). No probe runs. The stand-in child does what occlprobe does with its files:
    /// it makes OUT.rule.json and OUT.scope.json as new files, and when either is already there it fails with exit 2 and
    /// occlprobe's sentence for that; otherwise <paramref name="act"/> (the run's number, its --out) writes what the case
    /// says and gives the exit code and the line of the log.</summary>
    static Beside RunBeside(Fixture f, Ledger ledger, Func<int, string, (int Exit, string Said)> act)
    {
        var b = new Beside();
        Revalidate.Run(f.Root, f.Plan, ledger);
        var ex = new Executor(f.Root, f.Plan, ledger, true);
        List<string>? args = null, outputs = null;
        GenericRows.Build(ex, f.Check, f.Arm, (a, o, _) => { args = a; outputs = o; }, null);
        if (args is null || outputs is null) throw new InvalidOperationException("the continuation was not planned");
        ex.RunJob = job =>
        {
            if (job.Id == "other") { Thread.Sleep(600); return new ChildResult(job.Id, 0, 0.6, null, 1); }
            int run = Interlocked.Increment(ref b.Runs);
            string @out = job.Argv[job.Argv.ToList().IndexOf("--out") + 1];
            lock (b.Outs) b.Outs.Add(@out);
            Thread.Sleep(150);
            int exit; string said; bool made = true;
            try
            {
                foreach (string file in new[] { @out + ".rule.json", @out + ".scope.json" })
                    using (new FileStream(file, FileMode.CreateNew)) { }
            }
            catch (IOException error)
            {
                made = false; b.MetEarlierFiles = true;
                Console.Out.WriteLine("   stand-in: " + error.Message);
            }
            (exit, said) = made ? act(run, @out) : (2, "occlprobe: the check failed; correct the inputs and retry: a file of this check already exists.");
            Directory.CreateDirectory(ex.Logs);
            File.WriteAllText(Path.Combine(ex.Logs, job.Id + ".txt"), said + Environment.NewLine);
            return new ChildResult(job.Id, exit, 0.15, null, run);
        };
        var other = new PyDict { ["checkId"] = "other", ["adapter"] = new PyDict { ["kind"] = "probe-emit", ["exe"] = "otherprobe" } };
        var saved = GroupRun.FreeGB;
        GroupRun.FreeGB = () => 1000;
        try
        {
            GroupRun.Run(ex, [[f.Check, other]], check =>
            {
                if (ReferenceEquals(check, other)) ex.Launch(new ChildJob("other", ["stand-in", "other"]));
                else b.Receipt = ex.RunChild(f.Check, f.Arm, null, args, outputs);
            }, _ => 1);
        }
        finally { GroupRun.FreeGB = saved; }
        return b;
    }

    static string RecordedLog(Fixture f, PyDict? receipt) =>
        receipt?.Get("log") is string log && File.Exists(PyPath.Join(f.Root, log)) ? File.ReadAllText(PyPath.Join(f.Root, log)).Trim() : "(no log recorded)";

    static void BesideCases(Action<string, Func<string?>> Case)
    {
        // the two lines are occlprobe's own (OcclCheck.cs): the stand-in prints them, the executor never reads them
        const string OutOfTime = "occlprobe: The time allowed ran out before the check could pick up its earlier results again; those results are kept, so run the check again or give it more time.";
        Case("occlusion beside others: a continuation stopped with its earlier results kept is not run again on its own", () =>
        {
            using var f = new Fixture(false); var (_, ledger, first) = f.Start();
            var marker = first.Get(OcclusionRun.ContinuationKey);
            string checkpoint = OcclusionCheckReport.ResolveArtifact(f.Primary, f.Report.Checkpoint!);
            byte[] before = File.ReadAllBytes(checkpoint);
            // exit 4: occlprobe's code for such a stop (DS48 to DS54 show the probe gives it)
            var b = RunBeside(f, ledger, (_, _) => (4, OutOfTime));
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            string status = Ev.Str(entry.Get("status")), recorded = RecordedLog(f, b.Receipt);
            bool markerKept = marker is not null && Ev.Eq(entry.Get(OcclusionRun.ContinuationKey), marker);
            bool checkpointKept = before.SequenceEqual(File.ReadAllBytes(checkpoint));
            // the status is pinned: the kept earlier result is the check's own, so it ends "reused" beside others as it does
            // alone (the continuation case above); without this the case passed on any status that kept the marker
            return b.Runs == 1 && status == "reused" && recorded == OutOfTime && markerKept && checkpointKept ? null
                : $"ran {b.Runs} time(s), is {status}, marker kept {markerKept}, checkpoint kept {checkpointKept}, recorded log: {recorded}";
        });
        Case("occlusion beside others: a continuation whose program failed runs again on its own, in a place of its own", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            var done = f.Report with { SearchFinished = true, Stop = "finite search completed", Coverage = new(true, 2, 2, 1, 0, true, 0, 0, 0, 0, 0) };
            var b = RunBeside(f, ledger, (run, @out) =>
            {
                if (run == 1) return (2, "occlprobe: the check failed; correct the inputs and retry: a fixture fault while another check ran.");
                File.WriteAllText(@out, JsonSerializer.Serialize(done, OcclusionCheckReport.Json));
                return (0, "occlprobe: finite search completed");
            });
            string status = Ev.Str(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status"));
            bool firstFilesKept = b.Outs.Count > 0 && File.Exists(b.Outs[0] + ".rule.json") && File.Exists(b.Outs[0] + ".scope.json");
            string result = b.Receipt is null ? "(no receipt)" : Ev.Str(Ev.Items(b.Receipt.Get("outputs")).Select(PyValue.Dict).Select(o => o.Get("path")).FirstOrDefault());
            return b.Runs == 2 && !b.MetEarlierFiles && status == "completed" && firstFilesKept
                && b.Outs[0] != b.Outs[1] && result == PyPath.RelTo(f.Root, b.Outs[1]) ? null
                : $"ran {b.Runs} time(s), the second met the first's files {b.MetEarlierFiles}, is {status}, the first's files kept {firstFilesKept}, result {result}, recorded log: {RecordedLog(f, b.Receipt)}";
        });
        Case("occlusion beside others, control: a continuation that ends well beside another check runs once", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            var done = f.Report with { SearchFinished = true, Stop = "finite search completed", Coverage = new(true, 2, 2, 1, 0, true, 0, 0, 0, 0, 0) };
            var b = RunBeside(f, ledger, (_, @out) =>
            {
                File.WriteAllText(@out, JsonSerializer.Serialize(done, OcclusionCheckReport.Json));
                return (0, "occlprobe: finite search completed");
            });
            string status = Ev.Str(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status"));
            return b.Runs == 1 && status == "completed" ? null : $"ran {b.Runs} time(s), is {status}, recorded log: {RecordedLog(f, b.Receipt)}";
        });
        // O4b-1. Exit 6: occlprobe's code for a continuation it refuses because the earlier results belong to other inputs
        // (DS52 and DS56 show the probe gives it). The line is the probe's own; the stand-in prints it, nothing here reads it.
        Case("occlusion beside others: a continuation refused because its inputs changed is recorded so, and not run again on its own", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            var b = RunBeside(f, ledger, (_, _) => (6, "occlprobe: The load order, the mods or SkyWright itself changed since this check's earlier results, so it cannot go on from them; start a new search."));
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            string status = Ev.Str(entry.Get("status")), detail = Ev.Str(entry.Get("detail"));
            var own = PyJson.LoadEvalFile(Path.Combine(f.Root, "receipts", Ledger.Key(OcclusionRun.Id, "baseline", null) + ".json")) as PyDict ?? new PyDict();
            bool accepted = PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted"));
            return b.Runs == 1 && status == "rejected(occlusion-inputs-changed)" && !accepted
                && detail == "the load order, the mods or SkyWright itself changed since the check's earlier results, so it cannot go on from them; a new search is needed" ? null
                : $"ran {b.Runs} time(s), is {status}, the check's own record is accepted {accepted}, detail: {detail}";
        });
    }

    static void ContinuationCases(Action<string, Func<string?>> Case)
    {
        Case("occlusion continuation: ordinary run revalidation does not request another segment", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            Revalidate.Run(f.Root, f.Plan, ledger, continueOcclusion: false);
            return Ev.Eq(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get("status"), "reused")
                ? null : "ordinary run scheduled an unrequested segment";
        });
        Case("occlusion continuation: receipt marker identifies the accepted primary bytes", () =>
        {
            using var f = new Fixture(false); var (_, _, receipt) = f.Start();
            var marker = PyValue.Dict(receipt[OcclusionRun.ContinuationKey]);
            marker["sha256"] = new string('0', 64);
            return OcclusionRun.ReceiptClosure(f.Root, receipt) is not null ? null : "receipt accepted an unrelated continuation marker";
        });
        Case("occlusion continuation: explicit resume schedules one further bounded segment", () =>
        {
            using var f = new Fixture(false); var (first, ledger, receipt) = f.Start();
            if (!OcclusionRun.Pending(receipt)) return "partial receipt has no continuation marker";
            Revalidate.Run(f.Root, f.Plan, ledger);
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            if (!Ev.Eq(entry.Get("status"), "planned") || first.Children != 1) return "resume did not plan exactly one further segment";
            var ex = new Executor(f.Root, f.Plan, ledger, true);
            List<string>? args = null, outputs = null;
            GenericRows.Build(ex, f.Check, f.Arm, (a, o, _) => { args = a; outputs = o; }, null);
            if (args is null || outputs is null) return "normal argument builder refused continuation";
            string output = args[args.IndexOf("--out") + 1], checkpoint = args[args.IndexOf("--resume") + 1];
            return output != f.Primary && outputs.SequenceEqual(new[] { output }) && !File.Exists(output)
                && checkpoint == OcclusionCheckReport.ResolveArtifact(f.Primary, f.Report.Checkpoint!)
                && File.Exists(f.Primary) ? null : "continuation lost checkpoint or overwrote an earlier segment";
        });
        Case("occlusion continuation: interruption and ledger rebuild retain the last accepted marker", () =>
        {
            using var f = new Fixture(false); var (ex, ledger, receipt) = f.Start();
            var marker = receipt.Get(OcclusionRun.ContinuationKey);
            ledger.Transition(OcclusionRun.Id, "baseline", null, "running");
            ex.Account(f.Check, f.Arm, "stopped(deadline)", "budget-exhausted", "fixture interruption");
            ledger.Rebuild();
            var restored = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            return Ev.Eq(restored.Get("status"), "stopped(deadline)") && Ev.Eq(restored.Get(OcclusionRun.ContinuationKey), marker)
                ? null : "interruption or journal rebuild lost the accepted marker";
        });
        Case("occlusion continuation: a rejected later segment retains earlier recovery metadata", () =>
        {
            using var f = new Fixture(false); var (_, ledger, receipt) = f.Start();
            var ex = new Executor(f.Root, f.Plan, ledger, true) { RunJob = job => new ChildResult(job.Id, 1, 0.0, null, 1) };
            var failed = ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" },
                new List<string> { Path.Combine(Path.GetDirectoryName(f.Primary)!, "failed-segment.json") });
            ledger.Rebuild();
            return failed is not null && !PyValue.Truthy(Ev.OrEmpty(failed.Get("validation")).Get("accepted"))
                && Ev.Eq(ledger.Entry(OcclusionRun.Id, "baseline", null)!.Get(OcclusionRun.ContinuationKey), receipt.Get(OcclusionRun.ContinuationKey))
                ? null : "failed segment discarded the accepted checkpoint";
        });
        Case("occlusion continuation: changed prior evidence blocks before launch", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            File.AppendAllText(f.Primary, " ");
            var ex = new Executor(f.Root, f.Plan, ledger, true); var args = new List<string> { "--out", f.Primary };
            return OcclusionRun.Arguments(ex, f.Plan, f.Check, f.Arm, args) is { status: "blocked(occlusion-continuation)" }
                && !args.Contains("--resume") ? null : "changed report reached a continuation launch";
        });
        Case("occlusion continuation: setup expiry retries scope without inventing a checkpoint", () =>
        {
            using var f = new Fixture(false);
            f.Report = f.Report with { Checkpoint = null, Artifacts = Array.Empty<OcclusionArtifact>(),
                Coverage = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0) };
            var (_, ledger, _) = f.Start(); var ex = new Executor(f.Root, f.Plan, ledger, true);
            var args = new List<string> { "--out", f.Primary };
            return OcclusionRun.Arguments(ex, f.Plan, f.Check, f.Arm, args) is null && !args.Contains("--resume") && args[1] != f.Primary
                ? null : "retry treated unknown scope as completed work";
        });
        Case("occlusion continuation: completion clears recovery metadata and subsequent resume reuses it", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start();
            string originalHash = Hashing.Sha256File(f.Primary), finishedPath = Path.Combine(Path.GetDirectoryName(f.Primary)!, "finished.json");
            var done = f.Report with { SearchFinished = true, Stop = "finite search completed", Coverage = new(true, 2, 2, 1, 0, true, 0, 0, 0, 0, 0) };
            var ex = new Executor(f.Root, f.Plan, ledger, true) { RunJob = job =>
            { File.WriteAllText(finishedPath, JsonSerializer.Serialize(done, OcclusionCheckReport.Json)); return new ChildResult(job.Id, 0, 0.0, null, 1); } };
            var receipt = ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" }, new List<string> { finishedPath });
            if (receipt is null || !PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted"))) return "finished segment rejected";
            Revalidate.Run(f.Root, f.Plan, ledger); ledger.Rebuild();
            var entry = ledger.Entry(OcclusionRun.Id, "baseline", null)!;
            return Ev.Eq(entry.Get("status"), "reused") && entry.Get(OcclusionRun.ContinuationKey) is null && Hashing.Sha256File(f.Primary) == originalHash
                ? null : "finished search rescheduled or changed earlier evidence";
        });
        Case("occlusion continuation: output and resume overrides cannot redirect receipts", () =>
        {
            using var f = new Fixture(false); var (_, ledger, _) = f.Start(); var ex = new Executor(f.Root, f.Plan, ledger, true);
            return OcclusionRun.Arguments(ex, f.Plan, f.Check, f.Arm, new() { "--out", f.Primary, "--out", "elsewhere" }) is not null
                && OcclusionRun.Arguments(ex, f.Plan, f.Check, f.Arm, new() { "--out", f.Primary, "--resume", "elsewhere" }) is not null
                ? null : "an extra destination or checkpoint bypassed the controller";
        });
    }

    static string? BundleControl(Fixture f, Ledger ledger, PyDict receipt)
    {
        string bundle = Path.Combine(f.Root, "bundle"), key = Ledger.Key(OcclusionRun.Id, "baseline", null);
        Directory.CreateDirectory(Path.Combine(bundle, "receipts"));
        void Write(string relative, object value) => PyJson.WriteEvalFile(Path.Combine(bundle, relative), value);
        Write("plan.json", f.Plan); File.WriteAllText(Path.Combine(bundle, "plan.sha256"), Hashing.Sha256File(Path.Combine(bundle, "plan.json")));
        Write("ledger.json", ledger.Doc); Write("receipts/" + key + ".json", receipt);
        File.Copy(Path.Combine(f.Root, "journal.jsonl"), Path.Combine(bundle, "journal.jsonl"));
        File.Copy(Checkout.Registry, Path.Combine(bundle, "registry.json"));
        File.Copy(Path.Combine(f.Root, "scope.json"), Path.Combine(bundle, "scope.json"));
        File.WriteAllText(Path.Combine(bundle, "STATUS.md"), "Held partial occlusion evidence.");
        foreach (var row in Ev.Items(receipt.Get("outputs")).Select(PyValue.Dict))
        {
            string relative = Ev.Str(row.Get("path")), to = Path.Combine(bundle, VerifyBundle.ReceiptEvidenceRel(relative));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(Path.Combine(f.Root, relative), to);
        }
        void Seal()
        {
            Write("disposition.json", new PyDict { ["planId"] = f.Plan["planId"],
                ["derivedFrom"] = Disposition.DerivedFrom(bundle, Receipts.ReadReceipts(bundle)),
                ["evaluation"] = new PyDict { ["complete"] = false, ["claim"] = "held partial evidence" } });
            var files = Directory.EnumerateFiles(bundle, "*", SearchOption.AllDirectories)
                .Where(p => Path.GetFileName(p) is not ("manifest.json" or "verify.json")).ToArray();
            Write("manifest.json", new PyDict { ["bundleSchema"] = (long)EvalStore.BundleSchema, ["planId"] = f.Plan["planId"],
                ["required"] = files.Select(p => (object?)PyPath.RelTo(bundle, p)).ToList(),
                ["evidence"] = files.Select(p => (object?)new PyDict { ["path"] = PyPath.RelTo(bundle, p), ["sha256"] = Hashing.Sha256File(p) }).ToList(),
                ["plan"] = "plan.json", ["ledger"] = "ledger.json", ["journal"] = "journal.jsonl", ["disposition"] = "disposition.json",
                ["status"] = "STATUS.md", ["registry"] = "registry.json", ["scope"] = "scope.json" });
        }
        Seal();
        if (VerifyBundle.Run(bundle, quiet: true) != 0) return "complete portable bundle refused: " + File.ReadAllText(Path.Combine(bundle, "verify.json"));
        string receiptPath = Path.Combine(bundle, "receipts", key + ".json");
        var incomplete = PyValue.Dict(PyJson.LoadEvalFile(receiptPath));
        var removed = Ev.Items(incomplete.Get("outputs")).Select(PyValue.Dict).Last();
        incomplete["outputs"] = Ev.Items(incomplete.Get("outputs")).Take(1).ToList();
        Write("receipts/" + key + ".json", incomplete);
        File.Delete(Path.Combine(bundle, VerifyBundle.ReceiptEvidenceRel(Ev.Str(removed.Get("path")))));
        Seal(); // All remaining manifest hashes are valid: only the transitive artifact obligation exposes the omission.
        int exit = VerifyBundle.Run(bundle, quiet: true);
        var verified = PyValue.Dict(PyJson.LoadEvalFile(Path.Combine(bundle, "verify.json")));
        return exit != 0 && Ev.Items(Ev.OrEmpty(verified.Get("bundle")).Get("defects")).Any(d => Ev.Eq(Ev.G(d, "kind"), "receipt-artifact-mismatch"))
            ? null : "a re-sealed bundle silently omitted its continuation artifact";
    }
}
