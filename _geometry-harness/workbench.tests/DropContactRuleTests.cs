using System.Numerics;
using SkyWright.Engine;
using SkyRender;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R52, R54, R56, R60: what stops a drop, through the Drop button's own path (<see cref="WorkbenchHost.DropOn"/>) and
/// the nudge's settle with the real drop. The rule itself is the Engine's (<see cref="VerticalContact"/>); its cases with
/// literal figures are in the Engine's VerticalContactTests. The terrain is at 0 throughout.</summary>
[Trait("tier", "unit")]
public sealed class DropContactRuleTests
{
    static (EditSession S, ViewState V, List<PickShape> Shapes) Scene(params RefOcclusion[] refs)
    {
        var s = new EditSession(refs);
        return (s, new ViewState(s, () => refs), refs.SelectMany(r => r.Shapes).Append(Boxes.Terrain(0)).ToList());
    }

    /// <summary>One object of several boxes: the first box's reference, with the others' shapes added to it.</summary>
    static RefOcclusion Join(RefOcclusion first, params RefOcclusion[] more)
    {
        foreach (var m in more) { first.Shapes.AddRange(m.Shapes); first.Meshes.AddRange(m.Meshes); first.Min = Vector3.Min(first.Min, m.Min); first.Max = Vector3.Max(first.Max, m.Max); }
        return first;
    }

    /// <summary>A flat sheet with no thickness at height <paramref name="z"/>, 400 by 400 about the origin.</summary>
    static RefOcclusion Sheet(uint id, string name, float z)
    {
        var r = new SceneRef("meshes\\test.nif", new Vec3(0, 0, z),new Vec3(0, 0, 0), 1f, false, RefKey: Boxes.Key(id), BaseEditorId: name);
        var ro = new RefOcclusion { Ref = r };
        var corners = new[] { new Vector3(-200, -200, z), new Vector3(200, -200, z), new Vector3(200, 200, z), new Vector3(-200, 200, z) };
        var mesh = new GlMesh();
        var ps = new PickShape { Kind = PickKind.Ref, Verts = corners.Select(TexturedScene.YUp).ToArray(), Tris = new[] { 0, 1, 2, 0, 2, 3 }, Ref = r, Mesh = mesh };
        ps.ComputeBounds();
        ro.Meshes.Add(mesh); ro.Shapes.Add(ps);
        ro.Min = corners.Aggregate(Vector3.Min); ro.Max = corners.Aggregate(Vector3.Max);
        return ro;
    }

    /// <summary>R86 (A1): a box standing on a hall piece's floor (a sheet at 100; the same object has a ceiling sheet at 400),
    /// the terrain 100 below the floor. The piece's ceiling does not make its floor an underside: the box already rests on the
    /// hall, and nothing is staged. Before the correction Drop lowered it 100 through the floor onto the terrain.</summary>
    [Fact]
    public void A_box_on_a_hall_pieces_floor_already_rests_on_it_though_the_piece_has_a_ceiling()
    {
        var hall = Join(Sheet(0xB70, "TestHall", 100), Sheet(0xB70, "TestHall", 400));
        var box = Boxes.Box(0xB71, new Vec3(20, 60, 100), new Vector3(10, 10, 10));                                 // z 100..120, on the floor
        var (s, v, shapes) = Scene(hall, box);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("TestBox already rests on TestHall; there is nothing to lower.", said);
        Assert.True(a.Rests);
        Assert.Empty(s.Pending);
        // the same box 50 above the floor lands on the floor, not on the terrain under it
        var high = Boxes.Box(0xB71, new Vec3(20, 60, 150), new Vector3(10, 10, 10));
        var (s2, v2, shapes2) = Scene(Join(Sheet(0xB70, "TestHall", 100), Sheet(0xB70, "TestHall", 400)), high);
        Assert.Equal("Lowered TestBox 50 units onto TestHall.", WorkbenchHost.DropOn(s2, shapes2, high.Ref.RefKey, v2, terrainOn: true).Said);
    }

