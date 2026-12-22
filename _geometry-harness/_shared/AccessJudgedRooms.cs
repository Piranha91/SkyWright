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

    /// <summary>One room to judge: its form key, editor id, why it is listed, how many doors from a measured room (-1: an actor's
    /// room), the room it was reached from, its uses in the candidate arm by class, and the interior rooms one load door away
    /// in any arm (listed or not).</summary>
    public sealed record Room(string Cell, string? EditorId, string Reason, int Depth, string? Via, int NpcUses, int PlayerUses, IReadOnlyList<string> Neighbours);

    /// <summary>The rooms in order (measured, then by depth, then actors' rooms); the names given that are no interior cell of
    /// any arm (exterior cells, unknown names); the depth followed.</summary>
    public sealed record Result(IReadOnlyList<Room> Rooms, IReadOnlyList<string> NotInterior, int Depth);

    public static Result Build(IEnumerable<string> measured, AccessOrderRead candidate, IReadOnlyList<AccessOrderRead> others, int depth)
    {
        var arms = new List<AccessOrderRead> { candidate };
        arms.AddRange(others);
        // every interior cell of every arm, by form key and by editor id
        var byName = new Dictionary<string, FormKey>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in arms)
            foreach (var c in a.Cells)
            {
                byName.TryAdd(c.ToString(), c);
                if (a.CellEditorId(c) is { Length: > 0 } e) byName.TryAdd(e, c);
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

        var rooms = new Dictionary<FormKey, (string Reason, int Depth, string? Via)>();
        var notInterior = new List<string>();
        var queue = new Queue<FormKey>();
        foreach (var name in measured.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (!byName.TryGetValue(name, out var c)) { notInterior.Add(name); continue; }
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
                if (rooms.TryAdd(k, (BehindDoor, d + 1, Edid(c) ?? c.ToString()))) queue.Enqueue(k);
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
                        rooms[home] = (ActorRoom, -1, Edid(t.Cell) ?? t.Cell.ToString());
            }

        var named = candidate.NamedTargets(candidate.Combined);
        var list = new List<Room>();
        foreach (var (c, (why, d, via)) in rooms)
        {
            int npc = 0, player = 0;
            if (candidate.Cells.Contains(c))
                foreach (var u in candidate.Population(candidate.ViewOf(c, candidate.Combined, matchLinks: false), named).Uses)
                    if (u.Use.Class == ActorClass.Npc) npc++; else player++;
            var near = edges.TryGetValue(c, out var e) ? e.Select(x => Edid(FormKey.Factory(x)) ?? x).ToList() : [];
            list.Add(new Room(c.ToString(), Edid(c), why, d, via, npc, player, near));
        }
        static int Rank(Room r) => r.Reason == Measured ? 0 : r.Reason == BehindDoor ? 1 : 2;
        return new Result(list.OrderBy(Rank).ThenBy(r => r.Depth).ThenBy(r => r.EditorId ?? r.Cell, StringComparer.OrdinalIgnoreCase).ToList(), notInterior, depth);
    }

    /// <summary>The list as a file --check reads (one room per line: form key, tab, editor id, reason, depth, via, uses; lines
    /// starting with # are comments).</summary>
    public static string Tsv(Result r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# rooms to judge: {r.Rooms.Count(x => x.Reason == Measured)} measured, {r.Rooms.Count(x => x.Reason == BehindDoor)} behind a door (up to {r.Depth} doors), {r.Rooms.Count(x => x.Reason == ActorRoom)} named actors' rooms");
        sb.AppendLine("# cell\teditor id\treason\tdepth\tvia\tNPC uses\tplayer uses\trooms one load door away");
        foreach (var x in r.Rooms) sb.AppendLine($"{x.Cell}\t{x.EditorId}\t{x.Reason}\t{x.Depth}\t{x.Via}\t{x.NpcUses}\t{x.PlayerUses}\t{string.Join(", ", x.Neighbours)}");
        return sb.ToString();
    }

    /// <summary>The rooms of a list file (its first column; comments and blank lines skipped).</summary>
    public static IReadOnlyList<string> ReadList(string path) =>
        File.ReadAllLines(path).Where(l => l.Trim() is { Length: > 0 } t && !t.StartsWith('#')).Select(l => l.Split('\t')[0].Trim()).ToList();
}
