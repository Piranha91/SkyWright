using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Structs;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class NifShapeShaderTests
{
    // One triangle per shape, with an ordinary lit surface immediately after the heat haze.
    static byte[] MixedMesh()
    {
        var version = new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };
        var file = new NifFile();
        file.Create(version, withRootNode: true);
        var root = file.GetRootNodes().First();
        root.Flags_ui = 0xE;

        void Add(string name, BSShaderProperty? shader, bool hidden = false)
        {
            var shape = new BSTriShape { Name = new NiStringRef(name), Flags_ui = hidden ? 0xFu : 0xEu, Scale = 1f };
            shape.Create(version, new() { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
                new() { new Triangle(0, 1, 2) }, new(), new());
            shape.IsSkinned = false;
            if (shader is not null) shape.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(file.AddBlock(shader));
            root.Children.AddBlockRef(file.AddBlock(shape));
        }

        Add("Waterfall", null);
        Add("Haze", new BSLightingShaderProperty { ShaderFlags_SSPF1 = SkyrimShaderPropertyFlags1.Refraction });
        Add("Rock", new BSLightingShaderProperty { ShaderFlags_SSPF1 = 0, ShaderFlags_SSPF2 = SkyrimShaderPropertyFlags2.Double_Sided });
        Add("Hidden", new BSLightingShaderProperty(), hidden: true);
        Add("Glow", new BSEffectShaderProperty());

        using var stream = new MemoryStream();
        Assert.Equal(0, file.Save(stream));
        return stream.ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShaderFlagsBelongToTheirOwnShape(bool triangles)
    {
        var result = NifGeometry.Measure(MixedMesh(), includeTriangles: triangles);
        Assert.Null(result.Error);
        var model = Assert.IsType<NifGeometryModel>(result.Model);
        Assert.Equal(5, model.Shapes.Count);
        var shapes = model.Shapes.ToDictionary(s => s.Name);
        Assert.Equal("Waterfall", Assert.Single(model.Shapes, s => s.NoShader).Name);
        Assert.Equal("Haze", Assert.Single(model.Shapes, s => s.Refraction).Name);
        Assert.Equal("Hidden", Assert.Single(model.Shapes, s => s.Hidden).Name);
        Assert.Equal("Glow", Assert.Single(model.Shapes, s => s.Effect).Name);
        Assert.True(shapes["Rock"].DoubleSided);
        if (triangles)
            Assert.Equal(Enumerable.Range(0, 5), model.SoupShapeOfTriangle);
    }
}
