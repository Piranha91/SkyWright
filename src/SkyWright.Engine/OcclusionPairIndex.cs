using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

/// <summary>Inputs to a conservative shortlist: placement origin plus every winning world-space source sphere.
/// Null, empty or partly invalid spheres mean incomplete bounds, never an absent object.</summary>
public sealed record OcclusionContentBounds(FormKey Key, FormKey Worldspace, Vector3 Origin, IReadOnlyList<SphereBound>? Spheres);
public readonly record struct OcclusionPairCandidate(FormKey Key, bool BoundsComplete);
public sealed class OcclusionPairQueryCost
{
    public long Nodes { get; internal set; }
    public long Bounds { get; internal set; }
    public long Unknowns { get; internal set; }
}

/// <summary>
/// Immutable per-worldspace bounds trees, independent of any station inventory. A query gives a conservative
/// cube around a possible eye or plane region; it establishes neither hiding nor attribution. Including the
/// placement origin preserves the recorded-station path's old origin-based scope, while source spheres retain
/// off-origin and giant meshes. Incomplete bounds are always returned for the same worldspace.
/// </summary>
public sealed class OcclusionPairIndex
{
    sealed record Entry(FormKey Key, Aabb Box);
    sealed record Node(Aabb Box, Entry[]? Items, Node? Left, Node? Right);
    sealed record World(Node? Root, FormKey[] Unknown);
    readonly Dictionary<FormKey, World> worlds = new();

    public OcclusionPairIndex(IEnumerable<OcclusionContentBounds> content)
    {
        var seen = new HashSet<FormKey>();
        var groups = new Dictionary<FormKey, (List<Entry> Known, List<FormKey> Unknown)>();
        foreach (var item in content)
        {
            if (!seen.Add(item.Key)) throw new ArgumentException($"Duplicate occlusion content key {item.Key}; supply one winning record per key.", nameof(content));
            if (!groups.TryGetValue(item.Worldspace, out var group)) groups[item.Worldspace] = group = (new(), new());
            var box = BoundsOf(item);
            if (box is { } b) group.Known.Add(new(item.Key, b));
            else group.Unknown.Add(item.Key);
        }
        foreach (var (key, group) in groups)
            worlds[key] = new(Build(group.Known.ToArray()), group.Unknown.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray());
    }

    static Aabb? BoundsOf(OcclusionContentBounds item)
    {
        if (!SphereBound.Finite(item.Origin) || item.Spheres is not { Count: > 0 }) return null;
        var box = Aabb.Empty.Add(item.Origin);
        foreach (var sphere in item.Spheres)
        {
            if (!sphere.Valid) return null;
            var r = new Vector3(sphere.Radius);
            var lo = sphere.Center - r; var hi = sphere.Center + r;
            // Round outward: floating addition/subtraction must not shrink a conservative bound.
            box = box.Add(new Vector3(MathF.BitDecrement(lo.X), MathF.BitDecrement(lo.Y), MathF.BitDecrement(lo.Z)))
                     .Add(new Vector3(MathF.BitIncrement(hi.X), MathF.BitIncrement(hi.Y), MathF.BitIncrement(hi.Z)));
            if (!SpatialOverlap.IsFinite(box)) return null;
        }
        return box;
    }

    /// <summary>The same conservative bound decision for a lazily decoded item. Unknown bounds cannot
    /// exclude a pair; callers may use an unbounded Z interval when station height has not been read.</summary>
    public static bool MayOverlap(OcclusionContentBounds item, Aabb region)
    {
        if (!SpatialOverlap.IsFinite(region)) throw new ArgumentException("The occlusion region must be finite.", nameof(region));
        return BoundsOf(item) is not { } box || Overlaps(box, region);
    }

    static bool Overlaps(Aabb a, Aabb b) => a.Min.X <= b.Max.X && a.Max.X >= b.Min.X
        && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

