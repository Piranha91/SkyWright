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
        Assert.Equal(Expected("npc", Block(LossBeforeMod.Npc, "outcome Accessible at BodyRoomAtEntry")) +
                     (half == Half.Npc ? "" : Expected("player", Block("PLAYER-ACCESS|sit|chair01|player|-", "outcome Accessible at Completion"))) +
                     "earlier setups built 0, undo sets built 0, uses searched 0, counted 0 setups and 0 searches\n",
                     string.Concat(checks.Select(c => Uses(s, c, Part.Outcome))) + counts);
    }

}

/// <summary>Case 8: one fixture per branch of 10R.5, the two examples of review item 5, and "no previous use" with its three
/// outcomes. (Review item 4's two examples are case 5.)</summary>
public class AccessS2DecisionBranchTests
{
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

}
