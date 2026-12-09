using System.Numerics;
using SkyRender;
using GlVec3 = OpenTK.Mathematics.Vector3;
using GlMatrix4 = OpenTK.Mathematics.Matrix4;

namespace Workbench;

/// <summary>Which part of the handle a press grabbed.</summary>
internal enum Handle { None, MoveX, MoveY, MoveZ, TurnZ, TurnX, TurnY, Eye }

/// <summary>The move/rotate handle on the selected reference: three world-axis arrows (Skyrim X red, Y green, Z blue)
/// that move it along that axis, and a ring about world Z that turns it (a yaw, composed with the reference's existing
/// rotation). Sized to a fixed share of the view's height (<see cref="FitTo"/>), so it keeps its size on screen however
/// near the eye is. An eye at its centre hides the arrows and rings and brings them back (items 23 and 30). Pure geometry
/// plus one overlay; the window decides what a press and a drag do with it.</summary>
internal sealed class Gizmo : IRenderOverlay
{
    internal Vector3? Centre;          // Skyrim space; null = nothing selected, nothing drawn
    internal float Size = 100f;        // arrow length in world units, set per frame from the eye distance
    internal Handle Hot;               // the part under the cursor or being dragged, drawn brighter
    internal bool Hidden;              // while originals show: no handle where the object is not
    internal bool Collapsed;           // the modder hid the arrows and rings with the eye (or H): only the eye is drawn
    /// <summary>C17: the world axis a middle drag is locked to, drawn as a long line through the centre in its colour.</summary>
    internal Vector3? LockAxis;
    /// <summary>How far the locked axis's line reaches each way, in arrow lengths.</summary>
    internal const float LockReach = 30f;

    /// <summary>The colour an axis is drawn in: X red, Y green, Z blue, as the arrows are.</summary>
    internal static GlVec3 AxisColour(Vector3 axis) => Palette.Gl(axis.X != 0 ? Palette.Role.HandleX : axis.Y != 0 ? Palette.Role.HandleY : Palette.Role.HandleZ);
    /// <summary>A turn ring: its axis's colour, lighter, so a ring and an arrow of one axis read as one axis but two parts.</summary>
    static GlVec3 Ring(Vector3 axis) => (AxisColour(axis) + Palette.Gl(Palette.Role.HandleHot)) * 0.5f;

    /// <summary>The locked axis's line, or nothing.</summary>
    internal IEnumerable<(Vector3 A, Vector3 B)> LockSegment()
    {
        if (Centre is { } c && LockAxis is { } a) yield return (c - a * Size * LockReach, c + a * Size * LockReach);
    }
    const int RingSegments = 48;
    /// <summary>The arrows' length as a share of the view's height.</summary>
    internal const float HeightShare = 0.12f;
    /// <summary>The eye's radius on screen, in pixels.</summary>
    internal const float EyePx = 18f;
    Vector3 _right = Vector3.UnitX, _up = Vector3.UnitZ;
    float _unitsPerPx = 1f;

    static Vector3 Axis(Handle h) => h switch { Handle.MoveX => Vector3.UnitX, Handle.MoveY => Vector3.UnitY, _ => Vector3.UnitZ };
    static Vector3 YUp(Vector3 z) => new(z.X, z.Z, -z.Y);

    /// <summary>Size the handle to <see cref="HeightShare"/> of the view's height on screen, measured through the view's own
    /// projection at the handle's centre, so neither the eye's distance nor the field of view changes how big it looks.
    /// (It used to be 15 % of the eye's distance, with an 8-unit floor and no refit after a move: steady only at one field
    /// of view, shrinking close up, and off after each move until the camera moved.) <paramref name="right"/> and
    /// <paramref name="up"/> are the screen's axes in Skyrim space, for the eye at the centre.</summary>
    internal void FitTo(Func<Vector3, Vector2?> project, Vector3 right, Vector3 up, int heightPx)
    {
        if (Centre is not { } c) return;
        _right = right; _up = up;
        if (project(c) is not { } p0 || project(c + right * 100f) is not { } p1) return;   // behind the eye: keep the last size
        float pxPerUnit = Vector2.Distance(p0, p1) / 100f;
        if (pxPerUnit < 1e-6f) return;
        _unitsPerPx = 1f / pxPerUnit;
        Size = HeightShare * Math.Max(heightPx, 1) * _unitsPerPx;
    }

