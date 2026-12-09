using SkyRender;
using GlVec3 = OpenTK.Mathematics.Vector3;
using GlMat4 = OpenTK.Mathematics.Matrix4;

namespace Workbench;

/// <summary>Overlay lines that can hide behind what stands in front of them (item 52). SkyRender's line pass
/// (<see cref="GlRenderer.BeginOverlayLinePass"/>) always draws through the scene: on the view's context, which is
/// forward-compatible and has no wide lines, it draws each line as a flat screen quad at mid depth, so turning the depth
/// test back on hides nothing. Lines that must hide are drawn here instead as thin ribbons in the scene itself, turned
/// to face the camera and as wide on screen as the line would be, through the renderer's depth-tested tint
/// (<see cref="GlRenderer.DrawOverlayTranslucentTint(List{float}, GlVec3, float, IReadOnlyList{ValueTuple{int, int, GlVec3}}, bool)"/>).
/// Lines drawn through the scene still use the line pass.</summary>
internal static class DepthLines
{
    /// <summary>Draws <paramref name="lines"/> <paramref name="widthPixels"/> wide: through everything when
    /// <paramref name="through"/>, otherwise hidden behind whatever stands in front of them.</summary>
    internal static void Draw(GlRenderer renderer, in OverlayContext context, List<OverlayLineSegment> lines, float widthPixels, bool through,
                              DepthRibbons? cache = null)
    {
        if (lines.Count == 0) return;
        if (through)
        {
            if (!renderer.BeginOverlayLinePass(context, out var ls)) return;
            renderer.DrawOverlayLines(lines, widthPixels, context);
            renderer.EndOverlayLinePass(ls);
            return;
        }
        var camera = Camera(context.View, renderer.ModelScale);
        // C11: with a cache, the ribbons are rebuilt only when the camera, the screen, the width or the lines change
        var (tris, ranges) = cache is not null ? cache.For(lines, camera, context.Projection.M22, context.ViewportHeight, widthPixels)
                                               : Ribbons(lines, camera, context.Projection.M22, context.ViewportHeight, widthPixels);
        if (tris.Count == 0 || !renderer.BeginOverlaySurfacePass(context, out var st)) return;
        renderer.SetOverlayShaded(false);
        renderer.DrawOverlayTranslucentTint(tris, lines[0].Color, 1f, ranges, depthTested: true);
        renderer.EndOverlaySurfacePass(st);
    }

    /// <summary>The camera's place in the overlay's own space (before the renderer's model scale).</summary>
    internal static GlVec3 Camera(GlMat4 view, float modelScale) =>
        GlMat4.Invert(view).Row3.Xyz / (modelScale == 0 ? 1f : modelScale);

    /// <summary>Each segment as a ribbon facing <paramref name="camera"/>, <paramref name="widthPixels"/> wide on a screen
    /// <paramref name="viewportHeight"/> pixels high under a projection whose vertical scale is <paramref name="projectionY"/>
    /// (1 / tan of half the field of view). Both windings, so it shows from either side; one colour range per run of
    /// segments of the same colour.</summary>
    internal static (List<float> Triangles, List<(int FirstVertex, int VertexCount, GlVec3 Color)> Ranges) Ribbons(
        IReadOnlyList<OverlayLineSegment> lines, GlVec3 camera, float projectionY, int viewportHeight, float widthPixels)
    {
        var tris = new List<float>(lines.Count * 72);
        var ranges = new List<(int, int, GlVec3)>();
        if (viewportHeight <= 0 || projectionY <= 0) return (tris, ranges);
        float perPixelAtOne = 2f / (projectionY * viewportHeight);
        foreach (var s in lines)
        {
            var along = s.B - s.A;
            if (along.LengthSquared < 1e-8f) continue;
            if (!Side(s.A, along, camera, out var sa) || !Side(s.B, along, camera, out var sb)) continue;
            float ha = 0.5f * widthPixels * perPixelAtOne * (s.A - camera).Length, hb = 0.5f * widthPixels * perPixelAtOne * (s.B - camera).Length;
            GlVec3 a0 = s.A - sa * ha, a1 = s.A + sa * ha, b0 = s.B - sb * hb, b1 = s.B + sb * hb;
            var facing = (camera - (s.A + s.B) * 0.5f).Normalized();
            int first = tris.Count / 6;
            void Tri(GlVec3 p, GlVec3 q, GlVec3 r) { Put(p); Put(q); Put(r); }
            void Put(GlVec3 p) { tris.Add(p.X); tris.Add(p.Y); tris.Add(p.Z); tris.Add(facing.X); tris.Add(facing.Y); tris.Add(facing.Z); }
            Tri(a0, b0, b1); Tri(a0, b1, a1); Tri(a0, b1, b0); Tri(a0, a1, b1);
            if (ranges.Count > 0 && ranges[^1].Item3 == s.Color && ranges[^1].Item1 + ranges[^1].Item2 == first)
                ranges[^1] = (ranges[^1].Item1, ranges[^1].Item2 + 12, s.Color);
            else ranges.Add((first, 12, s.Color));
        }
        return (tris, ranges);
    }

    /// <summary>The ribbon's sideways direction at <paramref name="p"/>: square to the line and to the eye's ray.</summary>

    static bool Side(GlVec3 p, GlVec3 along, GlVec3 camera, out GlVec3 side)
    {
        side = GlVec3.Cross(along, camera - p);
        if (side.LengthSquared < 1e-12f) return false;
        side.Normalize();
        return true;
    }
}

/// <summary>C11: one caller's ribbons (<see cref="DepthLines.Ribbons"/>), kept between frames. They depend only on the lines,
/// the camera's place, the projection's vertical scale, the screen's height and the width, so they are built again only
/// when one of those changes; the owner of the lines calls <see cref="Changed"/> when it changes them (the lines are a list
/// it fills in place). What is left each frame is the renderer's upload of the same triangles, which SkyRender's tint call
/// does on every draw.</summary>
internal sealed class DepthRibbons
{
    (List<float> Triangles, List<(int FirstVertex, int VertexCount, GlVec3 Color)> Ranges) _built = (new(), new());
    (GlVec3 Camera, float ProjectionY, int ViewportHeight, float Width, int Version, int Count)? _for;
    int _version;

    /// <summary>How many times the ribbons were built (the tests read it).</summary>
    internal int Builds { get; private set; }

    /// <summary>The lines were changed: the next draw builds the ribbons again.</summary>
    internal void Changed() => _version++;

    internal (List<float> Triangles, List<(int FirstVertex, int VertexCount, GlVec3 Color)> Ranges) For(
        IReadOnlyList<OverlayLineSegment> lines, GlVec3 camera, float projectionY, int viewportHeight, float widthPixels)
    {
        var key = (camera, projectionY, viewportHeight, widthPixels, _version, lines.Count);
        if (_for == key) return _built;
        _built = DepthLines.Ribbons(lines, camera, projectionY, viewportHeight, widthPixels);
        _for = key; Builds++;
        return _built;
    }
}
