using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC ACCESS CHECK OVER A WHOLE SCAN (rescue plan 2026-12-30, section 3 E). First how every use stands in the finished setup (AccessUseResult.Now). Then, beside it and never read from it, what the mods changed
// (AccessUseResult.Outcome): a loss needs a way that is clear in the earlier setup and Blocked now, and a change is named only where undoing it was measured.

/// <summary>How a caller runs the check. At <see cref="Budget"/>, or when <see cref="Stop"/> says so, the rooms not yet judged are left open with <see cref="NotAssessedCode.RunBudgetReached"/>.</summary>
public sealed record NpcAccessOptions
{
    public Action<AccessCheckProgress>? Progress { get; init; }
    public TimeSpan? Budget { get; init; }
    public Func<bool>? Stop { get; init; }
    public Action<AccessCheckHeartbeat>? Heartbeat { get; init; }
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);
}

public static class NpcAccessCheck
{
    public static AccessCheckResult Run(AccessCheckInput input) => Run(input, new());
    public static AccessCheckResult Run(AccessCheckInput input, NpcAccessOptions options) => new NpcAccessScan(input, options).Run();
    /// <summary><paramref name="whole"/>, which may hold saved rooms beside this run's, with the rows of the input's earlier result answered from all of it.</summary>
    public static AccessCheckResult AnswerEarlier(AccessCheckInput input, AccessCheckResult whole) => new NpcAccessScan(input, new()).Answered(whole);
    /// <summary>The rooms a later scan judges again to answer an earlier one: those of every loss and of every way that was blocked or risky.</summary>
    public static IReadOnlyCollection<string> RoomsToAnswer(AccessCheckResult earlier) =>
        earlier.Uses.Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && (AccessCauses.IsLoss(u) || u.Now is { Warns: true })).Select(u => u.Cell).ToHashSet(StringComparer.Ordinal);
}

sealed partial class NpcAccessScan(AccessCheckInput input, NpcAccessOptions options)
{
    /// <summary>Pairs of changes are tried among this many of the likeliest.</summary>
    const int PairsAmong = 10;

    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Dictionary<string, AccessArmBuild> _arms = new(StringComparer.Ordinal);
    readonly Dictionary<string, NpcRoomNow> _before = new(StringComparer.Ordinal);
    readonly Dictionary<string, (AccessArmBuild Arm, NpcRoomNow? Room)> _undone = new(StringComparer.Ordinal);
    readonly List<AccessMeasurement> _measurements = new();
    readonly Dictionary<string, ShapeDependency[]> _shapes = new(StringComparer.Ordinal);
    int _searches, _setsTried, _setsLeaving, _budgetStops;
    volatile string _step = "building a setup", _place = "";

    readonly string _earlier = AccessPreviousState.OfArm(input.Arms?.PreviousArm ?? AccessArms.WithoutSelection).Key;
    string Setup => input.Setup.Setup?.Name ?? "not identified";
    bool Asked(string cell) => input.Cells is null || input.Cells.Contains(cell);
    bool Over() => options.Budget is { } b && _clock.Elapsed > b || options.Stop?.Invoke() == true;
    AccessArmBuild Arm(string key) { _step = "building a setup"; return _arms.TryGetValue(key, out var b) ? b : _arms[key] = input.Scenes!.Build(key, []); }