    /// <summary>R98 (B3, B3b) and R100: a pillar from a hall piece's floor (a sheet at 100) to its ceiling (a sheet at 400, the same
    /// object), the terrain 100 below the floor, and the same pillar 0.004 short of the ceiling. The read made before a drop
    /// takes the ceiling the pillar's top only touches for a touch, not a crossing (R100), and the rule does not take that
    /// ceiling for surface beside the pillar (R98): it already rests on the hall. With the far end inclusive both lowered 100
    /// through the floor onto the terrain.</summary>
    [Fact]
    public void A_pillar_from_a_hall_pieces_floor_to_its_ceiling_already_rests_on_it()
    {
        foreach (var half in new[] { 150f, 149.998f })                                                              // z 100..400, 100..399.996
        {
            var pillar = Boxes.Box(0xB72, new Vec3(20, 60, 100), new Vector3(10, 10, half), name: "TestPillar");
            var (s, v, shapes) = Scene(Join(Sheet(0xB70, "TestHall", 100), Sheet(0xB70, "TestHall", 400)), pillar);
            var (a, said, _) = WorkbenchHost.DropOn(s, shapes, pillar.Ref.RefKey, v, terrainOn: true);
            Assert.Equal("TestPillar already rests on TestHall; there is nothing to lower.", said);
            Assert.True(a.Rests);
            Assert.Empty(s.Pending);
        }
    }

    /// <summary>R107: the pillar of R98 on closed shapes, so the volume read before a drop runs on it (the sheets above have no
    /// inside). The hall is one object of two closed slabs, a floor 90..100 and a ceiling 400..410. The pillar from the floor
    /// to the ceiling, 0.004 short of it, and 0.004 into it (within the slack) already rests on the hall: their shared volume
    /// is at most 20 x 20 x 0.004, under the sliver. 0.2 into the ceiling its edges pierce it, and it passes through.</summary>
    [Fact]
    public void A_closed_pillar_from_a_closed_halls_floor_to_its_ceiling_already_rests_on_it()
    {
        string Said(float top)
        {
            var hall = Join(Boxes.Box(0xB70, new Vec3(0, 0, 90), new Vector3(200, 200, 5), name: "TestHall", solid: true),
                            Boxes.Box(0xB70, new Vec3(0, 0, 400), new Vector3(200, 200, 5), name: "TestHall", solid: true));
            var pillar = Boxes.Box(0xB72, new Vec3(20, 60, 100), new Vector3(10, 10, (top - 100) / 2), name: "TestPillar", solid: true);
            var (s, v, shapes) = Scene(hall, pillar);
            var said = WorkbenchHost.DropOn(s, shapes, pillar.Ref.RefKey, v, terrainOn: true).Said;
            Assert.Empty(s.Pending);
            return said;
        }
        foreach (var top in new[] { 400f, 399.996f, 400.004f })
            Assert.Equal("TestPillar already rests on TestHall; there is nothing to lower.", Said(top));
        Assert.Equal("TestPillar already passes through TestHall. Move it clear, then drop.", Said(400.2f));
    }

