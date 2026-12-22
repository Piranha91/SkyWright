using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, cases 3, 4 and 5.

public class AccessCase3OneWallTests
{
    // One chair in the hall's north-east corner, facing south. A later plugin adds one wall across the corner (Scene.CornerWall,
    // from (800, 512) to (1024, 288)), closing the chair off from the rest of the hall for NPCs and the player alike; the navmesh
    // is unchanged. The player can still stand within reach of the chair on the hall side of the wall, so what the player
    // loses is the line from the eye to the chair (AimLine), not every stance (the oracle tests show both).
    internal const float SideChairX = 900;

    internal static (Scene S, FixtureRef Chair, FixturePlugin WallPlugin, FixtureRef Wall) Build(bool sideEntry)
    {
        var s = new Scene("Ac3");
        var hall = s.BuildHall();
        // the side-entry chair has one entry marker allowing Front and Left at heading 0; which world side Left names is the
        // calibration's declared sense (seat.entry-side-sense), so the verdicts of 3b read it, and the test files declare the
        // seated actor's left: east for a chair facing south
        var chairBase = sideEntry ? s.F.Chair("SideChair", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front, Left")]) : s.F.Chair();
        float x = sideEntry ? SideChairX : 960;
        var chair = s.Chairs(hall, 1, x, x, 440, chairBase)[0];
        var plugin = s.F.Plugin("Wall");
        // with a side entry the wall is short and stands only in front of the chair: the left approach survives
        var wall = sideEntry
            ? s.L(plugin.Wall(hall, new Vector2(SideChairX - 40, 392), new Vector2(SideChairX + 40, 392)), "wall")
            : s.L(plugin.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        s.Focus(chair);
        return (s, chair, plugin, wall);
    }

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void One_wall_closes_a_chair_to_both_actors_with_the_navmesh_unchanged(Cal cal)
    {
        var (s, _, plugin, wall) = Build(sideEntry: false);
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, plugin]);
        if (cal == Cal.Test)
            s.Check(new Expect().Warnings(1)
                     .Finding($"finding OneUnit [wall by {plugin.FileName}] npc 1 player 1")
                     .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint)))
                     .Player(1, (1, Lost(Step.AimLine)))
                     .Totals(1, 2, 1, 1), run);
        else
            s.Check(new Expect().Warnings(0)
                     .Npc(1, (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcWallUnmeasured, ("object", s.Name(wall))))), run, Show.Warnings | Show.NpcUses);
    }

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void With_a_surviving_side_entry_the_lost_front_approach_is_a_note(Cal cal)
    {
        var (s, _, plugin, wall) = Build(sideEntry: true);
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, plugin]);
        if (cal == Cal.Test)
            s.Check(new Expect().Warnings(0)
                     .Npc(1, (1, "PreservedWithLostOption at Completion [lost the front approach]"))
                     .Totals(0, 0, 0, 0), run, Show.Warnings | Show.NpcUses | Show.Totals);
        else
            s.Check(new Expect().Warnings(0)
                     .Npc(1, (1, NA(Step.WalkingGroundAtUsePoint, Code.NpcWallUnmeasured, ("object", s.Name(wall))))), run, Show.Warnings | Show.NpcUses);
    }
}

public class AccessCase4BarrierTests
{
    // The master is Skyrim.esm so the collision marker keeps its game FormKey and the marker table settles it (solid to the
    // player, not to NPCs). A later plugin puts a marker box 4 u thick and 256 high across the chair's front, from x 900 to
    // 1020 at y 400: the player can stand in front of it, but every line from the eye to the chair meets it. NPCs walk the
    // unchanged navmesh through it and sit.
    static (Scene S, FixtureRef Chair, FixturePlugin Plugin, FixtureRef Barrier) Build()
    {
        var s = new Scene("Ac4", masterName: "Skyrim");
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var plugin = s.F.Plugin("Barrier");
        var barrier = s.L(plugin.Marker(hall, s.F.CollisionMarker, new Vector3(960, 400, 128), new Vector3(120, 4, 256)), "barrier");
        s.Focus(chair);
        return (s, chair, plugin, barrier);
    }

