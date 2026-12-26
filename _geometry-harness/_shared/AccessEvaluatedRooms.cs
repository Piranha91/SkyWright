using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// THE ROOMS AN EVALUATION PUTS IN QUESTION (plan 10R.3, 12.1, 13.136, 13.140), from its own two setups and from nothing else: the
// closure of the rooms that differ, and, of those, the rooms whose NPC uses the changes can reach.
//
// Why an NPC use's answer can differ between two setups (NpcAccessCheck reads nothing else): the target's own room differs; the
// places NPCs come into it differ (a load door's arrival, whose record stands on the other side of the door); or, for a use
// named for one actor, a room on a way from that actor to the target differs. A room behind a door of a changed room with none
// of these is in the closure for the player alone (the player may lose the door), so the NPC check does not pay for it.

/// <summary>Why a room of the closure is judged by the NPC check, or is not.</summary>
public enum AccessNpcRoomReason
{
    /// <summary>The room itself differs between the setups.</summary>
    Differs,
    /// <summary>A door brings NPCs into the room at another place, or from another room, in one of the setups.</summary>
    ArrivalsDiffer,
    /// <summary>A use in the room is named for an actor, and a room on a way from the actor to it differs.</summary>
    OnANamedWay,
    /// <summary>A named actor's ways to a use in the room are too many to follow, so the room is judged.</summary>
    WaysNotAllFollowed,
    /// <summary>Not judged: the room differs only in replaced models, and none of them differs where an NPC walks (AccessRoomScreen).</summary>
    ScreenedOut,
    /// <summary>Not judged: nothing an NPC use of the room is measured from differs; the room is in question for the player only.</summary>
    PlayerOnly,
}

public sealed record AccessEvaluatedRooms
{
    public required int RoomsInOrder { get; init; }
    /// <summary>Rooms both setups were viewed and compared in (the rest cannot differ: AccessArmDifferences.MayDiffer).</summary>
    public required int RoomsCompared { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<AccessDifferingUnit>> Differing { get; init; }
    public required IReadOnlyList<AccessDoorEdge> EdgesPrevious { get; init; }
    public required IReadOnlyList<AccessDoorEdge> EdgesCandidate { get; init; }
    public IReadOnlyList<AccessDoorEdge> Edges => [.. EdgesPrevious, .. EdgesCandidate];
    public required int WindowSquares { get; init; }
    /// <summary>The window squares that differ outdoors, with how many differences each holds.</summary>
    public required IReadOnlyDictionary<(FormKey World, int X, int Y), int> Squares { get; init; }
    public required int TerrainSquares { get; init; }
    public required AccessClosure Closure { get; init; }
    /// <summary>Why the NPC check judges each room of the closure, or does not.</summary>
    public required IReadOnlyDictionary<string, AccessNpcRoomReason> Npc { get; init; }
    /// <summary>The rooms the screen left out, with why; and, for the rooms that differ and are judged, why it kept them.</summary>
    public required IReadOnlyDictionary<string, string> Screened { get; init; }
    public required IReadOnlyDictionary<string, string> Kept { get; init; }
    /// <summary>For a room with uses named for actors: the rooms on the ways to them, which the check reads.</summary>
    public required IReadOnlyDictionary<string, IReadOnlySet<string>> Ways { get; init; }
    public required IReadOnlyDictionary<string, double> Seconds { get; init; }

    /// <summary>The rooms the NPC check judges.</summary>
    public IReadOnlySet<string> NpcRooms => Npc.Where(p => p.Value is not (AccessNpcRoomReason.PlayerOnly or AccessNpcRoomReason.ScreenedOut)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>The rooms the NPC check may read: the rooms in <paramref name="judged"/> and those on the ways to their named uses.</summary>
    public IReadOnlySet<string> Readable(IEnumerable<string> judged)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in judged) { res.Add(r); if (Ways.TryGetValue(r, out var w)) res.UnionWith(w); }
        return res;
    }

    /// <summary>A selected location: a room the selected mods change by a record of their own, or by a replaced model placed in it;
    /// and an outdoor square of a door window that differs.</summary>
    public int ChangedLocations => Differing.Count + Squares.Count;

