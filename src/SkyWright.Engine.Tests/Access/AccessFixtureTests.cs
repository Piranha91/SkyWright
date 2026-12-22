using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Fixtures;

/// <summary>The access fixture builder writes what a case states: read the written plugins back with Mutagen and check each
/// kind of record the acceptance cases rely on.</summary>
public class AccessFixtureTests
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;

    static IEnumerable<T> All<T>(ISkyrimModGetter m) where T : class, Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter =>
        m.EnumerateMajorRecords().OfType<T>();

    [Fact]
    public void A_room_with_navmesh_doors_seat_actor_and_overrides_reads_back()
    {
        var f = new AccessFixture("Fx");
        var hall = f.Room("Hall"); var cellar = f.Room("Cellar");
        var grid = NavShape.Grid(-256, -256, 256, 256, 0, 128).UnlinkAt(0, vertical: true);
        var a = f.Plugin("A"); var b = f.Plugin("B", f.Master, a); var c = f.Plugin("C", f.Master, a, b);
        f.Master.Floor(hall, -256, -256, 256, 256);
        var chairBase = f.Chair();
        var chair = a.Place(hall, chairBase, new Vector3(128, 128, 0), MathF.PI / 2);
        var bowl = a.Place(hall, f.ItemBase, new Vector3(0, 0, 0));
        var (inDoor, outDoor) = f.Master.LoadDoorOutside(hall, new Vector3(-250, 0, 0), Acceptance.Scene.FacingYaw(new Vector2(1, 0)), new Vector3(-200, 0, 0), new Vector3(0, -512, 0), Acceptance.Scene.FacingYaw(new Vector2(0, -1)), new Vector3(0, -600, 0));
        f.Master.LoadDoors(hall, new Vector3(250, 0, 0), Acceptance.Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(200, 0, 0), cellar, new Vector3(0, 0, 0), Acceptance.Scene.FacingYaw(new Vector2(0, 1)), new Vector3(0, 50, 0));
        grid.DoorAt(new Vector2(-250, 0), inDoor.Key);
        f.Master.Navmesh(hall, grid);
        var (npc, packs) = f.Npc("Guest", chair, chair);
        var guest = a.Actor(hall, npc, new Vector3(-100, 0, 0));
        b.Navmesh(hall, NavShape.Grid(-256, -256, 256, 256, 0, 128, omit: (x, y) => x > -128 && x < 0));
        b.Move(chair, new Vector3(64, 128, 0));
        c.Remove(bowl);
        var wall = b.Wall(hall, new Vector2(-64, -256), new Vector2(-64, 256));
        c.Disable(wall);
        f.Unreadable(f.Meshes.Keys.Single(k => k.EndsWith("bowl.nif")));

        using var order = f.Write();
        Assert.Equal(new[] { "FxMaster.esm", "FxA.esp", "FxB.esp", "FxC.esp" }, order.Of(f.Master, a, b, c).Select(p => Path.GetFileName(p)).ToArray());
        using var m = SkyrimMod.CreateFromBinaryOverlay(order.Paths[f.Master.Key], Rel);
        using var ma = SkyrimMod.CreateFromBinaryOverlay(order.Paths[a.Key], Rel);
        using var mb = SkyrimMod.CreateFromBinaryOverlay(order.Paths[b.Key], Rel);
        using var mc = SkyrimMod.CreateFromBinaryOverlay(order.Paths[c.Key], Rel);

        Assert.Equal(new[] { f.Master.Key, a.Key }, mb.ModHeader.MasterReferences.Select(x => x.Master).ToArray());
        var nav = All<INavigationMeshGetter>(m).Single(n => n.FormKey == hall.Navmesh);
        Assert.Equal(32, nav.Data!.Triangles.Count);
        // a 4 x 4 grid of squares has 4*3*2 shared square edges plus 16 diagonals = 40 shared edges, 80 link slots; the
        // unlinked column x = 0 removes 4 shared edges, 8 slots
        int links = nav.Data.Triangles.Sum(t => (t.EdgeLink_0_1 >= 0 ? 1 : 0) + (t.EdgeLink_1_2 >= 0 ? 1 : 0) + (t.EdgeLink_2_0 >= 0 ? 1 : 0));
        Assert.Equal(72, links);
        Assert.Equal(inDoor.Key, nav.Data.DoorTriangles.Single().Door.FormKey);
        var navB = All<INavigationMeshGetter>(mb).Single(n => n.FormKey == hall.Navmesh);
        Assert.Equal(24, navB.Data!.Triangles.Count);

        var doors = All<IPlacedObjectGetter>(m).Where(r => r.TeleportDestination is not null).ToList();
        Assert.Equal(4, doors.Count);
        var inside = doors.Single(r => r.FormKey == inDoor.Key);
        Assert.Equal(outDoor.Key, inside.TeleportDestination!.Door.FormKey);
        Assert.Equal(-600, inside.TeleportDestination.Position.Y);
        Assert.Single(All<IWorldspaceGetter>(m));

        var placedChair = All<IPlacedObjectGetter>(ma).Single(r => r.FormKey == chair.Key);
        Assert.Equal(chairBase, placedChair.Base.FormKey);
        Assert.Equal(MathF.PI / 2, placedChair.Placement!.Rotation.Z, 4);
        Assert.Equal(64, All<IPlacedObjectGetter>(mb).Single(r => r.FormKey == chair.Key).Placement!.Position.X);
        Assert.True(All<IPlacedObjectGetter>(mc).Single(r => r.FormKey == bowl.Key).IsDeleted);
        Assert.True(All<IPlacedObjectGetter>(mc).Single(r => r.FormKey == wall.Key).SkyrimMajorRecordFlags.HasFlag(SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled));

        var npcRec = All<INpcGetter>(m).Single(n => n.FormKey == npc);
        Assert.Equal(packs.ToArray(), npcRec.Packages.Select(p => p.FormKey).ToArray());
        var pack = All<IPackageGetter>(m).First(p => p.FormKey == packs[0]);
        var target = pack.Data.Values.OfType<IPackageDataTargetGetter>().Single();
        Assert.Equal(chair.Key, Assert.IsAssignableFrom<IPackageTargetSpecificReferenceGetter>(target.Target).Reference.FormKey);
        Assert.Equal(npc, All<IPlacedNpcGetter>(ma).Single(r => r.FormKey == guest.Key).Base.FormKey);

        var chairModel = All<IFurnitureGetter>(m).Single(x => x.FormKey == chairBase).Model!.File.ToString();
        Assert.Equal("Front", f.Lookup(chairModel)!.Entries.Single().EntryPoints);
        Assert.Null(f.Lookup("Meshes\\fx\\bowl.nif"));
        Assert.DoesNotContain(f.Meshes.Keys, k => k.EndsWith("bowl.nif"));
    }

    [Theory]
    [InlineData(860f, 512f, 1024f, 348f)]
    [InlineData(1024f, 348f, 860f, 512f)]
    [InlineData(100f, 100f, 300f, 160f)]
    [InlineData(0f, 0f, 0f, 200f)]
    public void A_wall_read_back_through_the_engines_transform_runs_along_its_stated_line(float fx, float fy, float tx, float ty)
    {
        // The wall is written as a box static with a yaw; read it back as the engine places it (SpatialOverlap.TransformSoup,
        // the engine's own REFR rotation) and every corner must lie on the stated line, within half the wall's thickness,
        // between its two ends.
        var f = new AccessFixture("Fw");
        var room = f.Room("Yard");
        Vector2 from = new(fx, fy), to = new(tx, ty);
        var wall = f.Master.Wall(room, from, to, thickness: 16);
        using var order = f.Write();
        using var m = SkyrimMod.CreateFromBinaryOverlay(order.Paths[f.Master.Key], Rel);
        var placed = All<IPlacedObjectGetter>(m).Single(r => r.FormKey == wall.Key);
        var model = All<IStaticGetter>(m).Single(s => s.FormKey == placed.Base.FormKey).Model!.File.ToString();
        var box = f.Lookup(model)!.Collision.Single();
        var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X,
                                                                     (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                                                                     (i & 4) == 0 ? box.Min.Z : box.Max.Z)).ToArray();
        var p = placed.Placement!;
        var world = SpatialOverlap.TransformSoup(new TriangleSoup(corners, Array.Empty<int>()),
                                                 new Vec3(p.Position.X, p.Position.Y, p.Position.Z),
                                                 new Vec3(p.Rotation.X, p.Rotation.Y, p.Rotation.Z), 1f).Vertices;
        var along = Vector2.Normalize(to - from);
        float length = Vector2.Distance(from, to);
        foreach (var c in world)
        {
            var v = new Vector2(c.X, c.Y) - from;
            float t = Vector2.Dot(v, along), off = MathF.Abs(v.X * along.Y - v.Y * along.X);
            Assert.True(off <= 8.01f, $"corner {c} lies {off:0.##} u off the line {from} -> {to}");
            Assert.True(t >= -0.01f && t <= length + 0.01f, $"corner {c} lies outside the ends of {from} -> {to}");
        }
    }

    [Fact]
    public void The_default_chairs_do_not_overlap_and_leave_body_room_between_them()
    {
        // Read the 20 chairs back and place each body box with the engine's transform: no two overlap, and neighbours in a row
        // stand at least an NPC's width (2 x 22, the test calibration's radius) apart.
        var s = new Acceptance.Scene("Fc");
        using var _s = s;
        var hall = s.BuildChairHall();
        var chairs = s.Chairs(hall);
        using var m = SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[s.F.Master.Key], Rel);
        var boxes = chairs.Select(c =>
        {
            var placed = All<IPlacedObjectGetter>(m).Single(r => r.FormKey == c.Key);
            var model = All<IFurnitureGetter>(m).Single(x => x.FormKey == placed.Base.FormKey).Model!.File.ToString();
            var b = s.F.Lookup(model)!.Collision.Single();
            var p = placed.Placement!;
            return SpatialOverlap.ToWorld(Aabb.Empty.Add(b.Min).Add(b.Max), new Vec3(p.Position.X, p.Position.Y, p.Position.Z),
                                          new Vec3(p.Rotation.X, p.Rotation.Y, p.Rotation.Z), 1f);
        }).ToList();
        Assert.Equal(20, boxes.Count);
        for (int i = 0; i < boxes.Count; i++)
            for (int j = i + 1; j < boxes.Count; j++)
            {
                float gx = MathF.Max(boxes[j].Min.X - boxes[i].Max.X, boxes[i].Min.X - boxes[j].Max.X);
                float gy = MathF.Max(boxes[j].Min.Y - boxes[i].Max.Y, boxes[i].Min.Y - boxes[j].Max.Y);
                Assert.True(gx > 0 || gy > 0, $"chairs {i + 1} and {j + 1} overlap");
                Assert.True(MathF.Max(gx, gy) >= 2 * 22 - 0.01f, $"chairs {i + 1} and {j + 1} stand only {MathF.Max(gx, gy):0.##} u apart");
            }
    }

    [Fact]
    public void A_diagonal_sliver_and_a_second_navmesh_record_are_their_own_triangles()
    {
        var f = new AccessFixture("Fy");
        var room = f.Room("Yard");
        var shape = NavShape.Grid(-256, -256, 0, 0, 0, 128).AddStrip(new Vector2(0, 0), new Vector2(200, 200), 6, 0);
        f.Master.Navmesh(room, shape);
        var second = f.Master.Navmesh(room, NavShape.Grid(300, 300, 428, 428, 0, 128), new FormKey(f.Master.Key, 0x3F00));
        using var order = f.Write();
        using var m = SkyrimMod.CreateFromBinaryOverlay(order.Paths[f.Master.Key], Rel);
        var navs = All<INavigationMeshGetter>(m).ToList();
        Assert.Equal(2, navs.Count);
        Assert.Equal(10, navs.Single(n => n.FormKey == room.Navmesh).Data!.Triangles.Count);
        Assert.Equal(2, navs.Single(n => n.FormKey == second).Data!.Triangles.Count);
    }
}
