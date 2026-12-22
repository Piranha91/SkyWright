using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// THE ROOMS AN NPC CHECK JUDGES ON A REAL LOAD ORDER (stage S3 part a; plan 13.38 (4), 13.39 (3)). Until the caller builds the
// closure of plan 10R.3, a real run judges the rooms the evaluation's scan measured, and with them every room those rooms
// depend on through a load door: a room an actor walks through or comes from to reach a use is read by the check, and plan
// 13.39 (3) asks for its starts and outcomes beside the rooms requested. Rooms are followed through the load doors of every
// arm given (the previous arm, the candidate arm), each door taken in both directions whether or not it is there at load
// (an arm in which it is disabled still has it in another), up to the depth the check itself follows doors to
// (AccessLimits.DoorFollowDepth), so every room within the check's first door budget of a measured room is listed and none
// beyond it; a walk past that depth ends in the check's own DoorFollowDepth reason. A named actor's own room is added when one
// of its uses stands in a listed room, without following on from it (its way to the use beyond the doors listed is outdoors
// or past the depth limit, both of which the check reports in its own reasons).
public static class AccessJudgedRooms
{
    public const string Measured = "measured by the scan", BehindDoor = "behind a door", ActorRoom = "a named actor's own room";

    /// <summary>One room to judge, keyed by its form key: its editor id (a label), why it is listed, how many doors from a
    /// measured room (-1: an actor's room), the room it was reached from (<paramref name="ViaCell"/>, its form key;
    /// <paramref name="Via"/>, its label), its uses in the candidate arm by class, and the interior rooms one load door away in
    /// any arm, listed or not (<paramref name="NeighbourCells"/>, their form keys; <paramref name="Neighbours"/>, their labels).</summary>
    public sealed record Room(string Cell, string? EditorId, string Reason, int Depth, string? Via, int NpcUses, int PlayerUses, IReadOnlyList<string> Neighbours,
                              string? ViaCell = null, IReadOnlyList<string>? NeighbourCells = null);

    /// <summary>The rooms in order (measured, then by depth, then actors' rooms); the names given that are no interior cell of
    /// any arm (exterior cells, unknown names); the depth followed; and each name given that more than one interior cell
    /// carries as its editor id, with every such cell's form key (each of them is listed).</summary>
    public sealed record Result(IReadOnlyList<Room> Rooms, IReadOnlyList<string> NotInterior, int Depth,
                                IReadOnlyList<(string Name, IReadOnlyList<string> Cells)>? SharedNames = null);

    public static Result Build(IEnumerable<string> measured, AccessOrderRead candidate, IReadOnlyList<AccessOrderRead> others, int depth)
    {
        var arms = new List<AccessOrderRead> { candidate };
        arms.AddRange(others);
        // every interior cell of every arm, by form key and by editor id (an exact name; two cells may carry the same editor
        // id, and a name given is then every cell that carries it, each kept by its own form key)
        var byName = new Dictionary<string, List<FormKey>>(StringComparer.OrdinalIgnoreCase);
        void Name(string n, FormKey c)
        {
            if (!byName.TryGetValue(n, out var l)) byName[n] = l = new();
            if (!l.Contains(c)) l.Add(c);
        }
        foreach (var a in arms)
            foreach (var c in a.Cells)
            {
                Name(c.ToString(), c);
                if (a.CellEditorId(c) is { Length: > 0 } e) Name(e, c);
            }
        string? Edid(FormKey c) => arms.Select(a => a.CellEditorId(c)).FirstOrDefault(e => e is not null);

        // the load-door graph over every arm, each door in both directions
        var edges = new Dictionary<FormKey, SortedSet<string>>();
        void Edge(FormKey x, FormKey y)
        {
            if (x == y) return;
            (edges.TryGetValue(x, out var l) ? l : edges[x] = new(StringComparer.Ordinal)).Add(y.ToString());
            (edges.TryGetValue(y, out var m) ? m : edges[y] = new(StringComparer.Ordinal)).Add(x.ToString());
        }
        foreach (var a in arms)
            foreach (var c in a.Cells)
                foreach (var r in a.ViewOf(c, a.Combined, matchLinks: false).Refs)
                    if (r.Ref.Teleport is { } tp && a.LastOf(tp.Door) is { Interior: true } far) Edge(c, far.Cell);

        var rooms = new Dictionary<FormKey, (string Reason, int Depth, FormKey? Via)>();
        var notInterior = new List<string>();
        var shared = new List<(string Name, IReadOnlyList<string> Cells)>();
        var queue = new Queue<FormKey>();
        foreach (var name in measured.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (!byName.TryGetValue(name, out var cells)) { notInterior.Add(name); continue; }
            if (cells.Count > 1) shared.Add((name, cells.Select(c => c.ToString()).Order(StringComparer.Ordinal).ToList()));
            foreach (var c in cells)
                if (rooms.TryAdd(c, (Measured, 0, null))) queue.Enqueue(c);
        }
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            var (_, d, _) = rooms[c];
            if (d >= depth || !edges.TryGetValue(c, out var next)) continue;
            foreach (var n in next)
            {
                var k = FormKey.Factory(n);
                if (rooms.TryAdd(k, (BehindDoor, d + 1, c))) queue.Enqueue(k);
            }
        }
        // a named actor's own room, for a use that stands in a listed room
        var listed = rooms.Keys.ToHashSet();
        foreach (var a in arms)
            foreach (var (target, names) in a.NamedTargets(a.Combined))
            {
                if (a.LastOf(target) is not { Interior: true } t || !listed.Contains(t.Cell)) continue;
                foreach (var n in names)
                    if (n.ActorInterior && n.ActorCell is { } home && !rooms.ContainsKey(home))
                        rooms[home] = (ActorRoom, -1, t.Cell);
            }

