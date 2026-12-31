using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC ACCESS CHECK OVER SETUPS (rescue plan 2026-12-30, section 3 E). Each room of the finished setup is judged once (NpcAccessEvaluator); that is the state a use is saved with. Only a use that is not clear is
// judged in the earlier setup too, and only then is it asked which change, undone, gives the way back. A loss needs a way that is clear in the earlier setup and Blocked now; a doubtful way is never one.

/// <summary>One room of one setup, judged once for all that is asked of it.</summary>
sealed class NpcRoomNow
{
    readonly IAccessArmView _view; readonly string _cell; readonly IReadOnlyList<FormKey> _people; readonly bool _name, _every; NpcRoomInput? _input;
    readonly NpcRoomNow? _doorsOf, _linksOf;
    readonly Dictionary<string, NpcAccessResult> _known = new(StringComparer.Ordinal);
    public IReadOnlyList<NpcInteraction> Asked { get; }
    public IReadOnlyList<NpcLeftOut> Out { get; }
    public AccessScene? Scene => Input.Scene;
    /// <summary>What the room is judged from, read when it is first asked for: a room the scan stops before is only listed.</summary>
    NpcRoomInput Input => _input ??= new(_view.Scene(_cell), _view.Scene(_cell) is null ? $"{_view.Place(_cell)} could not be read" : null, _doorsOf?.Input.Arrivals ?? _view.Arrivals(_cell), _people, _view.PlayableHeights) { LinksIn = _linksOf is { } l ? l.Input.LinksIn : _view.LinksInto(_cell) };
    public void Read() => _ = Input;
    /// <summary>The room asked with solids taken out of it.</summary>
    public NpcAccessEvaluator.Without Without => _without ??= new(Input);
    NpcAccessEvaluator.Without? _without;
    /// <summary>What the doors and links into it, the solids and the navmesh do not show: the objects that other objects of the room hang on as their switch.</summary>
    public IReadOnlySet<FormKey> Switches => _switches ??= Scene!.Refs.Select(r => _view.EnableOf(r.Key)?.Parent).OfType<FormKey>().ToHashSet();
    IReadOnlySet<FormKey>? _switches;
    /// <summary>Lets go of what was worked out for <see cref="Without"/>.</summary>
    public void Forget() => _without = null;

    /// <summary>The objects whose solids are all that undoing a change can take out of the way, so that with them gone the use is at least as good as with it undone. Null: it does something else too (a navmesh, a load door, a switch,
    /// the object used, where a walk starts), or what it changes is not in the room as it was read.</summary>
    public IReadOnlySet<int>? OnlySolids(RepairUnit u, FormKey target, IReadOnlySet<FormKey> starts)
    {
        if (u.Kind == RepairUnitKind.NavmeshRecord || u.Undo == UndoKind.ReferenceRestored) return null;
        var of = Scene!.Refs.Where(r => u.Kind switch
        {
            RepairUnitKind.PlacedReference or RepairUnitKind.BaseRecord => (u.Kind == RepairUnitKind.PlacedReference ? r.Key : r.Base)?.ToString() == u.FormKey,
            _ => r.ModelPath is { } model && r.Provider is { } mod && RepairUnit.MeshFile(mod, model).Identity == u.Identity,
        }).ToList();
        var cuts = Scene.Navcuts.Select(c => c.Ref).ToHashSet(); var unread = Scene.Unread.Select(x => x.Ref).ToHashSet();
        return of.Count == 0 || of.Any(r => r.Key == target || starts.Contains(r.Key) || r.Role == AccessRefRole.LoadDoor || !r.PresenceSettled || cuts.Contains(r.Index) || unread.Contains(r.Index) || Switches.Contains(r.Key))
            ? null : of.Select(r => r.Index).ToHashSet();
    }

