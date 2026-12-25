using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;
using V = SkyWright.Engine.AccessComparisonVerdict;
using NP = SkyWright.Engine.NoPreviousUseKind;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's red cases 1 to 8 (plan 13.1, 13.2, 10R.5, 10R.11): decide whether there is a loss before assigning it to a mod.
// Every scene is the standard hall (Scene.BuildHall) with its chair in the north-east corner at (960, 440) facing south
// unless a case says otherwise; Scene.CornerWall closes that corner off.

static class LossBeforeMod
{
    public const string Npc = "NPC-ACCESS|sit|chair01|npcs-in-room|-";

    /// <summary>Cases 1 and 7: the master's chair stands in the north-east corner, which the master's corner wall closes
    /// (out of reach before); Mover moves it into the open middle of the hall (640, 256); Pillar stands a 128 u pillar over it.</summary>
    public static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Mover, FixturePlugin Pillar) MovedIntoTheOpen(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        s.L(s.F.Master.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "master corner wall");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(640, 256, 0));
        var pillar = s.F.Plugin("Pillar"); s.L(pillar.Solid(hall, new Vector3(640, 256, 0), new Vector3(128, 128, 256)), "pillar");
        return (s, hall, chair, mover, pillar);
    }

    public static FixturePlugin CornerWalls(Scene s, FixtureRoom hall, string name = "Walls")
    {
        var p = s.F.Plugin(name);
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        return p;
    }

    public static string NpcUses(Scene s, IReadOnlyList<FixturePlugin> order, Part parts, Func<AccessUseResult, bool>? only = null) =>
        Uses(s, NpcAccessCheck.Run(s.Input(Cal.Test, order)), parts, only);

    public static string PlayerUses(Scene s, IReadOnlyList<FixturePlugin> order, Part parts) =>
        Uses(s, PlayerAccessCheck.Run(s.Input(Cal.Test, order)), parts);
}