    public AccessCheckResult Run()
    {
        static AccessCheckResult Empty(string why) => new(AccessCheckKind.NpcAccess, true, null, [], [new AccessCoverage(why, 0, new Dictionary<NotAssessedCode, int>(), new Dictionary<string, int>())], []);
        if (input.Scenes is null) return Empty("The NPC check was given no load order to read; start the scan again.");
        if (Arm(AccessArms.Combined) is not { Built: true, View: { } view } comb) return Empty($"The combined setup could not be read ({Arm(AccessArms.Combined).Failure ?? "its scene source gave no scenes"}); check that every plugin of the load order opens.");
        using var beat = options.Heartbeat is not { } h ? null : new System.Threading.Timer(_ => h(new(_step, AccessArms.Combined, _place, "", 0, 0, _shapes.Count, _clock.Elapsed.TotalSeconds)), null, options.HeartbeatInterval, options.HeartbeatInterval);
        var then = Arm(_earlier);
        var cells = view.Cells.Where(Asked).ToList(); var uses = new List<AccessUseResult>(); var costs = new List<AccessRoomCost>();
        // the rooms are read one after another and judged side by side, a few at a time so that few are held at once
        foreach (var part in cells.Chunk(Math.Clamp(Environment.ProcessorCount, 1, 8)))
        {
            var rooms = part.Select(cell => new NpcRoomNow(view, cell, listed: true)).ToList(); var judged = new IReadOnlyList<NpcAccessResult>?[part.Length]; var failed = new string?[part.Length]; var took = new double[part.Length];
            bool over = Over();
            if (!over)
            {
                _step = "reading a room";
                for (int i = 0; i < part.Length; i++) { _place = part[i]; failed[i] = Failure(rooms[i].Read); if (rooms[i].Scene is { } s) _shapes[part[i]] = [.. s.ShapesRead.Select(x => new ShapeDependency(x.Path, x.Provider ?? "", x.Sha256 ?? ""))]; }
                _step = "measuring a use";
                Parallel.For(0, part.Length, i => { var one = Stopwatch.StartNew(); failed[i] ??= Failure(() => judged[i] = rooms[i].Judge(rooms[i].Asked)); took[i] = one.Elapsed.TotalSeconds; });
            }
            for (int i = 0; i < part.Length; i++)
            {
                _place = part[i]; var from = _clock.Elapsed.TotalSeconds; int first = uses.Count;
                uses.AddRange(Room(rooms[i], part[i], judged[i], over || Over(), failed[i], view, then));
                costs.Add(new(part[i], uses.Count - first, took[i] + _clock.Elapsed.TotalSeconds - from, 0, took[i], 0, 0));
                options.Progress?.Invoke(new(costs.Count, cells.Count, part[i], "", !over));
                _undone.Clear();
            }
        }
        var identity = Identity();
        var done = new AccessCheckResult(AccessCheckKind.NpcAccess, true, identity, uses, [AccessStanding.Coverage(uses)], [])
        {
            PaceClaim = AccessSentences.NpcPace, SwitchesNotRead = view.SwitchesNotRead, Measurements = [.. _measurements.Select(m => m with { ConfigurationKey = identity.Key })],
            Work = new(0, _searches) { UndoSetsTried = _setsTried, UndoSetsLeavingObjects = _setsLeaving, BudgetStops = _budgetStops }, SearchWork = AccessSearchWork.None with { Rooms = costs },
        };
        return Answered(done);
    }