    [Theory]
    [InlineData(Cal.Test)]
    [InlineData(Cal.Shipped)]
    public void A_barrier_stops_the_players_line_while_NPCs_sit(Cal cal)
    {
        var (s, chair, plugin, barrier) = Build();
        using var _s = s;
        var run = s.Run(cal, [s.F.Master, plugin]);
        if (cal == Cal.Test)
            s.Check(new Expect().Warnings(1)
                     .Finding($"finding OneUnit [barrier by {plugin.FileName}] npc 0 player 1")
                     .Npc(1, (1, Ok(Step.Completion)))
                     .Player(1, (1, Lost(Step.AimLine)))
                     .Totals(1, 1, 0, 1), run);
        else
            s.Check(new Expect().Warnings(0)
                     .Player(1, (1, NA(Step.AimLine, Code.PickLineStopUnmeasured, ("object", s.Name(barrier)), ("target", s.Name(chair))))),
                    run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessCase5LedgeJumpTests
{
    // A chair on a platform 130 u high in the hall's north-east corner (x 768..1024, y 256..512), reached in the master by a
    // ramp up its west side. A later plugin removes the ramp. 130 u is above the test calibration's ordinary jump (48 standing,
    // 56 running) and within setup C1's running jump (140): the chair is reached by a jump with C1 only.
    static (Scene S, FixtureRef Chair, FixturePlugin Plugin, FixtureRoom Hall) Build()
    {
        var s = new Scene("Ac5");
        var hall = s.BuildHall();
        s.F.Master.Solid(hall, new Vector3(896, 384, 0), new Vector3(256, 256, 130));
        var rampBase = s.F.StaticOf("Ramp", new FixtureMesh([], []) with
        {
            Triangles = [new FixtureTriangle(new(-260, -64, 0), new(0, -64, 130), new(0, 64, 130), AccessFixture.Static),
                         new FixtureTriangle(new(-260, -64, 0), new(0, 64, 130), new(-260, 64, 0), AccessFixture.Static)],
        });
        var ramp = s.L(s.F.Master.Place(hall, rampBase, new Vector3(768, 384, 0)), "ramp");
        var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 440, 130), MathF.PI), "chair");
        var plugin = s.F.Plugin("Ledge");
        plugin.Remove(ramp);
        s.Focus(chair);
        return (s, chair, plugin, hall);
    }

    [Fact]
    public void On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1()
    {
        var (s, _, plugin, _) = Build();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, plugin], Scene.Ordinary);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [ramp by {plugin.FileName}] npc 0 player 1" +
                          $"\n  impact PLAYER-ACCESS|sit|chair|player|-: {Lost(Step.StanceReached)}; repaired by ramp; Accessible at Completion (if MovementSetup C1: NotActive)")
                 .Player(1, (1, Lost(Step.StanceReached) + "; Accessible at Completion (if MovementSetup C1: NotActive)"))
                 .Totals(1, 1, 0, 1), run, Show.Warnings | Show.Impacts | Show.PlayerUses | Show.BySetup | Show.Totals);
    }

    [Fact]
    public void On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1()
    {
        var (s, _, plugin, _) = Build();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, plugin], Scene.C1);
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, "Accessible at Completion (if MovementSetup C1: Active)"))
                 .Totals(0, 0, 0, 0), run, Show.Warnings | Show.PlayerUses | Show.Totals);
    }

    [Fact]
    public void With_the_active_setup_not_identified_both_conditional_results_are_shown_and_no_warning()
    {
        var (s, _, plugin, _) = Build();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, plugin], Scene.NotIdentified);
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, NA(Step.StanceReached, Code.SetupNotIdentified) +
                                "; Lost at StanceReached (if MovementSetup ordinary: NotIdentified)" +
                                "; Accessible at Completion (if MovementSetup C1: NotIdentified)"))
                 .Totals(0, 0, 0, 0), run, Show.Warnings | Show.PlayerUses | Show.BySetup | Show.Totals);
    }

    [Fact]
    public void With_the_shipped_file_the_jump_limits_are_not_assessed()
    {
        var (s, chair, plugin, hall) = Build();
        using var _s = s;
        var run = s.Run(Cal.Shipped, [s.F.Master, plugin], Scene.Ordinary);
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, NA(Step.StanceReached, Code.JumpLimitsUnmeasured, ("place", hall.EditorId), ("target", s.Name(chair))))),
                run, Show.Warnings | Show.PlayerUses);
    }
}
