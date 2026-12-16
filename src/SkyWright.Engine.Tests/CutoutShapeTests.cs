using System.Numerics;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class CutoutShapeTests
{
    static readonly ShapeAlphaRule Rule = new(0, "cutout", SurfaceMaterial.AlphaTest, true, true, 128, 4,
        1, true, 1, 1, 0, 0, TextureWrap.Repeat, TextureWrap.Clamp, "cutout.dds", false, null);
    static readonly AlphaPlane Plane = new(2, 1, [128, 255]);
    static readonly CutoutShape Shape = new(Rule, 4, [new(.25f, 0), new(.75f, 0), new(.75f, 0)], [1, 1, 0]);

    [Fact]
    public void ThresholdUsesTheStatedComparison()
    {
        Assert.False(Shape.Passes(Plane, 4, 5, 6, 0, 0));
        Assert.True((Shape with { Rule = Rule with { TestFunction = 6 } }).Passes(Plane, 4, 5, 6, 0, 0));
    }

    [Fact]
    public void InterpolatesUvAndVertexAlphaBeforeTesting()
    {
        Assert.True(Shape.Passes(Plane, 4, 5, 6, .5, 0));
        Assert.False(Shape.Passes(Plane, 4, 5, 6, 0, .5));
        Assert.False((Shape with { Rule = Rule with { MaterialAlpha = .5f } }).Passes(Plane, 4, 5, 6, 1, 0));
        Assert.False((Shape with { Rule = Rule with { UOffset = .5f } }).Passes(Plane, 4, 5, 6, 1, 0));
    }

    [Fact]
    public void UnavailableSamplesDoNotDecide()
    {
        Assert.Null(Shape.Passes(null, 4, 5, 6, 1, 0));
        Assert.Null(Shape.Passes(Plane, 0, 1, 2, 1, 0));
        Assert.Null((Shape with { Rule = Rule with { TestFunction = 0 } }).Passes(Plane, 4, 5, 6, 1, 0));
        Assert.Null((Shape with { UV = null }).Passes(Plane, 4, 5, 6, 1, 0));
    }
}
