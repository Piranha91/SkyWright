using OpenTK.Mathematics;
using SkyRender;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 52: a line that hides behind objects is drawn as a ribbon in the scene, facing the camera and as wide on
/// screen as the line pass would draw it, near and far.</summary>
[Trait("tier", "unit")]
public sealed class DepthLinesTests
{
    static Vector2 Pixel(Vector3 p, Matrix4 viewProj, int w, int h)
    {
        var c = new Vector4(p, 1f) * viewProj;
        return new Vector2((c.X / c.W * 0.5f + 0.5f) * w, (c.Y / c.W * 0.5f + 0.5f) * h);
    }

    [Theory]
    [InlineData(300f)]
    [InlineData(6000f)]
    public void ARibbonIsAsWideOnScreenAsTheLine(float distance)
    {
        const int w = 1440, h = 840; const float px = 3f;
        var eye = new Vector3(100f, 250f, 400f);
        var view = Matrix4.LookAt(eye, eye + new Vector3(0f, -0.2f, -1f), Vector3.UnitY);
        var proj = Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(60f), (float)w / h, 5f, 200000f);
        var camera = DepthLines.Camera(view, 1f);
        Assert.True((camera - eye).Length < 0.01f, $"camera read back at {camera}, not {eye}");

        // a 64-unit dash across the view, a little below the eye, at the given distance
        var a = eye + new Vector3(-32f, -40f, -distance); var b = a + new Vector3(64f, 0f, 0f);
        var seg = new OverlayLineSegment { A = a, B = b, Color = new Vector3(1f, 1f, 1f) };
        var (tris, ranges) = DepthLines.Ribbons(new[] { seg }, camera, proj.M22, h, px);

        Assert.Equal(12 * 6, tris.Count);                 // two triangles, both windings
        Assert.Equal(new[] { (0, 12, new Vector3(1f, 1f, 1f)) }, ranges);
        var vp = view * proj;
        Vector3 V(int i) => new(tris[i * 6], tris[i * 6 + 1], tris[i * 6 + 2]);
        // corners a0 = V(0), b0 = V(1), b1 = V(2), a1 = V(5): the width at each end is a0-a1 and b0-b1 on screen
        float atA = (Pixel(V(0), vp, w, h) - Pixel(V(5), vp, w, h)).Length, atB = (Pixel(V(1), vp, w, h) - Pixel(V(2), vp, w, h)).Length;
        Assert.InRange(atA, px * 0.9f, px * 1.1f);
        Assert.InRange(atB, px * 0.9f, px * 1.1f);
        // and it stays in the scene: each corner within a few pixels' worth of the line, not pinned to the screen
        Assert.True((V(0) - a).Length < 0.01f * distance, "the ribbon left the line");
    }
}
