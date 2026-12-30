using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC ACCESS CHECK (plan 2.5, 10R.4, 10R.5 (a), 13.1 to 13.3, 13.7). Detection per cell: each use of the combined setup is
// measured from its own starts in both passes, step by step; an earlier setup is built only when the use fails or is open in
// the combined setup; a loss needs the strict pass to succeed in the earlier setup and the generous pass to fail in the
// combined one. Causes, reuse, the filter reader and outdoor legs are later turns of stage S2 and say so where they are met.

/// <summary>The NPC access check (plan 2.5): every NPC use the two orders put in question, each with its outcome.</summary>
public static class NpcAccessCheck
{
    public static AccessCheckResult Run(AccessCheckInput input) => Run(input, new NpcAccessOptions());

    /// <summary>What a result says, without what it cost: every use with its outcome, reason, comparisons and proved repairs, the
    /// measurements they rest on, and what a recheck answers and reuses.</summary>
    public static string Answers(AccessCheckResult r) => AccessJson.Write(new
    {
        r.Uses, r.BaseAnswers, r.Measurements, r.Reuse, r.PaceClaim, r.Work,
    });

    /// <summary>The check with <paramref name="savedMoves"/> false tests every move again in each reach: the reference the saved
    /// moves are proved equal to (brief S2 turn 10 item (2)); the answers are the same, only the work differs.</summary>
    public static AccessCheckResult Run(AccessCheckInput input, bool savedMoves) => Run(input, new NpcAccessOptions { SavedMoves = savedMoves });

    /// <summary><paramref name="whole"/> with the rows of the input's earlier result answered (NpcAccessRun.Answered).</summary>
    public static AccessCheckResult AnswerEarlier(AccessCheckInput input, AccessCheckResult whole) => new NpcAccessRun(input).Answered(whole);

    /// <summary>The check with the caller's options: progress per use, and a budget at which it stops, keeping every use judged
    /// so far and leaving each remaining one open with the budget's reason.</summary>
    public static AccessCheckResult Run(AccessCheckInput input, NpcAccessOptions options)
    {
        AccessCheckResult With(NpcAccessOptions o) => new NpcAccessRun(input) { SavedMoves = o.SavedMoves, Table = o.Table, Options = o }.Run();
        var r = With(options);
        if (!input.CompareWalks || !options.Table || !options.SavedMoves || options.Budget is not null || options.Stop is not null) return r;
        string table = Answers(r), walked = Answers(With(options with { Table = false, Progress = null, Heartbeat = null }));
        if (table == walked) return r;
        int at = Enumerable.Range(0, Math.Min(table.Length, walked.Length)).FirstOrDefault(i => table[i] != walked[i], Math.Min(table.Length, walked.Length));
        string Part(string t) => t.Substring(Math.Max(0, at - 300), Math.Min(500, t.Length - Math.Max(0, at - 300)));
        throw new InvalidOperationException($"The NPC check's room table gives another answer than walking from every start. Report this scan's rooms; do not use its results. Table: {Part(table)} Walk: {Part(walked)}");
    }
}

/// <summary>How the caller runs the NPC check: saved moves or the reference path; <see cref="Progress"/> is told of each use as
/// the check comes to it and when it is finished; at <see cref="Budget"/> (or when <see cref="Stop"/> says so) the check stops,
/// the use in progress included, and every use not yet judged is open with <see cref="NotAssessedCode.RunBudgetReached"/>.</summary>
public sealed record NpcAccessOptions
{
    public bool SavedMoves { get; init; } = true;
    /// <summary>Given each ground as it is built, for a test that reads what was spent on it.</summary>
    internal Action<AccessNpcGround>? GroundBuilt { get; init; }

    /// <summary>Told of each use, once it is judged, the setups and rooms its answer rests on.</summary>
    internal Action<AccessUse, IReadOnlyList<(string Arm, string Cell)>>? RestsOn { get; init; }
    /// <summary>Uses answered from each room's table (true), or by walking from every start (false: the path the table is proved
    /// equal to).</summary>
    public bool Table { get; init; } = true;
    /// <summary>Also compare each judged room's surroundings with the setup without the evaluated mods (it reads that setup's room
    /// too, so it costs time; the answers are the same).</summary>
    public bool InputShares { get; init; }
    /// <summary>False: a use the strict body gets to is told as that, whatever stands on a short way there; for a test of the body's walk alone.</summary>
    internal bool WaysRound { get; init; } = true;
    /// <summary>A named NPC's way outdoors is weighed only through rooms from which the records' doors lead to the target or to a room
    /// nothing was read of (true), or through every room the run may read (false: the answers this is compared with).</summary>
    public bool NarrowByDoors { get; init; } = true;
    /// <summary>Told once per setup and target what <see cref="NarrowByDoors"/> went by.</summary>
    public Action<NpcNarrowing>? Narrowed { get; init; }
    /// <summary>For a test: told the use whose reason is about to be named; what it throws is a fault in the naming.</summary>
    internal Action<string>? Naming { get; init; }
    /// <summary>Measurement only: told what the check is about to do or has done with a use (null: nothing is told). It may not change the
    /// check's state.</summary>
    public Action<string>? Point { get; init; }
    public Action<AccessCheckProgress>? Progress { get; init; }
    public TimeSpan? Budget { get; init; }
    public Func<bool>? Stop { get; init; }
    public Action<AccessCheckHeartbeat>? Heartbeat { get; init; }
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);
}

/// <summary>Thrown inside a reach when the run's budget is reached; the run catches it and leaves the use open.</summary>
sealed class NpcBudgetStop : Exception
{
    public NpcBudgetStop() : base("The NPC check stopped at its budget.") { }
}

/// <summary>Thrown out of the naming of a reason when that fails; the run catches it and leaves that use open.</summary>
sealed class NpcNamingFault(Exception inner) : Exception(inner.Message, inner);

/// <summary>How far one use got in one setup and one pass: the first step that failed (null: none), why the strict pass
/// stopped there, and the starts that reached the use's walking ground.</summary>
sealed record NpcStepResult(AccessStep? Failed, AccessStep Last, NotAssessedReason? Why, IReadOnlyList<AccessStart> ReachedFrom)
{
    /// <summary>Notes on the use (plan 2.5 step 6): a lost entry with another still working.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>A second reason the use is not settled, found at the same step beside <see cref="Why"/>.</summary>
    public NotAssessedReason? Beside { get; init; }
    /// <summary>That the target stands off the navmesh, whatever this walk stops at: said beside any other reason the use is not settled for.</summary>
    public NotAssessedReason? OffNavmesh { get; init; }
    /// <summary>The ends this body reached. Keep each entry paired with the starts proved for
    /// that entry. A change of marker can leave the stand in exactly the same place.</summary>
    internal sealed record WalkEnd(Vector3 At, IReadOnlyList<int> Samples, IReadOnlyList<AccessStart> From,
                                   Vector3? Marker = null, string? Side = null);
    public IReadOnlyList<WalkEnd> UsedAt { get; init; } = [];
    /// <summary>The starts at which no body has a place to stand (a solid stands there, or no navmesh lies under them): where the game
    /// puts an NPC there is not known, so nothing it can or cannot reach is.</summary>
    public IReadOnlySet<AccessStart> NoPlace { get; init; } = new HashSet<AccessStart>();
    /// <summary>What stands at the first of them, where a use the generous pass does not reach has one.</summary>
    public NotAssessedReason? NoPlaceWhy { get; init; }
    /// <summary>The starts at which the strict body has no place: a use got to from one of these before is not measured as lost.</summary>
    public IReadOnlySet<AccessStart> Covered { get; init; } = new HashSet<AccessStart>();
    /// <summary>What stands at the first of those, where the generous pass does not reach the use.</summary>
    public NotAssessedReason? CoveredWhy { get; init; }
    /// <summary>For a walk that gets there from some start: the starts it does not, each with what the two passes found of it.</summary>
    public IReadOnlyList<AccessStartNotReaching> NotReaching { get; init; } = [];
    /// <summary>A named NPC who starts in another room and never came into the target's room on any way followed: why nothing is
    /// measured of its walk there. Null for any other use.</summary>
    public NotAssessedReason? NeverCameIn { get; init; }
    /// <summary>For a walk that gets to the use's walking ground, whether or not it fails later: the starts it is walked from. <see cref="UsedAt"/> is then where it gets to.</summary>
    public IReadOnlyList<AccessStart> WalkedFrom { get => field ?? ReachedFrom; init; }
    /// <summary>For a walk that proves none of the steps it seems to establish (<see cref="NpcAccessRun.Proved"/>): why, and the walk as it was measured. It is given as a walk that ends at its start.</summary>
    public NotAssessedReason? Held { get; init; }
    public NpcStepResult? AsWalked { get; init; }
}

/// <summary>An onward walk that gets to a place the target is used from: <c>Open</c> is the reason the way stays open on the way
/// there (a room nothing was read of, a room passed by its records alone, the depth limit), null when nothing is open on it.</summary>
sealed record NpcLead(NotAssessedReason? Open);

/// <summary>A use measured in one setup: absent (the target or the named actor is not in it), or both passes.</summary>
sealed record NpcUseMeasure(NoPreviousUseKind? Absent, NpcStepResult? Strict, NpcStepResult? Generous, string? Unbuilt = null)
{
    /// <summary>What the use's named actor is in this setup where it is not known to be a living person there: no walk was measured.</summary>
    public string? NoPerson { get; init; }
    /// <summary>That actor's name in this setup.</summary>
    public string? Named { get; init; }

    /// <summary>What keeps the use from being measured in this setup, although it is there: the reason, given the setup in words.</summary>
    public Func<string, NotAssessedReason>? Unread { get; init; }

    /// <summary>Why the setup holds no walk of the use.</summary>
    public string Gone => Unread is { } open ? open("the load order with this undone").Established.TrimEnd('.') : NoPerson is { } what ? $"with this undone its NPC is {what}, and this check judges people only" : "the target or its NPC is not in the setup with this undone";
}

sealed partial class NpcAccessRun(AccessCheckInput input)
{
    readonly AccessCalibration _cal = input.Calibration;
    Dictionary<string, AccessArmBuild> _arms = new(StringComparer.Ordinal);
    readonly Dictionary<(string, string, AccessNpcWalker), AccessNpcGround?> _grounds = new();
    readonly Dictionary<(string, string), AccessNpcMoveStore> _moves = new();

    /// <summary>Whether the grounds walk saved moves (see <see cref="NpcAccessCheck.Run(AccessCheckInput, bool)"/>).</summary>
    public bool SavedMoves { get; init; } = true;
    public bool Table { get; init; } = true;

    public NpcAccessOptions Options { get; init; } = new();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    bool _stopped;

    /// <summary>Whether the run's budget is reached (once reached, it stays reached).</summary>
    // ---- the heartbeat: the step in progress, read by a timer at a fixed interval -----------------------------------------
    volatile string _step = "starting", _stepArm = "", _stepCell = "";

    void Step(string step, string arm, string cell) { _step = step; _stepArm = arm; _stepCell = cell; }

    long _lastBeatTicks;

    /// <summary>A beat from the check's own thread when the interval has passed: a reach beats even when the timer's thread is
    /// starved on a busy machine.</summary>
    void BeatIfDue()
    {
        if (Options.Heartbeat is null || _clock.Elapsed.Ticks - System.Threading.Interlocked.Read(ref _lastBeatTicks) < Options.HeartbeatInterval.Ticks) return;
        Beat();
    }

    void Beat()
    {
        System.Threading.Interlocked.Exchange(ref _lastBeatTicks, _clock.Elapsed.Ticks);
        long samples = 0, moves = 0; int rooms = 0;
        // the check thread may add a ground while the counts are read: the counts then come from the next beat's reading
        for (int tries = 0; tries < 3; tries++)
            try
            {
                samples = 0; moves = 0; rooms = 0;
                foreach (var g in _grounds.Values.ToArray())
                    if (g is not null) { rooms++; foreach (var w in g.Work.Values) { samples += w.SamplesExpanded; moves += w.MovesTested; } }
                break;
            }
            catch (InvalidOperationException) when (tries < 2) { }
            catch (Exception) { return; }
        Options.Heartbeat?.Invoke(new AccessCheckHeartbeat(_step, _stepArm, _stepCell, _serving, samples, moves, rooms, _clock.Elapsed.TotalSeconds));
    }

    /// <summary>The run's cost so far, over every ground built.</summary>
    AccessUseCost Spent()
    {
        int asked = 0, walked = 0, built = 0; long samples = 0, moves = 0;
        foreach (var done in _closed.Select(x => x.Work).Concat(_grounds.Values.OfType<AccessNpcGround>().Select(g => g.Work)))
            {
                built++;
                foreach (var w in done.Values) { asked += w.Requests; walked += w.Reaches; samples += w.SamplesExpanded; moves += w.MovesTested; }
            }
        return new(_clock.Elapsed.TotalSeconds, _evidence, asked, walked, samples, moves, built) { Ways = _waysClosed + _grounds.Values.OfType<AccessNpcGround>().Aggregate(new AccessWayWork(), (sum, g) => sum + g.WayWork) };
    }
    /// <summary>What the looks for short ways cost on grounds that were let go.</summary>
    AccessWayWork _waysClosed = new();

    // ---- rooms let go after their last use -----------------------------------------------------------------------------------

    /// <summary>What stays of a room's ground when the room is let go: its counters and the shapes it was read from.</summary>
    sealed record ClosedGround(string Arm, string Cell, IReadOnlyDictionary<AccessPass, AccessNpcPassWork> Work, IReadOnlyList<AccessRoomTableWork> Rows,
                               IReadOnlyList<ShapeDependency> Shapes);
    readonly List<ClosedGround> _closed = new();
    /// <summary>Seconds spent telling a narrow opening beside a seat from a closed side: the room grouped once more, for a point.</summary>
    double _pointSeconds;
    double _reading; int _readAgain;
    readonly List<AccessRoomCost> _roomCosts = new();
    readonly List<AccessInputShare> _shares = new();

    IEnumerable<ClosedGround> Worked() => _closed.Concat(_grounds.Where(g => g.Value is not null).Select(g => Closing(g.Key.Item1, g.Key.Item2, g.Value!, false)));

    ClosedGround Closing(string arm, string cell, AccessNpcGround g, bool released) => new(arm, cell, g.Work, !Table ? [] : new[] { AccessPass.Strict, AccessPass.Generous }.Select(p =>
    {
        var (pieces, samples, moves) = g.TableSize(p);
        return new AccessRoomTableWork(arm, cell, p, g.Samples.Count, g.StartsFound, pieces, samples, moves, g.Work[p].BodyTests, g.Work[p].Seconds, g.SampleScans, released && p == AccessPass.Strict ? g.HeldBytes : 0) { BodyTestsHeadRoomAside = g.Walker.HeadRoomAside ? g.Work[p].BodyTests : 0 };
    }).ToList(), []);