    /// <summary>R102: one tolerance for "touches". The read made before a drop takes an edge through a face for passing through
    /// when it reaches deeper than the rule's slack (0.005 here); before, its margin was a thousandth of the edge, so a pillar
    /// 0.2 into a hall's ceiling (floor 500, ceiling 800, the terrain 500 below) read as touching it, the rule set the floor
    /// aside under C2 (the ceiling within the pillar's height), and Drop lowered it 500 through the floor onto the terrain,
    /// where the landed pillar clears the hall. The crate 0.01 into its cupboard's top the same,
    /// and the pillar 0.004 into the ceiling, within the slack, still rests. A box sunk 0.05 into a one-sided floor passes
    /// through it (it did before too: 0.05 of a 20 u edge is over the old margin as well).</summary>
    [Fact]
    public void A_pierce_deeper_than_the_slack_already_passes_through_and_one_within_it_rests()
    {
        string Said(RefOcclusion host, RefOcclusion moved, out EditSession session)
        {
            var (s, v, shapes) = Scene(host, moved);
            session = s;
            return WorkbenchHost.DropOn(s, shapes, moved.Ref.RefKey, v, terrainOn: true).Said;
        }
        var deep = Boxes.Box(0xB72, new Vec3(20, 60, 500), new Vector3(10, 10, 150.1f), name: "TestPillar");                // z 500..800.2
        Assert.Equal("TestPillar already passes through TestHall. Move it clear, then drop.",
                     Said(Join(Sheet(0xB70, "TestHall", 500), Sheet(0xB70, "TestHall", 800)), deep, out var s1));
        Assert.Empty(s1.Pending);
        var crate = Boxes.Box(0xB73, new Vec3(20, 60, 500), new Vector3(10, 10, 10.005f), name: "TestCrate");                // z 500..520.01
        Assert.Equal("TestCrate already passes through TestCupboard. Move it clear, then drop.",
                     Said(Join(Sheet(0xB74, "TestCupboard", 500), Sheet(0xB74, "TestCupboard", 520)), crate, out var s2));
        Assert.Empty(s2.Pending);
        var within = Boxes.Box(0xB72, new Vec3(20, 60, 500), new Vector3(10, 10, 150.002f), name: "TestPillar");             // z 500..800.004
        Assert.Equal("TestPillar already rests on TestHall; there is nothing to lower.",
                     Said(Join(Sheet(0xB70, "TestHall", 500), Sheet(0xB70, "TestHall", 800)), within, out var s3));
        Assert.Empty(s3.Pending);
        var sunk = Boxes.Box(0xB71, new Vec3(20, 60, 499.95f), new Vector3(10, 10, 10));                                     // z 499.95..519.95
        Assert.Equal("TestBox already passes through TestHall. Move it clear, then drop.", Said(Sheet(0xB70, "TestHall", 500), sunk, out var s4));
        Assert.Empty(s4.Pending);
    }

    /// <summary>R104: the volume read before a drop decides by the sliver (the slack times the largest face of the two boxes'
    /// overlap, here 40 x 40 x 0.005 = 8), not by the octree's default target (1 % of the smaller volume, 640 here). Two
    /// closed 40 u crates, the crate aligned over the chest in plan: sunk 0.03 they share 48, over the sliver, and the crate
    /// already passes through; sunk 0.004 they share 6.4, under it, and it rests. Every edge of either lies on the other's rim
    /// or in its face's plane, so the crossing read sees a touch and the volume read answers. Moved 5 along x and sunk 0.03,
    /// the crate's edges pierce the chest's top 0.03 deep inside its rim, and the crossing read answers (R102). Both turned
    /// 30 degrees about the vertical the same answers come; there the octree's default target left the shared volume's lower
    /// bound at 0 (measured 2026-12-09: lower 0, upper 89.6 for a true 48), so the crate was not refused.</summary>
    [Fact]
    public void A_closed_crate_sunk_more_than_the_sliver_into_another_passes_through_and_one_within_it_rests()
    {
        (string Said, string? Read) Drop(float x, float z, float yaw = 0f)
        {
            var chest = Boxes.Box(0xB80, new Vec3(0, 0, 0), new Vector3(20, 20, 20), name: "TestChest", solid: true, yaw: yaw);    // z 0..40
            var crate = Boxes.Box(0xB81, new Vec3(x, 0, z), new Vector3(20, 20, 20), name: "TestCrate", solid: true, yaw: yaw);
            var (s, v, shapes) = Scene(chest, crate);
            var (a, said, _) = WorkbenchHost.DropOn(s, shapes, crate.Ref.RefKey, v, terrainOn: true);
            Assert.Empty(s.Pending);
            // which read answered: the volume read's detail says "shares a volume with", the crossing read's "crosses"
            return (said, a.Detail is { } d ? d.Contains(" shares a volume with ") ? "volume" : d.Contains(" crosses ") ? "crossing" : d : null);
        }
        Assert.Equal(("TestCrate already passes through TestChest. Move it clear, then drop.", "volume"), Drop(0, 39.97f));
        Assert.Equal("TestCrate already rests on TestChest; there is nothing to lower.", Drop(0, 39.996f).Said);
        Assert.Equal(("TestCrate already passes through TestChest. Move it clear, then drop.", "crossing"), Drop(5, 39.97f));
        const float turned = MathF.PI / 6;
        Assert.Equal(("TestCrate already passes through TestChest. Move it clear, then drop.", "volume"), Drop(0, 39.97f, turned));
        Assert.Equal("TestCrate already rests on TestChest; there is nothing to lower.", Drop(0, 39.996f, turned).Said);
    }

