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

}

public class AccessCase4BarrierTests
{
    // Case 4 as a pure aim case (Codex's S0 review item 3; the S1 lane's fault 7). The chair (960, 440, facing south) stands
    // in a pocket in the hall's north-east corner, x 872..1016, y 360..504. The master walls the pocket's west side (x 856..872,
    // y 344..384) and gives NPCs a way in of their own: a corridor along the north wall (y 384..504) from x 640, whose mouth is
    // a step 60 u high (x 640..704). NPC walking ground ramps over it (the test calibration's npc.step-up is 64); the player can
    // neither step (40) nor jump (48 standing, 56 running) onto it. A later plugin adds a screen, a SKYL_STATIC wall 16 thick
    // and 256 high, across the pocket's south side (y 344..360, x 864 to the east wall): the player still stands within reach
    // (92 u from the chair) but every line from the eye to the chair meets the screen; NPCs come round by the corridor and sit
    // by the front entry. Nothing passes through anything: the screen stops bodies and the line, each by its own declared row
    // (layers.static.blocks-npc-body, layers.static.blocks-player-body, layers.static.stops-aim). The oracle tests prove the
    // NPC's other way, the player's stance and that no line reaches the chair.
    internal static (Scene S, FixtureRef Chair, FixturePlugin Plugin, FixtureRef Screen, FixtureRef Step) Build()
    {
        var s = new Scene("Ac4");
        // the corridor's squares over the step (x 576..768, y 384..512) are a ramp up, the step's top and a ramp down
        var hall = s.BuildHall(omitNav: (x, y) => y > 384 && x > 576 && x < 768, addNav: nav =>
        {
            foreach (var (y0, y1) in new[] { (384f, 448f), (448f, 512f) })
            {
                Scene.Square(nav, 576, y0, 640, y1, 0, 60);
                Scene.Square(nav, 640, y0, 704, y1, 60, 60);
                Scene.Square(nav, 704, y0, 768, y1, 60, 0);
            }
        });
        var m = s.F.Master;
        s.L(m.Solid(hall, new Vector3(864, 364, 0), new Vector3(16, 40, 256)), "pocket wall");
        s.L(m.Solid(hall, new Vector3(752, 376, 0), new Vector3(224, 16, 256)), "corridor wall");
        var step = s.L(m.Solid(hall, new Vector3(672, 448, 0), new Vector3(64, 128, 60)), "step");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var plugin = s.F.Plugin("Screen");
        var screen = s.L(plugin.Solid(hall, new Vector3(944, 352, 0), new Vector3(160, 16, 256)), "screen");
        s.Focus(chair);
        return (s, chair, plugin, screen, step);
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
    public void On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1() =>
        On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1_player_half() =>
        On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1_in(Half.Both);

    static void On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1_in(Half half)
    {
        var (s, _, plugin, _) = Build();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, plugin], Scene.Ordinary);
        // NPCs: the only navmesh lies flat 130 units under the chair, which shows neither that one gets to it nor that none ever did
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, notAssessed: ["NPC-ACCESS|sit|chair|npcs-in-room|-: NotAssessed at WalkingGroundAtUsePoint: NpcUsePointOffWalkingGround"]); return; }
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [ramp by {plugin.FileName}] npc 0 player 1" +
                          $"\n  impact PLAYER-ACCESS|sit|chair|player|-: {Lost(Step.StanceReached)}; repaired by ramp; Accessible at Completion (if MovementSetup C1: NotActive)")
                 .Player(1, (1, Lost(Step.StanceReached) + "; Accessible at Completion (if MovementSetup C1: NotActive)"))
                 .Totals(1, 1, 0, 1), run, Show.Warnings | Show.Impacts | Show.PlayerUses | Show.BySetup | Show.Totals);
    }

    [Fact]
    public void On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1() =>
        On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1_player_half() =>
        On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1_in(Half.Both);

    static void On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1_in(Half half)
    {
        var (s, _, plugin, _) = Build();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, plugin], Scene.C1);
        // NPCs: the only navmesh lies flat 130 units under the chair, which shows neither that one gets to it nor that none ever did
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, notAssessed: ["NPC-ACCESS|sit|chair|npcs-in-room|-: NotAssessed at WalkingGroundAtUsePoint: NpcUsePointOffWalkingGround"]); return; }
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, "Accessible at Completion (if MovementSetup C1: Active)"))
                 .Totals(0, 0, 0, 0), run, Show.Warnings | Show.PlayerUses | Show.Totals);
    }

}
