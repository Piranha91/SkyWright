using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Apply the existing bounds exclusion before scheduling the product. Each shared content
/// population is indexed once. Equal regions share their ordered shortlist; incomplete regions retain
/// the original population. The caller still owns model receipts and exact pair/station decisions.</summary>
static class OcclDirectedShortlist
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("WB_OCCL_PAIR_INDEX") != "0";
    internal static string Policy => Enabled ? "spatial-pairs-v1" : "cartesian-pairs-v1";

    internal sealed record Result(IReadOnlyList<OcclDirectedPlane> Planes, long ExcludedPairs,
        int BoundReads, int Indexes, int Regions, OcclusionPairQueryCost Queries);

    internal static Result Select(IReadOnlyList<OcclDirectedPlane> planes,
        Func<FormKey, OcclusionContentBounds> bounds, Func<OcclDirectedPlane, Aabb?> region,
        CancellationToken cancel = default)
    {
        var facts = new Dictionary<FormKey, OcclusionContentBounds>();
        var indexes = new Dictionary<IReadOnlyList<FormKey>,
            (OcclusionPairIndex Tree, Dictionary<FormKey, int> Rank,
                Dictionary<(FormKey World, Aabb Region), (IReadOnlyList<FormKey> Content, int Known)> Regions)>(ReferenceEqualityComparer.Instance);
        var selected = new List<OcclDirectedPlane>(planes.Count);
        var cost = new OcclusionPairQueryCost(); long excluded = 0; int regions = 0;
        OcclusionContentBounds Read(FormKey key)
        {
            cancel.ThrowIfCancellationRequested();
            if (!facts.TryGetValue(key, out var item))
            {
                item = bounds(key);
                if (item.Key != key) throw new ArgumentException("The winning bound belongs to another reference.");
                facts.Add(key, item);
            }
            return item;
        }
        foreach (var plane in planes)
        {
            cancel.ThrowIfCancellationRequested();
            if (plane.Content.Count == 0 || region(plane) is not { } envelope)
            { selected.Add(plane); continue; }
            if (!indexes.TryGetValue(plane.Content, out var index))
            {
                index = (new OcclusionPairIndex(plane.Content.Select(Read)),
                    plane.Content.Select((key, at) => (key, at)).ToDictionary(p => p.key, p => p.at), new());
                indexes.Add(plane.Content, index);
            }
            if (!index.Regions.TryGetValue((plane.Worldspace, envelope), out var kept))
            {
                var hits = new List<FormKey>(); var known = new HashSet<FormKey>();
                foreach (var item in index.Tree.Query(plane.Worldspace, envelope, cost))
                { cancel.ThrowIfCancellationRequested(); hits.Add(item.Key); if (item.BoundsComplete) known.Add(item.Key); }
                // Readable geometry has useful work; an unknown model cannot produce a view yet.
                // Keep every unknown pair, after known bounds, retaining source order within each group.
                hits.Sort((a, b) =>
                {
                    int priority = known.Contains(b).CompareTo(known.Contains(a));
                    return priority != 0 ? priority : index.Rank[a].CompareTo(index.Rank[b]);
                });
                kept = (hits.SequenceEqual(plane.Content) ? plane.Content : hits.ToArray(), known.Count);
                index.Regions.Add((plane.Worldspace, envelope), kept); regions++;
            }
            excluded += plane.Content.Count - kept.Content.Count;
            selected.Add(plane with { Content = kept.Content, KnownBoundsCount = kept.Known });
        }
        cancel.ThrowIfCancellationRequested();
        return new(selected, excluded, facts.Count, indexes.Count, regions, cost);
    }
}
