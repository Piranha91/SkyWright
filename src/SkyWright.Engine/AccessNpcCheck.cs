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
    public static AccessCheckResult Run(AccessCheckInput input) => new NpcAccessRun(input).Run();
}

/// <summary>How far one use got in one setup and one pass: the first step that failed (null: none), why the strict pass
/// stopped there, and the starts that reached the use's walking ground.</summary>
sealed record NpcStepResult(AccessStep? Failed, AccessStep Last, NotAssessedReason? Why, IReadOnlyList<AccessStart> ReachedFrom);

/// <summary>A use measured in one setup: absent (the target or the named actor is not in it), or both passes.</summary>
sealed record NpcUseMeasure(NoPreviousUseKind? Absent, NpcStepResult? Strict, NpcStepResult? Generous, string? Unbuilt = null);

sealed class NpcAccessRun(AccessCheckInput input)
{
    readonly AccessCalibration _cal = input.Calibration;
    readonly Dictionary<string, AccessArmBuild> _arms = new(StringComparer.Ordinal);
    readonly Dictionary<(string, string), AccessNpcGround?> _grounds = new();
    int _built;

    AccessArmBuild Arm(string key)
    {
        if (_arms.TryGetValue(key, out var b)) return b;
        b = input.Scenes!.Build(key, []);
        if (AccessPreviousState.Parse(key)?.Kind is AccessPreviousKind.ModsOwnArm or AccessPreviousKind.MastersAlone) _built++;
        return _arms[key] = b;
    }

    AccessNpcGround? Ground(string arm, string cell)
    {
        if (_grounds.TryGetValue((arm, cell), out var g)) return g;
        var scene = Arm(arm).View?.Scene(cell);
        return _grounds[(arm, cell)] = scene is null ? null : new AccessNpcGround(scene, _cal);
    }