    /// <summary>R106, limit (e): the volume read sees triangles, not materials. A closed crate floating inside a case drawn as
    /// one closed shell (a glass case, say) shares its whole volume with the case, so Drop refuses it as already through the
    /// case: the cautious answer, with nothing staged, where the game would let it fall to the case's floor.</summary>
    [Fact]
    public void A_closed_crate_inside_a_closed_case_reads_as_through_it_whatever_the_cases_material()
    {
        var box = Boxes.Box(0xB90, new Vec3(0, 0, 0), new Vector3(20, 20, 20), name: "TestCase", solid: true);     // z 0..40
        var crate = Boxes.Box(0xB91, new Vec3(0, 0, 10), new Vector3(5, 5, 5), name: "TestCrate", solid: true);    // z 10..20
        var (s, v, shapes) = Scene(box, crate);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, crate.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("TestCrate already passes through TestCase. Move it clear, then drop.", said);
        Assert.Equal("000B91:HcWbTest.esp shares a volume with 000B90:HcWbTest.esp", a.Detail);
        Assert.Empty(s.Pending);
    }

    /// <summary>A wall with no thickness in the plane x = 0, from y -50 to 50.</summary>
    static RefOcclusion Panel(uint id, string name, float z0, float z1)
    {
        var r = new SceneRef("meshes\\test.nif", new Vec3(0, 0, z0), new Vec3(0, 0, 0), 1f, false, RefKey: Boxes.Key(id), BaseEditorId: name);
        var ro = new RefOcclusion { Ref = r };
        var corners = new[] { new Vector3(0, -50, z0), new Vector3(0, 50, z0), new Vector3(0, 50, z1), new Vector3(0, -50, z1) };
        var mesh = new GlMesh();
        var ps = new PickShape { Kind = PickKind.Ref, Verts = corners.Select(TexturedScene.YUp).ToArray(), Tris = new[] { 0, 1, 2, 0, 2, 3 }, Ref = r, Mesh = mesh };
        ps.ComputeBounds();
        ro.Meshes.Add(mesh); ro.Shapes.Add(ps);
        ro.Min = corners.Aggregate(Vector3.Min); ro.Max = corners.Aggregate(Vector3.Max);
        return ro;
    }

    static RefOcclusion Table() => Join(Boxes.Box(0xB10, new Vec3(0, 0, 45), new Vector3(50, 50, 2.5f), name: "TestTable"),      // top slab 45..50
                                        Boxes.Box(0xB10, new Vec3(0, 0, 5), new Vector3(10, 10, 20), name: "TestTable"));         // pedestal 5..45
    static RefOcclusion Plate() => Boxes.Box(0xB11, new Vec3(0, 0, 50), new Vector3(10, 10, 1.5f), name: "TestPlate");             // 50..53, on the table

    /// <summary>Case 1 (R52 a): a box 10 up with a neighbour snapped beside it, sharing its wall plane at the same heights.
    /// The neighbour only touches it beside: it lowers 10 onto the terrain, not "0 units onto TestNeighbour".</summary>
    [Fact]
    public void A_neighbour_snapped_beside_does_not_stop_the_drop()
    {
        var box = Boxes.Box(0xB00, new Vec3(0, 0, 10), new Vector3(50, 50, 50));
        var beside = Boxes.Box(0xB01, new Vec3(100, 0, 10), new Vector3(50, 50, 50), name: "TestNeighbour");
        var (s, v, shapes) = Scene(box, beside);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestBox 10 units onto the terrain.", said);
        Assert.Equal(10f, a.Distance!.Value, 3);
        Assert.Single(s.Pending);
    }

