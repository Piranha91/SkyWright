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
        Assert.Equal(new Vector3(1, 1, 0), MarkerShapeTable.VolumeColourOf(box));         // its own primitive's colour
        Assert.Equal(MarkerShapeTable.NavcutBoxColour, MarkerShapeTable.VolumeColourOf(cut));
        Assert.NotEqual(MarkerShapeTable.VolumeColourOf(box), MarkerShapeTable.VolumeColourOf(cut));
        // another static with a box keeps its diamond: only the collision marker is a collision box
        Assert.Equal(MarkerDraw.Diamond, MarkerShapeTable.For(Place(false, edid: "SomeStatic")).Draw);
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

    [Fact]
    public void ANavcutBoxIsOneOnANavmeshObstacleLayer()
    {
        var layers = new Dictionary<uint, bool> { [49] = true, [35] = false };               // L_NAVCUT, L_COLLISIONBOX
        Assert.True(NavcutLayers.IsNavcut(49, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(35, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(null, i => layers.GetValueOrDefault(i)));
        Assert.False(NavcutLayers.IsNavcut(7, i => layers.GetValueOrDefault(i)));             // a layer the table does not hold
    }

    /// <summary>B12: the one owner reads a COLL layer's flags as a record read writes them (the enum's own text, or a number
    /// for bits with no name), so the workbench's server read and the probes' record read agree.</summary>
    [Fact]
    public void ALayersFlagsTextSaysWhetherItCutsTheNavmesh()
    {
        Assert.True(NavcutLayers.CutsNavmesh("NavmeshObstacle"));
        Assert.True(NavcutLayers.CutsNavmesh((CollisionLayer.Flag.TriggerVolume | CollisionLayer.Flag.NavmeshObstacle).ToString()));
        Assert.True(NavcutLayers.CutsNavmesh(((int)CollisionLayer.Flag.NavmeshObstacle).ToString()));
        Assert.False(NavcutLayers.CutsNavmesh(CollisionLayer.Flag.Sensor.ToString()));
        Assert.False(NavcutLayers.CutsNavmesh("0"));
        Assert.False(NavcutLayers.CutsNavmesh(""));
        Assert.False(NavcutLayers.CutsNavmesh(null));
        Assert.True(NavcutLayers.CutsNavmesh(CollisionLayer.Flag.NavmeshObstacle | CollisionLayer.Flag.Sensor));
    }
}
