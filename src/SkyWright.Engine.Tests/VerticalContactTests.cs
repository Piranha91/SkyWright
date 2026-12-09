using SkyWright.Engine;
using Xunit;
using P = SkyWright.Engine.VerticalContact.P3;
using T = SkyWright.Engine.VerticalContact.Tri;

namespace SkyWright.Engine.Tests;

/// <summary>The Drop contact rule's cases (decided 2026-12-08; numbers as in the feedback log), through the one owner the
/// workbench's Drop and the physics drop share. M is lowered, the others stay; each answer is what stops M first and how far
/// down, in literal figures.</summary>
public sealed class VerticalContactTests
{
    static T[] Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        P[] v =
        {
            new(x0, y0, z0), new(x1, y0, z0), new(x1, y1, z0), new(x0, y1, z0),
            new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1),
        };
        int[] i = { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        return Enumerable.Range(0, 12).Select(k => new T(v[i[3 * k]], v[i[3 * k + 1]], v[i[3 * k + 2]])).ToArray();
    }

    /// <summary>A wall with no thickness in the plane x = <paramref name="x"/>.</summary>
    static T[] Panel(double x, double y0, double y1, double z0, double z1) =>
        new[] { new T(new(x, y0, z0), new(x, y1, z0), new(x, y1, z1)), new T(new(x, y0, z0), new(x, y1, z1), new(x, y0, z1)) };

    /// <summary>A flat sheet with no thickness at height <paramref name="z"/>.</summary>
    static T[] Sheet(double x0, double y0, double x1, double y1, double z) =>
        new[] { new T(new(x0, y0, z), new(x1, y0, z), new(x1, y1, z)), new T(new(x0, y0, z), new(x1, y1, z), new(x0, y1, z)) };

    static (string Name, T[] Tris) Floor(double z = 0) => ("floor", Sheet(-1000, -1000, 1000, 1000, z));

    /// <summary>What stops M first and how far down ("name distance"), or "nothing".</summary>
    static string Lower(T[] m, params (string Name, T[] Tris)[] others)
    {
        var tris = new List<T>(); var group = new List<int>();
        for (int g = 0; g < others.Length; g++) { tris.AddRange(others[g].Tris); group.AddRange(Enumerable.Repeat(g, others[g].Tris.Length)); }
        var least = VerticalContact.Least(m, tris, group, 512);
        if (least.Count == 0) return "nothing";
        var first = least.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key).First();
        return FormattableString.Invariant($"{others[first.Key].Name} {Math.Round(first.Value, 3)}");
    }

    /// <summary>Every other that stops M, with its distance.</summary>
    static string[] All(T[] m, params (string Name, T[] Tris)[] others)
    {
        var tris = new List<T>(); var group = new List<int>();
        for (int g = 0; g < others.Length; g++) { tris.AddRange(others[g].Tris); group.AddRange(Enumerable.Repeat(g, others[g].Tris.Length)); }
        return VerticalContact.Least(m, tris, group, 512).OrderBy(kv => kv.Key).Select(kv => FormattableString.Invariant($"{others[kv.Key].Name} {Math.Round(kv.Value, 3)}")).ToArray();
    }

    // ---- the three ways two sets first meet, each alone (the families)

    [Fact]
    public void A_corner_over_the_inside_of_one_large_triangle_is_found_50_down()
    {
        var tri = new[] { new T(new(-300, -300, 0), new(300, -300, 0), new(0, 300, 0)) };
        Assert.Equal("tri 50", Lower(Box(0, 0, 50, 10, 10, 60), ("tri", tri)));
    }

    [Fact]
    public void A_corner_below_under_the_inside_of_a_face_is_found_20_down()
    {
        // an upward spike whose tip (30, 60, 30) is under the slab's underside, off its diagonal
        var spike = new[]
        {
            new T(new(25, 55, 0), new(35, 55, 0), new(30, 60, 30)), new T(new(35, 55, 0), new(35, 65, 0), new(30, 60, 30)),
            new T(new(35, 65, 0), new(25, 65, 0), new(30, 60, 30)), new T(new(25, 65, 0), new(25, 55, 0), new(30, 60, 30)),
        };
        Assert.Equal("spike 20", Lower(Box(0, 0, 50, 100, 100, 60), ("spike", spike)));
    }

    [Fact]
    public void Two_crossed_bars_meet_edge_on_edge_10_down()
    {
        // a ridge along X at z 50 over a ridge along Y at z 40: no corner of either lies over the other
        var barX = new[] { new T(new(-50, -5, 60), new(50, -5, 60), new(50, 0, 50)), new T(new(-50, -5, 60), new(50, 0, 50), new(-50, 0, 50)),
                           new T(new(-50, 5, 60), new(50, 5, 60), new(50, 0, 50)), new T(new(-50, 5, 60), new(50, 0, 50), new(-50, 0, 50)) };
        var barY = new[] { new T(new(-5, -50, 30), new(-5, 50, 30), new(0, 50, 40)), new T(new(-5, -50, 30), new(0, 50, 40), new(0, -50, 40)),
                           new T(new(5, -50, 30), new(5, 50, 30), new(0, 50, 40)), new T(new(5, -50, 30), new(0, 50, 40), new(0, -50, 40)) };
        Assert.Equal("barY 10", Lower(barX, ("barY", barY)));
    }

    // ---- the decided cases

    [Fact]
    public void Case1_boxes_side_by_side_sharing_a_wall_plane_pass_and_the_floor_stops_it_10_down() =>
        Assert.Equal(new[] { "floor 10" }, All(Box(0, 0, 10, 100, 100, 110), ("neighbour", Box(100, 0, 10, 200, 100, 110)), Floor()));

    [Fact]
    public void Case2_a_shorter_neighbour_sharing_the_wall_plane_is_passed() =>
        Assert.Equal(new[] { "floor 10" }, All(Box(0, 0, 10, 100, 100, 110), ("neighbour", Box(100, 0, 0, 200, 100, 5)), Floor()));

    [Fact]
    public void Case3_a_neighbour_touched_only_at_one_corner_seen_from_above_is_passed() =>
        Assert.Equal(new[] { "floor 10" }, All(Box(0, 0, 10, 100, 100, 110), ("neighbour", Box(100, 100, 0, 200, 200, 5)), Floor()));

    static T[] Table() => Box(0, 0, 45, 100, 100, 50).Concat(Box(40, 40, 5, 60, 60, 45)).ToArray();   // top slab 45..50 on a pedestal down to 5
    static T[] Plate() => Box(40, 40, 50, 60, 60, 53);

    [Fact]
    public void Case4_a_table_with_a_plate_on_it_leaves_the_plate_and_lands_on_the_floor_5_down() =>
        Assert.Equal(new[] { "floor 5" }, All(Table(), ("plate", Plate()), Floor()));

    [Fact]
    public void Case5_a_plate_on_a_table_already_rests_on_it() =>
        Assert.Equal("table 0", Lower(Plate(), ("table", Table()), Floor()));

    [Fact]
    public void Case6_a_box_on_an_identical_box_rests_and_the_lower_one_lands_on_the_floor()
    {
        Assert.Equal("lower 0", Lower(Box(0, 0, 110, 100, 100, 210), ("lower", Box(0, 0, 10, 100, 100, 110)), Floor()));
        Assert.Equal(new[] { "floor 10" }, All(Box(0, 0, 10, 100, 100, 110), ("upper", Box(0, 0, 110, 100, 100, 210)), Floor()));
    }

    [Fact]
    public void Case7_a_panel_over_another_in_one_vertical_plane_lands_on_it_100_down_and_the_lower_one_on_the_floor()
    {
        Assert.Equal("lower 100", Lower(Panel(50, 0, 100, 220, 320), ("lower", Panel(50, 0, 100, 20, 120)), Floor()));
        Assert.Equal(new[] { "floor 20" }, All(Panel(50, 0, 100, 20, 120), ("upper", Panel(50, 0, 100, 220, 320)), Floor()));
    }

    [Fact]
    public void Case8_a_panel_flush_against_a_boxs_side_lands_on_the_boxs_top_edge_30_down() =>
        Assert.Equal("box 30", Lower(Panel(50, 20, 80, 100, 200), ("box", Box(50, 0, 0, 150, 100, 70)), Floor()));

    [Fact]
    public void Case9_a_flat_sheet_on_a_table_top_already_rests_on_it() =>
        Assert.Equal("table 0", Lower(Sheet(20, 20, 80, 80, 50), ("table", Table()), Floor()));

    [Fact]
    public void Case10_a_tip_over_the_top_edge_of_a_wall_with_no_thickness_lands_on_it_20_down()
    {
        // a point-down pyramid, its tip at (50, 50, 120), over a wall in the plane x = 50 whose top edge is at 100
        P tip = new(50, 50, 120); P a = new(30, 30, 170), b = new(70, 30, 170), c = new(70, 70, 170), d = new(30, 70, 170);
        var pyramid = new[] { new T(a, b, tip), new T(b, c, tip), new T(c, d, tip), new T(d, a, tip) };
        Assert.Equal("wall 20", Lower(pyramid, ("wall", Panel(50, 0, 100, 0, 100)), Floor()));
    }

    [Fact]
    public void Case11_boxes_overlapping_by_a_hundredth_seen_from_above_stop_40_down() =>
        Assert.Equal("below 40", Lower(Box(0, 20, 45, 100.01, 80, 145), ("below", Box(100, 0, 0, 200, 100, 5)), Floor()));

    // ---- the cases the amendment was made for

    /// <summary>Case 12 (W1): an L-shaped shelf (a plank 5..10 with a back wall up to 30) under a box that stands on the plank flush
    /// against the back wall. The shelf's wall rises beside the contact, yet the shelf leaves the box: 5 onto the floor.</summary>
    [Fact]
    public void W1_a_shelf_whose_back_wall_rises_beside_the_box_standing_on_it_still_lowers_5_onto_the_floor()
    {
        var shelf = Box(0, 0, 5, 100, 100, 10).Concat(Box(90, 0, 10, 100, 100, 30)).ToArray();
        Assert.Equal(new[] { "floor 5" }, All(shelf, ("box", Box(40, 20, 10, 90, 80, 30)), Floor()));
    }

    /// <summary>Case 12's mirror: a chest under a lid (50..55, wider than the chest) whose skirt hangs down to 30 flush beside
    /// the chest's side. The lid's skirt runs down beside the contact, yet the chest leaves the lid: 10 onto the floor. And the
    /// lid, lowered, already rests on the chest (its skirt would meet the floor 30 down).</summary>
    [Fact]
    public void W1_mirrored_a_chest_under_a_lid_with_a_hanging_skirt_still_lowers_10_onto_the_floor()
    {
        var chest = Box(0, 0, 10, 100, 100, 50);
        var lid = Box(-5, -5, 50, 105, 105, 55).Concat(Box(100, -5, 30, 105, 105, 50)).ToArray();
        Assert.Equal(new[] { "floor 10" }, All(chest, ("lid", lid), Floor()));
        Assert.Equal(new[] { "chest 0", "floor 30" }, All(lid, ("chest", chest), Floor()));
    }

    /// <summary>Case 13 (W2): a box slides down flush beside a wall with no thickness whose bottom edge (5) is under the box (10) and
    /// over the floor. Coming level with the wall's bottom edge is not landing on it.</summary>
    [Fact]
    public void W2_a_box_sliding_down_beside_a_thin_wall_does_not_land_on_the_walls_bottom_edge() =>
        Assert.Equal(new[] { "floor 10" }, All(Box(0, 0, 10, 100, 100, 110), ("wall", Panel(100, 0, 100, 5, 120)), Floor()));

    /// <summary>W3: a box flush against a wider box's side face, starting above it. The side face is two triangles, and their
    /// shared diagonal runs under the box's corners (at heights 10 and 30): the box passes the top edge (it is beside it) and
    /// the diagonal (it slides along the face), and lands on the floor 50 down.</summary>
    [Fact]
    public void W3_a_box_flush_against_a_wall_does_not_land_on_the_wall_faces_own_diagonal() =>
        Assert.Equal(new[] { "floor 50" }, All(Box(0, 25, 50, 100, 75, 150), ("wall", Box(100, 0, 0, 200, 100, 40)), Floor()));

    /// <summary>W4: a box standing in the inside corner of two walls that meet at a right angle (one model), flush against
    /// both and starting above their tops. Seen from above the walls wrap round the box's corner on three sides, but no part
    /// of either wall is under the box: it slides down the corner and lands on the floor 50 down, not on the walls' tops 10
    /// down.</summary>
    [Fact]
    public void W4_a_box_in_the_inside_corner_of_two_walls_slides_down_it_onto_the_floor() =>
        Assert.Equal(new[] { "floor 50" }, All(Box(0, 0, 50, 50, 50, 150),
            ("walls", Box(-10, -10, 0, 0, 100, 40).Concat(Box(-10, -10, 0, 100, 0, 40)).ToArray()), Floor()));

    // ---- R86: a floor under a ceiling, shelf top or lid of the same model is a floor

    static (string Name, T[] Tris) Hall() => ("hall", Sheet(-200, -200, 200, 200, 0).Concat(Sheet(-200, -200, 200, 200, 300)).ToArray());
    static (string Name, T[] Tris) Ground(double z) => ("ground", Sheet(-1000, -1000, 1000, 1000, z));

    /// <summary>A1: a box standing on a hall piece's floor (a sheet at 0; the same object has a ceiling sheet at 300), the
    /// ground 100 below. The ceiling is not beside the box, so the floor is a floor: the box already rests on the hall.</summary>
    [Fact]
    public void A1_a_box_on_a_hall_pieces_floor_rests_on_it_though_the_piece_has_a_ceiling() =>
        Assert.Equal("hall 0", Lower(Box(10, 50, 0, 30, 70, 20), Hall(), Ground(-100)));

    /// <summary>A2 and A4: the same box 50 above the floor lands on it 50 down; 0.004 above (under the slack) it rests, and
    /// 0.006 above it lowers 0.006: both end on the hall's floor, not on the ground under it.</summary>
    [Fact]
    public void A2_A4_the_box_above_the_halls_floor_lands_on_it_from_50_from_under_the_slack_and_from_just_over_it()
    {
        Assert.Equal("hall 50", Lower(Box(10, 50, 50, 30, 70, 70), Hall(), Ground(-100)));
        Assert.Equal("hall 0", Lower(Box(10, 50, 0.004, 30, 70, 20.004), Hall(), Ground(-100)));
        Assert.Equal("hall 0.006", Lower(Box(10, 50, 0.006, 30, 70, 20.006), Hall(), Ground(-100)));
    }

    /// <summary>R98 (B3, B3b): a pillar 0..300 standing on the hall piece's floor and touching its ceiling with its top, and
    /// the same pillar 0.004 short of the ceiling. The ceiling is at the pillar's top, not beside it: the pillar rests on the
    /// floor. With an inclusive far end both read "ground 100".</summary>
    [Fact]
    public void B3_a_pillar_from_a_hall_pieces_floor_to_its_ceiling_rests_on_the_floor()
    {
        Assert.Equal("hall 0", Lower(Box(10, 50, 0, 30, 70, 300), Hall(), Ground(-100)));
        Assert.Equal("hall 0", Lower(Box(10, 50, 0, 30, 70, 299.996), Hall(), Ground(-100)));
    }

    /// <summary>R99, limit (d), pinned as what the owner answers: a hall piece lowered over a sheet floating at 150 inside it,
    /// the ground 400 below. The sheet has nothing else on any contact line, so the hall's ceiling and the sheet read as apart
    /// and the hall passes through it to the ground; the truth is the ceiling stopping on the sheet 150 down.</summary>
    [Fact]
    public void Limit_a_hall_piece_lowered_over_a_sheet_floating_inside_it_passes_through_the_sheet() =>
        Assert.Equal("ground 400", Lower(Hall().Tris, ("sheet", Sheet(-50, -50, 50, 50, 150)), Ground(-400)));

    /// <summary>A3: a cupboard (a shelf sheet at 0 and a top sheet at 40, one object) with a box 20 high on the shelf, the
    /// ground 30 below: the box rests on the shelf.</summary>
    [Fact]
    public void A3_a_box_on_a_cupboards_shelf_rests_on_it_under_the_cupboards_top() =>
        Assert.Equal("cupboard 0", Lower(Box(10, 10, 0, 30, 30, 20),
            ("cupboard", Sheet(0, 0, 50, 50, 0).Concat(Sheet(0, 0, 50, 50, 40)).ToArray()), Ground(-30)));

    /// <summary>A1's mirror: the hall piece is lowered, with a box 0..20 standing inside it on its floor and the ground 400
    /// below. Its floor leaves the box; its ceiling comes down onto the box 280 down. R87: with the box's underside 0.004 or
    /// 0.006 under the hall's floor (under and over the slack) the floor still passes it, and the ceiling meets the box.</summary>
    [Fact]
    public void A1_mirrored_a_hall_piece_lowered_over_a_box_standing_in_it_stops_when_its_ceiling_meets_the_box()
    {
        Assert.Equal("box 280", Lower(Hall().Tris, ("box", Box(10, 50, 0, 30, 70, 20)), Ground(-400)));
        Assert.Equal("box 280.004", Lower(Hall().Tris, ("box", Box(10, 50, -0.004, 30, 70, 19.996)), Ground(-400)));
        Assert.Equal("box 280.006", Lower(Hall().Tris, ("box", Box(10, 50, -0.006, 30, 70, 19.994)), Ground(-400)));
    }

    /// <summary>The third clause alone: a box 0..20 touching a hall piece's ceiling from below (the piece's ceiling sheet at
    /// 20, its floor sheet at -280), the ground under that. The box's top is beside the piece, not under it: the box leaves
    /// the ceiling and lands on the piece's floor 280 down.</summary>
    [Fact]
    public void A_box_touching_a_hall_pieces_ceiling_from_below_lowers_280_onto_its_floor() =>
        Assert.Equal("hall 280", Lower(Box(10, 50, 0, 30, 70, 20),
            ("hall", Sheet(-200, -200, 200, 200, -280).Concat(Sheet(-200, -200, 200, 200, 20)).ToArray()), Ground(-400)));

    /// <summary>Case 12 with a box taller than the shelf's back wall (the box 10..50, the wall up to 30): the shelf still leaves
    /// the box and lands 5 down on the floor.</summary>
    [Fact]
    public void W1_tall_a_shelf_under_a_box_taller_than_its_back_wall_still_lowers_5_onto_the_floor()
    {
        var shelf = Box(0, 0, 5, 100, 100, 10).Concat(Box(90, 0, 10, 100, 100, 30)).ToArray();
        Assert.Equal(new[] { "floor 5" }, All(shelf, ("box", Box(40, 20, 10, 90, 80, 50)), Floor()));
    }

    /// <summary>A known limit, pinned as what the owner answers: a panel with no thickness standing on a one-sided floor
    /// exactly in the plane of the same model's wall. The wall rises beside the panel from every contact, so each reads as the
    /// wall's foot beside the panel and is discarded: the panel goes through the floor to the ground 100 below.</summary>
    [Fact]
    public void Limit_a_panel_standing_in_the_plane_of_a_models_wall_goes_through_that_models_one_sided_floor() =>
        Assert.Equal("ground 100", Lower(Panel(0, 20, 60, 0, 50),
            ("room", Sheet(-200, -200, 200, 200, 0).Concat(Panel(0, -200, 200, 0, 300)).ToArray()), Ground(-100)));

    // ---- the slack, stated once

    /// <summary>A sheet 0.004 under a table top's height is a touch (it rests on the top); one 0.008 under is past the slack
    /// (0.005 here), so the top is a surface above it. The sheet then leaves the slab through its underside (it does not come
    /// down onto an underside) and what stops it is the pedestal's top under the slab, 4.992 down.</summary>
    [Fact]
    public void A_surface_within_the_slack_is_a_touch_and_one_past_it_is_not()
    {
        Assert.Equal(0.005, VerticalContact.Slack(0), 6);
        Assert.Equal(0.015, VerticalContact.Slack(100000), 6);
        Assert.Equal("table 0", Lower(Sheet(20, 20, 80, 80, 49.996), ("table", Table()), Floor()));
        Assert.Equal("table 4.992", Lower(Sheet(20, 20, 80, 80, 49.992), ("table", Table()), Floor()));
    }
}
