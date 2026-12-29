using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHERE EVERY NPC USE ENDS, AND WHY. A run of the NPC check, and beside each answer what the check itself measured on the way to
// it: the one end state the use is in, what ended the walk in each setup it was compared with, and what stands at a start no body
// can stand at. It decides nothing: every walk, start and stopper is asked of the check's own methods on the check's own grounds.

/// <summary>The one end each use has. An answer "works" is told apart by what the setup without the evaluated mods gives.</summary>
public enum NpcUseState
{
    /// <summary>The use works with the evaluated mods and without them.</summary>
    WorksBeforeAndAfter,
    /// <summary>The use works with the evaluated mods; without them it did not, was not there or was not settled.</summary>
    WorksNow,
    Lost,
    OutOfReachBefore,
    OutOfReachWithItsMastersAlone,
    OutOfReachWithoutOtherMod,
    /// <summary>Not assessed, by the reason's code.</summary>
    NotAssessed,
    /// <summary>The records send only animals or monsters to it: nothing was measured.</summary>
    OnlyCreatures,
}

/// <summary>What ended the generous walk (the one a loss needs to fail) in one setup.</summary>
public enum NpcWalkEndKind
{
    /// <summary>The walk succeeded in this setup.</summary>
    Reached,
    /// <summary>The setup does not hold the use, or no walk to it was made there.</summary>
    NotThere,
    /// <summary>No NPC has walking ground to start from: in the room, or for a named NPC where it is placed.</summary>
    NoStart,
    /// <summary>A named NPC has walking ground where it is placed, in another room, and its walk never came into this one; the legs
    /// say how far it got and which doors were not examined. It is not a walk measured as blocked at the use.</summary>
    NeverCameIn,
    /// <summary>The seat states no side it may be entered from.</summary>
    NoEntry,
    /// <summary>The sides it may be entered from cannot be placed, because which way they are counted is not measured.</summary>
    EntrySideUnknown,
    /// <summary>No walking ground lies near enough to the use on its storey.</summary>
    NoWalkingGroundAtUse,
    /// <summary>The way ends on the walking ground itself: with every solid taken away the use is still not reached.</summary>
    NoLinkedWay,
    /// <summary>A solid: with every solid taken away the use is reached.</summary>
    Solid,
    /// <summary>As <see cref="Solid"/>, where the way is open but for solids hanging over it higher than an NPC steps up.</summary>
    HeadRoom,
    /// <summary>The walking ground at the use is reached and the body has no room there or on the last stretch.</summary>
    AtTheUse,
}

/// <summary>What ended the walk to a use in one setup, with what was measured there: the gap in the walking ground (or from it to
/// the use), and the solids met at the edge of the ground it reached, the one met most often first.</summary>
public sealed record NpcWalkEnd(string Setup, NpcWalkEndKind Kind)
{
    public int Starts { get; init; }
    public int StartsWithGround { get; init; }
    public float? Gap { get; init; }
    public IReadOnlyList<NpcWalkSolid> Solids { get; init; } = [];
    /// <summary>For a named NPC, the room it is placed in; null for the NPCs of the use's room.</summary>
    public string? StartsIn { get; init; }
    /// <summary>For a named NPC whose walk never came into the use's room: every load door of the rooms it got into.</summary>
    public IReadOnlyList<NpcWalkLeg> Legs { get; init; } = [];
}

/// <summary>What became of a named NPC's walk at one load door of a room it got into. <see cref="To"/>: the room behind it; null
/// outdoors.</summary>
public sealed record NpcWalkLeg(string From, FormKey Door, string? To, NpcWalkLegEnd End)
{
    /// <summary>Whether the way on through the door was left open: the check did not look at it, so it says nothing of it.</summary>
    public bool Unexamined => End is NpcWalkLegEnd.LeadsOutdoors or NpcWalkLegEnd.RoomNotRead or NpcWalkLegEnd.NoPlaceInside;
}

