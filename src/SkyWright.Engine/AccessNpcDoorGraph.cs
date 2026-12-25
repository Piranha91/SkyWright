namespace SkyWright.Engine;

/// <summary>What the records' load doors say of the ways to one room in one setup. <c>Lead</c>: the rooms from which some chain of doors, of any
/// length, comes to the target's room, or to a room nothing was read of (where a way leads on is then not known), those rooms themselves
/// included. <c>Let</c>: the rooms from
/// which a chain of doors comes to a room behind a door of one of those. Null: nothing is known, so every room counts.</summary>
sealed record NpcDoorsTo(IReadOnlySet<string>? Lead, IReadOnlySet<string>? Let)
{
    public bool Leads(string cell) => Lead is null || Lead.Contains(cell);
    public bool LetsIn(string cell) => Let is null || Let.Contains(cell);
}

/// <summary>What the records' doors said about one target in one setup: the rooms read, those with a way on to the target (or to an exit that was
/// not read), those that may let one in to such a room, the pairs of rooms joined by a door, and the exits that were not read.</summary>
public sealed record NpcNarrowing(string Arm, string Target, int Rooms, int Leading, int LettingIn, int Exits, IReadOnlyList<string> UnreadExits);

sealed partial class NpcAccessRun
{
    /// <summary>One setup's doors by its records: the rooms each room is entered from, the rooms behind each room's doors, and the rooms
    /// behind a door that nothing was read of (with them the doors whose other side no plugin places, each as a room of its own).</summary>
    sealed record DoorGraph(Dictionary<string, HashSet<string>> From, Dictionary<string, HashSet<string>> To, HashSet<string> Unknown, int Rooms);

    readonly Dictionary<string, DoorGraph?> _doorGraphs = new(StringComparer.Ordinal);
    readonly Dictionary<(string Arm, string Target), NpcDoorsTo> _doorsTo = new();

    /// <summary>The rooms that can matter to a way on to <paramref name="target"/>. The depth limit is not asked: a way longer than it stays
    /// the open way it is, but only where it could come to the target.</summary>
    NpcDoorsTo DoorsTo(string arm, IAccessArmView view, string target)
    {
        if (!Options.NarrowByDoors) return new(null, null);
        if (_doorsTo.TryGetValue((arm, target), out var known)) return known;
        if (!_doorGraphs.TryGetValue(arm, out var graph)) graph = _doorGraphs[arm] = Doors(view);
        if (graph is null) return _doorsTo[(arm, target)] = new(null, null);
        var lead = Back(graph, graph.Unknown.Append(target));
        var let = Back(graph, lead.SelectMany(c => graph.To.TryGetValue(c, out var to) ? to : []).Append(target));
        Options.Narrowed?.Invoke(new NpcNarrowing(arm, target, graph.Rooms, lead.Count, let.Count, graph.To.Values.Sum(t => t.Count), graph.Unknown.Order(StringComparer.Ordinal).ToList()));
        return _doorsTo[(arm, target)] = new(lead, let);
    }

    static HashSet<string> Back(DoorGraph graph, IEnumerable<string> to)
    {
        var got = to.ToHashSet(StringComparer.Ordinal);
        var queue = new Queue<string>(got);
        while (queue.Count > 0)
            if (graph.From.TryGetValue(queue.Dequeue(), out var from))
                foreach (var c in from) if (got.Add(c)) queue.Enqueue(c);
        return got;
    }

    static DoorGraph? Doors(IAccessArmView view)
    {
        var graph = new DoorGraph(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), view.Cells.Count);
        var cells = view.Cells.ToHashSet(StringComparer.Ordinal);
        void Add(string from, string to)
        {
            (graph.From.TryGetValue(to, out var f) ? f : graph.From[to] = new(StringComparer.Ordinal)).Add(from);
            (graph.To.TryGetValue(from, out var t) ? t : graph.To[from] = new(StringComparer.Ordinal)).Add(to);
        }
        foreach (var c in view.Cells)
        {
            if (view.RoomsBeyond(c) is not { } beyond) return null;
            foreach (var to in beyond) Add(c, to);
            graph.Unknown.UnionWith(beyond.Where(to => !cells.Contains(to)));
            foreach (var a in view.Arrivals(c)) if (a.FromCell is { } from) Add(from, c);
        }
        return graph;
    }
}
