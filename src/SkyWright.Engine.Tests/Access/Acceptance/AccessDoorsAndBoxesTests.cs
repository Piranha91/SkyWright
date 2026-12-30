using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A door whose open position is not settled and an invisible box nobody measured, on the ways to one use: what is clear must be clear in every position of the door with the box standing.</summary>
public class AccessDoorsAndBoxesTests(ITestOutputHelper output)
{
    const float Left = 128, Right = 384;

    /// <summary>A door with a leaf across the way at one place as it is first taken and at another in its other position, where it has a second part far over every head: the two positions hold different numbers of triangles.</summary>
    static FixtureMesh Leaf(float first, float other)
    {
        static List<AccessTriangle> At(float y, float up = 0) => AccessDoorPoseTests.Box((new(-6, y - 72, up), new(6, y + 72, up + 160)));
        List<AccessTriangle> there = [.. At(other), .. At(other, 600)];
        return new([], []) { Triangles = At(first).Select(t => new FixtureTriangle(t.A, t.B, t.C, t.Layer)).ToList(), DoorPoses = () => new(null, At(first), there, At(first), there) };
    }

    /// <summary>A room with its door in another position and boxes standing takes what it can from the room with that door and no boxes, and that from the room as stored. It gives what a ground built from nothing gives, though the door
    /// has another number of triangles in each position.</summary>
    [Theory, InlineData("Dbe", "test-measured.json"), InlineData("Dbf", "test-diagnostic-solids.json")]
    public void A_ground_with_a_moved_door_and_boxes_is_the_one_built_from_nothing(string name, string file)
    {
        using var s = new Scene(name); var m = s.F.Master; var hall = s.BuildHall(outsideDoor: false, omitNav: (x, y) => x > 288 && x < 480 && y > 192 && y < 320);
        m.Wall(hall, new(512, 0), new(512, Left - 64)); m.Wall(hall, new(512, Left + 64), new(512, Right - 64)); m.Wall(hall, new(512, Right + 64), new(512, 512)); m.Solid(hall, new(300, 300, 0), new Vector3(40, 40, 20));
        m.DoorOf(hall, s.F.DoorWith("Leaf", Leaf(Left - 256, Right - 256)), new(512, 256, 0), 0, true); s.Chairs(hall, 1, 960, 960, 440); m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0));
        var bare = s.F.BareStatic("Bare"); m.Marker(hall, bare, new(512, Right, 60), new(16, 144, 120)); m.Marker(hall, bare, new(700, 200, 4), new(80, 80, 8)); m.Marker(hall, bare, new(520, Left, 170), new(60, 60, 40));
        var input = s.Input(Cal.Test, [m, s.F.Plugin("Mod")], testFile: file); var grounds = new List<AccessNpcGround>();
        NpcAccessCheck.Run(input, new NpcAccessOptions { GroundBuilt = grounds.Add, Stop = () => grounds.Count > 0 });
        var its = grounds[0].Scene; var door = Assert.Single(its.DoorsInQuestion); Assert.Equal((2, 3), (door.Poses, its.UnsettledBoxes.Count));
        var room = new AccessNpcGround(its, input.Calibration, grounds[0].Walker);
        foreach (var w in new AccessDoorWorld[] { new(new Dictionary<FormKey, int> { [door.Key] = 1 }), new(new Dictionary<FormKey, int>(), true) })
        {
            var there = its.Standing!(w); var boxed = there.WithBoxesStanding(); Assert.NotEqual(its.Collision.Count, there.Collision.Count); Assert.Equal(there.InEveryPosition, boxed.InEveryPosition);
            var taken = AccessNpcGround.WithBoxes(new AccessNpcGround(room, there, new(there, input.Calibration)), boxed, new(boxed, input.Calibration));
            var built = new AccessNpcGround(boxed, input.Calibration, room.Walker); AccessDoorPoseGroundTests.Same(built, taken, w.Name);
            // a box stands in the strict body's way and never in the generous one's, which goes on from every place as it does without the boxes
            var without = new AccessNpcGround(there, input.Calibration, room.Walker); int stopped = 0;
            for (int k = 0; k < built.Samples.Count; k++)
            {
                Assert.True(without.StepOf(k, AccessPass.Generous, true).To.SequenceEqual(taken.StepOf(k, AccessPass.Generous, true).To), $"{w.Name}: sample {k} at {built.Samples[k].P}, the generous body goes on otherwise with the boxes than without them");
                if (!without.StepOf(k, AccessPass.Strict, true).To.SequenceEqual(taken.StepOf(k, AccessPass.Strict, true).To)) stopped++;
            }
            output.WriteLine($"{name} {w.Name}: the strict body goes on otherwise from {stopped} of {built.Samples.Count} places"); if (file == "test-measured.json") Assert.True(stopped > 0, "the boxes stood in no way");
        }
    }
}
