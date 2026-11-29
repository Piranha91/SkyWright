using System.Diagnostics;
using System.Numerics;
using HousecarlCore;
using V = SkyWright.Engine.LightScene.Vector3D;

namespace SkyWright.Engine;

public interface ILightQueries
{
    FacingResult Facing(Vector3 light, double radius, int rays = 64);
    LightReceiverResult ReceiverPresence(Vector3 light, double radius, double spacing = 32, CancellationToken cancellationToken = default);
    LeakResult Leak(Vector3 light, double radius, double spacing = 32, CancellationToken cancellationToken = default);
}

internal readonly record struct LightRayHit(double Distance, bool Front, int Owner, bool Ambiguous = false);

/// <summary>Placed-object broad phase with triangle indexes built only for reached objects. World vertices and the
/// receiver grid stay unchanged; detailed areas and ambiguous rays use the original whole-scene index.</summary>
public sealed class LightInstanceScene : ILightQueries
{
    sealed class Part
    {
        public required TriangleSoup World;
        public string[]? Tags;
        public int Owner;
        public V Min, Max;
        public LightScene? Index;
    }

    readonly Part[] _parts;
    readonly int[] _order;
    readonly List<Node> _nodes = new();
    readonly LightSceneWork _work;
    readonly bool _unsafeBounds;
    LightScene? _full;
    readonly record struct Node(V Min, V Max, int Start, int Count, int Left, int Right);

    public LightInstanceScene(IEnumerable<(TriangleSoup World, string[]? Tags, int Owner)> parts, LightSceneWork? work = null)
    {
        _work = work ?? new();
        _parts = parts.Select(p =>
        {
            for (int triangle = 0; triangle < p.World.TriangleCount; triangle++)
            {
                if (!LightScene.IsOpaque(p.Tags, triangle)) continue;
                for (int corner = 0; corner < 3; corner++)
                    if ((uint)p.World.Indices[triangle * 3 + corner] >= (uint)p.World.Vertices.Length)
                        throw new ArgumentException("A placed mesh contains an invalid triangle index; repair its mesh before measuring the scene.");
            }
            var box = SpatialOverlap.SoupBounds(p.World);
            return new Part { World = p.World, Tags = p.Tags, Owner = p.Owner,
                Min = new(box.Min.X, box.Min.Y, box.Min.Z), Max = new(box.Max.X, box.Max.Y, box.Max.Z) };
        }).ToArray();
        _order = Enumerable.Range(0, _parts.Length).Where(i => _parts[i].World.TriangleCount > 0).ToArray();
        _unsafeBounds = _order.Any(i => !Finite(_parts[i].Min) || !Finite(_parts[i].Max));
        _work.InstanceParts += _order.Length;
        if (!_unsafeBounds && _order.Length > 0) Build(0, _order.Length);
    }

    static bool Finite(V v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    static V Min(V a, V b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    static V Max(V a, V b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    static double Axis(V v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    int Build(int start, int count)
    {
        V min = new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        V max = new(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        for (int i = start; i < start + count; i++)
        { var p = _parts[_order[i]]; min = Min(min, p.Min); max = Max(max, p.Max); }
        int id = _nodes.Count;
        _nodes.Add(default);
        if (count <= 4) { _nodes[id] = new(min, max, start, count, -1, -1); return id; }
        var span = max - min;
        int axis = span.X >= span.Y && span.X >= span.Z ? 0 : span.Y >= span.Z ? 1 : 2;
        double Center(int i) => Axis(_parts[i].Min, axis) + Axis(_parts[i].Max, axis);
        Array.Sort(_order, start, count, Comparer<int>.Create((a, b) =>
        { int c = Center(a).CompareTo(Center(b)); return c == 0 ? a.CompareTo(b) : c; }));
        int half = count / 2;
        int left = Build(start, half), right = Build(start + half, count - half);
        _nodes[id] = new(min, max, start, count, left, right);
        return id;
    }

    LightScene Whole()
    {
        if (_full is not null) return _full;
        long started = Stopwatch.GetTimestamp();
        _full = new(_parts.Select(p => (p.World, p.Tags, p.Owner)), _work);
        // All later queries use the whole scene; release partial indexes instead of retaining duplicate triangles.
        foreach (var part in _parts) part.Index = null;
        _work.WholeSceneFallbacks++;
        _work.LazyBuildSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
        return _full;
    }

    LightScene Index(Part part)
    {
        if (part.Index is not null) return part.Index;
        long started = Stopwatch.GetTimestamp();
        part.Index = new(new[] { (part.World, part.Tags, 0) }, _work);
        _work.InstanceIndexesBuilt++;
        _work.LazyBuildSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
        return part.Index;
    }

    internal LightRayHit? Ray(V origin, V direction, double maximum)
    {
        if (_full is not null || _unsafeBounds || !Finite(origin) || !Finite(direction) || !double.IsFinite(maximum))
            return Whole().Ray(origin, direction, maximum);
        if (_nodes.Count == 0) return null;
        LightRayHit? best = null;
        double distance = maximum;
        bool ambiguous = false;
        var stack = new Stack<int>(); stack.Push(0);
        while (stack.Count > 0)
        {
            var node = _nodes[stack.Pop()];
            if (!LightScene.BoundsHit(node.Min, node.Max, origin, direction, distance, conservative: true)) continue;
            if (node.Left >= 0) { stack.Push(node.Left); stack.Push(node.Right); continue; }
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                var part = _parts[_order[i]];
                if (!LightScene.BoundsHit(part.Min, part.Max, origin, direction, distance, conservative: true)) continue;
                if (Index(part).Ray(origin, direction, distance, conservative: true) is not { } hit) continue;
                hit = hit with { Owner = part.Owner };
                bool tie = best is { } previous && hit.Distance == distance;
                bool attributionTie = tie && (hit.Front != best!.Value.Front || (!hit.Front && hit.Owner != best.Value.Owner));
                ambiguous = (tie && ambiguous) || attributionTie || hit.Ambiguous;
                best = hit; distance = hit.Distance;
            }
        }
        if (!ambiguous) return best;
        _work.AmbiguousRays++;
        return Whole().Ray(origin, direction, maximum);
    }

    public FacingResult Facing(Vector3 light, double radius, int rays = 64) =>
        LightScene.MeasureFacing(light, radius, rays, Ray, _work);

    public LightReceiverResult ReceiverPresence(Vector3 light, double radius, double spacing = 32, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Production has very few zero-hit queries; keep their exact BVH pruning and sample order too.
        return Whole().ReceiverPresence(light, radius, spacing, cancellationToken);
    }

    public LeakResult Leak(Vector3 light, double radius, double spacing = 32, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Whole().Leak(light, radius, spacing, cancellationToken);
    }
}