    /// <summary>Lets go every room no use still to come can ask for. A use of a room's own NPCs asks for that room alone; the walk
    /// of a named NPC may go through any room, so while one is still to come every room is kept. A room asked for again all the
    /// same (by the recheck of an earlier result) is read again, and counted.</summary>
    void LetGo(IEnumerable<AccessCandidateUse> toCome)
    {
        var need = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in toCome) { if (!AccessActors.IsToken(u.Use.ActorOrClass)) return; need.Add(u.Cell); }
        LetGo(need);
    }

    void LetGo(HashSet<string> need)
    {
        foreach (var key in _grounds.Keys.Where(k => !need.Contains(k.Item2)).ToList())
        {
            if (_grounds[key] is { } g)
            {
                bool combined = key.Item1 == AccessArms.Combined;
                _closed.Add(Closing(key.Item1, key.Item2, g, true) with
                {
                    Shapes = combined ? ShapesOf(g.Scene).ToList() : [],
                });
                foreach (var k in _stands.Keys.Where(k => ReferenceEquals(k.Item1, g)).ToList()) _stands.Remove(k);
                foreach (var k in _sides.Keys.Where(k => ReferenceEquals(k.Item1, g)).ToList()) _sides.Remove(k);
                foreach (var k in _wayBack.Keys.Where(k => ReferenceEquals(k.Item1, g)).ToList()) _wayBack.Remove(k);
            }
            if (_grounds[key] is { } gone) _waysClosed += gone.WayWork;
            _grounds.Remove(key); _moves.Remove((key.Item1, key.Item2));
        }
        LetGoOfEnds(); LetGoOfBoxRuns();
        foreach (var k in _stood.Keys.Where(k => !need.Contains(k.Cell)).ToList()) _stood.Remove(k);
        foreach (var run in _worlds.Values) run.LetGo(need);
    }

    static IEnumerable<ShapeDependency> ShapesOf(AccessScene scene) => scene.ShapesRead.Select(x => new ShapeDependency(x.Path, x.Provider ?? "", x.Sha256 ?? ""));

    AccessUseCost Since(AccessUseCost b)
    {
        var a = Spent();
        return new(a.Seconds - b.Seconds, a.NamingSeconds - b.NamingSeconds, a.ReachesAsked - b.ReachesAsked, a.ReachesWalked - b.ReachesWalked,
                   a.Samples - b.Samples, a.Moves - b.Moves, a.GroundsBuilt - b.GroundsBuilt) { Ways = a.Ways - b.Ways };
    }

    bool Over() => _stopped = _stopped || Options.Budget is { } b && _clock.Elapsed > b || Options.Stop?.Invoke() == true;
    int _built;

    AccessArmBuild Arm(string key)
    {
        if (_arms.TryGetValue(key, out var b)) return b;
        var was = (_step, _stepArm, _stepCell);
        Step("building a setup", key, "");
        try { b = Phase(ref _reading, () => _undo.TryGetValue(key, out var u) ? input.Scenes!.Build(AccessArms.Combined, u.Units, u.Baseline) : input.Scenes!.Build(key, [])); } finally { Step(was._step, was._stepArm, was._stepCell); }
        if (AccessPreviousState.Parse(key)?.Kind is AccessPreviousKind.ModsOwnArm or AccessPreviousKind.MastersAlone or AccessPreviousKind.BaseGame) _built++;
        return _arms[key] = b;
    }

    /// <summary>The walking ground of a room in a setup, for the NPCs <paramref name="who"/> states
    /// (null: nothing is stated of them).</summary>
    AccessNpcGround? Ground(string arm, string cell, AccessNpcWalker? who = null)
    {
        _restsOn.Add((arm, cell));
        var height = who ?? AccessNpcWalker.Unknown;
        if (_grounds.TryGetValue((arm, cell, height), out var g)) return g;
        // brief S2 turn 10 item (3): a room the run did not ask for is never read; a way through it stays open, naming it
        if (!Asked(cell)) return null;
        var view = Arm(arm).View;
        var was = (_step, _stepArm, _stepCell);
        Step("reading a room", arm, cell);
        AccessScene? scene;
        if (_closed.Any(x => x.Arm == arm && x.Cell == cell)) _readAgain++;
        // where the doors stand otherwise: a room without one of those that were moved is the other run's
        if (_world is { } w && !_undo.ContainsKey(arm) && !(view?.Scene(cell)?.DoorsInQuestion.Any(w.Changes) ?? false)) { Step(was._step, was._stepArm, was._stepCell); return _from!.Ground(arm, cell, who); }
        try { scene = Phase(ref _reading, () => view?.Scene(cell) is { } s ? AsItStands(arm, cell, s) : null); } finally { Step(was._step, was._stepArm, was._stepCell); }
        if (input.Cells is { } asked && !asked.Contains(cell)) _readBeyond.Add(new AccessRoomRead(arm, cell));
        // the grounds of one room share its saved moves, each under its own actor's body
        // and, from the table, the samples and the navmesh too
        // a room whose doors stand otherwise is the same room but for what stands near those doors
        var asStored = _world is not null && Table ? _from!.Ground(arm, cell, who) : null;
        AccessNpcMoveStore Moves() => _moves.TryGetValue((arm, cell), out var mv) ? mv : _moves[(arm, cell)] = new(scene!, _cal);
        g = scene is null ? null : OverBare(arm, cell, height, scene) is { } over ? over : Phase(ref _reading, () => Table && asStored is { Table: true, SavedMoves: true } ? new AccessNpcGround(asStored, scene, Moves()) { SavedMoves = SavedMoves, Table = Table } : Table && _grounds.FirstOrDefault(x => x.Key.Item1 == arm && x.Key.Item2 == cell && x.Value is not null).Value is { } room ? new AccessNpcGround(room, height)
            : new AccessNpcGround(scene, _cal, height, Moves()) { SavedMoves = SavedMoves, Table = Table });
        if (g is not null && _bareRun is not null && g.Interrupt is not null) return _grounds[(arm, cell, height)] = g;
        if (g is not null) g.Interrupt = () => { if (_step != "reach" || _stepCell != cell) Step("reach", arm, cell); BeatIfDue(); return Over(); };
        if (g is not null) g.InterruptNaming = () => { BeatIfDue(); return Over(); };
        if (g is not null) Options.GroundBuilt?.Invoke(g);
        if (g is not null) g.Requested = pass => (_served.TryGetValue((arm, cell, pass), out var s) ? s : _served[(arm, cell, pass)] = new(StringComparer.Ordinal)).Add(_serving);
        return _grounds[(arm, cell, height)] = g;
    }

    /// <summary>Whether the run asked for <paramref name="cell"/> (<see cref="AccessCheckInput.Cells"/>; none named: every room).</summary>
    bool Asked(string cell) => input.Cells is null || input.Cells.Contains(cell);

    /// <summary>Why a way into <paramref name="cell"/> through <paramref name="door"/> stays open when the room has no ground:
    /// the run did not ask for it, or its scene could not be read.</summary>
    NotAssessedReason RoomUnread(IAccessArmView view, FormKey door, string cell, string targetName) => !Asked(cell)
        ? NotAssessedReason.Of(NotAssessedCode.RoomNotScanned, ("place", view.Place(cell)), ("target", targetName))
        : NotAssessedReason.Of(NotAssessedCode.DoorSceneUnread, ("object", view.Name(door)), ("place", view.Place(cell)), ("target", targetName));

    // ---- the search counters (plan 13.51, 13.54 (1)) ------------------------------------------------------------------------
    readonly Dictionary<(string Arm, string Cell, AccessPass Pass), HashSet<string>> _served = new();
    readonly List<AccessRoomRead> _readBeyond = new();
    string _serving = "";
    double _evidence;

    /// <summary>The time spent naming why a pass stopped, added to the evidence counter.</summary>
    T Evidence<T>(Func<T> name)
    {
        Step("naming why", _stepArm, _stepCell);
        return Phase(ref _evidence, () => Named(() => { Options.Naming?.Invoke(_serving); return name(); }));
    }

    static bool OfOneUse(Exception ex) => ex is not (NpcBudgetStop or OperationCanceledException or OutOfMemoryException);

    /// <summary>A fault while a reason is named is that use's own. A stop at the time limit, one asked for and the want of memory are the run's.</summary>
    static T Named<T>(Func<T> name)
    {
        try { return name(); }
        catch (Exception ex) when (ex is not NpcNamingFault && OfOneUse(ex)) { throw new NpcNamingFault(ex); }
    }

    /// <summary>The walk made once more with the head room set aside: its own part, and the whole of it with the reading, tables and naming
    /// done during it.</summary>
    double _again, _againWhole; int _secondWalks;

    double TableSeconds() => _pointSeconds + _closed.Select(x => x.Work).Concat(_grounds.Values.OfType<AccessNpcGround>().Select(g => g.Work)).SelectMany(w => w.Values).Sum(w => w.Seconds);
    double PhaseSeconds() => _reading + _evidence + _again + _posing + TableSeconds();

    /// <summary>Runs <paramref name="work"/> and adds its seconds to one phase, less what other phases, or the same one entered again, counted
    /// during it: every second belongs to one phase, so a room's phases never add up to more than the room took.</summary>
    T Phase<T>(ref double phase, Func<T> work)
    {
        double before = PhaseSeconds();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { return work(); }
        finally { double inside = PhaseSeconds() - before; phase += clock.Elapsed.TotalSeconds - inside; }
    }

    NpcUseMeasure MeasuredAgain(AccessCandidateUse c)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); _secondWalks++;
        try { return Phase(ref _again, () => Measure(AccessArms.Combined, c, headRoomAside: true)); } finally { _againWhole += clock.Elapsed.TotalSeconds; }
    }

    AccessSearchWork SearchWork()
    {
        var rows = new List<AccessReachWork>();
        foreach (var room in Worked().GroupBy(g => (Item1: g.Arm, Item2: g.Cell)).OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
            foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
            {
                var w = room.Select(g => g.Work[pass]).ToList();
                if (w.Sum(x => x.Requests) == 0) continue;
                rows.Add(new AccessReachWork(room.Key.Item1, room.Key.Item2, pass, w.Sum(x => x.Requests), w.Sum(x => x.Reaches),
                                             w.SelectMany(x => x.StartSets).Distinct(StringComparer.Ordinal).Count(), w.Sum(x => x.MovesTested), w.Sum(x => x.MovesRepeated),
                                             _served.GetValueOrDefault((room.Key.Item1, room.Key.Item2, pass))?.Count ?? 0, w.Sum(x => x.Seconds)));
            }
        return new AccessSearchWork(rows, _readBeyond.Distinct().ToList(), _evidence)
        {
            // the bodies of one room (one per head-room band) are one row per pass, their work added up
            Tables = Worked().SelectMany(g => g.Rows).GroupBy(t => (t.Setup, t.Cell, t.Pass)).OrderBy(t => t.Key.Setup, StringComparer.Ordinal).ThenBy(t => t.Key.Cell, StringComparer.Ordinal).ThenBy(t => t.Key.Pass)
                .Select(t => t.First() with { Starts = t.Sum(x => x.Starts), Pieces = t.Max(x => x.Pieces), SamplesGrouped = t.Max(x => x.SamplesGrouped), Moves = t.Max(x => x.Moves), BodyTests = t.Sum(x => x.BodyTests), BodyTestsHeadRoomAside = t.Sum(x => x.BodyTestsHeadRoomAside),
                                              TableSeconds = t.Sum(x => x.TableSeconds), SampleScans = t.Sum(x => x.SampleScans), BytesReleased = t.Sum(x => x.BytesReleased) }).ToList(),
            Rooms = _roomCosts, Shares = _shares, RoomsReadAgain = _readAgain,
        };
    }

    public AccessCheckResult Run()
    {
        if (input.Scenes is null)
            return Empty(NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that reads the setups without a scene source")).Sentence);
        var comb = Arm(AccessArms.Combined);
        if (!comb.Built || comb.View is null)
            return Empty($"The combined setup could not be read ({comb.Failure ?? "its scene source gave no scenes"}); check that every plugin of the load order opens.");
        var uses = new List<AccessUseResult>();
        using var timer = Options.Heartbeat is null ? null : new System.Threading.Timer(_ => Beat(), null, Options.HeartbeatInterval, Options.HeartbeatInterval);
        var all = comb.View.Cells.Where(Asked).SelectMany(cell => comb.View.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess)).ToList();
        (double Reading, double Table, double Slowest) room = default; AccessUseCost roomFrom = Spent(); int first = 0; double pointFrom = 0;
        (double Own, double Whole, int Walks) again = default; (double Seconds, int Judgings, int Combined) posed = default; (double Seconds, int Uses) boxes = default;
        var rowsOf = all.Select(u => (u.Use.Target, u.Use.Action, u.Use.ActorOrClass)).ToHashSet();
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            if (i == 0 || all[i - 1].Cell != c.Cell) { posed = (_posing, _judgings, _combined); room = (_reading, TableSeconds(), 0); roomFrom = Spent(); first = i; pointFrom = _pointSeconds; again = (_again, _againWhole, _secondWalks); }
            _serving = c.Use.ToString();
            Step("measuring a use", AccessArms.Combined, c.Cell);
            Options.Progress?.Invoke(new AccessCheckProgress(uses.Count, all.Count, c.Cell, _serving, false));
            AccessUseResult done;
            var before = Spent();
            Options.Point?.Invoke($"before use {i}: {_serving}");
            if (Over()) done = Stopped(comb.View, c);
            else
                try { done = Assess(c); }
                catch (NpcBudgetStop) { done = Stopped(comb.View, c); }
                catch (NpcNamingFault fault) { done = Unnamed(comb.View, c, fault.Message); }
            // a loss names the plugin whose version of the target is used (plan 2.10); its room's scene is already built
            if (AccessCauses.IsLoss(done) && FormKey.TryFactory(c.Use.Target, out var targetKey))
                done = done with { TargetPlugin = comb.View.Scene(c.Cell)?.Refs.FirstOrDefault(r => r.Key == targetKey)?.Plugin };
            // part of what this use costs, and before it is told as done
            WalkOfNamed(i, c, done, rowsOf);
            uses.Add(c.Furniture is null ? done : done with { Furniture = c.Furniture });
            var cost = Since(before);
            Options.Progress?.Invoke(new AccessCheckProgress(uses.Count, all.Count, c.Cell, _serving, !_stopped) { Cost = cost });
            if (i > first) room.Slowest = Math.Max(room.Slowest, cost.Seconds);
            if (ExplainEnds) Explain(done, c);
            // the reaches of a use are kept for its own cause search, and for the explanation of its end, alone
            _reachOf.Clear(); _useAt.Clear(); _legs.Clear(); _walks.Clear(); _rounds.Clear();
            Options.Point?.Invoke($"after use {i}: {_serving}");
            if (i + 1 < all.Count && all[i + 1].Cell == c.Cell) continue;
            if (ExplainEnds) ExplainStarts(comb.View, c.Cell);
            var whole = Since(roomFrom);
            _roomCosts.Add(new AccessRoomCost(c.Cell, i + 1 - first, whole.Seconds, _reading - room.Reading, TableSeconds() - room.Table, whole.NamingSeconds, room.Slowest) 
                { NarrowOpeningSeconds = _pointSeconds - pointFrom, SecondWalkSeconds = _again - again.Own, SecondWalkWholeSeconds = _againWhole - again.Whole, SecondWalks = _secondWalks - again.Walks,
                  DoorPositionSeconds = _posing - posed.Seconds, DoorPositionJudgings = _judgings - posed.Judgings, UsesWithDoorCombinations = _combined - posed.Combined,
                  BoxSeconds = _boxSeconds - boxes.Seconds, UsesJudgedWithBoxes = _boxUses - boxes.Uses });
            boxes = (_boxSeconds, _boxUses);
            // the ground both setups were walked on already, where there is one, so nothing is built for the count alone; the earlier
            // setup goes by the name the comparisons built it under
            string earlierSetup = AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;
            var who = _grounds.Keys.Where(k => k.Item1 == AccessArms.Combined && k.Item2 == c.Cell && _grounds.ContainsKey((earlierSetup, c.Cell, k.Item3))).Select(k => k.Item3).FirstOrDefault();
            if (Options.InputShares && !_stopped && Ground(AccessArms.Combined, c.Cell, who) is { } now && Ground(earlierSetup, c.Cell, who) is { } was)
                _shares.Add(AccessInputShare.Between(AccessArms.Combined, now, AccessArms.WithoutSelection, was, c.Cell));
            if (Table) LetGo(all.Skip(i + 1));
        }
        var own = uses.ToLookup(u => (u.Use.Target, u.Use.Action, u.Use.ActorOrClass));
        for (int i = 0; i < uses.Count; i++)
            if (NamedElsewhere(all[i], own, i) is { Count: > 0 } named)
                uses[i] = uses[i] with { Covers = [.. uses[i].Covers, .. LeftOut(all[i], own, named, uses[i])], NamedElsewhere = named };
        for (int i = 0; i < uses.Count; i++)
        {
            // a user who starts in the room was judged with it: a way from a door, or from another NPC's start, is not that user's
            var u = WithPeopleNotJudged(uses[i], all[i], own); uses[i] = u with { UsersNotReaching = AccessStanding.UsersShort(u, actor => own[(u.Use.Target, u.Use.Action, actor)].Any()) };
        }
        var coverage = AccessStanding.Coverage(uses);
        var answered = new AccessCheckResult(AccessCheckKind.NpcAccess, true, Identity(), uses, [coverage], []) { PaceClaim = AccessSentences.NpcPace, Work = Work(), SearchWork = SearchWork(), Measurements = Measurements(), SwitchesNotRead = Arm(AccessArms.Combined).View?.SwitchesNotRead };
        return input.Base is { } earlier ? answered with { BaseAnswers = Answers(earlier, answered) } : answered;
    }

    /// <summary>A result put together from more than this run's own rooms (rooms whose saved result is used among them), with every row of
    /// <see cref="AccessCheckInput.Base"/> answered from all of it. Whether an object is gone is looked up in this run's own records, never taken from a saved answer.</summary>
    public AccessCheckResult Answered(AccessCheckResult whole) => input.Base is { } earlier ? whole with { BaseAnswers = Answers(earlier, whole) } : whole;

    static string? Refused(AccessCheckResult earlier, AccessCheckResult now, IReadOnlyList<string> fix)
    {
        if (earlier.Configuration is not { } was) return "The earlier result does not name the configuration it ran on.";
        return now.Configuration is { } here ? AccessConfigurationIdentity.RefuseComparison(was, here, fix)?.Text : "This result does not name the configuration it ran on.";
    }

    /// <summary>Every row of an earlier result answered by this run (plan 13.110 ruling 2, <see cref="AccessCheckInput.Base"/>): the
    /// cause still blocks (it is in a proved repair of the use now, or the same loss still has no isolated cause); it no longer
    /// blocks (the use works, or gets past the step it was lost at and the cause alone had repaired it); it is no longer present
    /// (the reference the mod added is not placed any more); or it could not be assessed, with the reason. An absent row is
    /// never read as a repair.</summary>
    IReadOnlyList<AccessRow> Answers(AccessCheckResult earlier, AccessCheckResult done)
    {
        var uses = done.Uses; var check = new AccessRepairCheck(done);
        var found = AccessCauses.Findings([earlier]); var states = new Dictionary<(string Cell, FormKey Navmesh), (AccessNavmeshState? State, string? Why)>();
        var rows = found.Rows.Where(r => r.Use.Kind == AccessCheckKind.NpcAccess).ToList();
        // any difference refuses, the mods compared among them, but for the plugins the caller names as the fix
        var refused = Refused(earlier, done, input.FixPlugins);
        var now = uses.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First(), AccessIdentity.Same);
        // the change a row names, from the repairs of that very use whose evidence holds, proved or likely: what is saved badly there, or for another use, says nothing of it
        var proof = new AccessRepairCheck(earlier);
        RepairUnit? Named(AccessRow row) => earlier.Uses.Where(u => AccessIdentity.Same.Equals(AccessIdentity.Use(u.Use), AccessIdentity.Use(row.Use))).SelectMany(u => proof.Of(u) is var f ? f.Proved.Concat(f.Likely) : []).SelectMany(r => r.Units).FirstOrDefault(u => AccessIdentity.SameSlot.Equals(u.Cause, row.Cause));
        return rows.Select(r => r with { Status = Status(r) }).ToList();

        RowStatus Status(AccessRow row)
        {
            if (refused is not null) return AccessRecheck.Answer(row, null, null, refused);
            if (!now.TryGetValue(AccessIdentity.Use(row.Use), out var u)) return AccessRecheck.Answer(row, null, null, AccessRecheck.Missing(AccessRecheck.UnderAnotherPackage(row.Use, uses)));
            // with those of the use's other rows: every change of its proved repairs has its own record
            var units = row.ProvedTogether?.SelectMany(x => x).Concat(rows.Where(r => AccessIdentity.Same.Equals(AccessIdentity.Use(r.Use), AccessIdentity.Use(row.Use))).Select(Named).OfType<RepairUnit>()).DistinctBy(x => x.Identity).OrderBy(x => x.Identity, StringComparer.Ordinal).Select(x => Record(row, x)).ToList();
            return AccessRecheck.Answer(row, u, check.Of(u), gone: () => (Named(row) is { } unit ? Gone(row, unit) : default) with { Beside = AccessRecheck.Beside(row).Select(Unknown).FirstOrDefault(x => x is not null) }) with { Units = units };
        }

        // whatever a change did to a placed object, whether it stands there now is not known where its switch could not be read; said in this setup's own spelling of the object, not in the earlier result's
        string? Unknown(RepairUnit unit) => unit.Kind == RepairUnitKind.PlacedReference && FormKey.TryFactory(unit.FormKey, out var k) && Arm(AccessArms.Combined).View is { } view && view.AtLoad(k) == AccessAtLoad.NotDecided
            ? view.SwitchesNotRead?.FirstOrDefault(x => AccessIdentity.SameSlot.Equals(x.Reference, k.ToString()))?.Said ?? new AccessSwitchNotRead(k.ToString(), view.Name(k), view.SwitchUnread(k)?.Said ?? "another object, and that chain could not be read to its end").Said : null;

        // measured absence: the combined setup's own records of the reference the mod had added delete it or switch it off, and the room they give it was read. That the scene of the room holds no such object is
        // no evidence: one whose switch could not be read may be left out of it
        AccessCauseNow Gone(AccessRow row, RepairUnit unit)
        {
            if (Unknown(unit) is { } unknown) return new() { Unknown = unknown };
            if (unit.Kind == RepairUnitKind.NavmeshRecord) return PutBack(row, unit) is var (match, why) && match is not null ? new(AccessNavmeshProof.PutBack, null) { Navmesh = match } : new() { NotShown = why };
            if (unit is not { Kind: RepairUnitKind.PlacedReference, Undo: UndoKind.ReferenceRemoved } || !FormKey.TryFactory(unit.FormKey, out var k) || Arm(AccessArms.Combined).View is not { } view) return default;
            if (view.CellOf(k) is not { } room || view.AtLoad(k) is not { } at) return new(null, "no room is known for it in this scan");
            if (!Read(room)) return new(null, $"{view.Place(room)} could not be read");
            return at switch
            {
                AccessAtLoad.Deleted => new(AccessRecheck.Absent, null), AccessAtLoad.Off => new(AccessRecheck.SwitchedOff, null), _ => default,
            };
        }

        // the same of one change of a set that was proved only together, with its presence where the records give it: what a warning over the whole set rests on
        AccessUnitNow Record(AccessRow row, RepairUnit unit)
        {
            AccessUnitNow NotKnown(string? why) => new(unit.Identity, AccessUnitState.NotKnown) { Why = why };
            if (Unknown(unit) is { } unknown) return NotKnown(unknown);
            if (unit.Kind == RepairUnitKind.NavmeshRecord) return PutBack(row, unit) is var (match, why) && match is not null ? new(unit.Identity, AccessUnitState.PutBack) { Navmesh = match } : NotKnown(why);
            if (unit is not { Kind: RepairUnitKind.PlacedReference, Undo: UndoKind.ReferenceRemoved } || !FormKey.TryFactory(unit.FormKey, out var k) || Arm(AccessArms.Combined).View is not { } view) return NotKnown(null);
            string Open(string why) => $"Whether {view.Name(k)} is still there could not be established: {why}.";
            if (view.CellOf(k) is not { } room || view.AtLoad(k) is not { } at) return NotKnown(Open("no room is known for it in this scan"));
            if (!Read(room)) return NotKnown(Open($"{view.Place(room)} could not be read"));
            return at switch
            {
                AccessAtLoad.Deleted => new(unit.Identity, AccessUnitState.Deleted), AccessAtLoad.Off => new(unit.Identity, AccessUnitState.SwitchedOff),
                AccessAtLoad.On => new(unit.Identity, AccessUnitState.There) { ChangedBy = view.WinnerPlugin(k) is { } by && !AccessIdentity.SameSlot.Equals(by, unit.Plugin) ? by : null },
                _ => NotKnown(null),
            };
        }

        // a navmesh edit put back: this setup's own winning records give the navmesh the state that the proved repairs of that very use walked. Which plugin gives it is not asked
        (AccessNavmeshMatch? Match, string? Why) PutBack(AccessRow row, RepairUnit unit)
        {
            if (!AccessNavmeshProof.IsEdit(unit)) return (null, AccessNavmeshProof.Added);
            if (AccessNavmeshProof.Kept(found.Findings, row, unit.Identity) is var (kept, none) && kept is null) return (null, none);
            if (Arm(AccessArms.Combined).View is not { } view || !Read(kept.Cell) || view.Scene(kept.Cell) is not { } scene || !FormKey.TryFactory(unit.FormKey, out var k)) return (null, AccessNavmeshProof.Unread("its room could not be read"));
            var (now, why) = states.TryGetValue((kept.Cell, k), out var had) ? had : states[(kept.Cell, k)] = AccessNavmeshState.Of(scene, k);
            return now is null ? (null, AccessNavmeshProof.Unread(why!)) : now == kept ? (new(kept, now), null) : (null, AccessNavmeshProof.Differs);
        }

        bool Read(string cell) => _closed.Any(x => x.Arm == AccessArms.Combined && x.Cell == cell) || Ground(AccessArms.Combined, cell) is not null;
    }

    /// <summary>The run's configuration identity (plan 2.10, brief S2 turn 13 item 1), made once from the run's own inputs: the
    /// calibration file's hash, the movement setup, the marker table's hash, the model version, the arms and selection record,
    /// and every shape the combined setup's rooms read in this run (path, provider, content hash), each once.</summary>
    AccessConfigurationIdentity Identity()
    {
        var shapes = AccessConfigurationIdentity.Listed(_grounds.Where(g => g.Key.Item1 == AccessArms.Combined && g.Value is not null).Select(g => g.Value!.Scene).Distinct()
                             .SelectMany(ShapesOf).Concat(_closed.SelectMany(x => x.Shapes)));
        return new AccessConfigurationIdentity(_cal.Sha256, input.Setup, shapes, input.MarkerTableSha256, input.ModelVersion) { Arms = input.Arms, PastHeadRoom = input.PastHeadRoom };
    }

    /// <summary>A use the run did not finish because it stopped at its budget: open, never out of reach.</summary>
    AccessUseResult Stopped(IAccessArmView view, AccessCandidateUse c)
    {
        string target = FormKey.TryFactory(c.Use.Target, out var t) ? view.Name(t) : c.Use.Target;
        double seconds = Options.Budget?.TotalSeconds ?? _clock.Elapsed.TotalSeconds;
        return Unfinished(c, NotAssessedReason.Of(NotAssessedCode.RunBudgetReached, ("seconds", Num((float)seconds)), ("place", view.Place(c.Cell)), ("target", target)));
    }

    /// <summary>A use whose reason could not be named, with what failed: open, and never kept as an answer (AccessSavedRun).</summary>
    AccessUseResult Unnamed(IAccessArmView view, AccessCandidateUse c, string what)
    {
        // the names may be what could not be read: then the use is told of by its keys
        static string Or(Func<string> name, string key) { try { return name(); } catch (Exception ex) when (OfOneUse(ex)) { return key; } }
        var why = NotAssessedReason.Of(NotAssessedCode.ReasonNotNamed, ("place", Or(() => view.Place(c.Cell), c.Cell)),
            ("target", Or(() => FormKey.TryFactory(c.Use.Target, out var t) ? view.Name(t) : c.Use.Target, c.Use.Target)), ("why", Cause(what)));
        try { return Unfinished(c, why); }
        catch (Exception ex) when (OfOneUse(ex)) { return NotJudged(c, why); }
    }

    /// <summary>What a fault said, as part of a sentence.</summary>
    static string Cause(string what) => string.Join(" ", what.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.') is { Length: > 0 } said ? said : "no cause was given";

    AccessUseResult Unfinished(AccessCandidateUse c, NotAssessedReason why) => Whom(NotJudged(c, why), c);
    static AccessUseResult NotJudged(AccessCandidateUse c, NotAssessedReason why) =>
        new(c.Use, c.Cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), [], [], [], null, c.Evidence.ToString(), []) { OriginName = c.OriginName, Assessment = AccessAssessment.Unassessed };

    /// <summary>Whom a use's verdict speaks for (plan 13.70 (3), (4)): the NPCs its input lists, and the creatures and mannequins
    /// it did not judge.</summary>
    AccessUseResult Whom(AccessUseResult r, AccessCandidateUse c)
    {
        var elsewhere = Elsewhere(c);
        var named = Arm(AccessArms.Combined).View;
        var here = Judged(c);
        return r with { Users = c.Users, TargetName = PlainName(named), PlaceName = named?.Place(c.Cell) is { } place && place != c.Cell ? place : null,
                        SpeaksFor = here?.Count(a => a.KnownNpc && !Unjudged(a)), SpeaksForNotRead = here?.Count(a => !a.KnownNpc && a.Possible is null && a.Members is not { Gap: null } && !Unjudged(a)), FactionMembersRead = here?.Any(a => a.Members is { Gap: null }) == true ? true : null, SpeaksForPossible = here?.Count(a => a.Possible is not null) is > 0 and var listed ? listed : null, NotTraced = [.. elsewhere.Select(a => a.Actor.ToString())], CreaturesNotJudged = c.CreaturesNotJudged + Apart(AccessSpokenForKind.Creature),
                        MannequinsNotJudged = c.MannequinsNotJudged + Apart(AccessSpokenForKind.Mannequin), DeadNotJudged = c.DeadNotJudged + (here?.Count(a => a.StartsDead) ?? 0) };

        // one the use is named for whose own records say it is no person or is dead: counted as such, and never as an NPC or as one not read
        static bool Unjudged(AccessUseActor a) => a.NotAPerson is not null || a.StartsDead;
        int Apart(AccessSpokenForKind kind) => here?.Count(a => a.NotAPerson == kind) ?? 0;

        // the view names an object "editor id (form key)", and its form key twice where it has no editor id
        string? PlainName(IAccessArmView? view) => FormKey.TryFactory(c.Use.Target, out var t) && view?.Name(t).Replace($" ({t})", "", StringComparison.Ordinal) is { Length: > 0 } plain
            && plain != t.ToString() ? plain : null;
    }

    /// <summary>Whom a use is judged for in the combined setup: the one list its measure, its cause search, its counts and its words are made from. Those a record names who start in another room are not on it:
    /// nothing of their bodies or their ways is part of this use.</summary>
    IReadOnlyList<AccessUseActor>? Judged(AccessCandidateUse c) => Arm(AccessArms.Combined).View is { } view ? Here(c.Actors, view, c.Cell, c) : c.Actors;

    static IReadOnlyList<AccessUseActor>? Here(IReadOnlyList<AccessUseActor>? actors, IAccessArmView view, string cell, AccessCandidateUse c) =>
        actors is null || !AccessActors.IsToken(c.Use.ActorOrClass) ? actors : [.. actors.Where(a => a.Possible is not { Npcs: 0 } && (a.Actor.IsNull || view.CellOf(a.Actor) == cell))];

    /// <summary>The one NPC that owns the target of a use by the room's NPCs and starts outside its room in the setup <paramref name="view"/>, as that setup's records have that NPC: asked for room over the way beside <paramref name="here"/>,
    /// and no evidence of a walk, a start or a stop.</summary>
    static IReadOnlyList<AccessUseActor>? WithOwner(IReadOnlyList<AccessUseActor>? here, IReadOnlyList<AccessUseActor>? actors, IAccessArmView? view, string? cell, AccessCandidateUse c) =>
        here is null || actors is null || view is null || cell is null || !AccessActors.IsToken(c.Use.ActorOrClass) ? here
            : [.. here, .. actors.Where(a => a.AsOwner is not null && view.CellOf(a.Actor) != cell).Select(a => new AccessUseActor(FormKey.Null, a.Name, null, null, 1, AccessActorTie.Named) { KnownNpc = false, Members = a.AsOwner })];

    /// <summary>For a use by the room's NPCs: those a record names for it who are not placed in the room in the combined setup.</summary>
    IReadOnlyList<AccessUseActor> Elsewhere(AccessCandidateUse c)
    {
        if (!AccessActors.IsToken(c.Use.ActorOrClass) || c.Actors is not { } actors || Arm(AccessArms.Combined).View is not { } view) return [];
        return [.. actors.Where(a => !a.Actor.IsNull && view.CellOf(a.Actor) != c.Cell).DistinctBy(a => a.Actor)];
    }

    /// <summary>The sentences about the NPCs a record names for the use who start in another room. Said when every use of the run has its result: whether such an NPC has a row of its own, for this action on this
    /// target, and whether that row is assessed, is read off those results and never taken for granted.</summary>
    IEnumerable<string> LeftOut(AccessCandidateUse c, ILookup<(string Target, string Action, string Actor), AccessUseResult> rows, IReadOnlyList<AccessNamedElsewhere> named, AccessUseResult its)
    {
        if (Arm(AccessArms.Combined).View is not { } view || !FormKey.TryFactory(c.Use.Target, out var t)) yield break;
        foreach (var a in Elsewhere(c))
        {
            // whether room over a way bears on the result is what its own reasons say, never that a need is saved with it
            if (AccessPlayer.Is(a.Actor)) { yield return AccessSentences.PlayerOwns(view.Name(t), its.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(its.Outcome.Reason).Any(r => r is not null && NotAssessedReason.HeadRoomCodes.Contains(r.Code) && r.Parts.ContainsKey("height"))).Text; continue; }
            var own = rows[(c.Use.Target, c.Use.Action, a.Actor.ToString())].OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal)
                .Select(u => (u.OriginName ?? u.Use.OriginOrPackage, u.Outcome)).ToList();
            yield return AccessSentences.DoesNotCover(a.Name, view.Name(t), a.StartsIn, a.Owner, a.NamedBy, own, own.Count > 0 ? null : named.First(n => n.Actor == a.Actor.ToString()),
                a.AsOwner is not { } asks || asks.Bodies.Count == 0 && asks.Gap is null ? null : asks.Gap is null && its.HeadRoom is not null, view.AtLoad(a.Actor), a.OutdoorCell is not null).Text;
        }
    }

    /// <summary>Set while the walk of a named NPC with no row is measured: its loss is said without a search for its cause, which only a row shows.</summary>
    bool _walkOnly;
    readonly Dictionary<(int Use, FormKey Actor), (AccessOutcome Outcome, IReadOnlyList<string> Rooms)> _namedWalks = new();

    /// <summary>For a use that works for the room's NPCs: the walk of each NPC a record names for it who starts elsewhere and has no row for this action on this target, from its own start, measured as a named NPC's
    /// row is and within the rooms the run was asked for. It is kept beside the use and is no row; that a record sends the NPC there is never said.</summary>
    void WalkOfNamed(int i, AccessCandidateUse c, AccessUseResult done, IReadOnlySet<(string Target, string Action, string Actor)> rows)
    {
        if (done.Outcome.Kind != AccessOutcomeKind.Accessible || Arm(AccessArms.Combined).View is not { } view) return;
        foreach (var a in Elsewhere(c).Where(a => a.StartsIn is not null && !rows.Contains((c.Use.Target, c.Use.Action, a.Actor.ToString()))))
        {
            var walk = c with { Use = c.Use with { ActorOrClass = a.Actor.ToString() }, Actors = [a with { Tie = AccessActorTie.Named }], SpeaksFor = null, ActorPlace = a.OutdoorCell is { } outside ? $"outdoors ({outside})" : view.CellOf(a.Actor), ActorOutdoors = a.OutdoorCell is not null };
            var (serving, head, walkers, starters) = (_serving, _head, _walkers, _starters); _serving = walk.Use.ToString(); _walkOnly = true; AccessUseResult its;
            try { its = Over() ? Stopped(view, walk) : Assess(walk); }
            catch (NpcBudgetStop) { its = Stopped(view, walk); }
            catch (NpcNamingFault fault) { its = Unnamed(view, walk, fault.Message); }
            finally { _walkOnly = false; (_serving, _head, _walkers, _starters) = (serving, head, walkers, starters); }
            _namedWalks[(i, a.Actor)] = (its.Outcome, [.. _restsOn.Select(x => x.Cell).Append(view.CellOf(a.Actor)).OfType<string>().Where(r => r != c.Cell).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }
    }

    /// <summary>The NPCs of <see cref="LeftOut"/> as facts, each with its one answer: that of its own rows, else of <see cref="WalkOfNamed"/>.</summary>
    IReadOnlyList<AccessNamedElsewhere> NamedElsewhere(AccessCandidateUse c, ILookup<(string Target, string Action, string Actor), AccessUseResult> rows, int i) =>
        [.. Elsewhere(c).Select(a =>
        {
            var own = rows[(c.Use.Target, c.Use.Action, a.Actor.ToString())].OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
            var walk = _namedWalks.TryGetValue((i, a.Actor), out var w) ? w : default;
            var (outcome, why, foundIn) = AccessStanding.Of(own.Count > 0 ? own.Select(u => u.Outcome) : walk.Outcome is { } o ? [o] : []);
            return new AccessNamedElsewhere(a.Actor.ToString(), a.Name, c.Use.Action, c.Use.Target, a.StartsIn, a.Owner, a.NamedBy, outcome, why) { Rooms = own.Count > 0 ? [] : walk.Rooms ?? [], OwnRow = own.Count > 0, FoundIn = foundIn };
        })];

    /// <summary>The placed starts of a use by the room's NPCs that are not one known NPC's own, whether the use was got to from them or not.</summary>
    IReadOnlyList<AccessStartNotOneNpc>? NotOneNpc(AccessCandidateUse c, NpcStepResult? strict)
    {
        if (strict is null || !AccessActors.IsToken(c.Use.ActorOrClass)) return null;
        var placed = strict.ReachedFrom.Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject).Concat(strict.NotReaching.Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject)).ToHashSet(StringComparer.Ordinal);
        var them = (Judged(c) ?? []).Where(a => placed.Contains(a.Actor.ToString()) && (a.NotAPerson is not null || a.StartsDead || a.Possible is not null || !a.KnownNpc)).DistinctBy(a => a.Actor)
            .Select(a => new AccessStartNotOneNpc(a.Actor.ToString(), a.NotAPerson is not null || a.StartsDead ? AccessStartFill.Nobody : a.Possible is not null ? AccessStartFill.LevelledList : AccessStartFill.NotRead)).ToList();
        return them.Count > 0 ? them : null;
    }

    /// <summary>A use by the room's NPCs with the persons the records send to its object whose way there was not judged, whoever else it is judged for. Judged are the NPCs the use starts from, those named for it who start in
    /// another room, and those with a row of their own for it. Where NPCs were judged, only a person who is there at load is said: that others may be sent, or that the users were not all read, takes nothing from what the result says of the
    /// NPCs it speaks for. Where the check starts from nobody, every person is.</summary>
    AccessUseResult WithPeopleNotJudged(AccessUseResult r, AccessCandidateUse c, ILookup<(string Target, string Action, string Actor), AccessUseResult> rows)
    {
        if (!AccessActors.IsToken(c.Use.ActorOrClass) || r.Outcome.Kind == AccessOutcomeKind.OnlyCreatures || c.Users is not { People.Count: > 0 } users || !FormKey.TryFactory(c.Use.Target, out var t) || Arm(AccessArms.Combined).View is not { } view) return r;
        bool fromNobody = c.Actors is { Count: 0 } && c.CreaturesNotJudged == 0;
        var judged = (Judged(c) ?? []).Concat(Elsewhere(c)).Select(a => a.Actor.ToString()).ToHashSet(StringComparer.Ordinal);
        var left = users.People.Where(p => (fromNobody || p.AtLoad == AccessAtLoad.On) && !judged.Contains(p.Actor) && !rows[(c.Use.Target, c.Use.Action, p.Actor)].Any()).ToList();
        return r with { Outcome = r.Outcome with { UsersNotJudged = left.Count == 0 ? null : AccessSentences.WhomTheRecordsSend(users with { Kind = AccessUsersKind.People, People = left }, view.Name(t)) } };
    }

    /// <summary>What a use's result covers and leaves out, in words (<see cref="AccessUseResult.Covers"/>).</summary>
    IReadOnlyList<string> CoverOf(AccessCandidateUse c, IReadOnlyList<AccessStart> from)
    {
        if (Arm(AccessArms.Combined).View is not { } view || !FormKey.TryFactory(c.Use.Target, out var t)) return [];
        var its = (c.Actors ?? []).Where(a => !AccessActors.IsToken(c.Use.ActorOrClass) || a.Actor.IsNull || view.CellOf(a.Actor) == c.Cell);
        var said = AccessPossibleNpcs.Said(its, view.Name(t)).ToList();
        if (!AccessActors.IsToken(c.Use.ActorOrClass)) return said;
        if (from.Count > 0 && c.TargetKind != AccessTargetKind.LoadDoor && from.All(s => s.Kind == AccessStartKind.DoorArrival))
            said.Add(AccessSentences.CoversFromDoors(string.Join(" and ", from.Select(s => view.Name(FormKey.Factory(s.Subject)))), view.Name(t)).Text);

        return said;
    }

    /// <summary>What stands on the places doors bring an NPC out at, met on the ways a lost use was followed by, where the ground there does not
    /// lead on to the use: the loss was measured without them.</summary>
    IReadOnlyList<string> BlockedLandings(AccessCandidateUse c) =>
        !_legs.TryGetValue((AccessArms.Combined, c.Use.ToString(), AccessPass.Generous), out var leg) || Arm(AccessArms.Combined).View is not { } view || !FormKey.TryFactory(c.Use.Target, out var t) ? []
            : [.. leg.Way.Aside.Distinct().OrderBy(a => a.Door.ToString(), StringComparer.Ordinal)
                .Select(a => ArrivalWhy(view, Ground(AccessArms.Combined, a.Cell, leg.Who)!, a.Door, a.At, a.Cell, view.Name(t), getsThere: false, NotAssessedReason.LinkEnds).Established)];

    static AccessCheckResult Empty(string why) =>
        new(AccessCheckKind.NpcAccess, true, null, [], [new AccessCoverage(why, 0, new Dictionary<NotAssessedCode, int>(), new Dictionary<string, int>())], []);

    // ---- the decision (10R.4, 10R.5 (a), 13.1) ------------------------------------------------------------------------------

    /// <summary>What a use's one named actor is in a setup, by its own records there, when it is not known to be a living person (null: it is, or a levelled list picks it, whose NPCs are asked about one by one).</summary>
    static string? NoPerson(AccessCandidateUse c, IReadOnlyList<AccessUseActor>? actors) => AccessActors.IsToken(c.Use.ActorOrClass) || actors is not [{ Possible: null } a] ? null
        : a.StartsDead ? "dead when the room loads" : a.NotAPerson == AccessSpokenForKind.Mannequin ? "a mannequin" : a.NotAPerson is not null ? "a creature"
        : !a.KnownNpc ? "an actor whose kind is not read" : null;

    /// <summary>Why nothing is measured of a use named for one actor whose presence in a setup is not read, given the setup in words (null: of the
    /// setup that is judged); null where it is read, and where the setup itself says that it does not decide it: then the use is measured as far as it goes, and <see cref="Undecided"/> names the NPC, where it
    /// starts and the exact switch, beside whatever else withholds the use.</summary>
    static Func<string?, NotAssessedReason>? PresenceUnread(IAccessArmView view, AccessCandidateUse c, IReadOnlyList<AccessUseActor>? actors) =>
        AccessActors.IsToken(c.Use.ActorOrClass) || actors is not [{ PresenceUnread: true } a] || view.AtLoad(a.Actor) == AccessAtLoad.NotDecided || view.CellOf(a.Actor) is not { } room ? null
            : setup => NotAssessedReason.Of(NotAssessedCode.NpcPresenceUnread, [("actor", view.Name(a.Actor)), ("start", view.Place(room)), ("target", FormKey.TryFactory(c.Use.Target, out var t) ? view.Name(t) : c.Use.Target),
                .. setup is null ? Array.Empty<(string, string)>() : [("setup", setup)]]);

    /// <summary>A use named for one actor that is not known to be a living person, or to be there: not judged, and no walk of it is measured.</summary>
    AccessUseResult? NamedForNoPerson(AccessCandidateUse c)
    {
        if (Arm(AccessArms.Combined).View is not { } view) return null;
        AccessUseResult Open(NotAssessedReason why) => Whom(new AccessUseResult(c.Use, c.Cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), [], [], [], null, c.Evidence.ToString(), [])
                    { OriginName = c.OriginName, Assessment = AccessAssessment.Unassessed }, c);
        if (NoPerson(c, c.Actors) is not { } what) return PresenceUnread(view, c, c.Actors) is { } mayBe ? Open(mayBe(null)) : null;
        var actor = c.Actors![0];
        var parts = (Actor: ("actor", actor.Name), Target: ("target", FormKey.TryFactory(c.Use.Target, out var t) ? view.Name(t) : c.Use.Target));
        var why = actor.StartsDead ? NotAssessedReason.Of(NotAssessedCode.NpcStartsDead, parts.Actor, ("start", view.CellOf(actor.Actor) is { } room ? view.Place(room) : "a place outdoors"), parts.Target)
            : actor.NotAPerson is null ? NotAssessedReason.Of(NotAssessedCode.NpcKindUnread, parts.Actor, ("why", actor.NotReadWhy?.TrimEnd('.') ?? $"The records read do not say whether {actor.Name} is a person"), parts.Target)
            : NotAssessedReason.Of(NotAssessedCode.NpcNotAPerson, parts.Actor, ("what", what), parts.Target);
        return Open(why);
    }

    /// <summary>The rooms read for the use being judged, in every setup its verdict was compared with.</summary>
    readonly HashSet<(string Arm, string Cell)> _restsOn = new();
    readonly HashSet<string> _undecidedRooms = new(StringComparer.Ordinal);
    int _withheld;

    /// <summary>Why a use has nobody to be judged for: only animals and monsters are tied to it, or only a list that holds no NPC; null for every other use.</summary>
    NotAssessedReason? NobodyToJudge(AccessCandidateUse c)
    {
        if (c.Actors is not { } all || Arm(AccessArms.Combined).View is not { } view || !FormKey.TryFactory(c.Use.Target, out var t)) return null;
        if (all.Count > 0 && all.All(a => a.Possible is { Npcs: 0 })) return NotAssessedReason.Of(NotAssessedCode.NpcListEmpty, ("list", string.Join(" and ", all.Select(a => a.Possible!.List).Distinct(StringComparer.Ordinal))), ("target", view.Name(t)));
        return AccessActors.IsToken(c.Use.ActorOrClass) && all.Count == 0 && c.CreaturesNotJudged > 0
            ? NotAssessedReason.Of(NotAssessedCode.NpcOnlyCreatures, [.. c.Users is { Kind: AccessUsersKind.People } ? new[] { ("user", "a person") } : [], ("kinds", c.MannequinsNotJudged > 0 || c.SpeaksFor?.Actors.Any(a => a.OrMannequin) == true ? "animals, monsters or mannequins" : "animals or monsters"), ("target", view.Name(t))]) : null;
    }

    /// <summary>A use of an object to which the records send animals or monsters only, whoever stands in its room: no walk of an NPC is measured for it, and what else is unread of the room has no part in it. The room
    /// itself is read, as its shapes belong to the scan's identity.</summary>
    AccessUseResult? ForCreatures(AccessCandidateUse c)
    {
        if (c.Users is not { Kind: AccessUsersKind.CreaturesOnly } users) return null;
        Ground(AccessArms.Combined, c.Cell);
        return Whom(new AccessUseResult(c.Use, c.Cell, new AccessOutcome(AccessOutcomeKind.OnlyCreatures, AccessStep.Start), [], [], [], null, c.Evidence.ToString(), [])
                    { OriginName = c.OriginName, Assessment = AccessAssessment.Unassessed, Users = users }, c)
            // no walk was made, so the row speaks for no person; the animals, mannequins and dead of the room stay as what stands there
            with { SpeaksFor = null, SpeaksForNotRead = null, SpeaksForPossible = null, FactionMembersRead = null, NotTraced = [] };
    }

    AccessUseResult NotJudgedFor(AccessCandidateUse c, NotAssessedReason why) => Unfinished(c, why) with { Covers = CoverOf(c, []) };

    /// <summary>For a room's use nobody is judged for: whether no earlier setup it would be compared with can add a reason to its row (<see cref="Undecided"/>). Each of them is built already and lists no unread
    /// switch in the room of the use or in the room it has the target in; no setup is built for this question, and where one is not built or does not say, the answer is no. The room of the use is read, as its
    /// shapes belong to the scan's identity.</summary>
    bool NothingUnreadBefore(AccessCandidateUse c) =>
        Ground(AccessArms.Combined, c.Cell) is not null && FormKey.TryFactory(c.Use.Target, out var target) && Before(AccessArms.Combined, c).All(p =>
            _arms.TryGetValue(p.Key, out var then) && then is { Built: true, View: { SwitchesNotRead: { } unread } view }
            && !unread.Any(x => !FormKey.TryFactory(x.Reference, out var k) || view.CellOf(k) is not { } room || room == c.Cell || room == view.CellOf(target)));

    AccessUseResult Assess(AccessCandidateUse c)
    {
        _restsOn.Clear();
        if (ForCreatures(c) is { } theirs) return theirs;
        if (c.Furniture is { } furniture && AccessSeatRead.UnreadFlags(furniture.Markers) is { } flags)
        {
            // This use cannot be measured even in a different door position. Read
            // the room for reuse and keep any separate question about presence.
            Ground(AccessArms.Combined, c.Cell);
            _restsOn.Add((AccessArms.Combined, c.Cell));
            var name = Arm(AccessArms.Combined).View!.Name(FormKey.Factory(c.Use.Target));
            var held = NotJudgedFor(c, NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured, ("target", name), ("flags", flags)));
            Options.RestsOn?.Invoke(c.Use, [.. _restsOn.Order()]);
            return Undecided(c, held);
        }
        var done = WithBoxes(c, AsRead(c));
        _restsOn.Add((AccessArms.Combined, c.Cell));
        done = InEveryPosition(c, done);
        Options.RestsOn?.Invoke(c.Use, [.. _restsOn.Order()]);
        // the sentence is made of what the row says in the end, so that none is left where an object nobody read takes the clear way back
        done = Undecided(c, done);
        return done.DoorsNotInEveryCombination is { } doors ? done with { Covers = [.. done.Covers, AccessSentences.DoorsNotInEveryCombination(doors, Arm(AccessArms.Combined).View!.Name(FormKey.Factory(c.Use.Target)))] } : done;
    }

    /// <summary>A use's verdict where a room it rests on holds an object of which the records do not decide whether it is there: not assessed, whatever was measured with the object in the room or out of it.
    /// An NPC of whom that is not known counts for the uses that speak for it.</summary>
    AccessUseResult Undecided(AccessCandidateUse c, AccessUseResult done)
    {
        string who = c.Use.ActorOrClass;
        var found = new List<(string Arm, string Cell, AccessUndecidedRef Ref)>();
        // the target and the NPC themselves are asked for by name: a marker with no shape is a target like any other, and an NPC may start in a room this scan was not asked to read
        foreach (var arm in _restsOn.Select(x => x.Arm).Distinct(StringComparer.Ordinal).OrderBy(a => a == AccessArms.Combined ? 0 : 1).ThenBy(a => a, StringComparer.Ordinal).ToList())
            foreach (string id in new[] { c.Use.Target, who })
                if (FormKey.TryFactory(id, out var k) && Arm(arm).View is { } seen && seen.AtLoad(k) == AccessAtLoad.NotDecided && seen.CellOf(k) is { } room)
                {
                    _undecidedRooms.Add(room);
                    found.Add((arm, room, new AccessUndecidedRef(k, seen.WinnerPlugin(k) ?? k.ModKey.FileName.String, AccessRefRole.NoShape, seen.SwitchUnread(k))));
                }
        foreach (var (arm, cell) in _restsOn.OrderBy(x => x.Arm == AccessArms.Combined ? 0 : 1).ThenBy(x => x.Cell == c.Cell ? 0 : 1).ThenBy(x => x.Arm, StringComparer.Ordinal).ThenBy(x => x.Cell, StringComparer.Ordinal).ToList())
        {
            if (!Asked(cell) || Arm(arm).View is not { } view || view.Scene(cell) is not { Undecided: { Count: > 0 } undecided }) continue;
            _undecidedRooms.Add(cell);
            found.AddRange(undecided.Where(u => u.Role != AccessRefRole.Actor || u.Key.ToString() == who || AccessActors.IsToken(who) && (ActorsIn(arm, view, view.CellOf(FormKey.Factory(c.Use.Target)), c) is not { } tied || tied.Any(a => a.Actor == u.Key)))
                                    .OrderBy(u => u.Key.ToString() == c.Use.Target || u.Key.ToString() == who ? 0 : 1).ThenBy(u => u.Key.ToString(), StringComparer.Ordinal).Select(u => (arm, cell, u)));
        }
        if (found.Count == 0) return done;
        _withheld++;
        var self = found.Where(f => f.Ref.Key.ToString() == c.Use.Target || f.Ref.Key.ToString() == who).Take(1).ToList();
        var first = self.Count > 0 ? self[0] : found[0];
        int others = found.Select(f => f.Ref.Key).Distinct().Count() - 1;
        var why = NotKnownThere(first.Arm, first.Cell, first.Ref, others, c);
        // every other reason stands beside it, a room that was not read as well; only what says that the object or the NPC is not there is taken back
        var was = done.Outcome;
        var outcome = was is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } reason } && reason.Code is not (NotAssessedCode.NotImplemented or NotAssessedCode.NpcNotThereAtLoad or NotAssessedCode.ObjectPresenceUnread)
            ? NotAssessedOrder.Outcome(ActorClass.Npc, [(AccessStep.Start, why), (was.Step, reason), .. was.AlsoWithheldBy.Select(x => (x.Step, x.Reason))])
            : new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, why);
        return done with { Outcome = outcome with { TiedToNobody = was.TiedToNobody, UsersNotJudged = was.UsersNotJudged }, Assessment = AccessAssessment.Unassessed, Repairs = [], Needed = [], Search = null, WorkedTogether = [], Notes = [], WayNotProved = null, NotReachedFrom = null, StartsNotOneNpc = null, DoorsNotInEveryCombination = null };
    }

    /// <summary>That the records do not decide whether <paramref name="there"/> is in its room, with the switch it hangs on and why that cannot be read.</summary>
    NotAssessedReason NotKnownThere(string arm, string cell, AccessUndecidedRef there, int others, AccessCandidateUse c)
    {
        var its = Arm(arm).View!;
        return NotAssessedReason.Of(NotAssessedCode.ObjectPresenceUnread, ("object", its.Name(there.Key)), ("mod", there.Plugin), ("place", its.Place(cell)),
            ("switch", (there.Switch?.Said ?? "another object, and that chain could not be read to its end")
                       + (others == 0 ? "" : $", and {(others == 1 ? "1 other object hangs" : $"{others.ToString(CultureInfo.InvariantCulture)} other objects hang")} on switches that could not be read either")),
            ("setup", arm == AccessArms.Combined ? "in this load order" : "in the setup this load order is compared with"),
            ("target", FormKey.TryFactory(c.Use.Target, out var t) ? Arm(AccessArms.Combined).View!.Name(t) : c.Use.Target));
    }

    AccessUseResult AsRead(AccessCandidateUse c)
    {
        var use = c.Use;
        if (NamedForNoPerson(c) is { } nobodys) return nobodys;
        // nobody is judged for the use, whatever a walk to it shows: none is measured, unless what the measuring reads of an earlier setup may have a part in the row
        if (NobodyToJudge(c) is { Code: NotAssessedCode.NpcOnlyCreatures } none && NothingUnreadBefore(c)) return NotJudgedFor(c, none);
        var comb = Measure(AccessArms.Combined, c);
        bool headRoomOpen = _head.Code is not null; var openCode = _head.OpenCode; var judgedFor = _head.Basis;
        // a loss stands on what stops the room's own NPCs: which owners it says nothing of, a faction's members or one NPC, and why, is said beside it
        string? owners = openCode == NotAssessedCode.NpcHeightUnread && _head.FactionGap is { } gap && _head.OpenFor.FirstOrDefault(o => o.Faction || o.OneOwner) is { } faction && FormKey.TryFactory(use.Target, out var owned) && Arm(AccessArms.Combined).View is { } at
            ? AccessSentences.OwnersNotAllKnown(at.Name(owned), faction.Name, gap) : null;
        var proof = Proved(AccessArms.Combined, c, comb).Strict;
        if (NobodyToJudge(c) is { } apart) return NotJudgedFor(c, apart);
        var basic = Whom(new AccessUseResult(use, c.Cell, null!, [], [], [], null, c.Evidence.ToString(), []) { OriginName = c.OriginName }, c);
        // a use this check starts from no NPC for says whom the records send there, whatever its outcome: nobody, only where the users were read and are none
        string? whose = AccessActors.IsToken(c.Use.ActorOrClass) && c.Actors is { Count: 0 } && c.CreaturesNotJudged == 0 && FormKey.TryFactory(c.Use.Target, out var its) && Arm(AccessArms.Combined).View is { } all
            ? AccessSentences.WhomTheRecordsSend(c.Users, all.Name(its)) : null;
        // a walk that fails late says first what its way there is not settled for: the outcome's reason is the one at the earliest step. Where the outcome's own step
        // still says more of the way than the strict walk shows, the result says so, for whoever reads the step as passed
        AccessUseResult Done(AccessOutcome o, AccessPreviousState? prev, IReadOnlyList<AccessComparison> cmp)
        {
            if (proof is not { } p || o.Kind == AccessOutcomeKind.Accessible) return Told(o, prev, cmp);
            if (p is { Held: { } held, AsWalked: { Failed: not null } late } && o is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } first } && !held.Equals(late.Why))
            {
                var sorted = NotAssessedOrder.Outcome(ActorClass.Npc, [(AccessStep.OnTheWay, held), (o.Step, first), .. o.AlsoWithheldBy.Select(x => (x.Step, x.Reason))]);
                o = o with { Step = sorted.Step, Reason = sorted.Reason, AlsoWithheldBy = sorted.AlsoWithheldBy };
            }
            bool more = AccessSteps.LastBefore(ActorClass.Npc, o.Step) is { } says && !AccessSteps.AtOrBeyond(ActorClass.Npc, LastOf(p) ?? AccessStep.Start, says);
            return Told(o, prev, cmp) with { WayNotProved = !more ? null : p.Held ?? p.Why ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names why the strict walk stopped")) };
        }
        AccessUseResult Told(AccessOutcome o, AccessPreviousState? prev, IReadOnlyList<AccessComparison> cmp) => basic with
        {
            Outcome = whose is not { } said ? AtTarget(o, comb.Strict) : c.Users is { Kind: AccessUsersKind.NotNamed } ? AtTarget(o, comb.Strict) with { TiedToNobody = said } : AtTarget(o, comb.Strict) with { UsersNotJudged = said }, PreviousState = prev, Comparisons = cmp, ReachedFrom = comb.Strict?.ReachedFrom ?? [],
            NotReachedFrom = o.Kind == AccessOutcomeKind.Accessible && comb.Strict?.NotReaching is { Count: > 0 } others ? others : null, StartsNotOneNpc = o.Kind == AccessOutcomeKind.Accessible ? NotOneNpc(c, comb.Strict) : null,
            Covers = CoverOf(c, comb.Strict?.ReachedFrom ?? []), HeadRoom = judgedFor,
            Notes = o.Kind == AccessOutcomeKind.Accessible ? comb.Strict?.Notes ?? [] : o.Kind == AccessOutcomeKind.Lost ? owners is null ? BlockedLandings(c) : [.. BlockedLandings(c), owners] : [],
            Assessment = o.Kind switch
            {
                AccessOutcomeKind.NotAssessed => AccessAssessment.Unassessed,
                AccessOutcomeKind.Accessible or AccessOutcomeKind.AlreadyOutOfReachBefore => AccessAssessment.Unchanged,
                _ => AccessAssessment.Changed,
            },
        };
        if (comb.Strict is not { } cs || comb.Generous is not { } cg)
            return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, comb.Strict?.Why
                        ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that measures a use whose target the combined setup does not place"))), null, []);
        // a use that works in the combined setup with every required step proved needs no earlier setup (13.2), unless something stands on the way there
        if (cs.Failed is null && proof!.Held is { } round) return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, round), null, []);
        if (cs.Failed is null) return Done(new AccessOutcome(AccessOutcomeKind.Accessible, cs.Last), null, []);

        var prev = PreviousState(use, c.Cell);
        var cmp = new List<AccessComparison>();
        var before = AccessPreviousState.OfArm(AccessArms.WithoutSelection);
        cmp.Add(Compare(AccessComparisonKind.Literal, before, c, cs, cg));
        if (prev.Kind != AccessPreviousKind.Arm) cmp.Add(Compare(AccessComparisonKind.ViableVersion, prev, c, cs, cg));
        // plan 13.2: a mod that places the use's own start (a named actor) also supplies a version of the use
        foreach (var m in StartMods(use).Where(m => !prev.Mods.Contains(m, StringComparer.OrdinalIgnoreCase)))
            cmp.Add(Compare(AccessComparisonKind.ViableVersion, AccessPreviousState.ModsOwnArm(m), c, cs, cg));

        // the cause search runs only on a loss already decided, and changes nothing of it (plan 13.2, 13.5)
        if (_walkOnly && cg.Failed is { } gone && cmp.Any(x => x.Verdict == AccessComparisonVerdict.Loss)) return Done(new AccessOutcome(AccessOutcomeKind.Lost, gone), prev, cmp);
        if (cg.Failed is { } lostAt && cmp.FirstOrDefault(x => x.Verdict == AccessComparisonVerdict.Loss) is { } loss)
            return OneModsOwn(c, Search(c, Done(new AccessOutcome(AccessOutcomeKind.Lost, lostAt), prev, cmp), loss.From, lostAt, proof!, cg), loss.From, cs, cg);
        if (cg.Failed is null)
        {
            bool again = cs.Why is { } stop && (headRoomOpen || stop.Code is NotAssessedCode.NpcHeadRoomUnmeasured or NotAssessedCode.NpcDefaultHeightMissing || stop.Code == openCode);
            return Done(again && input.PastHeadRoom ? BesidesHeadRoom(c, cs) : NotSettled(cs), prev, cmp) with { WalkedPastHeadRoom = again ? input.PastHeadRoom : null };
        }
        // out of reach before and now for every NPC whose start is known; one whose start is not known now may still get there
        if (cs.NoPlaceWhy is { } unknown) return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, cs.Failed.Value, unknown), prev, cmp);
        // the NPCs that got there before now start where something stands: it is their start that is not settled
        if (cs.CoveredWhy is { } over && cmp.Any(x => ReferenceEquals(x.Open, over))) return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, over), prev, cmp);
        var said = MastersAlone(c, cmp, prev, cs, cg, Done) ?? Done(Earlier(cg.Failed.Value, cmp), prev, cmp);
        // a named NPC who never came into the room, now or before: no walk to the target was measured, so nothing says it was cut before
        return cs.NeverCameIn is { } never && said.Outcome.Kind is (AccessOutcomeKind.AlreadyOutOfReachBefore or AccessOutcomeKind.OutOfReachWithItsMastersAlone)
            ? said with { Outcome = AtTarget(said.Outcome with { Kind = AccessOutcomeKind.NotAssessed, Step = AccessStep.Start, Reason = never, Mod = null }, cs), Assessment = AccessAssessment.Unassessed } : said;
    }

    /// <summary>What a use is not settled for, where the head room its NPCs need was not measured, or not at the height that stops them. Without any
    /// measured height such a use stops at the first solid overhead, however high, and says nothing of what stands in the way further on. The combined setup is walked once more
    /// with the head room left aside: another reason found there is said with the head room, at the step where that walk stops, in the
    /// order of <see cref="NotAssessedOrder"/>. Where that walk gets there, the head room is all that is open.</summary>
    AccessOutcome BesidesHeadRoom(AccessCandidateUse c, NpcStepResult cs)
    {
        return MeasuredAgain(c).Strict is not { } further ? NotSettled(cs) : BothWalks(cs, further);
    }

    /// <summary>What the walk stops at and what the one with the head room left aside does, each thing once.</summary>
    internal static AccessOutcome BothWalks(NpcStepResult cs, NpcStepResult further)
    {
        var plain = NotSettled(cs);
        // what the first walk found beside its reason goes with that reason, at its step
        (AccessStep, NotAssessedReason)[] Own(AccessStep step) => cs.Beside is { } own ? [(step, own)] : [];
        if (cs.Why is not { } first || further is not { Failed: { } at, Why: { } why } || why.Code == NotAssessedCode.NotImplemented) return plain;
        // both stop at the same thing: told once, at the step of the first walk, with what either walk found beside it
        if (NotAssessedReason.One(first, why) is { } same)
            return NotAssessedOrder.Outcome(ActorClass.Npc, [(plain.Step, same), .. Own(plain.Step), .. further.Beside is { } its ? [(at, its)] : Array.Empty<(AccessStep, NotAssessedReason)>()]);
        // where the order names the head room first, it stands at the step it stopped the walk
        (AccessStep, NotAssessedReason)[] beyond = further.Beside is { } second ? [(at, why), (at, second)] : [(at, why)];
        var both = NotAssessedOrder.Outcome(ActorClass.Npc, [.. beyond, (at, first), .. Own(at)]);
        return both.Reason!.Code == first.Code || both.Reason.Equals(cs.Beside) ? NotAssessedOrder.Outcome(ActorClass.Npc, [(plain.Step, first), .. Own(plain.Step), .. beyond]) : both;
    }

    /// <summary>The outcome with what is open at the target itself, where no reason in it says so: a way outdoors, a gap or a start that is not settled does not hide that no navmesh lies under the target. Where nobody is there to walk to it, nothing is said of where it stands.</summary>
    static AccessOutcome AtTarget(AccessOutcome o, NpcStepResult? walked)
    {
        if (o is not { Kind: AccessOutcomeKind.NotAssessed, Reason: { } first } || walked?.OffNavmesh is not { } off
            || first.Code is NotAssessedCode.NpcListEmpty or NotAssessedCode.NpcOnlyCreatures or NotAssessedCode.NpcNoStart or NotAssessedCode.NpcNotThereAtLoad or NotAssessedCode.NpcStartsDead) return o;
        (AccessStep, NotAssessedReason)[] said = [(o.Step, first), .. o.AlsoWithheldBy.Select(w => (w.Step, w.Reason))];
        if (said.Any(x => x.Item2.Equals(off))) return o;
        var both = NotAssessedOrder.Outcome(ActorClass.Npc, [.. said, (AccessStep.WalkingGroundAtUsePoint, off)]);
        return o with { Step = both.Step, Reason = both.Reason, AlsoWithheldBy = both.AlsoWithheldBy };
    }

    static AccessOutcome NotSettled(NpcStepResult cs) => cs is { Why: { } why, Beside: { } second }
        ? NotAssessedOrder.Outcome(ActorClass.Npc, [(cs.Failed!.Value, why), (cs.Failed.Value, second)])
        : new AccessOutcome(AccessOutcomeKind.NotAssessed, cs.Failed!.Value, cs.Why);

    /// <summary>Plan 10R.5 (c) with 13.22 and 13.24, decided by measurement and never by a list of masters: a loss is one mod's own work
    /// against the base game, shown and not a warning, when (1) with the base game's plugins alone the use stands there as it does now and
    /// everyone who got there before got there then, (2) with one evaluated mod and its masters alone nobody gets there, and (3) where one of
    /// those masters is itself a mod, its changes have no part in it (<see cref="OthersPart"/>). Any of them measured otherwise, or (1) or (2)
    /// not measured: the loss stays a clash. (3) not settled is said with the outcome.</summary>
    AccessUseResult OneModsOwn(AccessCandidateUse c, AccessUseResult lost, string from, NpcStepResult cs, NpcStepResult cg)
    {
        if (input.Arms is not { } arms) return lost;
        // a mod that closes the way by itself has a part in whatever opens it again
        var mods = arms.Selection.Where(m => lost.Repairs.All(r => r.Units.Any(u => Owns(m, u)))).ToList();
        if (mods.Count == 0) return lost;
        var game = AccessPreviousState.BaseGameAlone;
        if (Proved(game.Key, c).Strict is not { Failed: null } vanilla || Proved(from, c).Strict is not { } before || !SameTarget(c, game.Key)
            || !before.ReachedFrom.Select(s => s.Subject).ToHashSet(StringComparer.Ordinal).IsSubsetOf(vanilla.ReachedFrom.Select(s => s.Subject))) return lost;
        string? open = null;
        foreach (var m in mods)
        {
            var state = AccessPreviousState.MastersAlone(m.Mod);
            var alone = Compare(AccessComparisonKind.ViableVersion, state, c, cs, cg);
            if (alone.NoPreviousUse != NoPreviousUseKind.MeasuredFailure || !SameTarget(c, state.Key)) continue;
            var (needed, limit) = OthersPart(c, m, lost.Outcome.Step);
            if (needed) { open ??= limit; continue; }
            return lost with
            {
                Outcome = new AccessOutcome(AccessOutcomeKind.OutOfReachWithItsMastersAlone, lost.Outcome.Step, Mod: m.Mod, Note: limit), PreviousState = state,
                Comparisons = [.. lost.Comparisons, Compare(AccessComparisonKind.ViableVersion, game, c, cs, cg), alone],
            };
        }
        return open is null ? lost : lost with { Outcome = lost.Outcome with { Note = open } };
    }

    /// <summary>Whether a setup places the use's target, and a named use's NPC, as the combined setup does: the same base, place, size and
    /// entries. A mod that only renames a base-game chair changes none of them (plan 13.24 (3)).</summary>
    bool SameTarget(AccessCandidateUse c, string arm)
    {
        if (Arm(arm).View is not { } a || Arm(AccessArms.Combined).View is not { } b || !FormKey.TryFactory(c.Use.Target, out var t)) return false;
        static string? Of(IAccessArmView v, FormKey k)
        {
            if (v.CellOf(k) is not { } cell || v.Scene(cell) is not { } s || s.Refs.FirstOrDefault(r => r.Key == k) is not { } r) return null;
            var seat = s.Seats.FirstOrDefault(x => x.Ref == r.Index);
            string entries = seat is null ? "" : string.Join(";", seat.Entries.Select(e => FormattableString.Invariant($"{e.Index}|{e.Point}|{e.Heading}|{e.Animation}|{e.Allowed}|{e.SidesFrom}")))
                + "|" + string.Join(";", seat.Markers);
            return FormattableString.Invariant($"{cell}|{r.Base}|{r.Position}|{r.Rotation}|{r.Scale}|{entries}");
        }
        bool Same(FormKey k) => Of(a, k) is { } x && x == Of(b, k);
        return Same(t) && (AccessActors.IsToken(c.Use.ActorOrClass) || FormKey.TryFactory(c.Use.ActorOrClass, out var who) && Same(who));
    }

    /// <summary>Plan 13.111 ruling 1 with 10R.5 (d): a use out of reach now that the setup without the evaluated mods never had
    /// (one of them adds its target or its named NPC), or whose one version, a mod's own, is out of reach in that mod's setup
    /// already, is decided by that mod with its masters alone. Out of reach there too: "out of reach with the mod and its
    /// masters alone" for what the mod adds (shown, no warning). Within reach there: a clash, whose causes are searched among
    /// the differences between those two setups; in a selection of several mods, where the mod's own setup has it out of reach
    /// already, "already out of reach without the other mod". That setup not settled: not settled, with its reason. Null: the
    /// rule does not apply (an existing use out of reach there too stays "already out of reach before these mods"; two mods
    /// that each add a part of the use have no setup of one mod that holds it).</summary>
    AccessUseResult? MastersAlone(AccessCandidateUse c, List<AccessComparison> cmp, AccessPreviousState prev, NpcStepResult cs, NpcStepResult cg,
                                  Func<AccessOutcome, AccessPreviousState?, IReadOnlyList<AccessComparison>, AccessUseResult> done)
    {
        if (input.Arms is not { } arms || cmp[0].Verdict == AccessComparisonVerdict.Open) return null;
        var adding = cmp[0].Verdict != AccessComparisonVerdict.NoPreviousUse ? []
            : new[] { c.Use.Target, c.Use.ActorOrClass }.Where(x => !AccessActors.IsToken(x)).Select(x => FormKey.TryFactory(x, out var k) ? k.ModKey.FileName.String : null)
                .SelectMany(p => arms.Selection.Where(m => p is not null && m.Plugins.Contains(p, StringComparer.OrdinalIgnoreCase)).Select(m => m.Mod))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (adding.Count > 1 || adding.Count == 0 && prev.Mods.Count != 1) return null;
        string mod = adding.Count == 1 ? adding[0] : prev.Mods[0];
        string own = AccessPreviousState.ModsOwnArm(mod).Key;
        bool ownFails = cmp.Any(x => x.From == own && x.NoPreviousUse == NoPreviousUseKind.MeasuredFailure);
        if (adding.Count == 0 && !ownFails) return null;
        var state = AccessPreviousState.MastersAlone(mod);
        var alone = Compare(AccessComparisonKind.ViableVersion, state, c, cs, cg);
        var at = cg.Failed!.Value;
        if (alone.Verdict == AccessComparisonVerdict.Open)
            return done(new AccessOutcome(AccessOutcomeKind.NotAssessed, at, alone.Open
                        ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names why an earlier setup's strict pass stopped"))), state, [.. cmp, alone]);
        if (alone.Verdict == AccessComparisonVerdict.Loss)
        {
            var others = arms.Selection.Select(m => m.Mod).Where(m => !string.Equals(m, mod, StringComparison.OrdinalIgnoreCase))
                             .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (ownFails && others.Count > 0)
                return done(new AccessOutcome(AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod, at, Mod: mod) { OtherMod = string.Join(" and ", others) }, state, [.. cmp, alone]);
            return Search(c, done(new AccessOutcome(AccessOutcomeKind.Lost, at), state, [.. cmp, alone]), alone.From, at, cs, cg);
        }
        // the state the row names is the measurement: out of reach (generous) with the mod and its masters alone
        return adding.Count == 1 && alone.NoPreviousUse == NoPreviousUseKind.MeasuredFailure
            ? done(new AccessOutcome(AccessOutcomeKind.OutOfReachWithItsMastersAlone, at, Mod: mod), state, cmp) : null;
    }

    /// <summary>THE EARLIER-SETUP STEP (brief S2 turn 12 item 2) for a use out of reach (generous) in the combined setup that no
    /// comparison shows lost: a use is lost only if it was reached before. An earlier setup that was not settled (its strict
    /// pass stopped where its generous pass got through, or it could not be built) leaves the use not settled, with that
    /// setup's reason, whatever another comparison shows, since the use may have been reached there. Out of reach in an earlier
    /// setup too (or in the version a mod supplies) is "already out of reach before these mods", never a loss. A use none of
    /// whose comparisons had a version before (a new target or actor) is decided by a later turn (plan 10R.5 (c) to (e)).</summary>
    static AccessOutcome Earlier(AccessStep now, IReadOnlyList<AccessComparison> cmp)
    {
        if (cmp.FirstOrDefault(x => x.Verdict == AccessComparisonVerdict.Open) is { } open)
            return new AccessOutcome(AccessOutcomeKind.NotAssessed, now, open.Open
                   ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names why an earlier setup's strict pass stopped")));
        if (cmp.Any(x => x.Verdict == AccessComparisonVerdict.NoLoss || x.NoPreviousUse == NoPreviousUseKind.MeasuredFailure))
            return new AccessOutcome(AccessOutcomeKind.AlreadyOutOfReachBefore, now);
        return new AccessOutcome(AccessOutcomeKind.NotAssessed, now,
                                 NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that decides a use with no earlier version that is out of reach now (plan 10R.5 (c) to (e))")));
    }

    /// <summary>One comparison of plan 13.1, from <paramref name="from"/> to the combined setup.</summary>
    AccessComparison Compare(AccessComparisonKind kind, AccessPreviousState from, AccessCandidateUse c, NpcStepResult cs, NpcStepResult cg)
    {
        var m = Proved(from.Key, c);
        string to = AccessArms.Combined;
        if (m.Unbuilt is { } why)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, null,
                       NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", from.Words), ("target", FormKey.TryFactory(c.Use.Target, out var t) && Arm(to).View is { } v ? v.Name(t) : c.Use.Target), ("why", why)));
        if (m.Unread is { } unread) return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, null, unread(from.Words));
        if (m.NoPerson is { } what && Arm(to).View is { } now)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, null, NotAssessedReason.Of(NotAssessedCode.NpcNoPersonBefore, ("actor", m.Named ?? c.Use.ActorOrClass),
                       ("setup", from.Words), ("what", what), ("target", FormKey.TryFactory(c.Use.Target, out var its) ? now.Name(its) : c.Use.Target)));
        if (m.Absent is { } absent) return new(kind, from.Key, to, AccessComparisonVerdict.NoPreviousUse, absent);
        var ps = m.Strict!;
        // nobody was in the target's room in the earlier setup, or came into it: said of that setup, not of the one that is judged
        if (ps.Why is { Code: NotAssessedCode.NpcNoStart } nobody)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, ps.Failed, NotAssessedReason.Of(nobody.Code, [.. nobody.Parts.Select(p => (p.Key, p.Value)), ("setup", from.Words)]));
        // a loss needs an NPC that got there before and is measured not to now: where every NPC that got there before now starts at
        // a place no body stands, nothing is measured of its walk
        if (ps.Failed is null && cg.Failed is not null && ps.ReachedFrom.Count > 0 && ps.ReachedFrom.All(cs.Covered.Contains))
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, cs.Failed, cs.CoveredWhy);
        if (ps.Failed is null)
            return cg.Failed is { } at ? new(kind, from.Key, to, AccessComparisonVerdict.Loss, null, at)
                                       : new(kind, from.Key, to, AccessComparisonVerdict.Open, null, cs.Failed, cs.Why);
        string then = from.Mods.Count > 0 ? $"with {string.Join(" and ", from.Mods)} alone" : "before these mods";
        if (ps is { Held: { } round, AsWalked.Failed: null }) return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, ps.Failed, NotSettledThen(round, then));
        ps = ps.AsWalked ?? ps;   // a walk that failed then is no use then, wherever it failed
        // an NPC of the earlier setup whose place there is not known may have got there
        if (m.Generous!.Failed is not null && ps.NoPlaceWhy is { } unknown)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, ps.Failed, unknown);
        if (m.Generous!.Failed is null)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, ps.Failed, cg.Failed is not null && ps.Why is { Code: NotAssessedCode.ShapeUnboundedInCell } unsized
                ? NotAssessedReason.Of(unsized.Code, [.. unsized.Parts.Select(p => (p.Key, p.Value)), ("then", then)]) : ps.Why);
        return kind == AccessComparisonKind.ViableVersion
            ? new(kind, from.Key, to, AccessComparisonVerdict.NoPreviousUse, NoPreviousUseKind.MeasuredFailure, ps.Failed)
            : new(kind, from.Key, to, AccessComparisonVerdict.NoLoss, null, ps.Failed);
    }

    /// <summary>Plan 10R.4: the setup of the evaluated mods whose version of the target wins in the combined setup (its
    /// placement or its base record); none of them, the previous setup.</summary>
    AccessPreviousState PreviousState(AccessUse use, string cell, string arm = AccessArms.Combined)
    {
        var before = AccessPreviousState.OfArm(AccessArms.WithoutSelection);
        if (input.Arms is not { } arms || Ground(arm, cell)?.Scene is not { } scene) return before;
        var r = scene.Refs.FirstOrDefault(x => x.Key.ToString() == use.Target);
        if (r is null) return before;
        var mods = arms.Selection.Where(m => m.Plugins.Any(p => string.Equals(p, r.Plugin, StringComparison.OrdinalIgnoreCase)
                                                             || string.Equals(p, r.BasePlugin, StringComparison.OrdinalIgnoreCase)))
                                 .Select(m => m.Mod).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return mods.Length == 0 ? before : AccessPreviousState.ModsOwnArm(mods);
    }

    /// <summary>The evaluated mods whose placement of a named use's actor wins in the combined setup (plan 13.2: changes that
    /// touch the use's start). A changed package, the route's cells and the use's support are not yet followed here.</summary>
    IReadOnlyList<string> StartMods(AccessUse use)
    {
        if (input.Arms is not { } arms || AccessActors.IsToken(use.ActorOrClass) || !FormKey.TryFactory(use.ActorOrClass, out var actor)) return [];
        if (Arm(AccessArms.Combined).View is not { } view || view.CellOf(actor) is not { } cell) return [];
        if (Ground(AccessArms.Combined, cell)?.Scene.Refs.FirstOrDefault(r => r.Key == actor) is not { } placed) return [];
        return arms.Selection.Where(m => m.Plugins.Any(p => string.Equals(p, placed.Plugin, StringComparison.OrdinalIgnoreCase)))
                             .Select(m => m.Mod).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- measuring one use in one setup (plan 2.5 steps 2 to 5) ------------------------------------------------------------

    readonly Dictionary<(string Arm, string Cell), Dictionary<string, IReadOnlyList<AccessUseActor>?>> _actorsIn = new();

    /// <summary>The NPCs a use speaks for in one setup: those of the same use in that setup, whether the target's room there is judged in this
    /// scan or not; where that setup does not list the use, a named NPC as that setup's own records have it, and for a use by the room's NPCs those that setup's records tie to the target there: none is an
    /// answer, and null is not known. The NPCs of the room the target stands in now are never taken for them.</summary>
    IReadOnlyList<AccessUseActor>? ActorsIn(string arm, IAccessArmView view, string? cell, AccessCandidateUse c)
    {
        if (arm == AccessArms.Combined || cell is null) return c.Actors;
        if (!_actorsIn.TryGetValue((arm, cell), out var uses))
            uses = _actorsIn[(arm, cell)] = view.UsesOf(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).GroupBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal)
                                               .ToDictionary(x => x.Key, x => x.First().Actors, StringComparer.Ordinal);
        if (uses.TryGetValue(AccessIdentity.Use(c.Use), out var own)) return own;
        if (AccessActors.IsToken(c.Use.ActorOrClass)) return view.ActorsOf(c);
        return view.ActorsOf(c) is { Count: > 0 } asked ? asked : c.Actors;
    }

    /// <summary>How often a use was measured in a setup, for a test.</summary>
    internal int Measured { get; private set; }

    NpcUseMeasure Measure(string arm, AccessCandidateUse c, bool headRoomAside = false)
    {
        Measured++;
        var build = Arm(arm);
        if (!build.Built || build.View is not { } view) return new(null, null, null, build.Failure ?? "its scene source gave no scenes");
        var use = c.Use;
        if (!FormKey.TryFactory(use.Target, out var target)) return new(NoPreviousUseKind.MissingTarget, null, null);
        string? cell = view.CellOf(target);
        // another setup may have the target in another room: one this scan was not asked for is not read
        if (cell is not null && !Asked(cell)) return new(null, null, null) { Unread = setup => NotAssessedReason.Of(NotAssessedCode.RoomNotScanned, ("setup", setup), ("place", view.Place(cell)), ("target", view.Name(target))) };
        // plan 13.39 (2), 13.71 (4): the body's top is the head-room row's, read for the NPCs the use speaks for; where it does
        // not speak for every one of them the strict body has no top where a solid is over the way
        // each setup is measured with its own NPCs: a mod may change an NPC's height or scale, or which NPCs the room holds
        var listed = ActorsIn(arm, view, cell, c); var actors = cell is null ? listed : Here(listed, view, cell, c);
        if (actors is null && cell is not null && arm != AccessArms.Combined && AccessActors.IsToken(use.ActorOrClass))
            return new(null, null, null) { Unread = setup => NotAssessedReason.Of(NotAssessedCode.NpcKindUnread, ("setup", setup), ("place", view.Place(cell)), ("target", view.Name(target))) };
        // what a named actor is, is asked of the setup that is measured: another setup's answer says nothing of this one
        if (cell is not null && NoPerson(c, actors) is { } what && view.CellOf(actors![0].Actor) is not null) return new(null, null, null) { NoPerson = what, Named = actors[0].Name };
        if (cell is not null && PresenceUnread(view, c, actors) is { } mayBe) return new(null, null, null) { Unread = mayBe };
        _head = AccessNpcBody.HeadRoomSpeaksFor(_cal, WithOwner(actors, listed, view, cell, c), view.PlayableHeights);
        // a faction that owns the target asks for room only: it is never whom a way is said to be for
        var walkers = actors?.Where(a => a.Members is null).ToList();
        _walkers = walkers is { Count: > 0 } ? Names([.. walkers.Select(a => a.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(n => new AccessOpenFor(n))]) : null;
        var h = AccessNpcWalker.Of(_cal, actors, _head) with { HeadRoomAside = headRoomAside };
        // the room's own starts are the NPCs the order read lists for the use; one it leaves out (a creature, a mannequin) is no start
        _starters = AccessActors.IsToken(use.ActorOrClass) && actors is not null ? actors.Select(a => a.Actor).ToHashSet() : null;
        string actorWord = "an NPC";
        if (!AccessActors.IsToken(use.ActorOrClass) && FormKey.TryFactory(use.ActorOrClass, out var named)) actorWord = view.Name(named);
        var ground = cell is null ? null : Ground(arm, cell, h);
        int targetRef = ground?.Scene.Refs.FirstOrDefault(r => r.Key == target)?.Index ?? -1;
        // a target left out of the room because its switch cannot be read is not shown to be missing
        if (ground is not null && targetRef < 0 && view.AtLoad(target) == AccessAtLoad.NotDecided)
        {
            var unread = new NpcStepResult(AccessStep.Start, AccessStep.Start, NotKnownThere(arm, cell!, new AccessUndecidedRef(target, view.WinnerPlugin(target) ?? target.ModKey.FileName.String, AccessRefRole.NoShape, view.SwitchUnread(target)), 0, c), []);
            return new(null, unread, unread with { Failed = null });
        }
        if (ground is null || targetRef < 0) return new(NoPreviousUseKind.MissingTarget, null, null);
        var seat = ground.Scene.Seats.FirstOrDefault(s => s.Ref == targetRef)?.ForAction(c.Use.Action);
        // Earlier setups and proposed repairs have their own marker records.
        if (seat is not null && AccessSeatRead.UnreadFlags(seat.Markers) is { } flags)
            return new(null, null, null) { Unread = setup => NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured,
                ("target", view.Name(target)), ("flags", flags), ("setup", setup)) };
        NpcPoint? point = null;
        if (c.TargetKind is AccessTargetKind.IdleMarker or AccessTargetKind.LoadDoor or AccessTargetKind.NamedReference)
            point = PointOf(ground, c.TargetKind, targetRef, target, view.Arrivals(cell!).FirstOrDefault(a => a.Door == target)?.Point);
        else if (c.TargetKind != AccessTargetKind.Furniture || seat is null)
        {
            var later = NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that measures an NPC's use of furniture with no seat"));
            var r = new NpcStepResult(AccessStep.WalkingGroundAtUsePoint, AccessStep.Start, later, []);
            return new(null, r, r with { Failed = null });
        }

        // the starts (plan 2.5 step 2): a named use's own actor followed through the door graph; else the room's arrivals and
        // the actors placed in it
        bool senseOpen = false;
        var stands = point is null ? Stands(ground, seat!, out senseOpen) : new List<SeatApproach>();
        // the places the seat is used from with navmesh near them only more than a step over or under: a walk on that navmesh neither gets to the seat nor shows that nobody does.
        // A place at the walk's own height is measured as ever, but a seat with both is not lost: how an NPC comes to the other place is not known
        NotAssessedReason? otherLevel = null;
        if (stands.Where(a => !a.Level).ToList() is { Count: > 0 } off)
        {
            // several sides of one marker are one place; a marker whose side is not known is on no list of places, and is counted; the height said is from a marker to the navmesh nearest to that marker seen from above, at the marker where the two are closest
            var (markers, all) = (off.Select(a => a.Marker).Distinct().ToList(), seat!.Entries.Where(e => e.Allowed != 0).Select(e => e.Point).Distinct().Count());
            float gap = markers.Select(m => ground.NearestHeight(new Vector2(m.X, m.Y)) - m.Z).MinBy(MathF.Abs);
            (string, string)[] where = [("target", view.Name(target)), ("place", view.Place(cell!)), ("height", Num(MathF.Abs(gap))), ("way", gap < 0 ? NotAssessedReason.Lower : NotAssessedReason.Higher)];
            otherLevel = NotAssessedReason.Of(NotAssessedCode.NpcUsePointOffWalkingGround, all == 1 ? where : markers.Count == all ? [.. where, ("markers", Num(all))] : [.. where, ("count", Num(markers.Count)), ("markers", Num(all))]).HoldsWhereverDoorsStand();
            if (off.Count < stands.Count) stands = stands.Where(a => a.Level).ToList();
        }
        bool offLevel = otherLevel is not null && !stands.Any(a => a.Level);
        IReadOnlySet<int>? UseAt(AccessPass pass) => point is null ? UsePoint(ground, stands, pass) : point.Of(pass).ToHashSet();
        List<(AccessStart Start, IReadOnlyList<int> Samples, AccessPass? Only)> starts = new();
        HashSet<AccessStart> noPlace = [], covered = [];
        NotAssessedReason? startWhy = null;
        var followStopped = new Dictionary<AccessPass, NotAssessedReason>();
        NotAssessedReason? offGround = null, neverCameIn = null;
        // why no way from a start is shown to lead to the use: where it is used from is not known, or no walk from there gets to it
        string? unplaced = point is null
            ? offLevel ? NotAssessedReason.LinkOffNavmesh : stands.Count > 0 ? null
              : senseOpen ? seat!.Action == AccessActions.Lay ? NotAssessedReason.LinkLyingSideUnknown : NotAssessedReason.LinkSideUnknown
              : NotAssessedReason.NoEntry(seat!) ?? NotAssessedReason.LinkNoSide
            // for a place that has no navmesh the generous walk counts any at its height, wherever in the room; that is no way to the place itself
            : !point.OnNavmesh ? NotAssessedReason.LinkOffNavmesh : point.Of(AccessPass.Generous).Any() ? null : NotAssessedReason.LinkNoRoom;
        string? LinkFrom(IReadOnlyList<int> from) => followStopped.Values.Any(s => s.Code == NotAssessedCode.OutdoorLegUnmeasured) ? NotAssessedReason.LinkOutdoors : unplaced
            ?? (from.Count == 0 ? NotAssessedReason.LinkNoStart : ground.Reach(from, AccessPass.Generous).Overlaps(UseAt(AccessPass.Generous)!) ? null : NotAssessedReason.LinkEnds);
        if (!AccessActors.IsToken(use.ActorOrClass))
        {
            if (!FormKey.TryFactory(use.ActorOrClass, out var actor) || view.CellOf(actor) is not { } actorCell)
            {
                if (c.ActorOutdoors)
                    startWhy = NotAssessedReason.Of(NotAssessedCode.OriginNotFollowed, ("actor", view.Name(FormKey.Factory(use.ActorOrClass))), ("start", c.ActorPlace ?? "outdoors"), ("target", view.Name(target)));
                else return new(NoPreviousUseKind.MissingInputs, null, null);
            }
            else
            {
                // plan 13.23 (2): an actor that starts where there is no walking ground is not assessed; what the game does
                // with it (moves it to the nearest walking ground, or leaves it standing) is not known from the files. Plan
                // 13.28 (2): no walking ground underfoot, an object whose shape could not be read over the actor, and a solid
                // over the actor on intact walking ground are three different results
                // An actor that is not among what the room holds when it loads is switched off: no start of its own was ever measured
                // The records alone show that, so it is asked in a room the scan was not to read too; there only a definite answer counts
                var home = Ground(arm, actorCell, h); var placed = home?.Scene.Refs.FirstOrDefault(r => r.Key == actor);
                if (home is not null ? placed is null : !Asked(actorCell) && view.AtLoad(actor) == AccessAtLoad.Off)
                    offGround = view.AtLoad(actor) == AccessAtLoad.NotDecided
                        ? NotKnownThere(arm, actorCell, new AccessUndecidedRef(actor, view.WinnerPlugin(actor) ?? actor.ModKey.FileName.String, AccessRefRole.Actor, view.SwitchUnread(actor)), 0, c)
                        : NotAssessedReason.Of(NotAssessedCode.NpcNotThereAtLoad, ("actor", view.Name(actor)), ("start", view.Place(actorCell)), ("target", view.Name(target))).HoldsWhereverDoorsStand();
                foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
                {
                    var (samples, stopped) = Follow(arm, view, actor, actorCell, cell!, view.Name(target), pass, point is null ? UseHere(ground, stands, pass) : point.Of(pass).ToHashSet().Contains, unplaced, h);
                    starts.Add((new AccessStart(AccessStartKind.NamedActor, use.ActorOrClass), samples, pass));
                    _legs[(arm, use.ToString(), pass)] = (h, _followed);
                    if (stopped is not null) followStopped[pass] = stopped;
                }
                if (home is not null && placed is not null && home.StartAt(V(placed.Position), AccessPass.Strict).Count == 0)
                {
                    bool gets = UseAt(AccessPass.Generous) is not { } at || starts.Where(s => s.Only == AccessPass.Generous).Any(s => ground.Reach(s.Samples, AccessPass.Generous).Overlaps(at));
                    offGround = Evidence(() => StartCovered(home, view, view.Name(actor), actor, V(placed.Position), view.Place(actorCell), view.Name(target), getsThere: gets, LinkFrom([.. starts.Where(s => s.Only == AccessPass.Generous).SelectMany(s => s.Samples)])));
                }
                if (actorCell != cell && starts.All(s => s.Samples.Count == 0) && offGround is null && followStopped.Count == 0)
                    neverCameIn = NotAssessedReason.Of(NotAssessedCode.NpcRouteNotFound, ("actor", view.Name(actor)), ("start", view.Place(actorCell)), ("place", view.Place(cell!)), ("target", view.Name(target)));
            }
        }
        else
        {
            foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
            {
                // a load door's own arrival is at the door already: no walk to it
                foreach (var a in view.Arrivals(cell!).Where(a => !(point?.Kind == AccessTargetKind.LoadDoor && a.Door == target)))
                    Start(new AccessStart(AccessStartKind.DoorArrival, a.Door.ToString()), a.Point);
                foreach (var r in Starters(ground))
                {
                    Start(new AccessStart(AccessStartKind.PlacedActor, r.Key.ToString()), V(r.Position));
                }
                void Start(AccessStart s, Vector3 at)
                {
                    var samples = ground.StartAt(at, pass);
                    starts.Add((s, samples, pass));
                    // asked of the generous body: where that one stands and still does not get to the use, the walk is measured
                    if (pass == AccessPass.Generous && !ground.StandsAt(at, samples)) noPlace.Add(s);
                    if (pass == AccessPass.Strict && samples.Count == 0) covered.Add(s);
                }
            }
        }

        // every start's reach for a body of one pass, with another pass's links or strip crossing (to name what stopped it)
        IReadOnlySet<int> ReachWith(AccessPass body, AccessPass? links, bool? strips, bool gaps) =>
            ground.Union(starts.Where(s => s.Only is null || s.Only == body).Select(s => ground.Reach(s.Samples, body, true, links, strips, gaps)).ToList());
        List<(AccessStart Start, IReadOnlySet<int> Reach)> Reached(AccessPass pass) =>
            starts.Where(s => s.Only is null || s.Only == pass).Select(s => (s.Start, ground.Reach(s.Samples, pass))).ToList();
        var reach = new Dictionary<AccessPass, List<(AccessStart Start, IReadOnlySet<int> Reach)>>
        { [AccessPass.Strict] = Reached(AccessPass.Strict), [AccessPass.Generous] = Reached(AccessPass.Generous) };
        _reachOf[(arm, c.Use.ToString())] = (ground, reach.ToDictionary(p => p.Key, p => ground.Union(p.Value.Select(x => x.Reach).ToList())));
        _useAt[(arm, c.Use.ToString())] = UseAt(AccessPass.Strict) ?? new HashSet<int>();
        if (!headRoomAside) _walks[(arm, c.Use.ToString())] = (cell!, h, targetRef);
        // asked only whether the use works: a strict body no start of which gets to where the use is made from answers that, and what stops it need not be named
        if (_worksOnly && UseAt(AccessPass.Strict) is { Count: > 0 } there && starts.Where(s => s.Only is null or AccessPass.Strict).ToList() is { Count: > 0 } from && !from.Any(s => ground.Reach(s.Samples, AccessPass.Strict).Overlaps(there)))
            throw new NpcNamingFault(new InvalidOperationException("the use does not work, and what stops it was not asked for"));
        // a load door's row also speaks for the way back of the NPCs who come in through it (plan 13.111 ruling 2)
        var back = point?.Kind == AccessTargetKind.LoadDoor && AccessActors.IsToken(use.ActorOrClass) && !point.NoPlaceInDoorTriangle
            ? WayBack(ground, view, cell!, target, point) : null;
        NpcStepResult One(AccessPass pass)
        {
            var mine = starts.Where(s => s.Only is null || s.Only == pass).ToList();
            // plan 13.28 (3): an actor whose start is outdoors, where this scan does not follow it, leaves the generous pass
            // open: never a measured loss against an interior that worked before
            if (startWhy is not null) return pass == AccessPass.Generous ? new(null, AccessStep.Start, null, []) : new(AccessStep.Start, AccessStep.Start, startWhy, []);
            // a load door whose only NPCs arrive through it: no walk to it is measured, so neither pass fails (the use stays
            // not settled, never out of reach)
            if (point?.Kind == AccessTargetKind.LoadDoor && mine.Count == 0)
            {
                if (pass == AccessPass.Generous) return new(null, AccessStep.Start, null, []);
                if (point.NoPlaceInDoorTriangle) return PointSteps(ground, view, target, point, reach, pass, ReachWith, actorWord);
                if (back is null)
                    return new(AccessStep.Start, AccessStep.Start, view.Arrivals(cell!).FirstOrDefault(a => a.Door == target) is { } own
                        ? Evidence(() => ArrivalWhy(view, ground, target, own.Point, cell!, view.Name(target), getsThere: false, NotAssessedReason.OnlyItsOwnDoor.Value))
                        : NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", view.Name(target)), ("place", view.Place(cell!))), []);
                return back.Why is { } lost ? new(AccessStep.OnTheWay, AccessStep.Start, lost, [])
                    : new(null, point.Last, null, [new AccessStart(AccessStartKind.DoorArrival, use.Target)]);
            }
            // a use by whichever NPCs are in the room or come into it: nobody is in it or comes in, or no body has a place to stand
            // where they start. Where the game puts such an NPC is not known, so the use is neither lost nor was it out of reach before
            if (AccessActors.IsToken(use.ActorOrClass) && mine.All(s => noPlace.Contains(s.Start)))
                return pass == AccessPass.Generous ? new(null, AccessStep.Start, null, [])
                    : new(AccessStep.Start, AccessStep.Start, mine.Count == 0 ? NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", view.Name(target)), ("place", view.Place(cell!)))
                        : Evidence(() => StrictStartWhy(arm, view, ground, cell!, target, use, false, LinkFrom, point?.Kind == AccessTargetKind.LoadDoor)), []);
            var r = mine.All(s => s.Samples.Count == 0)
                ? new NpcStepResult(AccessStep.Start, AccessStep.Start, pass != AccessPass.Strict ? null : Evidence(() => StrictStartWhy(arm, view, ground, cell!, target, use, UseAt(AccessPass.Generous) is not { } wideAt || reach[AccessPass.Generous].Any(x => x.Reach.Overlaps(wideAt)), LinkFrom, point?.Kind == AccessTargetKind.LoadDoor)), [])
                : point is not null ? PointSteps(ground, view, target, point, reach, pass, ReachWith, actorWord)
                // no place at any walk's height: whatever a walk met on the way to a spot far over or under the marker says nothing of the way to the marker
                : offLevel ? pass == AccessPass.Generous ? new(null, AccessStep.Start, null, []) : new(AccessStep.WalkingGroundAtUsePoint, AccessStep.WalkingGroundAtUsePoint, otherLevel, [])
                : SeatSteps();
            NpcStepResult SeatSteps() { var at = new List<NpcStepResult.WalkEnd>(); return Steps(ground, view, target, seat!, stands, senseOpen, reach, pass, ReachWith, actorWord, at) with { UsedAt = at }; }
            // one place at the walk's height among others: a walk that gets to it counts, one that does not is no loss
            if (otherLevel is not null) r = pass == AccessPass.Generous ? r with { Failed = null } : r.Failed is null ? r : r with { Why = r.Why ?? otherLevel };
            // plan 13.21 (1): a walk the depth budget stopped leaves a failed use open in both passes, whatever arrivals the
            // search found (a sealed pocket among them): the generous pass may still get there, and the strict pass says why
            // a way back that is gone is what the row says wherever the strict pass speaks; a loss is still the generous pass's
            if (pass == AccessPass.Strict && back?.Why is { } gone) return r with { Failed = AccessStep.OnTheWay, Why = gone };
            if (r.Failed is null) return r;
            // the navmesh does not join up and no solid is the reason, over open floor no straight crossing was measured for: what the game does
            // there is the calibration's to say, so it is no measured loss
            // (at a seat whose entry distance is not measured the strict pass knows no ground, so there it is asked too)
            bool noBand = pass == AccessPass.Strict && r.Failed == AccessStep.WalkingGroundAtUsePoint && _cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band.Strict is null;
            if ((r.Failed == AccessStep.OnTheWay || noBand) && followStopped.Count == 0 && !offLevel && MissingNavmesh() is { } missing)
                return pass == AccessPass.Generous ? r with { Failed = null } : r with { Why = missing };
            if (offGround is not null) return pass == AccessPass.Generous ? r with { Failed = null } : r with { Why = offGround };
            if (pass == AccessPass.Generous) return followStopped.ContainsKey(AccessPass.Generous) ? r with { Failed = null } : r;
            return (followStopped.GetValueOrDefault(AccessPass.Strict) ?? followStopped.GetValueOrDefault(AccessPass.Generous)) is { } stop ? r with { Why = stop } : r;
        }
        // nothing is called clear through space the check could not read: an object without a readable model or a known size may stand anywhere
        // in its room, so a walk that gets there, through every room it was followed in, is not settled
        NpcStepResult ClearOfUnsized(NpcStepResult r)
        {
            if (r.Failed is not null) return r;
            var rooms = _legs.TryGetValue((arm, use.ToString(), AccessPass.Strict), out var leg) ? leg.Way.Reached.Keys.Append(cell!).Distinct() : [cell!];
            foreach (var room in rooms)
                if ((room == cell ? ground : Ground(arm, room, leg.Who))?.Scene is { } at && at.Unread.FirstOrDefault(u => u.KnownBounds is null) is { } u)
                    return r with { Failed = r.Last, Why = NotAssessedReason.Of(NotAssessedCode.ShapeUnboundedInCell, ("object", view.Name(at.Refs[u.Ref].Key)), ("mod", at.Refs[u.Ref].Plugin),
                        ("file", u.What), ("why", u.Why), ("size", u.NoSize ?? "its size is not known"), ("place", view.Place(room)), ("target", view.Name(target))) };
            return r;
        }
        NotAssessedReason? missingNavmesh = null; bool navmeshAsked = false;
        NotAssessedReason? MissingNavmesh()
        {
            if (navmeshAsked) return missingNavmesh;
            navmeshAsked = true;
            var row = _cal.AnswerFor(AccessBehaviours.NpcWalkingGroundFarGap, ground.Walker.Holds);
            if (row.Answer is not null || (point is null ? GroundAt(ground, stands) : UseAt(AccessPass.Generous)) is not { Count: > 0 } at) return null;
            var got = ground.Union(reach[AccessPass.Generous].Select(x => x.Reach).ToList());
            if (got.Count == 0 || got.Overlaps(at) || !ground.FloorWithoutNavmesh(got, at, AccessPass.Generous)) return null;
            return missingNavmesh = NotAssessedReason.Of(NotAssessedCode.NpcNavmeshMissing, [("target", view.Name(target)), ("place", view.Place(cell!)),
                .. row.Open is { } said ? [(NotAssessedReason.HeldPart, said)] : Array.Empty<(string, string)>()]);   // a yes/no row has no held end: its open answer is the sentence
        }
        var wide = One(AccessPass.Generous); var strict = ClearOfUnsized(One(AccessPass.Strict));
        // read off the reaches both passes have already: nothing is walked for it
        IReadOnlyList<AccessStartNotReaching> Others()
        {
            if (strict.Failed is not null || strict.ReachedFrom.Count == 0 || !AccessActors.IsToken(use.ActorOrClass)) return [];
            bool Gets(AccessPass pass, AccessStart s) => UseAt(pass) is { } at && reach[pass].Any(x => x.Start == s && x.Reach.Overlaps(at));
            return [.. starts.Select(s => s.Start).Distinct().Except(strict.ReachedFrom).Select(s => new AccessStartNotReaching(s.Kind, s.Subject,
                noPlace.Contains(s) ? AccessStartGap.NoPlace : covered.Contains(s) ? AccessStartGap.NoPlaceForSure : Gets(AccessPass.Strict, s) ? AccessStartGap.NotAtTheObject
                : Gets(AccessPass.Generous, s) ? AccessStartGap.OnlyWithAllowance : AccessStartGap.NoWayFound))];
        }
        return new(null, strict with
        {
            NotReaching = Others(),
            OffNavmesh = point is { OnNavmesh: false } ? NotAssessedReason.Of(NotAssessedCode.NpcUsePointOffWalkingGround, ("target", view.Name(target)), ("place", view.Place(ground.Scene.Cell.ToString()))).HoldsWhereverDoorsStand() : otherLevel,
            NeverCameIn = neverCameIn, NoPlace = noPlace, NoPlaceWhy = wide.Failed is not null && noPlace.Count > 0 ? Evidence(() => NoPlaceWhy(ground, view, cell!, view.Name(target), noPlace, LinkFrom)) : null,
            Covered = covered, CoveredWhy = wide.Failed is not null && covered.Count > 0 ? Evidence(() => NoPlaceWhy(ground, view, cell!, view.Name(target), covered, LinkFrom)) : null,
        }, wide);
    }

    NotAssessedReason NoPlaceWhy(AccessNpcGround g, IAccessArmView view, string cell, string targetName, IReadOnlySet<AccessStart> at, Func<IReadOnlyList<int>, string?> link)
    {
        foreach (var a in view.Arrivals(cell))
            if (at.Contains(new AccessStart(AccessStartKind.DoorArrival, a.Door.ToString()))) return ArrivalWhy(view, g, a.Door, a.Point, cell, targetName, getsThere: false, link(g.StartAt(a.Point, AccessPass.Generous)));
        var r = Starters(g).First(x => at.Contains(new AccessStart(AccessStartKind.PlacedActor, x.Key.ToString())));
        return StartCovered(g, view, view.Name(r.Key), r.Key, V(r.Position), view.Place(cell), targetName, getsThere: false, link(g.StartAt(V(r.Position), AccessPass.Generous)));
    }

    /// <summary>The samples a named actor stands on in <paramref name="targetCell"/>: from its own place, through each load
    /// door this pass reaches, up to the door-follow depth (plan 2.5 step 2: each leg in the pass's own reach). Every arrival
    /// counts (plan 13.17 (1)), and depth belongs to the path (plan 13.21 (2)): each arrival is searched on its own with the
    /// doors it has used, breadth first, so a place is first reached at its least depth and a door is followed from the reach
    /// that first got to it; the target cell's starts are the union of all its arrivals. <c>Stopped</c> is the reason when an
    /// arrival beyond the depth limit would have reached a place no arrival within it reached, whatever else was found (plan
    /// 13.21 (1)).</summary>
    (IReadOnlyList<int> Samples, NotAssessedReason? Stopped) Follow(string arm, IAccessArmView view, FormKey actor, string actorCell, string targetCell, string targetName, AccessPass pass,
                                                                    Func<int, bool>? usePoint, string? unplaced, AccessNpcWalker h)
    {
        _followed = new([], []);
        var g0 = Ground(arm, actorCell, h);
        var r0 = g0?.Scene.Refs.FirstOrDefault(r => r.Key == actor);
        if (g0 is null && !Asked(actorCell))
            return ([], NotAssessedReason.Of(NotAssessedCode.RoomNotScanned, ("place", view.Place(actorCell)), ("target", targetName)));
        if (g0 is null || r0 is null) return ([], null);
        var arrived = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var reached = new Dictionary<string, List<IReadOnlySet<int>>>(StringComparer.Ordinal);
        var ways = new List<(string From, IReadOnlyList<int> Before, string To)>();
        var through = new List<(string Cell, FormKey Door, Vector3 Here, string To, Vector3 Landing)>();
        var by = new List<int>(); int? gets = null, comes = null;
        _followed = new(reached, ways) { Through = through, By = by, Arrived = arrived };
        bool Got(string cell, int x) => reached.TryGetValue(cell, out var l) && l.Any(s => s.Contains(x));
        var queue = new Queue<(string Cell, int Depth, IReadOnlyList<int> Samples, int By)>();
        var beyond = new List<(string Cell, IReadOnlyList<int>? Samples)>();   // no samples: a room past the door limit that was not read
        var unread = new List<(FormKey Door, string Cell)>();
        var outdoors = new List<(FormKey Door, string Cell)>();
        var noStart = new List<(FormKey Door, string Cell, Vector3 At)>();
        // which rooms a walk on to the target may pass, and which unread rooms may let one in to them, by the records' doors alone: no other
        // room's ground is built for the question
        var doors = DoorsTo(arm, view, targetCell);
        void Arrive(string cell, IReadOnlyList<int> samples, int depth, int door)
        {
            (arrived.TryGetValue(cell, out var a) ? a : arrived[cell] = new HashSet<int>()).UnionWith(samples);
            queue.Enqueue((cell, depth, samples, door));
        }
        Arrive(actorCell, g0.StartAt(V(r0.Position), pass), 0, -1);
        while (queue.Count > 0)
        {
            var (cell, depth, samples, came) = queue.Dequeue();
            var known = reached.TryGetValue(cell, out var k) ? k : reached[cell] = new();
            if (samples.All(x => Got(cell, x))) continue;
            var g = Ground(arm, cell, h)!;
            var earlier = known.ToArray(); var now = g.Reach(samples, pass);
            if (cell == targetCell && came >= 0) { comes ??= came; if (usePoint is not null && now.Any(usePoint)) gets ??= came; }
            bool Fresh(int x) => now.Contains(x) && !earlier.Any(s => s.Contains(x));
            known.Add(now);
            foreach (var d in g.Scene.LoadDoors)
            {
                var door = g.Scene.Refs[d.Ref].Key;
                var there = view.CellOf(d.OtherDoor);
                var gt = there is null ? null : Ground(arm, there, h);
                // where an actor comes through this door on this side: the far door's own arrival, else the door itself
                // (for a door from outdoors, its arrival into this cell); else the door itself
                var here = gt?.Scene.LoadDoors.FirstOrDefault(x => gt.Scene.Refs[x.Ref].Key == d.OtherDoor) is { } back ? V(back.Arrival)
                         : view.Arrivals(cell).FirstOrDefault(x => x.Door == door) is { } inward ? inward.Point : V(g.Scene.Refs[d.Ref].Position);
                // a door an earlier reach of this cell got to was followed from that reach, at its lesser depth
                if (!g.BeforeDoor(door, here, pass).Any(Fresh)) continue;
                // plan 13.23 (1): a door outdoors or into a room that cannot be read is an open way, never a silent skip
                if (there is null) { outdoors.Add((door, cell)); continue; }
                // past the door limit it is the limit that ends the walk, whether the room behind the door was scanned or not
                if (gt is null) { if (!Asked(there) && depth + 1 > input.Limits.DoorFollowDepth) beyond.Add((there, null)); else unread.Add((door, there)); continue; }
                var (arrival, assumed) = Landing(gt, V(d.Arrival));
                // plan 13.28 (3), 13.30 (4): a door that brings an NPC out where no body starts is an open way, never dropped
                // Where only the generous pass finds a place (one inside the solid that covers the arrival, whose sides the line
                // to it never crosses), the way is open too: what it reaches from there counts, what it does not is no loss.
                if (assumed)
                    noStart.Add((door, there, V(d.Arrival)));
                if (arrival.Count == 0) continue;
                ways.Add((cell, g.BeforeDoor(door, here, pass).Where(now.Contains).ToList(), there));
                through.Add((cell, door, here, there, V(d.Arrival))); by.Add(came);
                if (depth + 1 > input.Limits.DoorFollowDepth) beyond.Add((there, arrival));
                else Arrive(there, arrival, depth + 1, through.Count - 1);
            }
        }
        _followed = _followed with { Gets = gets ?? comes };
        var stop = beyond.FirstOrDefault(b => b.Samples?.Any(x => !Got(b.Cell, x)) ?? !reached.ContainsKey(b.Cell));
        var stopped = stop.Cell is null ? null
            : NotAssessedReason.Of(NotAssessedCode.DoorFollowDepth, ("place", view.Name(FormKey.Factory(stop.Cell))),
                                   ("doors", input.Limits.DoorFollowDepth.ToString(CultureInfo.InvariantCulture)), ("target", targetName));
        // a room this scan did not ask for leaves the way open only when a way may lead through it: by its own doors, or those of the
        // rooms not read behind it, out at a place this walk did not reach from which the use is reached, or outdoors and on from there
        var notAsked = unread.Where(u => !Asked(u.Cell)).Select(u => (u.Door, u.Cell, Behind: UnreadFrom(u.Cell))).ToList();
        if (stopped is null && (unread.FirstOrDefault(u => Asked(u.Cell)) is { Cell: not null } closed ? closed
                : notAsked.Where(u => ComesOut(u.Behind)).Select(u => (u.Door, u.Cell)).FirstOrDefault()) is { Cell: not null } way)
            stopped = RoomUnread(view, way.Door, way.Cell, targetName);
        // it counts where the ground there leads on to the use
        if (stopped is null && noStart.FirstOrDefault(o => AssumedLeadsOn(o.Cell, Ground(arm, o.Cell, h)!, o.Door, o.At)) is { Cell: not null } land)
        {
            bool on = WalkOn(land.Cell, Ground(arm, land.Cell, h)!.StartAt(land.At, AccessPass.Generous)) is not null;
            stopped = ArrivalWhy(view, Ground(arm, land.Cell, h)!, land.Door, land.At, land.Cell, targetName, on, unplaced ?? (on ? null : NotAssessedReason.LinkEnds));
        }
        // outdoors leads somewhere new only through another door from outdoors whose arrival no walk here reached, and from
        // which a place the target is used from that no walk here reached can be walked to (plan 13.28 (1), 13.30 (1)): a room
        // elsewhere with a door from outdoors and no way on to the target, or a part of the target's room walled off from the
        // use, opens nothing
        var outThrough = notAsked.Where(u => u.Behind.Any(c => view.LeadsOutdoors(c) != false)).ToList();
        if (stopped is null && outdoors.Count + outThrough.Count > 0)
        {
            Step("way outdoors", arm, targetCell);
            var exits = outdoors.Select(o => o.Door).ToHashSet();
            // a way on that reaches the use with nothing open wins; else the first that stops open on the way, with that reason,
            // which comes before the outdoor leg in the fixed order (turn 7 ruling 2: "or stops on the way there at something
            // itself open")
            var leads = view.Cells.Where(doors.Leads).SelectMany(c => Ground(arm, c, h) is not { } ga ? Enumerable.Empty<NpcLead?>() : view.Arrivals(c)
                .Where(a => a.FromCell is null && !exits.Contains(a.Door))
                .Select(a =>
                {
                    var (from, assumed) = Landing(ga, a.Point);
                    // reviewer point 21: a door from outdoors that brings an NPC out where no body starts is kept as an open way
                    // with what stands there, where the ground there leads on to the use
                    if (from.Any(x => !Got(c, x)) && WalkOn(c, from) is { } led) return led;
                    if (!assumed || !AssumedLeadsOn(c, ga, a.Door, a.Point)) return null;
                    bool on = WalkOn(c, ga.StartAt(a.Point, AccessPass.Generous)) is not null;
                    return new NpcLead(ArrivalWhy(view, ga, a.Door, a.Point, c, targetName, on, unplaced ?? (on ? null : NotAssessedReason.LinkEnds)));
                })).OfType<NpcLead>().ToList();
            if (leads.Count == 0) stopped = ThroughUnread();
            else stopped = leads.All(l => l.Open is not null) ? leads[0].Open
                : outdoors.Count == 0 ? RoomUnread(view, outThrough[0].Door, outThrough[0].Cell, targetName)
                : NotAssessedReason.Of(NotAssessedCode.OutdoorLegUnmeasured, ("place", view.Place(outdoors[0].Cell)), ("object", view.Name(outdoors[0].Door)), ("target", targetName));
        }
        return (arrived.TryGetValue(targetCell, out var at) ? at.Order().ToList() : [], stopped);

        // plan 13.32 (2), which corrects 13.30 (2): a room whose geometry could not be read but whose records were keeps the
        // doors its records name, and they are followed like any other door: when such a room has a door from outdoors, the
        // way outdoors counts if it is the target's room, or if one of its doors (or of the unread rooms its doors lead into)
        // comes out at a place of a read room the walk did not reach, from which the use is reached. A room of which no record
        // could be read (not among the cells) has undecided connectivity: a known door of a read room into it that comes out
        // at such a place leaves the way open. Unread rooms are never taken as joined to each other. Each names the unread room.
        NotAssessedReason? ThroughUnread()
        {
            foreach (var u in view.Cells.Where(c => doors.LetsIn(c) && view.Arrivals(c).Any(a => a.FromCell is null) && Ground(arm, c, h) is null))
            {
                if (u == targetCell) return Unread(view.Arrivals(u).First(a => a.FromCell is null).Door, u);
                // a door is one record and may lead one way only: these rooms' records were read, so the doors they name are all the ways out of them
                if (ComesOutBy(UnreadFrom(u, doors.LetsIn)) is { } door) return Unread(door, u);
            }
            foreach (var c in view.Cells.Where(doors.Leads))
            {
                if (Ground(arm, c, h) is not { } g) continue;
                foreach (var d in g.Scene.LoadDoors)
                    if (view.CellOf(d.OtherDoor) is { } u && !view.Cells.Contains(u) && Onward(x => x == u, d) is { } door) return Unread(door, u);
            }
            return null;
        }

        // an unread room and the unread rooms its own doors lead into, by the arrivals their records name (only those <paramref name="among"/>
        // accepts, when given)
        HashSet<string> UnreadFrom(string u, Func<string, bool>? among = null)
        {
            var through = new HashSet<string>(StringComparer.Ordinal) { u };
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var c in view.Cells.Where(c => among?.Invoke(c) != false && !through.Contains(c) && view.Arrivals(c).Any(a => a.FromCell is { } f && through.Contains(f)) && Ground(arm, c, h) is null).ToList())
                    grew |= through.Add(c);
            }
            return through;
        }

        // whether one of these rooms' own doors comes out at a place this walk did not reach from which the use is reached, or where no
        // body starts (an open way, as for a room that is read). A door is one record and may lead one way only, so the doors out are
        // the arrivals their records name; only where a room's records say nothing do the read rooms' doors into it stand for them
        bool ComesOut(IReadOnlySet<string> rooms) =>
            ComesOutBy(rooms) is not null || rooms.Where(r => !view.Cells.Contains(r)).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } bare && Onward(bare.Contains) is not null;

        // the door of a read room, on its side, that an arrival these rooms' records name comes out by at such a place
        FormKey? ComesOutBy(IReadOnlySet<string> rooms)
        {
            foreach (var c in view.Cells.Where(doors.Leads))
                if (view.Arrivals(c).Where(a => a.FromCell is { } f && rooms.Contains(f)).ToList() is { Count: > 0 } ins && Ground(arm, c, h) is { } g)
                    foreach (var a in ins)
                        if (LandingLeadsOn(c, g, a.Door, a.Point)) return a.Door;
            return null;
        }

        // where a door brings an NPC out, and whether that place is assumed: only one the strict pass finds is a place the NPC is known to
        // stand on. One that only the generous pass finds is beside the walking ground or covered, and none at all is no place. What is reached
        // from an assumed place counts; a way that fails from it is not measured, so it is never a loss (plan 13.28 (3), 13.30 (4)).
        (IReadOnlyList<int> Samples, bool Assumed) Landing(AccessNpcGround g, Vector3 at)
        {
            var samples = g.StartAt(at, pass);
            return (samples, samples.Count == 0 || pass == AccessPass.Generous && g.StartAt(at, AccessPass.Strict).Count == 0);
        }

        bool LandingLeadsOn(string c, AccessNpcGround g, FormKey door, Vector3 at)
        {
            var (start, assumed) = Landing(g, at);
            return start.Any(x => !Got(c, x)) && WalkOn(c, start) is not null || assumed && AssumedLeadsOn(c, g, door, at);
        }

        // the ground an assumed place is judged by, one rule for the first door and every later one: with navmesh underfoot it is known which
        // ground that is, the ground nearest to the place that a body stands on (reviewer point 21), one ground for both bodies; with none, which ground
        // of the room the NPC comes to is not measured, so it is all of it
        IReadOnlyList<int> AssumedGround(AccessNpcGround g, FormKey door, string c, Vector3 at)
        {
            if (!g.GroundUnder(at)) return Enumerable.Range(0, g.Samples.Count).ToList();
            _followed.Aside.Add((door, c, at));
            return g.AssumedLanding(at, pass).Ground;
        }

        // whether the two bodies come to different ground from such a place: the way is then open wherever that room may lead on to the target.
        // Why is what stands at the place itself (ArrivalWhy)
        bool LandingUnsure(string c, AccessNpcGround g, Vector3 at) => doors.Leads(c) && g.GroundUnder(at) && !g.AssumedLanding(at, pass).Agreed;

        bool AssumedLeadsOn(string c, AccessNpcGround g, FormKey door, Vector3 at) => LandingUnsure(c, g, at) || WalkOn(c, AssumedGround(g, door, c, at)) is not null || c == targetCell && g.Samples.Count == 0;

        // a door of a read room whose far side is a room <paramref name="from"/> accepts, coming out at a place the walk did not
        // reach from which the use is reached (only door <paramref name="only"/> when given)
        FormKey? Onward(Func<string, bool> from, AccessLoadDoorFacts? only = null)
        {
            foreach (var c in view.Cells.Where(doors.Leads))
            {
                if (Ground(arm, c, h) is not { } g) continue;
                foreach (var d in g.Scene.LoadDoors)
                {
                    if (only is not null && !ReferenceEquals(d, only)) continue;
                    if (view.CellOf(d.OtherDoor) is not { } u || !from(u)) continue;
                    var door = g.Scene.Refs[d.Ref].Key;
                    // where the door brings an NPC out on this side; when the far room's records say nothing, the triangles the
                    // door table puts before the door
                    if (view.Arrivals(c).FirstOrDefault(x => x.Door == door) is { } inward)
                    {
                        if (LandingLeadsOn(c, g, door, inward.Point)) return door;
                        continue;
                    }
                    var start = g.BeforeDoor(door);
                    if (start.Any(x => !Got(c, x)) && WalkOn(c, start) is not null) return door;
                }
            }
            return null;
        }

        // whether a walk of this pass from samples of a room, through load doors within the depth limit, gets to a place the
        // target is used from (<paramref name="usePoint"/>; null: any ground in the target's room) that the walk from the actor
        // did not reach: null when it does not. Plan 13.32 (2): a room whose geometry could not be read but whose records were
        // is passed by the doors its records name, like any other, and the way names it; a room of which nothing could be read,
        // or a door beyond the depth limit, is something itself open that the walk stops at (turn 7 ruling 2). A way that gets
        // there with nothing open wins.
        NpcLead? WalkOn(string cell, IReadOnlyList<int> from)
        {
            if (!doors.Leads(cell)) return null;
            var seen = new Dictionary<string, List<IReadOnlySet<int>>>(StringComparer.Ordinal);
            var passed = new HashSet<string>(StringComparer.Ordinal);
            // in the order of the doors it takes to a room; no samples: a room whose shapes were not read
            var q = new Queue<(string Cell, int Depth, IReadOnlyList<int>? Samples, NotAssessedReason? Via)>();
            q.Enqueue((cell, 0, from, null));
            // a way that ends at the number of doors is said only where no other gets there
            NotAssessedReason? open = null, tooFar = null;
            while (q.Count > 0)
            {
                var (c, depth, samples, via) = q.Dequeue();
                if (samples is null) { Pass(c, depth, via!); continue; }
                // a walk that passed something open is kept apart from one that did not, so it never hides a clear way
                var key = via is null ? c : c + "\n";
                var known = seen.TryGetValue(key, out var k) ? k : seen[key] = new();
                if (samples.All(x => known.Any(s => s.Contains(x)))) continue;
                var g = Ground(arm, c, h)!;
                var earlier = known.ToArray(); var now = g.Reach(samples, pass);
                bool Fresh(int x) => now.Contains(x) && !earlier.Any(s => s.Contains(x));
                known.Add(now);
                if (c == targetCell && now.Any(x => Fresh(x) && !Got(c, x) && (usePoint is null || usePoint(x))))
                {
                    if (via is null) return new NpcLead(null);
                    open ??= via;
                    continue;
                }
                foreach (var d in g.Scene.LoadDoors)
                {
                    // a door outdoors: the way outdoors is what this walk is weighing
                    if (view.CellOf(d.OtherDoor) is not { } there || !doors.Leads(there)) continue;
                    var gt = Ground(arm, there, h);
                    var door = g.Scene.Refs[d.Ref].Key;
                    var here = gt?.Scene.LoadDoors.FirstOrDefault(x => gt.Scene.Refs[x.Ref].Key == d.OtherDoor) is { } back ? V(back.Arrival) : V(g.Scene.Refs[d.Ref].Position);
                    if (!g.BeforeDoor(door, here, pass).Any(Fresh)) continue;
                    if (depth + 1 > input.Limits.DoorFollowDepth) { tooFar ??= DepthStop(there); continue; }
                    if (gt is not null)
                    {
                        var (arrival, assumed) = Landing(gt, V(d.Arrival));
                        if (arrival.Count > 0) q.Enqueue((there, depth + 1, arrival, via));
                        if (assumed) NoLanding(there, gt, door, V(d.Arrival), depth + 1, via ?? ArrivalWhy(view, gt, door, V(d.Arrival), there, targetName, getsThere: false, NotAssessedReason.LinkNoStart));
                    }
                    else if (!view.Cells.Contains(there)) open ??= Unread(door, there);
                    else q.Enqueue((there, depth + 1, null, via ?? Unread(door, there)));
                }
            }
            return (open ?? tooFar) is { } stopped ? new NpcLead(stopped) : null;

            // the doors a room whose geometry was not read leads on through, by the arrivals its records name
            void Pass(string u, int depth, NotAssessedReason via)
            {
                if (!passed.Add(u)) return;
                foreach (var c in view.Cells)
                    foreach (var a in view.Arrivals(c))
                    {
                        if (a.FromCell != u || !doors.Leads(c)) continue;
                        if (depth + 1 > input.Limits.DoorFollowDepth) { tooFar ??= DepthStop(c); continue; }
                        if (Ground(arm, c, h) is not { } gc) q.Enqueue((c, depth + 1, null, via));
                        else
                        {
                            var (st, assumed) = Landing(gc, a.Point);
                            if (st.Count > 0) q.Enqueue((c, depth + 1, st, via));
                            if (assumed) NoLanding(c, gc, a.Door, a.Point, depth + 1, via);
                        }
                    }
            }

            // a door that brings an NPC out at an assumed place is a way nothing measured to its end, never dropped (Landing): it is open,
            // with that reason, where the ground it is judged by leads on to the use, and where the room has no ground to tell by
            void NoLanding(string c, AccessNpcGround g, FormKey door, Vector3 at, int depth, NotAssessedReason why)
            {
                if (g.Samples.Count == 0 || LandingUnsure(c, g, at)) open ??= why;
                else q.Enqueue((c, depth, AssumedGround(g, door, c, at), why));
            }
        }

        NotAssessedReason DepthStop(string cell) => NotAssessedReason.Of(NotAssessedCode.DoorFollowDepth, ("place", view.Name(FormKey.Factory(cell))),
                                                                         ("doors", input.Limits.DoorFollowDepth.ToString(CultureInfo.InvariantCulture)), ("target", targetName));
        NotAssessedReason Unread(FormKey door, string u) => RoomUnread(view, door, u, targetName);
    }

    /// <summary>The samples of the target's room from which the seat is used in one pass: those within the pass's entry band of
    /// an allowed entry's edge, as <see cref="Steps"/> reads them; null when no entry can be placed (any ground of the room then
    /// counts).</summary>
    IReadOnlySet<int>? UsePoint(AccessNpcGround g, List<SeatApproach> stands, AccessPass pass) =>
        stands.Count == 0 ? null : stands.SelectMany(a => EntryGround(g, a, pass)).ToHashSet();

    HashSet<int> GroundAt(AccessNpcGround g, List<SeatApproach> stands) => stands.SelectMany(a => GroundAt(g, a)).ToHashSet();

    IEnumerable<int> GroundAt(AccessNpcGround g, SeatApproach a) => EntryGround(g, a, AccessPass.Generous);

    /// <summary>The unread object whose bounds alone stop the strict body at an entry's stand or on its way into the seat; null where a read solid
    /// stops it there, whatever the bounds say.</summary>
    static AccessUnreadShape? BoundsAlone(AccessNpcGround g, SeatApproach a, int stopper, int seatRef) =>
        g.Scene.Unread.FirstOrDefault(x => x.Ref == stopper && x.KnownBounds is not null) is { } shape
        && !g.StoppersOn(a.Stand, new Vector3(a.Marker.X, a.Marker.Y, a.Stand.Z), AccessPass.Strict, seatRef, unread: false).Contains(stopper) ? shape : null;

    /// <summary>The same as a question about one sample: whether the seat is used from it.</summary>
    Func<int, bool>? UseHere(AccessNpcGround g, List<SeatApproach> stands, AccessPass pass)
    {
        var at = UsePoint(g, stands, pass);
        return at is null ? null : at.Contains;
    }

    /// <summary>Why a start at <paramref name="p"/> (<paramref name="who"/> starting at <paramref name="start"/>; its own
    /// reference <paramref name="self"/>, if any, left out) has no strict place, by what stands there (plan 13.28 (2), 13.38
    /// (3)). <paramref name="places"/>: the samples it had to reach, where they are not those underfoot (a load door's
    /// own triangle). <paramref name="getsThere"/>: whether the generous body gets from there to the use; where it does not, the head room is not
    /// all that is open, however one line to a place inside the same object reads. <paramref name="link"/>: why no way is shown to lead from there to the
    /// target (null: one is, or the place is the use itself). <paramref name="door"/>: the door that brings the NPC in there, where one does.</summary>
    NotAssessedReason StartCovered(AccessNpcGround g, IAccessArmView view, string who, FormKey? self, Vector3 p, string start, string targetName, bool getsThere, string? link, IReadOnlyList<int>? places = null, string? door = null, string? use = null)
    {
        // said by the caller that asks it of a use point: nothing found here tells the two apart
        (string, string)[] at = use is null ? [] : [(NotAssessedReason.AtUsePart, use)];
        var by = link is null ? AccessNpcGround.HeadRoomChoice.StartOnWay : AccessNpcGround.HeadRoomChoice.AtStart;
        (string, string)[] unshown = link is null ? [] : [door is null ? ("starter", who) : ("door", door), link == NotAssessedReason.OnlyItsOwnDoor.Value ? NotAssessedReason.OnlyItsOwnDoor : ("link", link)];
        if (places is null && !g.GroundUnder(p)) return NotAssessedReason.Of(NotAssessedCode.NpcStartOffWalkingGround, [("actor", who), ("start", start), ("target", targetName), .. HowFarOff(g, p), .. at]);
        if (places is null && g.FloorsApart(p) is { } apart) return NotAssessedReason.Of(NotAssessedCode.NpcStartBetweenFloors, [("actor", who), ("start", start), ("apart", Num(apart)), ("target", targetName), .. at]);
        NotAssessedReason ShutOff(int by) => NotAssessedReason.Of(NotAssessedCode.NpcStartShutOff, [("actor", who), ("object", view.Name(g.Scene.Refs[by].Key)), ("mod", g.Scene.Refs[by].Plugin),
                                                                  ("start", start), ("target", targetName), .. at]);
        NotAssessedReason UnreadShape(int u)
        {
            var why = g.Scene.Unread.First(x => x.Ref == u);
            return NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", view.Name(g.Scene.Refs[u].Key)), ("file", why.What), ("why", why.Why), ("target", targetName));
        }
        if (g.UnreadAt(p, g.Body(AccessPass.Strict).Radius).FirstOrDefault(-1) is var u && u >= 0) return UnreadShape(u);
        // three different things: want of head room, a solid the body overlaps where the actor stands, and a clear place none of whose
        // lines to the samples of the triangle under it is clear (a strict start is exactly those samples with a clear line)
        int? me = g.Scene.Refs.FirstOrDefault(r => r.Key == self)?.Index;
        var own = (places ?? g.StartPlaces(p)).Select(k => g.Samples[k].P).ToList();
        // plan 13.39 (2): stopped there only by a solid the generous body walks under: the head room is what is open
        if (own.Count > 0 && g.HeadRoomAtStart(p, own, me, getsThere) is { } room) return HeadRoomWhy(g, view, room, by, who, targetName, unshown, at);
        // (what only hangs over it, however high while no head room is measured, does not stand there)
        var over = g.StandingAt(p, own, me).FirstOrDefault(-1);
        // turn 7 ruling 4: navmesh underfoot, nothing unread and nothing standing there, and no place of the raster falls on it. That is not a
        // width (plan 13.232): the navmesh is called narrow only where it was measured there and is narrower than the NPC's body
        if (over < 0 && own.Count == 0)
        {
            float body = 2 * g.Body(AccessPass.Strict).Radius;
            bool any = g.AnyPlaceUnderfoot(p);
            return !any && g.WidthAt(p, body) is var across && across < body
                ? NotAssessedReason.Of(NotAssessedCode.NpcStartOnNarrowNavmesh, [("actor", who), ("start", start), ("across", Num(across)), ("target", targetName), .. at])
                : NotAssessedReason.Of(NotAssessedCode.NpcStartNoPlace, [("actor", who), ("start", start), ("why", any ? NotAssessedReason.WhyPlacesOffHeight : NotAssessedReason.WhyNoPlaceOnTriangle), ("target", targetName), .. at]);
        }
        if (over < 0 && g.CutsStart(p, own, me) is { } cut)
        {
            if (cut.HeadRoom is { } height) return HeadRoomWhy(g, view, (cut.Owner, height), by, who, targetName, unshown, at);
            if (g.Scene.Unread.Any(x => x.Ref == cut.Owner)) return UnreadShape(cut.Owner);
            return ShutOff(cut.Owner);
        }
        if (over < 0)
        {
            // a solid on the way that stands clear of both ends, as the strict body's own test of the line names it
            int on = own.OrderBy(n => Vector3.DistanceSquared(n, p)).Select(n => g.StoppersOn(p, n, AccessPass.Strict, me).FirstOrDefault(-1)).FirstOrDefault(x => x >= 0, -1);
            if (on < 0) throw new InvalidOperationException($"The NPC check found no reason why {who} has no start at {start}; this is a fault in SkyWright, please report it with this load order.");
            return g.Scene.Unread.Any(x => x.Ref == on) ? UnreadShape(on) : ShutOff(on);
        }
        return NotAssessedReason.Of(NotAssessedCode.NpcStartObstructed, [("actor", who), ("object", view.Name(g.Scene.Refs[over].Key)), ("mod", g.Scene.Refs[over].Plugin),
                                    ("start", start), ("target", targetName), .. at]);
    }

    /// <summary>The parts that say what was measured over and under a place: that no navmesh lies there at any height, or how far off the nearest is, on
    /// which side and whose, or both where two lie as far off. A result saved without any of them did not look (NotAssessedReason's own template).</summary>
    static (string, string)[] HowFarOff(AccessNpcGround g, Vector3 p) => g.NavmeshOverOrUnder(p) switch
    {
        [] => [("searched", "at any height")],
        [var one] => [("distance", Num(MathF.Abs(one.Over))), ("side", one.Over < 0 ? "below" : "above"), ("mod", one.Plugin)],
        var two => [("distance", Num(MathF.Abs(two[0].Over))), ("above", two.First(x => x.Over > 0).Plugin), ("below", two.First(x => x.Over < 0).Plugin)],
    };

    /// <summary>Why an NPC who comes through <paramref name="door"/> has no start where it brings the NPC out, the same results as a
    /// named actor's own start (reviewer point 20): off every triangle, under a shape that could not be read, inside a solid
    /// (or under one too low) on intact navmesh, or on navmesh too narrow for a sample.</summary>
    NotAssessedReason ArrivalWhy(IAccessArmView view, AccessNpcGround g, FormKey door, Vector3 at, string cell, string targetName, bool getsThere, string? link) => Named(() => !g.GroundUnder(at)
        ? NotAssessedReason.Of(NotAssessedCode.NpcDoorArrivalOffNavmesh, [("object", view.Name(door)), ("place", view.Place(cell)), ("target", targetName), .. HowFarOff(g, at)])
        : StartCovered(g, view, "an NPC coming through " + view.Name(door), null, at, view.Place(cell), targetName, getsThere: getsThere, link, door: view.Name(door)));

    /// <summary>Why the strict pass found no start in the target's room (plan 13.28 (2), 13.38 (3)): for a named actor, what
    /// stands where it starts, else the open way its walk stopped at; for the room's NPCs, what stands at the first start in
    /// order (the actors placed in the room, whom the use speaks for, then the doors' arrivals): no navmesh there (a door's arrival: the door brings an
    /// NPC out off the navmesh), a shape that could not be read, a solid over it on intact navmesh, the head room, or navmesh
    /// too narrow for a sample.</summary>
    NotAssessedReason StrictStartWhy(string arm, IAccessArmView view, AccessNpcGround g, string cell, FormKey target, AccessUse use, bool getsThere, Func<IReadOnlyList<int>, string?> link, bool ownDoor = false)
    {
        string targetName = view.Name(target), place = view.Place(cell);
        // a named actor's own start is judged where it stands (StartCovered, in Measure); here its walk did not come into the
        // target's room, which is not a start
        if (!AccessActors.IsToken(use.ActorOrClass))
            return FollowEnds(arm, view, FormKey.Factory(use.ActorOrClass), cell, use, targetName, link);
        foreach (var r in Starters(g))
        {
            return StartCovered(g, view, view.Name(r.Key), r.Key, V(r.Position), place, targetName, getsThere, link(g.StartAt(V(r.Position), AccessPass.Generous)));
        }
        foreach (var a in view.Arrivals(cell))
        {
            if (ownDoor && a.Door == target) continue;
            return ArrivalWhy(view, g, a.Door, a.Point, cell, targetName, getsThere, link(g.StartAt(a.Point, AccessPass.Generous)));
        }
        if (ownDoor)
            return view.Arrivals(cell).FirstOrDefault(a => a.Door == target) is { } own ? ArrivalWhy(view, g, target, own.Point, cell, targetName, getsThere, NotAssessedReason.OnlyItsOwnDoor.Value)
                : NotAssessedReason.Of(NotAssessedCode.NpcNoStart, ("target", targetName), ("place", place));
        throw new InvalidOperationException($"The NPC check found no start in {place} for {targetName} and no reason why; this is a fault in SkyWright, please report it with this load order.");
    }

    /// <summary>Why a named NPC's strict walk ends before the target's room, with the last room it gets to: the walk is held against the way the generous body
    /// takes there, and at the first door on that way the strict body does not go through, what stops it on the way to that door is the reason. Where the
    /// generous body finds no way either, no way was found.</summary>
    NotAssessedReason FollowEnds(string arm, IAccessArmView view, FormKey actor, string cell, AccessUse use, string targetName, Func<IReadOnlyList<int>, string?> link)
    {
        string who = view.Name(actor), home = view.CellOf(actor)!;
        var none = NotAssessedReason.Of(NotAssessedCode.NpcRouteNotFound, ("actor", who), ("start", view.Place(home)), ("place", view.Place(cell)), ("target", targetName));
        if (!_legs.TryGetValue((arm, use.ToString(), AccessPass.Strict), out var strict) || !_legs.TryGetValue((arm, use.ToString(), AccessPass.Generous), out var wide)) return none;
        // the doors of the generous walk that gets there, each the one the walk had come in by, back to its start: two doors into one room can
        // lead into parts of it that do not join
        if (wide.Way.Gets is not { } last) return none;
        var way = new List<(string Cell, FormKey Door, Vector3 Here, string To, Vector3 Landing)>();
        for (int at = last; at >= 0; at = wide.Way.By[at]) way.Add(wide.Way.Through[at]);
        way.Reverse();
        var leg = way.FirstOrDefault(t => !strict.Way.Through.Any(s => s.Cell == t.Cell && s.Door == t.Door));
        if (leg.Cell is null) return none;
        var g = Ground(arm, leg.Cell, strict.Who)!;
        var from = new Dictionary<AccessPass, IReadOnlyList<int>>();
        foreach (var (pass, w) in new[] { (AccessPass.Strict, strict.Way), (AccessPass.Generous, wide.Way) }) from[pass] = w.Arrived.TryGetValue(leg.Cell, out var s) ? [.. s.Order()] : [];
        NotAssessedReason why; string? open = link(wide.Way.Arrived.TryGetValue(cell, out var came) ? [.. came.Order()] : []);
        if (from[AccessPass.Strict].Count == 0)
            // the strict body has no place at its own start (it comes into every room before this one)
            why = leg.Cell == home ? StartCovered(g, view, who, actor, V(g.Scene.Refs.First(r => r.Key == actor).Position), view.Place(home), targetName, getsThere: true, open) : none;
        else
        {
            var door = view.Name(leg.Door);
            var point = PointOf(g, AccessTargetKind.LoadDoor, g.Scene.LoadDoors.First(d => g.Scene.Refs[d.Ref].Key == leg.Door).Ref, leg.Door, leg.Here);
            var reach = from.ToDictionary(f => f.Key, f => new List<(AccessStart, IReadOnlySet<int>)> { (new AccessStart(AccessStartKind.NamedActor, use.ActorOrClass), g.Reach(f.Value, f.Key)) });
            var step = PointSteps(g, view, leg.Door, point, reach, AccessPass.Strict, (body, links, strips, gaps) => g.Reach(from[body], body, true, links, strips, gaps), who);
            // the walk gets to the door but not through it: the far side gives the strict body no place
            why = step.Why ?? (Ground(arm, leg.To, strict.Who) is { } far ? ArrivalWhy(view, far, leg.Door, leg.Landing, leg.To, targetName, getsThere: true, open) : none);
            return why.WithReached($"{who} gets as far as {view.Place(leg.Cell)}, from which the way to {targetName} goes on through {door}.");
        }
        return why.WithReached($"{who} gets no farther than {view.Place(leg.Cell)}.");
    }

    static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>The place an NPC walks to for a use that is not a seat (brief S2 turn 12 item 2; plan 2.2): an idle marker (it
    /// stands there: the walking ground under the marker with room for its body), a load door (the triangles the navmesh's door
    /// table puts before the door; where the table names none, the walking ground under the door) or a reference a package names
    /// (the walking ground under it). <see cref="Strict"/> and <see cref="Generous"/> are the samples a body of that pass walks
    /// to the place from (a clear line to it, the target's own shape left out); <see cref="Near"/> the walking ground within one
    /// raster square of it; <see cref="OnNavmesh"/> whether navmesh lies under it. Where no navmesh lies under the place, how far
    /// an NPC goes off its navmesh to use it is not measured: the generous pass takes any walking ground on its storey.</summary>
    sealed record NpcPoint(AccessTargetKind Kind, int Ref, Vector3 At, IReadOnlyList<int> Strict, IReadOnlyList<int> Generous, IReadOnlyList<int> Near, bool OnNavmesh)
    {
        /// <summary>For a load door with a triangle of its own: the point the last approach is measured to (where an NPC comes through it on this
        /// side), which need not lie over that triangle. Null: the place itself, among the places round it.</summary>
        public Vector3? To { get; init; }

        /// <summary>A load door whose own navmesh triangle holds no place to stand (Codex 18:22 (b)): no substitute place is
        /// taken; the use is not settled, with that reason.</summary>
        public bool NoPlaceInDoorTriangle { get; init; }

        public IReadOnlyList<int> Of(AccessPass pass) => pass == AccessPass.Strict ? Strict : Generous;
        /// <summary>The last step a walk to the place can establish: body room at an idle marker; for the others, the place.</summary>
        public AccessStep Last => Kind == AccessTargetKind.IdleMarker ? AccessStep.BodyRoomAtEntry : AccessStep.WalkingGroundAtUsePoint;
    }

    NpcPoint PointOf(AccessNpcGround g, AccessTargetKind kind, int targetRef, FormKey target, Vector3? arrival = null)
    {
        var at = V(g.Scene.Refs[targetRef].Position);
        // a load door: the places of its own triangle from which the last approach to the door is clear for the pass's body
        // (the walk's own body test, the door's own shape left out), to where an actor comes through it on this side (its
        // arrival; the door itself where the record gives none). Reaching the triangle on the far side of a wall that
        // crosses it is reaching the triangle, not the door (Codex 18:22 (a), (c)); a triangle with no place in it is never
        // replaced by the ground under the door (b).
        if (kind == AccessTargetKind.LoadDoor && g.HasDoorTriangle(target))
        {
            var before = g.BeforeDoor(target);
            if (before.Count == 0) return new(kind, targetRef, at, [], [], [], true) { NoPlaceInDoorTriangle = true };
            var to = arrival ?? at;
            // a walk that stands at one of these places is at the door, whichever navmesh record's links it came by
            return new(kind, targetRef, at, g.SamePlaces(g.BeforeDoor(target, to, AccessPass.Strict, targetRef)), g.SamePlaces(g.BeforeDoor(target, to, AccessPass.Generous, targetRef)), g.SamePlaces(before), true) { To = to };
        }
        bool on = g.GroundUnder(at);
        var strict = g.StartAt(at, AccessPass.Strict, targetRef);
        var generous = on ? g.StartAt(at, AccessPass.Generous, targetRef) : Near(g, at, float.PositiveInfinity, g.Body(AccessPass.Generous).StepUp);
        return new(kind, targetRef, at, strict, generous, Near(g, at, AccessNpcGround.Step, g.Body(AccessPass.Strict).StepUp), on);
    }

    /// <summary>The way back to a load door for the NPCs who come in through it: null where the door gives them no place to
    /// stand; <c>Why</c> null when they get back from every place they reach.</summary>
    sealed record NpcWayBack(NotAssessedReason? Why);
    readonly Dictionary<(AccessNpcGround, FormKey), NpcWayBack?> _wayBack = new();

    /// <summary>Plan 13.111 ruling 2, Codex 18:21: whether an NPC who comes in through <paramref name="door"/> walks back to it from
    /// every seat, marker and named reference of the room it walks to (strict). Once per door and ground: its reach from the
    /// arrival, and the places of that reach from which the door is reached by the moves' own directions. The first target (by
    /// key) every reached use point of which is cut off from the door is named; another exit does not hide it. It is never a
    /// loss: a walk back can stop only at a link the navmesh stores one way, and the generous pass takes such a link backwards,
    /// since the lab's walk across a missing link refutes an automatic loss (<see cref="AccessNpcGround.MayMove"/>).</summary>
    NpcWayBack? WayBack(AccessNpcGround g, IAccessArmView view, string cell, FormKey door, NpcPoint point)
    {
        if (_wayBack.TryGetValue((g, door), out var known)) return known;
        var start = view.Arrivals(cell).Where(a => a.Door == door).SelectMany(a => g.StartAt(a.Point, AccessPass.Strict)).Distinct().ToList();
        if (start.Count == 0) return _wayBack[(g, door)] = null;
        var reached = g.Reach(start, AccessPass.Strict);
        var returns = g.LeadingTo(reached, start.Concat(point.Strict), AccessPass.Strict);
        if (returns.Count == reached.Count) return _wayBack[(g, door)] = new(null);
        foreach (var u in view.UsesOf(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && u.TargetKind != AccessTargetKind.LoadDoor)
                              .DistinctBy(u => u.Use.Target).OrderBy(u => u.Use.Target, StringComparer.Ordinal))
        {
            if (!FormKey.TryFactory(u.Use.Target, out var t) || g.Scene.Refs.FirstOrDefault(r => r.Key == t) is not { } placed) continue;
            var seat = g.Scene.Seats.FirstOrDefault(s => s.Ref == placed.Index)?.ForAction(u.Use.Action);
            IEnumerable<int> at = u.TargetKind is AccessTargetKind.IdleMarker or AccessTargetKind.NamedReference ? PointOf(g, u.TargetKind, placed.Index, t).Strict
                : seat is null ? [] : Stands(g, seat, out _) is var stands && stands.All(a => a.Level) ? UsePoint(g, stands, AccessPass.Strict) ?? (IEnumerable<int>)[] : [];
            var here = at.Where(reached.Contains).ToList();
            if (here.Count > 0 && !here.Any(returns.Contains))
                return _wayBack[(g, door)] = new(NotAssessedReason.Of(NotAssessedCode.NpcWayBackOneWay, ("object", view.Name(t)), ("target", view.Name(door)), ("place", view.Place(cell))));
        }
        return _wayBack[(g, door)] = new(null);
    }

    /// <summary>The steps of a walk to a place in one pass: the walking ground at the place reached from a start, and at an idle
    /// marker room for the body there. The strict pass says why it stopped, as for a seat.</summary>
    NpcStepResult PointSteps(AccessNpcGround g, IAccessArmView view, FormKey target, NpcPoint point,
                             Dictionary<AccessPass, List<(AccessStart Start, IReadOnlySet<int> Reach)>> reach, AccessPass pass,
                             Func<AccessPass, AccessPass?, bool?, bool, IReadOnlySet<int>> reachWith, string actor)
    {
        if (point.NoPlaceInDoorTriangle)
        {
            if (pass != AccessPass.Strict) return new(null, point.Last, null, []);
            return new(AccessStep.WalkingGroundAtUsePoint, AccessStep.Start,
                       NotAssessedReason.Of(NotAssessedCode.NpcDoorTriangleNoPlace, ("target", view.Name(target)), ("place", view.Place(g.Scene.Cell.ToString()))), []);
        }
        var up = point.Of(pass);
        var by = reach[pass].Where(r => up.Any(r.Reach.Contains)).Select(r => r.Start).Distinct().OrderBy(s => s.Kind).ThenBy(s => s.Subject, StringComparer.Ordinal).ToList();
        if (by.Count > 0) return new(null, point.Last, null, by) { UsedAt = [new(point.To ?? point.At, up, by)] };
        // at a marker whose own walking ground is reached and on which the body finds no room, the body room is what fails
        bool atGround = reach[pass].Any(r => point.Near.Any(r.Reach.Contains));
        var failed = point.Kind == AccessTargetKind.IdleMarker && point.OnNavmesh && up.Count == 0 && atGround ? AccessStep.BodyRoomAtEntry
            : up.Count > 0 && !atGround ? AccessStep.OnTheWay : AccessStep.WalkingGroundAtUsePoint;
        if (pass != AccessPass.Strict) return new(failed, failed, null, []);
        string targetName = view.Name(target);
        // a door's reference may stand away from the place NPCs come to it at: what is in the way is looked for toward that place
        var to = point.To ?? point.At;
        var place = new SeatApproach("front", true, to, to, to);
        // the door's own triangle reached but no place from which the door itself is: what stands between them is named
        var why = up.Count > 0 || point is { Kind: AccessTargetKind.LoadDoor, OnNavmesh: true } && atGround ? Evidence(() => WalkWhy(g, view, [place], point.Ref, targetName, reachWith, actor, up.Count > 0 ? point : null))
            : !point.OnNavmesh ? NotAssessedReason.Of(NotAssessedCode.NpcUsePointOffWalkingGround, ("target", targetName), ("place", view.Place(g.Scene.Cell.ToString()))).HoldsWhereverDoorsStand()
            : Evidence(() => StartCovered(g, view, "an NPC at " + targetName, target, point.To ?? point.At, view.Place(g.Scene.Cell.ToString()), targetName, reach[AccessPass.Generous].Any(r => point.Generous.Any(r.Reach.Contains)), null,
                                          point.To is null ? null : point.Near, use: failed == AccessStep.BodyRoomAtEntry ? AccessUsePointWords.Reached : NotAssessedReason.AtUse));
        // the marker's ground is walked to and it is the room there that fails: from where, and to what
        List<int> near = [.. point.Near.Where(k => reach[pass].Any(r => r.Reach.Contains(k)))];
        var from = reach[pass].Where(r => near.Any(r.Reach.Contains)).Select(r => r.Start).Distinct().ToList();
        return new(failed, failed, why, []) { WalkedFrom = from, UsedAt = [new(point.To ?? point.At, near, from)] };
    }

    /// <summary>One way into a seat from one side: the side's word, whether a marker allows it, the point at the seat's own
    /// edge, where a strict body stands clear of the seat, and the marker it sweeps to; and whether the navmesh those two were
    /// put on is at the marker's height (<see cref="Approach"/>).</summary>
    sealed record SeatApproach(string Side, bool Allowed, Vector3 Edge, Vector3 Stand, Vector3 Marker, bool Level = true, AccessSeatMarker? Entry = null)
    {
        internal Vector3 End => Marker with { Z = Stand.Z };
    }

    /// <summary>From <paramref name="from"/> out along <paramref name="dir"/>: the first point clear of the seat's own collision
    /// (its edge), and the first where the strict body is clear of it (plan 2.5 step 4).</summary>
    SeatApproach Approach(AccessNpcGround g, int seatRef, Vector3 from, Vector2 dir, string side, Vector3 marker, bool allowed)
    {
        var own = g.TrianglesOf(seatRef);
        float radius = MathF.Max(g.Body(AccessPass.Strict).Radius, 1e-3f);
        // beyond the seat's farthest corner plus the body's radius the body is clear of the seat
        float far = own.Count == 0 ? 0 : own.Max(x => MathF.Max(Vector3.Distance(x.A, from), MathF.Max(Vector3.Distance(x.B, from), Vector3.Distance(x.C, from)))) + radius + 1;
        // the floor the seat is used from, before its shape is asked at that floor: the navmesh nearest in plan can be another storey's. Where that is more than a step from
        // the marker's height and other navmesh as near the seat as a body stands to use it is not, that other navmesh is the seat's floor. With none there, no floor is shown to be the seat's
        float step = g.Body(AccessPass.Generous).StepUp;
        bool Level(float z) => MathF.Abs(z - marker.Z) <= step;
        float nearest = NearestGround(g, new Vector2(from.X, from.Y));
        float? storey = Level(nearest) ? nearest : g.NearestHeight(new Vector2(from.X, from.Y), marker.Z, step, far + AccessNpcGround.Step);
        float floor = storey ?? nearest;
        float Under(Vector3 p)
        {
            // The nearest sample identifies a storey, but on a slope its height belongs to that sample.
            // Use the surface at each end of the approach whenever it is present there.
            float z = NearestGround(g, new(p.X, p.Y));
            if (storey is null) return z;
            if (!Level(z)) z = g.NearestHeight(new Vector2(p.X, p.Y), marker.Z, step, float.PositiveInfinity) ?? z;
            return g.EntryHeight(p with { Z = z }, marker.Z, step) ?? z;
        }
        Vector3? edge = null, stand = null;
        for (float t = 0; t <= far && stand is null; t += 1)
        {
            var p = new Vector3(from.X + dir.X * t, from.Y + dir.Y * t, floor);
            bool Meets(float r) => own.Any(x => AccessCollisionIndex.ColumnMeets(p.X, p.Y, r, floor + 1e-2f, floor + 1e5f, x));
            if (edge is null && !Meets(1e-3f)) edge = p;
            if (!Meets(radius)) stand = p;
        }
        var e = edge ?? from; var st = stand ?? e;
        return new(side, allowed, e with { Z = Under(e) }, st with { Z = Under(st) }, marker, storey is not null || g.Samples.Count == 0);
    }

    /// <summary>Each allowed entry side of the seat (plan 2.5 step 4). A side other than an unturned front needs the declared
    /// entry sense; while it is open that side is left out and <paramref name="senseOpen"/> says so.</summary>
    List<SeatApproach> Stands(AccessNpcGround g, AccessSeatFacts seat, out bool senseOpen)
    {
        if (!Table) return StandsOf(g, seat, out senseOpen);
        if (!_stands.TryGetValue((g, seat.Ref, seat.Action), out var s)) { var l = StandsOf(g, seat, out var open); _stands[(g, seat.Ref, seat.Action)] = s = (l, open); }
        senseOpen = s.Open;
        return s.Stands;
    }

    // a seat's sides are found once per action, setup and body (a ground is one setup, room and body)
    readonly Dictionary<(AccessNpcGround, int, string), (List<SeatApproach> Stands, bool Open)> _stands = new();
    readonly Dictionary<(AccessNpcGround, int, string), List<SeatApproach>?> _sides = new();

    List<SeatApproach> StandsOf(AccessNpcGround g, AccessSeatFacts seat, out bool senseOpen)
    {
        senseOpen = false;
        var list = new List<SeatApproach>();
        var r = g.Scene.Refs[seat.Ref];
        string? sense = FurnitureEntrySides.Sense(_cal);
        foreach (var e in seat.Entries)
            foreach (var (flag, word) in SideNames)
            {
                if (!e.Allowed.HasFlag(flag)) continue;
                float relative = e.Heading - r.Rotation.Z;
                Vector2? d = flag == AccessEntrySides.Front && MathF.Abs(relative) < 1e-4f ? FurnitureEntrySides.Front(r.Rotation.Z)
                           : FurnitureEntrySides.ApproachFrom(sense, r.Rotation.Z, relative, flag.ToString());
                if (d is not { } dir) { senseOpen = true; continue; }
                list.Add(Approach(g, seat.Ref, e.Point, dir, word, e.Point, true) with { Entry = seat.Markers.Single(m => m.Index == e.Index) });
            }
        return list;
    }

    /// <summary>The seat's four physical sides (plan 11.7), from its own place, whatever its markers allow; null while the
    /// entry sense is open (a side other than the front cannot be placed).</summary>
    List<SeatApproach>? Sides(AccessNpcGround g, AccessSeatFacts seat) =>
        !Table ? SidesFound(g, seat) : _sides.TryGetValue((g, seat.Ref, seat.Action), out var s) ? s : _sides[(g, seat.Ref, seat.Action)] = SidesFound(g, seat);

    List<SeatApproach>? SidesFound(AccessNpcGround g, AccessSeatFacts seat)
    {
        var r = g.Scene.Refs[seat.Ref];
        string? sense = FurnitureEntrySides.Sense(_cal);
        if (sense is null || seat.Entries.Count == 0) return null;
        var centre = V(r.Position);
        // of several markers one with navmesh at its height, so that the sides are those on the storey the seat is used from
        var marker = seat.Entries.Select(e => e.Point).Where(p => Approach(g, seat.Ref, p, FurnitureEntrySides.Front(r.Rotation.Z), "", p, true).Level).FirstOrDefault(seat.Entries[0].Point);
        return SideNames.Select(s => Approach(g, seat.Ref, centre, FurnitureEntrySides.ApproachFrom(sense, r.Rotation.Z, 0, s.Flag.ToString())!.Value,
                                              s.Word, marker, seat.Entries.Any(e => e.Allowed.HasFlag(s.Flag)))).ToList();
    }

    static readonly (AccessEntrySides Flag, string Word)[] SideNames =
        [(AccessEntrySides.Front, "front"), (AccessEntrySides.Left, "left"), (AccessEntrySides.Right, "right"), (AccessEntrySides.Behind, "back")];

    /// <summary>The order in which a sentence names the side still open (plan 11.7).</summary>
    static readonly string[] OpenSideOrder = ["left", "right", "back", "front"];

    static float NearestGround(AccessNpcGround g, Vector2 p) => g.NearestHeight(p);

    /// <summary>The samples of walking ground within <paramref name="band"/> of <paramref name="p"/> on its storey.</summary>
    static List<int> Near(AccessNpcGround g, Vector3 p, float band, float window) => g.Near(p, band, window);

    static List<int> Nearest(AccessNpcGround g, Vector3 p) => g.Nearest(p);

    // A shortfall needs an applicable measurement. With none, a continuous walk on the
    // navmesh can still reach the stand. No reach here is then a reason to keep the use open.
    IReadOnlyList<int> EntryGround(AccessNpcGround g, SeatApproach a, AccessPass pass)
    {
        var direct = g.GroundToEntry(a.Stand, a.Edge, pass);
        var b = _cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band;
        if ((pass == AccessPass.Strict ? b.Strict : b.Generous) is not { } band) return direct;
        bool InBand(int k)
        {
            var p = g.Samples[k].P;
            float d = Vector2.Distance(new(p.X, p.Y), new(a.Edge.X, a.Edge.Y));
            return pass == AccessPass.Strict ? b.Passes(d, AccessFavours.Higher) : !b.Refuses(d, AccessFavours.Higher);
        }
        return [.. direct.Union(Near(g, a.Edge, band, g.Body(pass).StepUp).Where(InBand)).Order()];
    }

    /// <summary>No allowed approach connects to walking ground. Measure each entry on the marker's own
    /// storey, without treating an obstruction on the way to a different point as the cause.</summary>
    NotAssessedReason? EntryShortfall(AccessNpcGround g, List<SeatApproach> stands, string targetName)
    {
        if (_cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band.Strict is not null
            || stands.Any(a => EntryGround(g, a, AccessPass.Strict).Count > 0)) return null;
        var distances = stands.Select(a => (Approach: a, Away: g.PlanDistance(new(a.Edge.X, a.Edge.Y), a.Marker.Z, g.Body(AccessPass.Generous).StepUp)));
        var (near, distance) = distances.Where(d => d.Away.HasValue).OrderBy(d => d.Away).FirstOrDefault();
        if (distance is not { } away) return null;
        return NotAssessedReason.Of(NotAssessedCode.EntryBandUnmeasured, [("side", near.Side), ("target", targetName),
            .. near.Entry is { } placed && stands.Any(a => a.Entry?.Index != placed.Index)
                ? [("marker", placed.Index.ToString(CultureInfo.InvariantCulture))] : Array.Empty<(string, string)>(),
            .. away >= 0.01f ? [("distance", Wide(away))] : Array.Empty<(string, string)>(),
            .. Held(AccessBehaviours.SeatEntryOffWalkingGround),
            .. near.Entry is { } m && NotAssessedReason.ModelEntry(m) is { } entry ? [("entry", entry)]
                : NotAssessedReason.ForLyingDown(AccessActions.For(AccessTargetKind.Furniture, near.Entry?.Animation))]).HoldsWhereverDoorsStand();
    }

    /// <summary>The steps of a seat use in one pass (plan 2.5 step 4): walking ground within the entry band of an allowed
    /// entry, body room where the body stands, the sweep into the seat, and completion where the calibration settles that NPCs
    /// sit. When no allowed entry passes, the seat's four physical sides decide (plan 11.7): every side closed keeps the
    /// failure; a side open or narrowed earns nothing and leaves the use open. <paramref name="usedAt"/> is given the entries the body gets furthest at, with the ground it is walked to there.</summary>
    NpcStepResult Steps(AccessNpcGround g, IAccessArmView view, FormKey target, AccessSeatFacts seat, List<SeatApproach> stands, bool senseOpen,
                        Dictionary<AccessPass, List<(AccessStart Start, IReadOnlySet<int> Reach)>> reach, AccessPass pass,
                        Func<AccessPass, AccessPass?, bool?, bool, IReadOnlySet<int>> reachWith, string actor, List<NpcStepResult.WalkEnd> usedAt)
    {
        bool strict = pass == AccessPass.Strict;
        int seatRef = seat.Ref;
        string targetName = view.Name(target);
        bool completion = _cal.AnswerFor(AccessBehaviours.NpcSeatUse, g.Walker.Holds).Answer == "yes";
        var last = completion ? AccessStep.Completion : AccessStep.SweepIntoSeat;
        var reached = reach[pass];

        if (stands.Count == 0 && g.Scene.Unread.FirstOrDefault(u => u.Ref == seatRef) is { } unreadSeat)
        {
            // the seat's own shape could not be read, so where it is entered is unknown: open for the strict pass, possible for
            // the generous one (plan 2.4)
            var self = g.Scene.Refs[seatRef];
            return strict ? new(AccessStep.WalkingGroundAtUsePoint, AccessStep.WalkingGroundAtUsePoint,
                                NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", view.Name(self.Key)), ("file", unreadSeat.What), ("why", unreadSeat.Why), ("target", targetName)), [])
                          : new(null, last, null, []);
        }
        if (stands.Count == 0)
        {
            // no side a sitter comes in from can be placed: nothing is known of the way to it, so the seat is neither lost nor
            // was it out of reach before
            return strict ? SidesOrWay(AccessStep.WalkingGroundAtUsePoint, AccessStep.Start, []) : new(null, last, null, []);
        }

        // which side is used is not known; that one object closes the way to every side of the seat, or hangs over it, is measured all the same, and is said first
        NpcStepResult SidesOrWay(AccessStep step, AccessStep last, IReadOnlyList<AccessStart> from) =>
            // (where a side has navmesh near only on another storey, the way to it is not known, and nothing is said to close it)
            Evidence(() => EverySide(g, seat) is { } every && every.All(a => a.Level) ? ClosedOrOver(reachWith(AccessPass.Strict, null, false, true), GroundAt(g, every)) : null) is { } closed
                ? new(AccessStep.OnTheWay, AccessStep.Start, closed, from) { Beside = SidesOpen() } : new(step, last, SidesOpen(), from);

        // what stands across the way first; then what crosses all of it only by hanging over it, by its height; an object that is neither keeps the words it had
        NotAssessedReason? ClosedOrOver(IReadOnlySet<int> inside, HashSet<int> goal)
        {
            var across = new List<(int W, float Depth)>();
            foreach (var x in AcrossTheWay(g, inside, goal, seatRef))
                if (g.CutsOff(x.W, inside, goal, true)) return Closed(g, view, x, targetName, actor); else across.Add(x);
            foreach (var (w, _) in across)
                if (g.HangsOver(w, inside, goal) is { } high) return HeadRoomWhy(g, view, (w, high), AccessNpcGround.HeadRoomChoice.OverEveryWay, actor, targetName);
            return across.Count > 0 ? Closed(g, view, across[0], targetName, actor) : null;
        }

        NotAssessedReason SideSense() => NotAssessedReason.EntrySides(targetName, seat).HoldsWhereverDoorsStand();
        NotAssessedReason SidesOpen() => senseOpen ? SideSense()
            : NotAssessedReason.Of(NotAssessedCode.SeatNamesNoEntrySide, [("target", targetName),
                .. NotAssessedReason.NoEntry(seat) is { } entry ? [("entry", entry)] : Array.Empty<(string, string)>()]).HoldsWhereverDoorsStand();

        var from = new List<AccessStart>();
        int best = 0; // 1 walking ground, 2 body room, 3 swept in
        SeatApproach? works = null;   // the first entry the body gets all the way into
        var blocked = new List<(SeatApproach A, int Stopper, int Got)>();
        foreach (var a in stands)
        {
            int got = 1, stop = g.StoppersAt(a.Stand, pass, seatRef).FirstOrDefault(-1);
            var near = EntryGround(g, a, pass).Where(k => reached.Any(r => r.Reach.Contains(k))
                && (stop >= 0 || OnThisSide(g, k, a, pass))).ToList();
            var by = reached.Where(r => near.Any(r.Reach.Contains)).Select(r => r.Start).ToList();
            if (by.Count == 0) continue;
            if (stop < 0)
            {
                got = 2;
                stop = strict ? g.StoppersOn(a.Stand, a.End, pass, seatRef).FirstOrDefault(-1) : -1;
                if (stop < 0) got = 3;
            }
            if (got < 3) blocked.Add((a, stop, got)); else works ??= a;
            if (got > best) { best = got; from.Clear(); usedAt.Clear(); }
            if (got == best) { from.AddRange(by); usedAt.Add(new(a.Stand, near, by, a.Marker, a.Side)); }
        }
        var reachedFrom = from.Distinct().OrderBy(s => s.Kind).ThenBy(s => s.Subject, StringComparer.Ordinal).ToList();
        if (best == 3)
        {
            // a lost front approach with another entry still working is a note on the use (plan 2.5 step 6, 11.7)
            var notes = blocked.Where(b => b.A.Side == "front" && b.Stopper >= 0 && works!.Side != "front")
                               .Select(b => (strict && BoundsAlone(g, b.A, b.Stopper, seatRef) is not null
                                   ? AccessSentences.SeatFrontUnreadSideOpen(view.Name(g.Scene.Refs[b.Stopper].Key), targetName, works!.Side)
                                   : AccessSentences.SeatFrontBlockedSideOpen(view.Name(g.Scene.Refs[b.Stopper].Key), targetName, works!.Side)).Text).Take(1).ToList();
            return new(null, last, null, reachedFrom) { Notes = notes };
        }
        // No measured maximum for leaving this navmesh. A failure to connect on the ground
        // cannot prove a lost walk and cannot establish which start reached the entry either.
        if (!strict && best == 0 && _cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band.GenerousOpen)
            return new(null, AccessStep.Start, null, []);
        var failed = best switch { 0 => GroundAtUse() ? AccessStep.OnTheWay : AccessStep.WalkingGroundAtUsePoint, 1 => AccessStep.BodyRoomAtEntry, _ => AccessStep.SweepIntoSeat };
        var first = blocked.Where(b => b.Got == best && b.Stopper >= 0).Select(b => ((SeatApproach, int)?)(b.A, b.Stopper)).FirstOrDefault();

        // whether some entry has walking ground of its own with room for the body: then the way there is what is cut
        bool GroundAtUse() => stands.Any(a => !g.StoppersAt(a.Stand, pass, seatRef).Any()
            && EntryGround(g, a, pass).Any(k => !strict || OnThisSide(g, k, a, pass)));

        // a side the entry flags name could not be placed: where anyone may get near the seat at all, it may be the one that still
        // works. Where nobody gets near it, on whichever side, the unplaced one changes nothing
        if (senseOpen && !KnownSide() && NearSeat()) return strict ? SidesOrWay(failed, failed, reachedFrom) : new(null, last, null, reachedFrom);
        if (strict && best == 0 && EntryShortfall(g, stands, targetName) is { } why)
            return new(AccessStep.WalkingGroundAtUsePoint, AccessStep.WalkingGroundAtUsePoint, why, reachedFrom);
        bool ByEntry(SeatApproach a) => reach[AccessPass.Generous].Any(r => EntryGround(g, a, AccessPass.Generous).Any(r.Reach.Contains));
        bool KnownSide() => stands.Any(a => ByEntry(a) && !g.StoppersAt(a.Stand, AccessPass.Generous, seatRef).Any());
        bool NearSeat()
        {
            var at = V(g.Scene.Refs[seatRef].Position);
            if (_cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band.Generous is not { } band) return true;
            float far = stands.Max(a => Vector2.Distance(new(a.Edge.X, a.Edge.Y), new(at.X, at.Y))) * 2 + band;
            return reach[AccessPass.Generous].Any(r => g.Reaches(r.Reach, at, far, float.MaxValue));
        }

        // a solid over the place a sitter comes in from can cut off the ground beside it too: the seat's other sides decide then as well
        // (where the generous body does get to an entry and some side has room to stand, the strict body's own reason is on the way)
        bool gets = stands.Any(ByEntry);
        if (best == 0 && (!gets || Sides(g, seat) is { } all && all.All(sd => g.StoppersAt(sd.Stand, pass, seatRef, unread: false).Any())))
            first = stands.Select(a => ((SeatApproach, int)?)(a, g.StoppersAt(a.Stand, pass, seatRef).FirstOrDefault(-1))).FirstOrDefault(x => x!.Value.Item2 >= 0);
        // the bounds of an object whose model could not be read say where it may be, and nothing of a solid there or of the room it leaves
        if (strict && first is { } at0 && BoundsAlone(g, at0.Item1, at0.Item2, seatRef) is { } shape)
            return new(failed, failed, NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", view.Name(g.Scene.Refs[shape.Ref].Key)), ("mod", g.Scene.Refs[shape.Ref].Plugin), ("file", shape.What), ("why", shape.Why),
                       ("side", at0.Item1.Side), ("target", targetName)), reachedFrom);
        // The walk already reached this exact stand. The seat's other physical sides can affect
        // whether a loss is established. They do not explain this failed sweep to a known marker.
        if (strict && !senseOpen && best == 2 && stands.Count == 1 && first is { } sweep
            && g.HeadRoomIntoSeat(sweep.Item1.Stand, sweep.Item1.End, seatRef) is { } low)
            return new(failed, failed, HeadRoomWhy(g, view, low, AccessNpcGround.HeadRoomChoice.LastStretch, actor, targetName), reachedFrom);
        if (first is { } fb)
        {
            // no allowed entry passes: the seat's physical sides decide whether the use can be lost at all
            var sides = Sides(g, seat);
            if (sides is null)
                return strict ? new(failed, failed, SideSense(), reachedFrom)
                              : new(null, last, null, reachedFrom);
            var open = new Dictionary<string, SeatSideOpening>(StringComparer.Ordinal);
            foreach (var sd in sides) open[sd.Side] = SideOpening(g, seatRef, sd, reach);
            var verdict = AccessSeatSides.Of(open);
            if (verdict != AccessSeatSides.Verdict.Lost)
            {
                if (!strict) return new(null, last, null, reachedFrom);
                if (best == 0) failed = AccessStep.BodyRoomAtEntry;
                var obj = g.Scene.Refs[fb.Item2];
                if (verdict == AccessSeatSides.Verdict.NotEnclosed)
                    return new(failed, failed, NotAssessedReason.Of(NotAssessedCode.SeatOpenSideUnmeasured, ("object", view.Name(obj.Key)), ("mod", obj.Plugin),
                               ("side", OpenSideOrder.First(w => open[w] == SeatSideOpening.Open)), ("target", targetName)), reachedFrom);
                // where something stands straight out from a narrowed side, the widest such slot is what is not measured
                if (sides.Where(sd => open[sd.Side] == SeatSideOpening.Narrowed).Select(sd => (sd.Side, Slot: SlotAt(g, seatRef, sd))).Where(x => x.Slot is not null)
                         .OrderByDescending(x => x.Slot!.Value.Width).FirstOrDefault() is { Slot: { } slot } at && best == 0)
                    return new(failed, failed, NotAssessedReason.Of(NotAssessedCode.LastStretchUnmeasured, ("object", view.Name(g.Scene.Refs[slot.Object].Key)), ("mod", g.Scene.Refs[slot.Object].Plugin),
                               ("width", Num(slot.Width)), ("side", at.Side), ("target", targetName)), reachedFrom);
                var narrow = sides.First(sd => open[sd.Side] == SeatSideOpening.Narrowed);
                return new(failed, failed, NotAssessedReason.Of(NotAssessedCode.LastStretchUnmeasured, ("object", view.Name(obj.Key)), ("mod", obj.Plugin),
                           ("width", Num(2 * ClearRadius(g, seatRef, narrow))), ("side", narrow.Side), ("target", targetName)), reachedFrom);
            }
        }
        if (!strict) return new(failed, failed, null, reachedFrom);
        NotAssessedReason? reason = failed switch
        {
            AccessStep.SweepIntoSeat when first is { } s => NotAssessedReason.Of(NotAssessedCode.LastStretchUnmeasured,
                ("object", view.Name(g.Scene.Refs[s.Item2].Key)), ("mod", g.Scene.Refs[s.Item2].Plugin),
                ("width", Width(g, s.Item2, s.Item1.Marker)), ("side", s.Item1.Side), ("target", targetName)),
            _ => Evidence(() => WalkWhy(g, view, stands, seatRef, targetName, reachWith, actor)),
        };
        return new(reason?.Code == NotAssessedCode.NpcWayClosedUnmeasured ? AccessStep.OnTheWay : failed, failed, reason, reachedFrom);
    }

    /// <summary>Whether walking ground within the entry band is on the seat's side of anything between them (Codex 18:22 (c)): the
    /// strict pass needs a clear way for the body from it to where the body stands at the entry, since a band wider than the
    /// body reaches past a wall beside the seat. The generous pass takes any ground in the band: how an NPC crosses the stretch
    /// off its walking ground is not measured, so it never claims a loss on it.</summary>
    static bool OnThisSide(AccessNpcGround g, int sample, SeatApproach a, AccessPass pass) =>
        // Only the sweep into the seat may ignore its own collision.
        pass == AccessPass.Generous || g.Clear(g.Samples[sample].P, a.Stand, pass);

    /// <summary>How open one physical side of a seat is (plan 11.7): Open when a strict body reaches it, stands there and
    /// sweeps into the seat; Closed when nothing reaches the seat's edge on that side, even in the generous pass; Narrowed
    /// otherwise.</summary>
    SeatSideOpening SideOpening(AccessNpcGround g, int seatRef, SeatApproach sd, Dictionary<AccessPass, List<(AccessStart Start, IReadOnlySet<int> Reach)>> reach)
    {
        var nearS = EntryGround(g, sd, AccessPass.Strict);
        if (nearS.Any(k => reach[AccessPass.Strict].Any(r => r.Reach.Contains(k)) && OnThisSide(g, k, sd, AccessPass.Strict))
            && !g.StoppersAt(sd.Stand, AccessPass.Strict, seatRef).Any()
            && !g.StoppersOn(sd.Stand, new Vector3(sd.Marker.X, sd.Marker.Y, sd.Stand.Z), AccessPass.Strict, seatRef).Any())
            return SeatSideOpening.Open;
        var nearG = EntryGround(g, sd, AccessPass.Generous);
        if (nearG.Any(k => reach[AccessPass.Generous].Any(r => r.Reach.Contains(k)))) return SeatSideOpening.Narrowed;
        // an opening too narrow for any body is still an opening: the lab closed every side, or left one open, and nothing between
        var out_ = Phase(ref _pointSeconds, () => g.Slim.Reach(nearG.ToList(), AccessPass.Generous));
        return reach[AccessPass.Generous].Any(r => out_.Overlaps(r.Reach)) ? SeatSideOpening.Narrowed : SeatSideOpening.Closed;
    }

    /// <summary>The slot between a seat's side and what stands straight out from it, in whole units, with the object that closes it;
    /// null where nothing stands there within the strict body's width.</summary>
    static (float Width, int Object)? SlotAt(AccessNpcGround g, int seatRef, SeatApproach sd)
    {
        var d = new Vector2(sd.Stand.X - sd.Edge.X, sd.Stand.Y - sd.Edge.Y);
        if (d.LengthSquared() < 1e-6f) return null;
        d = Vector2.Normalize(d);
        Vector3 Out(float w) => new(sd.Edge.X + d.X * w, sd.Edge.Y + d.Y * w, sd.Edge.Z);
        for (float w = 0; w < 2 * g.Body(AccessPass.Strict).Radius; w++)
            if (g.RunsOnLine(Out(-2), Out(w), AccessPass.Strict, seatRef).Where(x => x.Stops).SelectMany(x => x.Named).FirstOrDefault(-1) is var o && o >= 0) return (w + 1, o);
        return null;
    }

    /// <summary>The widest body radius, in whole units, that stands clear at a side's edge (half the opening there).</summary>
    static float ClearRadius(AccessNpcGround g, int seatRef, SeatApproach sd)
    {
        float r = 0;
        while (r < g.Body(AccessPass.Strict).Radius && !g.StoppersAt(sd.Edge, AccessPass.Strict, seatRef, unread: false, radius: r + 1).Any()) r += 1;
        return r;
    }

    /// <summary>Why the strict pass did not reach an entry the generous pass may reach: an unread shape whose bounds stop it,
    /// a wall on walking ground while the calibration leaves walls open, or the entry band left open; anything else is named by
    /// a later turn.</summary>
    NotAssessedReason WalkWhy(AccessNpcGround g, IAccessArmView view, List<SeatApproach> stands, int seatRef, string targetName,
                              Func<AccessPass, AccessPass?, bool?, bool, IReadOnlySet<int>> reachWith, string actor, NpcPoint? point = null)
    {
        IReadOnlyList<int> End(SeatApproach a, AccessPass pass) => EntryGround(g, a, pass);
        HashSet<int> Goal(AccessPass pass) => point is not null ? point.Of(pass).ToHashSet() : stands.SelectMany(a => End(a, pass)).ToHashSet();
        bool AtUse(IReadOnlySet<int> r, AccessPass pass) => Goal(pass).Overlaps(r);
        HashSet<int> Scored() => Goal(AccessPass.Strict);
        string place = view.Place(g.Scene.Cell.ToString());
        var strictNow = reachWith(AccessPass.Strict, null, false, true);
        // an object whose model could not be read is named only where the walk gets there with such objects left out, by the one that way meets
        if (g.UnreadOnTheWays(strictNow, stands.Select(a => ((IReadOnlySet<int>)(point is not null ? Scored() : GroundAt(g, a).ToHashSet()), a.Stand)).ToList(), seatRef) is { Count: > 0 } veiled)
        {
            if (veiled.Count > 1)
                return NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("target", targetName), ("objects", string.Join("; ", veiled.Take(5).Select(Solid))
                    + (veiled.Count > 5 ? $"; and {veiled.Count - 5} more" : "")));
            var u = g.Scene.Unread.First(x => x.Ref == veiled[0] && x.KnownBounds is not null);
            return NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", view.Name(g.Scene.Refs[u.Ref].Key)), ("file", u.What), ("why", u.Why), ("target", targetName));
        }
        // a stored link removed where the triangles still share the edge: the strict body gets there with the generous links
        if (!AtUse(strictNow, AccessPass.Strict) && AtUse(reachWith(AccessPass.Strict, AccessPass.Generous, false, true), AccessPass.Strict)
            && g.UnlinkedStep(strictNow, AccessPass.Strict) is { } cut)
            return NotAssessedReason.Of(NotAssessedCode.RemovedLinkOnly, [("mod", g.PluginOf(g.Samples[cut.From].Tri)), ("place", place), ("target", targetName), .. Held(AccessBehaviours.NpcWalkingGroundUnlinkedEdges)]);
        // thin triangles that together have room for a body are said to: what stops the walk there is this check's spots, not the navmesh
        (string, string) Across(float wide) => (wide >= 2 * g.Body(AccessPass.Strict).Radius ? "across" : "width", Wide(wide));
        // a strip of walking ground too narrow for the raster: only the generous pass's strip crossing gets there
        var before = reachWith(AccessPass.Generous, null, false, false);
        var after = reachWith(AccessPass.Generous, null, true, false);
        if (!AtUse(before, AccessPass.Generous) && AtUse(after, AccessPass.Generous)
            && g.LimitTo(before, Goal(AccessPass.Generous), AccessPass.Generous, strips: true) is { } narrow)
            return NotAssessedReason.Of(NotAssessedCode.NpcNarrowWalkingGroundUnmeasured, [("target", targetName), .. narrow.Width is { } wide ? new[] { Across(wide) } : [], ("place", place)]);
        // a gap in the walking ground over an intact floor: only the generous pass's gap crossing gets there
        var crossing = reachWith(AccessPass.Generous, null, null, true);
        var walking = reachWith(AccessPass.Generous, null, null, false);
        if (!AtUse(walking, AccessPass.Generous) && AtUse(crossing, AccessPass.Generous)
            && g.BreaksTo(walking, Goal(AccessPass.Generous), AccessPass.Generous) is { } gap)
            return gap.Count > 1 ? Breaks(gap)
                // the lab's row is of a break over a flat floor
                : NotAssessedReason.PitPart(gap[0], Solid) is { } part ? NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", targetName), ("width", Wide(gap[0].Width)), ("place", place), part)
                : NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, [("target", targetName), ("width", Wide(gap[0].Width)), ("place", place), ("floor", NotAssessedReason.FloorAllAlong), .. Held(AccessBehaviours.NpcWalkingGroundGap)]);
        // an object with the plugin whose record of it is in force; whether that plugin moved it is not read
        string Solid(int w) => $"{view.Name(g.Scene.Refs[w].Key)} from {g.Scene.Refs[w].Plugin}";
        // several breaks on one line, each with its own length and floor; the lab's row is of one break, so its words are not said of these
        NotAssessedReason Breaks(IReadOnlyList<AccessNpcGround.PitFloor> all) => NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", targetName), ("place", place),
            ("count", Num(all.Count)), ("width", Wide(all.Sum(b => b.Width))), ("breaks", NotAssessedReason.BreaksSaid(all, r =>
            { var u = g.Scene.Unread.First(x => x.Ref == r); return $"{Solid(r)} ({u.What}) could not be read ({u.Why})"; }, Solid)),
            ("open", all.Any(b => b.Unread is not null) ? NotAssessedReason.OpenShape : all.Any(b => b.Missing > 0) ? NotAssessedReason.OpenPit : all.Any(b => b.Tall > 0) ? NotAssessedReason.OpenTall : all.Any(b => b.Raised > 0) ? NotAssessedReason.OpenRaised : NotAssessedReason.OpenBreaks));
        // no crossing over a whole floor gets there and no navmesh leads there: the break whose floor is missing is what ends the way
        // asked only where the answer turns on it: the walk behind it reads every step of the room
        bool? joined = null;
        bool Joins() => joined ??= !g.CutsOff(-1, strictNow, Scored());
        if (!AtUse(crossing, AccessPass.Generous) && !Joins() && g.PitTo(walking, Goal(AccessPass.Generous), AccessPass.Generous) is { } pits)
        {
            // an object of no stated size may be anywhere in the room, in the break too: then nothing is said of a floor
            if (pits.All(b => b.Unread is null) && g.Scene.Unread.FirstOrDefault(x => x.KnownBounds is null) is { } any)
                return NotAssessedReason.Of(NotAssessedCode.ShapeUnboundedInCell, ("object", view.Name(g.Scene.Refs[any.Ref].Key)), ("mod", g.Scene.Refs[any.Ref].Plugin), ("file", any.What), ("why", any.Why),
                    ("size", any.NoSize ?? "its size is not known"), ("place", place), ("target", targetName));
            if (pits.Count > 1) return Breaks(pits);
            var pit = pits[0];
            (string, string)[] at = [("target", targetName), ("width", Wide(pit.Width)), ("place", place)];
            return pit.Unread is { } veil && g.Scene.Unread.First(x => x.Ref == veil) is var shape
                ? NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, [.. at, ("object", view.Name(g.Scene.Refs[veil].Key)), ("mod", g.Scene.Refs[veil].Plugin), ("file", shape.What), ("why", shape.Why)])
                : NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, [.. at, NotAssessedReason.PitPart(pit, Solid) ?? ("floor", NotAssessedReason.FloorAllAlong)]);
        }
        // a solid across the route that stops the strict body only because the calibration holds the step or the floating-wall
        // end open (turn 6 ruling 4): of the solids that stop it where it first ends on a way toward this use and that such an end explains, the lowest step,
        // else the lowest floating object, named with its height above the walking ground beside it
        var stepV = _cal.ForVerdict(AccessBehaviours.NpcStepUp);
        var floatV = _cal.ForVerdict(AccessBehaviours.NpcFloatWall);
        IReadOnlyList<IReadOnlyList<int>>? towards = null;
        IReadOnlyList<IReadOnlyList<int>> Towards() => towards ??= g.StoppersTowards(strictNow, Scored(), seatRef);
        if ((stepV.Band.Strict is null || floatV.Band.Strict is null) && strictNow.Count > 0 && Joins())
        {
            var heights = Towards().Take(1).SelectMany(x => x).Select(w =>
            {
                var (under, top, mid) = g.Extent(w);
                float feet = g.Samples[strictNow.Order().MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), mid))].P.Z;
                return (W: w, Over: under - feet, High: top - feet);
            }).ToList();
            NotAssessedReason Named(NotAssessedCode code, int w, float height, string row) => NotAssessedReason.Of(code,
                [("object", view.Name(g.Scene.Refs[w].Key)), ("mod", g.Scene.Refs[w].Plugin), ("height", Num(height)), ("target", targetName), .. Held(row)]);
            if (stepV.Band.Strict is null && heights.Where(h => h.High > 0 && !(h.Over > (floatV.Band.Strict ?? 0))).OrderBy(h => h.High).ThenBy(h => h.W).FirstOrDefault() is { W: var sw, High: var sh } && sh > 0)
                return Named(NotAssessedCode.NpcStepUnmeasured, sw, sh, AccessBehaviours.NpcStepUp);
            if (floatV.Band.Strict is null && heights.Where(h => h.Over > 0 && !(h.High > (stepV.Band.Strict ?? 0))).OrderBy(h => h.Over).ThenBy(h => h.W).FirstOrDefault() is { W: var fw, Over: var fo } && fo > 0)
                return Named(NotAssessedCode.NpcFloatWallUnmeasured, fw, fo, AccessBehaviours.NpcFloatWall);
        }
        // an object as low as the measured step, but too deep to step across: no trial says whether an NPC climbs onto such a top
        if (stepV.Band.Strict is not null && strictNow.Count > 0)
            foreach (var w in g.FrontierSolids(strictNow, AccessPass.Strict, seatRef).Where(w => g.WallFor(w) == AccessWalkAnswer.Blocked))
            {
                var (_, top, mid) = g.Extent(w);
                float high = top - g.Samples[strictNow.Order().MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), mid))].P.Z;
                if (high > 0 && g.Body(AccessPass.Strict).StepsUp(high))
                    return NotAssessedReason.Of(NotAssessedCode.NpcDeepTopUnmeasured, ("object", view.Name(g.Scene.Refs[w].Key)), ("mod", g.Scene.Refs[w].Plugin), ("height", Num(high)), ("target", targetName));
            }
        // plan 13.39 (2): the strict reach ends where only a solid the generous body walks under stops it
        if (strictNow.Count > 0 && g.HeadRoomAtEdge(strictNow, Scored(), OverTheUse, seatRef) is { } edge)
            // head room from where no way on is shown says less than an object that stands across the whole of the only way: that one is said first, where there is one
            return edge.By == AccessNpcGround.HeadRoomChoice.NoRouteShown && ClosedWay(g, view, strictNow, Scored(), seatRef, targetName, actor, standing: true) is { } shut
                ? shut : HeadRoomWhy(g, view, (edge.Owner, edge.Height), edge.By, actor, targetName);
        // what hangs too low over the body where it stands to enter the use, or on from any ground at the use the walk gets to
        IEnumerable<(int Owner, float Height)> OverTheUse() => stands.SelectMany(a => g.HeadRoomOn(a.Edge, a.Stand, seatRef).Concat(g.HeadRoomOn(a.Stand, new Vector3(a.Marker.X, a.Marker.Y, a.Stand.Z), seatRef))
            .Concat((point is not null ? Scored() : GroundAt(g, a)).Where(strictNow.Contains).SelectMany(k => g.HeadRoomOn(g.Samples[k].P, a.Stand, seatRef))));
        // each solid on its own: one the calibration settles stops the generous body too, any other is what is not settled
        {
            bool Unsettled(int w) => g.WallFor(w) != AccessWalkAnswer.Blocked;
            var goal = Scored();
            // where the navmesh does not join up no solid closes the way; where the walk gets to the ground at the entry, only what stands between the two is in it
            var there = goal.Where(strictNow.Contains).ToList();
            bool mayClose = AccessNpcGround.MayCutOff(strictNow, goal);
            IReadOnlySet<int>? on = null;
            bool Closes(int w) => strictNow.Count > 0 && mayClose && Joins() && (on ??= g.OnOneWay(strictNow, goal)).Contains(w) && g.DepthAcrossWay(w) is not null && g.CutsOff(w, strictNow, goal);
            bool Between(int w) => there.Count == 0 || there.Any(k => stands.Any(a => g.StoppersOn(g.Samples[k].P, a.Stand, AccessPass.Strict, seatRef, unread: false).Contains(w)));
            NotAssessedReason Wall(int w, bool onAWay = false) => Closes(w)
                ? NotAssessedReason.Of(NotAssessedCode.NpcWayClosedUnmeasured, [("object", view.Name(g.Scene.Refs[w].Key)), ("mod", g.Scene.Refs[w].Plugin),
                    ("depth", Num(g.DepthAcrossWay(w)!.Value)), ("target", targetName), ("actor", _walkers ?? actor), .. AccessDoorWords.Of(g.Scene, w)])
                : NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured, [("object", view.Name(g.Scene.Refs[w].Key)),
                    ("mod", g.Scene.Refs[w].Plugin), ("target", targetName), .. AccessDoorWords.Of(g.Scene, w), .. g.WalkingGroundSpan(w) switch
                    { null => new[] { ("why", g.FootprintOf(w) is null ? NotAssessedReason.WhyNoOutline : NotAssessedReason.WhyTooSmall) }, 0 => [], { } wide => [("width", Num(wide))] },
                    onAWay ? ("met", g.RoomsOwn(w) ? NotAssessedReason.OneWayTriedOwn : NotAssessedReason.OneWayTried) : (NotAssessedReason.AtUsePart, NotAssessedReason.AtUse)]);
            // a solid where the body stands to enter the seat
            foreach (var a in stands)
                if (g.StoppersAt(a.Stand, AccessPass.Strict, seatRef, unread: false).Concat(g.StoppersAt(a.Edge, AccessPass.Strict, seatRef, unread: false))
                     .Where(Unsettled).FirstOrDefault(-1) is var w && w >= 0)
                    return Wall(w);
            // a solid across the route: one that closes the whole way by itself, else one that stops the walk where it first ends on a way toward this use. A solid that only stands
            // beside that way, as a room's own outer wall does, or before other ground the walk does not come to is not said to be the cause, and where no
            // navmesh leads on no solid is
            var frontier = !Joins() ? [] : g.FrontierSolids(strictNow, AccessPass.Strict, seatRef).Where(w => Unsettled(w) && Between(w)).ToList();
            if (frontier.Where(Closes).Concat(there.Count > 0 ? frontier : Joins() ? Towards().SelectMany(x => x).Where(Unsettled) : []).FirstOrDefault(-1) is var across && across >= 0) return Wall(across, onAWay: there.Count == 0);
        }
        if (strictNow.Count > 0 && !Joins()) return NotAssessedReason.Of(NotAssessedCode.NpcNavmeshMissing, ("target", targetName), ("place", place), ("why", NotAssessedReason.WhyNoStraightWay));
        // the wider body gets there once the way over small triangles is followed on the navmesh itself: this check's looked-at spots stop it there, and not its width
        if (!AtUse(strictNow, AccessPass.Strict) && AtUse(reachWith(AccessPass.Strict, null, true, true), AccessPass.Strict))
            return NotAssessedReason.Of(NotAssessedCode.NpcNarrowWalkingGroundUnmeasured, [("target", targetName),
                .. g.LimitTo(strictNow, Goal(AccessPass.Strict), AccessPass.Strict, strips: true) is { Width: { } across } ? new[] { Across(across) } : [], ("place", place)]);
        // the solids that stop the wider body on a way the narrower one takes, or that nothing of that kind was found there
        var beside = strictNow.Count == 0 || !Joins() ? [] : Towards().SelectMany(x => x).Distinct().Take(3).Select(Solid).ToList();
        return NotAssessedReason.Of(NotAssessedCode.NpcWalkEndsBetweenBodies, ("target", targetName), ("place", place),
            ("beside", beside.Count == 0 ? "no object of the kinds this check measures was found to stop it there" : $"it is stopped at {string.Join(", ", beside)}"));
    }

    /// <summary>The one solid the calibration does not settle that closes the whole way from a strict reach to every place of
    /// <paramref name="goal"/>, with how deep it is along the way; null where no single one does. <paramref name="standing"/>: only by what of it stands in the way, not by what hangs over it.</summary>
    NotAssessedReason? ClosedWay(AccessNpcGround g, IAccessArmView view, IReadOnlySet<int> strictNow, HashSet<int> goal, int seatRef, string targetName, string actor, bool standing = false)
    {
        foreach (var x in AcrossTheWay(g, strictNow, goal, seatRef))
            if (!standing || g.CutsOff(x.W, strictNow, goal, standing)) return Closed(g, view, x, targetName, actor);
        return null;
    }

    NotAssessedReason Closed(AccessNpcGround g, IAccessArmView view, (int W, float Depth) x, string targetName, string actor) =>
        NotAssessedReason.Of(NotAssessedCode.NpcWayClosedUnmeasured, [("object", view.Name(g.Scene.Refs[x.W].Key)), ("mod", g.Scene.Refs[x.W].Plugin), ("depth", Num(x.Depth)), ("target", targetName), ("actor", _walkers ?? actor), .. AccessDoorWords.Of(g.Scene, x.W)]);

    /// <summary>The solids <see cref="ClosedWay"/> asks about that cross the whole way, whether they stand in it or hang over it, each with its depth, worked out one at a time as they are asked for.</summary>
    static IEnumerable<(int W, float Depth)> AcrossTheWay(AccessNpcGround g, IReadOnlySet<int> strictNow, HashSet<int> goal, int seatRef)
    {
        if (strictNow.Count == 0 || !AccessNpcGround.MayCutOff(strictNow, goal) || g.CutsOff(-1, strictNow, goal)) yield break;
        var on = g.OnOneWay(strictNow, goal);
        foreach (var w in g.FrontierSolids(strictNow, AccessPass.Strict, seatRef))
            if (on.Contains(w) && g.WallFor(w) != AccessWalkAnswer.Blocked && g.DepthAcrossWay(w) is { } depth && g.CutsOff(w, strictNow, goal)) yield return (w, depth);
    }

    /// <summary>The seat's four sides at each of its entries, whichever of them the game uses; null where an entry is turned by other than a
    /// quarter turn, whose sides are not known.</summary>
    List<SeatApproach>? EverySide(AccessNpcGround g, AccessSeatFacts seat)
    {
        float turned = g.Scene.Refs[seat.Ref].Rotation.Z;
        if (seat.Entries.Count == 0 || seat.Entries.Any(e => MathF.Abs(MathF.Sin(2 * (e.Heading - turned))) > 1e-3f)) return null;
        return seat.Entries.SelectMany(e => Enumerable.Range(0, 4).Select(k => Approach(g, seat.Ref, e.Point, FurnitureEntrySides.Front(turned + k * MathF.PI / 2), "", e.Point, true))).ToList();
    }

    /// <summary>A solid over the way the generous body walks under and the strict body does not (plan 13.39 (2)): the head room
    /// is open, or, where the head-room row is given and the NPC's height could not be read, its height.</summary>
    NotAssessedReason HeadRoomWhy(AccessNpcGround g, IAccessArmView view, (int Owner, float Height) at, AccessNpcGround.HeadRoomChoice by, string actor, string target, (string, string)[]? unshown = null, (string, string)[]? use = null)
    {
        var o = g.Scene.Refs[at.Owner];
        // plan 13.55 (1): the reason names the NPC the row does not speak for, and carries the calibration's sentences
        var code = _head.Code ?? _head.OpenCode ?? NotAssessedCode.NpcHeadRoomUnmeasured;
        // judged by height: the ones this height leaves open
        var those = _head.OpenCode is null ? _head.OpenFor : _head.OpenAt(at.Height);
        string who = those.Count > 0 ? Names(those) : actor;
        // a faction that owns the target has no body: it is said as the owner, apart from the NPCs whose height was not read
        var npcs = _head.OpenFor.Where(o => !o.Faction && !o.OneOwner).ToList(); string? owner = _head.OpenFor.FirstOrDefault(o => o.Faction)?.Name, holder = _head.FactionGap is null ? null : _head.OpenFor.FirstOrDefault(o => o.OneOwner)?.Name;
        // how the object lies to the way to the target, by the rule that chose it
        (string, string)[] lies = by switch
        { AccessNpcGround.HeadRoomChoice.LeadsOn => [NotAssessedReason.OnOneApproach], AccessNpcGround.HeadRoomChoice.NoRouteShown => [NotAssessedReason.AtTheEdge], AccessNpcGround.HeadRoomChoice.AtStart => unshown!, _ => [] };
        (string, string)[] whose = code == NotAssessedCode.NpcNoneTiedToUse ? [] : code == NotAssessedCode.NpcDefaultHeightMissing ? [("unread", _head.DefaultsMissing!)] : code == NotAssessedCode.NpcHeadRoomUnmeasured && _head.OpenCode is not null && _head.TallerThanMeasured is { } tall ? AccessHeightInference.Apart(tall.Scale, _head.TallestMeasured) is var (its, most) ? [("actor", tall.Name.Name), ("scale", its), ("tallest", most)] : []
            : code == NotAssessedCode.NpcListUnread ? [("actor", _head.Outside!.Name), ("why", _head.Outside.ListNotRead!.TrimEnd('.'))] : holder is not null ? npcs.Count == 0 ? [(NotAssessedReason.HolderPart, holder), Members()] : [("actor", Names(npcs)), (NotAssessedReason.HolderPart, holder), Members()]
            : owner is null && those.FirstOrDefault(o => o.Holder is not null)?.Holder is { } its1 ? those.Where(o => o.Holder is null).ToList() is { Count: > 0 } walk ? [("actor", Names(walk)), (NotAssessedReason.HolderPart, its1)] : [(NotAssessedReason.HolderPart, its1)]
            : owner is null ? [("actor", who)] : npcs.Count == 0 ? [("actor", owner), (NotAssessedReason.OwnerPart, owner), Members()] : [("actor", Names(npcs)), ("faction", owner), (NotAssessedReason.OwnerPart, owner), Members()];
        // what keeps the members from being known, after what the height is enough for
        (string, string) Members() => (NotAssessedReason.MembersNotListed.Item1, (_head.Tallest is { } t && (t.Verdict.Band.StrictInclusive ? at.Height >= t.Verdict.Band.Strict : at.Height > t.Verdict.Band.Strict) ? NotAssessedReason.EnoughForAdults : "")
            + (_head.FactionGap ?? NotAssessedReason.MembersNotListed.Item2));
        return NotAssessedReason.Of(code, [("object", view.Name(o.Key)), ("mod", o.Plugin), ("height", at.Height.ToString("R", CultureInfo.InvariantCulture)), ("target", target), (NotAssessedReason.ChosenPart, by.ToString()), .. whose, .. lies, .. use ?? [],
                                           .. NotAssessedReason.HeldOpen(_head.Band)]);
    }

    /// <summary>The placed NPCs that may be a start of the use being measured; null: every one of the room (a named use, or no list read).</summary>
    HashSet<FormKey>? _starters;

    IEnumerable<AccessSceneRef> Starters(AccessNpcGround g) => g.Scene.Actors.Select(a => g.Scene.Refs[a.Ref]).Where(r => _starters is null || _starters.Contains(r.Key));

    /// <summary>The NPCs the use being measured speaks for, in words; null where none is known.</summary>
    string? _walkers;

    // up to three by name; of more, two by name and the rest counted, the NPCs apart from the levelled lists. Two lists can hold one NPC, so their candidates are never added up
    static string Names(IReadOnlyList<AccessOpenFor> n)
    {
        if (n.Count <= 3) return n.Count switch { 1 => n[0].Name, 2 => $"{n[0].Name} or {n[1].Name}", _ => $"{n[0].Name}, {n[1].Name} or {n[2].Name}" };
        var lists = n.Skip(2).Where(x => x.All > 0).ToList(); int npcs = n.Count - 2 - lists.Count;
        string one = npcs == 0 ? "" : npcs == 1 ? " or another NPC" : $" or one of {npcs:N0} other NPCs";
        string listed = lists.Count == 0 ? "" : $" or one from {(lists.Count == 1 ? "another levelled list" : $"{lists.Count:N0} other levelled lists")} ({Each()})";
        return $"{n[0].Name}, {n[1].Name}{one}{listed}";
        string Each() => lists.Count switch
        {
            1 => $"{lists[0].Open:N0} of its {lists[0].All:N0} candidates",
            2 => $"{lists[0].Open:N0} of {lists[0].All:N0} candidates in one, {lists[1].Open:N0} of {lists[1].All:N0} in the other",
            _ => $"{AccessPossibleNpcs.And([.. lists.Select(x => $"{x.Open:N0} of {x.All:N0}")])} candidates, list by list",
        };
    }

    /// <summary>What the head-room row says for the use being measured (set at the start of each measurement).</summary>
    AccessHeadRoomScope _head = new(new AccessVerdictBand(new AccessBand(null, false, null, false), null, null), null, NotAssessedCode.NpcHeightUnread);

    /// <summary>The calibration's own sentences for the ends of <paramref name="row"/> it holds open (turn 6 ruling 1).</summary>
    (string Name, string Value)[] Held(string row) => NotAssessedReason.HeldOpen(_cal.ForVerdict(row));

    static string Width(AccessNpcGround g, int owner, Vector3 marker)
    {
        var tris = g.TrianglesOf(owner);
        var lo = tris.Aggregate(new Vector2(float.MaxValue), (a, t) => Vector2.Min(a, Vector2.Min(new(t.A.X, t.A.Y), Vector2.Min(new(t.B.X, t.B.Y), new(t.C.X, t.C.Y)))));
        var hi = tris.Aggregate(new Vector2(float.MinValue), (a, t) => Vector2.Max(a, Vector2.Max(new(t.A.X, t.A.Y), Vector2.Max(new(t.B.X, t.B.Y), new(t.C.X, t.C.Y)))));
        var m = new Vector2(marker.X, marker.Y);
        return Num(Vector2.Distance(m, Vector2.Clamp(m, lo, hi)));
    }

    /// <summary>A measured width: in whole units, and one that would round to none to the hundredth.</summary>
    internal static string Wide(float v) => v > 0 && MathF.Round(v) == 0 ? MathF.Max(v, 0.01f).ToString("0.##", CultureInfo.InvariantCulture) : Num(v);

    static string Num(float v) => MathF.Round(v).ToString(CultureInfo.InvariantCulture);
}
