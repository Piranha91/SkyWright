using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>Turning or shifting a room must not change what is said about the object in it (Batch 1A, R1: the same crate in
/// the same corridor read Likely one way round and Blocked the other). A corridor with a crate in it, with a known gap left
/// beside it, is measured at every turn: the passage is the gap each time.</summary>
[Trait("tier", "unit")]
public sealed class RouteTurnedTests(ITestOutputHelper output)
{
    const float Crate = 140f, HalfLength = 640f, Near = 1f;
    static readonly float[] Turns = { 0f, 10f, 23f, 30f, 45f, 67f, 90f, -10f, -23f, -30f, -45f };
    static readonly Vector2[] Shifts = { new(0f, 0f), new(11.3f, 5.7f) };

    /// <summary>A corridor of <paramref name="width"/> along x with the crate's middle <paramref name="off"/> from the
    /// corridor's, turned and shifted.</summary>
    static RouteLine Measured(float width, float off, float degrees, Vector2 shift)
    {
        var (s, c) = MathF.SinCos(degrees * MathF.PI / 180f);
        Vector2 Place(float x, float y) => new Vector2(x * c - y * s, x * s + y * c) + shift;

        const int along = 16;
        var verts = new List<Vec3>(); var tris = new List<NavTri>();
        for (int i = 0; i <= along; i++)
            foreach (float y in new[] { -width / 2, width / 2 }) { var p = Place(-HalfLength + i * 2 * HalfLength / along, y); verts.Add(new(p.X, p.Y, 0)); }
        for (int i = 0; i < along; i++)
        {
            short a = (short)(2 * i), t = (short)(2 * i);
            tris.Add(new NavTri(a, (short)(a + 2), (short)(a + 3), 0, -1, (short)(i + 1 < along ? t + 3 : -1), (short)(t + 1)));
            tris.Add(new NavTri(a, (short)(a + 3), (short)(a + 1), 0, t, -1, (short)(i > 0 ? t - 2 : -1)));
        }
        var box = Aabb.Empty; foreach (var v in verts) box = box.Add(new Vector3(v.X, v.Y, v.Z));
        var nav = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("Scene.esp"), 0x800), verts.ToArray(), tris, box.Min, box.Max, Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());

        var corners = new Vector3[8]; var around = Aabb.Empty;
        for (int i = 0; i < 8; i++)
        {
            var p = Place((i & 1) == 0 ? -Crate / 2 : Crate / 2, off + ((i & 2) == 0 ? -Crate / 2 : Crate / 2));
            corners[i] = new(p.X, p.Y, (i & 4) == 0 ? 0 : 150); around = around.Add(corners[i]);
        }
        var crate = MeshColumnIndex.Build(corners, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
        var f = RouteConnectivity.Measure(NavmeshIndex.Build(new[] { nav }, out _), crate, around, RouteScenes.Margin, RouteScenes.Step, RouteScenes.Clearance, 127.7f, RouteScenes.Ladder);
        Assert.True(f.Judged, f.Why);
        return f.Line!;
    }

    [Theory]
    [InlineData(26f)] [InlineData(45f)] [InlineData(51f)] [InlineData(70f)]
    public void TheGapBesideACrateReadsTheSameAtEveryTurn(float gap)
    {
        var wrong = new List<string>(); float least = float.MaxValue, most = 0f;
        foreach (float turn in Turns)
            foreach (var shift in Shifts)
                foreach (bool middle in new[] { true, false })   // a gap on each side, or the crate against one wall
                {
                    var l = middle ? Measured(Crate + 2 * gap, 0f, turn, shift) : Measured(Crate + gap, -gap / 2, turn, shift);
                    least = MathF.Min(least, l.Passage); most = MathF.Max(most, l.Passage);
                    if (!l.Cut || MathF.Abs(l.Passage - gap) > Near) wrong.Add($"turned {turn}, shifted {shift}, {(middle ? "in the middle" : "against a wall")}: cut {l.Cut}, passage {l.Passage:0.0} ({l.Status} {l.Why})");
                }
        output.WriteLine($"gap {gap}: read {least:0.00} to {most:0.00}");
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong for a {gap} u gap\n" + string.Join("\n", wrong.Take(12)));
    }

    [Fact]
    public void ACrateFromWallToWallLeavesNothingAtEveryTurn()
    {
        foreach (float turn in Turns)
            foreach (var shift in Shifts)
            {
                var l = Measured(Crate, 0f, turn, shift);
                Assert.True(l.Cut && l.Passage == 0f, $"turned {turn}, shifted {shift}: cut {l.Cut}, passage {l.Passage}");
            }
    }
}