public enum NpcWalkLegEnd
{
    /// <summary>The walk went through the door into the room behind it.</summary>
    Walked,
    /// <summary>The walk does not get to the walking ground before the door.</summary>
    DoorNotReached,
    /// <summary>The door leads outdoors, where the check follows no NPC.</summary>
    LeadsOutdoors,
    /// <summary>The room behind the door was not read.</summary>
    RoomNotRead,
    /// <summary>The ground before the door is reached, and a solid stops the last step from it to the door.</summary>
    LastStepBlocked,
    /// <summary>The door is reached, and where it brings an NPC out the check finds no place for a body: where the game puts the NPC
    /// is not known.</summary>
    NoPlaceInside,
}

/// <summary>A solid a walk ended at, with the underside and top of what stands in the body's way over the walking ground there.
/// Where several stand side by side (a wall and what fills its doorway) each is named: the walk does not say which was put there.</summary>
public sealed record NpcWalkSolid(string Object, string Plugin, float Underside, float Top);

/// <summary>One object that stops a body from standing at a start, or on the line from it to every point of the walking ground
/// under it (<see cref="AtStart"/> false). <see cref="Overlap"/>: how far, in units, the object reaches into the body's radius (the
/// whole radius: the start point itself is inside or under it); null on a line.</summary>
public sealed record NpcStartObstacle(AccessStartKind StartKind, FormKey Start, Vector3 At, bool WalkingGroundUnder, FormKey Object, string Name, string Plugin,
                                      string? BaseType, string? Model, bool AtStart, float? Overlap, float BodyRadius, float Underside, float Top, Vector3 Size)
{
    /// <summary>Whether the start has a clear place for a body with the head room the calibration measured, whoever it was measured
    /// for: then nothing stands at the start, and only what hangs over it stops a body whose head room is not known. Null: no head
    /// room is measured at all.</summary>
    public bool? ClearWithMeasuredHeadRoom { get; init; }
}

/// <summary>The navmesh round a place an NPC starts at, measured whether or not the check found walking ground there.
/// <see cref="Found"/>: what the check found, which looks at this one point for a triangle within <see cref="Within"/> units above
/// or below it. <see cref="Straight"/>: the height over the start of the nearest triangle straight above or below it at any height
/// (negative: below; null: none at any height). <see cref="Beside"/>: the plan distance to the nearest edge of a triangle within that
/// height range, and <see cref="BesideAnyHeight"/> to the nearest edge at any height with that edge's height over the start.</summary>
public sealed record NpcStartPlace(AccessStartKind Kind, FormKey Start, Vector3 At, bool Found, float Within, float? Straight, float? Beside,
                                   (float Plan, float Height)? BesideAnyHeight, (Vector3 Min, Vector3 Max)? Navmesh)
{
    public static NpcStartPlace Of(AccessNpcGround ground, AccessStartKind kind, FormKey start, Vector3 at)
    {
        const float within = AccessNpcGround.Step * 4;
        var nodes = NavGraph.Build(ground.Scene.Navmeshes.Where(n => !n.Geometry.Deleted).ToDictionary(n => n.Geometry.FormKey, n => n.Geometry)).Nodes.Values;
        float? straight = null, beside = null; (float Plan, float Height)? any = null; (Vector3 Min, Vector3 Max)? box = null;
        foreach (var n in nodes)
        {
            foreach (var v in new[] { n.A, n.B, n.C }) box = box is { } b ? (Vector3.Min(b.Min, v), Vector3.Max(b.Max, v)) : (v, v);
            if (AccessNpcGround.InPlan(n.A, n.B, n.C, at.X, at.Y))
            {
                float dz = (RouteConnectivity.HeightAt(new Vec3(n.A.X, n.A.Y, n.A.Z), new Vec3(n.B.X, n.B.Y, n.B.Z), new Vec3(n.C.X, n.C.Y, n.C.Z), at.X, at.Y) ?? n.Centroid.Z) - at.Z;
                if (straight is not { } s || MathF.Abs(dz) < MathF.Abs(s)) straight = dz;
            }
            foreach (var (p, q) in new[] { (n.A, n.B), (n.B, n.C), (n.C, n.A) })
            {
                var d = new Vector2(q.X - p.X, q.Y - p.Y); var to = new Vector2(at.X - p.X, at.Y - p.Y);
                float t = d.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(to, d) / d.LengthSquared(), 0, 1) : 0;
                float plan = Vector2.Distance(to, d * t), height = p.Z + (q.Z - p.Z) * t - at.Z;
                if (any is not { } a || plan < a.Plan) any = (plan, height);
                if (MathF.Abs(height) <= within && (beside is not { } c || plan < c)) beside = plan;
            }
        }
        return new(kind, start, at, ground.GroundUnder(at), within, straight, beside, any, box);
    }
}

