namespace SkyWright.Engine;

/// <summary>One check of a scan's plan as the schedule sees it: its id, whether the plan requires it, and the ids of the
/// checks it needs first.</summary>
public sealed record ScheduledCheck(string Id, bool Required, IReadOnlyList<string> Prerequisites);

/// <summary>The order a scan runs its checks in. Its one owner: runcontrol runs a plan in this order, and the app draws a
/// planned scan's checks in it. A pure function of the plan: it reads no clock, machine or running scan.</summary>
public static class ScanSchedule
{
    /// <summary>The checks' positions in <paramref name="checks"/>, in the order they run: a topological pass over the
    /// prerequisites in which, among the checks whose prerequisites are already scheduled, required ones go first and plan
    /// order breaks ties. A prerequisite no check has counts as met. A cycle cannot stall it: what remains is appended in
    /// plan order. A repeated id keeps its last check and its last place, as runcontrol's plan dictionary does.</summary>
    public static List<int> Order(IReadOnlyList<ScheduledCheck> checks)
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