    /// <summary>Case 4 (R52 b): a table 5 up with a plate resting on it leaves the plate behind and lands on the terrain.</summary>
    [Fact]
    public void What_rests_on_an_object_does_not_stop_its_drop()
    {
        var table = Table();
        var (s, v, shapes) = Scene(table, Plate());
        var (_, said, _) = WorkbenchHost.DropOn(s, shapes, table.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestTable 5 units onto the terrain.", said);
    }

    /// <summary>Case 5 (R52): the plate itself already rests on the table: refused in one sentence, and nothing is staged.</summary>
    [Fact]
    public void An_object_that_already_rests_on_what_is_under_it_is_refused_and_nothing_is_staged()
    {
        var table = Table(); var plate = Plate();
        var (s, v, shapes) = Scene(table, plate);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, plate.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("TestPlate already rests on TestTable; there is nothing to lower.", said);
        Assert.True(a.Rests);
        Assert.Null(a.Distance);
        Assert.Equal(table.Ref.RefKey.ToString(), a.Blocker);
        Assert.Empty(s.Pending);
    }

    /// <summary>Case 7 (R54 a): two panels with no thickness in one vertical plane, the upper 100 above the lower. The upper
    /// lands on the lower's top edge, never through it onto the terrain; the lower stands on the terrain already.</summary>
    [Fact]
    public void A_panel_over_another_in_one_vertical_plane_lands_on_it()
    {
        var upper = Panel(0xB20, "TestPanel", 200, 300); var lower = Panel(0xB21, "TestLowerPanel", 0, 100);
        var (s, v, shapes) = Scene(upper, lower);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, upper.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestPanel 100 units onto TestLowerPanel.", said);
        Assert.Equal(lower.Ref.RefKey.ToString(), a.Onto);
        var (s2, v2, shapes2) = Scene(Panel(0xB20, "TestPanel", 200, 300), lower = Panel(0xB21, "TestLowerPanel", 0, 100));
        var (_, said2, _) = WorkbenchHost.DropOn(s2, shapes2, lower.Ref.RefKey, v2, terrainOn: true);
        Assert.Equal("TestLowerPanel already rests on the terrain; there is nothing to lower.", said2);
        Assert.Empty(s2.Pending);
    }

    /// <summary>R54: the landed-crossing refusal is reached when two objects overlap seen from above by less than the rule's
    /// slack (here 0.003 of a unit; the slack is 0.005), on a face small enough that the contact read still calls it a
    /// crossing (it needs the pierced point more than a thousandth of the face inside it: here 0.003 of a face 2 wide). The
    /// rule takes the two for side by side, so the box is not stopped 40 down on the neighbour's top; the landed place is then
    /// read by the contact read, which sees the neighbour's top edges through the box's wall, and the drop is refused rather
    /// than staged through a drawn object. On a wider face the same overlap is a touch to both, and the drop is staged.</summary>
    [Fact]
    public void A_landing_that_would_cross_a_neighbour_overlapping_by_less_than_the_slack_is_refused()
    {
        var box = Boxes.Box(0xB30, new Vec3(0, 0, 45), new Vector3(50, 30, 50));                                   // x -50..50
        var beside = Boxes.Box(0xB31, new Vec3(50.997f, 0, 0), new Vector3(1, 1, 2.5f), name: "TestNeighbour");     // x 49.997..51.997, top 5
        var (s, v, shapes) = Scene(box, beside);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("TestBox would pass through TestNeighbour where it lands. Move it clear, then drop.", said);
        Assert.Null(a.Distance);
        Assert.Empty(s.Pending);
        // the same overlap on a face 100 wide is a touch to the contact read too: staged, 45 down
        var wide = Boxes.Box(0xB31, new Vec3(99.997f, 0, 0), new Vector3(50, 50, 2.5f), name: "TestNeighbour");
        var (s2, v2, shapes2) = Scene(box = Boxes.Box(0xB30, new Vec3(0, 0, 45), new Vector3(50, 30, 50)), wide);
        Assert.Equal("Lowered TestBox 45 units onto the terrain.", WorkbenchHost.DropOn(s2, shapes2, box.Ref.RefKey, v2, terrainOn: true).Said);
    }

    /// <summary>R92: two tables, closed solids, overlapping seen from above (x -50..50 and x 10..110, both y -50..50) with their
    /// tops and undersides level (z 40..50), are already through one another: 40 x 100 x 10 = 40,000 lies inside both. No edge
    /// of either pierces a face of the other (their faces lie in one another), so the contact read's crossing does not see
    /// them; the read made before a drop refuses them by the volume inside both, before any contact is read, and the same
    /// however the faces are cut into triangles (the other table's faces cut along the other diagonals answers alike).</summary>
    [Fact]
    public void Two_solid_tables_through_one_another_at_one_height_already_pass_through_one_another()
    {
        foreach (var flipped in new[] { false, true })
        {
            var table = Boxes.Box(0xB60, new Vec3(0, 0, 40), new Vector3(50, 50, 5), name: "TestTable", solid: true);      // x -50..50, z 40..50
            var other = Boxes.Box(0xB61, new Vec3(60, 0, 40), new Vector3(50, 50, 5), name: "TestOtherTable", solid: true); // x 10..110, z 40..50
            if (flipped) other.Shapes[0].Tris = OtherDiagonals;
            var (s, v, shapes) = Scene(table, other);
            var (a, said, _) = WorkbenchHost.DropOn(s, shapes, table.Ref.RefKey, v, terrainOn: true);
            Assert.Equal("TestTable already passes through TestOtherTable. Move it clear, then drop.", said);
            Assert.Null(a.Distance);
            Assert.False(a.Rests);
            Assert.Equal(other.Ref.RefKey.ToString(), a.Blocker);
            Assert.Empty(s.Pending);
        }
        // two solids that only touch share no volume: case 1's neighbour snapped beside, as solids, still lets it down
        var box = Boxes.Box(0xB00, new Vec3(0, 0, 10), new Vector3(50, 50, 50), solid: true);
        var beside = Boxes.Box(0xB01, new Vec3(100, 0, 10), new Vector3(50, 50, 50), name: "TestNeighbour", solid: true);
        var (s1, v1, shapes1) = Scene(box, beside);
        Assert.Equal("Lowered TestBox 10 units onto the terrain.", WorkbenchHost.DropOn(s1, shapes1, box.Ref.RefKey, v1, terrainOn: true).Said);
    }

    /// <summary>The solid box's faces, each wound outward as <c>Boxes</c>' solid box, but cut along the other diagonal.</summary>
    static readonly int[] OtherDiagonals = Quads(new[] { (0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7) });
    static int[] Quads((int A, int B, int C, int D)[] q) => q.SelectMany(f => new[] { f.A, f.B, f.D, f.B, f.C, f.D }).ToArray();

    /// <summary>Limit (e), pinned as what Drop answers (R92): the same two tables as models that are not closed solids
    /// (each box's underside wound the same way as its top) have no inside, so nothing reads them as through one another;
    /// on the line through each contact they are the same picture as a pillar touching a ceiling (R98), and Drop says the
    /// lowered one already rests on the other. Nothing is staged.</summary>
    [Fact]
    public void Limit_two_open_tables_through_one_another_at_one_height_read_as_resting()
    {
        var table = Boxes.Box(0xB60, new Vec3(0, 0, 40), new Vector3(50, 50, 5), name: "TestTable");
        var other = Boxes.Box(0xB61, new Vec3(60, 0, 40), new Vector3(50, 50, 5), name: "TestOtherTable");
        var (s, v, shapes) = Scene(table, other);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, table.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("TestTable already rests on TestOtherTable; there is nothing to lower.", said);
        Assert.True(a.Rests);
        Assert.Empty(s.Pending);
    }

    /// <summary>Limit (e), the part that stages a move (R107): a model the validator refuses has no inside to read, so a
    /// closed crate sunk 0.03 into it with their sides in one another is read by its edges alone, and no edge pierces a face.
    /// The chest is two closed boxes stacked in one object (refused: their shared face is an edge of four triangles); the crate
    /// is lowered 19.97 through the chest's top onto its middle face, and the move is staged. The same crate in a closed chest
    /// is refused as already through it (R104).</summary>
    [Fact]
    public void Limit_a_crate_sunk_into_a_chest_the_validator_refuses_is_lowered_through_it()
    {
        var chest = Boxes.Box(0xB84, new Vec3(0, 0, 0), new Vector3(20, 20, 20), parts: 2, name: "TestChest", solid: true);   // z 0..20, 20..40
        var crate = Boxes.Box(0xB85, new Vec3(0, 0, 39.97f), new Vector3(20, 20, 20), name: "TestCrate", solid: true);         // z 39.97..79.97
        var model = CaptureViews.FromPickShapes(chest.Shapes).Refs[chest.Ref.RefKey.ToString()].Soup;
        Assert.Equal("refused", MeshVolume.Solid(model).Status);
        var (s, v, shapes) = Scene(chest, crate);
        var said = WorkbenchHost.DropOn(s, shapes, crate.Ref.RefKey, v, terrainOn: true).Said;
        Assert.Equal("Lowered TestCrate 19.97 units onto TestChest.", said);
        Assert.Single(s.Pending);
    }

    // ---- R56: the paths no arm pinned

    /// <summary>A hidden object the box already crosses is named, though the box lands (5 down) before it would meet any
    /// part of it from above: only the already-crosses read finds it.</summary>
    [Fact]
    public void A_hidden_object_the_box_already_crosses_is_named()
    {
        var box = Boxes.Box(0xB40, new Vec3(0, 0, 5), new Vector3(20, 20, 20));                                     // z 5..45
        var rod = Boxes.Box(0xB41, new Vec3(0, 0, 20), new Vector3(100, 5, 5), name: "TestRod");                    // z 20..30, through the box
        var (s, v, shapes) = Scene(box, rod);
        v.SetEye(rod.Ref.RefKey, shown: false);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, box.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestBox 5 units onto the terrain. It passes through TestRod, hidden in this view.", said);
        Assert.Equal(new[] { rod.Ref.RefKey.ToString() }, a.HiddenKeys);
    }

    /// <summary>R107: a hidden closed solid the box is already in, with no edge piercing a face (a crate sunk 0.03 into a chest,
    /// their sides in one another), is named as the edge crossings are: the volume read is asked of hidden objects too.
    /// Before, only drawn ones were asked, and the crate was lowered through the hidden chest with nothing said.</summary>
    [Fact]
    public void A_hidden_closed_solid_the_box_is_already_in_is_named()
    {
        var chest = Boxes.Box(0xB82, new Vec3(0, 0, 0), new Vector3(20, 20, 20), name: "TestChest", solid: true);         // z 0..40
        var crate = Boxes.Box(0xB83, new Vec3(0, 0, 39.97f), new Vector3(20, 20, 20), name: "TestCrate", solid: true);    // z 39.97..79.97
        var (s, v, shapes) = Scene(chest, crate);
        v.SetEye(chest.Ref.RefKey, shown: false);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, crate.Ref.RefKey, v, terrainOn: true);
        Assert.Equal("Lowered TestCrate 39.97 units onto the terrain. It passes through TestChest, hidden in this view.", said);
        Assert.Equal(new[] { chest.Ref.RefKey.ToString() }, a.HiddenKeys);
    }