    /// <summary>The eye at the centre, facing the screen: open while the arrows show, struck through while they are hidden.</summary>
    internal IEnumerable<(Vector3 A, Vector3 B)> EyeSegments()
    {
        if (Hidden || Centre is not { } c) yield break;
        float r = EyePx * _unitsPerPx;
        Vector3 At(float x, float y) => c + _right * (x * r) + _up * (y * r);
        const int n = 12;
        for (int i = 0; i < n; i++)
        {
            float x0 = -1f + 2f * i / n, x1 = -1f + 2f * (i + 1) / n;
            float Lid(float x) => 0.55f * (1f - x * x);
            yield return (At(x0, -Lid(x0)), At(x1, -Lid(x1)));                    // lower lid
            if (!Collapsed) yield return (At(x0, Lid(x0)), At(x1, Lid(x1)));     // upper lid
        }
        if (Collapsed) { yield return (At(-0.9f, -0.9f), At(0.9f, 0.9f)); yield break; }   // struck through: the handle is hidden
        for (int i = 0; i < n; i++)
        {
            float a0 = i * MathF.Tau / n, a1 = (i + 1) * MathF.Tau / n;
            yield return (At(0.28f * MathF.Cos(a0), 0.28f * MathF.Sin(a0)), At(0.28f * MathF.Cos(a1), 0.28f * MathF.Sin(a1)));   // pupil
        }
    }

    /// <summary>Segments of each part, Skyrim space.</summary>
    internal IEnumerable<(Handle H, Vector3 A, Vector3 B)> Segments()
    {
        if (Hidden || Collapsed || Centre is not { } c) yield break;
        foreach (var h in new[] { Handle.MoveX, Handle.MoveY, Handle.MoveZ }) yield return (h, c, c + Axis(h) * Size);
        float r = Size * 0.8f;
        for (int i = 0; i < RingSegments; i++)
        {
            float a0 = i * MathF.Tau / RingSegments, a1 = (i + 1) * MathF.Tau / RingSegments;
            yield return (Handle.TurnZ, c + new Vector3(MathF.Cos(a0), MathF.Sin(a0), 0) * r, c + new Vector3(MathF.Cos(a1), MathF.Sin(a1), 0) * r);
        }
        // the tilt rings, a little smaller: about world X (in the Y-Z plane) and about world Y (in the X-Z plane)
        float rt = Size * 0.6f;
        for (int i = 0; i < RingSegments; i++)
        {
            float a0 = i * MathF.Tau / RingSegments, a1 = (i + 1) * MathF.Tau / RingSegments;
            yield return (Handle.TurnX, c + new Vector3(0, MathF.Cos(a0), MathF.Sin(a0)) * rt, c + new Vector3(0, MathF.Cos(a1), MathF.Sin(a1)) * rt);
            yield return (Handle.TurnY, c + new Vector3(MathF.Cos(a0), 0, MathF.Sin(a0)) * rt, c + new Vector3(MathF.Cos(a1), 0, MathF.Sin(a1)) * rt);
        }
    }

    /// <summary>The part within <paramref name="pixels"/> of a screen point, nearest first; <see cref="Handle.None"/> if none.</summary>
    internal Handle HitTest(Vector2 p, Func<Vector3, Vector2?> project, float pixels = 8f)
    {
        // the eye first: it sits where the arrows meet, and is there while they are hidden
        if (!Hidden && Centre is { } c && project(c) is { } pc && Vector2.Distance(p, pc) <= EyePx + 2f) return Handle.Eye;
        Handle best = Handle.None; float bestD = pixels;
        foreach (var (h, a, b) in Segments())
        {
            if (project(a) is not { } sa || project(b) is not { } sb) continue;
            float d = DistanceToSegment(p, sa, sb);
            if (d <= bestD) { bestD = d; best = h; }
        }
        return best;
    }

    /// <summary>World units along a move axis for a drag from <paramref name="from"/> to <paramref name="to"/>: for each
    /// screen point, the point of the axis line (through the centre) nearest its eye ray (Skyrim space); the move is the
    /// distance between the two along the axis, so a drag that follows the arrow 400 units moves 400 units from any eye.</summary>
    internal float MoveAmount(Handle h, Vector2 from, Vector2 to, Func<Vector2, (Vector3 O, Vector3 D)> ray)
    {
        if (Centre is not { } c) return 0f;
        var u = Axis(h);
        if (Along(ray(from)) is not { } s0 || Along(ray(to)) is not { } s1) return 0f;
        return s1 - s0;

        float? Along((Vector3 O, Vector3 D) r)
        {
            var d = Vector3.Normalize(r.D);
            float b = Vector3.Dot(u, d);
            float den = 1f - b * b;
            if (den < 1e-6f) return null;                            // the axis points at the eye: nothing to read
            var w0 = c - r.O;
            return (b * Vector3.Dot(d, w0) - Vector3.Dot(u, w0)) / den;
        }
    }

