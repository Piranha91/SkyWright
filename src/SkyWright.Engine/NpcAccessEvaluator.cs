using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// CAN AN NPC GET THERE NOW (rescue plan 2026-12-30, section 3 B to D). One search. First the way the game itself would take, over navmesh triangles and their links, with the body swept along it: clear is Accessible. Only
// where something stands on that way is the ground searched for room round it: a way round is PotentiallyProblematic (NPCs do not reliably take one), none is Blocked. NotAssessed is for inputs that are missing or could not
// be read. What mod did it, and what was so before, is not asked here.

public enum NpcAccessState { Accessible, PotentiallyProblematic, Blocked, NotAssessed }

public enum NpcAccessReason
{
    /// <summary>The way is clear.</summary>
    Clear,
    // PotentiallyProblematic
    /// <summary>Something stands on the way, and there is room round it.</summary>
    WayRound,
    /// <summary>The way leads over or past something whose effect on a body is not settled (<see cref="NpcAccessResult.Contact"/>).</summary>
    UncertainContact,
    /// <summary>The navmesh is broken between here and there, with nothing solid in the break.</summary>
    NavmeshGap,
    /// <summary>The navmesh on the way is a long strip narrower than NPCs were seen to walk.</summary>
    NarrowNavmesh,
    /// <summary>The walk ends short of the object, by more than was seen to work and less than was seen to fail, or something stands between.</summary>
    LastStretch,
    // Blocked
    /// <summary>Solids close every way.</summary>
    NoWayRound,
    /// <summary>A solid stands before every side the seat may be taken from.</summary>
    SeatFront,
    /// <summary>No linked navmesh leads there.</summary>
    NoLinkedWay,
    /// <summary>There is no navmesh near enough to the seat.</summary>
    OffNavmesh,
    // NotAssessed: an input is missing or unreadable
    RoomUnread, NoNavmesh, NoStart, StartOffNavmesh, LinksUnread, PresenceUnread, HeightsUnread, SeatEntryUnread, ShapeUnread,
}

/// <summary>Where a walk starts: a door people come in by, a person's own place, or navmesh of the room that a link from navmesh outside it leads to (<c>Of</c>: that outside navmesh).</summary>
public enum NpcStartKind { Entrance, Person, Link }
public sealed record NpcStart(NpcStartKind Kind, FormKey Of, Vector3 Point);

/// <summary>What one start gives. <paramref name="Owner"/>: the reference that stands on the way (-1: none).</summary>
public sealed record NpcFromStart(NpcStart Start, NpcAccessState State, NpcAccessReason Reason, int Owner, NpcContactWhy Contact, float Length, Vector3? Where)
{
    /// <summary>The object without which there is a way; null: none alone.</summary>
    public int? Blocker { get; init; }
    /// <summary>The objects that close both the ground the start leads to and the ground the object is used from, asked for where a blocker is.</summary>
    public IReadOnlyList<int> Closing { get; init; } = [];
    /// <summary>The way that was tried, on to the object itself; null: no linked navmesh leads there.</summary>
    public NpcWay? Way { get; init; }
    /// <summary>For a clear way: the place on the navmesh the object is used from.</summary>
    public Vector3? To { get; init; }
    /// <summary>The object on the way that may or may not be there: one left out of the room leaves the use not assessed, one that stands in it by its own record leaves the way in doubt.</summary>
    public AccessUndecidedRef? InQuestion { get; init; }
}

/// <summary>A way through a room as a body walks it, point by point. <paramref name="Head"/>: how far above the ground the body asks for room.</summary>
public sealed record NpcWay(IReadOnlyList<Vector3> Points, float Head);

/// <summary>The answer for one interaction. <paramref name="By"/>: the start that gave it, first of <paramref name="All"/> with the best state.</summary>
public sealed record NpcAccessResult(NpcInteraction Asked, NpcAccessState State, NpcAccessReason Reason, NpcFromStart? By, IReadOnlyList<NpcFromStart> All)
{
    /// <summary>Whether only people already in the room get there: nobody who comes in does.</summary>
    public bool ResidentsOnly { get; init; }
    /// <summary>Doors into the room of which it is not known whether they are there: no walk was tried from them.</summary>
    public IReadOnlyList<FormKey> DoorsUnread { get; init; } = [];
    /// <summary>Navmeshes outside the room that the room's own links lead to and that could not be read: whether people come in from them is not known.</summary>
    public IReadOnlyList<FormKey> LinksUnread { get; init; } = [];
    /// <summary>What of the owners' bodies was not read. The answer stands for the bodies that are known; it does not say that an owner fits.</summary>
    public IReadOnlyList<string> OwnersNotRead => Asked.OwnersNotRead;
    /// <summary>What was not read, where it is, in a few words; for NotAssessed.</summary>
    public string? Missing { get; init; }
}

/// <summary>One room as the evaluator is given it. <paramref name="Residents"/>: the living people placed in it.</summary>
public sealed record NpcRoomInput(AccessScene? Scene, string? SceneFailure, IReadOnlyList<AccessArrival> Arrivals, IReadOnlyList<FormKey> Residents, AccessPlayableHeights? Heights)
{
    /// <summary>The links that lead into the room from navmesh outside it; null: nobody looked, and a link that leads out may have its way back.</summary>
    public NpcLinksIn? LinksIn { get; init; }
}

/// <summary>One link from navmesh outside a room to a triangle of the room, that is walked in that direction.</summary>
public sealed record NpcLinkIn(FormKey From, FormKey Mesh, int Triangle);

/// <summary>The links into a room, and the navmeshes outside it that were read for them. A link that only leads out of the room is none of them.</summary>
public sealed record NpcLinksIn(IReadOnlyList<NpcLinkIn> Links, IReadOnlySet<FormKey> Read)
{
    public static NpcLinksIn Of(IReadOnlySet<FormKey> room, IEnumerable<NavmeshGeometry> outside)
    {
        var links = new HashSet<NpcLinkIn>(); var read = new HashSet<FormKey>();
        foreach (var m in outside)
        {
            if (room.Contains(m.FormKey)) continue; read.Add(m.FormKey);
            if (m.Deleted || m.EdgeLinks is not { } table || !table.Any(l => room.Contains(l.Mesh))) continue;
            foreach (var t in m.Triangles)
            {
                if (NavmeshReach.IsDeleted((ushort)t.Flags)) continue; short[] to = [t.EdgeLink01, t.EdgeLink12, t.EdgeLink20];
                for (int e = 0; e < 3; e++)
                    if ((t.Flags & (1 << e)) != 0 && to[e] >= 0 && to[e] < table.Count && table[to[e]] is var x && room.Contains(x.Mesh) && NavGraph.Traverses(NavGraph.LinkPolicy.Default, x.Type)) links.Add(new(m.FormKey, x.Mesh, x.TriangleIndex));
            }
        }
        return new([.. links], read);
    }
}