/// <summary>One use with its end state, what ended its walk in the setups the answer rests on, and the obstacles at its starts.</summary>
public sealed record NpcUseEnd(AccessUseResult Use, NpcUseState State, IReadOnlyList<NpcWalkEnd> Walks, IReadOnlyList<NpcStartObstacle> AtStarts)
{
    /// <summary>Why the walks and the starts are missing although the use was judged: the run was stopped while it worked them out.
    /// Null: nothing is missing.</summary>
    public string? Unexplained { get; init; }
    /// <summary>What failed, where naming a reason did: then it was no stop at the time limit that left the walks out.</summary>
    public string? Fault { get; init; }
    /// <summary>What failed where a reason could not be named, while the use was judged or while its end was explained (null: nothing did).</summary>
    public string? NotNamed => Fault ?? (Use.Outcome.Reason is { Code: NotAssessedCode.ReasonNotNamed } r ? r.Parts["why"] : null);
}

/// <summary>A run of the check with every use's end, and the seconds explaining the ends took after the check was done.</summary>
public sealed record NpcUseEndsResult(AccessCheckResult Result, IReadOnlyList<NpcUseEnd> Ends, IReadOnlyList<(string Room, NpcStartPlace Place)> Starts, double ExplainSeconds)
{
    /// <summary>Whether the budget stopped the run before every use was judged and explained.</summary>
    public bool AtBudget => Ends.Any(e => e is { Unexplained: not null, Fault: null } || e.Use.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached);
    /// <summary>Whether a use is left to judge or to explain, by the budget or because a reason could not be named: its rooms are then not finished.</summary>
    public bool Unfinished => AtBudget || Ends.Any(e => e.NotNamed is not null);
}

public static class NpcAccessUseEnds
{
    public static NpcUseEndsResult Run(AccessCheckInput input, NpcAccessOptions? options = null)
    {
        var o = options ?? new();
        var run = new NpcAccessRun(input) { SavedMoves = o.SavedMoves, Table = o.Table, Options = o, ExplainEnds = true };
        var result = run.Run();
        return new(result, run.Ends, run.Starts, run.ExplainSeconds);
    }

    public static NpcUseState StateOf(AccessOutcome o, bool worksBefore) => o.Kind switch
    {
        AccessOutcomeKind.Accessible => worksBefore ? NpcUseState.WorksBeforeAndAfter : NpcUseState.WorksNow,
        AccessOutcomeKind.Lost => NpcUseState.Lost,
        AccessOutcomeKind.AlreadyOutOfReachBefore => NpcUseState.OutOfReachBefore,
        AccessOutcomeKind.OutOfReachWithItsMastersAlone => NpcUseState.OutOfReachWithItsMastersAlone,
        AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod => NpcUseState.OutOfReachWithoutOtherMod,
        AccessOutcomeKind.NotAssessed => NpcUseState.NotAssessed,
        AccessOutcomeKind.OnlyCreatures => NpcUseState.OnlyCreatures,
        _ => throw new ArgumentOutOfRangeException(nameof(o), $"The NPC check gave a use the outcome {o.Kind}, which has no end state; this is a fault in SkyWright, please report it."),
    };
}

sealed partial class NpcAccessRun
{
    /// <summary>Whether the run also explains the end of every use it judges. A use is explained right after it is judged, while the
    /// check still holds its walks: the check lets go of them after each use, and of a room's ground after the room. What is kept is
    /// the short record of the end, never a walk or a ground.</summary>
    public bool ExplainEnds { get; init; }
    readonly List<NpcUseEnd> _ends = [];
    readonly List<(string Room, NpcStartPlace Place)> _startPlaces = [];
    readonly System.Diagnostics.Stopwatch _explaining = new();
    /// <summary>The end of every use judged, in the order of the result's uses.</summary>
    public IReadOnlyList<NpcUseEnd> Ends => _ends;
    /// <summary>Every start of the rooms the uses stand in, each once, in the combined setup: the doors NPCs come in through and the
    /// actors placed there.</summary>
    public IReadOnlyList<(string Room, NpcStartPlace Place)> Starts => _startPlaces;
    public double ExplainSeconds => _explaining.Elapsed.TotalSeconds;

