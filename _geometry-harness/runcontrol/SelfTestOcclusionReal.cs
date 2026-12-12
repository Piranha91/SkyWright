using System.ComponentModel;
using System.Diagnostics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Sk = Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace RunControl;

/// <summary>O7: the continued occlusion check through the REAL occlprobe under the executor's own child runner (no RunJob
/// stand-in): occlprobe found through the build layout, the registry's own adapter row, GenericRows.Build (with
/// OcclusionRun.Arguments) for the command line, Revalidate for a resume, Executor.RunChild for the launch and the
/// receipt, and the real finalize, bundle and verify-bundle. The world is the two-pair fixture occlprobe's own self-test
/// searches (OcclDirectedSearchSelfTest.Live: one plane, two objects whose meshes are missing), written here as a real
/// MO2 instance, game Data folder and candidate. What stands in: the time allowance and the world-read cache folder are
/// added to the command line the controller built (the app passes neither; its allowance is occlprobe's default 120 s);
/// and the app's Stop (workbench ProbeRuns.Abort) is stood in for by the app's own mark (StopMarks.Write) followed by
/// Process.Kill on the whole tree of the running occlprobe, found by its program path, as the app does by its run record.
/// A first search stopped by its time allowance after its scope cannot be timed reliably on this fixture, so saved work
/// comes from occlprobe's test aid --stop-after-pairs (O7b-1), also added to the controller's command line: with it, a
/// continuation that ends with exit 4 (its earlier results kept) and one that refuses changed inputs with exit 6 (a
/// plugin's bytes, a saved mesh added) are exercised (O7b-2).</summary>
internal static partial class SelfTestOcclusion
{
    sealed class RealRun : IDisposable
    {
        internal readonly string Root = PyPath.Resolve(Path.Combine(Path.GetTempPath(), "runcontrol-occlusion-real-" + Guid.NewGuid().ToString("N")[..12]));
        internal string Run => Path.Combine(Root, "run");
        internal string Plugin => Path.Combine(Root, "game", "Data", "Search.esp");
        internal string Store => Path.Combine(Root, "runlog");
        string Cache => Path.Combine(Root, "world-read");
        internal PyDict Plan { get; }
        internal PyDict Arm { get; }
        internal PyDict Check { get; }
        internal Ledger Ledger { get; }
        readonly string? _wasRunlog = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR");

