using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

sealed record OcclTargetScope(OcclDirectedRequest? Request, IReadOnlyList<string> SourceCells,
    int TargetSections, int TargetRecords, IReadOnlyList<string> Unassessed)
{
    internal const string Policy = "selected-plugin-and-holder-worlds/1; all exterior cells in those worlds; "
        + "child navigation footprints from declared parent worlds; no global reverse-dependency survey; attribution follows placed-reference record changes only, not base-record or loose-mesh-only changes";

    /// <summary>Read selected plugins' placed sections once, then use global holder directories
    /// to retain moved/deleted records. Never read every winning cell once per reference.</summary>
    internal static OcclTargetScope Build(WorldRead read, IReadOnlyCollection<int> selectedPlugins,
        IReadOnlyDictionary<string, WorldFacts> worlds, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        if (selectedPlugins.Count == 0 || selectedPlugins.Any(p => p < 0 || p >= read.PluginNames.Count))
            throw new ArgumentException("The occlusion scope needs selected plugins from this load order.");
        var cells = read.AllCells.ToDictionary(c => c.Cell);
        var sources = new HashSet<FormKey>(); var records = new HashSet<FormKey>();
        var unassessed = new SortedSet<string>(StringComparer.Ordinal);
        int sections = 0;
        foreach (int plugin in selectedPlugins.Distinct().Order())
        {
            var own = read.PluginCells(plugin);
            for (int row = 0; row < own.Count; row++)
            {
                cancel.ThrowIfCancellationRequested(); sources.Add(own[row].Cell); sections++;
                foreach (var placed in read.PlacedAt(plugin, row))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!records.Add(placed.Reference)) continue;
                    foreach (var holder in read.ReferenceHolders(placed.Reference)) sources.Add(holder.Cell);
                }
            }
        }
        var touched = new HashSet<FormKey>(); int interiors = 0;
        foreach (var key in sources)
        {
            cancel.ThrowIfCancellationRequested();
            if (!cells.TryGetValue(key, out var cell)) { unassessed.Add($"cell {key} has no readable directory entry"); continue; }
            if (cell.Interior) { interiors++; continue; }
            if (cell.Worldspace is not { IsNull: false } world) { unassessed.Add($"cell {key} has no readable worldspace"); continue; }
            touched.Add(world);
        }
        if (interiors > 0) unassessed.Add($"{interiors} interior source or holder cells are outside this exterior search");
        var children = new Dictionary<FormKey, List<FormKey>>();
        foreach (var (name, facts) in worlds)
        {
            cancel.ThrowIfCancellationRequested();
            if (facts.Parent is null) continue;
            if (!FormKey.TryFactory(name, out var child) || child.IsNull
                || !FormKey.TryFactory(facts.Parent, out var parent) || parent.IsNull)
            { unassessed.Add("a worldspace parent relation is unreadable"); continue; }
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = new();
            list.Add(child);
        }
        var requests = new List<OcclDirectedWorld>();
        foreach (var world in touched.OrderBy(k => k.ToString(), StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            if (!worlds.ContainsKey(world.ToString())) unassessed.Add($"worldspace {world} has no readable world metadata");
            var descendants = new HashSet<FormKey>(); var seen = new HashSet<FormKey> { world };
            var pending = new Queue<FormKey>(); pending.Enqueue(world);
            while (pending.TryDequeue(out var parent))
            {
                cancel.ThrowIfCancellationRequested();
                foreach (var child in children.GetValueOrDefault(parent) ?? Enumerable.Empty<FormKey>())
                {
                    if (!seen.Add(child)) { unassessed.Add($"worldspace {world} has a cyclic parent relation"); continue; }
                    descendants.Add(child); pending.Enqueue(child);
                }
            }
            // A plane outside the selected cell may hide its content. Retain the whole
            // lightweight world population; the directed search still loads physical payloads lazily.
            var inWorld = cells.Values.Where(c => !c.Interior && c.Worldspace == world).Select(c => c.Cell)
                .OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
            if (inWorld.Length == 0) { unassessed.Add($"worldspace {world} has no readable exterior cells"); continue; }
            requests.Add(new(world, inWorld, descendants.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray()));
        }
        if (requests.Count == 0) unassessed.Add("the selected plugins have no readable exterior source or holder footprint");
        return new(requests.Count == 0 ? null : new(requests), sources.Select(k => k.ToString()).Order(StringComparer.Ordinal).ToArray(),
            sections, records.Count, unassessed.ToArray());
    }
}