    /// <summary>Radians about world +Z (counter-clockwise seen from above) for a drag around the ring: each screen point's
    /// ray (Skyrim space) is met with the ring's own horizontal plane and the turn is the world angle between the two
    /// meeting points about the centre, so a drag that follows the ring by 30° turns the reference by 30° from any eye.</summary>
    internal float TurnAmount(Vector2 from, Vector2 to, Func<Vector2, (Vector3 O, Vector3 D)> ray)
    {
        if (Centre is not { } c) return 0f;
        if (OnPlane(ray(from), c.Z) is not { } p0 || OnPlane(ray(to), c.Z) is not { } p1) return 0f;
        float d = MathF.Atan2(p1.Y - c.Y, p1.X - c.X) - MathF.Atan2(p0.Y - c.Y, p0.X - c.X);
        while (d > MathF.PI) d -= MathF.Tau;
        while (d < -MathF.PI) d += MathF.Tau;
        return d;

        static Vector3? OnPlane((Vector3 O, Vector3 D) r, float z)
        {
            if (MathF.Abs(r.D.Z) < 1e-6f) return null;              // looking along the plane: no angle to read
            float t = (z - r.O.Z) / r.D.Z;
            return t <= 0 ? null : r.O + r.D * t;
        }
    }

    /// <summary>The axis a turn handle turns about, world space.</summary>
    internal static Vector3 TurnAxis(Handle h) => h switch { Handle.TurnX => Vector3.UnitX, Handle.TurnY => Vector3.UnitY, _ => Vector3.UnitZ };

    /// <summary>Radians about <paramref name="axis"/> (counter-clockwise seen from its tip) for a drag around that ring:
    /// each screen point's ray meets the ring's plane, and the turn is the angle between the two meeting points.</summary>
    internal float TurnAmountAbout(Vector3 axis, Vector2 from, Vector2 to, Func<Vector2, (Vector3 O, Vector3 D)> ray)
    {
        if (Centre is not { } c) return 0f;
        if (axis == Vector3.UnitZ) return TurnAmount(from, to, ray);
        if (Meet(ray(from)) is not { } p0 || Meet(ray(to)) is not { } p1) return 0f;
        var u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
        var v = Vector3.Cross(axis, u);
        float A(Vector3 p) => MathF.Atan2(Vector3.Dot(p - c, v), Vector3.Dot(p - c, u));
        float d = A(p1) - A(p0);
        while (d > MathF.PI) d -= MathF.Tau;
        while (d < -MathF.PI) d += MathF.Tau;
        return d;

        Vector3? Meet((Vector3 O, Vector3 D) r)
        {
            float den = Vector3.Dot(r.D, axis);
            if (MathF.Abs(den) < 1e-6f) return null;
            float t = Vector3.Dot(c - r.O, axis) / den;
            return t <= 0 ? null : r.O + r.D * t;
        }
    }

    static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a; float l2 = ab.LengthSquared();
        float t = l2 < 1e-6f ? 0f : Math.Clamp(Vector2.Dot(p - a, ab) / l2, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }

    readonly List<OverlayLineSegment> _lines = new();

    public void Draw(GlRenderer renderer, in OverlayContext context)
    {
        if (Centre is null) return;
        _lines.Clear();
        foreach (var (h, a, b) in Segments())
        {
            var col = h switch { Handle.MoveX => AxisColour(Vector3.UnitX), Handle.MoveY => AxisColour(Vector3.UnitY),
                                 Handle.MoveZ => AxisColour(Vector3.UnitZ), Handle.TurnX => Ring(Vector3.UnitX),
                                 Handle.TurnY => Ring(Vector3.UnitY), _ => AxisColour(Vector3.UnitZ) };   // the yaw ring is Z's own colour
            if (h == Hot) col = Palette.Gl(Palette.Role.HandleHot);
            var ya = YUp(a); var yb = YUp(b);
            _lines.Add(new OverlayLineSegment { A = new GlVec3(ya.X, ya.Y, ya.Z), B = new GlVec3(yb.X, yb.Y, yb.Z), Color = col });
        }
        foreach (var (a, b) in LockSegment())
        {
            var ya = YUp(a); var yb = YUp(b);
            _lines.Add(new OverlayLineSegment { A = new GlVec3(ya.X, ya.Y, ya.Z), B = new GlVec3(yb.X, yb.Y, yb.Z), Color = AxisColour(LockAxis!.Value) });
        }
        var eyeCol = Hot == Handle.Eye ? Palette.Gl(Palette.Role.HandleHot) : Palette.Gl(Palette.Role.HandleHot) * 0.9f;
        foreach (var (a, b) in EyeSegments())
        {
            var ya = YUp(a); var yb = YUp(b);
            _lines.Add(new OverlayLineSegment { A = new GlVec3(ya.X, ya.Y, ya.Z), B = new GlVec3(yb.X, yb.Y, yb.Z), Color = eyeCol });
        }
        if (!renderer.BeginOverlayLinePass(context, out var state)) return;
        renderer.DrawOverlayLines(_lines, 3f, context);
        renderer.EndOverlayLinePass(state);
    }
}
