using SkyWright.Engine;

namespace RunControl;

// Item 35: the checks that are ready together run together (GroupRun). Each case stands the checks' children in through
// the executor's RunJob seam and settles each check the way EvaluateRun does: runcontrol's own work under the gate, the
// child outside it. No probe runs here.
public static partial class SelfTestFinalize
{
    sealed class GroupProbe
    {
        public readonly object Lock = new();
        public int InFlight, MostInFlight, InGate, MostInGate;
        public readonly List<string> Started = [], Ended = [];
        public readonly Dictionary<string, int?> Exit = new(StringComparer.Ordinal);
        public readonly List<string> WaitingSeen = [], WaitingRaw = [];
        public readonly HashSet<string> Beside = [];
        public readonly Dictionary<string, bool> AloneAgain = new(StringComparer.Ordinal);
    }

    static PyDict GroupCheck(string id) => new()
    {
        ["checkId"] = id, ["status"] = "planned", ["adapter"] = new PyDict { ["kind"] = "probe-emit", ["exe"] = id + "probe" },
    };

    // runs the groups (check ids) with stood-in children: `ms` how long each child runs, `exit` its code (default 0),
    // `throwAfter` a check whose own work raises once its child has returned, `need` its memory, `free` the memory free
    // `exit` is a check's child's exit code on its first run, `again` on a run after (default 0); a positive code is a failure
    // by its exit code unless the check is in `refused`; `freeNow` the memory free at each reading (default: `free` always)
    static (GroupProbe p, Exception? raised, string stdout) RunGroups(Temp t, string[][] groups, Dictionary<string, int> ms,
        Dictionary<string, int>? exit = null, string[]? throwAfter = null, Dictionary<string, double>? need = null, double free = 1000,
        Dictionary<string, int>? again = null, string[]? refused = null, Func<double>? freeNow = null)
    {
        var p = new GroupProbe();
        var plan = new PyDict { ["options"] = new PyDict { ["harness"] = t.Root }, ["budgets"] = new PyDict(), ["arms"] = new List<object?>() };
        var ex = new Executor(t.Root, plan, null!, resume: false);
        ex.RunJob = job =>
        {
            int runs;
            lock (p.Lock)
            {
                p.InFlight++; p.MostInFlight = Math.Max(p.MostInFlight, p.InFlight); p.Started.Add(job.Id);
                runs = p.Started.Count(s => s == job.Id);
                if (runs > 1) p.AloneAgain[job.Id] = p.InFlight == 1 && p.Ended.Count(e => e != job.Id) == p.Started.Count(s => s != job.Id);
            }
            if (File.Exists(PyPath.Join(t.Root, GroupRun.WaitingFile)))
            {
                string raw = File.ReadAllText(PyPath.Join(t.Root, GroupRun.WaitingFile));
                var doc = PyValue.Dict(PyJson.Loads(raw));
                lock (p.Lock) { p.WaitingSeen.AddRange(PyValue.Iter(doc["checks"]).Select(c => Ev.Str(PyValue.Dict(c)["checkId"]))); p.WaitingRaw.Add(raw); }
            }
            Thread.Sleep(ms[job.Id]);
            lock (p.Lock)
            {
                p.InFlight--; p.Ended.Add(job.Id);
                if (runs == 1 && p.InFlight > 0) p.Beside.Add(job.Id);
            }
            int code = runs == 1 ? exit?.GetValueOrDefault(job.Id, 0) ?? 0 : again?.GetValueOrDefault(job.Id, 0) ?? 0;
            return new ChildResult(job.Id, code, ms[job.Id] / 1000.0, null, 1);
        };
        void Own()
        {
            lock (p.Lock) { p.InGate++; p.MostInGate = Math.Max(p.MostInGate, p.InGate); }
            Thread.Sleep(5);
            lock (p.Lock) p.InGate--;
        }
        void Settle(PyDict check)
        {
            string id = Ev.Str(check["checkId"]);
            Own();
            var job = new ChildJob(id, ["stand-in", id]);
            var res = ex.Launch(job, out bool beside);
            // the executor's own decision, as RunChild makes it
            res = ex.AgainAloneIfFailedBeside(job, res, beside, $"check {id}", PyPath.Join(t.Root, $"{id}.txt"),
                () => res.ExitCode > 0 && refused?.Contains(id) != true);
            Own();
            lock (p.Lock) p.Exit[id] = res.ExitCode;
            if (throwAfter?.Contains(id) == true) throw new ToolChanged($"the program of {id} changed while it ran.");
        }
        var saved = GroupRun.FreeGB;
        int savedMs = GroupRun.LookAgainMs;
        GroupRun.FreeGB = freeNow ?? (() => free);
        GroupRun.LookAgainMs = 20;
        Exception? raised = null;
        try
        {
            var (_, stdout, _) = Captured(() =>
            {
                try { GroupRun.Run(ex, groups.Select(g => g.Select(GroupCheck).ToList()).ToList(), Settle, c => need?.GetValueOrDefault(Ev.Str(c["checkId"]), 1) ?? 1); }
                catch (Exception e) { raised = e; }
                return 0;
            });
            return (p, raised, stdout);
        }
        finally { GroupRun.FreeGB = saved; GroupRun.LookAgainMs = savedMs; }
    }