    /// <summary>What went wrong, where something did: one room's fault leaves its own uses open and no other's.</summary>
    static string? Failure(Action work)
    {
        try { work(); return null; }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return string.Join(" ", e.Message.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.') is { Length: > 0 } said ? said : e.GetType().Name; }
    }

    AccessConfigurationIdentity Identity() => new(input.Calibration.Sha256, input.Setup, AccessConfigurationIdentity.Listed(_shapes.Values.SelectMany(x => x)), input.MarkerTableSha256, input.ModelVersion) { Arms = input.Arms };

    // ---- one room ----------------------------------------------------------------------------------------------------------

    static AccessUse UseOf(NpcInteraction a) => new(AccessCheckKind.NpcAccess, a.Action, a.Target.ToString(), a.Actor?.ToString() ?? AccessActors.NpcsInRoom);

    IEnumerable<AccessUseResult> Room(NpcRoomNow room, string cell, IReadOnlyList<NpcAccessResult>? judged, bool stopped, string? fault, IAccessArmView view, AccessArmBuild then)
    {
        foreach (var x in room.Out.Where(x => x.Why == NpcExclusion.CreaturesOnly))
            yield return Row(room.Rows[(x.Target, x.Action)], new(AccessCheckKind.NpcAccess, x.Action, x.Target.ToString(), AccessActors.NpcsInRoom), new(AccessOutcomeKind.OnlyCreatures, AccessStep.Start), view) with { Assessment = AccessAssessment.Unassessed };
        for (int i = 0; i < room.Asked.Count; i++)
        {
            var a = room.Asked[i]; var row = room.Rows[(a.Target, a.Action)]; string target = view.Name(a.Target);
            if (judged is null || stopped || fault is not null)
            {
                var why = fault is null ? NotAssessedReason.Of(NotAssessedCode.RunBudgetReached, ("seconds", Num((options.Budget ?? _clock.Elapsed).TotalSeconds)), ("place", view.Place(cell)), ("target", target))
                    : NotAssessedReason.Of(NotAssessedCode.ReasonNotNamed, ("place", view.Place(cell)), ("target", target), ("why", fault));
                yield return Row(row, UseOf(a), new(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), view) with { Assessment = AccessAssessment.Unassessed };
                continue;
            }
            yield return Compared(a, judged[i], room, Row(row, UseOf(a), Standing(judged[i], target), view) with { Now = room.Now(judged[i]) }, view, then);
        }
        // what a mod took away or switched off is in no list of the finished setup: the earlier setup's list says what was there to use
        if (stopped || then.View is not { } earlier || !earlier.Cells.Contains(cell)) yield break;
        var was = Before(earlier, cell); var here = room.Asked.Select(a => (a.Target, a.Action)).ToHashSet();
        foreach (var a in was.Asked.Where(a => !here.Contains((a.Target, a.Action))))
            if (view.AtLoad(a.Target) is { } left and (AccessAtLoad.Off or AccessAtLoad.Deleted) && TakenBy(a.Target, view, earlier) is { } mod)
                yield return Row(was.Rows[(a.Target, a.Action)], UseOf(a), new(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: mod) { LeftAs = left }, earlier) with { Cell = cell, PreviousState = Previous, Assessment = AccessAssessment.Unassessed };
    }

    AccessPreviousState Previous => AccessPreviousState.Parse(_earlier)!;
    NpcRoomNow Before(IAccessArmView earlier, string cell) => _before.TryGetValue(cell, out var r) ? r : _before[cell] = new(earlier, cell);
    static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The plugin whose change takes an object away: the last one that changed the state of the record <see cref="EnableState.CauseOf"/> finds, never one that only repeats it. Null: no record explains it, and then no mod is named.</summary>
    static string? TakenBy(FormKey target, IAccessArmView now, IAccessArmView earlier) =>
        EnableState.CauseOf(target, earlier.EnableOf, now.EnableOf, k => now.EnableChangedBy(k) is not null) is { } cause ? now.EnableChangedBy(cause) ?? now.WinnerPlugin(cause) : null;

    /// <summary>The use without a comparison: its names and what the records say of it.</summary>
    static AccessUseResult Row(AccessCandidateUse c, AccessUse use, AccessOutcome outcome, IAccessArmView view)
    {
        var target = FormKey.Factory(use.Target); string bare = view.Name(target).Replace($" ({target})", "", StringComparison.Ordinal), place = view.Place(c.Cell);
        return new(use, c.Cell, outcome, [], [], [], null, c.Evidence.ToString(), [])
        {
            Users = c.Users, Furniture = c.Furniture, TargetName = bare.Length > 0 && bare != target.ToString() ? bare : null, PlaceName = place != c.Cell ? place : null,
            CreaturesNotJudged = c.CreaturesNotJudged, MannequinsNotJudged = c.MannequinsNotJudged, DeadNotJudged = c.DeadNotJudged,
        };
    }

    // ---- what is saved of an answer ------------------------------------------------------------------------------------------

    /// <summary>The step a way that is closed fails at.</summary>
    static AccessStep StepOf(NpcAccessReason why) => why switch
    {
        NpcAccessReason.OffNavmesh => AccessStep.WalkingGroundAtUsePoint,
        NpcAccessReason.SeatFront or NpcAccessReason.LastStretch => AccessStep.BodyRoomAtEntry,
        _ => AccessStep.OnTheWay,
    };

    /// <summary>The use's outcome before it is compared with anything.</summary>
    static AccessOutcome Standing(NpcAccessResult r, string target) => r.State switch
    {
        NpcAccessState.Accessible => new(AccessOutcomeKind.Accessible, AccessStep.BodyRoomAtEntry),
        NpcAccessState.NotAssessed => new(AccessOutcomeKind.NotAssessed, AccessStep.Start, Why(r, target)),
        _ => new(AccessOutcomeKind.NoLoss, StepOf(r.Reason)),
    };

    static NotAssessedReason Why(NpcAccessResult r, string target) => NotAssessedReason.Of(r.Reason switch
    {
        NpcAccessReason.RoomUnread => NotAssessedCode.NpcRoomUnread, NpcAccessReason.NoNavmesh => NotAssessedCode.NpcNoNavmesh, NpcAccessReason.NoStart => NotAssessedCode.NpcNoStart,
        NpcAccessReason.StartOffNavmesh => NotAssessedCode.NpcStartOffNavmesh, NpcAccessReason.LinksUnread => NotAssessedCode.NpcLinksUnread, NpcAccessReason.PresenceUnread => NotAssessedCode.NpcPresenceUnread,
        NpcAccessReason.HeightsUnread => NotAssessedCode.NpcHeightsUnread, NpcAccessReason.SeatEntryUnread => NotAssessedCode.NpcSeatEntryUnread, NpcAccessReason.ShapeUnread => NotAssessedCode.NpcShapeUnread,
        _ => throw new ArgumentOutOfRangeException(nameof(r), r.Reason, "This reason has no code yet; add it here."),
    }, ("target", target), ("why", (r.Missing ?? NpcAccessWords.Of(r.Reason)).TrimEnd('.')));

    /// <summary>Saves how a use stood with some changes undone. A clear way is a strict walk that arrives; a closed one a generous walk that fails; a doubtful one is both a generous walk that arrives and a strict one that
    /// fails, so it proves neither a repair nor a loss. Gives the strict and the generous measurement's ids.</summary>
    (string? Strict, string? Generous) Save(string use, IReadOnlyList<RepairUnit> undone, NpcAccessResult? r, AccessStep lost, string? aborted = null)
    {
        string Add(AccessPass pass, AccessStep? last)
        {
            string id = "m" + (_measurements.Count + 1).ToString(CultureInfo.InvariantCulture);
            _measurements.Add(new(id, use, Setup, "", AccessArms.Combined, _earlier, undone, pass, aborted is null ? AccessMeasurementStatus.Completed : AccessMeasurementStatus.Aborted, last, aborted));
            return id;
        }
        var before = AccessSteps.LastBefore(ActorClass.Npc, lost);
        return aborted is not null || r is null ? (Add(AccessPass.Strict, null), null) : r.State switch
        {
            NpcAccessState.Accessible => (Add(AccessPass.Strict, AccessStep.BodyRoomAtEntry), null),
            NpcAccessState.Blocked => (null, Add(AccessPass.Generous, before)),
            _ => (Add(AccessPass.Strict, before), Add(AccessPass.Generous, AccessStep.BodyRoomAtEntry)),
        };
    }

    // ---- what the mods changed -----------------------------------------------------------------------------------------------

    AccessUseResult Compared(NpcInteraction a, NpcAccessResult now, NpcRoomNow room, AccessUseResult row, IAccessArmView view, AccessArmBuild then)
    {
        if (now.State == NpcAccessState.Accessible) return row;
        if (now.State == NpcAccessState.NotAssessed) return row with { Assessment = AccessAssessment.Unassessed };
        AccessUseResult No(string note) => row with { PreviousState = Previous, Outcome = row.Outcome with { Note = note } };
        string target = view.Name(a.Target);
        if (then.View is not { } earlier) return No(NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", Previous.Words), ("target", target), ("why", (then.Failure ?? "it could not be read").TrimEnd('.'))).Sentence);
        if (earlier.CellOf(a.Target) is not { } cell || earlier.AtLoad(a.Target) is AccessAtLoad.Off or AccessAtLoad.Deleted) return No($"{target} was not there before these mods.");
        NpcRoomNow was = Before(earlier, cell); NpcAccessResult? old = null;
        // an object that could not be used this way then lost nothing; whoever walks to it now is asked of the room as it was
        if (!was.Rows.TryGetValue((a.Target, a.Action), out var itsRow)) return No($"{target} was not used in this way before these mods.");
        string? fault = Failure(() => old = was.Judge([was.Asked.FirstOrDefault(x => x.Target == a.Target && x.Action == a.Action && x.Actor == a.Actor) ?? a with { Cell = cell, Furniture = itsRow.Furniture }])[0]);
        if (old is null) return No(NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", Previous.Words), ("target", target), ("why", fault ?? "it gave no answer")).Sentence);

        bool lost = now.State == NpcAccessState.Blocked && old.State == NpcAccessState.Accessible;
        var kind = lost ? AccessOutcomeKind.Lost : now.State == NpcAccessState.Blocked && old.State == NpcAccessState.Blocked ? AccessOutcomeKind.AlreadyOutOfReachBefore : AccessOutcomeKind.NoLoss;
        row = row with
        {
            Before = was.Now(old), PreviousState = Previous, Outcome = new(kind, StepOf(now.Reason)), TargetPlugin = lost ? room.Scene?.Refs.FirstOrDefault(r => r.Key == a.Target)?.Plugin : null,
            Comparisons = [new(AccessComparisonKind.Literal, _earlier, AccessArms.Combined, lost ? AccessComparisonVerdict.Loss : AccessComparisonVerdict.NoLoss, Step: StepOf(now.Reason))],
        };
        // the mods are asked about only where the way was better before them
        return Better(old.State, now.State) && was.Scene is not null && room.Scene is not null ? Search(a, now, room, row, lost, view, earlier, was) : row;
    }

    static int Rank(NpcAccessState s) => s switch { NpcAccessState.Accessible => 2, NpcAccessState.PotentiallyProblematic => 1, NpcAccessState.Blocked => 0, _ => -1 };
    static bool Better(NpcAccessState a, NpcAccessState b) => Rank(a) > Rank(b) && Rank(b) >= 0;

    /// <summary>Which changes, undone, give the way back. Each change alone, then, where none does, pairs of the likeliest. For a loss a change that gives a clear way is a proved repair; any other that gives a better way is
    /// evidence beside the warning (<see cref="AccessUseResult.UndoneNow"/>).</summary>
    AccessUseResult Search(NpcInteraction a, NpcAccessResult now, NpcRoomNow room, AccessUseResult row, bool lost, IAccessArmView view, IAccessArmView earlier, NpcRoomNow was)
    {
        _searches++;
        string use = AccessIdentity.Use(row.Use), target = view.Name(a.Target); var at = StepOf(now.Reason);
        var met = now.All.SelectMany(s => new[] { s.Blocker ?? -1, s.Owner }).Where(i => i >= 0 && i < room.Scene!.Refs.Count).Select(i => room.Scene!.Refs[i].Key).ToHashSet();
        var along = now.All.SelectMany(s => new[] { s.Where, s.Start.Point }).OfType<Vector3>().ToList();
        if (room.Scene!.Refs.FirstOrDefault(r => r.Key == a.Target) is { } own) along.Add(new(own.Position.X, own.Position.Y, own.Position.Z));
        var units = NpcRoomChanges.Of(view, room.Scene, earlier, was.Scene!, a.Target, met, along);
        var sets = new Dictionary<string, (NpcAccessState State, string? Generous)>(StringComparer.Ordinal); var repairs = new List<AccessRepair>(); var together = new List<AccessWorkedTogether>(); var better = new List<NpcUndoneNow>(); var untested = new List<NotAssessedReason>();
        HashSet<string> refused = new(StringComparer.Ordinal), leaving = new(StringComparer.Ordinal);
        if (lost) sets[""] = (now.State, Save(use, [], now, at).Generous);
        int tried = 0; bool stopped = false;
        void Try(IReadOnlyList<RepairUnit> set)
        {
            string key = Key(set); tried++;
            if (!_undone.TryGetValue(key, out var u))
            {
                if (_undone.Count >= input.Limits.ContinuedMeasurementsPerCell || Over()) { stopped = true; tried--; return; }
                _step = "building a setup"; _setsTried++; var arm = input.Scenes!.Build(AccessArms.Combined, set, _earlier);
                _undone[key] = u = (arm, arm.View is { } v ? new NpcRoomNow(v, a.Cell, name: false) : null);
                if (arm.LeftWithoutSwitch is { Count: > 0 }) _setsLeaving++;
            }
            _step = "measuring a use"; NpcAccessResult? r = null; string? why = u.Arm.Failure;
            if (why is null && u.Room is { } undone)
                why = u.Arm.View!.AtLoad(a.Target) is AccessAtLoad.Off or AccessAtLoad.Deleted || !undone.Rows.TryGetValue((a.Target, a.Action), out var c) ? $"{target} is not there to use with this undone"
                    : Failure(() => r = undone.Judge([undone.Asked.FirstOrDefault(x => x.Target == a.Target && x.Action == a.Action && x.Actor == a.Actor) ?? a with { Furniture = c.Furniture }])[0]);
            // a change that can be undone, but leaves a room that cannot be read, may still give a way back beside another: of two linked navmeshes, one put back alone fits the other no more
            bool unreadable = r is { State: NpcAccessState.NotAssessed };
            if (unreadable) why = (r!.Missing ?? NpcAccessWords.Of(r.Reason)).TrimEnd('.');
            if (r is null || why is not null)
            {
                why = (why ?? "it could not be read").TrimEnd('.'); if (set.Count == 1 && !unreadable && u.Arm.LeftWithoutSwitch is not { Count: > 0 }) refused.Add(set[0].Identity);   // one that hangs on another change may still be undone with it
                if (lost) Save(use, set, null, at, why);
                // a change that leaves objects without their switch is told of once, not again with every change tried beside it
                if (u.Arm.LeftWithoutSwitch is { Count: > 0 }) { if (set.Any(x => leaving.Contains(x.Identity))) return; foreach (var x in set) leaving.Add(x.Identity); }
                string said = string.Join(" and ", set.Select(x => x.Label ?? $"{x.FormKey} of {x.Plugin}"));
                untested.Add(u.Arm.LeftWithoutSwitch is { Count: > 0 } left ? NotAssessedReason.Of(NotAssessedCode.UndoLeavesObjects, ("unit", said), ("mod", string.Join(" and ", set.Select(x => x.Plugin).Distinct(StringComparer.OrdinalIgnoreCase))),
                        ("left", left.Values.First().Would(k => FormKey.TryFactory(k, out var f) ? view.Name(f) : k)), ("target", target))
                    : NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", said), ("target", target), ("why", why)));
                return;
            }
            var saved = lost ? Save(use, set, r, at) : default; sets[key] = (r.State, saved.Generous);
            if (lost && r.State == NpcAccessState.Accessible)
            {
                var smaller = Smaller(set).Select(s => sets.TryGetValue(Key(s), out var m) ? m.Generous : null).ToList();
                if (smaller.All(x => x is not null))
                    repairs.Add(new(use, Setup, at, set, RepairStrength.Proved, saved.Strict!, [.. smaller.Select(x => x!)]) { Restores = NpcRestoredWays.Of(set, u.Room!, room, r), NavmeshesBefore = NavmeshesIn(u.Room!.Scene!, set) });
                // a part of it could not be undone by itself: nothing shows that all of it is needed
                else together.Add(new(use, Setup, at, set, saved.Strict!));
            }
            else if (Better(r.State, now.State)) better.Add(new(set, r.State, r.Reason));
        }
        foreach (var u in units) { Try([u]); if (stopped) break; }
        bool open = repairs.Count == 0 && !better.Any(b => b.State == NpcAccessState.Accessible); int max = Math.Min(input.Limits.MaxUndoSetSize, 2);
        if (!stopped && open && max > 1)
        {
            var likely = units.Where(u => !refused.Contains(u.Identity)).Take(PairsAmong).ToList();
            for (int j = 1; j < likely.Count && !stopped; j++) for (int i = 0; i < j && !stopped; i++) Try([likely[i], likely[j]]);
        }
        if (stopped) _budgetStops++;
        // a pair that does no more than one of its changes alone says nothing of the other
        better = [.. better.Where(b => b.Units.Count == 1 || !better.Any(o => o.Units.Count == 1 && !Better(b.State, o.State) && b.Units.Any(x => x.Identity == o.Units[0].Identity)))];
        row = row with { UndoneNow = better.Count > 0 ? better : null };
        if (!lost) return row;
        bool all = !stopped && untested.Count == 0 && (repairs.Count > 0 || units.Count <= PairsAmong);
        string counted = units.Count.ToString(CultureInfo.InvariantCulture), many = tried.ToString(CultureInfo.InvariantCulture), place = view.Place(a.Cell);
        return row with
        {
            Repairs = repairs, WorkedTogether = together,
            Search = new(all, tried, repairs.Count == 0 && !all && units.Count > 0 && (stopped || untested.Count == 0) ? NotAssessedReason.Of(NotAssessedCode.BlameSearchLimit, ("place", place), ("tried", many), ("changes", counted), ("target", target)) : null, untested)
            {
                Candidates = units, NotIsolatedAmong = repairs.Count == 0 ? units.Count : null,
                InEveryRepair = repairs.Count == 0 ? [] : [.. repairs[0].Units.Where(u => repairs.All(r => r.Units.Any(x => x.Identity == u.Identity)))],
                StoppedAfterRepairs = stopped && repairs.Count > 0 ? $"In {place}, the search stopped at its budget after {many} combinations of the {counted} changes on the way to {target}; the repairs listed are those it found before it stopped." : null,
            },
        };
    }

    static string Key(IEnumerable<RepairUnit> set) => string.Join("\n", set.Select(u => u.Identity).Order(StringComparer.Ordinal));
    static IEnumerable<IReadOnlyList<RepairUnit>> Smaller(IReadOnlyList<RepairUnit> set) => set.Count == 1 ? [[]] : [[], .. set.Select(u => (IReadOnlyList<RepairUnit>)[u])];

    static IReadOnlyList<AccessNavmeshState>? NavmeshesIn(AccessScene scene, IReadOnlyList<RepairUnit> set)
    {
        var states = set.Where(AccessNavmeshProof.IsEdit).Select(u => AccessNavmeshState.Of(scene, FormKey.Factory(u.FormKey)).State).OfType<AccessNavmeshState>().ToList();
        return states.Count > 0 ? states : null;
    }
}
