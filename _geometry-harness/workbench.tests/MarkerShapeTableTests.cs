using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 38: which shape each kind of place takes in the Markers layer (<see cref="MarkerShapeTable"/>, its one owner).</summary>
public sealed class MarkerShapeTableTests
{
    const string PAD = @"Meshes\Markers\Marker_DragonLanding.nif";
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
    public void A_dragon_landing_marker_is_its_pad_or_the_tinted_dragon_with_the_pad_instead()
    {
        var landing = Place(true, "Static", "DragonMarker", PAD);
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, PAD), MarkerShapeTable.For(landing));                       // the default
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, PAD), MarkerShapeTable.For(landing, DragonLanding.Pad));
        var dragon = MarkerShapeTable.For(landing, DragonLanding.Dragon);
        Assert.Equal(new MarkerShape(MarkerDraw.Mesh, MarkerShapeTable.DragonMesh, MarkerShapeTable.DragonTint, PAD), dragon);
        Assert.Equal(MarkerDraw.Stem, dragon.Fallback(true).Draw);                                                 // neither readable
        // the choice changes the landing marker alone
        foreach (var other in new[] { Place(true, "Static", "XMarker", "MarkerX.nif"), Place(false, "Light", "L", light: "spot"), Place(true, "Static", "XMarker") })
            Assert.Equal(MarkerShapeTable.For(other), MarkerShapeTable.For(other, DragonLanding.Dragon));
    }

    static MarkerShapesRead Tri(float size, Vector4 colour) =>
        new([new ColouredTriangle(new(-size, -size, 0), new(size, -size, 0), new(0, size, 0), colour)], 1, null);

    [Fact]
    public void A_perch_draws_only_editor_shapes_and_keeps_an_unread_marker_selectable()
    {
        var place = Place(false, "Furniture", "Renamed", @"actors\dragon\MarkerTowerIdle.nif") with { DragonInteraction = "Tower perch", Kind = "Tower perch" };
        var shape = MarkerShapeTable.For(place, DragonLanding.Dragon);
        Assert.True(shape.EditorOnly); Assert.Equal(MarkerDraw.Mesh, shape.Draw);
        var gizmos = new MarkerGizmos([place]);
        var editor = Tri(10, new(1, 0, 0, 0.5f)).Triangles.Single() with { EditorMarker = true };
        var physical = Tri(1000, new(0, 1, 0, 0.5f)).Triangles.Single();
        gizmos.UseMeshes(new Dictionary<string, MarkerShapesRead> { [shape.Mesh!] = new([editor, physical], 2, null) });
        Assert.Equal(1, gizmos.ShapeTriangles);
        Assert.Equal(20 * MathF.Sqrt(2), gizmos.KindSamples().Single().Size, 1f);
        // Removing the sole editor shape must not expose the physical model as a marker or lose the spot.
        var missing = new MarkerGizmos([place]);
        var fallback = missing.UseMeshes(new Dictionary<string, MarkerShapesRead> { [shape.Mesh!] = new([physical], 1, null) });
        Assert.Contains("has no editor-marker shapes", Assert.Single(fallback));
        Assert.Equal(MarkerDraw.Diamond, missing.DrawnAs(0));
        Assert.Equal(1, missing.Shown);
        Assert.False(MarkerShapeTable.For(place with { DragonInteraction = null }).EditorOnly);
    }

    [Fact]
    public void Renderer_classification_uses_winning_flags_and_does_not_turn_the_physical_base_into_a_marker()
    {
        var meshes = new Dictionary<FormKey, string>(); var markers = new HashSet<FormKey>();
        var ids = new Dictionary<FormKey, string>(); var types = new Dictionary<FormKey, string>();
        var bounds = new Dictionary<FormKey, (Vec3, Vec3)>(); var dragons = new Dictionary<FormKey, string>();
        var furniture = new Mutagen.Bethesda.Skyrim.Furniture(Base, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE)
            { Model = new() { File = "Mixed.nif" }, Flags = Mutagen.Bethesda.Skyrim.Furniture.Flag.IsPerch };
        ViewProbe.RenderBaseFacts.Note(furniture, meshes, markers, ids, types, bounds, dragonInteractions: dragons);
        Assert.Equal("Dragon perch", dragons[Base]); Assert.DoesNotContain(Base, markers); Assert.Equal("Mixed.nif", meshes[Base]);
        furniture.Flags = 0; furniture.EditorID = "DragonPerch";
        ViewProbe.RenderBaseFacts.Note(furniture, meshes, markers, ids, types, bounds, dragonInteractions: dragons);
        Assert.Empty(dragons); Assert.Equal("Mixed.nif", meshes[Base]);
    }

    [Fact]
    public void The_dragon_choice_redraws_the_markers_from_the_meshes_read_and_falls_back_to_the_pad()
    {
        var at = new MarkerPlace(Key, new Vector3(100, 200, 0), new Vec3(0, 0, 0), true, "DragonMarker", Base, "DragonMarker", 2f, PAD, "Static", null, null);
        var g = new MarkerGizmos(new[] { at });
        string padMesh = MarkerShapeTable.MeshPath(PAD);
        Assert.Equal(new[] { padMesh }, g.MeshesToRead());
        Assert.Empty(g.UseMeshes(new Dictionary<string, MarkerShapesRead> { [padMesh] = Tri(700, new(0.77f, 0.23f, 0.17f, 0.25f)) }));
        Assert.Equal(padMesh, g.KindSamples().Single().DrawnAs);
        Assert.Equal(2800f * MathF.Sqrt(2f), g.KindSamples().Single().Size, 1f);         // placed at the reference's scale

        g.Choose(DragonLanding.Dragon);                                                      // only the dragon is still to read
        Assert.Equal(new[] { MarkerShapeTable.DragonMesh }, g.MeshesToRead());
        Assert.Empty(g.MeshesToRead());                                                      // asked for once
        Assert.Equal(padMesh, g.KindSamples().Single().DrawnAs);                            // the pad until the dragon is read
        Assert.Empty(g.UseMeshes(new Dictionary<string, MarkerShapesRead> { [MarkerShapeTable.DragonMesh] = Tri(900, new(0.7f, 0.7f, 0.7f, 0.5f)) }));
        Assert.Equal(MarkerShapeTable.DragonMesh, g.KindSamples().Single().DrawnAs);

        g.Choose(DragonLanding.Pad);                                                         // back: nothing read again
        Assert.Empty(g.MeshesToRead());
        Assert.Equal(padMesh, g.KindSamples().Single().DrawnAs);

        // a dragon model that cannot be read: the pad instead, said once
        var h = new MarkerGizmos(new[] { at }, DragonLanding.Dragon);
        Assert.Equal(new[] { MarkerShapeTable.DragonMesh, padMesh }, h.MeshesToRead().Order(StringComparer.OrdinalIgnoreCase).ToArray());
        var said = h.UseMeshes(new Dictionary<string, MarkerShapesRead>
        {
            [MarkerShapeTable.DragonMesh] = new([], 0, "is not in the game's files"),
            [padMesh] = Tri(700, new(0.77f, 0.23f, 0.17f, 0.25f)),
        });
        Assert.Equal("The Markers layer draws DragonMarker as Marker_DragonLanding.nif: its shape " + MarkerShapeTable.DragonMesh + " is not in the game's files.", Assert.Single(said));
        Assert.Equal(padMesh, h.KindSamples().Single().DrawnAs);
        Assert.Empty(h.UseMeshes(new Dictionary<string, MarkerShapesRead>()));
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
