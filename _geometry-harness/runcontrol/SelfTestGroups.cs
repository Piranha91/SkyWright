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
        public readonly List<string> WaitingSeen = [];
    }

    static PyDict GroupCheck(string id) => new()
    {
        ["checkId"] = id, ["status"] = "planned", ["adapter"] = new PyDict { ["kind"] = "probe-emit", ["exe"] = id + "probe" },
    };

    // runs the groups (check ids) with stood-in children: `ms` how long each child runs, `exit` its code (default 0),
    // `throwAfter` a check whose own work raises once its child has returned, `need` its memory, `free` the memory free
    static (GroupProbe p, Exception? raised, string stdout) RunGroups(Temp t, string[][] groups, Dictionary<string, int> ms,
        Dictionary<string, int>? exit = null, string? throwAfter = null, Dictionary<string, double>? need = null, double free = 1000)
    {
        var p = new GroupProbe();
        var plan = new PyDict { ["options"] = new PyDict { ["harness"] = t.Root }, ["budgets"] = new PyDict(), ["arms"] = new List<object?>() };
        var ex = new Executor(t.Root, plan, null!, resume: false);
        ex.RunJob = job =>
        {
            lock (p.Lock) { p.InFlight++; p.MostInFlight = Math.Max(p.MostInFlight, p.InFlight); p.Started.Add(job.Id); }
            if (File.Exists(PyPath.Join(t.Root, GroupRun.WaitingFile)))
            {
                var doc = PyValue.Dict(PyJson.Loads(File.ReadAllText(PyPath.Join(t.Root, GroupRun.WaitingFile))));
                lock (p.Lock) p.WaitingSeen.AddRange(PyValue.Iter(doc["checks"]).Select(c => Ev.Str(PyValue.Dict(c)["checkId"])));
            }
            Thread.Sleep(ms[job.Id]);
            lock (p.Lock) { p.InFlight--; p.Ended.Add(job.Id); }
            return new ChildResult(job.Id, exit?.GetValueOrDefault(job.Id, 0) ?? 0, ms[job.Id] / 1000.0, null, 1);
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
            var res = ex.Launch(new ChildJob(id, ["stand-in", id]));
            Own();
            lock (p.Lock) p.Exit[id] = res.ExitCode;
            if (id == throwAfter) throw new ToolChanged($"the program of {id} changed while it ran.");
        }
        var saved = GroupRun.FreeGB;
        GroupRun.FreeGB = () => free;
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
        finally { GroupRun.FreeGB = saved; }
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

        Case("together: a check whose child fails leaves the others of its group running, and each keeps its own result", () =>
        {
            using var t = new Temp();
            var (p, raised, _) = RunGroups(t, groups, ms, exit: new() { ["c"] = 3 });
            if (raised is not null) return $"a probe's failure raised {raised.Message}; it is that check's row, not the scan's";
            if (p.Exit["c"] != 3 || p.Exit["b"] != 0 || p.Exit["d"] != 0 || !p.Exit.ContainsKey("e")) return $"results {string.Join(",", p.Exit.Select(kv => kv.Key + "=" + kv.Value))}";
            return p.MostInFlight == 3 ? null : "the group did not run together";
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
            var (p, raised, _) = RunGroups(t, groups, new(ms) { ["c"] = 30 }, throwAfter: "c", need: need, free: GroupRun.ReserveGB + 4);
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
    }
}
