using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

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
    [Fact]
    public void Case09_a_named_actor_never_takes_another_actors_start_when_one_of_two_starts_is_cut()
    {
        // The guest stands in the hall and the cook in the cellar beyond the block; both have a task on the hall's chair.
        var (s, hall, cellar, block) = WhoAndHowFar.HallAndCellar("S2b9");
        using var _s = s;
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (guest, gp) = s.F.Npc("Guest", chair); s.L(m.Actor(hall, guest, new Vector3(256, 256, 0)), "guest"); s.L(gp[0], "guest task");
        var (cook, cp) = s.F.Npc("Cook", chair); s.L(m.Actor(cellar, cook, new Vector3(256, 400, 0)), "cook"); s.L(cp[0], "cook task");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, block]));
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|chair01|cook|cook task", "outcome Lost at Start", "reached from none"),
                         Block("NPC-ACCESS|sit|chair01|guest|guest task", "outcome Accessible at Completion", "reached from NamedActor guest")),
                     Uses(s, r, Part.Outcome | Part.ReachedFrom, u => u.Use.OriginOrPackage is not null));
    }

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
                         ? Block(LossBeforeMod.Npc, "outcome Accessible at Completion", "reached from PlacedActor sweeper")
                         : Block(LossBeforeMod.Npc, "outcome Lost at WalkingGroundAtUsePoint", "reached from none")),
                     Uses(s, r, Part.Outcome | Part.ReachedFrom));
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
                         Block("NPC-ACCESS|sit|chair N|npcs-in-room|-", "outcome Accessible at Completion", "reached from DoorArrival hall door"),
                         Block("NPC-ACCESS|sit|chair S|npcs-in-room|-", "outcome Accessible at Completion", "reached from PlacedActor sweeper")),
                     Uses(s, r, Part.Outcome | Part.ReachedFrom));
    }

    [Fact]
    public void Case12_a_reserved_seat_and_a_begun_entry_are_each_not_a_sit()
    {
        // chair01 (960, 440): Clutter puts a box on the seat (z 40..128), so an NPC reaches the front and begins the entry but
        // cannot sweep into the seat. chair02 (300, 440): the cook's task names it, and the cook stands in the cellar beyond the
        // block: the task can claim the seat, the cook cannot arrive.
        var (s, hall, cellar, block) = WhoAndHowFar.HallAndCellar("S2b12");
        using var _s = s;
        var m = s.F.Master;
        var c1 = s.Chairs(hall, 1, 960, 960, 440)[0];
        var c2 = s.L(m.Place(hall, s.F.Chair(), new Vector3(300, 440, 0), MathF.PI), "chair02");
        s.Focus(c1, c2);
        var (cook, cp) = s.F.Npc("Cook", c2); s.L(m.Actor(cellar, cook, new Vector3(256, 400, 0)), "cook"); s.L(cp[0], "cook task");
        var clutter = s.F.Plugin("Clutter"); s.L(clutter.Solid(hall, new Vector3(960, 440, 40), new Vector3(48, 48, 88)), "box on the seat");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, block, clutter]));
        string Line(AccessUseResult u) => $"{s.Sub(AccessIdentity.Use(u.Use))}: accessible {u.Outcome.Kind == AccessOutcomeKind.Accessible}, last step {u.Outcome.Step}\n";
        var shown = r.Uses.Where(u => u.Use.Target == c1.Key.ToString() && u.Use.OriginOrPackage is null || u.Use.Target == c2.Key.ToString() && u.Use.OriginOrPackage is not null)
                          .Select(Line).Order(StringComparer.Ordinal);
        Assert.Equal("NPC-ACCESS|sit|chair01|npcs-in-room|-: accessible False, last step SweepIntoSeat\n" +
                     "NPC-ACCESS|sit|chair02|cook|cook task: accessible False, last step Start\n",
                     string.Concat(shown));
    }
}