public class AccessS2LossBeforeModTests
{
    [Fact]
    public void Case01_a_chair_out_of_reach_before_moved_into_the_open_and_blocked_there_is_a_loss_against_the_movers_version()
    {
        var (s, _, _, mover, pillar) = LossBeforeMod.MovedIntoTheOpen("S2a1");
        using var _s = s;
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, Literal(Before, V.NoLoss), Viable(Own(mover), V.Loss), "repairs [pillar] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, mover, pillar], Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case02_an_original_that_cannot_be_read_leaves_the_literal_comparison_open_and_the_loss_against_the_new_version_stands()
    {
        var s = new Scene("S2a2");
        using var _s = s;
        var hall = s.BuildHall();
        var oldBase = s.F.Chair("OldChair");
        s.F.Unreadable(s.F.Meshes.Keys.Single(k => k.EndsWith("oldchair.nif", StringComparison.Ordinal)));
        var chair = s.Chairs(hall, 1, 960, 960, 440, oldBase)[0];
        s.Focus(chair);
        var refit = s.F.Plugin("Refit"); refit.Rebase(chair, s.F.Chair("NewChair"));
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, Literal(Before, V.Open) + " ShapeUnread", Viable(Own(refit), V.Loss), "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, refit, walls], Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case03_a_newly_placed_seat_blocked_by_another_mod_is_a_loss_against_its_version_and_removing_it_is_never_offered()
    {
        var s = new Scene("S2a3");
        using var _s = s;
        var hall = s.BuildHall();
        var seats = s.F.Plugin("Seats");
        var chair = s.L(seats.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "new chair");
        s.Focus(chair);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block("NPC-ACCESS|sit|new chair|npcs-in-room|-", Literal(Before, V.NoPreviousUse, NP.MissingTarget),
                                           Viable(Own(seats), V.Loss), "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, seats, walls], Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case04_an_existing_chair_given_a_new_set_of_entries_and_blocked_by_another_mod_follows_the_same_rule()
    {
        var s = new Scene("S2a4");
        using var _s = s;
        var hall = s.BuildHall();
        var chairBase = s.F.Chair();
        var chair = s.Chairs(hall, 1, 960, 960, 440, chairBase)[0];
        s.Focus(chair);
        var entries = s.F.Plugin("Entries");
        s.F.OverrideChair(entries, chairBase, "ChairLeft", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front,Left")]);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, Literal(Before, V.Loss), Viable(Own(entries), V.Loss), "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, entries, walls], Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case05a_a_chair_whose_mod_needs_another_plugins_navmesh_is_a_loss_by_the_evaluated_mods_and_not_its_own_defect()
    {
        // Review item 4, example 1: Seats places the chair and states the hall's navmesh with a gap (x 512..576); Patch, enabled
        // and not selected, loads after it and fills the gap. With Seats and its masters alone the chair is out of reach; in
        // Seats' own setup (the previous setup plus Seats, Patch loaded) it works; Walls closes it.
        var s = new Scene("S2a5a");
        using var _s = s;
        var hall = s.BuildHall();
        var seats = s.F.Plugin("Seats");
        var chair = s.L(seats.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "new chair");
        seats.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        s.Focus(chair);
        var patch = s.F.Plugin("Patch"); patch.Navmesh(hall, s.HallNavWithDoor());
        s.NotSelected.Add(patch);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block("NPC-ACCESS|sit|new chair|npcs-in-room|-", "kind Lost", Literal(Before, V.NoPreviousUse, NP.MissingTarget),
                                           Viable(Own(seats), V.Loss), "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, seats, patch, walls], Part.Kind | Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case05b_a_seat_whose_file_cannot_be_read_with_its_masters_alone_keeps_the_loss_measured_in_its_own_setup()
    {
        // Review item 4, example 2: the chair's model is served only by Archive (enabled, not selected, not a master of
        // Seats), so with Seats and its masters alone the shape cannot be read; Seats' own setup holds Archive.
        var s = new Scene("S2a5b");
        using var _s = s;
        var hall = s.BuildHall();
        var seatBase = s.F.Chair("ArchiveChair");
        var path = s.F.Meshes.Keys.Single(k => k.EndsWith("archivechair.nif", StringComparison.Ordinal));
        var mesh = s.F.Lookup(path)!;
        s.F.Unreadable(path);
        var archive = s.F.Plugin("Archive");
        s.NotSelected.Add(archive);
        s.ArmMeshes.Add((path, mesh, archive.FileName));
        var seats = s.F.Plugin("Seats");
        var chair = s.L(seats.Place(hall, seatBase, new Vector3(960, 440, 0), MathF.PI), "new chair");
        s.Focus(chair);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block("NPC-ACCESS|sit|new chair|npcs-in-room|-", "kind Lost", Literal(Before, V.NoPreviousUse, NP.MissingTarget),
                                           Viable(Own(seats), V.Loss), "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, archive, seats, walls], Part.Kind | Part.Comparisons | Part.Repairs));
    }

    [Fact]
    public void Case06_a_use_that_works_combined_with_every_step_proved_builds_no_earlier_setup_and_runs_no_cause_search() =>
        Case06_a_use_that_works_combined_with_every_step_proved_builds_no_earlier_setup_and_runs_no_cause_search_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case06_a_use_that_works_combined_with_every_step_proved_builds_no_earlier_setup_and_runs_no_cause_search_player_half() =>
        Case06_a_use_that_works_combined_with_every_step_proved_builds_no_earlier_setup_and_runs_no_cause_search_in(Half.Both);

    static void Case06_a_use_that_works_combined_with_every_step_proved_builds_no_earlier_setup_and_runs_no_cause_search_in(Half half)
    {
        var s = new Scene("S2a6");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32)), "stool");
        var input = s.Input(Cal.Test, [s.F.Master, rug]);
        var npc = NpcAccessCheck.Run(input);
        var checks = half == Half.Both ? new[] { npc, PlayerAccessCheck.Run(input) } : [npc];
        var src = (FixtureSceneSource)input.Scenes!;
        int earlier = src.Builds.Count(b => AccessPreviousState.Parse(b.Arm)?.Kind is AccessPreviousKind.ModsOwnArm or AccessPreviousKind.MastersAlone);
        int undone = src.Builds.Count(b => b.Undone > 0);
        int searched = checks.SelectMany(c => c.Uses).Count(u => u.Search is not null);
        string counts = $"earlier setups built {earlier}, undo sets built {undone}, uses searched {searched}, " +
                        $"counted {checks.Sum(c => c.Work.EarlierSetupsBuilt)} setups and {checks.Sum(c => c.Work.CauseSearches)} searches\n";
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "outcome Accessible at Completion")) +
                     (half == Half.Npc ? "" : Expected("player", Block("PLAYER-ACCESS|sit|chair01|player|-", "outcome Accessible at Completion"))) +
                     "earlier setups built 0, undo sets built 0, uses searched 0, counted 0 setups and 0 searches\n",
                     string.Concat(checks.Select(c => Uses(s, c, Part.Outcome))) + counts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Case07_a_moved_chair_restored_to_its_earlier_placement_is_a_repair_only_where_the_use_works_there(bool worksThere)
    {
        if (worksThere)
        {
            // The master's chair stands in the open at (300, 440); Mover moves it into the north-east corner; Walls closes the corner.
            var s = new Scene("S2a7w");
            using var _s = s;
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 300, 300, 440)[0];
            s.Focus(chair);
            var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(960, 440, 0));
            var walls = LossBeforeMod.CornerWalls(s, hall);
            Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "repairs [chair01] Proved or [wall] Proved")),
                         LossBeforeMod.NpcUses(s, [s.F.Master, mover, walls], Part.Repairs));
        }
        else
        {
            // Case 1's scene: the earlier placement is the closed corner, so putting the chair back restores nothing.
            var (s, _, _, mover, pillar) = LossBeforeMod.MovedIntoTheOpen("S2a7n");
            using var _s = s;
            Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "repairs [pillar] Proved")),
                         LossBeforeMod.NpcUses(s, [s.F.Master, mover, pillar], Part.Repairs));
        }
    }
}