    public static void RunGroups(Action<string, Func<string?>> @case)
    {
        Case = @case;
        var ms = new Dictionary<string, int> { ["a"] = 50, ["b"] = 400, ["c"] = 250, ["d"] = 300, ["e"] = 50 };
        string[][] groups = [["a"], ["b", "c", "d"], ["e"]];

        Case("together: the checks of a group run at the same time, each its own child, and the next group starts after them", () =>
        {
            using var t = new Temp();
            var (p, raised, _) = RunGroups(t, groups, ms);
            if (raised is not null) return $"raised {raised.Message}";
            if (p.MostInFlight != 3) return $"at most {p.MostInFlight} children ran at once; the group of three ran {(p.MostInFlight < 3 ? "partly one at a time" : "beside another group")}";
            if (p.MostInGate != 1) return $"runcontrol's own work of {p.MostInGate} checks ran at once; it takes turns";
            if (p.Started[0] != "a" || p.Started[^1] != "e" || p.Ended.IndexOf("e") != 4) return $"the groups did not run in turn: started {string.Join(",", p.Started)}, ended {string.Join(",", p.Ended)}";
            return p.Exit.Count == 5 && p.Exit.Values.All(e => e == 0) ? null : $"not every check got its own child's result: {string.Join(",", p.Exit.Select(kv => kv.Key + "=" + kv.Value))}";
        });

        Case("together: free memory at the group's start decides how many run; the rest wait, named in waiting.json and said", () =>
        {
            using var t = new Temp();
            // 4 GB reserve, 9 GB free: 5 GB for the group; b and c need 3 each, so c waits for b; d (6 GB) waits until it can run alone
            var need = new Dictionary<string, double> { ["b"] = 3, ["c"] = 3, ["d"] = 6 };
            var (p, raised, stdout) = RunGroups(t, groups, ms, need: need, free: GroupRun.ReserveGB + 5);
            if (raised is not null) return $"raised {raised.Message}";
            if (p.MostInFlight != 1) return $"{p.MostInFlight} children ran at once where memory allowed one";
            if (!string.Join(",", p.Started).StartsWith("a,b,c,d", StringComparison.Ordinal)) return $"started {string.Join(",", p.Started)}; the waiting ones go in their order";
            if (!p.WaitingSeen.Contains("c") || !p.WaitingSeen.Contains("d")) return $"waiting.json named {string.Join(",", p.WaitingSeen.Distinct())} while c and d waited";
            if (!stdout.Contains("waiting for memory: c needs about 3 GB") || !stdout.Contains("waiting for memory: d needs about 6 GB")) return $"the waits were not said: {stdout}";
            var left = PyValue.Dict(PyJson.Loads(File.ReadAllText(PyPath.Join(t.Root, GroupRun.WaitingFile))));
            return PyValue.Len(left["checks"]) == 0 ? null : "waiting.json still names a check once the scan's checks ended";
        });

        // waiting.json is what the scan page reads; no result rests on it, so whoever holds it open, the scan goes on
        const string HeldOpen = "waiting.json could not be updated because another program has it open, so the scan page may show an older wait; the scan goes on";
        foreach (var (reader, share) in new[] { ("a program that lets no one replace it", FileShare.Read), ("the scan page's own reader", FileShare.ReadWrite | FileShare.Delete) })
            Case($"together: waiting.json held open by {reader} during the whole scan does not end the scan", () =>
            {
                using var t = new Temp();
                string file = PyPath.Join(t.Root, GroupRun.WaitingFile);
                File.WriteAllText(file, "{\"schema\": 1, \"checks\": []}");
                using var held = new FileStream(file, FileMode.Open, FileAccess.Read, share);
                var need = new Dictionary<string, double> { ["b"] = 3, ["c"] = 3, ["d"] = 6 };
                var (p, raised, stdout) = RunGroups(t, groups, ms, need: need, free: GroupRun.ReserveGB + 5);
                if (raised is not null) return $"the scan ended: {raised.GetType().Name}: {raised.Message}";
                if (p.Exit.Count != 5 || p.Exit.Values.Any(e => e != 0)) return $"results {string.Join(",", p.Exit.Select(kv => kv.Key + "=" + kv.Value))}";
                int said = stdout.Split(HeldOpen).Length - 1;
                return share == FileShare.Read ? said == 1 ? null : $"the held file was said {said} time(s): {stdout}" : said <= 1 ? null : $"the held file was said {said} times";
            });

        Case("together: waiting.json held open for a moment is written once it is free, and nothing is said", () =>
        {
            using var t = new Temp();
            string file = PyPath.Join(t.Root, GroupRun.WaitingFile);
            File.WriteAllText(file, "{\"schema\": 1, \"checks\": [{\"checkId\": \"old\"}]}");
            var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = Task.Run(() => { Thread.Sleep(60); held.Dispose(); });
            var (_, raised, stdout) = RunGroups(t, groups, ms);
            release.Wait();
            if (raised is not null) return $"the scan ended: {raised.GetType().Name}: {raised.Message}";
            if (stdout.Contains(HeldOpen)) return "a file held for a moment was said as held";
            return File.ReadAllText(file).Contains("old") ? "the file still holds the old wait" : null;
        });

        Case("together: a check whose child fails leaves the others of its group running, and each keeps its own result", () =>
        {
            using var t = new Temp();
            // c fails beside b and d, and again on its own: the second failure is its result
            var (p, raised, _) = RunGroups(t, groups, ms, exit: new() { ["c"] = 3 }, again: new() { ["c"] = 3 });
            if (raised is not null) return $"a probe's failure raised {raised.Message}; it is that check's row, not the scan's";
            if (p.Exit["c"] != 3 || p.Exit["b"] != 0 || p.Exit["d"] != 0 || !p.Exit.ContainsKey("e")) return $"results {string.Join(",", p.Exit.Select(kv => kv.Key + "=" + kv.Value))}";
            return p.MostInFlight == 3 ? null : "the group did not run together";
        });

        Case("together: a check whose probe fails beside others runs once more on its own after them, and only that result counts", () =>
        {
            using var t = new Temp();
            var (p, raised, stdout) = RunGroups(t, groups, ms, exit: new() { ["c"] = 3 });
            if (raised is not null) return $"raised {raised.Message}";
            if (p.Started.Count(s => s == "c") != 2) return $"c ran {p.Started.Count(s => s == "c")} time(s): started {string.Join(",", p.Started)}";
            if (p.AloneAgain.GetValueOrDefault("c") != true) return $"c's second run was not on its own after b and d: started {string.Join(",", p.Started)}, ended {string.Join(",", p.Ended)}";
            if (p.Started.IndexOf("e") < p.Started.LastIndexOf("c")) return "the next group started before c's run on its own";
            if (p.Exit["c"] != 0) return $"c's first result ({p.Exit["c"]}) was recorded, not its run on its own";
            return stdout.Contains("check c failed while other checks ran beside it (exit 3); running it again on its own") ? null : $"the run again was not said: {stdout}";
        });

        Case("together: a failure with nothing beside it, a refusal and a stop are not run again", () =>
        {
            using var t = new Temp();
            // one at a time (memory for one): c's failure had nothing beside it
            var need = new Dictionary<string, double> { ["b"] = 3, ["c"] = 3, ["d"] = 3 };
            var (p, raised, _) = RunGroups(t, groups, ms, exit: new() { ["c"] = 3 }, need: need, free: GroupRun.ReserveGB + 3);
            if (raised is not null || p.Started.Count(s => s == "c") != 1 || p.Exit["c"] != 3) return $"alone: started {string.Join(",", p.Started)}, c={p.Exit["c"]}";
            using var t2 = new Temp();
            (p, raised, _) = RunGroups(t2, groups, ms, exit: new() { ["c"] = 3 }, refused: ["c"]);
            if (raised is not null || p.Started.Count(s => s == "c") != 1 || p.Exit["c"] != 3) return $"refused: started {string.Join(",", p.Started)}, c={p.Exit["c"]}";
            using var t3 = new Temp();
            (p, raised, _) = RunGroups(t3, groups, ms, exit: new() { ["c"] = -1 });
            return raised is null && p.Started.Count(s => s == "c") == 1 ? null : $"stopped: started {string.Join(",", p.Started)}";
        });

        Case("together: memory is read again at every start; a check waits while the memory free now does not cover it", () =>
        {
            using var t = new Temp();
            // plenty free when the group starts, then only 2 GB over the reserve: b, c, d (3 GB each) run one at a time
            int reads = 0;
            var need = new Dictionary<string, double> { ["b"] = 3, ["c"] = 3, ["d"] = 3 };
            var (p, raised, stdout) = RunGroups(t, [["b", "c", "d"]], ms, need: need,
                freeNow: () => Interlocked.Increment(ref reads) == 1 ? 100 : GroupRun.ReserveGB + 2);
            if (raised is not null) return $"raised {raised.Message}";
            if (p.MostInFlight != 1) return $"{p.MostInFlight} ran at once while the memory free now covered one";
            if (reads < 3) return $"free memory was read {reads} time(s); it is read at each start beside others";
            return stdout.Contains("waiting for memory: c needs about 3 GB") ? null : $"the wait was not said: {stdout}";
        });

        Case("together: free memory that cannot be read mid-group makes a check wait, said so, with no figure written", () =>
        {
            using var t = new Temp();
            int reads = 0;
            var need = new Dictionary<string, double> { ["b"] = 3, ["c"] = 3, ["d"] = 3 };
            var (p, raised, stdout) = RunGroups(t, [["b", "c", "d"]], ms, need: need,
                freeNow: () => Interlocked.Increment(ref reads) == 1 ? 100 : double.NaN);
            if (raised is not null) return $"raised {raised.Message}";
            if (p.MostInFlight != 1) return $"{p.MostInFlight} ran at once while free memory could not be read";
            if (!stdout.Contains("waiting for memory: c needs about 3 GB beside the checks running; free memory could not be read")) return $"the wait was not said as unread: {stdout}";
            if (stdout.Contains("0 GB are free")) return $"a figure was said for memory that could not be read: {stdout}";
            var withC = p.WaitingRaw.FirstOrDefault(r => r.Contains("\"c\""));
            return withC is not null && withC.Contains("\"freeGB\": null") ? null : $"waiting.json wrote {withC ?? "nothing for c"}";
        });

        Case("together: each further error in runcontrol's own work is said when it happens; the first stops the run", () =>
        {
            using var t = new Temp();
            // c (250 ms) raises first, then b (400 ms) while the run is stopping
            var (p, raised, stdout) = RunGroups(t, groups, ms, throwAfter: ["b", "c"]);
            if (raised is not ToolChanged tc || !tc.Message.Contains("of c ")) return $"raised {raised?.Message ?? "nothing"}; the first error is c's";
            return stdout.Contains("a further error while checks ran together: the program of b changed while it ran.") ? null : $"b's error was not said: {stdout}";
        });

        Case("together: a check stopped during its group (the modder's Stop on one check) leaves the others to end on their own", () =>
        {
            using var t = new Temp();
            // a probe ended from outside exits as a killed process does: Python's 4294967295
            var (p, raised, _) = RunGroups(t, groups, new(ms) { ["c"] = 30 }, exit: new() { ["c"] = -1 });
            if (raised is not null) return $"raised {raised.Message}";
            if (p.Ended.IndexOf("c") > p.Ended.IndexOf("b") || p.Ended.IndexOf("c") > p.Ended.IndexOf("d")) return $"ended {string.Join(",", p.Ended)}";
            return p.Exit["b"] == 0 && p.Exit["d"] == 0 && p.Exit["c"] == -1 && p.Exit.ContainsKey("e") ? null : $"results {string.Join(",", p.Exit.Select(kv => kv.Key + "=" + kv.Value))}";
        });

        Case("together: an error in runcontrol's own work starts nothing more, lets the running checks end, then stops the run with it", () =>
        {
            using var t = new Temp();
            var need = new Dictionary<string, double> { ["b"] = 2, ["c"] = 2, ["d"] = 2 };
            // c ends first and raises while b runs; d waits for memory and is never started; e's group never starts
            var (p, raised, _) = RunGroups(t, groups, new(ms) { ["c"] = 30 }, throwAfter: ["c"], need: need, free: GroupRun.ReserveGB + 4);
            if (raised is not ToolChanged) return $"raised {raised?.GetType().Name ?? "nothing"}; the run stops with the error itself";
            if (!p.Ended.Contains("b")) return "b, running beside c, was not let end";
            return p.Started.Contains("d") || p.Started.Contains("e") ? $"started {string.Join(",", p.Started)} after the error" : null;
        });

        Case("together: the groups are the engine's (ScanSchedule.Groups) over the plan's checks, the swept ones settled once", () =>
        {
            PyDict C(string id, params string[] pre) => new() { ["checkId"] = id, ["required"] = false, ["prerequisites"] = pre.Cast<object?>().ToList() };
            var plan = new PyDict { ["checks"] = new List<object?> { C("masters"), C("light", "masters"), C("census", "masters"), C("state", "census") } };
            var got = EvaluateRun.Grouped(plan).Select(g => string.Join("+", g.Select(c => Ev.Str(c["checkId"])))).ToList();
            return Same("groups", string.Join(" | ", got), "masters | light+census | state");
        });

        RunGroupsReal();
    }
}
