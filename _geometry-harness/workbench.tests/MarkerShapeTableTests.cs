using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 38: which shape each kind of place takes in the Markers layer (<see cref="MarkerShapeTable"/>, its one owner).</summary>
public sealed class MarkerShapeTableTests
{
    static readonly FormKey Key = new(ModKey.FromNameAndExtension("Skyrim.esm"), 0x800), Base = new(ModKey.FromNameAndExtension("Skyrim.esm"), 0x34);

    static MarkerPlace Place(bool marker, string? type, string? edid = null, string? model = null, string? light = null, PlacedPrimitiveInfo? prim = null) =>
        new(Key, Vector3.Zero, new Vec3(0, 0, 0), marker, MarkerPlace.KindOf(marker, edid, type), Base, edid, 1f, model, type, light, prim);

    [Theory]
    [InlineData("XMarker", "MarkerX.nif", @"meshes\MarkerX.nif")]
    [InlineData("XMarkerHeading", "MarkerXHeading.nif", @"meshes\MarkerXHeading.nif")]
    [InlineData("COCMarkerHeading", "MarkerCOCHeading.nif", @"meshes\MarkerCOCHeading.nif")]
    [InlineData("MapMarker", "Marker_Map.nif", @"meshes\Marker_Map.nif")]
    [InlineData("CW1MeleeCloseDefender", @"Markers\CivilWarMarkers\CWDefMelee01A.nif", @"meshes\Markers\CivilWarMarkers\CWDefMelee01A.nif")]
    [InlineData("DragonMarker", @"Meshes\Markers\Marker_DragonLanding.nif", @"Meshes\Markers\Marker_DragonLanding.nif")]
    public void An_editor_marker_with_a_model_is_drawn_as_that_model(string edid, string model, string mesh)
    {
        var s = MarkerShapeTable.For(Place(true, "Static", edid, model));
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, mesh), s);
        Assert.Equal(MarkerDraw.Stem, s.Fallback(true).Draw);           // a model it cannot read falls back to the stem
    }

    [Fact]
    public void Furniture_activator_and_door_markers_are_drawn_as_their_models()
    {
        foreach (var type in new[] { "Furniture", "Activator", "Door" })
            Assert.Equal(new MarkerShape(MarkerDraw.Mesh, @"meshes\Furniture\SitMarker.nif"), MarkerShapeTable.For(Place(true, type, "ChairMarker", @"Furniture\SitMarker.nif")));
    }

    [Theory]
    [InlineData("omni", @"meshes\marker_light.nif")]
    [InlineData("shadow omni", @"meshes\marker_lightshadow.nif")]
    [InlineData("shadow hemisphere", @"meshes\marker_halfomni.nif")]
    [InlineData("spot", @"meshes\marker_spotlightnoshadow.nif")]
    [InlineData("shadow spot", @"meshes\marker_spotlight.nif")]
    [InlineData(null, @"meshes\marker_light.nif")]
    public void A_light_with_no_model_takes_its_kinds_light_marker(string? kind, string mesh) =>
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, mesh), MarkerShapeTable.For(Place(false, "Light", "TorchLight", light: kind)));

    [Theory]
    [InlineData("IdleMarker", @"meshes\marker_idle.nif")]
    [InlineData("SoundMarker", @"meshes\marker_sound.nif")]
    [InlineData("TextureSet", @"meshes\marker_decal.nif")]
    public void Idle_sound_and_decal_take_the_editors_markers(string type, string mesh)
    {
        var s = MarkerShapeTable.For(Place(false, type, "Thing"));
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, mesh), s);
        Assert.Equal(MarkerDraw.Diamond, s.Fallback(false).Draw);       // a mesh it cannot read falls back to the diamond
    }

    [Fact]
    public void A_trigger_with_no_model_is_its_primitives_volume()
    {
        Assert.Equal(MarkerDraw.Volume, MarkerShapeTable.For(Place(false, "Activator", "DefaultBlankTrigger", prim: new("Box", new Vec3(256, 256, 128), new Vec3(1, 0.5f, 0)))).Draw);
        Assert.Equal(MarkerDraw.Volume, MarkerShapeTable.For(Place(false, "Activator", "SphereTrigger", prim: new("Sphere", new Vec3(200, 200, 200)))).Draw);
        // a portal box belongs to the Planes layer, and a flat or empty primitive has no volume to draw
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, "Activator", "T", prim: new("PortalBox", new Vec3(256, 2, 128)))).Draw);
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, "Activator", "T", prim: new("Box", new Vec3(256, 256, 0)))).Draw);
    }

    [Fact]
    public void A_place_with_no_shape_stays_a_diamond_or_a_stem()
    {
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, "Static", "NoModelStatic")).Draw);
        // a static with no model stays a diamond even with a primitive of its own: only a trigger (an activator) is a volume
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, "Static", "S", prim: new("Box", new Vec3(256, 256, 128)))).Draw);
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, null)).Draw);               // "Other, no model"
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, "Activator", "NoModelActivator")).Draw);
        Assert.Equal(MarkerDraw.Stem, MarkerShapeTable.For(Place(true, "Static", "XMarker")).Draw);     // a marker whose model was not read
    }

    [Fact]
    public void A_box_volume_spans_half_its_full_bounds_each_way()
    {
        var tris = MarkerGizmos.BoxTriangles(new Vector3(128, 64, 32)).ToList();
        Assert.Equal(12, tris.Count);
        var all = tris.SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }).ToList();
        Assert.Equal(new Vector3(-128, -64, -32), all.Aggregate(Vector3.Min));
        Assert.Equal(new Vector3(128, 64, 32), all.Aggregate(Vector3.Max));
        foreach (var (a, b, c) in tris)                                      // every face is wound outward
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3f) > 0);
    }
}
