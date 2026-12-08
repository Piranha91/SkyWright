namespace SkyWright.Engine;

/// <summary>One check of a scan's plan as the schedule sees it: its id, whether the plan requires it, and the ids of the
/// checks it needs first.</summary>
public sealed record ScheduledCheck(string Id, bool Required, IReadOnlyList<string> Prerequisites);

/// <summary>The order a scan runs its checks in. Its one owner: runcontrol runs a plan in this order, and the app draws a
/// planned scan's checks in it. A pure function of the plan: it reads no clock, machine or running scan.</summary>
public static class ScanSchedule
{
    /// <summary>The checks' positions in <paramref name="checks"/>, in the order runcontrol runs them one at a time: a
    /// topological pass over the prerequisites in which, among the checks whose prerequisites are already scheduled,
    /// required ones go first and plan order breaks ties. A prerequisite no check has counts as met. A cycle cannot stall
    /// it: what remains is appended in plan order. A repeated id keeps its last check and its last place, as runcontrol's
    /// plan dictionary does. (Its order is pinned by runcontrol's parity self-tests; <see cref="Groups"/> is the order a
    /// runner that runs a group's checks together keeps.)</summary>
    public static List<int> Order(IReadOnlyList<ScheduledCheck> checks) => Pass(checks);

    /// <summary>The checks that are ready together (Piranha's item 35), as positions in <paramref name="checks"/>: each
    /// group holds the checks whose prerequisites are all in earlier groups, so its checks need nothing of one another and
    /// may run at the same time. Inside a group: the order of a topological pass in which, among the checks whose
    /// prerequisites are already scheduled, required ones go first and plan order breaks ties. A prerequisite no check has
    /// counts as met. A cycle cannot stall it: what remains is one last group in plan order. A repeated id keeps its last
    /// check and its last place, as runcontrol's plan dictionary does. A pure function of the plan.</summary>
    public static List<List<int>> Groups(IReadOnlyList<ScheduledCheck> checks)
    {
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < checks.Count; i++) place[checks[i].Id] = i;
        var level = new Dictionary<string, int>(StringComparer.Ordinal);
        var cycle = new List<int>();
        foreach (int i in Pass(checks))
        {
            var pre = checks[i].Prerequisites.Where(place.ContainsKey).ToList();
            if (pre.Any(p => !level.ContainsKey(p))) { cycle.Add(i); continue; }      // a cycle's remainder
            level[checks[i].Id] = pre.Count == 0 ? 0 : pre.Max(p => level[p]) + 1;
        }
        var groups = level.GroupBy(kv => kv.Value).OrderBy(g => g.Key)
            .Select(g => Pass(checks).Where(i => level.TryGetValue(checks[i].Id, out var l) && l == g.Key && place[checks[i].Id] == i).ToList()).ToList();
        if (cycle.Count > 0) groups.Add(cycle);
        return groups;
    }

    /// <summary>The topological pass (<see cref="Order"/>), which also orders each group of <see cref="Groups"/>.</summary>
    static List<int> Pass(IReadOnlyList<ScheduledCheck> checks)
    {
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < checks.Count; i++) place[checks[i].Id] = i;
        var pending = new HashSet<string>(place.Keys, StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<int>(place.Count);
        while (pending.Count > 0)
        {
            var ready = pending.Where(id => checks[place[id]].Prerequisites.All(p => done.Contains(p) || !place.ContainsKey(p))).ToList();
            if (ready.Count == 0)
            {
                order.AddRange(pending.Select(id => place[id]).Order());
                break;
            }
            string next = ready.OrderBy(id => checks[place[id]].Required ? 0 : 1).ThenBy(id => place[id]).First();
            order.Add(place[next]);
            pending.Remove(next);
            done.Add(next);
        }
        return order;
    }

    /// <summary>The checks' ids in the order they run (<see cref="Order"/>).</summary>
    public static List<string> Ids(IReadOnlyList<ScheduledCheck> checks) => Order(checks).Select(i => checks[i].Id).ToList();
}
