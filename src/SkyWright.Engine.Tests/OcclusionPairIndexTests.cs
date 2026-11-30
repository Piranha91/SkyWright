using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class OcclusionPairIndexTests
{
    static readonly FormKey W = FormKey.Factory("000001:World.esm"), Other = FormKey.Factory("000002:World.esm");
    static FormKey Key(int i) => FormKey.Factory($"{i:X6}:Content.esp");
    static OcclusionContentBounds Content(int key, Vector3 origin, params SphereBound[] spheres)
        => new(Key(key), W, origin, spheres);

    [Fact]
    public void Off_origin_and_giant_shapes_remain_candidates()
    {
        var far = new Vector3(100_000, 0, 0);
        var index = new OcclusionPairIndex(new[]
        {
            Content(1, far, new SphereBound(Vector3.Zero, 5)),
            Content(2, far, new SphereBound(far, 100_000)),
            Content(3, far, new SphereBound(far, 5)),
        });
        Assert.Equal(new[] { Key(1), Key(2) }, index.Query(W, Vector3.Zero, 10).Select(c => c.Key).OrderBy(k => k.ToString()));
    }

    [Fact]
    public void Unknown_and_partly_invalid_bounds_cannot_be_pruned_as_distant()
    {
        var far = new Vector3(100_000, 0, 0);
        var index = new OcclusionPairIndex(new[]
        {
            new OcclusionContentBounds(Key(1), W, far, null),
            Content(2, far),
            Content(3, far, new SphereBound(far, 1), new SphereBound(Vector3.Zero, float.NaN)),
            new OcclusionContentBounds(Key(4), Other, far, null),
        });
        var result = index.Query(W, Vector3.Zero, 1).ToArray();
        Assert.Equal(new[] { Key(1), Key(2), Key(3) }, result.Select(r => r.Key));
        Assert.All(result, r => Assert.False(r.BoundsComplete));
    }

    [Fact]
    public void Placement_origin_preserves_the_recorded_station_domain()
    {
        var index = new OcclusionPairIndex(new[] { Content(1, Vector3.Zero, new SphereBound(new Vector3(100_000, 0, 0), 5)) });
        Assert.Equal(Key(1), Assert.Single(index.Query(W, Vector3.Zero, 0)).Key);
    }

    [Fact]
    public void Touching_bounds_are_included_and_overflow_never_means_empty()
    {
        var index = new OcclusionPairIndex(new[] { Content(1, new(2, 0, 0), new SphereBound(new Vector3(2, 0, 0), 1)) });
        Assert.Single(index.Query(W, Vector3.Zero, 1));
        Assert.Single(index.Query(W, new Vector3(float.MaxValue), float.MaxValue));
        Assert.Throws<ArgumentException>(() => index.Query(W, Vector3.Zero, -1).ToArray());
        Assert.Throws<ArgumentException>(() => index.Query(W, new Vector3(float.NaN), 1).ToArray());
    }

    [Fact]
    public void Dense_inventory_is_queried_without_a_pair_product_and_in_stable_order()
    {
        var content = Enumerable.Range(1, 10_000).Select(i =>
            Content(i, new(i * 100, 0, 0), new SphereBound(new Vector3(i * 100, 0, 0), 1))).ToArray();
        var forward = new OcclusionPairIndex(content);
        var reverse = new OcclusionPairIndex(Enumerable.Reverse(content));
        var cost = new OcclusionPairQueryCost();
        var result = forward.Query(W, new Vector3(500_000, 0, 0), 10, cost).ToArray();
        Assert.Equal(Key(5000), Assert.Single(result).Key);
        Assert.True(cost.Nodes < 50 && cost.Bounds < 20, $"visited {cost.Nodes} nodes and {cost.Bounds} content bounds");
        Assert.Equal(result, reverse.Query(W, new Vector3(500_000, 0, 0), 10).ToArray());
        Assert.Equal(forward.Query(W, Vector3.Zero, 2_000_000).ToArray(), reverse.Query(W, Vector3.Zero, 2_000_000).ToArray());
    }

    [Fact]
    public void Duplicate_winners_refuse_instead_of_overwriting_a_worldspace()
    {
        var one = Content(1, Vector3.Zero, new SphereBound(Vector3.Zero, 1));
        Assert.Throws<ArgumentException>(() => new OcclusionPairIndex(new[] { one, one with { Worldspace = Other } }));
    }

    [Fact]
    public void Lazy_bound_decisions_match_the_indexed_region_with_unknowns_retained()
    {
        var random = new Random(985);
        Vector3 Point() => new(random.Next(-20_000, 20_000), random.Next(-20_000, 20_000), random.Next(-20_000, 20_000));
        var input = Enumerable.Range(1, 150).Select(i => Content(i, Point(), new SphereBound(Point(), 100))).ToList();
        input.Add(Content(151, Point()));
        var index = new OcclusionPairIndex(input);
        for (int q = 0; q < 10; q++)
        {
            var eye = Point(); const float reach = 6144;
            var lo = eye - new Vector3(reach); var hi = eye + new Vector3(reach);
            var region = new Aabb(new(MathF.BitDecrement(lo.X), MathF.BitDecrement(lo.Y), MathF.BitDecrement(lo.Z)),
                new(MathF.BitIncrement(hi.X), MathF.BitIncrement(hi.Y), MathF.BitIncrement(hi.Z)), false);
            Assert.Equal(index.Query(W, eye, reach).Select(c => c.Key).OrderBy(k => k.ToString()),
                input.Where(i => OcclusionPairIndex.MayOverlap(i, region)).Select(i => i.Key).OrderBy(k => k.ToString()));
        }
    }

    [Fact]
    public void Rectangular_full_height_queries_equal_individual_bound_decisions()
    {
        var random = new Random(377);
        Vector3 Point() => new(random.Next(-20000, 20000), random.Next(-20000, 20000), random.Next(-90000, 90000));
        var input = Enumerable.Range(1, 600).Select(i => Content(i, Point(), new SphereBound(Point(), 100))).ToList();
        input.Add(Content(601, new(50000, 0, 0)));
        input.Add(Content(602, new(50000, 0, 0), new SphereBound(new(50000, 0, 0), 50000)));
        input.Add(Content(603, new(3, 2, 80000), new SphereBound(new(3, 2, 80000), 1)));
        input.Add(Content(604, new(13, 0, 0), new SphereBound(new(13, 0, 0), 1)));
        var index = new OcclusionPairIndex(input);
        for (int q = 0; q < 30; q++)
        {
            var center = q == 0 ? Vector3.Zero : Point();
            var region = new Aabb(new(center.X - 11, center.Y - 5100, -float.MaxValue),
                new(center.X + 12, center.Y + 1200, float.MaxValue), false);
            var expected = input.Where(i => OcclusionPairIndex.MayOverlap(i, region)).Select(i => i.Key).OrderBy(k => k.ToString());
            var result = index.Query(W, region).Select(c => c.Key).OrderBy(k => k.ToString()).ToArray();
            Assert.Equal(expected, result);
            if (q == 0) foreach (int key in new[] { 601, 602, 603, 604 }) Assert.Contains(Key(key), result);
        }
        Assert.Throws<ArgumentException>(() => index.Query(W, new Aabb(new(float.NaN, 0, 0), new(1, 1, 1), false)).ToArray());
    }

    [Fact]
    public void Every_legacy_near_origin_and_every_near_sphere_survives_the_shortlist()
    {
        var random = new Random(3821);
        Vector3 Point() => new(random.Next(-20_000, 20_001), random.Next(-20_000, 20_001), random.Next(-20_000, 20_001));
        var input = Enumerable.Range(1, 2000).Select(i => Content(i, Point(), new SphereBound(Point(), random.Next(1, 8000)))).ToArray();
        var index = new OcclusionPairIndex(input);
        for (int q = 0; q < 20; q++)
        {
            var eye = Point(); const float reach = 6144;
            var result = index.Query(W, eye, reach).Select(c => c.Key).ToHashSet();
            foreach (var item in input)
                if (Vector3.Distance(item.Origin, eye) <= reach || Vector3.Distance(item.Spheres![0].Center, eye) <= reach + item.Spheres[0].Radius)
                    Assert.Contains(item.Key, result);
        }
    }
}
