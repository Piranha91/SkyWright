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
            Adapter = new() { ["kind"] = "probe-json", ["exe"] = "occlprobe", ["output"] = "json", ["args"] = Py.Objs(new[] { "--check" }),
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
            var programs = new PyDict(); var opts = Ev.OrEmpty(f.Plan.Get("options"));
            foreach (string pid in new[] { PlanIdentity.Controller, PlanIdentity.ProgramId("occlprobe") })
                programs[pid] = PlanIdentity.Measure(opts, Checkout.Harness, pid);
            f.Plan["toolIdentity"] = new PyDict { ["programs"] = programs, ["contract"] = 1L };
            var ledger = new Ledger(f.Root, f.Plan) { Doc = new PyDict { ["planId"] = f.Plan["planId"], ["entries"] = new PyDict() } };
            var ex = new Executor(f.Root, f.Plan, ledger, false) { RunJob = job => { f.Write(); return new ChildResult(job.Id, 3, 0.0, null, 1); } };
            var receipt = ex.RunChild(f.Check, f.Arm, null, new List<string> { Checkout.Program("occlprobe"), "--check" }, new List<string> { f.Primary });
            if (receipt is null || !PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted"))) return receipt is null ? "no receipt" : PyJson.Dumps(receipt);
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
