using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 47: a collision box and a navcut box (the Creation Kit's CollisionMarker with a box of its own) are drawn
/// as their boxes at real size, the record's bounds being full extents, and told apart: a navcut box is its own kind and
/// colour. Which box is a navcut box is the record's collision layer (<see cref="NavcutLayers"/>).</summary>
[Trait("tier", "unit")]
public sealed class CollisionBoxMarkerTests
{
    static readonly FormKey Key = new(ModKey.FromNameAndExtension("SurWR.esp"), 0x62918), CollisionMarker = new(ModKey.FromNameAndExtension("Skyrim.esm"), 0x21);
    // 062918:SurWR.esp's own box, as the record gives it (full extents)
    static readonly PlacedPrimitiveInfo Box062918 = new("Box", new Vec3(208.52f, 481.43f, 160.09f), new Vec3(1f, 1f, 0f));

    static MarkerPlace Place(bool navcut, Vec3? turn = null, float scale = 1f, string edid = MarkerShapeTable.CollisionMarker) =>
        new(Key, new Vector3(1000, 2000, 300), turn ?? new Vec3(0, 0, 0), false,
            MarkerShapeTable.BoxKind(edid, Box062918, navcut) ?? MarkerPlace.KindOf(false, edid, "Static"),
            CollisionMarker, edid, scale, null, "Static", null, Box062918, navcut);

    [Fact]
    public void ACollisionBoxAndANavcutBoxAreVolumesOfTheirOwnKindAndColour()
    {
        var box = Place(navcut: false); var cut = Place(navcut: true);
        Assert.Equal(MarkerDraw.Volume, MarkerShapeTable.For(box).Draw);
        Assert.Equal(MarkerDraw.Volume, MarkerShapeTable.For(cut).Draw);
        Assert.Equal("Collision box", box.Kind);
        Assert.Equal("Navcut box", cut.Kind);
        Assert.Equal(MarkerShapeTable.CollisionBoxColour, MarkerShapeTable.VolumeColourOf(box));   // its kind's colour (item 64), not its primitive's yellow
        Assert.NotEqual(new Vector3(1, 1, 0), MarkerShapeTable.VolumeColourOf(box));
        Assert.Equal(MarkerShapeTable.NavcutBoxColour, MarkerShapeTable.VolumeColourOf(cut));
        Assert.NotEqual(MarkerShapeTable.VolumeColourOf(box), MarkerShapeTable.VolumeColourOf(cut));
        // another static with a box keeps its diamond: only the collision marker is a collision box
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, edid: "SomeStatic")).Draw);
        // C12: a navcut box is one by its layer, whatever its base: another static with a box on a navmesh-obstacle layer
        var other = Place(true, edid: "SomeStatic");
        Assert.Equal(MarkerDraw.Volume, MarkerShapeTable.For(other).Draw);
        Assert.Equal("Navcut box", other.Kind);
        Assert.Equal(MarkerShapeTable.NavcutBoxColour, MarkerShapeTable.VolumeColourOf(other));
        var gizmos = new MarkerGizmos([box, cut with { Key = new(Key.ModKey, 0x76FB8) }]);
        Assert.Equal(1, gizmos.Showing("Collision box"));
        Assert.Equal(1, gizmos.Showing("Navcut box"));
        Assert.Equal(MarkerDraw.Volume, gizmos.DrawnAs(0));
    }

    [Fact]
    public void TheBoxIsItsRecordsSizeHalfEachWayFromWhereItStands()
    {
        static (Vector3 Min, Vector3 Max) Extent(MarkerPlace p)
        {
            var v = MarkerGizmos.VolumeTriangles(p).SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }).ToList();
            return (v.Aggregate(Vector3.Min), v.Aggregate(Vector3.Max));
        }
        var (min, max) = Extent(Place(false));
        Assert.Equal(new Vector3(1000 - 104.26f, 2000 - 240.715f, 300 - 80.045f), min);
        Assert.Equal(new Vector3(1000 + 104.26f, 2000 + 240.715f, 300 + 80.045f), max);
        var (smin, smax) = Extent(Place(false, scale: 2f));                                  // scaled as the reference is
        Assert.Equal(2 * 208.52f, smax.X - smin.X, 2);
        var (tmin, tmax) = Extent(Place(false, turn: new Vec3(0, 0, MathF.PI / 2)));         // turned a quarter: wide becomes deep
        Assert.Equal(481.43f, tmax.X - tmin.X, 2);
        Assert.Equal(208.52f, tmax.Y - tmin.Y, 2);
    }

    /// <summary>C13: a box is drawn with its 12 edges solid (its faces faint), the edges on the faces' corners; and every
    /// colour the layer draws is one group the key names, its swatch the colour drawn, with the places drawn in it.</summary>
    [Fact]
    public void ABoxHasTwelveEdgesOnItsCornersAndEachColourDrawnIsOneKeyGroup()
    {
        var p = Place(false, turn: new Vec3(0, 0, 0.3f));
        var edges = MarkerGizmos.VolumeEdges(p).ToList();
        Assert.Equal(12, edges.Count);
        var corners = MarkerGizmos.VolumeTriangles(p).SelectMany(t => new[] { t.Item1, t.Item2, t.Item3 }).ToList();
        foreach (var (a, b) in edges)
        {
            Assert.Contains(corners, c => Vector3.Distance(c, a) < 0.01f);
            Assert.Contains(corners, c => Vector3.Distance(c, b) < 0.01f);
        }
        // each edge one of the box's three sizes long
        var sizes = new[] { 208.52f, 481.43f, 160.09f };
        Assert.All(edges, e => Assert.Contains(sizes, s => MathF.Abs(Vector3.Distance(e.A, e.B) - s) < 0.01f));
        Assert.Equal(4, edges.Count(e => MathF.Abs(Vector3.Distance(e.A, e.B) - 481.43f) < 0.01f));
        Assert.Empty(MarkerGizmos.VolumeEdges(p with { Primitive = new("Sphere", new Vec3(100, 100, 100)) }));

        var red = Place(false) with { Key = new(Key.ModKey, 0x1), Primitive = Box062918 with { Colour = new Vec3(1f, 0f, 0f) } };
        var g = new MarkerGizmos([Place(false), Place(true) with { Key = new(Key.ModKey, 0x76FB8) }, red, Place(false) with { Key = new(Key.ModKey, 0x2) }]);
        var groups = g.ColourGroups;
        // item 64: one kind is one colour, whatever its record's primitive says, so the red-primitive box joins the others
        Assert.Equal(2, groups.Count);
        var boxes = Assert.Single(groups, x => x.Kind == "Collision box");
        Assert.Equal(new OpenTK.Mathematics.Vector3(MarkerShapeTable.CollisionBoxColour.X, MarkerShapeTable.CollisionBoxColour.Y, MarkerShapeTable.CollisionBoxColour.Z), boxes.Colour);
        Assert.Equal(3, boxes.Places.Count);
        Assert.Contains(red.Key, boxes.Places);
        var cut = Assert.Single(groups, x => x.Kind == "Navcut box");
        Assert.Equal(new OpenTK.Mathematics.Vector3(MarkerShapeTable.NavcutBoxColour.X, MarkerShapeTable.NavcutBoxColour.Y, MarkerShapeTable.NavcutBoxColour.Z), cut.Colour);
        Assert.All(groups, x => Assert.True(x.Volume));
    }

    [Fact]
    public void ANavcutBoxIsOneOnANavmeshObstacleLayer()
    {
        var layers = new Dictionary<uint, bool> { [49] = true, [35] = false };               // L_NAVCUT, L_COLLISIONBOX
        Assert.True(NavcutLayers.IsNavcut(49, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(35, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(null, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(7, i => layers.GetValueOrDefault(i)));             // a layer the table does not hold
    }

    /// <summary>B28: the one COLL table (CollisionLayerTable) takes each index from the latest plugin in load order, as the
    /// game does: a later plugin's own COLL record at an index replaces the earlier one, whatever its form ID.</summary>
    [Fact]
    public void TheCollisionLayerTableTakesEachIndexFromTheLaterPlugin()
    {
        var rel = SkyrimRelease.SkyrimSE;
        var a = new SkyrimMod(ModKey.FromNameAndExtension("A.esm"), rel);
        a.CollisionLayers.Add(new CollisionLayer(new FormKey(a.ModKey, 0x801), rel) { EditorID = "L_NAVCUT", Index = 49, Flags = CollisionLayer.Flag.NavmeshObstacle });
        a.CollisionLayers.Add(new CollisionLayer(new FormKey(a.ModKey, 0x802), rel) { EditorID = "L_STATIC", Index = 1 });
        var b = new SkyrimMod(ModKey.FromNameAndExtension("B.esp"), rel);
        b.CollisionLayers.Add(new CollisionLayer(new FormKey(b.ModKey, 0x801), rel) { EditorID = "L_MINE", Index = 49 });
        var ab = CollisionLayerTable.Of(new ISkyrimModGetter[] { a, b });
        var ba = CollisionLayerTable.Of(new ISkyrimModGetter[] { b, a });
        Assert.False(ab.IsNavcut(49));
        Assert.Equal("L_MINE", ab.Layers[49].EditorId);
        Assert.True(ba.IsNavcut(49));
        Assert.False(ab.IsNavcut(1));
        Assert.False(ab.IsNavcut(null));
        Assert.False(ab.IsNavcut(7));                                                       // an index no record holds
        Assert.True(ba.Copy().IsNavcut(49));
    }
}