    public AccessCheckResult Run()
    {
        if (input.Scenes is null)
            return Empty(NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that reads the setups without a scene source")).Sentence);
        var comb = Arm(AccessArms.Combined);
        if (!comb.Built || comb.View is null)
            return Empty($"The combined setup could not be read ({comb.Failure ?? "its scene source gave no scenes"}); check that every plugin of the load order opens.");
        var uses = new List<AccessUseResult>();
        foreach (var cell in comb.View.Cells)
            foreach (var c in comb.View.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess))
                uses.Add(Assess(c));
        var na = uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count());
        var coverage = new AccessCoverage("NPC uses", uses.Count(u => u.Outcome.Kind != AccessOutcomeKind.NotAssessed), na, new Dictionary<string, int>());
        return new AccessCheckResult(AccessCheckKind.NpcAccess, true, null, uses, [coverage], []) { Work = new AccessWork(_built, 0) };
    }

    static AccessCheckResult Empty(string why) =>
        new(AccessCheckKind.NpcAccess, true, null, [], [new AccessCoverage(why, 0, new Dictionary<NotAssessedCode, int>(), new Dictionary<string, int>())], []);

    // ---- the decision (10R.4, 10R.5 (a), 13.1) ------------------------------------------------------------------------------

    AccessUseResult Assess(AccessCandidateUse c)
    {
        var use = c.Use;
        var comb = Measure(AccessArms.Combined, c);
        var basic = new AccessUseResult(use, c.Cell, null!, [], [], [], null, c.Evidence.ToString(), []);
        AccessUseResult Done(AccessOutcome o, AccessPreviousState? prev, IReadOnlyList<AccessComparison> cmp) => basic with
        {
            Outcome = o, BySetup = [o], PreviousState = prev, Comparisons = cmp, ReachedFrom = comb.Strict?.ReachedFrom ?? [],
            Assessment = o.Kind switch
            {
                AccessOutcomeKind.NotAssessed => AccessAssessment.Unassessed,
                AccessOutcomeKind.Accessible => AccessAssessment.Unchanged,
                _ => AccessAssessment.Changed,
            },
        };
        if (comb.Strict is not { } cs || comb.Generous is not { } cg)
            return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, comb.Strict?.Why
                        ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that measures a use whose target the combined setup does not place"))), null, []);
        // a use that works in the combined setup with every required step proved needs no earlier setup (13.2)
        if (cs.Failed is null) return Done(new AccessOutcome(AccessOutcomeKind.Accessible, cs.Last), null, []);

        var prev = PreviousState(use, c.Cell);
        var cmp = new List<AccessComparison>();
        var before = AccessPreviousState.OfArm(AccessArms.WithoutSelection);
        cmp.Add(Compare(AccessComparisonKind.Literal, before, c, cs, cg));
        if (prev.Kind != AccessPreviousKind.Arm) cmp.Add(Compare(AccessComparisonKind.ViableVersion, prev, c, cs, cg));

        if (cg.Failed is { } lostAt && cmp.Any(x => x.Verdict == AccessComparisonVerdict.Loss))
            return Done(new AccessOutcome(AccessOutcomeKind.Lost, lostAt), prev, cmp);
        if (cg.Failed is null)
            return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, cs.Failed.Value, cs.Why), prev, cmp);
        // out of reach in the combined setup with no loss: 10R.5 (c) to (e) decide with setup (ii), a later turn of stage S2
        return Done(new AccessOutcome(AccessOutcomeKind.NotAssessed, cg.Failed.Value,
                    NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that decides a use already out of reach before the selected mods (setup (ii))"))), prev, cmp);
    }

    /// <summary>One comparison of plan 13.1, from <paramref name="from"/> to the combined setup.</summary>
    AccessComparison Compare(AccessComparisonKind kind, AccessPreviousState from, AccessCandidateUse c, NpcStepResult cs, NpcStepResult cg)
    {
        var m = Measure(from.Key, c);
        string to = AccessArms.Combined;
        if (m.Unbuilt is { } why)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, null,
                       NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("mod", from.Mods.Count > 0 ? string.Join(" and ", from.Mods) : from.Arm ?? from.Key), ("why", why)));
        if (m.Absent is { } absent) return new(kind, from.Key, to, AccessComparisonVerdict.NoPreviousUse, absent);
        var ps = m.Strict!;
        if (ps.Failed is null)
            return cg.Failed is { } at ? new(kind, from.Key, to, AccessComparisonVerdict.Loss, null, at)
                                       : new(kind, from.Key, to, AccessComparisonVerdict.Open, null, cs.Failed, cs.Why);
        if (m.Generous!.Failed is null)
            return new(kind, from.Key, to, AccessComparisonVerdict.Open, null, ps.Failed, ps.Why);
        return kind == AccessComparisonKind.ViableVersion
            ? new(kind, from.Key, to, AccessComparisonVerdict.NoPreviousUse, NoPreviousUseKind.MeasuredFailure, ps.Failed)
            : new(kind, from.Key, to, AccessComparisonVerdict.NoLoss, null, ps.Failed);
    }

    /// <summary>Plan 10R.4: the setup of the evaluated mods whose version of the target wins in the combined setup (its
    /// placement or its base record); none of them, the previous setup.</summary>
    AccessPreviousState PreviousState(AccessUse use, string cell)
    {
        var before = AccessPreviousState.OfArm(AccessArms.WithoutSelection);
        if (input.Arms is not { } arms || Ground(AccessArms.Combined, cell)?.Scene is not { } scene) return before;
        var r = scene.Refs.FirstOrDefault(x => x.Key.ToString() == use.Target);
        if (r is null) return before;
        var mods = arms.Selection.Where(m => m.Plugins.Any(p => string.Equals(p, r.Plugin, StringComparison.OrdinalIgnoreCase)
                                                             || string.Equals(p, r.BasePlugin, StringComparison.OrdinalIgnoreCase)))
                                 .Select(m => m.Mod).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return mods.Length == 0 ? before : AccessPreviousState.ModsOwnArm(mods);
    }

    // ---- measuring one use in one setup (plan 2.5 steps 2 to 5) ------------------------------------------------------------

    NpcUseMeasure Measure(string arm, AccessCandidateUse c)
    {
        var build = Arm(arm);
        if (!build.Built || build.View is not { } view) return new(null, null, null, build.Failure ?? "its scene source gave no scenes");
        var use = c.Use;
        if (!FormKey.TryFactory(use.Target, out var target)) return new(NoPreviousUseKind.MissingTarget, null, null);
        string? cell = view.CellOf(target);
        var ground = cell is null ? null : Ground(arm, cell);
        int targetRef = ground?.Scene.Refs.FirstOrDefault(r => r.Key == target)?.Index ?? -1;
        if (ground is null || targetRef < 0) return new(NoPreviousUseKind.MissingTarget, null, null);
        var seat = ground.Scene.Seats.FirstOrDefault(s => s.Ref == targetRef);
        if (c.TargetKind != AccessTargetKind.Furniture || seat is null)
        {
            var later = NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that measures an NPC's walk to an idle marker, a door or a named reference"));
            var r = new NpcStepResult(AccessStep.WalkingGroundAtUsePoint, AccessStep.Start, later, []);
            return new(null, r, r with { Failed = null });
        }

        // the starts (plan 2.5 step 2): a named use's own actor followed through the door graph; else the room's arrivals and
        // the actors placed in it
        List<(AccessStart Start, IReadOnlyList<int> Samples, AccessPass? Only)> starts = new();
        NotAssessedReason? startWhy = null;
        if (!AccessActors.IsToken(use.ActorOrClass))
        {
            if (!FormKey.TryFactory(use.ActorOrClass, out var actor) || view.CellOf(actor) is not { } actorCell)
            {
                if (c.ActorPlace is { } place && place.StartsWith("outdoors", StringComparison.Ordinal))
                    startWhy = NotAssessedReason.Of(NotAssessedCode.OriginNotFollowed, ("actor", view.Name(FormKey.Factory(use.ActorOrClass))), ("start", place), ("target", view.Name(target)));
                else return new(NoPreviousUseKind.MissingInputs, null, null);
            }
            else
                foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
                    starts.Add((new AccessStart(AccessStartKind.NamedActor, use.ActorOrClass), Follow(arm, view, actor, actorCell, cell!, pass), pass));
        }
        else
        {
            foreach (var a in view.Arrivals(cell!))
                starts.Add((new AccessStart(AccessStartKind.DoorArrival, a.Door.ToString()), ground.StartAt(a.Point), null));
            foreach (var a in ground.Scene.Actors)
            {
                var r = ground.Scene.Refs[a.Ref];
                starts.Add((new AccessStart(AccessStartKind.PlacedActor, r.Key.ToString()), ground.StartAt(V(r.Position)), null));
            }
        }

        var stands = Stands(ground, seat, out var senseOpen);
        NpcStepResult One(AccessPass pass)
        {
            var mine = starts.Where(s => s.Only is null || s.Only == pass).ToList();
            if (startWhy is not null) return new(AccessStep.Start, AccessStep.Start, startWhy, []);
            if (mine.All(s => s.Samples.Count == 0))
                return new(AccessStep.Start, AccessStep.Start, pass == AccessPass.Strict ? StrictStartWhy(arm, view, c, ground) : null, []);
            var reached = mine.Select(s => (s.Start, Reach: ground.Reach(s.Samples, pass))).ToList();
            return Steps(ground, view, target, targetRef, stands, senseOpen, reached, pass);
        }
        return new(null, One(AccessPass.Strict), One(AccessPass.Generous));
    }

    /// <summary>The samples a named actor stands on in <paramref name="targetCell"/>: from its own place, through each load
    /// door this pass reaches, up to the door-follow depth (plan 2.5 step 2: each leg in the pass's own reach).</summary>
    IReadOnlyList<int> Follow(string arm, IAccessArmView view, FormKey actor, string actorCell, string targetCell, AccessPass pass)
    {
        var g0 = Ground(arm, actorCell);
        var r0 = g0?.Scene.Refs.FirstOrDefault(r => r.Key == actor);
        if (g0 is null || r0 is null) return [];
        var frontier = new List<(string Cell, IReadOnlyList<int> Samples)> { (actorCell, g0.StartAt(V(r0.Position))) };
        var visited = new HashSet<string>(StringComparer.Ordinal) { actorCell };
        for (int depth = 0; depth <= input.Limits.DoorFollowDepth && frontier.Count > 0; depth++)
        {
            var next = new List<(string, IReadOnlyList<int>)>();
            foreach (var (cell, samples) in frontier)
            {
                if (cell == targetCell) return samples;
                var g = Ground(arm, cell)!;
                var reach = g.Reach(samples, pass);
                foreach (var d in g.Scene.LoadDoors)
                {
                    var door = g.Scene.Refs[d.Ref].Key;
                    if (!g.BeforeDoor(door).Any(reach.Contains)) continue;
                    if (view.CellOf(d.OtherDoor) is not { } there || !visited.Add(there) || Ground(arm, there) is not { } gt) continue;
                    next.Add((there, gt.StartAt(V(d.Arrival))));
                }
            }
            frontier = next;
        }
        return [];
    }

    /// <summary>Why the strict pass found no start where the generous one did (named only for what this turn measures).</summary>
    static NotAssessedReason StrictStartWhy(string arm, IAccessArmView view, AccessCandidateUse c, AccessNpcGround ground) =>
        NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names what stops the strict pass at a use's start"));

    static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Where a body stands to use each allowed entry side of the seat (plan 2.5 step 4): from the entry's marker out
    /// along the side's direction until the strict body is clear of the seat's own collision.</summary>
    List<(AccessSeatEntry Entry, string Side, Vector3 Stand, Vector3 Marker)> Stands(AccessNpcGround g, AccessSeatFacts seat, out bool senseOpen)
    {
        senseOpen = false;
        var list = new List<(AccessSeatEntry, string, Vector3, Vector3)>();
        var r = g.Scene.Refs[seat.Ref];
        string? sense = FurnitureEntrySides.Sense(_cal);
        float radius = g.Body(AccessPass.Strict).Radius;
        foreach (var e in seat.Entries)
            foreach (var (flag, word) in SideNames)
            {
                if (!e.Allowed.HasFlag(flag)) continue;
                float relative = e.Heading - r.Rotation.Z;
                Vector2? d = flag == AccessEntrySides.Front && MathF.Abs(relative) < 1e-4f ? FurnitureEntrySides.Front(r.Rotation.Z)
                           : FurnitureEntrySides.ApproachFrom(sense, r.Rotation.Z, relative, flag.ToString());
                if (d is not { } dir) { senseOpen = true; continue; }
                var stand = new Vector3(e.Point.X, e.Point.Y, 0);
                var own = g.Scene.Collision.Triangles.Where(t => t.Owner == seat.Ref).ToList();
                float floor = NearestGround(g, new Vector2(e.Point.X, e.Point.Y));
                // beyond the seat's farthest corner plus the body's radius the body is clear of the seat
                float far = own.Count == 0 ? 0 : own.Max(x => MathF.Max(Vector3.Distance(x.A, e.Point), MathF.Max(Vector3.Distance(x.B, e.Point), Vector3.Distance(x.C, e.Point)))) + radius + 1;
                for (float t = 0; t <= far; t += 1)
                {
                    var p = new Vector3(e.Point.X + dir.X * t, e.Point.Y + dir.Y * t, floor);
                    if (!own.Any(x => AccessCollisionIndex.ColumnMeets(p.X, p.Y, MathF.Max(radius, 1e-3f), floor + 1e-2f, floor + 1e5f, x))) { stand = p; break; }
                }
                list.Add((e, word, stand with { Z = NearestGround(g, new Vector2(stand.X, stand.Y)) }, e.Point));
            }
        return list;
    }

    static readonly (AccessEntrySides Flag, string Word)[] SideNames =
        [(AccessEntrySides.Front, "front"), (AccessEntrySides.Left, "left"), (AccessEntrySides.Right, "right"), (AccessEntrySides.Behind, "back")];

    static float NearestGround(AccessNpcGround g, Vector2 p) =>
        g.Samples.Count == 0 ? 0 : g.Samples.MinBy(s => Vector2.DistanceSquared(new(s.P.X, s.P.Y), p)).P.Z;

    /// <summary>The steps of a seat use in one pass (plan 2.5 step 4): walking ground within the entry band of an allowed
    /// entry, body room there, the sweep into the seat, and completion where the calibration settles that NPCs sit.</summary>
    NpcStepResult Steps(AccessNpcGround g, IAccessArmView view, FormKey target, int seatRef,
                        List<(AccessSeatEntry Entry, string Side, Vector3 Stand, Vector3 Marker)> stands, bool senseOpen,
                        List<(AccessStart Start, HashSet<int> Reach)> reached, AccessPass pass)
    {
        bool strict = pass == AccessPass.Strict;
        string targetName = view.Name(target);
        var bandRow = _cal.Band(AccessBehaviours.SeatEntryOffWalkingGround);
        float? band = strict ? bandRow.Strict : bandRow.Generous;
        float bandValue = band ?? (strict ? 0 : float.PositiveInfinity);
        bool completion = _cal.IsSettled(AccessBehaviours.NpcSeatUse) && _cal.Entry(AccessBehaviours.NpcSeatUse).Answer == "yes";
        var last = completion ? AccessStep.Completion : AccessStep.SweepIntoSeat;

        if (stands.Count == 0)
        {
            var why = senseOpen ? NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured, ("target", targetName), ("sides", SidesOf(g, seatRef))) : null;
            return new(AccessStep.WalkingGroundAtUsePoint, AccessStep.Start, strict ? why : null, []);
        }

        var from = new List<AccessStart>();
        int best = 0; // 1 walking ground, 2 body room, 3 swept in
        (string Side, Vector3 Stand, Vector3 Marker, int Stopper)? sweepStop = null;
        foreach (var (entry, side, stand, marker) in stands)
        {
            var near = g.Samples.Select((s, k) => (s, k)).Where(x => Vector2.Distance(new(x.s.P.X, x.s.P.Y), new(stand.X, stand.Y)) <= bandValue
                                                                 && MathF.Abs(x.s.P.Z - stand.Z) <= g.Body(pass).StepUp).Select(x => x.k).ToList();
            var by = reached.Where(r => near.Any(r.Reach.Contains)).Select(r => r.Start).ToList();
            if (by.Count == 0) continue;
            int got = 1;
            if (!g.StoppersAt(stand, pass, seatRef).Any())
            {
                got = 2;
                var stop = strict ? g.StoppersOn(stand, new Vector3(marker.X, marker.Y, stand.Z), pass, seatRef).FirstOrDefault(-1) : -1;
                if (stop < 0) got = 3;
                else sweepStop ??= (side, stand, marker, stop);
            }
            if (got > best) { best = got; from.Clear(); }
            if (got == best) from.AddRange(by);
        }
        var reachedFrom = from.Distinct().OrderBy(s => s.Kind).ThenBy(s => s.Subject, StringComparer.Ordinal).ToList();
        if (best == 3) return new(null, last, null, reachedFrom);
        var failed = best switch { 0 => AccessStep.WalkingGroundAtUsePoint, 1 => AccessStep.BodyRoomAtEntry, _ => AccessStep.SweepIntoSeat };
        if (!strict) return new(failed, failed, null, reachedFrom);
        NotAssessedReason? reason = failed switch
        {
            AccessStep.SweepIntoSeat when sweepStop is { } s => NotAssessedReason.Of(NotAssessedCode.LastStretchUnmeasured,
                ("object", view.Name(g.Scene.Refs[s.Stopper].Key)), ("mod", g.Scene.Refs[s.Stopper].Plugin),
                ("width", Width(g, s.Stopper, s.Marker)), ("side", s.Side), ("target", targetName)),
            _ => WalkWhy(g, view, stands, reached, band, targetName),
        };
        return new(failed, failed, reason, reachedFrom);
    }

    /// <summary>Why the strict pass did not reach a stand the generous pass may reach: an unread shape whose bounds stop it, or
    /// the entry band left open; anything else is named by a later turn.</summary>
    NotAssessedReason WalkWhy(AccessNpcGround g, IAccessArmView view, List<(AccessSeatEntry Entry, string Side, Vector3 Stand, Vector3 Marker)> stands,
                              List<(AccessStart Start, HashSet<int> Reach)> reached, float? band, string targetName)
    {
        foreach (var u in g.Scene.Unread)
        {
            if (u.KnownBounds is null) continue;
            var r = g.Scene.Refs[u.Ref];
            return NotAssessedReason.Of(NotAssessedCode.ShapeUnread, ("object", view.Name(r.Key)), ("file", u.What), ("why", u.Why), ("target", targetName));
        }
        if (band is null)
            return NotAssessedReason.Of(NotAssessedCode.EntryBandUnmeasured, ("side", stands[0].Side), ("target", targetName),
                                        ("distance", Num(Vector2.Distance(new(stands[0].Stand.X, stands[0].Stand.Y), new(stands[0].Marker.X, stands[0].Marker.Y)))));
        return NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names what narrows an NPC's way where only the strict pass is stopped"));
    }

    static string SidesOf(AccessNpcGround g, int seatRef) =>
        string.Join(", ", g.Scene.Seats.First(s => s.Ref == seatRef).Entries.Select(e => e.Allowed.ToString()).Distinct());

    static string Width(AccessNpcGround g, int owner, Vector3 marker)
    {
        var tris = g.Scene.Collision.Triangles.Where(t => t.Owner == owner).ToList();
        var lo = tris.Aggregate(new Vector2(float.MaxValue), (a, t) => Vector2.Min(a, Vector2.Min(new(t.A.X, t.A.Y), Vector2.Min(new(t.B.X, t.B.Y), new(t.C.X, t.C.Y)))));
        var hi = tris.Aggregate(new Vector2(float.MinValue), (a, t) => Vector2.Max(a, Vector2.Max(new(t.A.X, t.A.Y), Vector2.Max(new(t.B.X, t.B.Y), new(t.C.X, t.C.Y)))));
        var m = new Vector2(marker.X, marker.Y);
        return Num(Vector2.Distance(m, Vector2.Clamp(m, lo, hi)));
    }

    static string Num(float v) => MathF.Round(v).ToString(CultureInfo.InvariantCulture);
}