    /// <param name="depth">The closure's door depth (10R.3), and the doors the NPC check follows an actor through
    /// (AccessLimits.DoorFollowDepth); what lies past it is left open by the check with its reason, never cleared.</param>
    /// <param name="screen">Leaves rooms that differ only in replaced models out of the NPC check (null: every differing room is judged).</param>
    /// <param name="differing">The differing rooms when the caller compared them itself (null: compare here).</param>
    public static AccessEvaluatedRooms Of(AccessArmDifferences d, int depth = 4, int windowRadius = 1,
                                          IReadOnlyDictionary<string, IReadOnlyList<AccessDifferingUnit>>? differing = null,
                                          AccessRoomScreen? screen = null)
    {
        var secs = new Dictionary<string, double>(); var t = Stopwatch.StartNew();
        void Lap(string what) { secs[what] = t.Elapsed.TotalSeconds; t.Restart(); }
        AccessOrderRead a = d.Previous.Read, b = d.Candidate.Read;
        var rooms = d.Rooms();
        int compared = rooms.Count;
        var screened = new Dictionary<string, string>(StringComparer.Ordinal); var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        if (differing is null)
        {
            var found = new Dictionary<string, IReadOnlyList<AccessDifferingUnit>>(StringComparer.Ordinal);
            compared = 0;
            foreach (var cell in rooms)
            {
                if (!d.MayDiffer(cell)) continue;
                compared++;
                var va = a.ViewOf(cell, a.Combined, matchLinks: false); var vb = b.ViewOf(cell, b.Combined, matchLinks: false);
                var units = d.Differing(va, vb, d.Models.AccessIds);
                if (units.Count == 0) continue;
                found[cell.ToString()] = units;
                if (screen is null) continue;
                if (screen.Out(cell, units, va, vb, out string why) is { } gone) screened[cell.ToString()] = gone; else kept[cell.ToString()] = why;
            }
            differing = found;
        }
        Lap("rooms compared");

        static IEnumerable<AccessOrderRead.View> Doors(AccessOrderRead r) => r.Cells.Select(c => r.ViewOf(c, r.Combined, only: x => x.Teleport is not null)).Where(v => v.Refs.Count > 0);
        var viewsA = Doors(a).ToList(); var viewsB = Doors(b).ToList();
        var edgesA = AccessDoorGraph.Of(a, viewsA, d.Previous.Id); var edgesB = AccessDoorGraph.Of(b, viewsB, d.Candidate.Id);
        var edges = edgesA.Concat(edgesB).ToList();
        Lap("load doors");
        var squares = new HashSet<(FormKey World, int X, int Y)>();
        foreach (var e in edges.Where(e => e.From == AccessDoorEdge.Outside && e.World is not null))
            squares.UnionWith(AccessMeasuredSet.Window(e.World!.Value, e.Grid!.Value, windowRadius));
        var outdoors = d.Outdoors(squares, out int terrain);
        Lap("outdoors compared");

        var paths = NamedPaths(d.Previous).Concat(NamedPaths(d.Candidate)).Select(p => p.Path).Distinct().ToList();
        var closure = AccessMeasuredSet.CloseFull(differing.Keys, outdoors.Keys.ToHashSet(), edges, paths, depth, windowRadius);

        // the NPC rooms: a named walk may leave a room for outdoors and come in again by another door, which the check weighs with
        // its own door limit on each side of the outdoors, so the ways searched here are as long as both sides and the way out
        var arrivals = ArrivalTokens(a, viewsA); var arrivalsB = ArrivalTokens(b, viewsB);
        bool ArrivalsDiffer(string c) => !(arrivals.GetValueOrDefault(c) ?? []).SetEquals(arrivalsB.GetValueOrDefault(c) ?? []);
        // a room screened out gives every walk through it what it gave before, so it is no reason to judge a named use beyond it
        var changed = differing.Keys.Where(c => !screened.ContainsKey(c)).ToHashSet(StringComparer.Ordinal);
        foreach (var c in arrivals.Keys.Union(arrivalsB.Keys)) if (ArrivalsDiffer(c)) changed.Add(c);
        var links = edges.Select(e => (e.From, e.To)).Distinct().ToList();
        var fwd = links.GroupBy(l => l.From).ToDictionary(g => g.Key, g => g.Select(l => l.To).Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var rev = links.GroupBy(l => l.To).ToDictionary(g => g.Key, g => g.Select(l => l.From).Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var round = AccessMeasuredSet.RoundWays(edges);
        var ways = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var npc = new Dictionary<string, AccessNpcRoomReason>(StringComparer.Ordinal);
        foreach (var c in changed) npc[c] = differing.ContainsKey(c) ? AccessNpcRoomReason.Differs : AccessNpcRoomReason.ArrivalsDiffer;
        // an NPC with another body than before is measured differently in the room it uses, and changes no walk of another NPC through it
        foreach (var c in b.RoomsWhereBodiesDiffer(a)) npc[c.ToString()] = AccessNpcRoomReason.Differs;
        foreach (var g in paths.GroupBy(p => p.TargetCell, StringComparer.Ordinal))
        {
            var on = new HashSet<string>(StringComparer.Ordinal);
            bool cutAny = false;
            foreach (var p in g)
            {
                on.UnionWith(AccessMeasuredSet.OnSimpleWalks(fwd, rev, p.ActorPlace, p.TargetCell, 2 * depth + 1, out bool cut).Keys);
                if (!cut) continue;
                // too many ways to list: every place both reachable from the actor and leading to the target
                cutAny = true;
                var back = AccessMeasuredSet.Bounded(rev, p.TargetCell, 2 * depth + 1);
                on.UnionWith(AccessMeasuredSet.Bounded(fwd, p.ActorPlace, 2 * depth + 1).Keys.Where(back.ContainsKey));
            }
            // a walk may leave a room it is in by one door and come back into another part of it by a second: the rooms of such a round
            // way are on the way too, from the actor's own room, from the target's and from every room between
            foreach (var p in g)
            {
                var there = AccessMeasuredSet.Bounded(fwd, p.ActorPlace, 2 * depth + 1); var home = AccessMeasuredSet.Bounded(rev, p.TargetCell, 2 * depth + 1);
                if (!there.ContainsKey(p.TargetCell)) continue;
                var todo = new Queue<string>(on.Append(p.ActorPlace).Append(p.TargetCell).Where(r => r != AccessDoorEdge.Outside));
                var done = new HashSet<string>(StringComparer.Ordinal);
                while (todo.TryDequeue(out var r))
                    if (done.Add(r))
                        foreach (var x in round.GetValueOrDefault(r) ?? [])
                            if (there.TryGetValue(x, out int out_) && home.TryGetValue(x, out int back) && out_ + back <= 2 * depth + 1) { on.Add(x); todo.Enqueue(x); }
            }
            on.Remove(AccessDoorEdge.Outside); on.Remove(g.Key);
            ways[g.Key] = on;
            if (npc.ContainsKey(g.Key)) continue;
            if (on.Overlaps(changed)) npc[g.Key] = AccessNpcRoomReason.OnANamedWay;
            else if (cutAny) npc[g.Key] = AccessNpcRoomReason.WaysNotAllFollowed;
        }
        foreach (var c in closure.Cells.Keys) npc.TryAdd(c, screened.ContainsKey(c) ? AccessNpcRoomReason.ScreenedOut : AccessNpcRoomReason.PlayerOnly);
        Lap("closure and named ways");
        return new AccessEvaluatedRooms
        {
            RoomsInOrder = rooms.Count, RoomsCompared = compared, Differing = differing, EdgesPrevious = edgesA, EdgesCandidate = edgesB,
            WindowSquares = squares.Count, Squares = outdoors, TerrainSquares = terrain, Closure = closure, Npc = npc, Ways = ways, Screened = screened, Kept = kept, Seconds = secs,
        };
    }

    /// <summary>Every use a setup names for an actor placed somewhere, whose target stands indoors: the actor, and the way from its
    /// place to the target's room.</summary>
    public static IEnumerable<(FormKey Actor, AccessNamedPath Path)> NamedPaths(AccessArmSide s)
    {
        foreach (var (target, list) in s.Named)
        {
            if (s.Read.LastOf(target) is not { Interior: true } at) continue;
            foreach (var n in list)
                if (n.Actor is { } actor && n.ActorCell is { } ac)
                    yield return (actor, new AccessNamedPath(n.ActorInterior ? ac.ToString() : AccessDoorEdge.Outside, at.Cell.ToString()));
        }
    }

    /// <summary>Per room, where each load door brings an NPC into it: the door, the point, and the room or outdoors it leads from.</summary>
    static Dictionary<string, HashSet<string>> ArrivalTokens(AccessOrderRead r, IEnumerable<AccessOrderRead.View> doors)
    {
        var res = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Add(FormKey door, Vec3 at, string from, EnableResolution presence)
        {
            if (!AccessDoorGraph.MayBeThere(presence)) return;
            if (r.LastOf(door) is not { Interior: true } l) return;
            string into = l.Cell.ToString();
            (res.TryGetValue(into, out var s) ? s : res[into] = new(StringComparer.Ordinal)).Add(FormattableString.Invariant($"{door} at {at.X:R},{at.Y:R},{at.Z:R} from {from}") + (presence.Resolved ? "" : ", whether the door is there not read"));
        }
        foreach (var v in doors) foreach (var x in v.Refs) if (x.Ref.Teleport is { } tp) Add(tp.Door, tp.Arrival, v.Cell.ToString(), x.Presence);
        foreach (var (k, (_, _, x)) in r.ExteriorRefs) if (x?.Teleport is { } tp) Add(tp.Door, tp.Arrival, AccessDoorEdge.Outside, r.PresenceOf(k));
        return res;
    }
}