        var named = candidate.NamedTargets(candidate.Combined);
        var list = new List<Room>();
        foreach (var (c, (why, d, via)) in rooms)
        {
            int npc = 0, player = 0;
            if (candidate.Cells.Contains(c))
                foreach (var u in candidate.Population(candidate.ViewOf(c, candidate.Combined, matchLinks: false), named).Uses)
                    if (u.Use.Class == ActorClass.Npc) npc++; else player++;
            var nearCells = edges.TryGetValue(c, out var e) ? e.ToList() : [];
            var near = nearCells.Select(x => Edid(FormKey.Factory(x)) ?? x).ToList();
            list.Add(new Room(c.ToString(), Edid(c), why, d, via is { } v ? Edid(v) ?? v.ToString() : null, npc, player, near, via?.ToString(), nearCells));
        }
        static int Rank(Room r) => r.Reason == Measured ? 0 : r.Reason == BehindDoor ? 1 : 2;
        return new Result(list.OrderBy(Rank).ThenBy(r => r.Depth).ThenBy(r => r.EditorId ?? r.Cell, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Cell, StringComparer.Ordinal).ToList(),
                          notInterior, depth, shared);
    }

    /// <summary>The list as a file --check reads (one room per line: form key, tab, editor id, reason, depth, the form key of
    /// the room it was reached from, uses, the rooms one load door away as label and form key; lines starting with # are
    /// comments, among them each name given that more than one room carries).</summary>
    public static string Tsv(Result r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# rooms to judge: {r.Rooms.Count(x => x.Reason == Measured)} measured, {r.Rooms.Count(x => x.Reason == BehindDoor)} behind a door (up to {r.Depth} doors), {r.Rooms.Count(x => x.Reason == ActorRoom)} named actors' rooms");
        foreach (var (name, cells) in r.SharedNames ?? [])
            sb.AppendLine($"# {name} names {cells.Count} rooms ({string.Join(", ", cells)}); each is listed by its own form key, which names one room");
        sb.AppendLine("# cell\teditor id\treason\tdepth\tvia (form key)\tNPC uses\tplayer uses\trooms one load door away");
        foreach (var x in r.Rooms)
            sb.AppendLine($"{x.Cell}\t{x.EditorId}\t{x.Reason}\t{x.Depth}\t{x.ViaCell}\t{x.NpcUses}\t{x.PlayerUses}\t"
                          + string.Join(", ", (x.NeighbourCells ?? []).Zip(x.Neighbours, (k, label) => label == k ? k : $"{label} ({k})")));
        return sb.ToString();
    }

    /// <summary>The rooms of a list file (its first column; comments and blank lines skipped).</summary>
    public static IReadOnlyList<string> ReadList(string path) =>
        File.ReadAllLines(path).Where(l => l.Trim() is { Length: > 0 } t && !t.StartsWith('#')).Select(l => l.Split('\t')[0].Trim()).ToList();
}
