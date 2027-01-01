using System.Numerics;

namespace SkyWright.Engine;

/// <summary>What the objects SkyWright cannot rely on could do to one shape's measured pixels.
/// <paramref name="InBandPastFixed"/>: the shape's visible pixels in the scored band when only fixed, fully drawn
/// objects stand in front of it. <paramref name="Moving"/>: a switched, moving or doubtful object that hides some of
/// them. <paramref name="Missing"/>: an object that could not be fully drawn and may stand in the way.</summary>
public sealed record BlockerCheck(int? InBandPastFixed, string? Moving, string? Missing)
{
    /// <summary>Whether an object inside <paramref name="blocker"/> could hide any part of <paramref name="target"/>
    /// from <paramref name="eye"/>: some sight line to the target passes through the blocker's sphere. Solves
    /// |blocker - eye - t*d| &lt;= r + t*R for t in 0..1. An unknown extent may cover.</summary>
    public static bool MayCover(Vector3 eye, SphereBound? target, SphereBound? blocker)
    {
        if (target is not { Valid: true } c || blocker is not { Valid: true } b || !SphereBound.Finite(eye)) return true;
        Vector3 d = c.Center - eye, q = b.Center - eye;
        double a = d.LengthSquared() - (double)c.Radius * c.Radius, h = Vector3.Dot(q, d) + (double)b.Radius * c.Radius,
               k = q.LengthSquared() - (double)b.Radius * b.Radius;
        double At(double t) => (a * t - 2 * h) * t + k;
        return At(0) <= 0 || At(1) <= 0 || (a > 0 && At(Math.Clamp(h / a, 0, 1)) <= 0);
    }
}
