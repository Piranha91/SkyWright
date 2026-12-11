using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

internal static class SelfTestOcclusion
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
