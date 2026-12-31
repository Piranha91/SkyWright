using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC ACCESS CHECK OVER SETUPS (rescue plan 2026-12-30, section 3 E). Each room of the finished setup is judged once (NpcAccessEvaluator); that is the state a use is saved with. Only a use that is not clear is
// judged in the earlier setup too, and only then is it asked which change, undone, gives the way back. A loss needs a way that is clear in the earlier setup and Blocked now; a doubtful way is never one.

/// <summary>One room of one setup, judged once for all that is asked of it.</summary>
sealed class NpcRoomNow
{
    readonly IAccessArmView _view; readonly string _cell; readonly IReadOnlyList<FormKey> _people; readonly bool _name; NpcRoomInput? _input;
    readonly Dictionary<string, NpcAccessResult> _known = new(StringComparer.Ordinal);
    public IReadOnlyList<NpcInteraction> Asked { get; }
    public IReadOnlyList<NpcLeftOut> Out { get; }
    public AccessScene? Scene => Input.Scene;
    /// <summary>What the room is judged from, read when it is first asked for: a room the scan stops before is only listed.</summary>
    NpcRoomInput Input => _input ??= new(_view.Scene(_cell), _view.Scene(_cell) is null ? $"{_view.Place(_cell)} could not be read" : null, _view.Arrivals(_cell), _people, _view.PlayableHeights) { LinksIn = _view.LinksInto(_cell) };
    public void Read() => _ = Input;
    /// <summary>The room's navmesh as it is walked, for a question the evaluator does not answer; null where the room was not read.</summary>
    public NpcNavGraph? Graph => _graph ??= Scene is { } s ? new(s.Navmeshes.Select(n => n.Geometry), s.Navcuts) : null;
    NpcNavGraph? _graph;
    /// <summary>The room's own row of each object and action, which carries whom the records send there.</summary>
    public IReadOnlyDictionary<(FormKey Target, string Action), AccessCandidateUse> Rows { get; }

    /// <summary><paramref name="name"/>: say too which object closes a way. That walks the room again without each, so a room asked only how a use stands goes without it.</summary>
    /// <param name="listed">The room is one the scan judges, so its uses are those the view lists for judging; else the records are asked whatever rooms are judged.</param>
    public NpcRoomNow(IAccessArmView view, string cell, bool name = true, bool listed = false)
    {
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
        if (fresh.Count > 0) foreach (var r in NpcAccessEvaluator.Room(Input, fresh, _name)) _known[r.Asked.Key] = r;
        return [.. asked.Select(a => _known[a.Key])];
    }

    public NpcAccessNow Now(NpcAccessResult r) => NpcAccessNow.Of(r, Scene, _view.Name);
}

/// <summary>The changes between two setups of one room that a modder could undo, the likeliest first.</summary>
static class NpcRoomChanges
{
    /// <summary><paramref name="met"/>: the objects the way now meets. <paramref name="along"/>: places on the way, to order the rest by how near they lie.</summary>
    public static IReadOnlyList<RepairUnit> Of(IAccessArmView now, AccessScene a, IAccessArmView? earlier, AccessScene b, FormKey target, IReadOnlySet<FormKey> met, IReadOnlyList<Vector3> along)
    {
        var found = new Dictionary<string, (RepairUnit Unit, float Order)>(StringComparer.Ordinal);
        float Far(Vec3 p) => along.Count == 0 ? 0 : along.Min(q => Vector3.Distance(q, new(p.X, p.Y, p.Z)));
        void Add(RepairUnit u, float order) { if (!found.TryGetValue(u.Identity, out var f) || f.Order > order) found[u.Identity] = (u, order); }
        var ra = a.Refs.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First()); var rb = b.Refs.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
        HashSet<int> opens = [.. a.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)], opened = [.. b.Doors.Where(d => d.OpenByDefault).Select(d => d.Ref)];
        foreach (var (k, x) in ra)
        {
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
        // what a mod took away may have been the ground or the door the way led over
        foreach (var (k, y) in rb)
            if (!ra.ContainsKey(k) && k != target && now.WinnerPlugin(k) is { } by && by != y.Plugin) Add(new(RepairUnitKind.PlacedReference, k.ToString(), by, UndoKind.ReferenceRestored, earlier?.Name(k) ?? k.ToString()), 1 + Far(y.Position));
        var nb = b.Navmeshes.ToDictionary(n => n.Geometry.FormKey);
        foreach (var n in a.Navmeshes)
            if (!nb.TryGetValue(n.Geometry.FormKey, out var was)) Add(new(RepairUnitKind.NavmeshRecord, n.Geometry.FormKey.ToString(), n.Plugin, UndoKind.NavmeshRemoved, "navmesh " + now.Place(a.Cell.ToString())), -1);
            else if (n.Plugin != was.Plugin) Add(new(RepairUnitKind.NavmeshRecord, n.Geometry.FormKey.ToString(), n.Plugin, UndoKind.NavmeshBackToBaseline, "navmesh " + now.Place(a.Cell.ToString())), -1);
        return [.. found.Values.OrderBy(f => f.Order).ThenBy(f => f.Unit.Identity, StringComparer.Ordinal).Select(f => f.Unit)];
    }
}
