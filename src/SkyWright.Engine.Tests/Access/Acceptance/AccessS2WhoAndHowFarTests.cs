using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;
using V = SkyWright.Engine.AccessComparisonVerdict;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's red cases 9 to 12 (plan 13.3): who is assessed and from where. A named actor uses its own start only; a use with no
// named actor belongs to the NPCs who arrive through a load door or are placed in the cell; a shared reach search keeps which
// starts reached each place; a verdict needs the last measured step, so a reserved seat or a begun entry is not a sit.

static class WhoAndHowFar
{
    /// <summary>The hall and a Cellar behind a load door on the hall's east wall (as Ah1): the cellar door stands at (256, 8)
    /// facing north, arrival (256, 64). Block lays a block across the cellar's whole width at y 96, between the door and
    /// anyone standing further north in the cellar.</summary>
    public static (Scene S, FixtureRoom Hall, FixtureRoom Cellar, FixturePlugin Block) HallAndCellar(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                                 cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        s.L(hallSide, "hall cellar door"); s.L(cellarSide, "cellar door");
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cellarSide.Key));
        var block = s.F.Plugin("Block");
        s.L(block.Solid(cellar, new Vector3(256, 96, 0), new Vector3(512, 16, 256)), "block");
        return (s, hall, cellar, block);
    }
}

public class AccessS2WhoAndHowFarTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Case10_a_use_with_no_named_actor_is_assessed_from_door_arrivals_and_from_actors_placed_in_the_cell(bool sweeper)
    {
        // Block stands a full partition across the hall at x 544, cutting the door's arrival off from the chair; a sweeper (an
        // NPC with no task) may stand on the chair's side.
        var s = new Scene(sweeper ? "S2b10s" : "S2b10");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        if (sweeper) { var (npc, _) = s.F.Npc("Sweeper"); s.L(s.F.Master.Actor(hall, npc, new Vector3(800, 256, 0)), "sweeper"); }
        var block = s.F.Plugin("Block"); s.L(block.Wall(hall, new Vector2(544, 0), new Vector2(544, Scene.HallY)), "partition");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, block]));
        Assert.Equal(Expected("npc", sweeper
                         ? Block(LossBeforeMod.Npc, "outcome Accessible at BodyRoomAtEntry")
                         : Block(LossBeforeMod.Npc, "outcome Lost at OnTheWay")),
                     Uses(s, r, Part.Outcome));
    }

    [Fact]
    public void Case11_a_shared_reach_search_keeps_which_starts_reached_each_place()
    {
        // Block walls off the hall's south-east quarter (x 544..1024, y 0..256); a sweeper stands inside it. Chair N (960, 440)
        // is reached from the hall door only, chair S (960, 72, facing north) from the sweeper only.
        var s = new Scene("S2b11");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var north = s.L(m.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "chair N");
        var south = s.L(m.Place(hall, s.F.Chair(), new Vector3(960, 72, 0), 0), "chair S");
        s.Focus(north, south);
        var (npc, _) = s.F.Npc("Sweeper"); s.L(m.Actor(hall, npc, new Vector3(800, 128, 0)), "sweeper");
        var block = s.F.Plugin("Block");
        block.Wall(hall, new Vector2(544, 0), new Vector2(544, 256));
        block.Wall(hall, new Vector2(544, 256), new Vector2(1024, 256));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, block]));
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|chair N|npcs-in-room|-", "outcome Accessible at BodyRoomAtEntry"),
                         Block("NPC-ACCESS|sit|chair S|npcs-in-room|-", "outcome Accessible at BodyRoomAtEntry")),
                     Uses(s, r, Part.Outcome));
    }

}
