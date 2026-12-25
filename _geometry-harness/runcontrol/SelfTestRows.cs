using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SkyWright.RunLog;
using SkyWright.Engine;

namespace RunControl;

// The known answers for the swept rows, the derived rows and the bundle stage: evalrun.py's and evalpipeline.py's own
// answers (known-answers/make_known_answers_rows.py), with the order sweep child and the stage's children stood in
// for. No probe and no Python runs here.
public static partial class SelfTestFinalize
{
    public static void RunRows(Action<string, Func<string?>> @case)
    {
        Case = @case;
        PyDict ka;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("rows.json")!)
        using (var r = new StreamReader(s, Encoding.UTF8))
            ka = D(PyJson.Loads(r.ReadToEnd()));
        SweepSmallCases(L(D(ka["small"])["rows"]));
        Case("sweep: conflictdiff_refusal, conflictdiff's own reason read from its job log", () => Rows(L(ka["refusal"]), row =>
            Same("refusal", SweepRows.ConflictdiffRefusal((string?)row["text"]), (string?)row["want"])));
        foreach (var c in L(ka["execute"]).Select(D)) { ExecuteCase(c); ExecuteCase(c, together: true); }
        BundleStageCases(L(ka["bundleStage"]));
        SuiteCases();
    }

    // Two cases of tests/test_evalrun.py that call a Python function directly, with the suite's own expected values.
    static void SuiteCases()
    {
        Case("overlap: the status keeps unmeasured pairs without an omission answer", () =>
        {
            using var t = new Temp();
            var plan = D(PyJson.Loads("""
                {"planId":"p37","registry":{"registryVersion":"test"},"explicitDecisions":[],"states":{"notExplored":[]},
                 "budgets":{"candidatesHeldBack":[]},"scope":{"unmeasured":[]},
                 "checks":[{"checkId":"geometry.object-overlap","family":"geometry","applicability":"yes",
                    "required":true,"arms":[{"armId":"candidate-01"}],"adapter":{"kind":"ordersweep-probe"}}],
                 "arms":[{"armId":"candidate-01","kind":"candidate","candidateFile":null,"loadedInGameNote":""}]}
                """));
            var receipts = D(PyJson.Loads("""
                {"geometry.object-overlap__candidate-01__diff":{"validation":{"accepted":true},"result":{},
                 "orderEvaluation":{"diff":{"counts":{"unmeasured":3}}},
                 "overlapDependencies":{"version":1,"omitted":"Town.esp","rows":[{"FormKey":"X","Other":"Y"}]}}}
                """));
            t.Write("ledger.json", PyJson.Utf8("""
                {"planId":"p37","entries":{"geometry.object-overlap__candidate-01__diff":{
                 "checkId":"geometry.object-overlap","armId":"candidate-01","part":"diff","status":"completed",
                 "detector":"inconclusive"}}}
                """));
            var ev = D(Disposition.Build(t.Root, plan, new Ledger(t.Root, plan), receipts, new PyDict(), new PyDict())["evaluation"]);
            var cause = S(D(L(ev["missing"]).Single())["cause"]);
            return cause.Contains("1 pair depends on Town.esp") && cause.Contains("2 other pairs") ? null : cause;
        });
        Case("case 55 the headline claim on a complete evaluation", () =>
        {
            using var t = new Temp();
            var plan = D(PyJson.Loads("{\"planId\": \"p55\", \"registry\": {\"registryVersion\": \"t\"}, \"explicitDecisions\": [], "
                + "\"states\": {\"notExplored\": []}, \"budgets\": {\"candidatesHeldBack\": []}, \"scope\": {\"unmeasured\": []}, "
                + "\"checks\": [{\"checkId\": \"geometry.x\", \"applicability\": \"yes\", \"applicabilityEvidence\": \"\", \"required\": true, "
                + "\"family\": \"geometry\", \"arms\": [{\"armId\": \"baseline\"}], \"adapter\": {\"kind\": \"probe-json\"}}], "
                + "\"arms\": [{\"armId\": \"baseline\", \"kind\": \"baseline\", \"candidateFile\": null, \"loadedInGameNote\": \"\"}]}"));
            var receipts = D(PyJson.Loads("{\"geometry.x__baseline\": {\"result\": {\"findings\": 1}, \"validation\": {\"accepted\": true}}}"));
            return Rows(new[] { ("finding", "findings"), ("no-finding", "no-findings-in-completed-checks") }.Select(x => (object?)new PyDict { ["name"] = x.Item1, ["claim"] = x.Item2 }), row =>
            {
                t.Write("ledger.json", PyJson.Utf8("{\"planId\": \"p55\", \"entries\": {\"geometry.x__baseline\": {\"checkId\": \"geometry.x\", \"armId\": \"baseline\", "
                    + "\"part\": null, \"status\": \"completed\", \"detector\": \"" + S(row["name"]) + "\"}}}"));
                var ev = D(Disposition.Build(t.Root, plan, new Ledger(t.Root, plan), receipts, new PyDict(), new PyDict())["evaluation"]);
                return Same("complete", Ev.Str(ev["complete"]), "True") ?? Same("claim", S(ev["claim"]), S(row["claim"]));
            });
        });
        // the case of a real scan whose completed NPC check stood under "Missing checks" while its joined file was verified
        Case("a completed check whose warnings the access join counts is not missing, and nothing is claimed about what it found", () =>
        {
            using var t = new Temp();
            var plan = D(PyJson.Loads("{\"planId\": \"pj\", \"registry\": {\"registryVersion\": \"t\", \"sha256\": \"0123456789abcdef\"}, \"explicitDecisions\": {\"select\": null, \"exclude\": null}, "
                + "\"states\": {\"notExplored\": [], \"selected\": []}, \"budgets\": {\"candidatesHeldBack\": []}, \"scope\": {\"unmeasured\": []}, \"checks\": ["
                + string.Join(", ", new[] { AccessJoinBundle.NpcCheck, "geometry.x" }.Select(c => $"{{\"checkId\": \"{c}\", \"applicability\": \"yes\", \"applicabilityEvidence\": \"\", "
                    + "\"required\": true, \"family\": \"functional\", \"arms\": [{\"armId\": \"baseline\"}], \"adapter\": {\"kind\": \"probe-json\"}}"))
                + "], \"arms\": [{\"armId\": \"baseline\", \"kind\": \"baseline\", \"candidateFile\": null, \"payload\": {\"espOnly\": false, \"staged\": [], \"note\": \"the candidate reorders plugins already present in the configuration\"}, \"loadedInGameNote\": \"\"}]}"));
            string page = "";
            PyDict Built(string npcStatus, string other, string detail = "")
            {
                // as a plan and a ledger have it: a check left unticked is not required, and the time limit is the recorded cause
                D(L(plan["checks"])[0])["required"] = npcStatus != "held-back";
                string cause = npcStatus is "skipped-budget" or "stopped(deadline)" ? "\"budget-exhausted\"" : "null";
                t.Write("ledger.json", PyJson.Utf8($"{{\"planId\": \"pj\", \"entries\": {{\"n\": {{\"checkId\": \"{AccessJoinBundle.NpcCheck}\", \"armId\": \"baseline\", \"part\": null, "
                    + $"\"status\": \"{npcStatus}\", \"cause\": {cause}, \"detector\": null, \"validation\": {{\"rejections\": [{{\"detail\": \"{detail}\"}}]}}}}, \"x\": {{\"checkId\": \"geometry.x\", \"armId\": \"baseline\", \"part\": null, \"status\": \"completed\", \"detector\": {other}}}}}}}"));
                var built = Disposition.Build(t.Root, plan, new Ledger(t.Root, plan), new PyDict(), new PyDict(), new PyDict());
                page = StatusMd.Build(plan, built);
                return D(built["evaluation"]);
            }
            string Missing(PyDict ev) => string.Join(",", L(ev["missing"]).Select(m => S(D(m)["checkId"])));
            var ran = Built("completed", "\"no-finding\"");
            // a scan whose joined file holds one lost use (made by hand) and whose other check found nothing: the page may not say
            // that no check found anything
            const string Nothing = "No completed check reported a finding. That is a statement about the completed checks only.";
            const string Counted = "No completed check counted on this page reported a finding. The NPC check's warnings are counted in " + AccessJoinBundle.FileRel + ", not here.";
            var file = AccessJoinStep.Make(new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, "baseline", "inputs-1") { ResultPath = "npc-access.json", ResultText = SelfTestAccessJoin.Npc("000A01") },
                new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "off" }, []);
            string withJoin = page;
            // a resumed scan keeps the row as "reused": the page points to its warnings all the same
            string? Pointed(PyDict ev) => Ev.Items(Ev.OrEmpty(ev.Get("accessChecks")).Get("counted")).ToList() is { Count: 1 } one ? Ev.Str(one[0]) : "nothing";
            if ((Same("what a resumed scan's result says of the check", Pointed(Built("reused", "\"no-finding\"")), AccessJoinBundle.CountedElsewhere(AccessJoinBundle.NpcCheck))
                ?? Same("a resumed scan's page", page.Contains(Counted) ? Counted : "another sentence", Counted)) is { } resumed) return resumed;
            // what the page says of the check in each state a scan can leave it in, whole lines, so that no two read the same
            const string Limit = "this run's budget of 12.0 minute(s) was reached 12.0 minutes into this run, before this check launched: it was planned and not evaluated";
            string Row(string status) => $"| `functional.npc-interaction-access` | baseline | `{status}` | budget-exhausted |";
            foreach (var (state, status, detail, says) in new[]
            {
                ("ran clean", "completed", "", "No completed check counted on this page reported a finding. The NPC check's warnings are counted in enrichment/access-join/access-join.json, not here.\n"
                    + "- `functional.npc-interaction-access` [baseline] — completed; its warnings are in enrichment/access-join/access-join.json, and this index neither counts them nor says there are none"),
                ("off", "held-back", "", "- The NPC check was off for this scan, so nothing is said here about NPCs getting to chairs, beds and other objects."),
                ("ticked, and left out of the selection", "skipped-user", "", "- The NPC check was off for this scan, so nothing is said here about NPCs getting to chairs, beds and other objects."),
                ("never started", "skipped-budget", Limit, "- The scan reached its 12-minute limit before the NPC check started, so no NPC walk was judged.\n" + Row("skipped-budget")),
                ("cut short", "stopped(deadline)", "", "- The NPC check did not finish in this run, so its uses are not in this view.\n" + Row("stopped(deadline)")),
            })
            {
                Built(status, "\"no-finding\"", detail);
                string lines = string.Join("\n", page.Split('\n').Where(l => l.Contains("NPC check") || l.Contains("npc-interaction-access")));
                if (lines != says) return $"the page of a scan whose NPC check was in the state '{state}' says: {lines}";
            }
            Built("held-back", "\"no-finding\"");
            string off = page;
            if ((Same("lost uses in the joined file", file.Join.Totals.LostUses.ToString(), "1")
                ?? Same("the page beside that file", withJoin.Contains(Nothing) ? Nothing : withJoin.Contains(Counted) ? Counted : "neither sentence", Counted)
                ?? Same("the page of a scan with the check off", off.Contains(Nothing) && !off.Contains(AccessJoinBundle.FileRel) ? Nothing : "another sentence", Nothing)
                ?? Same("what that page says of the check", off.Split('\n').FirstOrDefault(l => l.Contains("NPC check")) ?? "nothing", "- " + AccessJoinFile.NotRun(npc: true, player: false))) is { } wrong) return wrong;
            var joined = Ev.Items(ran.Get("completedJoined")).Select(D).ToList();
            return Same("missing after it completed", Missing(ran), "")
                ?? Same("listed as counted by the join", string.Join(",", joined.Select(j => S(j["checkId"]))), AccessJoinBundle.NpcCheck)
                ?? Same("where its warnings are", S(joined[0]["countedIn"]), AccessJoinBundle.FileRel)
                ?? Same("no number of its own", joined[0].ContainsKey("count") || joined[0].ContainsKey("findings") ? "a number" : "", "")
                ?? Same("claim", S(ran["claim"]), "incomplete")
                ?? Same("a check cut short is still missing", Missing(Built("stopped(deadline)", "\"no-finding\"")), AccessJoinBundle.NpcCheck)
                ?? Same("another check without a detector result is still missing", Missing(Built("completed", "null")), "geometry.x");
        });
        // case 566, revised when the names read moved in process (step 4): the third choice is houseCARL's records tool
        // compiled in, no longer the build's server program
        Case("case 566 the reader's default order: the flag, the environment, houseCARL in process", () =>
        {
            // the case's reader variable alone: its old name is out of the way, and both come back after
            string[] readerNames = [BundleSteps.ReaderVariable, SkyWright.RunLog.RenamedEnvironment.Names[BundleSteps.ReaderVariable]];
            var before = readerNames.ToDictionary(n => n, Environment.GetEnvironmentVariable);
            try
            {
                Environment.SetEnvironmentVariable(readerNames[1], null);
                Environment.SetEnvironmentVariable(BundleSteps.ReaderVariable, "  E:/env-reader.exe --stdio  ");
                var flag = BundleSteps.DefaultReaderCmd("F:/flag-reader.exe");
                var env = BundleSteps.DefaultReaderCmd(null);
                Environment.SetEnvironmentVariable(BundleSteps.ReaderVariable, "   ");
                var inProcess = BundleSteps.DefaultReaderCmd("");
                return Same("the flag first", $"{flag.command} {flag.source}", "F:/flag-reader.exe --reader-cmd")
                       ?? Same("then the environment, stripped", $"{env.command} {env.source}", $"E:/env-reader.exe --stdio {BundleSteps.ReaderVariable}")
                       ?? Same("then houseCARL in process", $"{inProcess.command} {inProcess.source}", $"{InProcessReader.Command} {InProcessReader.Source}");
            }
            finally { foreach (var (n, v) in before) Environment.SetEnvironmentVariable(n, v); }
        });
    }

    static readonly Regex MtimeText = new("\"mtimeUtc\": \"[^\"]+\"");

    static void SweepSmallCases(List<object?> rows)
    {
        Case("sweep: sweep_parts, sweep_arms_allowed and sweep_needed over ledger states", () => Rows(rows, row =>
        {
            using var t = new Temp();
            BuildTimed(t, row["tree"]);
            var ex = ExecutorOver(t);
            var sweep = SweepRows.Planned(ex.Plan);
            var allowed = SweepRows.ArmsAllowed(ex, sweep);
            var parts = new PyDict();
            foreach (var arm in L(ex.Plan["arms"]).Select(D)) parts[S(arm["armId"])] = Py.Objs(SweepRows.SweepParts(ex, arm));
            return SameJson("allowed", new PyDict(allowed.Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value))), row["allowed"])
                   ?? Same("needed, every arm allowed", SweepRows.Needed(ex, sweep, []).ToString(), ((bool)row["neededAll"]!).ToString())
                   ?? Same("needed", SweepRows.Needed(ex, sweep, allowed).ToString(), ((bool)row["needed"]!).ToString())
                   ?? SameJson("parts", parts, row["parts"]);
        }));
    }

    // The folder brought to a recorded state: files it does not list removed, files whose bytes differ written.
    static void ApplyState(Temp t, object? tree)
    {
        var rows = L(tree).Select(D).ToList();
        var listed = rows.Select(r => S(r["path"])).ToHashSet(StringComparer.Ordinal);
        foreach (string p in Directory.GetFiles(t.Root, "*", SearchOption.AllDirectories))
            if (!listed.Contains(PyOrder.Fwd(Path.GetRelativePath(t.Root, p)))) File.Delete(p);
        foreach (var row in rows.Where(r => !r.ContainsKey("planSha")))
        {
            byte[] want = RowBytes(row, t);
            string p = t.At(S(row["path"]));
            if (!File.Exists(p) || !File.ReadAllBytes(p).AsSpan().SequenceEqual(want)) t.Write(S(row["path"]), want);
        }
    }

    static ChildResult ResultOf(PyDict res) => new("ordersweep", res.Get("exitCode") == null ? null : unchecked((int)(uint)(long)res["exitCode"]!),
        res.ContainsKey("seconds") ? Py.Float(res["seconds"]) : 0.0, (string?)res.Get("runId"), 1, (string?)res.Get("stopped"), (bool?)res.Get("treeStopped"),
        res.Get("launchedExitCode") == null ? null : unchecked((int)(uint)(long)res["launchedExitCode"]!), (string?)res.Get("refused"));

    // One recorded run folder and the invocations of execute over it, the sweep child stood in for.
    static readonly Regex ClockText = new(@"""2026-01-01T\d\d:\d\d:\d\dZ""");
    static readonly Regex ReceiptIdText = new(@"""[0-9a-f]{16}""");

    static void ExecuteCase(PyDict c, bool together = false)
    {
        // together (item 35): the same rows, run by the groups that are ready together, give Python's bytes too
        Case($"sweep and derived rows{(together ? " (together)" : "")}: {S(c["name"])}", () =>
        {
            var savedFree = GroupRun.FreeGB;
            GroupRun.FreeGB = () => 1000;
            try { return ExecuteSteps(c, together); }
            finally { GroupRun.FreeGB = savedFree; }
        });
    }

    static string? ExecuteSteps(PyDict c, bool together)
    {
        {
            using var t = new Temp();
            BuildTimed(t, c["tree"]);
            int n = 1;
            foreach (var step in L(c["steps"]).Select(D))
            {
                n++;
                if (step["edits"] != null) ApplyState(t, step["edits"]);
                var plan = D(PyJson.LoadEvalFile(t.At("plan.json")));
                var programs = D(D(plan["toolIdentity"])["programs"]);
                string? raised = null;
                List<object?>? argv = null;
                PyDict? env = null;
                var measured = new List<object?>();
                int advanced = 0, children = 0, stops = 0;
                bool ran = false;
                var (_, stdout, _) = Clocked(() => Captured(() =>
                {
                    var ledger = new Ledger(t.Root, plan);
                    ledger.OpenInvocation("run", $"run-{n}", null);
                    var ex = new Executor(t.Root, plan, ledger, resume: false, budgetMinutes: step["budget"]) { ParentRunId = $"parent-{n}", Together = together };
                    ex.Preflight = D(Py.Copy(programs));
                    ex.MeasureProgram = pid =>
                    {
                        var now = new PyDict(D(programs[pid]));
                        if (ran && Ev.Eq(step["drift"], pid)) now["digest"] = "folder:" + new string('d', 64);   // it changed while the sweep ran
                        measured.Add(pid);
                        return now;
                    };
                    ex.RunJob = job =>
                    {
                        if (step["result"] == null) throw new InvalidOperationException("a sweep child was started where Python started none");
                        argv = job.Argv.Skip(2).Cast<object?>().ToList();
                        env = new PyDict((job.Env ?? new Dictionary<string, string>()).Select(kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)));
                        foreach (var f in L(step["wrote"]).Select(D)) t.Write(S(f["path"]), PyJson.Utf8(t.Unmask(Unpack(f["text"])!)));
                        ran = true;
                        return ResultOf(D(step["result"]));
                    };
                    try { EvaluateRun.Execute(ex, () => { advanced++; }); }
                    catch (ToolChanged tc) { raised = tc.Message.Replace(ControllerLabelHere, ControllerLabelPython); }
                    (children, stops) = (ex.Children, ex.DeadlineStops);
                    return 0;
                }));
                if (argv != null && argv.IndexOf("--deadline-seconds") is var at and >= 0) argv[at + 1] = "<seconds>";
                string Text(string rel) => MtimeText.Replace(t.Mask(Lines(t.At(rel)))!, "\"mtimeUtc\": \"<mtime>\"");
                var want = D(step["want"]);
                // together, the checks of a group settle in the order they end: the same rows, files and words, in
                // another order and under other clock readings, so those are compared by content
                string? Clockless(string? s) => s is null ? null : ReceiptIdText.Replace(ClockText.Replace(s, "\"<t>\""), "\"<id>\"");   // a receipt's id hashes its clock readings
                string? Rows(string? s) => !together || s is null ? s : string.Join("\n", Clockless(s)!.Split('\n').OrderBy(l => l, StringComparer.Ordinal));
                string? Doc(string? s) => !together || s is null ? s : PyJson.Canonical(PyJson.Loads(Clockless(s)!));
                // the ledger keeps the plan's order whichever way the checks ran (review of round 6, point 8)
                static string? EntryOrder(string? s) => s is null ? null : string.Join(" ", PyValue.Dict(PyValue.Dict(PyJson.Loads(s))["entries"]).Select(kv => kv.Key));
                object? Set(object? v) => together && v is List<object?> l ? l.OrderBy(x => PyJson.Dumps(x), StringComparer.Ordinal).ToList() : v;
                string? why = Same("raised", raised, (string?)step["raised"])
                              ?? SameJson("the sweep's command line", t.Mask(argv), step["argv"])
                              ?? SameJson("the sweep's environment", env, step["env"])
                              ?? SameJson("programs measured", Set(measured), Set(step["measured"]))
                              ?? Same("rows counted", advanced.ToString(), Ev.Str(step["advanced"]))
                              ?? Same("children", $"{children} {stops}", $"{Ev.Str(step["children"])} {Ev.Str(step["deadlineStops"])}")
                              ?? Same("printed", Rows(t.Mask(stdout)), Rows(S(step["stdout"])))
                              ?? Same("ledger.json", Doc(Text("ledger.json")), Doc(Unpack(want["ledger"])))
                              ?? Same("ledger order", EntryOrder(Text("ledger.json")), EntryOrder(Unpack(want["ledger"])))
                              ?? Same("journal.jsonl", Rows(Clockless(Text("journal.jsonl"))), Rows(Clockless(Unpack(want["journal"]))));
                if (why == null)
                {
                    var keys = Directory.GetFiles(t.At("receipts"), "*.json").Select(p => Path.GetFileNameWithoutExtension(p)).ToList();
                    why = Same("receipts written", string.Join(" ", PyOrder.SortedByCodePoint(keys)), string.Join(" ", PyOrder.SortedByCodePoint(D(want["receipts"]).Keys)));
                    foreach (var (key, text) in D(want["receipts"]))
                        why ??= Same($"receipt {key}", Doc(Text($"receipts/{key}.json")), Doc(Unpack(text)));
                    var files = Directory.GetFiles(t.Root, "*", SearchOption.AllDirectories).Select(p => PyOrder.Fwd(Path.GetRelativePath(t.Root, p)))
                        .Where(rel => !rel.StartsWith("receipts/", StringComparison.Ordinal));
                    why ??= Same("files", string.Join(" ", PyOrder.SortedByCodePoint(files)), string.Join(" ", Strings(want["files"])));
                }
                if (why != null) return $"step '{S(step["name"])}': {why}";
            }
            return null;
        }
    }

    // ---- the bundle stage, its three children stood in for

    static void BundleStageCases(List<object?> cases)
    {
        foreach (var c in cases.Select(D))
            Case($"bundle stage: {S(c["name"])}", () =>
            {
                using var t = new Temp();
                string run = t.At("run");
                t.Write("run/evaluation/disposition.json", PyJson.Utf8("{\"evaluation\": {\"claim\": \"findings\", \"complete\": false}, \"ledgerCounts\": {\"completed\": 3}}"));
                if (c["exists"] is true) Directory.CreateDirectory(t.At("run/bundle/evidence"));
                var entry = D(PyJson.Loads("{\"schema\": 1, \"id\": \"m\", \"inPlace\": {\"instance\": \"I:/i\", \"profile\": \"Default\", \"game\": \"G:/g\"}, \"selection\": {\"mods\": [\"S\"]}}"));
                if (c["modNames"] != null) entry["modNames"] = c["modNames"];
                var machine = c["machine"] as PyDict ?? D(PyJson.Loads("{\"readerCmd\": \"\\\"R:/reader.exe\\\" --stdio\"}"));
                var ctx = new RunContext(entry, machine, run);
                var started = new List<object?>();
                var exits = L(c["exits"]);
                var saved = ChildLaunch.RunJob;
                // the row's reader variable alone: its old name is out of the way for this call, and both come back after
                string[] readerNames = ["SKYWRIGHT_RECORD_READER_CMD", SkyWright.RunLog.RenamedEnvironment.Names["SKYWRIGHT_RECORD_READER_CMD"]];
                var before = readerNames.ToDictionary(n => n, Environment.GetEnvironmentVariable);
                Environment.SetEnvironmentVariable(readerNames[1], null);
                Environment.SetEnvironmentVariable(readerNames[0], (string?)c["envReader"]);
                string? refusal = null, deadlines = null;
                (PyDict? bound, List<string> outputs) got = (null, []);
                ChildLaunch.RunJob = (op, dir, deadline, job) =>
                {
                    if (deadline != null || op != "runcontrol-" + job.Id) deadlines = $"{op} was started with a deadline or under another name";
                    started.Add(new PyDict { ["op"] = job.Id, ["dir"] = t.Mask(dir), ["argv"] = t.Mask(job.Argv.Skip(1).Cast<object?>().ToList()), ["more"] = new List<object?>() });
                    if (job.Id == "bundle" && c["log"] != null) t.Write(Path.GetRelativePath(t.Root, PyPath.Join(dir, "bundle.txt")), PyJson.Utf8("$ bundle\n(exit 0, 1.0s)\n\n" + S(c["log"])));
                    object? code = exits[started.Count - 1];
                    return new ChildResult(job.Id, code == null ? null : (int)(long)code, 0.1, null, 1);
                };
                try { got = StageBundle.Bundle(ctx, new PyDict(), t.At("run/bundle-stage")); }
                catch (Refusal r) { refusal = t.Mask(r.Message); }
                finally
                {
                    ChildLaunch.RunJob = saved;
                    foreach (var (n, v) in before) Environment.SetEnvironmentVariable(n, v);
                }
                string instance = t.At("run/names-instance");
                object? listed = !Directory.Exists(instance) ? null
                    : PyOrder.SortedByCodePoint(Directory.GetFileSystemEntries(instance, "*", SearchOption.AllDirectories)
                        .Select(p => PyOrder.Fwd(Path.GetRelativePath(run, p)))).Cast<object?>().ToList();
                return deadlines ?? Same("refusal", refusal, (string?)c["refusal"])
                       ?? SameJson("children", started, c["started"])
                       ?? Same("bundle.json", t.Mask(Lines(t.At("run/bundle-stage/bundle.json"))), (string?)c["record"])
                       ?? SameJson("the names instance", listed, c["instance"])
                       ?? (refusal != null ? null
                           : SameJson("bound", got.bound, c["bound"]) ?? SameJson("outputs", t.Mask(got.outputs.Cast<object?>().ToList()), c["outputs"]));
            });
    }
}