    /// <summary>The end of the use just judged. A use the budget stops here keeps its answer and says that its walks
    /// are missing and why.</summary>
    void Explain(AccessUseResult u, AccessCandidateUse c)
    {
        _explaining.Start();
        var o = u.Outcome;
        string before = AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;
        bool worksBefore = false;
        string? unexplained = null, fault = null;
        IReadOnlyList<NpcWalkEnd> walks = []; IReadOnlyList<NpcStartObstacle> starts = [];
        try
        {
            if (o.Kind == AccessOutcomeKind.Accessible) worksBefore = Proved(before, c) is { Unbuilt: null, Absent: null, Strict.Failed: null };
            if (o.Kind is AccessOutcomeKind.Lost or AccessOutcomeKind.AlreadyOutOfReachBefore or AccessOutcomeKind.OutOfReachWithItsMastersAlone or AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod
                // a named NPC whose way into the room was not found: the use is not settled, and what was measured of the way, its start and
                // each door it came to in each setup, is kept beside that
                || o.Reason?.Code == NotAssessedCode.NpcRouteNotFound)
                walks = new[] { AccessArms.Combined, u.PreviousState?.Key ?? before }.Distinct().Select(arm => WalkEnd(arm, c)).ToList();
            // a use point is no start: nobody is placed there
            if (o.Reason?.Code == NotAssessedCode.NpcStartObstructed && !AccessUsePointWords.IsUsePoint(o.Reason))
                // a start is blocked in the combined setup or, where the earlier setup is what is open, in that one
                starts = u.Comparisons.Where(x => Equals(x.Open, o.Reason)).Select(x => x.From).Prepend(AccessArms.Combined).Distinct()
                          .Select(arm => StartObstacles(arm, c)).FirstOrDefault(x => x.Count > 0) ?? [];
        }
        // the judgement stands; what is missing is said, so that nobody reads an empty list as "nothing ended the walk"
        catch (NpcBudgetStop) { unexplained = "The run reached its time limit while it was working this out, so what ended the walk is not known here; run it again with the same output folder to go on with this room."; }
        catch (NpcNamingFault e)
        {
            fault = Cause(e.Message);
            unexplained = $"A reason could not be named while this was worked out ({fault}), so what ended the walk is not known here; run it again with the same output folder to go over this room once more.";
        }
        _ends.Add(new(u, NpcAccessUseEnds.StateOf(o, worksBefore), walks, starts) { Unexplained = unexplained, Fault = fault });
        _explaining.Stop();
    }

    /// <summary>The starts of a room whose uses are all judged, while its ground is still held.</summary>
    void ExplainStarts(IAccessArmView view, string cell)
    {
        _explaining.Start();
        if (Ground(AccessArms.Combined, cell) is { } g)
            _startPlaces.AddRange(view.Arrivals(cell).Select(a => (AccessStartKind.DoorArrival, a.Door, a.Point)).Concat(g.Scene.Actors.Select(a => g.Scene.Refs[a.Ref]).Select(r => (AccessStartKind.PlacedActor, r.Key, V(r.Position))))
                                      .Select(s => (cell, NpcStartPlace.Of(g, s.Item1, s.Item2, s.Item3))));
        _explaining.Stop();
    }

    /// <summary>The explanations' own copies of grounds go when the check lets go of a room, so that none keeps a ground alive.</summary>
    void LetGoOfEnds() { _open.Clear(); _headed.Clear(); _between.Clear(); _obstacles.Clear(); }

    readonly Dictionary<AccessNpcGround, AccessNpcGround> _open = new(ReferenceEqualityComparer.Instance);

