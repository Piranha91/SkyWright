using System.Numerics;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class MeshColumnIndexTests
{
    static (Vector3[] V, int[] I, string?[] Materials) Scene() =>
    (
        new Vector3[] {
            new(-8192, -8192, 0), new(8192, -8192, 0), new(-8192, 8192, 0), // large up-facing floor
            new(-8192, -8192, 200), new(-8192, 8192, 200), new(8192, -8192, 200), // down-facing ceiling
            new(-16, -16, 0), new(-16, 16, 0), new(16, -16, 0), // small coplanar opposite-facing decoy
            new(0, -50000, -100), new(0, 50000, -100), new(0, -50000, 400), // long wall
        }, Enumerable.Range(0, 12).ToArray(), new string?[] { "stone", "stone", "wood", "wall" }
    );

    static MeshColumnIndex Index(float cell = 64)
    { var (v, i, m) = Scene(); return MeshColumnIndex.Build(v, i, cell, m); }

    static Aabb Box(float x, float y, float lo, float hi) => new(new(x - 2, y - 2, lo), new(x + 2, y + 2, hi), false);

    [Fact]
    public void LargeFloorAndCeilingRemainInPointQueries()
    {
        var index = Index(); var surfaces = new List<(float Z, bool Up)>(); index.SurfacesAt(-2000, -1000, surfaces);
        Assert.Equal(new[] { (0f, true), (200f, false) }, surfaces.OrderBy(s => s.Z));
        Assert.Equal((0f, 200f, true), index.SurfaceSpan(-2000, -1000));
        Assert.Equal(ColumnPosition.Above, index.Classify(new(-2000, -1000, 100)));
        Assert.Equal(ColumnPosition.Below, index.Classify(new(-2000, -1000, -100)));
        Assert.Equal(ColumnPosition.Outside, index.Classify(new(8000, 8000, 100)));
        Assert.False(index.SurfaceSpan(8000, 8000).Any);
    }

    [Fact]
    public void LargeTrianglesParticipateInEveryVolumeQuery()
    {
        var index = Index();
        Assert.True(index.BlocksColumn(Box(-2000, -1000, -1, 1)));
        Assert.False(index.BlocksColumn(Box(-2000, -1000, 80, 120)));
        Assert.True(index.IntersectsDiscInSlab(-2000, -1000, 2, -1, 1));
        Assert.False(index.IntersectsDiscInSlab(-2000, -1000, 2, 80, 120));
        Assert.Equal(200f, index.LowestSurfaceInDisc(-2000, -1000, 2, 20));
        Assert.True(index.BlocksColumn(Box(0, -20000, 0, 20))); // the wide wall, outside the floor's bounds
        Assert.True(index.IntersectsDiscInSlab(0, -20000, 2, 0, 20));
    }

    [Fact]
    public void CoarseAndFineBucketsPreserveMaterialQuantifiersAndDeduplicate()
    {
        var index = Index();
        Assert.True(index.IntersectsDiscInSlab(-2000, -1000, 2, -1, 1, m => m == "stone", out bool stone));
        Assert.True(stone);
        Assert.True(index.IntersectsDiscInSlab(-5, -5, 2, -1, 1, m => m == "stone", out bool mixed));
        Assert.False(mixed);
        Vector3 a = new(-100, -100, -1), b = new(100, -100, -1), c = new(-100, 100, -1);
        int expected = Index(4096).CountSurfaceCrossings(a, b, c, clearance: 0, height: 2, inset: 0);
        Assert.True(expected > 0);
        Assert.Equal(expected, index.CountSurfaceCrossings(a, b, c, clearance: 0, height: 2, inset: 0));
        Assert.Equal(1, index.CountSurfaceCrossings(a, b, c, clearance: 0, height: 2, inset: 0, stopAfter: 1));
    }

    [Fact]
    public void CoplanarFacingTiesKeepSourceOrderAcrossLevels()
    {
        // Fine buckets are visited first, but the earlier coarse up-face still owns the exact tie.
        Assert.Equal(ColumnPosition.Above, Index().Classify(new(-5, -5, 10), tolerance: 0));
        Assert.Equal(Index(4096).Classify(new(-5, -5, 10), 0), Index().Classify(new(-5, -5, 10), 0));
    }

    [Fact]
    public void LongDiagonalSliverIsRetainedWithoutFillingItsBoundingBox()
    {
        var index = MeshColumnIndex.Build(new Vector3[] { new(-8192, -8192, 50), new(8192, 8192, 50), new(8192, 8191, 50) }, new[] { 0, 1, 2 });
        Assert.Equal((50f, 50f, true), index.SurfaceSpan(0, -.25f));
        Assert.False(index.SurfaceSpan(0, 10).Any);
        Assert.True(index.BlocksColumn(Box(0, -.25f, 49, 51)));
        Assert.False(index.BlocksColumn(Box(0, 10, 49, 51)));
    }

    [Fact]
    public void GiantTriangleUsesBoundedStorageInsteadOfBeingDropped()
    {
        var index = MeshColumnIndex.Build(new Vector3[] { new(-1000000, -1000000, 10), new(1000000, -1000000, 10), new(-1000000, 1000000, 10) }, new[] { 0, 1, 2 });
        Assert.InRange(index.BucketCount, 1, 1024);
        Assert.Equal((10f, 10f, true), index.SurfaceSpan(-500000, -500000));
        Assert.False(index.SurfaceSpan(500000, 500000).Any);
    }

    [Theory]
    [InlineData(-20000f)]
    [InlineData(20000f)]
    public void TranslatedTrianglesKeepTheirOuterCoarseBuckets(float offset)
    {
        var shift = new Vector3(offset, offset, 0);
        var v = new Vector3[] { new(-8192, -8192, 0), new(8192, -8192, 0), new(-8192, 8192, 0) }.Select(p => p + shift).ToArray();
        var index = MeshColumnIndex.Build(v, new[] { 0, 1, 2 });
        Assert.Equal((0f, 0f, true), index.SurfaceSpan(offset + 8000, offset - 8100));
        Assert.Equal((0f, 0f, true), index.SurfaceSpan(offset - 8100, offset + 8000));
        Assert.False(index.SurfaceSpan(offset + 8100, offset + 8000).Any);
    }

    [Fact]
    public void ExactQueriesAgreeWithAnIndexThatFitsAllGeometryAtOneLevel()
    {
        var index = Index(); var reference = Index(4096);
        foreach (float x in new[] { -8200f, -2000, -65, -5, 0, 64, 2000, 8200 })
        foreach (float y in new[] { -8200f, -1000, -65, -5, 0, 64, 1000, 8200 })
        {
            Assert.Equal(reference.SurfaceSpan(x, y), index.SurfaceSpan(x, y));
            Assert.Equal(reference.Classify(new(x, y, 100)), index.Classify(new(x, y, 100)));
            Assert.Equal(reference.BlocksColumn(Box(x, y, -1, 1)), index.BlocksColumn(Box(x, y, -1, 1)));
            Assert.Equal(reference.IntersectsDiscInSlab(x, y, 4, -1, 1), index.IntersectsDiscInSlab(x, y, 4, -1, 1));
            Assert.Equal(reference.LowestSurfaceInDisc(x, y, 4, 20), index.LowestSurfaceInDisc(x, y, 4, 20));
        }
    }

    [Fact]
    public void SeveranceUsesLargeSurfacesAndRemainsStableAcrossRepeatedQueries()
    {
        Vector3 a = new(-128, -128, -80), b = new(128, -128, -80), c = new(-128, 128, -80);
        var index = Index(); var expected = Index(4096).MeasureSeverance(a, b, c, inset: 0, step: 16);
        Assert.True(expected.Judged);
        Assert.True(expected.Blocked > 0);
        Assert.Equal(expected, index.MeasureSeverance(a, b, c, inset: 0, step: 16));
        Assert.Equal(expected, index.MeasureSeverance(a, b, c, inset: 0, step: 16));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PointQueriesAllocateNoPerCallCursors(bool wide)
    {
        var index = wide ? Index() : MeshColumnIndex.Build(new Vector3[] { new(-16, -16, 0), new(16, -16, 0), new(-16, 16, 0) }, new[] { 0, 1, 2 });
        var surfaces = new List<(float Z, bool Up)>(4);
        for (int i = 0; i < 16; i++)
        { index.SurfaceSpan(-5, -5); index.Classify(new(-5, -5, 10)); surfaces.Clear(); index.SurfacesAt(-5, -5, surfaces); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1024; i++)
        { index.SurfaceSpan(-5, -5); index.Classify(new(-5, -5, 10)); surfaces.Clear(); index.SurfacesAt(-5, -5, surfaces); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.NotEmpty(surfaces);
        Assert.Equal(0L, allocated);
    }
}