        internal RealRun()
        {
            Directory.CreateDirectory(Run);
            string data = Path.Combine(Root, "game", "Data");
            var plugins = WriteWorld(data);
            string instance = Path.Combine(Root, "instance"), profile = Path.Combine(instance, "profiles", "fixture");
            foreach (string d in new[] { profile, Path.Combine(instance, "mods"), Path.Combine(instance, "overwrite") }) Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Skyrim.esm\n*Search.esp\n");
            File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "Skyrim.esm\nSearch.esp\n");
            File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# fixture\n");
            string candidate = Path.Combine(Run, "fixture.json");
            new CandidateFile(ConfigurationIdentity.CurrentSchema, "fixture", "fixture", ["Skyrim.esm", "Search.esp"], null, [], null).Write(candidate);
            string scope = Path.Combine(Run, "scope.json"); File.WriteAllText(scope, "{}");
            var registry = Registry.Load(Checkout.Registry);
            var row = Registry.CheckById(registry, OcclusionRun.Id) ?? throw new InvalidOperationException("the registry has no environment.occlusion");
            Arm = new()
            {
                ["armId"] = "baseline", ["kind"] = "baseline", ["candidateFile"] = "fixture.json", ["candidatePath"] = candidate,
                ["candidateSha256"] = ConfigurationIdentity.Sha256File(candidate), ["loadedInGameNote"] = "Synthetic fixture input", ["payload"] = new PyDict(),
                ["requested"] = new PyDict { ["plugins"] = plugins.Select(p => (object?)new PyDict
                    { ["name"] = Path.GetFileName(p), ["path"] = p, ["sha256"] = ConfigurationIdentity.Sha256File(p) }).ToList() },
            };
            Check = new()
            {
                ["checkId"] = OcclusionRun.Id, ["adapter"] = PyValue.Dict(row["adapter"]), ["evidence"] = new PyDict { ["strength"] = "calibrated-inference" },
                ["required"] = true, ["applicability"] = "yes", ["family"] = "environment", ["arms"] = new List<object?> { Arm },
            };
            Plan = new()
            {
                ["planId"] = "fixture-occlusion-real", ["schemaVersion"] = (long)EvalStore.SchemaVersion,
                ["arms"] = new List<object?> { Arm }, ["checks"] = new List<object?> { Check },
                ["targets"] = new List<object?> { new PyDict { ["name"] = "Search.esp" } },
                ["options"] = new PyDict { ["harness"] = Checkout.Harness, ["instance"] = instance, ["profile"] = "fixture", ["game"] = Path.Combine(Root, "game") },
                ["budgets"] = new PyDict { ["candidatesHeldBack"] = new List<object?>() }, ["configuration"] = new PyDict(),
                ["registry"] = new PyDict { ["path"] = Checkout.Registry, ["sha256"] = Registry.Sha256(Checkout.Registry),
                    ["registryVersion"] = (long)VerifyBundle.CurrentRegistryVersion },
                ["scope"] = new PyDict { ["path"] = scope, ["sha256"] = Hashing.Sha256File(scope) }, ["tools"] = new PyDict(),
                ["explicitDecisions"] = new PyDict { ["select"] = null, ["exclude"] = null },
                ["states"] = new PyDict { ["selected"] = new List<object?>(), ["notExplored"] = new List<object?>() },
                ["search"] = new PyDict { ["absent"] = "synthetic fixture" },
            };
            var programs = new PyDict(); var opts = PyValue.Dict(Plan["options"]);
            foreach (string pid in new[] { PlanIdentity.Controller, PlanIdentity.ProgramId("occlprobe") })
                programs[pid] = PlanIdentity.Measure(opts, Checkout.Harness, pid);
            Plan["toolIdentity"] = new PyDict { ["programs"] = programs, ["contract"] = 1L };
            PyJson.WriteEvalFile(Path.Combine(Run, "plan.json"), Plan);
            File.WriteAllText(Path.Combine(Run, "plan.sha256"), Hashing.Sha256File(Path.Combine(Run, "plan.json")));
            Ledger = new Ledger(Run, Plan) { Doc = new PyDict { ["planId"] = Plan["planId"], ["entries"] = new PyDict() } };
            // the app's Stop mark and the children's run records go in this scan's own run-log folder
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Store);
        }

        /// <summary>The world of occlprobe's directed self-test (OcclDirectedSearchSelfTest.Live): a master holding the
        /// occlusion plane marker, and Search.esp with one exterior cell holding a box plane and two objects whose meshes
        /// (meshes\search\2304.nif and 2305.nif) are not there. Written into the game's Data folder; the paths in load order.
        /// With <paramref name="author"/>, only Search.esp is written again, the same world under that author: a valid
        /// plugin whose bytes differ.</summary>
        static string[] WriteWorld(string data, string? author = null)
        {
            Directory.CreateDirectory(data);
            const Sk.SkyrimRelease release = Sk.SkyrimRelease.SkyrimSE;
            var master = new Sk.SkyrimMod(new ModKey("Skyrim", ModType.Master), release);
            master.Statics.Add(new Sk.Static(OcclusionVersion.PlaneMarker, release));
            string masterPath = Path.Combine(data, "Skyrim.esm");
            if (author is null) master.BeginWrite.ToPath(masterPath).WithLoadOrder(Array.Empty<Sk.ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
            var mod = new Sk.SkyrimMod(new ModKey("Search", ModType.Plugin), release);
            if (author is not null) mod.ModHeader.Author = author;
            FormKey K(uint key) => new(mod.ModKey, key);
            var ground = new Sk.Cell(K(0x801), release) { Grid = new Sk.CellGrid { Point = new(0, 0) } };
            var plane = new Sk.PlacedObject(K(0x810), release) { Placement = new Sk.Placement { Position = new(1000, 1000, 500) },
                Primitive = new Sk.PlacedPrimitive { Type = Sk.PlacedPrimitive.TypeEnum.Box, Bounds = new(2000, 2, 1000) } };
            plane.Base.SetTo(OcclusionVersion.PlaneMarker); ground.Temporary.Add(plane);
            foreach (uint number in new uint[] { 0x900, 0x901 })
            {
                var baseKey = K(number + 0x100);
                mod.Statics.Add(new Sk.Static(baseKey, release) { Model = new Sk.Model { File = $"meshes\\search\\{number}.nif" } });
                var content = new Sk.PlacedObject(K(number), release) { Placement = new Sk.Placement { Position = new(1000, 2000, 0) } };
                content.Base.SetTo(baseKey); ground.Temporary.Add(content);
            }
            var world = new Sk.Worldspace(K(0x800), release);
            var sub = new Sk.WorldspaceSubBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = Sk.GroupTypeEnum.ExteriorCellSubBlock };
            sub.Items.Add(ground);
            var block = new Sk.WorldspaceBlock { BlockNumberX = 0, BlockNumberY = 0, GroupType = Sk.GroupTypeEnum.ExteriorCellBlock };
            block.Items.Add(sub); world.SubCells.Add(block);
            mod.Worldspaces.Add(world);
            string path = Path.Combine(data, "Search.esp");
            mod.BeginWrite.ToPath(path).WithLoadOrder(new Sk.ISkyrimModGetter[] { master }).Write();
            return [masterPath, path];
        }

        /// <summary>One run of the check as a scan or a resume runs it: the controller's own command line
        /// (GenericRows.Build, which continues from the earlier results on a resume), with <paramref name="allowance"/>
        /// (seconds) when given and this fixture's world-read folder added, launched by the executor's own RunChild through
        /// the real child runner. With <paramref name="stop"/>, the app's Stop is made while the program runs: the mark,
        /// then the program's whole tree killed. <paramref name="killed"/>: whether the program was found running and killed; false when
        /// it was not found running. <paramref name="more"/>: further test-aid arguments added to the command line.</summary>
        internal PyDict? Segment(bool resume, string? allowance, bool stop, out bool killed, params string[] more)
        {
            var ex = new Executor(Run, Plan, Ledger, resume);
            List<string>? args = null, outputs = null;
            GenericRows.Build(ex, Check, Arm, (a, o, _) => { args = a; outputs = o; }, null);
            if (args is null || outputs is null)
                throw new InvalidOperationException("the controller launched nothing: " + PyJson.Dumps(Ledger.Entry(OcclusionRun.Id, "baseline", null)));
            args.AddRange(["--world-read-cache", Cache]);
            if (allowance is not null) args.AddRange(["--allowance-seconds", allowance]);
            args.AddRange(more);
            using var done = new CancellationTokenSource();
            var killer = stop ? Task.Run(() => StopWhileRunning(Checkout.Program("occlprobe"), Store, DateTime.Now.AddSeconds(-1), done.Token)) : null;
            try { return ex.RunChild(Check, Arm, null, args, outputs); }
            finally
            {
                done.Cancel();
                killed = killer is not null && killer.GetAwaiter().GetResult();
            }
        }

        /// <summary>The app's Stop on the check (Launcher.AbortProbe): its mark first, then the probe's whole process tree
        /// killed. The probe is found by its program path, started after <paramref name="after"/>.</summary>
        static bool StopWhileRunning(string exe, string store, DateTime after, CancellationToken done)
        {
            while (!done.IsCancellationRequested)
            {
                foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                    using (p)
                        try
                        {
                            if (!PyOrder.SamePath(p.MainModule?.FileName ?? "", exe) || p.StartTime < after || p.HasExited) continue;
                            StopMarks.Write(store, OcclusionRun.Id);
                            p.Kill(entireProcessTree: true);
                            // the program's own exit code is the runner's to read: the record's "(exit N)"
                            return true;
                        }
                        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
                Thread.Sleep(10);
            }
            return false;
        }

        /// <summary>Search.esp written again as a valid plugin whose bytes differ (another author).</summary>
        internal void RewritePlugin() => WriteWorld(Path.Combine(Root, "game", "Data"), "changed after the first search");

        internal PyDict Entry() =>Ledger.Entry(OcclusionRun.Id, "baseline", null)!;
        internal PyDict Own() => PyJson.LoadEvalFile(Path.Combine(Run, "receipts", RealKey + ".json")) as PyDict ?? new PyDict();
        internal string Masked(string text) => text.Replace(Root, "<fixture>");

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", _wasRunlog);
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static readonly string RealKey = Ledger.Key(OcclusionRun.Id, "baseline", null);

    /// <summary>The check's own result file of a receipt (its first output), read.</summary>
    static OcclusionCheckReport ReportOf(RealRun r, PyDict receipt) =>
        OcclusionCheckReport.Read(PyPath.Join(r.Run, Ev.Str(PyValue.Dict(Ev.Items(receipt.Get("outputs")).First())["path"])));

    /// <summary>The pair lines of a result's checkpoint: each pair the search completed, as it committed it.</summary>
    static string[] PairLines(RealRun r, PyDict receipt)
    {
        string primary = PyPath.Join(r.Run, Ev.Str(PyValue.Dict(Ev.Items(receipt.Get("outputs")).First())["path"]));
        var report = OcclusionCheckReport.Read(primary);
        return report.Checkpoint is null ? []
            : File.ReadLines(OcclusionCheckReport.ResolveArtifact(primary, report.Checkpoint)).Where(l => l.StartsWith("{\"kind\":\"pair\"", StringComparison.Ordinal)).ToArray();
    }

    /// <summary>What one real run of the check left: the receipt's exit code and acceptance, the entry's status, whether
    /// the entry holds what a continuation starts from, and the result's stop, phase and coverage.</summary>
    sealed record RealSegment(long? Exit, bool Accepted, string Status, bool Continues, string Stop, string Phase, OcclusionSearchCoverage Coverage);

    static RealSegment Seen(RealRun r, PyDict? receipt)
    {
        if (receipt is null) throw new InvalidOperationException("the run left no receipt: " + PyJson.Dumps(r.Entry()));
        var report = ReportOf(r, receipt);
        return new(receipt.Get("exitCode") as long?, PyValue.Truthy(Ev.OrEmpty(receipt.Get("validation")).Get("accepted")), Ev.Str(r.Entry().Get("status")),
            r.Entry().Get(OcclusionRun.ContinuationKey) is PyDict, report.Stop, report.Phase, report.Coverage);
    }

    // occlprobe's result for the fixture: both pairs completed and unassessed (their meshes are missing), nothing to render
    static readonly OcclusionSearchCoverage Searched = new(true, 2, 2, 2, 0, true, 0, 0, 0, 0, 0);
    // and for a search whose time ran out before it knew where to look: nothing listed, nothing saved
    static readonly OcclusionSearchCoverage NoScope = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0);
    const string TinyAllowance = "0.000001";

    /// <summary>A first search stopped by its own time allowance before it knew where to look (exit 3, accepted, held for a
    /// continuation), checked against its literal record; the receipt of it.</summary>
    static PyDict FirstStopped(RealRun r, out string? unmet)
    {
        var receipt = r.Segment(false, TinyAllowance, false, out _);
        var got = Seen(r, receipt);
        var want = new RealSegment(3, true, "completed", true, "time allowance reached", "automatic scope", NoScope);
        unmet = got == want ? null : $"the first search: got {got}, expected {want}";
        return receipt!;
    }

    const string StoppedAfterOne = "stopped after 1 pair(s) because --stop-after-pairs asked it to (a test aid; no allowance was spent)";
    const string OtherInputsSentence = "the load order, the mods or SkyWright itself changed since the check's earlier results, so it cannot go on from them; a new search is needed";

    /// <summary>The checkpoint file a receipt's result names.</summary>
    static string CheckpointOf(RealRun r, PyDict receipt)
    {
        string primary = PyPath.Join(r.Run, Ev.Str(PyValue.Dict(Ev.Items(receipt.Get("outputs")).First())["path"]));
        return OcclusionCheckReport.Read(primary).Checkpoint is { } c ? OcclusionCheckReport.ResolveArtifact(primary, c) : "";
    }

    /// <summary>A first search stopped by occlprobe's test aid after one of the fixture's two pairs (exit 3, accepted, one
    /// pair saved to continue from), checked against its literal record; the receipt of it.</summary>
    static PyDict FirstOnePair(RealRun r, out string? unmet)
    {
        var receipt = r.Segment(false, null, false, out _, "--stop-after-pairs", "1");
        var s = Seen(r, receipt);
        var got = (Exit: s.Exit, s.Accepted, s.Status, s.Continues, s.Stop, Finished: s.Coverage.GeometrySearchFinished,
            Completed: s.Coverage.CompletedPairs, Potential: s.Coverage.PotentialPairs, Cause: r.Entry().Get("cause") as string ?? "(none)",
            Saved: PairLines(r, receipt!).Length);
        var want = (Exit: (long?)3, Accepted: true, Status: "completed", Continues: true, Stop: StoppedAfterOne, Finished: false,
            Completed: 1L, Potential: (long?)2, Cause: "(none)", Saved: 1);
        unmet = got == want ? null : $"the first search stopped after one pair: got {got}, expected {want}";
        return receipt!;
    }

    /// <summary>A continuation that refused its earlier results as made from other inputs (occlprobe's exit 6): its record,
    /// against the first search's receipt.</summary>
    static string? RefusedOtherInputs(RealRun r, PyDict first, PyDict? refused)
    {
        var entry = r.Entry(); var own = r.Own();
        var got = (Exit: refused?.Get("exitCode") as long?, Status: Ev.Str(entry.Get("status")),
            OwnReceipt: Ev.Eq(own.Get("receiptId"), first.Get("receiptId")), OwnAccepted: PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted")),
            EntryIsThisRun: refused is not null && Ev.Eq(entry.Get("receiptId"), refused.Get("receiptId")), Stop: entry.Get(OcclusionRun.StoppedKey) is PyDict,
            Cause: entry.Get("cause") as string ?? "(none)", Detail: entry.Get("detail") as string ?? "(none)");
        var want = (Exit: (long?)6, Status: "rejected(occlusion-inputs-changed)", OwnReceipt: false, OwnAccepted: false, EntryIsThisRun: true, Stop: false,
            Cause: "occlusion-inputs-changed", Detail: OtherInputsSentence);
        string said = refused?.Get("log") is string log && File.Exists(PyPath.Join(r.Run, log)) ? r.Masked(File.ReadAllText(PyPath.Join(r.Run, log)).Trim()) : "(no log)";
        return got == want ? null : $"got {got}, expected {want}; occlprobe said: {said}";
    }

    static void RealCases(Action<string, Func<string?>> Case)
    {
        string probe = Checkout.Program("occlprobe");
        const string missing = "no built occlprobe in this build; build both configurations";

        Case("occlusion, real occlprobe: a check stopped by its own time allowance and continued to the end is accepted, and its pairs are an uninterrupted search's", () =>
        {
            if (!File.Exists(probe)) return missing;
            using var whole = new RealRun();
            var oracle = whole.Segment(false, null, false, out _);
            var wantWhole = new RealSegment(0, true, "completed", false, "finite search completed", "directed pairs", Searched);
            if (Seen(whole, oracle) is var w && w != wantWhole) return $"the uninterrupted search: got {w}, expected {wantWhole}";
            using var r = new RealRun();
            FirstStopped(r, out string? unmet);
            if (unmet is not null) return unmet;
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            if (Ev.Str(r.Entry().Get("status")) is var planned && planned != "planned") return $"the resume left the entry {planned}, not planned";
            var last = r.Segment(true, null, false, out _);
            var got = Seen(r, last);
            if (got != wantWhole) return $"the continued search: got {got}, expected {wantWhole}";
            string[] mine = PairLines(r, last!), theirs = PairLines(whole, oracle!);
            return mine.Length == 2 && mine.SequenceEqual(theirs) ? null
                : $"the continued search committed {mine.Length} pair(s), the uninterrupted one {theirs.Length}; they differ: {string.Join(" | ", mine)} vs {string.Join(" | ", theirs)}";
        });

        // O7b-2: saved work from the test aid --stop-after-pairs 1 (exit 3, one of two pairs saved)
        Case("occlusion, real occlprobe: a check stopped with saved work, continued once to a stop that keeps it (exit 4), then to the end, is accepted and equals an uninterrupted search", () =>
        {
            if (!File.Exists(probe)) return missing;
            using var whole = new RealRun();
            var oracle = whole.Segment(false, null, false, out _);
            var wantWhole = new RealSegment(0, true, "completed", false, "finite search completed", "directed pairs", Searched);
            if (Seen(whole, oracle) is var w && w != wantWhole) return $"the uninterrupted search: got {w}, expected {wantWhole}";
            using var r = new RealRun();
            var first = FirstOnePair(r, out string? unmet);
            if (unmet is not null) return unmet;
            string checkpoint = CheckpointOf(r, first);
            byte[] before = File.ReadAllBytes(checkpoint);
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            if (Ev.Str(r.Entry().Get("status")) is var planned && planned != "planned") return $"the first resume left the entry {planned}, not planned";
            // the continuation stopped before it had its one saved pair back
            var attempt = r.Segment(true, null, false, out _, "--stop-after-pairs", "0");
            var entry = r.Entry(); var own = r.Own(); var stop = entry.Get(OcclusionRun.StoppedKey) as PyDict;
            var got = (Exit: attempt?.Get("exitCode") as long?, Attempt: Ev.OrEmpty(attempt?.Get("result")).Get("execution") as string ?? "(none)",
                Status: Ev.Str(entry.Get("status")), EntryReceipt: Ev.Eq(entry.Get("receiptId"), first.Get("receiptId")),
                OwnReceipt: Ev.Eq(own.Get("receiptId"), first.Get("receiptId")), OwnAccepted: PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted")),
                Marker: Ev.Eq(entry.Get(OcclusionRun.ContinuationKey), first.Get(OcclusionRun.ContinuationKey)),
                Cause: entry.Get("cause") as string ?? "(none)", StopCause: stop?.Get("cause") as string ?? "(none)",
                Detail: entry.Get("detail") as string ?? "(none)", Unchanged: before.SequenceEqual(File.ReadAllBytes(checkpoint)));
            var want = (Exit: (long?)4, Attempt: "rejected(occlusion-stopped-kept)", Status: "reused", EntryReceipt: true, OwnReceipt: true, OwnAccepted: true,
                Marker: true, Cause: "(none)", StopCause: "occlusion-stopped-kept",
                Detail: "the check stopped before it had its earlier results back; they are kept, and continuing the check picks them up", Unchanged: true);
            if (got != want) return $"the continuation that stopped: got {got}, expected {want}";
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            if (Ev.Str(r.Entry().Get("status")) is var again && again != "planned") return $"the second resume left the entry {again}, not planned";
            var last = r.Segment(true, null, false, out _);
            var end = Seen(r, last);
            string endCause = r.Entry().Get("cause") as string ?? "(none)";
            if (end != wantWhole || endCause != "(none)") return $"the search continued to the end: got {end} with cause {endCause}, expected {wantWhole} with cause (none)";
            string[] mine = PairLines(r, last!), theirs = PairLines(whole, oracle!);
            return mine.Length == 2 && mine.SequenceEqual(theirs) ? null
                : $"the continued search committed {mine.Length} pair(s), the uninterrupted one {theirs.Length}; they differ: {string.Join(" | ", mine)} vs {string.Join(" | ", theirs)}";
        });
        Case("occlusion, real occlprobe: a check stopped with saved work, continued after its plugin was rewritten as a valid plugin with other bytes, keeps nothing and says the inputs changed", () =>
        {
            if (!File.Exists(probe)) return missing;
            using var r = new RealRun();
            var first = FirstOnePair(r, out string? unmet);
            if (unmet is not null) return unmet;
            string was = ConfigurationIdentity.Sha256File(r.Plugin);
            r.RewritePlugin();
            if (ConfigurationIdentity.Sha256File(r.Plugin) == was) return "rewriting Search.esp under another author left its bytes the same";
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            string revalidated = r.Masked(Ev.Str(r.Entry().Get("status")));
            const string invalidated = "invalidated(plugin Search.esp changed on disk at <fixture>\\game\\Data\\Search.esp)";
            if (revalidated != invalidated) return $"the resume's own re-check left the entry {revalidated}, not {invalidated}";
            return RefusedOtherInputs(r, first, r.Segment(true, null, false, out _));
        });
        Case("occlusion, real occlprobe: a check stopped with saved work, continued after a mesh it read was added, keeps nothing and says the inputs changed", () =>
        {
            if (!File.Exists(probe)) return missing;
            using var r = new RealRun();
            var first = FirstOnePair(r, out string? unmet);
            if (unmet is not null) return unmet;
            // the premise: the saved work records the fixture's missing mesh as an input it read
            const string mesh = "meshes\\search\\2304.nif";
            var assets = File.ReadLines(CheckpointOf(r, first)).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement)
                .Where(e => e.GetProperty("kind").GetString() == "asset").Select(e => e.GetProperty("value").GetRawText()).ToArray();
            if (!assets.Any(a => System.Text.Json.JsonDocument.Parse(a).RootElement.TryGetProperty("mesh", out var m)
                    && string.Equals(m.GetString()?.Replace('/', '\\'), mesh, StringComparison.OrdinalIgnoreCase)))
                return $"premise not met: the one-pair checkpoint records no asset {mesh}; its asset lines: {(assets.Length == 0 ? "(none)" : string.Join(" | ", assets))}";
            string added = Path.Combine(r.Root, "game", "Data", mesh);
            Directory.CreateDirectory(Path.GetDirectoryName(added)!);
            File.WriteAllText(added, "a mesh added after the first search");
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            if (Ev.Str(r.Entry().Get("status")) is var planned && planned != "planned") return $"the resume's own re-check left the entry {planned}, not planned";
            return RefusedOtherInputs(r, first, r.Segment(true, null, false, out _));
        });

        // cases 3 and 5 share one run: the bundle is made from the folder the Stop left
        RealRun? stopped = null;
        try
        {
            Case("occlusion, real occlprobe: the app's Stop while a continuation of unchanged inputs runs ends the program and keeps the earlier accepted result", () =>
            {
                if (!File.Exists(probe)) return missing;
                stopped = new RealRun(); var r = stopped;
                var first = FirstStopped(r, out string? unmet);
                if (unmet is not null) return unmet;
                Revalidate.Run(r.Run, r.Plan, r.Ledger);
                r.Segment(true, null, true, out bool killed);
                var entry = r.Entry(); var own = r.Own();
                var stop = entry.Get(OcclusionRun.StoppedKey) as PyDict;
                string attempt = stop?.Get("receipt") is string beside && PyJson.LoadEvalFile(PyPath.Join(r.Run, beside)) is PyDict a
                    ? Ev.OrEmpty(a.Get("result")).Get("execution") as string ?? "(no status)" : "(none)";
                var got = (Killed: killed, Status: Ev.Str(entry.Get("status")),
                    EntryReceipt: Ev.Eq(entry.Get("receiptId"), first.Get("receiptId")), OwnReceipt: Ev.Eq(own.Get("receiptId"), first.Get("receiptId")),
                    OwnAccepted: PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted")),
                    Marker: Ev.Eq(entry.Get(OcclusionRun.ContinuationKey), first.Get(OcclusionRun.ContinuationKey)),
                    Cause: stop?.Get("cause") as string ?? "(none)", Attempt: attempt, Detail: entry.Get("detail") as string ?? "(none)");
                var want = (Killed: true, Status: "reused", EntryReceipt: true, OwnReceipt: true, OwnAccepted: true, Marker: true,
                    Cause: "stopped-by-you", Attempt: "rejected(stopped-by-you)",
                    Detail: "check environment.occlusion [baseline] was stopped by you in SkyWright while it ran (exit -1); nothing it wrote is used");
                return got == want ? null : $"got {got}, expected {want}";
            });
            Case("occlusion, real occlprobe: the real bundle of the run that Stop left holds the stop's receipt and verifies", () =>
            {
                if (stopped is not { } r || r.Entry().Get(OcclusionRun.StoppedKey) is not PyDict) return "the Stop case above left no stopped run to bundle";
                string dir = Path.Combine(r.Root, "portable");
                var (o, e) = (Console.Out, Console.Error);
                var printed = new StringWriter();
                Console.SetOut(printed); Console.SetError(printed);
                Bundled got;
                try
                {
                    int finalize = EvalCommands.Run(["finalize", "--run", r.Run]);
                    int bundle = finalize == 0 ? EvalCommands.Run(["bundle", "--run", r.Run, "--out", dir, "--no-names"]) : -1;
                    int verify = bundle == 0 ? VerifyBundle.Run(dir, quiet: true) : -1;
                    var entry = Ev.OrEmpty(Ev.OrEmpty(Ev.OrEmpty(PyJson.LoadEvalFile(Path.Combine(dir, "ledger.json"))).Get("entries")).Get(RealKey));
                    string names = (entry.Get(OcclusionRun.StoppedKey) as PyDict)?.Get("receipt") as string ?? "(none)";
                    var manifest = Ev.OrEmpty(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json")));
                    string held = Path.Combine(dir, StopReceipt);
                    bool isHeld = File.Exists(held);
                    got = new(finalize, bundle, verify, names, isHeld, Ev.Items(manifest.Get("required")).Any(q => Ev.Eq(q, StopReceipt)),
                        isHeld && Ev.Items(manifest.Get("evidence")).Any(row => Ev.Eq(Ev.G(row, "path"), StopReceipt) && Ev.Eq(Ev.G(row, "sha256"), Hashing.Sha256File(held))));
                }
                finally { Console.SetOut(o); Console.SetError(e); }
                var want = new Bundled(0, 0, 0, StopReceipt, Held: true, Required: true, Listed: true);
                return got == want ? null : $"got {got}, expected {want}; the commands said: {printed}";
            });
        }
        finally { stopped?.Dispose(); }

        Case("occlusion, real occlprobe: the app's Stop while a continuation runs after a plugin changed keeps nothing and says the inputs changed", () =>
        {
            if (!File.Exists(probe)) return missing;
            using var r = new RealRun();
            var first = FirstStopped(r, out string? unmet);
            if (unmet is not null) return unmet;
            string was = ConfigurationIdentity.Sha256File(r.Plugin);
            r.RewritePlugin();
            if (ConfigurationIdentity.Sha256File(r.Plugin) == was) return "rewriting Search.esp under another author left its bytes the same";
            Revalidate.Run(r.Run, r.Plan, r.Ledger);
            string revalidated = r.Masked(Ev.Str(r.Entry().Get("status")));
            const string invalidated = "invalidated(plugin Search.esp changed on disk at <fixture>\\game\\Data\\Search.esp)";
            if (revalidated != invalidated) return $"the resume's own re-check left the entry {revalidated}, not {invalidated}";
            r.Segment(true, null, true, out bool killed);
            var entry = r.Entry(); var own = r.Own();
            var got = (Killed: killed, Status: Ev.Str(entry.Get("status")), OwnReceipt: Ev.Eq(own.Get("receiptId"), first.Get("receiptId")),
                OwnAccepted: PyValue.Truthy(Ev.OrEmpty(own.Get("validation")).Get("accepted")), Stop: entry.Get(OcclusionRun.StoppedKey) is PyDict,
                Cause: entry.Get("cause") as string ?? "(none)", Note: r.Masked(Ev.OrEmpty(own.Get("result")).Get("note") as string ?? "(none)"));
            var want = (Killed: true, Status: "rejected(occlusion-inputs-changed)", OwnReceipt: false, OwnAccepted: false, Stop: false,
                Cause: "occlusion-inputs-changed",
                Note: "the check's earlier results were made from files that have changed since (plugin Search.esp changed on disk at <fixture>\\game\\Data\\Search.esp), "
                    + "so it cannot go on from them; a new search is needed. The stop itself: check environment.occlusion [baseline] was stopped by you in SkyWright while it ran (exit -1); nothing it wrote is used");
            return got == want ? null : $"got {got}, expected {want}";
        });
    }
}
