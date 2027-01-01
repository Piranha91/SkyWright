namespace SkyWright.Engine;

/// <summary>How deep two placed surfaces that cross reach into each other.</summary>
public static class OverlapDepth
{
    /// <summary>Crossings no deeper than this are contact-thin: a rug on a floor, a board laid against a wall. It is the contact
    /// checks' own touching tolerance, and a crossing counts as clearly deepened only past it.</summary>
    public const float Thin = 4f;
    const float Reach = 128f;

    /// <summary>How far the smaller object's deepest point lies behind the larger one's surface, up to 128 units. Both readings of
    /// <see cref="SpatialOverlap.Contact(TriangleSoup, TriangleSoup, float, float, float, CancellationToken)"/> count: the contact-local one sees only triangles still
    /// touching, so for an open shell, as most buildings are, it falls again once an object is pushed past the surface.
    /// <para>Null when the depth is not settled: nothing of the smaller object lies deep, but the larger one's points do lie behind the smaller one's
    /// surface and that surface is open, as where a beam goes clean through a panel. Such a pair is never called thin.</para></summary>
    public static float? Of(TriangleSoup a, TriangleSoup b)
    {
        var (small, large) = Size(a) <= Size(b) ? (a, b) : (b, a);
        float inLarge = Deepest(SpatialOverlap.Contact(small, large, Reach));
        if (!float.IsFinite(inLarge)) return null;
        if (inLarge > Thin) return inLarge;
        var back = SpatialOverlap.Contact(large, small, Reach);
        if (Deepest(back) <= Thin) return inLarge;
        return back.HostClosed && back.EnclosedDepth > Thin ? back.EnclosedDepth : null;
    }

    static float Deepest(SoupContact c) => MathF.Max(c.Penetration, c.EnclosedDepth);
    static float Size(TriangleSoup s)
    {
        var b = SpatialOverlap.SoupBounds(s);
        float x = b.Max.X - b.Min.X, y = b.Max.Y - b.Min.Y, z = b.Max.Z - b.Min.Z;
        return x * x + y * y + z * z;
    }
}