public sealed class NpcAccessEvaluator
{
    readonly NpcRoomInput _in; readonly AccessScene _scene; readonly NpcNavGraph _nav; readonly Dictionary<FormKey, int> _ref;
    readonly Dictionary<float, NpcBody> _bodies = [];

    /// <summary>The answers for a room's interactions, in their order. <paramref name="every"/>: residents are walked too where someone else already gets there, so that <see cref="NpcAccessResult.All"/> has every start's
    /// way; the answer is the same.</summary>
    public static IReadOnlyList<NpcAccessResult> Room(NpcRoomInput room, IReadOnlyList<NpcInteraction> asked, bool name = true, bool every = false)
    {
        NpcAccessResult None(NpcInteraction a, NpcAccessReason why, string what) => new(a, NpcAccessState.NotAssessed, why, null, []) { Missing = what };
        if (room.Scene is not { } scene) return [.. asked.Select(a => None(a, NpcAccessReason.RoomUnread, room.SceneFailure ?? "the room could not be read"))];
        if (room.Heights is { Unread: { } heights }) return [.. asked.Select(a => None(a, NpcAccessReason.HeightsUnread, heights))];
        // a door that stands open one way or the other is first there both ways: what is clear then is clear however it stands
        var e = new NpcAccessEvaluator(room, scene.Standing is { } standing ? standing(new(new Dictionary<FormKey, int>(), Every: true)) : scene, name, every);
        if (e._nav.Count == 0) return [.. asked.Select(a => None(a, NpcAccessReason.NoNavmesh, "the room has no navmesh"))];
        var res = asked.Select(e.One).ToList(); var doors = scene.DoorsInQuestion.Where(d => d.Bounded).ToList();
        // what a door in question leaves in doubt is asked again with the doors in one position each, and every such room has to give a way. Doors that stand open are doubts and no stops, so
        // they decide nothing in any other answer. Of very many doors the first answer is kept: it is a doubt, and no false way.
        var hang = Enumerable.Range(0, res.Count).Where(i => res[i].State != NpcAccessState.Accessible && res[i].All.Any(r => r.Contact == NpcContactWhy.OpenDoor && doors.Any(d => d.Ref == r.Owner))).ToList();
        if (hang.Count == 0 || doors.Aggregate(1L, (n, d) => Math.Min(n * d.Poses, 1000)) is var ways && ways > MostDoorRooms) return res;
        var each = hang.ToDictionary(i => i, _ => new List<NpcAccessResult>());
        for (int way = 0; way < ways; way++)
        {
            var pick = new Dictionary<FormKey, int>(); int left = way; foreach (var d in doors) { pick[d.Key] = left % d.Poses; left /= d.Poses; }
            var posed = new NpcAccessEvaluator(room, way == 0 ? scene : scene.Standing!(new(pick)), name, every);
            foreach (int i in hang) if (each[i].All(r => r.State == NpcAccessState.Accessible)) each[i].Add(posed.One(asked[i]));
        }
        foreach (int i in hang) res[i] = each[i].FirstOrDefault(r => r.State != NpcAccessState.Accessible) ?? each[i].FirstOrDefault(r => r.ResidentsOnly) ?? each[i][0];
        return res;
    }

    /// <summary>One room asked again and again with solids taken out of it, each time some others. Nothing is read or built anew for it, so it is quick; what stands in the room beside its solids stays as it is.</summary>
    public sealed class Without(NpcRoomInput room)
    {
        readonly AccessScene _scene = room.Scene!; NpcAccessEvaluator? _all;

        /// <summary>The best that can be had of a use with the solids of these objects gone: a change of theirs that is undone leaves no more room than that, and fewer of them gone leave less.</summary>
        /// <param name="clearOnly">Only whether the way is clear is asked: no way round is looked for, and it is said to be there.</param>
        public NpcAccessState Best(NpcInteraction a, IReadOnlySet<int> gone, bool clearOnly)
        {
            var e = _all ??= new(room, _scene.Standing is { } all ? all(new(new Dictionary<FormKey, int>(), Every: true)) : _scene, false); e._clearOnly = clearOnly; var r = e.One(a, gone);
            // a door in question that stands both ways at once may be all that is left in doubt: how it is judged one way at a time is the whole judging's to say, so the best is assumed
            return r.State == NpcAccessState.PotentiallyProblematic && r.All.Any(x => x.Contact == NpcContactWhy.OpenDoor && _scene.DoorsInQuestion.Any(d => d.Bounded && d.Ref == x.Owner)) ? NpcAccessState.Accessible : r.State;
        }
    }

    /// <summary>In how many rooms, each with its doors in other positions, an answer is looked for: four doors of two.</summary>
    const int MostDoorRooms = 16;