    /// <summary>The room's navmesh as it is walked, for a question the evaluator does not answer; null where the room was not read.</summary>
    public NpcNavGraph? Graph => _graph ??= Scene is { } s ? new(s.Navmeshes.Select(n => n.Geometry), s.Navcuts) : null;
    NpcNavGraph? _graph;
    /// <summary>The room's own row of each object and action, which carries whom the records send there.</summary>
    public IReadOnlyDictionary<(FormKey Target, string Action), AccessCandidateUse> Rows { get; }

    /// <summary><paramref name="name"/>: say too which object closes a way. That walks the room again without each, so a room asked only how a use stands goes without it.</summary>
    /// <param name="listed">The room is one the scan judges, so its uses are those the view lists for judging; else the records are asked whatever rooms are judged.</param>
    /// <param name="doorsOf">The same room of a setup with the very same doors into it: which those are is not worked out over the whole load order again. <paramref name="linksOf"/>: the same of the navmesh links into it.</param>
    /// <param name="every">Every start is walked, also where one already gets there: the search for a change asks for all their ways.</param>
    public NpcRoomNow(IAccessArmView view, string cell, bool name = true, bool listed = false, NpcRoomNow? doorsOf = null, NpcRoomNow? linksOf = null, bool every = false)
    {
        (_doorsOf, _linksOf, _every) = (doorsOf, linksOf, every);
        _view = view; _cell = cell; _name = name; var uses = (listed ? view.Uses(cell) : view.UsesOf(cell)).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).ToList(); var room = uses.Where(u => AccessActors.IsToken(u.Use.ActorOrClass)).ToList();
        // an object listed only for one actor has no row of the room: it is given one, so that nothing asked is left out unsaid
        foreach (var g in uses.GroupBy(u => (u.Use.Target, u.Use.Action)).Where(g => !g.Any(u => AccessActors.IsToken(u.Use.ActorOrClass))))
            room.Add(g.First() with { Use = g.First().Use with { ActorOrClass = AccessActors.NpcsInRoom, OriginOrPackage = null } });
        (Asked, Out) = NpcInteractions.Of(cell, uses.Concat(room.Except(uses)), new(view.AtLoad, view.IsPlaceMarker));
        Rows = room.GroupBy(u => (FormKey.Factory(u.Use.Target), u.Use.Action)).ToDictionary(g => g.Key, g => g.First());
        _people = [.. room.SelectMany(u => u.Actors ?? []).Where(a => a is { Tie: AccessActorTie.Placed, StartsDead: false, NotAPerson: null, Faction: false }).Select(a => a.Actor).Distinct()];
    }

    /// <summary>The answers for some of the room's interactions; what was asked before is not judged again.</summary>
    public IReadOnlyList<NpcAccessResult> Judge(IReadOnlyList<NpcInteraction> asked)
    {
        var fresh = asked.Where(a => !_known.ContainsKey(a.Key)).ToList();
        if (fresh.Count > 0) foreach (var r in NpcAccessEvaluator.Room(Input, fresh, _name, _every)) _known[r.Asked.Key] = r;
        return [.. asked.Select(a => _known[a.Key])];
    }

    public NpcAccessNow Now(NpcAccessResult r) => NpcAccessNow.Of(r, Scene, _view.Name);
}

