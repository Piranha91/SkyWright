using System.Numerics;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A room with its doors in another position takes what it can from the room's own ground (<see cref="AccessNpcGround"/>). It gives what a ground built from nothing gives: on every sample whether a body stands there and
/// where it goes on to, for every solid whether it stops an NPC, and what is reached. The room's own ground is unchanged by it.</summary>
public class AccessDoorPoseGroundTests
{
    [Theory]
    [InlineData("Gpa", Cal.Test, "test-measured.json", false)] [InlineData("Gpb", Cal.Test, "test-diagnostic-solids.json", false)] [InlineData("Gpc", Cal.Shipped, "test-measured.json", false)]
    // the same room turned, x for y: a way that goes straight on past a door along y is held back by the door's x, and one along x by its y
    [InlineData("Gpd", Cal.Test, "test-measured.json", true)] [InlineData("Gpe", Cal.Shipped, "test-measured.json", true)]
    public void A_ground_taken_from_the_rooms_own_is_the_one_built_from_nothing(string name, Cal cal, string file, bool turned)
    {
        using var s = new Scene(name); var m = s.F.Master;
        Vector3 At(float x, float y, float z) => turned ? new(y, x, z) : new(x, y, z);
        Vector2 On(float x, float y) => turned ? new(y, x) : new(x, y);
        (Vector3, Vector3) Box((Vector3 Min, Vector3 Max) b) => (At(b.Min.X, b.Min.Y, b.Min.Z), At(b.Max.X, b.Max.Y, b.Max.Z));
        static bool Omitted(float x, float y) => x > 288 && x < 480 && y > 192 && y < 320 || x > 768 && x < 992;
        // no navmesh round one leaf, over a whole floor, nor over a pit that a low plate bridges at one side or the other: the crossings of both go straight on past the doors, from places a body's width and more away from either position
        var hall = s.BuildHall(outsideDoor: false, omitNav: (x, y) => turned ? Omitted(y, x) : Omitted(x, y), pitX: turned ? null : (860, 900), pitY: turned ? (860, 900) : null,
                               width: turned ? Scene.HallY : Scene.HallX, depth: turned ? Scene.HallX : Scene.HallY);
        foreach (float x in new[] { 384f, 640f }) { m.Wall(hall, On(x, 0), On(x, 192)); m.Wall(hall, On(x, 320), On(x, 512)); }
        m.Solid(hall, At(300, 300, 0), At(40, 40, 20)); m.Solid(hall, At(450, 100, 0), At(30, 60, 90)); m.Solid(hall, At(520, 256, 100), At(120, 30, 10)); m.Solid(hall, At(700, 230, 60), At(50, 50, 40));
        AccessSavedMovesTests.Guest(s, hall, "Guest", At(200, 256, 0), s.Chairs(hall, 1, turned ? 440 : 240, turned ? 440 : 240, turned ? 240 : 440)[0]);
        FixtureMesh Leaf((Vector3, Vector3) stored, (Vector3, Vector3) first, (Vector3, Vector3) second) => AccessDoorPoseTests.Door(Box(stored), Box(first), Box(second));
        (Vector3, Vector3) across = (new(-6, -72, 0), new(6, 72, 160)), along = (new(-6, -72, 0), new(138, -60, 160)), back = (new(-138, 60, 0), new(6, 72, 160));
        m.DoorOf(hall, s.F.DoorWith("LeafA", Leaf(across, along, across)), At(384, 256, 0), 0, true);
        m.DoorOf(hall, s.F.DoorWith("LeafB", Leaf(across, back, along)), At(640, 256, 0), 0, true);
        (Vector3, Vector3) over = (new(-40, -60, -4), new(40, 60, 2)), aside = (new(-40, 72, -4), new(40, 192, 2));
        m.DoorOf(hall, s.F.DoorWith("Plate", Leaf(over, aside, over)), At(880, 128, 0), 0, true);
        var input = s.Input(cal, [m, s.F.Plugin("Mod")], testFile: file); var grounds = new List<AccessNpcGround>();
        // the scan is stopped at its first ground: only the room itself is wanted of it
        NpcAccessCheck.Run(input, new NpcAccessOptions { GroundBuilt = grounds.Add, Stop = () => grounds.Count > 0 });
        var its = grounds[0].Scene; var doors = its.DoorsInQuestion.Select(d => d.Key).ToList();
        Assert.Equal((3, true), (doors.Count, its.DoorsInQuestion.All(d => d.Poses == 2)));
        var room = new AccessNpcGround(its, input.Calibration, grounds[0].Walker); int moved = 0, far = 0;
        List<AccessDoorWorld> worlds = [new(new Dictionary<Mutagen.Bethesda.Plugins.FormKey, int>(), true), .. new[] { (1, 0, 0), (0, 1, 0), (0, 0, 1), (1, 1, 1) }.Select(p => new AccessDoorWorld(new Dictionary<Mutagen.Bethesda.Plugins.FormKey, int> { [doors[0]] = p.Item1, [doors[1]] = p.Item2, [doors[2]] = p.Item3 }))];
        foreach (var w in worlds)
        {
            var there = its.Standing!(w);
            var taken = new AccessNpcGround(room, there, new(there, input.Calibration)); var built = new AccessNpcGround(there, input.Calibration, room.Walker);
            // the plate stands at x 840 to 920 in both positions; these places are 70 units and more from it, and go on to the far side of the pit past it or do not
            for (int k = 0; k < room.Samples.Count; k++) if (On(room.Samples[k].P.X, room.Samples[k].P.Y) is { X: > 700 and < 770, Y: < 330 } && !room.StepOf(k, AccessPass.Generous, true).To.SequenceEqual(built.StepOf(k, AccessPass.Generous, true).To)) far++;
            Assert.True(Same(built, taken, w.Name) > 0, "nothing stood across any way");
            for (int k = 0; k < room.Samples.Count; k += 7) if (!room.StepOf(k, AccessPass.Strict, true).To.SequenceEqual(taken.StepOf(k, AccessPass.Strict, true).To)) moved++;
        }
        Assert.True(moved > 0, "the doors changed no step, so nothing was compared");
        Assert.True(far > 0, "no crossing far from the plate changed with it");
        Same(new AccessNpcGround(its, input.Calibration, room.Walker), room, "the room itself");
    }