/// <summary>Case 8: one fixture per branch of 10R.5, the two examples of review item 5, and "no previous use" with its three
/// outcomes. (Review item 4's two examples are case 5.)</summary>
public class AccessS2DecisionBranchTests
{
    [Fact]
    public void Case08a_a_cause_in_a_passage_between_the_named_actors_room_and_the_chair_is_found()
    {
        // Review item 5, example 1: the guest lives in the Pantry and sits in the hall's chair, through the Passage; Wall stands a
        // wall across the Passage. The hall itself does not change.
        var s = new Scene("S2a8a");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var passage = s.L(s.F.Room("Passage")); m.Floor(passage, 0, 0, 512, 512);
        var pantry = s.L(s.F.Room("Pantry")); m.Floor(pantry, 0, 0, 512, 512);
        var (hp, ph) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                   passage, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (pq, qp) = m.LoadDoors(passage, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                   pantry, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        m.Navmesh(passage, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), ph.Key).DoorAt(new Vector2(480, 256), pq.Key));
        m.Navmesh(pantry, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), qp.Key));
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        m.Navmesh(hall, s.HallNavWithDoor().DoorAt(new Vector2(992, 128), hp.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(m.Actor(pantry, npc, new Vector3(256, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        var wall = s.F.Plugin("Wall"); s.L(wall.Wall(passage, new Vector2(256, 0), new Vector2(256, 512)), "passage wall");
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|chair01|guest|guest task", "outcome Lost at Start", "repairs [passage wall] Proved"),
                         Block(LossBeforeMod.Npc, "outcome Accessible at Completion", "repairs none")),
                     LossBeforeMod.NpcUses(s, [m, wall], Part.Outcome | Part.Repairs));
    }

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case08a_a_block_an_exterior_mod_stands_over_the_load_door_outside_cuts_the_players_way_in()
    {
        // Review item 5, example 2: no interior changes; City stands a block over the hall door's outdoor side.
        var s = new Scene("S2a8p");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var city = s.F.Plugin("City"); BlockOutside(s, city, "city wall");
        Assert.Equal(Expected("player", Block("PLAYER-ACCESS|sit|chair01|player|-", "outcome Lost at Start", "repairs [city wall] Proved")),
                     LossBeforeMod.PlayerUses(s, [s.F.Master, city], Part.Outcome | Part.Repairs));
    }

    [Fact]
    public void Case08b_a_chair_each_evaluated_mod_closes_alone_is_said_to_be_closed_by_each_alone()
    {
        // Review item 11: Walls' corner wall alone closes the chair, and Nav's navmesh (no walking ground in the corner) alone
        // closes it too; the smallest repair spans both.
        var s = new Scene("S2a8b");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        var nav = s.F.Plugin("Nav"); nav.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 800 && y > 288));
        string mods = string.Join(", ", new[] { walls.FileName, nav.FileName }.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, $"kind ClosedByEachAlone by {mods}")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, walls, nav], Part.Kind));
    }

    [Fact]
    public void Case08c_a_mod_that_closes_the_working_chair_of_a_master_that_is_a_mod_is_a_counted_loss_with_its_repair()
    {
        // Plan 13.24 (2): the chair is its master's, and that master is a mod, so losing it is the counted loss with its repair. "Out of
        // reach with it and its masters alone" is for base-game content only (Ag5).
        var s = new Scene("S2a8c");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var walls = LossBeforeMod.CornerWalls(s, hall);
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "kind Lost", "repairs [wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, walls], Part.Kind | Part.Repairs));
    }

    /// <summary>10R.5 (d): the master's chair stands in its closed north-east corner; Mover moves it to the south-east corner
    /// (960, 72) facing north; Crates, enabled and not selected, closes the south-east corner. Mover's own setup has the
    /// chair out of reach; Mover with its masters alone has it in reach.</summary>
    static (Scene S, FixtureRoom Hall, FixturePlugin Crates, FixturePlugin Mover) AlreadyOut(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        s.F.Master.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var crates = s.F.Plugin("Crates"); s.L(crates.Wall(hall, new Vector2(800, 0), new Vector2(1024, 224)), "south-east wall");
        s.NotSelected.Add(crates);
        var mover = s.F.Plugin("Mover"); mover.Move(chair, new Vector3(960, 72, 0), 0);
        return (s, hall, crates, mover);
    }

    [Fact]
    public void Case08d_in_a_pair_a_chair_already_out_of_reach_in_its_mods_setup_is_already_out_of_reach_without_the_other_mod()
    {
        var (s, hall, crates, mover) = AlreadyOut("S2a8d");
        using var _s = s;
        var rugs = s.F.Plugin("Rugs"); rugs.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32));
        string mods = string.Join(", ", new[] { mover.FileName, rugs.FileName }.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, $"kind AlreadyOutOfReachWithoutOtherMod by {mods}")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, crates, mover, rugs], Part.Kind));
    }

    [Fact]
    public void Case08d_in_a_one_mod_selection_the_same_chair_is_a_clash_with_the_mod_outside_the_selection()
    {
        var (s, _, crates, mover) = AlreadyOut("S2a8e");
        using var _s = s;
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "kind Lost", "repairs [south-east wall] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, crates, mover], Part.Kind | Part.Repairs));
    }

    [Fact]
    public void Case08e_in_a_one_mod_selection_a_loss_on_a_target_the_mod_did_not_place_widens_its_candidates_to_mods_outside()
    {
        // Review item 3: Nav's navmesh closes the divided hall's south opening; Crate, enabled and not selected, closes its north
        // opening. Nav with its masters alone leaves the chair in reach, so the other half of the clash is Crate.
        var (s, hall, _) = DividedHall.Build("S2a8f");
        using var _s = s;
        var nav = s.F.Plugin("Nav"); nav.Navmesh(hall, s.HallNavWithDoor((x, y) => DividedHall.UnderPartition(x, y) || x > 512 && x < 576 && y < 128));
        var crate = s.F.Plugin("Crate"); DividedHall.North(s, crate, hall, "north box");
        s.NotSelected.Add(crate);
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "kind Lost", "repairs [navmesh Hall] Proved or [north box] Proved")),
                     LossBeforeMod.NpcUses(s, [s.F.Master, crate, nav], Part.Kind | Part.Repairs));
    }

    [Fact]
    public void Case08_no_previous_use_has_three_outcomes_missing_inputs_missing_target_and_measured_failure()
    {
        // Missing inputs: the master's cook has a task on the master's chair, but only Hire places the cook, so the cook is
        // known to be absent from the earlier setup: the task did not exist there, a definite "no previous use" (plan 13.11 1).
        // Missing target: Seats places a new chair, which works in Seats' setup and which Walls closes. Measured failure: Own
        // places a new chair and closes it off itself. Unreadable input (plan 13.11 1): the master's cook has a task on the
        // master's chair, whose model cannot be read; Refit gives the chair a readable model and Walls closes it. The earlier
        // setup's comparison stays open with its reason, as in case 2: neither a loss nor "no previous use".
        var expected = new System.Text.StringBuilder();
        string Inputs()
        {
            var s = new Scene("S2a8i");
            using var _s = s;
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            s.Focus(chair);
            var (cook, packs) = s.F.Npc("Cook", chair);
            s.L(packs[0], "cook task");
            var hire = s.F.Plugin("Hire"); s.L(hire.Actor(hall, cook, new Vector3(256, 256, 0)), "cook");
            var walls = LossBeforeMod.CornerWalls(s, hall);
            expected.Append(Expected("npc", Block("NPC-ACCESS|sit|chair01|cook|cook task", Literal(Before, V.NoPreviousUse, NP.MissingInputs), Viable(Own(hire), V.Loss))));
            return LossBeforeMod.NpcUses(s, [s.F.Master, hire, walls], Part.Comparisons, u => u.Use.OriginOrPackage is not null);
        }
        string Target()
        {
            var s = new Scene("S2a8t");
            using var _s = s;
            var hall = s.BuildHall();
            var seats = s.F.Plugin("Seats");
            var chair = s.L(seats.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "new chair");
            s.Focus(chair);
            var walls = LossBeforeMod.CornerWalls(s, hall);
            expected.Append(Expected("npc", Block("NPC-ACCESS|sit|new chair|npcs-in-room|-", Literal(Before, V.NoPreviousUse, NP.MissingTarget), Viable(Own(seats), V.Loss))));
            return LossBeforeMod.NpcUses(s, [s.F.Master, seats, walls], Part.Comparisons);
        }
        string Failure()
        {
            var s = new Scene("S2a8m");
            using var _s = s;
            var hall = s.BuildHall();
            var own = s.F.Plugin("Own");
            var chair = s.L(own.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "new chair");
            s.L(own.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "own wall");
            s.Focus(chair);
            var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, own]));
            expected.Append(Expected("npc", Block("NPC-ACCESS|sit|new chair|npcs-in-room|-", Literal(Before, V.NoPreviousUse, NP.MissingTarget),
                                                  Viable(Own(own), V.NoPreviousUse, NP.MeasuredFailure))) + "claimed lost: False\n");
            return Uses(s, r, Part.Comparisons) + $"claimed lost: {r.Uses.Any(u => u.Outcome.Kind == AccessOutcomeKind.Lost)}\n";
        }
        string Unread()
        {
            var s = new Scene("S2a8u");
            using var _s = s;
            var hall = s.BuildHall();
            var oldBase = s.F.Chair("OldChair");
            s.F.Unreadable(s.F.Meshes.Keys.Single(k => k.EndsWith("oldchair.nif", StringComparison.Ordinal)));
            var chair = s.Chairs(hall, 1, 960, 960, 440, oldBase)[0];
            s.Focus(chair);
            var (cook, packs) = s.F.Npc("Cook", chair);
            s.L(packs[0], "cook task"); s.L(s.F.Master.Actor(hall, cook, new Vector3(256, 256, 0)), "cook");
            var refit = s.F.Plugin("Refit"); refit.Rebase(chair, s.F.Chair("NewChair"));
            var walls = LossBeforeMod.CornerWalls(s, hall);
            expected.Append(Expected("npc", Block("NPC-ACCESS|sit|chair01|cook|cook task", Literal(Before, V.Open) + " ShapeUnread", Viable(Own(refit), V.Loss))));
            return LossBeforeMod.NpcUses(s, [s.F.Master, refit, walls], Part.Comparisons, u => u.Use.OriginOrPackage is not null);
        }
        var actual = Inputs() + Target() + Failure() + Unread();
        Assert.Equal(expected.ToString(), actual);
    }
}
