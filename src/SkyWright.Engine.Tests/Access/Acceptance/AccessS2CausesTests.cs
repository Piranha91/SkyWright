using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's red cases 18 to 23 (plan 12.3, 13.5, 9.4): causes are sets kept by subset, never by size; "needed" only from the
// tested superset; a budget that ends leaves every loss standing; one record that cuts twice is one record-level repair; and
// the narrowed search finds what the unfiltered one finds.

public class AccessS2CausesTests
{
    [Fact]
    public void Case18_two_cause_sets_neither_containing_the_other_are_both_kept_past_an_intersection()
    {
        // The reviewer's intersection (plan 13.5): the door's two ways into the middle of the hall are the north gap G1 of a partition at x 416,
        // which A closes, and its south gap G2; the only way on to the chair is the middle gap G3 of a partition at x 672. The
        // master stands two thin posts in G2 and two in G3 (a post B and a post C each, passable). B's base record widens
        // every post B to fill its gap, and C's every post C. So the way by G1 needs A, B and C, and the way by G2 needs B and
        // C: the smallest repair is {B, C}, which a search keeping only the smaller set at the middle ({A}) would miss.
        var s = new Scene("S2d18");
        using var _s = s;
        bool Omit(float x, float y) => x > 384 && x < 448 && y > 128 && y < 384 || x > 640 && x < 704 && (y < 192 || y > 320);
        var hall = s.BuildHall(omitNav: Omit);
        var m = s.F.Master;
        m.Wall(hall, new Vector2(416, 128), new Vector2(416, 384));
        m.Wall(hall, new Vector2(672, 0), new Vector2(672, 192));
        m.Wall(hall, new Vector2(672, 320), new Vector2(672, 512));
        var thin = new FixtureMesh([new FixtureBox(new(-8, -8, 0), new(8, 8, 256), AccessFixture.Static)], []);
        var wide = new FixtureMesh([new FixtureBox(new(-16, -64, 0), new(16, 64, 256), AccessFixture.Static)], []);
        var postB = s.L(s.F.StaticOf("PostB", thin), "post B");
        var postC = s.L(s.F.StaticOf("PostC", thin), "post C");
        foreach (var at in new[] { new Vector3(416, 64, 0), new Vector3(672, 256, 0) }) { m.Place(hall, postB, at); m.Place(hall, postC, at); }
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var a = s.F.Plugin("A"); s.L(a.Solid(hall, new Vector3(416, 448, 0), new Vector3(32, 128, 256)), "box A");
        var b = s.F.Plugin("B"); s.F.OverrideStatic(b, postB, "PostBWide", wide);
        var c = s.F.Plugin("C"); s.F.OverrideStatic(c, postC, "PostCWide", wide);
        // after output (turn 20): with the posts alone thin again box A still stands on a short way, the one by the north gap
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "repairs [post B + post C + box A] Proved or [post B + post C] Likely")),
                     LossBeforeMod.NpcUses(s, [m, a, b, c], Part.Repairs));
    }

    [Fact]
    public void Case19_a_repair_at_the_target_itself_beyond_a_cut_the_routes_share_is_found()
    {
        // The divided hall with the master's box in the south opening: every way to the chair crosses the north opening, which
        // Wall closes. Local's navmesh also leaves no walking ground round the chair (x 896..1024, y 384..512). Only undoing
        // both brings the use back.
        var (s, hall, _) = DividedHall.Build("S2d19");
        using var _s = s;
        DividedHall.South(s, s.F.Master, hall, "master box");
        var wall = s.F.Plugin("Wall"); DividedHall.North(s, wall, hall, "north box");
        var local = s.F.Plugin("Local"); local.Navmesh(hall, s.HallNavWithDoor((x, y) => DividedHall.UnderPartition(x, y) || x > 896 && y > 384));
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "repairs [navmesh Hall + north box] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, wall, local], Part.Repairs));
    }

    [Fact]
    public void Case20_needed_is_not_claimed_where_another_combination_of_changes_restores_a_support()
    {
        // A pit (x 512..704, wider than the test calibration's jump) crosses the hall; the master's plank bridges its north end.
        // Close sets a box on the plank. Ledge lays a new floor over the pit's south end with navmesh on it; Rail (after Ledge)
        // sets a box on the ledge. With every other change undone the closing box alone keeps the chair out of reach, but with
        // Ledge kept and Rail undone the chair is reached past it, so the closing box is not needed.
        var s = new Scene("S2d20");
        using var _s = s;
        var hall = s.BuildHall(pitX: (512, 704), omitNav: (x, y) => x > 512 && x < 704 && y < 384);
        var m = s.F.Master;
        s.L(m.Floor(hall, 512, 384, 704, 512, 0, 8), "plank");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var close = s.F.Plugin("Close"); s.L(close.Solid(hall, new Vector3(608, 448, 0), new Vector3(192, 128, 256)), "closing box");
        var ledge = s.F.Plugin("Ledge");
        s.L(ledge.Floor(hall, 512, 0, 704, 128, 0, 8), "ledge");
        ledge.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 704 && y > 128 && y < 384));
        var rail = s.F.Plugin("Rail", m, ledge); s.L(rail.Solid(hall, new Vector3(608, 64, 0), new Vector3(192, 128, 256)), "rail");
        // after output (turn 20): with the rail alone gone the closing box still stands on a short way, the one over the plank
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "repairs [closing box] Proved or [rail] Likely", "needed none")),
                     LossBeforeMod.NpcUses(s, [m, close, ledge, rail], Part.Repairs | Part.Needed));
    }

    [Fact]
    public void Case21_when_the_budget_ends_every_remaining_loss_stands_with_its_cause_not_isolated()
    {
        // The divided hall with the master's box in the south opening and three chairs beyond it. Five plugins each stand a box
        // in the north opening, each alone closing it: only undoing all five reopens it, more than a repair may hold.
        var s = new Scene("S2d21");
        using var _s = s;
        var hall = s.BuildHall(omitNav: DividedHall.UnderPartition);
        var m = s.F.Master;
        m.Wall(hall, new Vector2(544, 128), new Vector2(544, 384));
        DividedHall.South(s, m, hall, "master box");
        var chairs = s.Chairs(hall, 3, 640, 928, 440);
        s.Focus(chairs);
        var boxes = Enumerable.Range(1, 5).Select(i => { var p = s.F.Plugin("Box" + i); DividedHall.North(s, p, hall, "box " + i, 532 + 6 * i); return p; }).ToList();
        var input = s.Input(Cal.Test, [m, .. boxes]);
        var npc = NpcAccessCheck.Run(input);
        var rows = AccessCauses.Findings([npc]).Rows.Select(r => s.Sub(r.Identity)).Where(r => r.StartsWith("NPC-ACCESS", StringComparison.Ordinal))
                               .Order(StringComparer.Ordinal).Select(r => "row " + r + "\n");
        string Chair(int i) => Block($"NPC-ACCESS|sit|chair0{i}|npcs-in-room|-", "outcome Lost at OnTheWay", "cause not isolated among 5 changes");
        Assert.Equal(Expected("npc", Chair(1), Chair(2), Chair(3)) +
                     string.Concat(Enumerable.Range(1, 3).Select(i => $"row NPC-ACCESS|sit|chair0{i}|npcs-in-room|-|unknown\n")),
                     Uses(s, npc, Part.Outcome | Part.NotIsolated) + string.Concat(rows));
    }

    [Fact]
    public void Case22_one_plugin_record_that_cuts_two_independent_ways_is_one_warning_per_way()
    {
        // A master partition along y 288 (x 512..1024) parts the hall's east half into a north lane and a south lane, each with a
        // chair. Strip's hall navmesh deletes the column x 576..640 in both lanes: two cuts with no edge in common, one record.
        // Plan 13.183: each proved break is a warning of its own naming the same record. Values: impl/S3b/HANDBACK-6.md.
        var s = new Scene("S2d22");
        using var _s = s;
        bool Partition(float x, float y) => x > 512 && y > 256 && y < 320;
        var hall = s.BuildHall(omitNav: Partition);
        var m = s.F.Master;
        m.Wall(hall, new Vector2(512, 288), new Vector2(1024, 288));
        var north = s.L(m.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "chair north");
        var south = s.L(m.Place(hall, s.F.Chair(), new Vector3(960, 72, 0), 0), "chair south");
        s.Focus(north, south);
        var strip = s.F.Plugin("Strip"); strip.Navmesh(hall, s.HallNavWithDoor((x, y) => Partition(x, y) || x > 576 && x < 640));
        var run = s.Run(Cal.Test, [m, strip]);
        s.Check(new Expect().Warnings(2)
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair north|npcs-in-room|-: {Say.Lost(AccessStep.OnTheWay)}; repaired by navmesh Hall")
                 .Finding($"finding OneUnit [navmesh Hall by {strip.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair south|npcs-in-room|-: {Say.Lost(AccessStep.OnTheWay)}; repaired by navmesh Hall")
                 .Totals(2, 2, 2, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }

    [Fact]
    public void Case23_the_narrowed_cause_search_and_the_unfiltered_search_give_the_same_losses_and_repairs()
    {
        // Case 6's divided hall with its two blockers, the unrelated navmesh edit and three unrelated crates elsewhere in the hall.
        var (s, hall, _) = DividedHall.Build("S2d23");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var edit = s.F.Plugin("NavEdit"); edit.Navmesh(hall, s.HallNavWithDoor(DividedHall.UnderPartition).Delete((x, y) => x < 64 && y < 64));
        var crates = s.F.Plugin("Crates");
        foreach (var at in new[] { new Vector3(200, 100, 0), new Vector3(300, 420, 0), new Vector3(800, 100, 0) }) crates.Solid(hall, at, new Vector3(32, 32, 32));
        IReadOnlyList<FixturePlugin> order = [s.F.Master, north, south, edit, crates];
        var narrowed = NpcAccessCheck.Run(s.Input(Cal.Test, order));
        var unfiltered = NpcAccessCheck.Run(s.Input(Cal.Test, order) with { UnfilteredCauseSearch = true });
        var expected = Expected("npc", Block(LossBeforeMod.Npc, "outcome Lost at OnTheWay", "repairs [north box] Proved or [south box] Likely"));   // after output (turn 20): the north box then still stands on a short way
        Assert.Equal("narrowed\n" + expected + "unfiltered\n" + expected,
                     "narrowed\n" + Uses(s, narrowed, Part.Outcome | Part.Repairs) + "unfiltered\n" + Uses(s, unfiltered, Part.Outcome | Part.Repairs));
    }
}