    /// <summary>A box buried under terrain that is switched off is still under the ground: refused, not lowered.</summary>
    [Fact]
    public void An_object_under_terrain_that_is_switched_off_is_still_refused_as_under_the_ground()
    {
        var buried = Boxes.Box(0xB50, new Vec3(0, 0, -100), new Vector3(20, 20, 20));
        var floor = Boxes.Box(0xB51, new Vec3(0, 0, -400), new Vector3(200, 200, 10), name: "TestFloor");
        var (s, v, shapes) = Scene(buried, floor);
        var (a, said, _) = WorkbenchHost.DropOn(s, shapes, buried.Ref.RefKey, v, terrainOn: false);
        Assert.Equal("TestBox is under the ground here. Move it up, then drop.", said);
        Assert.Empty(s.Pending);
    }

    /// <summary>With nothing drawn below, the sentence names the hidden object that does lie below.</summary>
    [Fact]
    public void Nothing_drawn_below_names_the_hidden_object_that_lies_below()
    {
        var box = Boxes.Box(0xB60, new Vec3(0, 0, 100), new Vector3(20, 20, 20));
        var barrel = Boxes.Box(0xB61, new Vec3(0, 0, 30), new Vector3(10, 10, 20), name: "TestBarrel");
        var refs = new[] { box, barrel };
        var s = new EditSession(refs);
        var v = new ViewState(s, () => refs);
        v.SetEye(barrel.Ref.RefKey, shown: false);
        var (a, said, _) = WorkbenchHost.DropOn(s, box.Shapes.Concat(barrel.Shapes).ToList(), box.Ref.RefKey, v, terrainOn: true);   // no terrain in this scene
        Assert.Equal("Nothing drawn lies within 512 units below TestBox; TestBarrel lies below it, hidden in this view. Drop lowers only, onto a drawn surface.", said);
        Assert.Empty(s.Pending);
    }