    /// <summary>How many ways had something across them.</summary>
    internal static int Same(AccessNpcGround built, AccessNpcGround taken, string where)
    {
        Assert.Equal(built.Samples.Count, taken.Samples.Count);
        foreach (var r in built.Scene.Refs) Assert.True(built.WallFor(r.Index) == taken.WallFor(r.Index), $"{where}: solid {r.Key} stops an NPC in one of the two");
        foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
        {
            foreach (bool unread in new[] { true, false })
                for (int k = 0; k < built.Samples.Count; k++)
                {
                    var (a, b) = (built.StepOf(k, pass, unread), taken.StepOf(k, pass, unread));
                    Assert.True(a.Stands == b.Stands && a.To.SequenceEqual(b.To), $"{where}: sample {k} at {built.Samples[k].P}, {pass}, is not the same");
                }
            for (int k = 0; k < built.Samples.Count; k++)
                Assert.True(built.OverBreaks(k, pass).SequenceEqual(taken.OverBreaks(k, pass)), $"{where}: a break crossed from sample {k} at {built.Samples[k].P}, {pass}, is not the same");
            for (int k = 0; k < built.Samples.Count; k += 211) Assert.True(built.Reach([k], pass).SetEquals(taken.Reach([k], pass)), $"{where}: reach from {k}, {pass}, is not the same");
        }
        // short ways between places all over the room, and what stands across them
        int across = 0;
        for (int k = 5; k < built.Samples.Count; k += 97)
            for (int n = 40; n < built.Samples.Count; n += 233)
            {
                var (a, b) = (built.ShortWays(built.Samples[k].P, built.Samples[n].P, null), taken.ShortWays(built.Samples[k].P, built.Samples[n].P, null));
                Assert.True(a.Count == b.Count && a.Zip(b).All(x => x.First.SequenceEqual(x.Second)), $"{where}: the short ways from {built.Samples[k].P} to {built.Samples[n].P} are not the same");
                foreach (var way in a)
                {
                    var (x, y) = (built.Across(way, null, true)!, taken.Across(way, null, true)!); if (x.Count > 0) across++;
                    Assert.True(x.SequenceEqual(y), $"{where}: what stands across a way from {built.Samples[k].P} to {built.Samples[n].P} is not the same");
                }
            }
        return across;
    }
}