    static Node? Build(Entry[] entries)
    {
        if (entries.Length == 0) return null;
        var bounds = Aabb.Empty;
        foreach (var entry in entries) bounds = bounds.Union(entry.Box);
        if (entries.Length <= 8)
            return new(bounds, entries.OrderBy(e => e.Key.ToString(), StringComparer.Ordinal).ToArray(), null, null);
        double dx = (double)bounds.Max.X - bounds.Min.X, dy = (double)bounds.Max.Y - bounds.Min.Y, dz = (double)bounds.Max.Z - bounds.Min.Z;
        int axis = dx >= dy && dx >= dz ? 0 : dy >= dz ? 1 : 2;
        double Middle(Aabb b) => axis == 0 ? ((double)b.Min.X + b.Max.X) * .5
            : axis == 1 ? ((double)b.Min.Y + b.Max.Y) * .5 : ((double)b.Min.Z + b.Max.Z) * .5;
        Array.Sort(entries, (a, b) =>
        {
            int order = Middle(a.Box).CompareTo(Middle(b.Box));
            return order != 0 ? order : StringComparer.Ordinal.Compare(a.Key.ToString(), b.Key.ToString());
        });
        int split = entries.Length / 2;
        return new(bounds, null, Build(entries[..split]), Build(entries[split..]));
    }

    /// <summary>Enumerate candidates without constructing plane × content pairs. Optional counters accumulate
    /// only this query's tree/bounds work; use a separate counter for each concurrent query.</summary>
    public IEnumerable<OcclusionPairCandidate> Query(FormKey worldspace, Vector3 center, float reach, OcclusionPairQueryCost? cost = null)
    {
        if (!SphereBound.Finite(center) || !float.IsFinite(reach) || reach < 0)
            throw new ArgumentException("The occlusion search region is invalid; supply a finite center and nonnegative reach.");
        var d = new Vector3(reach);
        var lo = center - d; var hi = center + d;
        var box = new Aabb(new(MathF.BitDecrement(lo.X), MathF.BitDecrement(lo.Y), MathF.BitDecrement(lo.Z)),
            new(MathF.BitIncrement(hi.X), MathF.BitIncrement(hi.Y), MathF.BitIncrement(hi.Z)), false);
        // Overflow is an unprunable request, never an empty answer.
        foreach (var item in QueryCore(worldspace, box, SpatialOverlap.IsFinite(box), cost)) yield return item;
    }

    /// <summary>Query an exact finite envelope, including a full-height station region. Uses the same
    /// bound and touching-edge rules as MayOverlap; unknown bounds are always retained.</summary>
    public IEnumerable<OcclusionPairCandidate> Query(FormKey worldspace, Aabb region, OcclusionPairQueryCost? cost = null)
    {
        if (!SpatialOverlap.IsFinite(region)) throw new ArgumentException("The occlusion region must be finite.", nameof(region));
        return QueryCore(worldspace, region, true, cost);
    }

    IEnumerable<OcclusionPairCandidate> QueryCore(FormKey worldspace, Aabb box, bool prune, OcclusionPairQueryCost? cost)
    {
        if (!worlds.TryGetValue(worldspace, out var world)) yield break;
        IEnumerable<OcclusionPairCandidate> Walk(Node node)
        {
            if (cost is not null) cost.Nodes++;
            if (prune && !Overlaps(node.Box, box)) yield break;
            if (node.Items is { } items)
            {
                foreach (var entry in items)
                {
                    if (cost is not null) cost.Bounds++;
                    if (!prune || Overlaps(entry.Box, box)) yield return new(entry.Key, true);
                }
            }
            else
            {
                foreach (var item in Walk(node.Left!)) yield return item;
                foreach (var item in Walk(node.Right!)) yield return item;
            }
        }
        if (world.Root is { } root)
            foreach (var item in Walk(root)) yield return item;
        foreach (var key in world.Unknown)
        {
            if (cost is not null) cost.Unknowns++;
            yield return new(key, false);
        }
    }
}