    // ---- R60: the nudge's settle, with the real drop

    static CaptureViews.DropAnswer DropAt(uint id, RefPlacementEdit.Pose p, Vector3 half, params RefOcclusion[] others)
    {
        var moved = Boxes.Box(id, p.Position, half);
        return CaptureViews.Drop(CaptureViews.FromPickShapes(moved.Shapes.Concat(others.SelectMany(o => o.Shapes)).Append(Boxes.Terrain(0))), moved.Ref.RefKey.ToString());
    }

    /// <summary>A candidate on the terrain with a neighbour snapped beside it: raised 20, it settles 20 back down onto the
    /// terrain, not on the neighbour's edge where it was raised to.</summary>
    [Fact]
    public void A_candidate_with_a_snapped_neighbour_settles_back_onto_the_ground_under_it()
    {
        var half = new Vector3(50, 50, 50);
        var beside = Boxes.Box(0xB71, new Vec3(100, 0, 0), half, name: "TestNeighbour");
        var target = RefPlacementEdit.BakedPose(Boxes.Box(0xB70, new Vec3(0, 0, 0), half).Ref);
        var (pose, said) = TrialLane.SettleBy(target, p => DropAt(0xB70, p, half, beside));
        Assert.Equal(0f, pose.Position.Z, 3);
        Assert.Equal("raised 20 units and lowered 20 units onto the terrain; drop lowers onto drawn surfaces (render triangles), not collision", said);
    }

    /// <summary>A candidate asked for 20 units into a platform: raised 20 it rests on the platform's top, and that is where it
    /// is settled, said as such.</summary>
    [Fact]
    public void A_candidate_that_rests_on_something_where_it_was_raised_to_is_settled_there()
    {
        var half = new Vector3(20, 20, 20);
        var platform = Boxes.Box(0xB81, new Vec3(0, 0, 0), new Vector3(100, 100, 30), name: "TestPlatform");   // top at 60
        var target = RefPlacementEdit.BakedPose(Boxes.Box(0xB80, new Vec3(0, 0, 40), half).Ref);                  // 20 into the platform
        var (pose, said) = TrialLane.SettleBy(target, p => DropAt(0xB80, p, half, platform));
        Assert.Equal(60f, pose.Position.Z, 3);
        Assert.Equal($"raised 20 units, where it rests on {platform.Ref.RefKey} (TestPlatform); drop lowers onto drawn surfaces (render triangles), not collision", said);
    }
}