/// <summary>The changes between two setups of one room that a modder could undo and that can bear on one way through it, the likeliest first.</summary>
static class NpcRoomChanges
{
    /// <summary>A placed object bears on a way when it is the object used, stands on the way, is where the walk starts, is a door or cuts the navmesh, when a solid of it reaches into the way a body walks now or walked before,
    /// or when one of these hangs on it as its switch. Whatever else is placed stops nobody there: the walk is over navmesh, and an object can only stand in it. Every change of a navmesh counts.</summary>
    /// <param name="met">The objects the way now meets, and those that close the ground round it.</param>
    /// <param name="starts">What the walks start from.</param>
    /// <param name="ways">The ways walked, now and in the earlier setup. The earlier one comes back at the latest when all that now stands on it is undone.</param>
    /// <param name="along">Places on the way, to order the rest by how near they lie.</param>
    public static IReadOnlyList<RepairUnit> Of(IAccessArmView now, AccessScene a, IAccessArmView? earlier, AccessScene b, FormKey target, IReadOnlySet<FormKey> met, IReadOnlySet<FormKey> starts, IReadOnlyList<NpcWay> ways, IReadOnlyList<Vector3> along)
    {
        var found = new Dictionary<string, (RepairUnit Unit, float Order)>(StringComparer.Ordinal);
        float Far(Vec3 p) => along.Count == 0 ? 0 : along.Min(q => Vector3.Distance(q, new(p.X, p.Y, p.Z)));
        void Add(RepairUnit u, float order) { if (!found.TryGetValue(u.Identity, out var f) || f.Order > order) found[u.Identity] = (u, order); }
        var ra = a.Refs.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First()); var rb = b.Refs.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
        HashSet<int> opens = [.. a.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)], opened = [.. b.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)];
        static bool Door(AccessSceneRef r) => r.Role is AccessRefRole.Door or AccessRefRole.LoadDoor;
        var cuts = a.Navcuts.Select(c => c.Ref).ToHashSet(); var stand = OnTheWay(a, ways);
        var bears = ra.Values.Where(x => x.Key == target || met.Contains(x.Key) || starts.Contains(x.Key) || Door(x) || cuts.Contains(x.Index) || stand.Contains(x.Index)).Select(x => x.Key)
            .Concat(rb.Values.Where(y => y.Key == target || starts.Contains(y.Key) || Door(y)).Select(y => y.Key)).ToHashSet();
        foreach (var k in bears.ToList()) foreach (var view in new[] { now, earlier }) for (var up = view?.EnableOf(k)?.Parent; up is { } s && bears.Add(s); up = view!.EnableOf(s)?.Parent) { }
        foreach (var (k, x) in ra)
        {
            if (!bears.Contains(k)) continue;
            float order = met.Contains(k) ? -2 : 1 + Far(x.Position);
            if (!rb.TryGetValue(k, out var y))
            {
                // taking away an object a mod newly places is no way to get to it
                if (k != target) Add(new(RepairUnitKind.PlacedReference, k.ToString(), x.Plugin, UndoKind.ReferenceRemoved, now.Name(k)), order);
                continue;
            }
            bool moved = x.Position != y.Position || x.Rotation != y.Rotation || x.Scale != y.Scale || x.Base != y.Base, open = opens.Contains(x.Index), other = open != opened.Contains(y.Index);
            if (moved || other)
                Add(new(RepairUnitKind.PlacedReference, k.ToString(), x.Plugin, UndoKind.ReferencePutBack, now.Name(k))
                    { Door = !other || x.Base != y.Base ? null : moved ? open ? AccessDoorChange.MovedAndStartsOpen : AccessDoorChange.MovedAndStartsClosed : open ? AccessDoorChange.StartsOpen : AccessDoorChange.StartsClosed }, order);
            if (x.Base != y.Base) continue;
            if (x.Base is { } bk && x.BasePlugin != y.BasePlugin && x.BasePlugin is { } bp) Add(new(RepairUnitKind.BaseRecord, bk.ToString(), bp, UndoKind.BaseRecordBackToBaseline, "the base record of " + now.Name(k)), order);
            else if (x.ContentSha256 != y.ContentSha256 && x.ModelPath is { } model && x.Provider is { } mod) Add(RepairUnit.MeshFile(mod, model), order);
        }
        // what a mod took away may have been the door the way led through, or the person who walked it
        foreach (var (k, y) in rb)
            if (bears.Contains(k) && !ra.ContainsKey(k) && k != target && now.WinnerPlugin(k) is { } by && by != y.Plugin) Add(new(RepairUnitKind.PlacedReference, k.ToString(), by, UndoKind.ReferenceRestored, earlier?.Name(k) ?? k.ToString()), 1 + Far(y.Position));
        var nb = b.Navmeshes.ToDictionary(n => n.Geometry.FormKey);
        foreach (var n in a.Navmeshes)
            if (!nb.TryGetValue(n.Geometry.FormKey, out var was)) Add(new(RepairUnitKind.NavmeshRecord, n.Geometry.FormKey.ToString(), n.Plugin, UndoKind.NavmeshRemoved, "navmesh " + now.Place(a.Cell.ToString())), -1);
            else if (n.Plugin != was.Plugin) Add(new(RepairUnitKind.NavmeshRecord, n.Geometry.FormKey.ToString(), n.Plugin, UndoKind.NavmeshBackToBaseline, "navmesh " + now.Place(a.Cell.ToString())), -1);
        return [.. found.Values.OrderBy(f => f.Order).ThenBy(f => f.Unit.Identity, StringComparer.Ordinal).Select(f => f.Unit)];
    }

    /// <summary>The objects a solid of which reaches into the room a body takes up along a way, the room it slides aside into included, higher than a step.</summary>
    static HashSet<int> OnTheWay(AccessScene scene, IReadOnlyList<NpcWay> ways)
    {
        const float Tile = 256; float wide = NpcPhysics.Radius + NpcPhysics.Slide + 1; var legs = new Dictionary<(int, int), List<(Vector3 A, Vector3 B, float Head)>>(); var res = new HashSet<int>();
        static int At(float v) => (int)MathF.Floor(v / Tile);
        foreach (var way in ways)
            for (int i = 0; i + 1 < way.Points.Count; i++)
            {
                // in short pieces, so that a slope or a drop is not asked at one height all along
                Vector3 p = way.Points[i], q = way.Points[i + 1]; int n = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(p, q) / 64));
                for (int k = 0; k < n; k++)
                {
                    Vector3 s = Vector3.Lerp(p, q, (float)k / n), t = Vector3.Lerp(p, q, (k + 1f) / n), min = Vector3.Min(s, t) - new Vector3(wide), max = Vector3.Max(s, t) + new Vector3(wide);
                    for (int x = At(min.X); x <= At(max.X); x++) for (int y = At(min.Y); y <= At(max.Y); y++) (legs.TryGetValue((x, y), out var l) ? l : legs[(x, y)] = []).Add((s, t, way.Head));
                }
            }
        foreach (var t in scene.Collision.Triangles.Where(t => !scene.ExcludesNpc(t)).Concat(scene.UnsettledBoxes.SelectMany(b => b.Faces)))
        {
            if (res.Contains(t.Owner)) continue; Vector3 min = Vector3.Min(t.A, Vector3.Min(t.B, t.C)), max = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            // a face over many tiles is asked against every leg
            var tiles = (long)(At(max.X) - At(min.X) + 1) * (At(max.Y) - At(min.Y) + 1) > legs.Count ? legs.Keys.Where(k => k.Item1 >= At(min.X) && k.Item1 <= At(max.X) && k.Item2 >= At(min.Y) && k.Item2 <= At(max.Y))
                : from x in Enumerable.Range(At(min.X), At(max.X) - At(min.X) + 1) from y in Enumerable.Range(At(min.Y), At(max.Y) - At(min.Y) + 1) where legs.ContainsKey((x, y)) select (x, y);
            if (tiles.Any(k => legs[k].Any(l => Math.Min(l.A.Z, l.B.Z) + NpcPhysics.Step <= max.Z && Math.Max(l.A.Z, l.B.Z) + l.Head >= min.Z
                && AccessCollisionIndex.SheetMeets(new(l.A.X, l.A.Y), new(l.B.X, l.B.Y), wide, Math.Min(l.A.Z, l.B.Z) + NpcPhysics.Step, Math.Max(l.A.Z, l.B.Z) + l.Head, t)))) res.Add(t.Owner);
        }
        return res;
    }
}
