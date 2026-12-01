using System.Numerics;
using SkyRender;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The textures the read-ahead resolves ahead of a build (TexturedScene.LoopTextures): only what the reference
/// loop can ask for, so a texture of a shape the build omits is never extracted, and its failure never reaches the census.</summary>
public sealed class SceneLoopTexturesTests
{
    static NifMeshBuilder.BuiltMesh Shape(string name = "s", bool effect = false, uint sf1 = 0, uint sf2 = 0, uint shaderType = 1,
        bool alphaTest = false, string? grey = null, int vertices = 3, params (int Slot, string Path)[] slots) => new()
    {
        ShapeName = name, Positions = new Vector3[vertices], Indices = vertices > 0 ? [0, 1, 2] : [],
        Normals = [], Tangents = [], Bitangents = [], TextureCoordinates = [],
        TexturePaths = slots.ToDictionary(s => s.Slot, s => s.Path),
        HasEffectShader = effect, ShaderFlags1 = sf1, ShaderFlags2 = sf2, ShaderType = shaderType, HasAlphaTest = alphaTest,
        EffectGreyscaleTexture = grey,
    };

    static string[] Loop(NifMeshBuilder.BuiltMesh b, bool marker = false, bool keepFx = false, bool fxStatic = false, bool depth = false)
        => TexturedScene.LoopTextures(b, marker, keepFx, fxStatic, depth).ToArray();

    static readonly (int, string)[] All = [(0, "d.dds"), (1, "d_n.dds"), (2, "g.dds"), (3, "h.dds"), (4, "e.dds"), (5, "m.dds"), (7, "b.dds")];

    [Fact]
    public void A_plain_shape_asks_for_its_diffuse_and_normal_map_only()
        => Assert.Equal(new[] { "d.dds", "d_n.dds" }, Loop(Shape(slots: All)));

    [Fact]
    public void Glow_and_environment_maps_are_asked_for_only_under_their_flags()
    {
        const uint ownEmit = 1u << 22, envMap = 1u << 7, glowMap = 1u << 6;
        Assert.Equal(new[] { "d.dds", "d_n.dds", "g.dds", "e.dds", "m.dds" }, Loop(Shape(sf1: ownEmit | envMap, sf2: glowMap, slots: All)));
        Assert.Equal(new[] { "d.dds", "d_n.dds", "e.dds", "m.dds" }, Loop(Shape(sf1: ownEmit | envMap, sf2: glowMap, shaderType: 5, slots: All)));   // skin: no glow
        Assert.Equal(new[] { "d.dds", "d_n.dds" }, Loop(Shape(sf1: ownEmit, slots: All)));   // own-emit without the glow-map flag
    }

    [Fact]
    public void Shapes_the_build_omits_ask_for_nothing()
    {
        Assert.Empty(Loop(Shape(effect: true, slots: All)));                                  // an effect shape, no --fx
        Assert.Empty(Loop(Shape(slots: [(0, "warp_n.dds"), (1, "warp_n.dds")])));            // a normal map as the diffuse
        Assert.Empty(Loop(Shape(name: "EditorMarker:0", slots: All)));                       // an editor marker, no marker ref
        Assert.Empty(Loop(Shape(vertices: 0, slots: All)));                                  // no geometry
        Assert.Equal(new[] { "d.dds", "d_n.dds" }, Loop(Shape(name: "EditorMarker:0", slots: All), marker: true));
    }

    [Fact]
    public void An_effect_shape_drawn_frozen_asks_for_its_diffuse_and_palette()
        => Assert.Equal(new[] { "d.dds", "d_n.dds", "p.dds" }, Loop(Shape(effect: true, grey: "p.dds", slots: All), fxStatic: true));

    [Fact]
    public void A_depth_measurement_asks_only_for_alpha_tested_diffuses()
    {
        Assert.Empty(Loop(Shape(slots: All), depth: true));
        Assert.Equal(new[] { "d.dds" }, Loop(Shape(alphaTest: true, slots: All), depth: true));
    }
}