    readonly bool _name, _every; bool _clearOnly;
    NpcAccessEvaluator(NpcRoomInput room, AccessScene scene, bool name, bool every = false)
    {
        _name = name; _every = every; _in = room; _scene = scene; _ref = scene.Refs.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First().Index);
        _nav = new(scene.Navmeshes.Select(n => n.Geometry), scene.Navcuts);
    }

    static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);
    static Vector2 D(Vector3 v) => new(v.X, v.Y);

    // ---- who walks, and from where -----------------------------------------------------------------------------------------

    float ScaleOf(NpcInteraction a) => a.Bodies.SelectMany(b => b.Each).Select(b => b is { RaceHeight: { } r, OwnHeight: { } o } ? r * o * b.PlacedScale : 0).Append(_in.Heights?.Greatest?.Height ?? 1).Max();

    /// <summary>The doors people come into the room by. One whose other side stands in this same room brings in nobody: whoever uses it is in the room already.</summary>
    IReadOnlyList<AccessArrival> FromOutside => _fromOutside ??= [.. _in.Arrivals.Where(x => x.FromCell != _scene.Cell.ToString())];
    IReadOnlyList<AccessArrival>? _fromOutside;

    List<NpcStart> Entrances(NpcInteraction a) => [.. FromOutside.Where(x => x.Door != a.Target && !x.PresenceUnresolved).Select(x => new NpcStart(NpcStartKind.Entrance, x.Door, x.Point))];
    List<NpcStart> People(IEnumerable<FormKey> who) => [.. who.Where(_ref.ContainsKey).Select(k => new NpcStart(NpcStartKind.Person, k, V(_scene.Refs[_ref[k]].Position)))];

    /// <summary>The places in the room that links from outside it lead to: one for each part of the navmesh, or each triangle where a link leads one way only.</summary>
    List<NpcStart> LinkedIn()
    {
        var res = new List<NpcStart>(); var seen = new HashSet<(FormKey, int)>();
        foreach (var l in _in.LinksIn?.Links ?? [])
        {
            if (_scene.Navmeshes.FirstOrDefault(n => n.Geometry.FormKey == l.Mesh)?.Geometry is not { } g || l.Triangle < 0 || l.Triangle >= g.Triangles.Count) continue;
            var t = g.Triangles[l.Triangle]; if (NavmeshReach.IsDeleted((ushort)t.Flags) || new[] { t.A, t.B, t.C }.Any(v => v < 0 || v >= g.Vertices.Count)) continue;
            var p = (V(g.Vertices[t.A]) + V(g.Vertices[t.B]) + V(g.Vertices[t.C])) / 3;
            if (_nav.Nearest(p, 1, 1) is { } at && !seen.Add((l.From, _nav.BothWays ? -1 - _nav.PartOf(at.Tri) : at.Tri))) continue;
            res.Add(new(NpcStartKind.Link, l.From, p));
        }
        return res;
    }
    List<NpcStart>? _linkedIn;

    NpcAccessResult One(NpcInteraction a) => One(a, null);
    NpcAccessResult One(NpcInteraction a, IReadOnlySet<int>? gone)
    {
        if (gone is not null) _gaps.Clear();     // it is kept by body, and this one is asked once
        NpcAccessResult None(NpcAccessReason why, string what) => new(a, NpcAccessState.NotAssessed, why, null, []) { Missing = what };
        if (a.PresenceUnread) return None(NpcAccessReason.PresenceUnread, "what switches the object on or off could not be read");
        if (!_ref.TryGetValue(a.Target, out int target)) return None(NpcAccessReason.PresenceUnread, "the object is not in the room as it was read");
        var seat = a.Kind == AccessTargetKind.Furniture ? _scene.Seats.FirstOrDefault(s => s.Ref == target) : null;
        if (a.Kind == AccessTargetKind.Furniture && (seat is null || seat.ForAction(a.Action).Entries.Count == 0)) return None(NpcAccessReason.SeatEntryUnread, "where the furniture is taken from could not be read");
        // no way is looked for to an entry from above, so that no ground was found for one says nothing
        if (seat is not null && seat.ForAction(a.Action).Entries.All(e => (e.Allowed & Level) == 0)) return None(NpcAccessReason.SeatEntryUnread, "it is entered only from above (Up), and how an NPC walks to such an entry was not measured");
        var body = Body(ScaleOf(a)); if (gone is not null) body = body.Without(gone); var goals = Goals(a, target, seat?.ForAction(a.Action), body);

        // a person placed in the room sets out from there and from nowhere else; one from elsewhere comes in by a door or a link
        var visitors = a.Walker == NpcWalkerKind.InRoom ? People(a.Actor is { } who ? [who] : []) : [.. Entrances(a), .. _linkedIn ??= LinkedIn()];
        if (a.Walker == NpcWalkerKind.InRoom && visitors.Count == 0) return None(NpcAccessReason.NoStart, $"the place {a.People.FirstOrDefault() ?? a.Actor?.ToString() ?? "the person"} sets out from is not in the room as it was read");
        var residents = a.Walker == NpcWalkerKind.Anyone ? People(_in.Residents) : [];
        // the doors in that may or may not be there: nobody is walked from them, and they are told beside every answer
        IReadOnlyList<FormKey> outside = a.Walker == NpcWalkerKind.InRoom ? [] : OutUnread, unread = a.Walker == NpcWalkerKind.InRoom ? [] : [.. FromOutside.Where(x => x.Door != a.Target && x.PresenceUnresolved).Select(x => x.Door).Distinct()];
        if (visitors.Count + residents.Count == 0)
            return None(outside.Count > 0 && unread.Count == 0 ? NpcAccessReason.LinksUnread : NpcAccessReason.NoStart, unread.Count > 0 ? "whether the doors into the room are there could not be read"
                : outside.Count > 0 ? $"whether people come in from the navmesh {outside[0]} could not be read"
                : NoWayIn(a)) with { DoorsUnread = unread, LinksUnread = outside };

        var all = visitors.Select(s => From(s, a, target, goals, body)).ToList();
        bool Good(NpcFromStart r) => r.State == NpcAccessState.Accessible;
        bool alone = false, visited = all.Any(Good);
        if ((!visited || _every) && residents.Count > 0)
        {
            var inside = new List<NpcFromStart>(); foreach (var s in residents) { inside.Add(From(s, a, target, goals, body)); if (Good(inside[^1]) && !_every) break; }
            alone = !visited && inside.Any(Good); all.AddRange(inside);
        }
        // the best of what the starts give; one that could not be judged leaves open what is blocked from the others
        int Rank(NpcFromStart r) => r.State switch { NpcAccessState.Accessible => 0, NpcAccessState.PotentiallyProblematic => 1, NpcAccessState.NotAssessed => 2, _ => 3 };
        var by = all.OrderBy(Rank).First();
        // what closes the way is looked for only where the answer is that it is closed
        if (_name && by.State == NpcAccessState.Blocked) { int i = all.IndexOf(by); all[i] = by = From(by.Start, a, target, goals, body, name: true); }
        // a door that may be there may be the one that works
        if (by.State == NpcAccessState.Blocked && unread.Count > 0) return new(a, NpcAccessState.NotAssessed, NpcAccessReason.PresenceUnread, by, all) { Missing = $"whether the door {unread[0]} into the room is there could not be read", DoorsUnread = unread, LinksUnread = outside };
        return new(a, by.State, by.Reason, by, all)
        {
            ResidentsOnly = alone, DoorsUnread = unread, LinksUnread = outside,
            Missing = by.State != NpcAccessState.NotAssessed ? null : by.Reason switch
            {
                NpcAccessReason.StartOffNavmesh => $"no navmesh lies near the start at {_scene.Refs.FirstOrDefault(r => r.Key == by.Start.Of)?.Key.ToString() ?? by.Start.Of.ToString()}",
                NpcAccessReason.LinksUnread => "a link of the navmesh leads to navmesh that could not be read",
                NpcAccessReason.PresenceUnread when by.InQuestion is { } q => q.Said,
                _ => by.Owner >= 0 ? $"the shape of {_scene.Refs[by.Owner].Key} on the way could not be read" : "an input on the way could not be read",
            },
        };
    }

    /// <summary>Why nobody sets out to an object. Of one person sent there from elsewhere it says nothing of who else is in the room; that nobody is there is said only where anybody would do.</summary>
    string NoWayIn(NpcInteraction a)
    {
        string who = a.People.FirstOrDefault() ?? a.Actor?.ToString() ?? "the person sent there"; bool only = FromOutside.Any(x => x.Door == a.Target);
        if (a.Walker == NpcWalkerKind.FromElsewhere) return only ? $"{who} is not in the room when it loads, and this is the only way into it" : $"{who} is not in the room when it loads, and no door or navmesh link leads into it from outside";
        return only ? "this is the only way into the room and it has no eligible residents" : "no door or navmesh link leads into the room from outside and it has no eligible residents";
    }

    // ---- where the object is used from ---------------------------------------------------------------------------------------

    /// <summary>A place the walk may end. <paramref name="Sure"/>: the use from there was measured, or is as good.</summary>
    /// <paramref name="Shut"/>: a solid stands between it and the seat, further out than any seat was taken past one.
    readonly record struct Goal(NpcNavGraph.Place At, bool Sure, Vector3 Marker, bool Shut = false);

    /// <summary>The sides a seat is walked up to from.</summary>
    const AccessEntrySides Level = AccessEntrySides.Front | AccessEntrySides.Behind | AccessEntrySides.Right | AccessEntrySides.Left;

    List<Goal> Goals(NpcInteraction a, int target, AccessSeatFacts? seat, NpcBody body)
    {
        var res = new List<Goal>(); var origin = V(_scene.Refs[target].Position);
        if (a.Kind == AccessTargetKind.LoadDoor && _nav.BeforeDoor(a.Target) is { Count: > 0 } before) return [.. before.Select(t => new Goal(new(t, _nav.Middle(t)), true, origin))];
        if (seat is null)
        {
            // a marker or a door: the nearest navmesh, then places round it
            Around(origin, Enumerable.Range(0, 8).Select(i => new Vector2(MathF.Sin(i * MathF.PI / 4), MathF.Cos(i * MathF.PI / 4))), 0, NpcPhysics.MarkerReach, 250, a.Kind == AccessTargetKind.LoadDoor);
            return res;
        }
        var own = _scene.Collision.Triangles.Where(t => t.Owner == target && !_scene.ExcludesNpc(t)).ToList();
        foreach (var entry in seat.Entries)
        {
            Vector2 front = new(MathF.Sin(entry.Heading), MathF.Cos(entry.Heading)), right = new(front.Y, -front.X);
            var sides = new List<Vector2>();
            if (entry.Allowed.HasFlag(AccessEntrySides.Front)) sides.Add(front);
            if (entry.Allowed.HasFlag(AccessEntrySides.Right)) sides.Add(right);
            if (entry.Allowed.HasFlag(AccessEntrySides.Left)) sides.Add(-right);
            if (entry.Allowed.HasFlag(AccessEntrySides.Behind)) sides.Add(-front);
            foreach (var d in sides)
            {
                // the first place on this side where the body is clear of the seat itself
                float t = 0; var m = entry.Point;
                while (t < 200 && own.Any(x => AccessCollisionIndex.ColumnMeets(m.X + d.X * t, m.Y + d.Y * t, NpcPhysics.Radius, m.Z - 96, m.Z + 96, x))) t += 2;
                Around(m, [d], t + 1, MathF.Max(NpcPhysics.SeatReach, t + 36), MathF.Max(NpcPhysics.SeatRefused, t + 86), false);
            }
        }
        return res;

        void Around(Vector3 m, IEnumerable<Vector2> sides, float first, float reach, float refused, bool door)
        {
            var seen = new List<Goal>(); NpcNavGraph.Place? shut = null;
            void Take(NpcNavGraph.Place at)
            {
                float d = Vector2.Distance(D(at.P), D(m)); if (d >= refused || seen.Any(g => Vector3.DistanceSquared(g.At.P, at.P) < 16)) return;
                bool apart = !door && _between(at.P);
                if (apart && d > NpcPhysics.SeatPastSolid) { shut ??= at; return; }
                seen.Add(new(at, d <= reach + 0.5f && !apart, m));
            }
            bool _between(Vector3 p) => body.Solids.Between(p, m, target) >= 0;
            NpcNavGraph.Place? On(Vector2 p) => _nav.Nearest(new(p, m.Z), 1, 96);
            var dirs = sides.ToList();
            foreach (var d in dirs)
                for (float t = first; t < refused; t += 1)
                    if (On(D(m) + d * t) is { } at && body.Fits(at)) { Take(at); if (seen.Any(g => g.Sure)) break; }
            // navmesh that ends short of the object: its nearest place, on a side the object is taken from
            if (!seen.Any(g => g.Sure))
                foreach (var d in dirs)
                    if (_nav.Nearest(m + new Vector3(d * MathF.Max(first, 1), 0), refused, 96) is { } near && (dirs.Count > 1 || Vector2.Dot(D(near.P - m), d) >= 0.25f * Vector2.Distance(D(near.P), D(m)))) Take(near);
            // nothing a body fits at: the place itself is still what a way is looked for to, so that what covers it is found
            if (seen.Count == 0 && shut is { } closed) seen.Add(new(closed, false, m, true));
            if (seen.Count == 0) foreach (var d in dirs) if (On(D(m) + d * first) is { } at) seen.Add(new(at, true, m));
            res.AddRange(seen);
        }
    }

    // ---- the way ---------------------------------------------------------------------------------------------------------------

    NpcBody Body(float scale)
    {
        float s = MathF.Max(scale, NpcPhysics.HeadScale);   // every body up to the largest measured is asked for the same room
        return _bodies.TryGetValue(s, out var b) ? b : _bodies[s] = new(_nav, new(_scene, s));
    }

    readonly Dictionary<NpcStart, (NpcNavGraph.Place Place, NpcNavGraph.Tree Tree)?> _trees = [];
    (NpcNavGraph.Place Place, NpcNavGraph.Tree Tree)? TreeOf(NpcStart s) => _trees.TryGetValue(s, out var t) ? t
        : _trees[s] = _nav.Nearest(s.Point, 160, 128) is { } p ? (p, _nav.From(p)) : null;

    NpcFromStart From(NpcStart s, NpcInteraction a, int target, List<Goal> goals, NpcBody body, bool name = false)
    {
        NpcWay? walked = null;
        NpcFromStart Say(NpcAccessState state, NpcAccessReason why, int owner = -1, NpcContactWhy contact = NpcContactWhy.None, float length = 0, Vector3? where = null) =>
            new(s, state, why, owner, contact, length, where) { InQuestion = contact == NpcContactWhy.PresenceUnread ? MayBeGone(owner) : null, Way = walked };
        // no ground by the object is so from every start, one that is itself off the navmesh too
        if (goals.Count == 0) return a.Kind == AccessTargetKind.Furniture ? LinksUnread ? Say(NpcAccessState.NotAssessed, NpcAccessReason.LinksUnread) : Say(NpcAccessState.Blocked, NpcAccessReason.OffNavmesh) : Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.LastStretch);
        if (TreeOf(s) is not var (start, tree)) return Say(NpcAccessState.NotAssessed, NpcAccessReason.StartOffNavmesh);
        var open = goals.Where(g => tree.Reaches(g.At.Tri)).OrderBy(g => !g.Sure).ThenBy(g => tree.Distance(g.At.Tri)).ToList();
        if (open.Count == 0) return Apart();

        NpcFromStart? maybe = null; (Hit Hit, float Length)? stopped = null; bool seatFront = a.Kind == AccessTargetKind.Furniture;
        // a door used, or furniture one starts in, is not in one's own way
        int except = a.Kind == AccessTargetKind.LoadDoor ? target : -1;
        foreach (var g in open)
        {
            var way = body.Land(_nav.Taut(tree, g.At), except); Hit? First(IReadOnlyList<Hit> of, NpcRoom room) { foreach (var x in of) if (!body.Slides(way, x, except, room)) return x; return null; }
            var tried = new NpcWay([.. way.Points, g.Marker], body.Solids.Head); walked ??= tried;
            var (hits, doubts) = body.Sweep(way, except);
            // each thing met is slid past or not, by itself; the first that is not stops the way
            if (First(hits, NpcRoom.Contested) is { } h)
            {
                stopped ??= (h, way.Length);
                seatFront &= Vector2.Distance(D(h.At), D(g.Marker)) is var d && d > NpcPhysics.SeatPastSolid - NpcPhysics.Radius && d <= NpcPhysics.SeatLane + NpcPhysics.Radius + NpcBody.Piece && way.Length - h.Along <= NpcPhysics.SeatLane + 2 * NpcPhysics.Radius && Across(g);
                continue;
            }
            if (UnreadOn(way) is int unread and >= 0) { maybe ??= Say(NpcAccessState.NotAssessed, NpcAccessReason.ShapeUnread, unread, length: way.Length); continue; }
            if ((InQuestionOn(way) ?? InQuestionBefore(g.At.P, g.Marker, a.Target)) is { } absent) { maybe ??= Undecided(absent, way.Length); continue; }
            var found = First(doubts, NpcRoom.Clear) is { } u ? Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.UncertainContact, u.Owner, u.Why, way.Length, u.At)
                : Narrow(way) is { } strip ? Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.NarrowNavmesh, length: way.Length, where: strip)
                : g.Shut && a.Kind == AccessTargetKind.Furniture ? SeatShut(g)
                : !g.Sure ? Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.LastStretch, body.Solids.Between(g.At.P, g.Marker, target), length: way.Length, where: g.At.P)
                : body.Solids.MayStandBetween(g.At.P, g.Marker, target) is int doubt and >= 0 ? Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.UncertainContact, doubt, NpcContactWhy.PresenceUnread, way.Length, g.At.P)
                : Say(NpcAccessState.Accessible, NpcAccessReason.Clear, length: way.Length) with { To = g.At.P };
            found = found with { Way = tried };
            if (found.State == NpcAccessState.Accessible) return found;
            if (maybe is null || Order(found) < Order(maybe)) maybe = found;
        }
        if (maybe is not null && (maybe.State != NpcAccessState.Blocked || stopped is null)) return maybe;
        var (on, far) = stopped!.Value;
        if (seatFront) return LinksUnread ? Say(NpcAccessState.NotAssessed, NpcAccessReason.LinksUnread) : Say(NpcAccessState.Blocked, NpcAccessReason.SeatFront, on.Owner, NpcContactWhy.Solid, far, on.At) with { Blocker = Named([on.Owner]) };
        var ends = open.Where(g => !g.Shut).Select(g => g.At).ToList(); if (ends.Count == 0) ends = [.. open.Select(g => g.At)];
        if (_clearOnly || body.Reaches(start, ends)) return Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.WayRound, on.Owner, on.Why, far, on.At);
        if (LinksUnread) return Say(NpcAccessState.NotAssessed, NpcAccessReason.LinksUnread);
        var closing = name ? body.Between(start, ends) : [];
        return Say(NpcAccessState.Blocked, NpcAccessReason.NoWayRound, on.Owner, on.Why, far, on.At) with { Blocker = Named(closing), Closing = closing };

        NpcFromStart Undecided(AccessUndecidedRef of, float length) => Say(NpcAccessState.NotAssessed, NpcAccessReason.PresenceUnread, length: length) with { InQuestion = of };

        // an object is named only where the whole walk, asked again from the start with the object taken away, gets there; a doubt on the rest of the way or a break in the navmesh does not show that
        int? Named(IEnumerable<int> of)
        {
            if (!name) return null; var action = a.Kind == AccessTargetKind.Furniture ? _scene.Seats.First(x => x.Ref == target).ForAction(a.Action) : null;
            foreach (int o in of.Where(o => o >= 0 && o != target).Distinct().Take(6))
            {
                var without = body.Without(o);
                if (From(s, a, target, Goals(a, target, action, without), without) is { State: NpcAccessState.Accessible } or { State: NpcAccessState.PotentiallyProblematic, Reason: NpcAccessReason.WayRound or NpcAccessReason.LastStretch or NpcAccessReason.NarrowNavmesh }) return o;
            }
            return null;
        }

        // whether a solid stands across the line a seat is taken along, as every one tried in the lab did; one beside that line only makes the way longer
        bool Across(Goal g)
        {
            var outward = D(g.At.P - g.Marker); if (outward.LengthSquared() < 1) return true;
            return body.Line(g.At.P, new(D(g.Marker) + Vector2.Normalize(outward) * NpcPhysics.SeatLane, g.At.P.Z), g.At.Tri, target).Room == NpcRoom.Stopped;
        }
        static int Order(NpcFromStart r) => r.State switch { NpcAccessState.PotentiallyProblematic => 0, NpcAccessState.NotAssessed => 1, _ => 2 };
        NpcFromStart SeatShut(Goal g)
        {
            if (LinksUnread) return Say(NpcAccessState.NotAssessed, NpcAccessReason.LinksUnread);
            int by = body.Solids.Between(g.At.P, g.Marker, target);
            return Say(NpcAccessState.Blocked, NpcAccessReason.SeatFront, by, NpcContactWhy.Solid, where: g.At.P) with { Blocker = Named([by]) };
        }

        // no linked navmesh from the start to any place the object is used from
        NpcFromStart Apart()
        {
            if (LinksUnread) return Say(NpcAccessState.NotAssessed, NpcAccessReason.LinksUnread);
            var gap = GapTo(tree, goals[0].At.Tri, body);
            // only a solid in the gap is a stop: how wide a gap is still crossed was not settled
            return gap is { Room: NpcRoom.Stopped } x ? Say(NpcAccessState.Blocked, NpcAccessReason.NoLinkedWay, x.Owner, where: x.At) : Say(NpcAccessState.PotentiallyProblematic, NpcAccessReason.NavmeshGap, where: gap?.At);
        }
    }

    /// <summary>The navmeshes outside the room that its links lead to and that were not read: a way may lead out there and back.</summary>
    IReadOnlyList<FormKey> OutUnread => _outUnread ??= [.. _nav.LinksOut.Where(m => _in.LinksIn?.Read.Contains(m) != true).OrderBy(m => m.ToString(), StringComparer.Ordinal)];
    IReadOnlyList<FormKey>? _outUnread;
    bool LinksUnread => OutUnread.Count > 0 || _nav.LinksBroken > 0 || _scene.NavmeshBorderMismatch.Count > 0;

    readonly Dictionary<(int, int, NpcBody), (Vector3 At, NpcRoom Room, int Owner)?> _gaps = [];

    /// <summary>The nearest open crossing between the navmesh a start reaches and the part an object stands on; where a solid stands in every one, the nearest of them and that solid.</summary>
    (Vector3 At, NpcRoom Room, int Owner)? GapTo(NpcNavGraph.Tree tree, int goal, NpcBody body)
    {
        int part = _nav.PartOf(goal); var key = (_nav.BothWays ? -1 - _nav.PartOf(tree.From.Tri) : tree.From.Tri, part, body); if (_gaps.TryGetValue(key, out var known)) return known;
        List<Vector3> Rim(Func<int, bool> of) => [.. Enumerable.Range(0, _nav.Count).Where(of).SelectMany(t => Enumerable.Range(0, 3).Where(e => _nav.LinkOf(t, e).To < 0).SelectMany(e => new[] { _nav.Corner(t, e), (_nav.Corner(t, e) + _nav.Corner(t, (e + 1) % 3)) / 2 })).Distinct()];
        var mine = Rim(t => _nav.PartOf(t) == part && !tree.Reaches(t)); var theirs = Rim(tree.Reaches);
        // each place of the one rim with the nearest of the other: a long break is as wide at its ends, where the room's own walls stand, as in its middle
        var across = new List<(float D, Vector3 A, Vector3 B)>();
        foreach (var p in mine)
        {
            (float D, Vector3 B)? best = null;
            foreach (var q in theirs)
                if (MathF.Abs(p.Z - q.Z) <= NpcPhysics.SamePlace && Vector2.Distance(D(p), D(q)) is var d && d <= NpcPhysics.Gap && !(best?.D <= d)) best = (d, q);
            if (best is var (near, to)) across.Add((near, p, to));
        }
        (Vector3 At, NpcRoom Room, int Owner)? shut = null;
        foreach (var (_, a, b) in across.OrderBy(x => x.D))
        {
            var c = body.Line(b, a, -1, -1); var met = ((a + b) / 2, c.Room, c.Owner);
            if (c.Room != NpcRoom.Stopped) return _gaps[key] = met;
            shut ??= met;
        }
        return _gaps[key] = shut;
    }

    /// <summary>Whether a body on the way comes to an upright box.</summary>
    static bool Meets(NpcNavGraph.Route way, Vector3 min, Vector3 max)
    {
        for (int i = 0; i + 1 < way.Points.Count; i++)
            for (float t = 0; t <= 1; t += MathF.Min(1, 16 / MathF.Max(16, Vector3.Distance(way.Points[i], way.Points[i + 1]))))
                if (Vector3.Lerp(way.Points[i], way.Points[i + 1], t) is var p && p.X > min.X - NpcPhysics.Radius && p.X < max.X + NpcPhysics.Radius && p.Y > min.Y - NpcPhysics.Radius && p.Y < max.Y + NpcPhysics.Radius && p.Z + NpcPhysics.HeadPass > min.Z && p.Z + NpcPhysics.Step < max.Z) return true;
        return false;
    }

    /// <summary>What is not known of an object that stands in the room by its own record and hangs on a switch that could not be read; null: it is known to be there.</summary>
    AccessUndecidedRef? MayBeGone(int owner) => owner >= 0 && !_scene.Refs[owner].PresenceSettled ? _scene.Undecided.FirstOrDefault(u => u.Key == _scene.Refs[owner].Key) : null;

    /// <summary>The first object on a way that was left out and may be there after all.</summary>
    AccessUndecidedRef? InQuestionOn(NpcNavGraph.Route way) => LeftOut.FirstOrDefault(u => Meets(way, new(u.Room.Min.X, u.Room.Min.Y, u.Room.Min.Z), new(u.Room.Max.X, u.Room.Max.Y, u.Room.Max.Z)));
    IReadOnlyList<AccessUndecidedRef> LeftOut => _absent ??= [.. _scene.Undecided.Where(u => u.Role is AccessRefRole.Solid or AccessRefRole.BoxMarker or AccessRefRole.Door or AccessRefRole.Furniture && _scene.Refs.All(r => r.Key != u.Key))];
    IReadOnlyList<AccessUndecidedRef>? _absent;

    /// <summary>The first object left out that may stand, higher than a table, between where a walk ends and what is used from there: <see cref="NpcObstacles.Between"/> for what may be there after all.</summary>
    AccessUndecidedRef? InQuestionBefore(Vector3 from, Vector3 to, FormKey target)
    {
        if (LeftOut.Count == 0) return null; var (low, high) = NpcObstacles.AboveATable(from, to);
        return LeftOut.FirstOrDefault(u => u.Key != target && u.Room.Max.Z >= low && u.Room.Min.Z <= high && Enumerable.Range(0, 33).Any(i => Vector3.Lerp(from, to, i / 32f) is var p && p.X >= u.Room.Min.X - 1 && p.X <= u.Room.Max.X + 1 && p.Y >= u.Room.Min.Y - 1 && p.Y <= u.Room.Max.Y + 1));
    }

    /// <summary>The first shape on a way that could not be read (-1: none).</summary>
    int UnreadOn(NpcNavGraph.Route way)
    {
        foreach (var (at, min, max) in _unread ??= [.. _scene.Unread.Select(Room)]) if (Meets(way, min, max)) return at;
        return -1;

        // the size a record gives is the object's own, before it is placed
        (int, Vector3, Vector3) Room(AccessUnreadShape u)
        {
            var r = _scene.Refs[u.Ref]; var at = V(r.Position); if (u.KnownBounds is not { } k) return (u.Ref, at - new Vector3(64), at + new Vector3(64));
            var w = SpatialOverlap.ToWorld(k, r.Position, r.Rotation, r.Scale); return (u.Ref, new(w.Min.X, w.Min.Y, w.Min.Z), new(w.Max.X, w.Max.Y, w.Max.Z));
        }
    }
    IReadOnlyList<(int Ref, Vector3 Min, Vector3 Max)>? _unread;

    /// <summary>Where a way runs along a strip of navmesh too narrow for too long; null: nowhere.</summary>
    Vector3? Narrow(NpcNavGraph.Route way)
    {
        float run = 0;
        for (int i = 0; i + 1 < way.Points.Count; i++)
        {
            Vector2 a = D(way.Points[i]), d = D(way.Points[i + 1]) - a; float len = d.Length(); if (way.Drops[i] || len < 1e-3f) continue;
            d /= len; Vector2 side = new(-d.Y, d.X); int n = Math.Max(1, (int)(len / 32));
            for (int k = 0; k < n; k++)
            {
                var p = new NpcNavGraph.Place(way.Tris[i], Vector3.Lerp(way.Points[i], way.Points[i + 1], (k + 0.5f) / n)); float w = 0;
                foreach (int s in new[] { 1, -1 }) w += Vector2.Distance(D(_nav.Straight(p, D(p.P) + side * s * NpcPhysics.NarrowNavmesh).End.P), D(p.P));
                run = w < NpcPhysics.NarrowNavmesh ? run + len / n : 0; if (run >= NpcPhysics.NarrowFor) return p.P;
            }
        }
        return null;
    }
}

