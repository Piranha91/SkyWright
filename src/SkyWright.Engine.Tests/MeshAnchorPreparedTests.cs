using System.Numerics;
using System.Text.Json;
using HousecarlCore;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class MeshAnchorPreparedTests
{
    static readonly Vec3 Zero = new(0, 0, 0);
    static readonly BodyExtent Body = new(0, 100, 12);
    static TriangleSoup Box(bool open = false)
    {
        Vector3[] vertices = { new(-20, -20, 0), new(20, -20, 0), new(20, 20, 0), new(-20, 20, 0),
            new(-20, -20, 100), new(20, -20, 100), new(20, 20, 100), new(-20, 20, 100) };
        int[] indices = { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };
        return new(vertices, open ? indices.Take(6).Concat(indices.Skip(12)).ToArray() : indices);
    }
    static string Json(AnchorResult value) => JsonSerializer.Serialize(value);
    static MeshAnchor.Prepared Prepare(TriangleSoup soup, string[]? tags, bool placed) => placed
        ? MeshAnchor.PreparePlaced(soup, tags, Zero, Zero, 1) : MeshAnchor.Prepare(soup, tags);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedQueriesKeepTheirOwnBodyAnchorAndHalfSpace(bool open)
    {
        var soup = Box(open); var prepared = MeshAnchor.Prepare(soup);
        Assert.Equal(open ? 0 : 1, prepared.ValidatedComponents);
        Assert.Equal(open ? 1 : 0, prepared.UnvalidatedComponents);
        var anchors = new[] { Vector3.Zero, new Vector3(25, 0, 0), new Vector3(200, 0, 0), new Vector3(0, 0, 50) };
        var bodies = new[] { Body, new BodyExtent(120, 140, 3) };
        HalfSpace?[] cuts = { null, new(Vector3.UnitX, 30), new(Vector3.UnitX, -10), null };
        foreach (var anchor in anchors)
        foreach (var body in bodies)
        foreach (var cut in cuts)
            Assert.Equal(Json(MeshAnchor.TestPlaced(soup, null, Zero, Zero, 1, anchor, body, cut)), Json(prepared.Test(anchor, body, cut)));
        Assert.Equal("meets", prepared.Test(new(25, 0, 0), Body).Decision);
        Assert.Equal("clear", prepared.Test(new(25, 0, 0), Body, new(Vector3.UnitX, 30)).Decision);
        Assert.Equal("meets", prepared.Test(new(25, 0, 0), Body).Decision);
        Assert.Equal(open ? "undecided" : "inside", prepared.Test(new(0, 0, 50), Body).Point);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedGeometryOwnsVerticesAndIndices(bool placed)
    {
        var soup = Box(); var prepared = Prepare(soup, null, placed); var anchor = new Vector3(25, 0, 0);
        string expected = Json(prepared.Test(anchor, Body));
        for (int i = 0; i < soup.Vertices.Length; i++) soup.Vertices[i] += new Vector3(1000, 0, 0);
        Assert.Equal(expected, Json(prepared.Test(anchor, Body)));
        Assert.Equal("clear", Prepare(soup, null, placed).Test(anchor, Body).Decision);
        Array.Fill(soup.Indices, 0);
        Assert.Equal(expected, Json(prepared.Test(anchor, Body)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparedMaterialTagsAreOwnedAndHiddenGeometryStaysAbsent(bool placed)
    {
        var soup = Box(); var tags = Enumerable.Repeat(SurfaceMaterial.Opaque, soup.TriangleCount).ToArray();
        var prepared = Prepare(soup, tags, placed); var anchor = new Vector3(25, 0, 0);
        Assert.Equal("meets", prepared.Test(anchor, Body).Decision);
        Array.Fill(tags, SurfaceMaterial.AlphaBlend);
        Assert.Equal("meets", prepared.Test(anchor, Body).Decision);
        Assert.Equal("undecided", Prepare(soup, tags, placed).Test(anchor, Body).Decision);
        Array.Fill(tags, SurfaceMaterial.NotDrawn);
        var hidden = Prepare(soup, tags, placed);
        Assert.Equal(0, hidden.TriangleCount);
        Assert.Equal("clear", hidden.Test(anchor, Body).Decision);
        Array.Fill(tags, SurfaceMaterial.Opaque);
        Assert.Equal(0, hidden.TriangleCount);
        Assert.Equal("clear", hidden.Test(anchor, Body).Decision);
    }

    [Fact]
    public void EachPlacementOwnsItsTransform()
    {
        var soup = Box(); var moved = MeshAnchor.PreparePlaced(soup, null, new(500, -300, 40), new(.2f, -.3f, 1.2f), 2);
        var origin = MeshAnchor.Prepare(soup);
        foreach (var anchor in new[] { Vector3.Zero, new Vector3(500, -300, 40), new Vector3(520, -280, 150) })
        {
            Assert.Equal(Json(MeshAnchor.TestPlaced(soup, null, new(500, -300, 40), new(.2f, -.3f, 1.2f), 2, anchor, Body)), Json(moved.Test(anchor, Body)));
            Assert.Equal(Json(MeshAnchor.TestPlaced(soup, null, Zero, Zero, 1, anchor, Body)), Json(origin.Test(anchor, Body)));
        }
        Assert.NotEqual(Json(origin.Test(Vector3.Zero, Body)), Json(moved.Test(Vector3.Zero, Body)));
    }

    [Fact]
    public void EmptyGeometryRetainsAbsentReadings()
    {
        var soup = new TriangleSoup(Array.Empty<Vector3>(), Array.Empty<int>()); var prepared = MeshAnchor.Prepare(soup);
        var answer = prepared.Test(Vector3.Zero, Body);
        Assert.Equal(0, prepared.ValidatedComponents); Assert.Equal(0, prepared.UnvalidatedComponents);
        Assert.Equal("outside", answer.Point); Assert.Equal("clear", answer.Decision);
        Assert.Empty(answer.LineCrossingHeights); Assert.Null(answer.LineInsideLength); Assert.Null(answer.BodyClearance);
        Assert.Equal(Json(MeshAnchor.TestPlaced(soup, null, Zero, Zero, 1, Vector3.Zero, Body)), Json(answer));
    }

    [Fact]
    public void CancelledPreparationPublishesNoAnswer()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => MeshAnchor.Prepare(Box(), cancellationToken: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => MeshAnchor.PreparePlaced(Box(), null, Zero, Zero, 1, cancellation.Token));
    }
}
