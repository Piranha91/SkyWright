using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkyWright.RunLog;

namespace Workbench;

/// <summary>One check as the Start page's channel draws it before any record exists: its id, its short name, whether it is
/// one of the sweep's checks, its probe, and why it is bypassed (does not apply here, switched off, or held back by the
/// registry), or null. Why: the bypass's reason in a sentence, for the row's tooltip (a held-back check's), or null.</summary>
internal sealed record PipePlanned(string Id, string Name, bool Sweep, string? Exe, string? Bypass, string? Why = null);

/// <summary>One run of a check on one load-order setup. State: waiting, running, done, failed, stopped, or na (the check
/// has nothing to measure on that setup). Fraction is set only from a probe's own counter with a total (never made up);
/// Count says that counter in words; Seconds is the run's time (so far, while running); Exe is the probe going now. End: on
/// a failed run, the scan's reason for it (<see cref="CheckEnds"/>), or null.</summary>
internal sealed record PipeRun(string State, double Seconds = 0, double? Fraction = null, string? Count = null, string? Exe = null, string? Pass = null, string? End = null, string? EndDetail = null)
{
    internal static readonly PipeRun Waiting = new("waiting");
    internal bool Settled => State is "done" or "na";
}

/// <summary>One check in the channel with its two runs (without the selected mods, with them). State: waiting, running,
/// done, failed, stopped, blocked (runcontrol refused it by design here, <see cref="ScanPipeline.RefusedByDesign"/>; any
/// other blocked(...) is failed) or bypass. Found is the number of clashes to review once the run's results are open;
/// Result is the run's own word when no count is known ("found something", "nothing found", "could not run here", or how
/// it ended without a result, <see cref="CheckEnd.Word"/>). Why is runcontrol's own sentence on a refused check, read from
/// its receipt (the sentence's one owner); null otherwise. End: how a failed check ended, in the page's own words.</summary>
internal sealed record PipeCheck(string Id, string Name, bool Sweep, string State, PipeRun Without, PipeRun With, string? Bypass, string? Result = null, int? Found = null,
    string? Why = null, CheckEnd? End = null)
{
    /// <summary>R1: of the open results' rows, those that are the checked mod's own issues (listed under "Everything") and
    /// those that could not be sorted: a check with none to review but some of these did find something.</summary>
    internal int Own { get; init; }
    internal int Unsorted { get; init; }
    /// <summary>V3-1: of the open results' rows, those the list holds inside another check's row (item 34): counted there.</summary>
    internal int Held { get; init; }
    /// <summary>Item 35: the check is ready but waits for memory beside the checks of its group that run (runcontrol's
    /// waiting.json); Why then says how much it needs and what was free.</summary>
    internal bool WaitsForMemory { get; init; }
    /// <summary>O4b-2: the check is done and its search is not finished (the scan's record of it holds what a continuation
    /// starts from): its word never says that nothing was found (<see cref="CheckStatusWords.NothingSoFar"/>).</summary>
    internal bool Unfinished { get; init; }
    /// <summary>O6-4: the check is done and its search had nowhere to look (the scan's record of its result says so): its
    /// word is <see cref="CheckStatusWords.NowhereToLook"/>, never that nothing was found or that the search is not finished.</summary>
    internal bool Nowhere { get; init; }
}

/// <summary>The whole scan as the channel draws it. Phase: ready, preparing, checking, collecting, done, stopped or failed.
/// PrepPart is the preparation step going now (0..3: reading the mods, setting up the load orders, checking they load,
/// planning), 4 once it is over. Done counts checks finished of Planned (bypassed ones are not planned).</summary>
internal sealed record PipeModel(string Phase, int PrepPart, string CollectState, IReadOnlyList<PipeCheck> Checks, int Done, int Planned,
    string? Current, double Seconds)
{
    internal static readonly string[] PrepWords = { "reading what your mods change", "setting up the load orders to compare", "checking that each load order loads", "planning the checks" };
    /// <summary>What the scan's plan says each setup is (its arm's provenance: "without-selection", "combined", or the arm's
    /// own role in words); null before the plan exists.</summary>
    internal string? WithoutSetup { get; init; }
    /// <summary>How long the step going now has run, from its start in the run's record; null when the run has no record yet.</summary>
    internal double? StepSeconds { get; init; }
    internal string? WithSetup { get; init; }
}

/// <summary>Turns a scan's own records into the channel: the pipeline's run record (its steps), each check's run record per
/// load-order setup (op <c>&lt;check&gt;__&lt;setup&gt;</c>, so two checks sharing a probe are told apart), the sweep's
/// records per probe (<c>&lt;probe&gt;-baseline</c>, <c>-candidate…</c>, <c>diff-&lt;probe&gt;-…</c>), the live probe's
/// counters, and the evaluation ledger, which is the run's verdict on each row once it is written.</summary>
internal static class ScanPipeline
{
    static readonly string[] Prep = { "census", "prepare", "scope", "plan" };

    /// <summary>The channel's order before a scan is planned: the registry's (the order the tiles use), the sweep's checks
    /// drawn as one block at the place of the first. Which checks a scan requires, and so the order it runs them in, is
    /// decided in its plan: once plan.json exists, <see cref="Read"/> draws that order (<see cref="SkyWright.Engine.ScanSchedule"/>,
    /// the rule runcontrol runs it by) from the first moment.</summary>
    internal static List<Launcher.RegistryCheck> RegistryOrder(IReadOnlyList<Launcher.RegistryCheck> reg)
    {
        // item 36: top to bottom in the order of the checks' groups (ScanSchedule.Groups: the checks ready together, the
        // order a runner that runs a group together keeps), the sweep as one block
        var order = SkyWright.Engine.ScanSchedule.Groups(Scheduled(reg)).SelectMany(g => g).Select(i => reg[i]).ToList();
        var sweep = order.Where(c => c.Kind == "ordersweep-probe").ToList();
        if (sweep.Count == 0) return order;
        int at = order.FindIndex(c => c.Kind == "ordersweep-probe");
        order.RemoveAll(c => c.Kind == "ordersweep-probe");
        order.InsertRange(at, sweep);
        return order;
    }

    /// <summary>The registry's checks as the schedule reads them, with the registry's own required flag. A held-back check
    /// switched on is required in its scan's plan, so inside its group it may run earlier than drawn here; its group, which
    /// is all the comb shows of when it runs, is the same.</summary>
    static List<SkyWright.Engine.ScheduledCheck> Scheduled(IReadOnlyList<Launcher.RegistryCheck> reg) =>
        reg.Select(c => new SkyWright.Engine.ScheduledCheck(c.Id, c.Required, c.Prerequisites ?? Array.Empty<string>())).ToList();