/// <summary>What stands on a way: which object, where, and how far along.</summary>
/// <param name="Drop">It is met on the way down from a ledge: there is no line beside that one to slide to.</param>
public readonly record struct Hit(int Owner, NpcContactWhy Why, Vector3 At, float Along, float Until, bool Drop = false);

/// <summary>One size of body in one room: what it meets on a way, and the ground it can stand on.</summary>
sealed class NpcBody(NpcNavGraph nav, NpcObstacles solids)
{
    internal const float Piece = 12;
    public NpcObstacles Solids => solids;
    readonly Dictionary<int, NpcBody> _without = [];
    /// <summary>The same body in the room with one object taken away.</summary>
    public NpcBody Without(int owner) => _without.TryGetValue(owner, out var b) ? b : _without[owner] = new(nav, solids.Without(owner));
    /// <summary>The same with several, not kept.</summary>
    public NpcBody Without(IReadOnlySet<int> owners) => new(nav, solids.Without(owners));
    static Vector2 D(Vector3 v) => new(v.X, v.Y);

    float Top(int tri, Vector3 p, Vector3 q) => tri < 0 ? p.Z : nav.TopOf(tri, (p + q) / 2, NpcPhysics.Radius + Vector3.Distance(p, q) / 2);

    public bool Fits(NpcNavGraph.Place p) => solids.At(p.P, p.P, nav.TopOf(p.Tri, p.P, NpcPhysics.Radius), NpcPhysics.Radius).Room != NpcRoom.Stopped;

