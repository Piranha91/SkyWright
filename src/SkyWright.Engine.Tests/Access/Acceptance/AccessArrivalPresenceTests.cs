using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 10 item (5): the fixture's arm view decides whether a door from outdoors is there by its enable chain in the
// arm's own order, as the real reader does; an arrival whose door rests on a chain not read to its end says so.

public class AccessArrivalPresenceTests
{
    /// <summary>The outside door's own teleport, which an override of it keeps.</summary>
    static (FixtureRef, Vector3, float) Back(FixtureRef inside) => (inside, new Vector3(64, 256, 0), Scene.FacingYaw(new Vector2(1, 0)));

    static (Scene S, FixtureRoom Hall, FixtureRef Outside, FixtureRef Inside) Build(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall(outsideDoor: false);
        var (inside, outside) = s.F.Master.LoadDoorOutside(hall, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0),
                                                           new Vector3(-512, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(-600, 256, 0));
        s.L(inside, "hall door"); s.L(outside, "outside door");
        return (s, hall, outside, inside);
    }

    static IReadOnlyList<AccessArrival> FromOutdoors(Scene s, FixtureRoom hall, IReadOnlyList<FixturePlugin> order) =>
        s.Input(Cal.Test, order).Scenes!.Build(AccessArms.Combined, []).View!.Arrivals(hall.Cell.ToString()).Where(a => a.FromCell is null).ToList();

    [Fact]
    public void A_door_from_outdoors_disabled_through_its_enable_parent_brings_no_one_in()
    {
        // A later plugin gives the outside door an enable parent, a chest in the hall it disables; the door's own flag is clear. The
        // chain decides: the door is not there, so no arrival comes into the hall from outdoors. The control without the plugin
        // has the one arrival, its presence read to the end.
        var (s, hall, outside, inside) = Build("Ap1");
        using var _s = s;
        var parent = s.L(s.F.Master.Place(hall, s.F.ChestBase, new Vector3(512, 480, 0), 0), "gate chest");
        var gate = s.F.Plugin("Gate");
        gate.Disable(parent);
        gate.Disable(outside, parent, door: Back(inside));
        Assert.Equal(new[] { false }, FromOutdoors(s, hall, [s.F.Master]).Select(a => a.PresenceUnresolved));
        Assert.Empty(FromOutdoors(s, hall, [s.F.Master, gate]));
    }

    [Fact]
    public void A_door_whose_enable_chain_loops_keeps_its_arrival_and_says_its_presence_is_unresolved()
    {
        // A later plugin makes the outside door its own enable parent: the chain cannot be read to an end. The arrival is kept
        // (its own flag is clear) and marked, so a check that relies on it can say the way is not settled.
        var (s, hall, outside, inside) = Build("Ap2");
        using var _s = s;
        var gate = s.F.Plugin("Gate");
        gate.Disable(outside, outside, door: Back(inside));
        Assert.Equal(new[] { true }, FromOutdoors(s, hall, [s.F.Master, gate]).Select(a => a.PresenceUnresolved));
    }
}