    /// <summary>Each check's group: the checks that are ready together (<see cref="SkyWright.Engine.ScanSchedule.Groups"/>),
    /// numbered in run order; the comb draws one group as one stretch of its spine (item 36).</summary>
    internal static Dictionary<string, int> GroupOf(IReadOnlyList<Launcher.RegistryCheck> reg)
    {
        var groups = SkyWright.Engine.ScanSchedule.Groups(Scheduled(reg));
        var of = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int g = 0; g < groups.Count; g++) foreach (int i in groups[g]) of[reg[i].Id] = g;
        return of;
    }

    /// <summary>The checks in the order given (the registry's), the same before, during and after a scan (correction 11):
    /// the order a scan reaches them in moved held-back rows to the end once it started, and the sweep's lanes. The sweep's
    /// checks stay one block, at the place of the first of them, in the registry's order too.</summary>
    static List<PipePlanned> InFileOrder(IReadOnlyList<PipePlanned> plan)
    {
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in plan) if (!rank.ContainsKey(p.Id)) rank[p.Id] = rank.Count;
        var lanes = plan.Where(p => p.Sweep).ToList();
        int block = lanes.Count == 0 ? 0 : lanes.Min(p => rank[p.Id]);
        var units = plan.Where(p => !p.Sweep).Select(p => (Rank: rank[p.Id], Checks: (IEnumerable<PipePlanned>)new[] { p })).ToList();
        if (lanes.Count > 0) units.Add((block, lanes));
        return units.OrderBy(u => u.Rank).SelectMany(u => u.Checks).ToList();
    }

    /// <summary>How full a check's tube is (0..1) and how much of it after the level shows the working stripes. The tube is
    /// shared by the runs that exist: a setup the check has nothing to measure on ("na") takes no part of it, so a check
    /// measured on one setup fills its whole tube from that run alone and its level agrees with its counter's words.</summary>
    internal static (double Level, double Working) Fill(PipeCheck c)
    {
        if (c.State == "done") return (1, 0);
        var runs = new[] { c.Without, c.With }.Where(r => r.State != "na").ToList();
        if (runs.Count == 0) return (0, 0);
        double share = 1.0 / runs.Count;
        double level = runs.Sum(r => r.Settled ? share : r.Fraction is { } f ? share * f : 0);
        bool working = runs.Any(r => r.State == "running" && r.Fraction is null);
        return (level, working ? share : 0);
    }

    /// <summary>A check's name on its tube: its title (<see cref="ProbeNames.Title"/>), the same everywhere the app names it;
    /// a check with no title, its id in words without the family.</summary>
    internal static string ShortName(string id)
    {
        var n = ProbeNames.Of(id);
        if (ProbeNames.Title(id) is not null) return n;
        int c = n.IndexOf(": ", StringComparison.Ordinal);
        return c < 0 ? n : n[(c + 2)..];
    }

    /// <summary>The channel before a scan, or for a scan with no record yet: every planned check waiting.</summary>
    internal static PipeModel Ready(IReadOnlyList<PipePlanned> plan) =>
        new("ready", 0, "waiting", plan.Select(p => new PipeCheck(p.Id, p.Name, p.Sweep, p.Bypass is null ? "waiting" : "bypass", PipeRun.Waiting, PipeRun.Waiting, p.Bypass, Why: p.Why)).ToList(),
            0, plan.Count(p => p.Bypass is null), null, 0);

    /// <summary>Read the scan whose run folder is <paramref name="runDir"/> (its <c>run</c> folder: <c>runlog</c> and
    /// <c>evaluation</c>). <paramref name="ended"/>: the scan's program has exited; <paramref name="stopped"/>: the modder
    /// stopped it. <paramref name="found"/>: clashes to review per check, from the scan's results when they are open.
    /// <paramref name="stoppedChecks"/>: the checks the modder stopped on their own while the scan went on.</summary>
    internal static PipeModel Read(string runDir, IReadOnlyList<PipePlanned> plan, DateTimeOffset now, bool ended, bool stopped,
        IReadOnlyDictionary<string, int>? found = null, IReadOnlyCollection<string>? stoppedChecks = null)
    {
        Forget(runDir);
        var store = Path.Combine(runDir, "runlog");
        var active = ReadDir(Path.Combine(store, "active")).ToList();
        var history = Cached(Path.Combine(store, "history.jsonl"), p => ProbeRuns.History(p).ToList());
        // a record in history is final; an active snapshot of the same run is older
        var finished = history.Select(r => r.RunId).ToHashSet(StringComparer.Ordinal);
        var all = history.Concat(active.Where(r => !finished.Contains(r.RunId))).ToList();
        var ledger = Cached(Path.Combine(runDir, "evaluation", "ledger.json"), Ledger);
        var memoryWaits = ended ? new Dictionary<string, string>() : Cached(Path.Combine(runDir, "evaluation", "waiting.json"), MemoryWaits);
        var pf = Cached(Path.Combine(runDir, "evaluation", "plan.json"), ReadPlan);
        var arms = pf.Arms;
        bool Base(string arm) => pf.BaselineArms.Contains(arm);
        // the sweep's passes per lane with the selected mods, from its own plan record: its candidates stage counts the
        // probe-arms (a run, its reverse when there is one, and the comparison) of all its probes
        var sweepPlan = all.Where(r => r.Op == "ordersweep-plan").OrderByDescending(r => r.StartedUtc).FirstOrDefault();
        int? passes = sweepPlan?.Stages.LastOrDefault(s => s.Id == "candidates")?.Total is { } armsTotal && sweepPlan.Stages.LastOrDefault(s => s.Id == "baseline")?.Total is { } lanesTotal and > 0
            ? (int)Math.Max(1, armsTotal / lanesTotal) : null;
        var probes = plan.Select(p => p.Exe).OfType<string>().Append("conflictdiff").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var pipe = all.Where(r => r.Op == "runcontrol-run").OrderByDescending(r => r.StartedUtc).FirstOrDefault();
        var (stage, stageAt) = pipe is null ? (null, null) : ProbeRuns.StageNote(pipe);
        bool live = !ended;
        double seconds = pipe is null ? 0 : pipe.EndedUtc is { } e ? (e - pipe.StartedUtc).TotalSeconds : (now - pipe.StartedUtc).TotalSeconds;
        int prepIdx = stage is null ? 0 : Array.IndexOf(Prep, stage) is var i and >= 0 ? i : 4;
        // how long the step going now has run, from its own start in the run's record (the run's start before the first step)
        double? stepSeconds = pipe is null ? null : Math.Max(0, ((pipe.EndedUtc ?? now) - (stageAt ?? pipe.StartedUtc)).TotalSeconds);
        bool collecting = stage is "scenes" or "records" or "bundle";

        // the run's own probe starts right after it; checks that run together start together, so a check's own probe is the
        // one read. conflictdiff's record does not say whose results it compares, so it is read only while no other check's
        // program is running; otherwise the bar shows no level rather than another check's
        // a program is running while its record is open and its process is alive: a probe killed or crashed leaves its
        // record open, and must neither hold the comparison's level shut nor show a level that no longer moves
        var alive = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Live(RunRecord r) => r.EndedUtc is null && (alive.TryGetValue(r.RunId, out var a) ? a : alive[r.RunId] = ProbeRuns.Alive(r));
        int openPrograms = all.Count(r => r.ParentRunId is null && probes.Contains(r.Op) && r.Op != "conflictdiff" && Live(r));
        RunRecord? LiveProbe(DateTimeOffset since, string? exe) => all.Where(r => r.ParentRunId is null && probes.Contains(r.Op) && r.StartedUtc >= since && Live(r)
                                                                       && (exe is null ? r.Op != "conflictdiff" || openPrograms <= 1
                                                                           : string.Equals(r.Op, exe, StringComparison.OrdinalIgnoreCase) || r.Op == "conflictdiff" && openPrograms <= 1))
                                                                .OrderBy(r => r.StartedUtc).FirstOrDefault();
        PipeRun Running(RunRecord child, string? pass, string? exe)
        {
            var probe = LiveProbe(child.StartedUtc, exe);
            var st = probe is null ? null : probe.Stages.LastOrDefault(s => s.Id == probe.Stage) ?? probe.Stages.LastOrDefault();
            // a level only from a counter with a total, and not the plugin read every probe starts with (it shows full while
            // the probe goes on working), and not a one-of-one stage (overlapprobe's "1 of 1 artifacts" is a step, not a level)
            bool real = st is { Total: > 1 } && !string.Equals(st.Unit, "plugins", StringComparison.OrdinalIgnoreCase);
            return new PipeRun(stopped || ended ? "stopped" : "running", (now - child.StartedUtc).TotalSeconds,
                real ? Math.Clamp((double)st!.Processed / st.Total!.Value, 0, 1) : null,
                real ? $"{st!.Processed.ToString("N0", CultureInfo.InvariantCulture)} of {st.Total!.Value.ToString("N0", CultureInfo.InvariantCulture)} {st.Unit}" : null,
                probe?.Op, pass);
        }
        // parts: the runs one setup takes (null: the records do not say yet, so a pause between runs is waiting, not done)
        // what a sweep's run does is runcontrol's to say (OrderSweep names each in its plan record, correction 9); a run it
        // has not named (an older runcontrol, another probe's turn) is said by its count
        var sweepStep = sweepPlan?.Stages.LastOrDefault(s => s.Id == "candidates");
        PipeRun FromRecords(IReadOnlyList<RunRecord> recs, int? parts, string? lane = null, string? exe = null)
        {
            if (recs.Count == 0) return PipeRun.Waiting;
            var open = recs.FirstOrDefault(r => r.EndedUtc is null);
            int closed = recs.Count(r => r.EndedUtc is not null);
            string? pass = parts > 1
                ? sweepStep is { Step: { } st } && lane is not null && string.Equals(sweepStep.StepFor, lane, StringComparison.OrdinalIgnoreCase) ? st
                  : $"run {Math.Min(parts.Value, closed + 1)} of {parts.Value}"
                : null;
            // an open record whose process is gone: once the scan has ended, it was ended with the scan (runcontrol runs each
            // check in a job object that ends it with the scan, ChildRunner.cs); while the scan still runs, it crashed
            if (open is not null && !stopped && (ended || !ProbeRuns.Alive(open)))
                return new PipeRun("failed", recs.Where(r => r.EndedUtc is not null).Sum(r => r.WallSeconds), End: ended ? CheckEnds.ScanEnded : CheckEnds.Crashed);
            if (open is not null) return Running(open, pass, exe ?? lane) with { Seconds = recs.Where(r => r.EndedUtc is not null).Sum(r => r.WallSeconds) + (now - open.StartedUtc).TotalSeconds };
            double wall = recs.Sum(r => r.WallSeconds);
            if (recs.Any(r => r.Outcome is not (RunOutcome.Ok or RunOutcome.Unknown))) return new PipeRun("failed", wall, End: "failed");
            if (parts is null) return new PipeRun(ended ? "stopped" : "waiting", wall);
            if (closed < parts) return new PipeRun(ended ? "stopped" : "running", wall, Pass: pass);
            return new PipeRun("done", wall);
        }
        // the ledger's verdict on a setup, when it has one: it accepts what a probe's raw exit may not (scopeprobe exits 1 on
        // a setup that does not load the selected plugins, which is that setup's answer)
        PipeRun Judge(PipeRun fromRecords, IReadOnlyList<Row> rows)
        {
            if (rows.Count == 0) return fromRecords;
            // a row the ledger marks running is settled by the records: the sweep marks all its rows running at once, while
            // its probes take turns
            if (rows.Any(r => r.Status == "running")) return fromRecords;
            if (rows.All(r => r.Status is "not-applicable" or "skipped-user" or "not-opted-in" or "held-back" or "excluded")) return new PipeRun("na");
            // runcontrol refused it by design on this setup: it has nothing to compare here, which is not a failure of the
            // check; any other blocked(...) is a failure and falls through to "failed"
            if (rows.All(r => RefusedByDesign(r.Status) || r.Status is "not-applicable" or "skipped-user" or "not-opted-in" or "held-back" or "excluded")) return new PipeRun("blocked", fromRecords.Seconds);
            if (rows.All(r => r.Status is "completed" or "reused" or "not-applicable")) return fromRecords with { State = "done", Fraction = null, Count = null, Pass = null };
            // the scan's own reason: a row's status that is neither a result nor a refusal, the one where the trouble began
            var bad = rows.Where(r => r.Status is not ("completed" or "reused" or "not-applicable" or "skipped-user" or "not-opted-in" or "held-back" or "excluded") && !RefusedByDesign(r.Status))
                          .OrderBy(r => CheckEnds.Rank(r.Status)).ThenBy(r => r.Part is null or "arm" ? 0 : 1).FirstOrDefault();
            return fromRecords with { State = "failed", End = bad?.Status ?? fromRecords.End, EndDetail = bad is null ? fromRecords.EndDetail : bad.Detail };
        }

        var checks = new List<PipeCheck>();
        var reasons = new Dictionary<string, (string Reason, string? Detail, string? Side)>(StringComparer.Ordinal);
        foreach (var p in InFileOrder(plan))
        {
            if (p.Bypass is not null) { checks.Add(new PipeCheck(p.Id, p.Name, p.Sweep, "bypass", PipeRun.Waiting, PipeRun.Waiting, p.Bypass, Why: p.Why)); continue; }
            var rows = ledger.Where(r => r.Check == p.Id).ToList();
            PipeRun without, with;
            if (p.Sweep && p.Exe is { } exe)
            {
                // a retried sweep: only its last attempt's records (those from its latest plan record on)
                var since = sweepPlan?.StartedUtc ?? DateTimeOffset.MinValue;
                var b = all.Where(r => r.Op == exe + "-baseline" && r.StartedUtc >= since).OrderBy(r => r.StartedUtc).ToList();
                var c = all.Where(r => r.StartedUtc >= since && (r.Op.StartsWith(exe + "-candidate", StringComparison.Ordinal) || r.Op.StartsWith("diff-" + exe + "-", StringComparison.Ordinal))).OrderBy(r => r.StartedUtc).ToList();
                without = Judge(FromRecords(b, 1, exe: exe), rows.Where(r => Base(r.Arm)).ToList());
                with = Judge(FromRecords(c, passes, exe), rows.Where(r => !Base(r.Arm)).ToList());
            }
            else
            {
                bool BaseOp(RunRecord r) => r.Op.StartsWith(p.Id + "__", StringComparison.Ordinal) && Base(r.Op[(p.Id.Length + 2)..]);
                var b = all.Where(BaseOp).OrderBy(r => r.StartedUtc).ToList();
                var c = all.Where(r => r.Op.StartsWith(p.Id + "__", StringComparison.Ordinal) && !BaseOp(r)).OrderBy(r => r.StartedUtc).ToList();
                without = Judge(FromRecords(b.TakeLast(1).ToList(), 1, exe: p.Exe), rows.Where(r => Base(r.Arm)).ToList());
                with = Judge(FromRecords(c.TakeLast(1).ToList(), 1, exe: p.Exe), rows.Where(r => !Base(r.Arm)).ToList());
            }
            // a setup the plan gives nothing to measure (lighting is measured only with the selected mods)
            if (arms.TryGetValue(p.Id, out var planned))
            {
                if (!planned.Any(Base) && without.State == "waiting") without = new PipeRun("na");
                if (!planned.Any(a => !Base(a)) && with.State == "waiting") with = new PipeRun("na");
            }
            bool Over(PipeRun r) => r.Settled || r.State == "blocked";
            string state = without.State == "failed" || with.State == "failed" ? "failed"
                : without.State == "running" || with.State == "running" ? "running"
                : (without.State == "blocked" || with.State == "blocked") && Over(without) && Over(with) ? "blocked"
                : without.Settled && with.Settled ? "done"
                : without.State == "stopped" || with.State == "stopped" ? "stopped"
                // one setup done and the other not begun (the sweep runs every baseline first): waiting, half full
                : "waiting";
            // a check the modder stopped ("Stop this check") and that did not end on its own first: its killed run leaves a
            // record whose process is gone, which is not a crash
            if (stoppedChecks?.Contains(p.Id, StringComparer.OrdinalIgnoreCase) == true && state is not ("done" or "blocked"))
            {
                state = "stopped";
                if (without.State is "failed" or "running") without = new PipeRun("stopped", without.Seconds);
                if (with.State is "failed" or "running") with = new PipeRun("stopped", with.Seconds);
            }
            // the scan has ended on its own and this check never got its result: a check left waiting was never started, one
            // whose runs stopped with the scan (not by the modder) was cut off; both are said, never left out
            bool mine = stoppedChecks?.Contains(p.Id, StringComparer.OrdinalIgnoreCase) == true;
            string? endReason = null;
            if (ended && !stopped && !mine && state is "waiting" or "stopped")
                (state, endReason) = ("failed", state == "waiting" && without.State is "waiting" or "na" && with.State is "waiting" or "na" ? CheckEnds.NotReached : CheckEnds.ScanEnded);
            // why runcontrol refused it: the receipt's own sentence (runcontrol owns it; it is read, never copied here), only
            // for a refusal by design; a failure's note is the log's, not the page's
            string? why = state == "blocked" ? rows.Where(r => RefusedByDesign(r.Status) && r.ReceiptPath is not null)
                .Select(r => Cached(Path.Combine(runDir, "evaluation", r.ReceiptPath!), ReceiptNote)).FirstOrDefault(n => n.Length > 0) : null;
            // lighting's refusal also covers a plugin header that cannot be read: that is a failure, said in its own sentence
            string? unreadable = CheckEnds.UnreadableHeader(why);
            if (unreadable is not null) (state, why, endReason) = ("failed", null, rows.First(r => RefusedByDesign(r.Status)).Status);
            CheckEnd? end = null;
            if (state == "failed")
            {
                // the reason where the trouble began: a setup's own reason before one that only lacks the other setup's result
                // and which of the two load orders that reason is on: the one without the ticked mods (picked first on an
                // equal rank) or the one with them, from the row itself
                string? endDetail = null, side = null;
                if (endReason is null)
                {
                    var from = new[] { without, with }.Where(r => r.End is not null).OrderBy(r => CheckEnds.Rank(r.End!)).FirstOrDefault();
                    (endReason, endDetail) = (from?.End ?? "failed", from?.EndDetail);
                    side = from is null ? null : ReferenceEquals(from, without) ? CheckEnds.Without : CheckEnds.With;
                }
                reasons[p.Id] = (endReason, endDetail, side);
                end = CheckEnds.For(endReason, p.Name, unreadable, endDetail, side: side);
            }
            // the result says what the tube says: a refusal reads "could not run here" also beside a setup that completed
            var counted = state == "done" ? Result(rows, r => r.ReceiptPath is null ? CheckCoverage.NoReceipt : Cached(Path.Combine(runDir, "evaluation", r.ReceiptPath), CheckCoverage.FromReceipt)) : default;
            // done, with a search that is not finished: without the open results' count the run's word claims nothing found
            bool unfinished = state == "done" && rows.Any(r => r.Unfinished);
            // done, with a search that had nowhere to look (O6-4): ended, with nothing to continue, and it says so
            bool nowhere = state == "done" && p.Id == OcclusionRows.CheckId && rows.Any(r => r.ReceiptPath is not null
                && Cached(Path.Combine(runDir, "evaluation", r.ReceiptPath), SearchEndOf).Nowhere);
            string? result = state switch { "failed" => end!.Word, "blocked" => "could not run here",
                "done" => nowhere && counted.Word == "nothing found" ? CheckStatusWords.NowhereToLook
                    : unfinished && counted.Word == "nothing found" ? CheckStatusWords.SearchNotFinished : counted.Word, _ => null };
            if (counted.Unread is { } unreadWhy) why = unreadWhy;   // R35: said in the tube's tooltip
            // continued, and the continuation stopped with the earlier results kept: they are the result, and the row says so
            else if (state == "done" && rows.Any(r => r.StoppedKept)) why = OcclusionRows.StoppedKept(p.Name);
            // ready, and waiting for memory beside the checks of its group that run (item 35): said, never a silent wait
            bool memoryWait = state == "waiting" && memoryWaits.ContainsKey(p.Id);
            if (memoryWait) why = memoryWaits[p.Id];
            checks.Add(new PipeCheck(p.Id, p.Name, p.Sweep, state, without, with, null, result, state == "done" && found is not null && found.TryGetValue(p.Id, out var n) ? n : null, why, end)
                { WaitsForMemory = memoryWait, Unfinished = unfinished, Nowhere = nowhere });
        }
        // a check blocked on an earlier one: its sentence says how that one ended here (switched off, stopped, without a
        // result), read from the earlier check's own state once every check has one
        for (int k = 0; k < checks.Count; k++)
        {
            var c = checks[k];
            if (c.End?.Kind != "prerequisite" || !reasons.TryGetValue(c.Id, out var why) || CheckEnds.First(why.Reason) is not { } pre) continue;
            var earlier = checks.FirstOrDefault(x => x.Id == pre);
            string? firstState = earlier is null ? null
                : earlier.State == "bypass" ? "off"
                : earlier.State == "stopped" ? "stopped"
                : earlier.State is "failed" or "blocked" ? "failed" : null;
            if (firstState is not null) checks[k] = c with { End = CheckEnds.For(why.Reason, c.Name, null, why.Detail, firstState, why.Side) };
        }
        int doneCount = checks.Count(c => c.State is "done" or "failed" or "blocked" || c.State == "stopped" && stoppedChecks?.Contains(c.Id, StringComparer.OrdinalIgnoreCase) == true);
        int planned2 = checks.Count(c => c.State != "bypass");
        var current = checks.FirstOrDefault(c => c.State == "running")?.Name;
        bool allDone = doneCount == planned2;
        string phase = ended
            ? (stopped ? "stopped" : allDone && pipe?.EndedUtc is not null && pipe.Outcome == RunOutcome.Ok ? "done" : allDone && pipe?.Outcome == RunOutcome.Ok ? "done" : "failed")
            : pipe is null || prepIdx < 4 ? "preparing" : collecting ? "collecting" : "checking";
        if (ended && stopped) checks = checks.Select(c => c.State == "running" ? c with { State = "stopped" } : c).ToList();
        string collect = phase == "done" ? "done" : collecting ? (ended ? "stopped" : "running") : "waiting";
        return new PipeModel(phase, phase is "done" || prepIdx >= 4 ? 4 : prepIdx, collect, checks, doneCount, planned2, current, Math.Max(0, seconds))
            { WithoutSetup = pf.WithoutSetup, WithSetup = pf.WithSetup, StepSeconds = stepSeconds };
    }

    /// <summary>The run's word on a finished check, from its ledger rows with the selected mods: "found something" when a
    /// row found something; "nothing compared" when every row with them that found nothing read records but compared no field
    /// (<see cref="CheckCoverage"/>, B21); else "nothing found". Read only for a check whose state is done (a refused or failed
    /// check's result follows its state).</summary>
    /// R35: "nothing found" only on counts that were read; a receipt that could not be read gives
    /// <see cref="CheckCoverage.CountsUnread"/> and its sentence.
    static (string? Word, string? Unread) Result(IReadOnlyList<Row> rows, Func<Row, CheckCoverage.ReceiptCoverage> coverage)
    {
        if (rows.Count == 0) return (null, null);
        if (rows.Any(r => r.Arm != "baseline" && r.Detector == "finding")) return ("found something", null);
        var on = rows.Where(r => r.Arm != "baseline" && r.Detector == "no-finding").Select(coverage).ToList();
        if (on.FirstOrDefault(c => c.Unread is not null) is { } unread) return (CheckCoverage.CountsUnread, unread.Unread);
        return (on.Count > 0 && on.All(c => c.NothingWhy is not null) ? CheckCoverage.NothingCompared : "nothing found", null);
    }

    /// <summary>A ledger status runcontrol gives a check it refused to start (<c>blocked(…)</c>).</summary>
    static bool Blocked(string status) => status.StartsWith("blocked(", StringComparison.Ordinal);

    /// <summary>The block reasons that are a refusal by design: the check has nothing to compare on this load order, which
    /// is that check's answer here, not a failure. runcontrol owns each reason and writes it (lighting-arrangements:
    /// <c>_geometry-harness/runcontrol/LightingArrangements.cs</c>, <c>Fill</c>); its ledger and receipt carry no field that
    /// tells a refusal from a failure, so this is the one list of them. Every other blocked(...) (a failed prerequisite, a
    /// missing program, no target, uncontained, a missing payload, a changed input, an unreadable census) is a failure, said
    /// in its own sentence (<see cref="CheckEnds"/>).</summary>
    static readonly string[] Refusals = { "lighting-arrangements" };

    /// <summary>A ledger status that is one of runcontrol's refusals by design (<see cref="Refusals"/>).</summary>
    internal static bool RefusedByDesign(string status) => Blocked(status) && status.EndsWith(')') && Refusals.Contains(status["blocked(".Length..^1], StringComparer.Ordinal);

    /// <summary>runcontrol's waiting.json: each check waiting for memory, with the sentence its tooltip says. None when the
    /// file is absent or unreadable (it is rewritten whole while the scan runs).</summary>
    internal static Dictionary<string, string> MemoryWaits(string path)
    {
        var waits = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return waits;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            foreach (var c in d.RootElement.GetProperty("checks").EnumerateArray())
                waits[c.GetProperty("checkId").GetString()!] = c.TryGetProperty("freeGB", out var free) && free.ValueKind == JsonValueKind.Number
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"Waiting for memory: it needs about {c.GetProperty("needGB").GetDouble():0.#} GB beside the checks running and starts when that is free ({free.GetDouble():0.#} GB free now).")
                    // runcontrol could not read free memory just now, so it names no figure
                    : string.Create(CultureInfo.InvariantCulture,
                        $"Waiting for memory: it needs about {c.GetProperty("needGB").GetDouble():0.#} GB beside the checks running, and free memory could not be read just now, so it waits until it can be or the others end.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return waits;
    }

    /// <summary>A receipt's own sentence on its result (<c>result.note</c>), or "" when it has none.</summary>
    static string ReceiptNote(string path)
    {
        if (!File.Exists(path)) return "";
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            return d.RootElement.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()!.Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>What a receipt says of how its search ended. Nowhere: the search had nowhere to look (runcontrol's
    /// <c>occlusionNowhere</c>, which it writes on the receipt of the search for wrongly hidden objects when the ticked
    /// mods place nothing outdoors; it keeps nothing to continue from for such a result).</summary>
    sealed record SearchEnd(bool Nowhere);

    static SearchEnd SearchEndOf(string path)
    {
        if (!File.Exists(path)) return new(false);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            return new(d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("occlusionNowhere", out var n) && n.ValueKind == JsonValueKind.True);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(false); }
    }

    /// <summary>StoppedKept: the scan recorded that this row's check was continued and the continuation stopped before it
    /// had its earlier results back, which are still the row's result (runcontrol's <c>occlusionStopped</c>, Executor.Finish).
    /// Unfinished: the scan recorded what a continuation of this row's search starts from (runcontrol's
    /// <c>occlusionContinuation</c>, which it writes only for a search that is not finished).</summary>
    sealed record Row(string Check, string Arm, string? Part, string Status, string? Detector, string? ReceiptPath = null, string? Detail = null, bool StoppedKept = false,
        bool Unfinished = false);

    static List<Row> Ledger(string path)
    {
        var rows = new List<Row>();
        if (!File.Exists(path)) return rows;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            var e = d.RootElement.TryGetProperty("entries", out var x) ? x : d.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return rows;
            static string? S(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Object && S(p.Value, "checkId") is { } c && S(p.Value, "armId") is { } a)
                    rows.Add(new Row(c, a, S(p.Value, "part"), S(p.Value, "status") ?? "", S(p.Value, "detector"), S(p.Value, "receiptPath"), S(p.Value, "detail"),
                        p.Value.TryGetProperty("occlusionStopped", out var stop) && stop.ValueKind == JsonValueKind.Object,
                        p.Value.TryGetProperty("occlusionContinuation", out var go) && go.ValueKind == JsonValueKind.Object));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }   // being rewritten: read next tick
        return rows;
    }

    /// <summary>What the channel reads from plan.json: the setups the plan measures each check on (arms whose plan status
    /// is planned), the arms that are the setup without the selected mods (kind baseline), what each setup is in the plan's
    /// own words, the sweep's probes in its order, and the checks' ids in the order the scan runs them
    /// (<see cref="SkyWright.Engine.ScanSchedule"/>). Before the plan exists: nothing, and the arm "baseline".</summary>
    sealed record PlanRead(Dictionary<string, HashSet<string>> Arms, HashSet<string> BaselineArms, IReadOnlyList<string> SweepProbes, string? WithoutSetup, string? WithSetup,
        IReadOnlyList<string> Schedule);

    static PlanRead ReadPlan(string path)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var baseArms = new HashSet<string>(StringComparer.Ordinal);
        var sweep = new List<string>();
        string? without = null, with = null;
        var scheduled = new List<SkyWright.Engine.ScheduledCheck>();
        IReadOnlyList<string> order = Array.Empty<string>();
        PlanRead Done() => new(map, baseArms.Count > 0 ? baseArms : new HashSet<string>(StringComparer.Ordinal) { "baseline" }, sweep, without, with, order);
        if (!File.Exists(path)) return Done();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var d = JsonDocument.Parse(fs);
            static string? S(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (d.RootElement.TryGetProperty("arms", out var armList) && armList.ValueKind == JsonValueKind.Array)
                foreach (var a in armList.EnumerateArray())
                {
                    var prov = a.TryGetProperty("provenance", out var pv) ? pv : default;
                    string? words = S(prov, "arm") ?? S(prov, "role");
                    if (S(a, "kind") == "baseline") { if (S(a, "armId") is { } id) baseArms.Add(id); without ??= words; }
                    else with ??= words;
                }
            if (d.RootElement.TryGetProperty("ordersweepProbes", out var sp) && sp.ValueKind == JsonValueKind.Array)
                sweep.AddRange(sp.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
            foreach (var c in d.RootElement.GetProperty("checks").EnumerateArray())
            {
                var set = new HashSet<string>(StringComparer.Ordinal);
                if (c.TryGetProperty("arms", out var a) && a.ValueKind == JsonValueKind.Array)
                    foreach (var r in a.EnumerateArray())
                        if (r.TryGetProperty("armId", out var id) && r.TryGetProperty("status", out var s) && s.GetString() == "planned") set.Add(id.GetString()!);
                string cid = c.GetProperty("checkId").GetString()!;
                map[cid] = set;
                var pre = c.TryGetProperty("prerequisites", out var pl) && pl.ValueKind == JsonValueKind.Array
                    ? pl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();
                scheduled.Add(new(cid, c.TryGetProperty("required", out var rq) && rq.ValueKind == JsonValueKind.True, pre));
            }
            order = SkyWright.Engine.ScanSchedule.Ids(scheduled);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { }
        return Done();
    }

    // the scan's larger files (history, ledger, plan: about 0.5 MB on a 25-minute scan) are parsed again only when their
    // size or time changes; a read during a write (the file changes under it) is not kept
    static readonly Dictionary<string, (long Length, DateTime Written, object Value)> Parsed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keep only the parses of files under <paramref name="runDir"/>: an earlier scan's history, ledger and plan
    /// are not held for the window's life.</summary>
    static void Forget(string runDir)
    {
        var keep = Path.GetFullPath(runDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        lock (Parsed)
            foreach (var k in Parsed.Keys.Where(k => !Path.GetFullPath(k).StartsWith(keep, StringComparison.OrdinalIgnoreCase)).ToList()) Parsed.Remove(k);
    }

    /// <summary>The files whose parse is kept now, for tests.</summary>
    internal static IReadOnlyCollection<string> CachedPaths() { lock (Parsed) return Parsed.Keys.ToList(); }

    static T Cached<T>(string path, Func<string, T> read) where T : class
    {
        static (long, DateTime) Stamp(string p) { var f = new FileInfo(p); return f.Exists ? (f.Length, f.LastWriteTimeUtc) : (-1, default); }
        var before = Stamp(path);
        lock (Parsed)
            if (Parsed.TryGetValue(path, out var hit) && hit.Length == before.Item1 && hit.Written == before.Item2 && hit.Value is T v) return v;
        var value = read(path);
        if (Stamp(path) == before) lock (Parsed) Parsed[path] = (before.Item1, before.Item2, value);
        return value;
    }

    static IEnumerable<RunRecord> ReadDir(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
        {
            RunRecord? r = null;
            try
            {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                r = JsonSerializer.Deserialize<RunRecord>(fs, RunContract.Json);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            if (r is not null) yield return r;
        }
    }

    // ---- the scope line, said in two short lines

    /// <summary>The numbers the page says from the pipeline's scope line: cells the selected mods change, enabled plugins
    /// that touch them, disabled mods that also edit them; null when the line does not say them in the words read here
    /// (the page then says nothing rather than a guess; Details shows the whole line).</summary>
    internal sealed record ScopeCounts(int Cells, int Others, int Disabled, IReadOnlyList<string> DisabledNamed);

    static readonly Regex CellsIn = new(@"(?:edits|and) (\d+) cells? in ", RegexOptions.CultureInvariant);
    static readonly Regex Interiors = new(@"and (\d+) interiors? \(|edits (\d+) interiors? \(", RegexOptions.CultureInvariant);
    static readonly Regex Others = new(@"(\d+) other enabled plugins? touch", RegexOptions.CultureInvariant);
    static readonly Regex Named = new(@"([^.;]+?) \(disabled in MO2\) also edits these cells", RegexOptions.CultureInvariant);
    static readonly Regex More = new(@"(\d+) more disabled mods? also edit", RegexOptions.CultureInvariant);

    internal static ScopeCounts? Scope(string? line)
    {
        if (line is null) return null;
        int cells = CellsIn.Matches(line).Sum(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                  + Interiors.Matches(line).Sum(m => int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, CultureInfo.InvariantCulture));
        if (cells == 0) return null;
        int others = Others.Match(line) is { Success: true } o ? int.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var named = Named.Matches(line).Select(m => m.Groups[1].Value.Trim()).ToList();
        int more = More.Match(line) is { Success: true } mm ? int.Parse(mm.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        return new ScopeCounts(cells, others, named.Count + more, named);
    }

    static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} {many}";

    /// <summary>The two lines under the main button while a scan runs: what the selected mods change and who else touches
    /// it; and, only when it is true, the disabled mods that also edit those cells. Null for a line there is nothing for.
    /// <paramref name="mods"/>: how many mods the scan checks together (<paramref name="mod"/> names them: "JK's Skyrim
    /// and 1 more mod").</summary>
    internal static (string? First, string? Second) ScanLines(string mod, ScopeCounts? s, int mods = 1) => s is null ? (null, null)
        : ($"{mod} {(mods > 1 ? "change" : "changes")} {Plural(s.Cells, "cell", "cells")}. " + (s.Others == 0 ? "No other enabled plugin touches the same cells." : $"{Plural(s.Others, "enabled plugin touches", "enabled plugins touch")} the same cells."),
           s.Disabled > 0 ? $"{Plural(s.Disabled, "disabled mod also edits", "disabled mods also edit")} those cells." : null);

    /// <summary>A finished check's word on its tube once the scan is done, and whether it shows as a pill: the clashes to
    /// review from the open results (Found, sorted by the report's choice); without them, "nothing found" only when the run
    /// has no row at all, else plain "done", since a row may be the mod's own or one that cannot be sorted (B2). O4b-2: a
    /// check whose search is not finished says so in both cases, never "nothing found"; and so does (O6-4) one whose search
    /// had nowhere to look.</summary>
    internal static (string Word, bool Pill) DoneWord(PipeCheck c) => c.Found is { } n
        ? (CheckStatusWords.Word(n, c.Own, c.Unsorted, c.Held, false, c.Result == CheckCoverage.NothingCompared, c.Result == CheckCoverage.CountsUnread, c.Unfinished, c.Nowhere), n > 0)   // R64: one word source
        : (c.Result is "nothing found" or CheckCoverage.NothingCompared or CheckCoverage.CountsUnread or CheckStatusWords.SearchNotFinished or CheckStatusWords.NowhereToLook ? c.Result! : "done", false);

    /// <summary>V3-1: a finished check's class (<see cref="CheckStatusWords.Class"/>) from the same fields its tube's word is
    /// made of, for the tally and the finished line.</summary>
    internal static CheckStatusWords.CheckClass ClassOf(PipeCheck c) => CheckStatusWords.Class(c.Found ?? 0, c.Own, c.Unsorted, c.Held,
        c.Result == CheckCoverage.NothingCompared, c.Result == CheckCoverage.CountsUnread, c.Unfinished, c.Nowhere);

    /// <summary>R1: the finished channel with each check's own, unsorted and held rows of the open results
    /// (<see cref="Launcher.RestCounts"/>), so its word says what it found when nothing is a clash to review.</summary>
    internal static PipeModel WithRest(PipeModel m, IReadOnlyDictionary<string, (int Own, int Unsorted, int Held)>? rest) => rest is null ? m
        : m with { Checks = m.Checks.Select(c => rest.TryGetValue(c.Id, out var r) ? c with { Own = r.Own, Unsorted = r.Unsorted, Held = r.Held } : c).ToList() };

    /// <summary>The line under the buttons when a scan has finished: how many checks found clashes, and how many; under
    /// "Everything", the mod's own issues (<paramref name="own"/>) counted apart, in their own words (items 61 (a) and 49);
    /// and the rows that could not be sorted (<paramref name="unsorted"/>, R3), so every row the results hold is counted.</summary>
    /// O4b-2: a check whose search is not finished and has no row (<paramref name="unfinished"/>) is said beside it, so
    /// "No check found a clash" never stands alone over a search that has not looked everywhere. O6-4: so is a check whose
    /// search had nowhere to look (<paramref name="nowhere"/>).
    internal static string DoneLine(string mod, int checksWithClashes, int clashes, int? own = null, int unsorted = 0, int unread = 0, int unfinished = 0, int nowhere = 0)
    {
        var line = clashes == 0
            ? $"No check found a clash between {mod} and your load order"
            : $"{Plural(checksWithClashes, "check", "checks")} found {Plural(clashes, "clash", "clashes")} between {mod} and your load order";
        var more = new List<string>();
        if (own is > 0) more.Add($"{Plural(own.Value, "issue", "issues")} in {mod} itself");
        if (unsorted > 0) more.Add($"{Plural(unsorted, "row", "rows")} that could not be sorted");
        var said = more.Count switch { 0 => line + ".", 1 => $"{line}, and {more[0]}.", _ => $"{line}, {more[0]} and {more[1]}." };
        // R69: a check whose receipt could not be read is said beside it, as the tally says it
        if (unread > 0) said = $"{said} {Plural(unread, "check's", "checks'")} counts could not be read.";
        if (unfinished > 0) said = $"{said} {Plural(unfinished, "check's search is", "checks' searches are")} not finished.";
        return nowhere > 0 ? $"{said} {Plural(nowhere, "check", "checks")} had nowhere to look." : said;
    }

    /// <summary>The top strip's bar: the scan's steps done of its steps, a step being each planned check and, last,
    /// collecting the results (so the bar is not full while the results are still being collected).</summary>
    /// <summary>The top strip's level (correction 12): getting ready, each planned check and collecting the results are one
    /// share each, and each moves on the real counters the rows use (the getting-ready parts done, each check's fill), so a
    /// one-check scan's percent moves while its check runs.</summary>
    internal static double Bar(PipeModel m)
    {
        if (m.Planned == 0 && m.Phase != "preparing") return m.Phase == "done" ? 1 : 0;
        double prep = m.Phase == "ready" ? 0 : m.Phase == "preparing" ? Math.Clamp(m.PrepPart / (double)PipeModel.PrepWords.Length, 0, 1) : 1;
        double checks = m.Checks.Where(c => c.State != "bypass").Sum(c => Fill(c).Level);
        double collect = m.CollectState == "done" ? 1 : 0;
        return Math.Clamp((prep + Math.Min(checks, m.Planned) + collect) / (m.Planned + 2), 0, 1);
    }

    /// <summary>A finished scan's top line begins so (B10): it names the scan, so beside a load it reads as what it is.</summary>
    internal const string FinishedLead = "Scan finished in";

    /// <summary>The top strip's line: where the scan is and its time since it started (not the time in the current step).</summary>
    internal static string TopLine(PipeModel m) => m.Phase switch
    {
        "ready" => "Ready",
        "preparing" => $"Getting ready · {PipeModel.PrepWords[Math.Min(3, m.PrepPart)]} · {Clock(m.Seconds)} so far",
        // checks running together (item 35): how many are done and how many run, not one check's name
        "checking" when m.Checks.Count(k => k.State == "running") is var running and > 1
            => $"{m.Done} of {m.Planned} checks done · {running} running · {Clock(m.Seconds)} so far",
        "checking" => $"Check {Math.Min(m.Planned, m.Done + 1)} of {m.Planned}" + (m.Current is { } c ? $" · {c}" : "") + $" · {Clock(m.Seconds)} so far",
        "collecting" => $"Collecting the results · {Clock(m.Seconds)} so far",
        "done" => $"{FinishedLead} {Clock(m.Seconds)}",
        "stopped" => $"Stopped after {Plural(m.Done, "check", "checks")} of {m.Planned} · {Clock(m.Seconds)}",
        // failed: the scan's own program ended badly (every check that ended without a result says its own reason)
        _ => $"The scan ended with an error · {Clock(m.Seconds)}",
    };

    /// <summary>A run's status on its tube: which setup, its counter or its time so far and how long one run usually takes.</summary>
    /// <paramref name="setup"/>: what the plan says this setup is (<see cref="PipeModel.WithSetup"/>): a launcher scan's
    /// "without-selection" and "combined" are said "without/with the mod"; another setup by its own words.
    /// <paramref name="without"/>: the same check's time on the setup without the mod in this scan, when earlier scans give
    /// no usual time. It is said as what it is ("m:ss without the mod"), not as an expectation: the run with the mod can take
    /// longer or shorter (correction 3).
    internal static string RunWords(string mod, bool withMods, PipeRun r, double? usual, string? setup = null, double? without = null)
    {
        var which = setup switch
        {
            "without-selection" => $"without {mod}",
            "combined" => $"with {mod}",
            { Length: > 0 } own => own,
            _ => withMods ? $"with {mod}" : $"without {mod}",
        };
        // a run in passes says which pass, and the pass says with or without the mod itself: "with X · measuring again
        // without the mod" contradicted itself and ran past the tube (live scan, 2026-12-07)
        var parts = new List<string> { r.Pass ?? which };
        if (r.Count is { } count) parts.Add(count);
        else
        {
            parts.Add(Clock(r.Seconds));
            // a run in passes leaves the time to compare with to the tube's tooltip (TimeToCompare): with it the line ran
            // past the tube in a live scan
            if (r.Pass is null && TimeToCompare(usual, without) is { } compare) parts.Add(compare);
        }
        return string.Join(" · ", parts);
    }

    /// <summary>The time a running check's line or tooltip compares with: earlier scans' usual time, else the run without
    /// the mod in this scan (said as what it is, not as an expectation).</summary>
    internal static string? TimeToCompare(double? usual, double? without) =>
        usual is { } u ? $"usually about {Clock(u)}" : without is { } x and > 0 ? $"{Clock(x)} without the mod" : null;

    /// <summary>A tube's status split for drawing (round 3, point 9): the words before its clock, which may shorten, and the
    /// clock, which stays whole; words after the clock (a time to compare with) are left to the tooltip, which holds the
    /// whole status. No clock: the whole status, and null.</summary>
    internal static (string Words, string? Clock) SplitClock(string status)
    {
        var parts = status.Split(" · ");
        int at = Array.FindLastIndex(parts, p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^\d+:\d{2}(:\d{2})?$"));
        return at < 0 ? (status, null) : (string.Join(" · ", parts[..at]), parts[at]);
    }

    /// <summary>A finished check's tooltip line (Piranha's item 43): "Finished in hh:mm:ss", the time its runs took, and each
    /// run's own time behind it when it ran on both load orders. Null for a check that has not finished.</summary>
    internal static string? FinishedTip(PipeCheck c)
    {
        if (c.State != "done") return null;
        static string Hms(double s) => TimeSpan.FromSeconds(Math.Max(0, Math.Round(s))).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        var runs = new[] { c.Without, c.With }.Where(r => r.State == "done").ToList();
        var said = $"Finished in {Hms(runs.Sum(r => r.Seconds))}";
        return c.Without.State == "done" && c.With.State == "done" ? said + $" (without the mod {Hms(c.Without.Seconds)}, with it {Hms(c.With.Seconds)})" : said;
    }

    internal static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds))).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
}