    /// <summary>What a body meets on a straight line; the worst of it. <paramref name="tri"/>: the triangle it starts on (-1: it leaves the navmesh).</summary>
    public NpcContact Line(Vector3 a, Vector3 b, int tri, int except)
    {
        var worst = new NpcContact(NpcRoom.Clear, -1, NpcContactWhy.None); int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(a, b) / Piece));
        for (int i = 0; i < n; i++)
        {
            Vector3 p = Vector3.Lerp(a, b, (float)i / n), q = Vector3.Lerp(a, b, (i + 1f) / n); var c = solids.At(p, q, Top(tri, p, q), NpcPhysics.Radius, except);
            if (c.Room == NpcRoom.Stopped) return c; if (c.Room > worst.Room) worst = c;
        }
        return worst;
    }

    /// <summary>A way whose drops come down where a body has room to, which may be a little further out than the navmesh's own nearest place.</summary>
    public NpcNavGraph.Route Land(NpcNavGraph.Route way, int except)
    {
        if (!way.Drops.Contains(true)) return way; var points = way.Points.ToList(); var tris = way.Tris.ToList(); var drops = way.Drops.ToList();
        for (int i = 0; i < drops.Count; i++)
        {
            if (!drops[i] || i + 2 >= points.Count || drops[i + 1]) continue;
            var to = solids.Landing(nav, points[i], tris[i], except).To; if (Vector2.Distance(D(to.P), D(points[i + 1])) < 1) continue;
            // on from there to where the way is well clear of the ledge, and not back to it first
            int j = i + 2; while (j + 1 < points.Count && !drops[j] && Vector2.Distance(D(points[j]), D(points[i + 1])) < 3 * NpcPhysics.Radius) j++;
            var legs = new List<(Vector3 P, int Tri)>(); if (nav.Straight(to, D(points[j]), legs) is not { Arrived: true, End: var end }) continue;
            legs.Add((points[j], end.Tri)); points[i + 1] = to.P; points.RemoveRange(i + 2, j - i - 1); points.InsertRange(i + 2, legs.Select(l => l.P));
            tris.RemoveRange(i + 1, j - i - 1); tris.InsertRange(i + 1, legs.Select(l => l.Tri)); drops.RemoveRange(i + 1, j - i - 1); drops.InsertRange(i + 1, legs.Select(_ => false));
        }
        return new(points, tris, drops);
    }

    /// <summary>The solids a way meets, and the things whose effect is not settled, each meeting by itself with how far it lasts.</summary>
    public (IReadOnlyList<Hit> Stops, IReadOnlyList<Hit> Doubts) Sweep(NpcNavGraph.Route way, int except)
    {
        float along = 0; List<Hit> stops = [], doubts = [];
        // what a person starts inside of, a chair or a door frame, is not in the way of leaving it
        var inside = new HashSet<int>(); var p0 = way.Points[0];
        for (int k = 0; k < 4 && solids.At(p0, p0, p0.Z, NpcPhysics.Radius, except, inside.Contains) is { Room: not NpcRoom.Clear } c0; k++) inside.Add(c0.Owner);
        for (int i = 0; i + 1 < way.Points.Count; i++)
        {
            Vector3 a = way.Points[i], b = way.Points[i + 1]; float len = Vector3.Distance(a, b);
            if (way.Drops[i])
            {
                var c = solids.Drop(nav, a, new(i + 1 < way.Tris.Count && !way.Drops[i + 1] ? way.Tris[i + 1] : way.Tris[i], b), except, along < 72 && inside.Count > 0 ? inside.Contains : null);
                if (c.Room != NpcRoom.Clear) (c.Room == NpcRoom.Stopped ? stops : doubts).Add(new(c.Owner, c.Why, a, along, along + len, Drop: true));
                along += len; continue;
            }
            int n = Math.Max(1, (int)MathF.Ceiling(len / Piece)); 
            for (int k = 0; k < n; k++)
            {
                Vector3 p = Vector3.Lerp(a, b, (float)k / n), q = Vector3.Lerp(a, b, (k + 1f) / n);
                var c = solids.At(p, q, Top(way.Tris[i], p, q), NpcPhysics.Radius, except, along < 72 && inside.Count > 0 ? inside.Contains : null);
                if (c.Room != NpcRoom.Clear)
                {
                    var hits = c.Room == NpcRoom.Stopped ? stops : doubts;
                    if (hits.Count > 0 && !hits[^1].Drop && along - hits[^1].Until <= 2 * Piece) hits[^1] = hits[^1] with { Until = along + len / n }; else hits.Add(new(c.Owner, c.Why, p, along, along + len / n));
                }
                along += len / n;
            }
        }
        return (stops, doubts);
    }

    /// <summary>Whether a body slides past what it meets: over the whole of the meeting there is room a little to one side of the line, on the navmesh. <paramref name="room"/>: the worst that may be met there.</summary>
    public bool Slides(NpcNavGraph.Route way, Hit hit, int except, NpcRoom room)
    {
        if (hit.Drop || hit.Until - hit.Along > 256) return false;
        var on = new List<(NpcNavGraph.Place P, Vector2 Side)>(); float along = 0, from = hit.Along - 48, to = hit.Until + 48;
        for (int i = 0; i + 1 < way.Points.Count; i++)
        {
            Vector3 a = way.Points[i], b = way.Points[i + 1]; float len = Vector3.Distance(a, b); var d = D(b - a); int n = Math.Max(1, (int)MathF.Ceiling(len / Piece));
            if (d.LengthSquared() > 1e-4f && !way.Drops[i]) for (int k = 0; k < n; k++) if (along + len * k / n is var s && s >= from && s <= to) on.Add((new(way.Tris[i], Vector3.Lerp(a, b, (float)k / n)), Vector2.Normalize(new(-d.Y, d.X))));
            along += len;
        }
        foreach (int side in new[] { 1, -1 })
            foreach (float off in new[] { NpcPhysics.Slide / 3, NpcPhysics.Slide * 2 / 3, NpcPhysics.Slide })
            {
                var line = new List<NpcNavGraph.Place>();
                foreach (var (p, v) in on) { if (nav.Straight(p, D(p.P) + v * side * off) is not { Arrived: true, End: var e }) break; line.Add(e); }
                if (line.Count == on.Count && line.Count > 1 && Enumerable.Range(0, line.Count - 1).All(i => Vector3.Distance(line[i].P, line[i + 1].P) < 60 && Line(line[i].P, line[i + 1].P, line[i].Tri, except).Room <= room)) return true;
            }
        return false;
    }

    // ---- the search round what stands on a way ------------------------------------------------------------------------------

    readonly Dictionary<Vector3, NpcCarvedGround> _ground = []; NpcCarvedGround? _plain;

    NpcCarvedGround GroundOf(NpcNavGraph.Place start)
    {
        // what a person starts inside of is not in the way of leaving it
        var inside = new HashSet<int>();
        for (int k = 0; k < 4 && solids.At(start.P, start.P, nav.TopOf(start.Tri, start.P, NpcPhysics.Radius), NpcPhysics.Radius, -1, inside.Contains) is { Room: NpcRoom.Stopped } c; k++) inside.Add(c.Owner);
        if (inside.Count == 0) return _plain ??= new(nav, solids, inside, start.P);
        return _ground.TryGetValue(start.P, out var g) ? g : _ground[start.P] = new(nav, solids, inside, start.P);
    }

    /// <summary>Whether a body gets from one place to any of others over navmesh with room for it, by any way.</summary>
    public bool Reaches(NpcNavGraph.Place start, IReadOnlyList<NpcNavGraph.Place> goals) => GroundOf(start).Reaches(start, goals);

    /// <summary>The objects one of which, taken away alone, might open a way where there is none.</summary>
    public IReadOnlyList<int> Between(NpcNavGraph.Place start, IReadOnlyList<NpcNavGraph.Place> goals) => GroundOf(start).Between(start, goals);
}