    /// <summary>The same walking ground with every solid taken away.</summary>
    AccessNpcGround WithoutSolids(AccessNpcGround g)
    {
        if (_open.TryGetValue(g, out var o)) return o;
        var s = g.Scene;
        var bare = new AccessScene
        {
            Cell = s.Cell, View = s.View, Refs = s.Refs, Collision = new AccessCollisionIndex([]), Floors = s.Floors, Navmeshes = s.Navmeshes, NavmeshBorderMismatch = s.NavmeshBorderMismatch,
            Navcuts = s.Navcuts, Markers = s.Markers, LoadDoors = s.LoadDoors, Doors = s.Doors, Seats = s.Seats, Idles = s.Idles, Actors = s.Actors, Unread = [],
        };
        return _open[g] = new AccessNpcGround(bare, _cal, g.Walker) { Interrupt = g.Interrupt };
    }

    NpcWalkEnd WalkEnd(string arm, AccessCandidateUse c)
    {
        // the walk the check itself made there (none: the setup lacks the use, or a part of the walk was open)
        if (!_reachOf.TryGetValue((arm, c.Use.ToString()), out var walked)) return new(arm, NpcWalkEndKind.NotThere);
        if (Measure(arm, c) is { Generous: null or { Failed: null } }) return new(arm, NpcWalkEndKind.Reached);
        var view = Arm(arm).View!;
        var (g, reaches) = walked;
        var reach = reaches[AccessPass.Generous];
        var target = FormKey.Factory(c.Use.Target);
        int targetRef = g.Scene.Refs.First(r => r.Key == target).Index;
        string cell = view.CellOf(target)!;
        var places = view.Arrivals(cell).Where(a => !(c.TargetKind == AccessTargetKind.LoadDoor && a.Door == target)).Select(a => a.Point).Concat(g.Scene.Actors.Select(a => V(g.Scene.Refs[a.Ref].Position))).ToList();
        var end = new NpcWalkEnd(arm, NpcWalkEndKind.NoStart)
        { Starts = places.Count, StartsWithGround = places.Count(p => g.StartAt(p, AccessPass.Generous).Count > 0) };
        // a named NPC starts where it is placed and nowhere else
        if (!AccessActors.IsToken(c.Use.ActorOrClass)) end = NamedStart(arm, view, FormKey.Factory(c.Use.ActorOrClass), g.Walker, reach.Count > 0);
        // nobody has any ground in the room: the walk ended there, whatever the seat or the place itself leaves open
        if (reach.Count == 0) return end;

        IReadOnlySet<int> at; Vector3 place; int? except = null;
        if (c.TargetKind is AccessTargetKind.IdleMarker or AccessTargetKind.LoadDoor or AccessTargetKind.NamedReference)
        {
            var p = PointOf(g, c.TargetKind, targetRef, target, view.Arrivals(cell).FirstOrDefault(a => a.Door == target)?.Point);
            (at, place) = (p.Generous.ToHashSet(), p.At);
        }
        else
        {
            var stands = Stands(g, g.Scene.Seats.First(s => s.Ref == targetRef), out bool senseOpen);
            if (stands.Count == 0) return end with { Kind = senseOpen ? NpcWalkEndKind.EntrySideUnknown : NpcWalkEndKind.NoEntry };
            (at, place, except) = (UsePoint(g, stands, AccessPass.Generous)!, stands[0].Edge, targetRef);
        }
        if (at.Count == 0) return end with { Kind = NpcWalkEndKind.NoWalkingGroundAtUse, Gap = g.Samples.Count == 0 ? null : g.Samples.Min(s => Vector3.Distance(s.P, place)) };
        // the walk got to the ground at the use: what is left is the body's room there and the seat's sides
        if (at.Any(reach.Contains)) return end with { Kind = NpcWalkEndKind.AtTheUse, Solids = Solids(g.RunsAt(place, AccessPass.Generous, except).Where(x => x.Stops).Select(x => (x, place.Z))) };
        var bare = WithoutSolids(g);
        var free = bare.Reach(reach, AccessPass.Generous);
        if (!at.Any(free.Contains)) return end with { Kind = NpcWalkEndKind.NoLinkedWay, Gap = Between(g, free, bare.Reach(at, AccessPass.Generous)) };
        var (under, met) = UnderWhatHangs(g, reach, at);
        return end with { Kind = under ? NpcWalkEndKind.HeadRoom : NpcWalkEndKind.Solid, Solids = Solids(met) };

        IReadOnlyList<NpcWalkSolid> Solids(IEnumerable<(AccessBodyRun Run, float Feet)> runs) =>
            runs.SelectMany(x => x.Run.Named.Distinct().Select(o => (Owner: o, Under: x.Run.Underside - x.Feet, Top: x.Run.Top - x.Feet)))
                .GroupBy(x => x.Owner).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).Take(8)
                .Select(x => new NpcWalkSolid(view.Name(g.Scene.Refs[x.Key].Key), g.Scene.Refs[x.Key].Plugin, x.Min(y => y.Under), x.Max(y => y.Top))).ToList();
    }

    /// <summary>The end of a named NPC's walk before anything of the use is looked at: its one start, and where the walk did not come
    /// into the use's room (<paramref name="cameIn"/> false), what became of it at each door of the rooms it got into.</summary>
    NpcWalkEnd NamedStart(string arm, IAccessArmView view, FormKey actor, AccessNpcWalker h, bool cameIn)
    {
        const AccessPass pass = AccessPass.Generous;
        string? home = view.CellOf(actor);
        var g = home is null ? null : Ground(arm, home, h);
        var from = g?.Scene.Refs.FirstOrDefault(r => r.Key == actor) is { } placed ? g.StartAt(V(placed.Position), pass) : [];
        var end = new NpcWalkEnd(arm, from.Count > 0 ? NpcWalkEndKind.NeverCameIn : NpcWalkEndKind.NoStart) { Starts = 1, StartsWithGround = from.Count > 0 ? 1 : 0, StartsIn = home };
        if (cameIn || from.Count == 0) return end;
        // every arrival is walked on its own, as Follow walks it, so a door never stands for another one into the same room
        var got = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var rooms = new Queue<(string Room, int Depth, IReadOnlyList<int> From)>([(home!, 0, from)]);
        while (rooms.TryDequeue(out var at))
        {
            var known = got.TryGetValue(at.Room, out var k) ? k : got[at.Room] = [];
            if (at.From.All(known.Contains)) continue;
            var ground = Ground(arm, at.Room, h)!;
            known.UnionWith(ground.Reach(at.From, pass));
            foreach (var d in ground.Scene.LoadDoors)
                if (Leg(at.Room, d) is { Leg.End: NpcWalkLegEnd.Walked } on && at.Depth < input.Limits.DoorFollowDepth) rooms.Enqueue((on.Leg.To!, at.Depth + 1, on.Inside));
        }
        // each door is judged once, from all the ground its room was walked over; a door walked through is not listed again from behind
        var legs = got.Keys.SelectMany(room => Ground(arm, room, h)!.Scene.LoadDoors.Select(d => (Other: d.OtherDoor, Leg(room, d).Leg))).ToList();
        var through = legs.Where(l => l.Leg.End == NpcWalkLegEnd.Walked).Select(l => l.Leg.Door).ToHashSet();
        var order = got.Keys.Select((room, i) => (room, i)).ToDictionary(x => x.room, x => x.i);
        return end with { Legs = [.. legs.Where((l, i) => !(through.Contains(l.Other) && legs.FindIndex(o => o.Leg.Door == l.Other) < i)).Select(l => l.Leg).OrderBy(l => order[l.From]).ThenBy(l => l.Door.ToString(), StringComparer.Ordinal)] };

        // what Follow asks of a door: the ground before it with a clear last step to where an NPC comes through it on this side, and a
        // place for the body where the door brings it out
        (NpcWalkLeg Leg, IReadOnlyList<int> Inside) Leg(string room, AccessLoadDoorFacts d)
        {
            var ground = Ground(arm, room, h)!;
            var door = ground.Scene.Refs[d.Ref].Key;
            string? to = view.CellOf(d.OtherDoor);
            var behind = to is null ? null : Ground(arm, to, h);
            var here = behind?.Scene.LoadDoors.FirstOrDefault(x => behind.Scene.Refs[x.Ref].Key == d.OtherDoor) is { } back ? V(back.Arrival)
                     : view.Arrivals(room).FirstOrDefault(x => x.Door == door) is { } inward ? inward.Point : V(ground.Scene.Refs[d.Ref].Position);
            (NpcWalkLeg, IReadOnlyList<int>) Ends(NpcWalkLegEnd e, IReadOnlyList<int>? inside = null) => (new(room, door, to, e), inside ?? []);
            if (!ground.BeforeDoor(door).Any(got[room].Contains)) return Ends(NpcWalkLegEnd.DoorNotReached);
            if (!ground.BeforeDoor(door, here, pass).Any(got[room].Contains)) return Ends(NpcWalkLegEnd.LastStepBlocked);
            if (to is null) return Ends(NpcWalkLegEnd.LeadsOutdoors);
            if (behind is null) return Ends(NpcWalkLegEnd.RoomNotRead);
            return behind.StartAt(V(d.Arrival), pass) is { Count: > 0 } inside ? Ends(NpcWalkLegEnd.Walked, inside) : Ends(NpcWalkLegEnd.NoPlaceInside);
        }
    }

    /// <summary>Whether a walk that may pass under everything hanging higher than an NPC steps up gets from <paramref name="reach"/>
    /// to <paramref name="at"/>, and the solids that stop a body on the edge of the reached ground: the hanging ones when it does,
    /// every one when it does not.</summary>
    static (bool Under, List<(AccessBodyRun Run, float Feet)> Met) UnderWhatHangs(AccessNpcGround g, IReadOnlySet<int> reach, IReadOnlySet<int> at)
    {
        const AccessPass pass = AccessPass.Generous;
        var bySquare = Enumerable.Range(0, g.Samples.Count).ToLookup(k => (g.Samples[k].I, g.Samples[k].J));
        float step = g.Body(pass).StepUp;
        var met = new List<(AccessBodyRun, float)>();
        var seen = reach.ToHashSet(); var next = new Queue<int>(reach);
        while (next.TryDequeue(out int k))
        {
            var s = g.Samples[k];
            foreach (int n in new[] { (s.I + 1, s.J), (s.I - 1, s.J), (s.I, s.J + 1), (s.I, s.J - 1) }.SelectMany(q => bySquare[q]))
            {
                var t = g.Samples[n];
                if (seen.Contains(n) || !g.Body(pass).StepsUp(MathF.Abs(t.P.Z - s.P.Z)) || !g.MayMove(s.Tri, t.Tri, pass)) continue;
                float feet = MathF.Min(s.P.Z, t.P.Z);
                var stops = g.RunsAt(t.P, pass).Where(r => r.Stops).Select(r => (Run: r, Feet: t.P.Z)).Concat(g.RunsAlong(s.P, t.P, pass).Where(r => r.Stops).Select(r => (Run: r, Feet: feet))).ToList();
                if (reach.Contains(k)) met.AddRange(stops);
                if (stops.All(r => r.Run.Underside - r.Feet > step)) { seen.Add(n); next.Enqueue(n); }
            }
        }
        bool under = at.Any(seen.Contains);
        return (under, under ? met.Where(m => m.Item1.Underside - m.Item2 > step).ToList() : met);
    }

    readonly Dictionary<(AccessNpcGround, int, int), float> _between = new();

    /// <summary>The least distance between two parts of the walking ground no move joins.</summary>
    float? Between(AccessNpcGround g, IReadOnlySet<int> a, IReadOnlySet<int> b)
    {
        if (a.Count == 0 || b.Count == 0) return null;
        var key = (g, a.Min(), b.Min());
        if (_between.TryGetValue(key, out float known)) return known;
        float best = float.MaxValue;
        foreach (int x in a) foreach (int y in b) best = MathF.Min(best, Vector3.DistanceSquared(g.Samples[x].P, g.Samples[y].P));
        return _between[key] = MathF.Sqrt(best);
    }

    readonly Dictionary<(AccessNpcGround, AccessStartKind, FormKey), IReadOnlyList<NpcStartObstacle>> _obstacles = new();

    readonly Dictionary<AccessNpcGround, AccessNpcGround> _headed = new(ReferenceEqualityComparer.Instance);

    /// <summary>At every start of the use in <paramref name="arm"/> where the strict body has no place: the objects that stop it
    /// there otherwise than by head room, or, where none does, those on the lines to the walking ground under the start.</summary>
    IReadOnlyList<NpcStartObstacle> StartObstacles(string arm, AccessCandidateUse c)
    {
        if (Arm(arm).View is not { } view) return [];
        // the NPCs and the owner as this setup's own records have them, as its measure takes them
        string? there = FormKey.TryFactory(c.Use.Target, out var its) ? view.CellOf(its) : null; var listed = ActorsIn(arm, view, there, c); var whom = there is null ? listed : Here(listed, view, there, c);
        var h = AccessNpcWalker.Of(_cal, whom, AccessNpcBody.HeadRoomSpeaksFor(_cal, WithOwner(whom, listed, view, there, c), view.PlayableHeights));
        var list = new List<NpcStartObstacle>();
        if (!AccessActors.IsToken(c.Use.ActorOrClass))
        {
            if (FormKey.TryFactory(c.Use.ActorOrClass, out var actor) && view.CellOf(actor) is { } home && Ground(arm, home, h) is { } g
                && g.Scene.Refs.FirstOrDefault(r => r.Key == actor) is { } placed) list.AddRange(At(g, AccessStartKind.NamedActor, actor, V(placed.Position), actor));
            return list;
        }
        if (view.CellOf(FormKey.Factory(c.Use.Target)) is not { } cell || Ground(arm, cell, h) is not { } ground) return list;
        foreach (var a in view.Arrivals(cell).Where(a => !(c.TargetKind == AccessTargetKind.LoadDoor && a.Door.ToString() == c.Use.Target))) list.AddRange(At(ground, AccessStartKind.DoorArrival, a.Door, a.Point, null));
        foreach (var r in ground.Scene.Actors.Select(a => ground.Scene.Refs[a.Ref])) list.AddRange(At(ground, AccessStartKind.PlacedActor, r.Key, V(r.Position), r.Key));
        return list;

        IReadOnlyList<NpcStartObstacle> At(AccessNpcGround g, AccessStartKind kind, FormKey start, Vector3 p, FormKey? self)
        {
            if (_obstacles.TryGetValue((g, kind, start), out var known)) return known;
            var found = new List<NpcStartObstacle>();
            if (g.StartAt(p, AccessPass.Strict).Count == 0 && g.GroundUnder(p))
            {
                float radius = g.Body(AccessPass.Strict).Radius;
                var measured = _cal.Entry(AccessBehaviours.NpcHeadRoom).Band;
                bool? clear = measured.Strict is null ? null
                    : (_headed.TryGetValue(g, out var h2) ? h2 : _headed[g] = new AccessNpcGround(g.Scene, _cal, g.Walker with { HeadRoom = measured })).StartAt(p, AccessPass.Strict, self is { } me ? g.Scene.Refs.First(r => r.Key == me).Index : null).Count > 0;
                IEnumerable<int> Standing(float r) => g.RunsAt(p, AccessPass.Strict, null, r).Where(x => x.Stops && !g.HeadRoomOnly(x, p.Z)).SelectMany(x => x.Named).Where(o => g.Scene.Refs[o].Key != self).Distinct();
                foreach (int o in Standing(radius).ToList())
                {
                    // the narrowest body the object stops there: the object lies that far from the start point
                    float from = 0;
                    while (from < radius && !Standing(from).Contains(o)) from += 1;
                    found.Add(Of(o, true, radius - MathF.Min(from, radius)));
                }
                if (found.Count == 0)
                    foreach (int o in g.StartPlaces(p).SelectMany(k => g.StoppersOn(p, g.Samples[k].P, AccessPass.Strict, null, unread: false)).Where(o => g.Scene.Refs[o].Key != self).Distinct().ToList())
                        found.Add(Of(o, false, null));
                NpcStartObstacle Of(int o, bool here, float? overlap)
                {
                    var r = g.Scene.Refs[o]; var (lo, hi) = g.Bounds(o)!.Value;
                    return new(kind, start, p, true, r.Key, view.Name(r.Key), r.Plugin, r.BaseType, r.ModelPath, here, overlap, radius, lo.Z - p.Z, hi.Z - p.Z, hi - lo) { ClearWithMeasuredHeadRoom = clear };
                }
            }
            return _obstacles[(g, kind, start)] = found;
        }
    }
}
