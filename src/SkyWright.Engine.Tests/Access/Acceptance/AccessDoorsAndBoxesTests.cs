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

    /// <summary>What fills the right gap beside the door: nothing, an invisible box nobody measured, or a solid of the same size.</summary>
    public enum Filled { None, Box, Solid }

    /// <summary>A hall cut by a wall with two gaps, a chair beyond it, a guest before it and, where asked for, a host beyond it. One door with one leaf shuts the gap <paramref name="first"/> as it is first taken and the gap
    /// <paramref name="other"/> in its other position. What fills the right gap is the master's own or a mod's (<paramref name="ofMod"/>).</summary>
    (AccessUseResult Use, string Guest, string? Host) Fork(string name, float first, float other, Filled right, bool ofMod, bool host = false)
    {
        using var s = new Scene(name); var hall = s.BuildHall(outsideDoor: false); var m = s.F.Master;
        m.Wall(hall, new(512, 0), new(512, Left - 64)); m.Wall(hall, new(512, Left + 64), new(512, Right - 64)); m.Wall(hall, new(512, Right + 64), new(512, 512));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var guest = s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var its = host ? s.L(m.Actor(hall, s.F.Npc("Host").Npc, new Vector3(800, 256, 0)), "host") : null;
        m.DoorOf(hall, s.F.DoorWith("Leaf", Leaf(first - 256, other - 256)), new(512, 256, 0), 0, true);
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new(60, 60, 0), new Vector3(8, 8, 8)); var of = ofMod ? mod : m;
        if (right == Filled.Box) s.L(of.Marker(hall, s.F.BareStatic("Bare"), new(512, Right, 60), new(16, 144, 120)), "box"); else if (right == Filled.Solid) s.L(of.Solid(hall, new(512, Right, 0), new(16, 144, 120)), "solid");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json")).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        output.WriteLine($"{name} {u.Outcome.Kind} {u.Outcome.Reason?.Code} from {string.Join(" ", u.ReachedFrom.Select(x => s.Sub(x.Subject)))} | {s.Sub(u.Outcome.Reason?.Sentence ?? "")} | {string.Join(" / ", u.Outcome.AlsoWithheldBy.Select(x => x.Reason.Code))}");
        return (u, guest.Key.ToString(), its?.Key.ToString());
    }

    /// <summary>As first taken the door leaves the left way, which meets no box; in its other position it leaves the right way alone, and the box fills that. The door without the box takes nothing from the guest, whichever position
    /// comes first. The master's box without the door's other position takes nothing either; a mod's does, for another reason: the way round what a mod puts in the short way is not measured, for a solid as for a box. With the door and the
    /// box together the way is not proved, whoever placed the box and whichever position comes first.</summary>
    [Theory, InlineData("Dba", Right, Left, false), InlineData("Dbb", Left, Right, false), InlineData("Dbg", Right, Left, true), InlineData("Dbh", Left, Right, true)]
    public void A_box_on_the_way_a_door_leaves_in_its_other_position_keeps_the_use_open(string name, float first, float other, bool ofMod)
    {
        (AccessOutcomeKind, NotAssessedCode?) Said(AccessUseResult u) => (u.Outcome.Kind, u.Outcome.Reason?.Code);
        Assert.Equal((AccessOutcomeKind.Accessible, null), Said(Fork(name + "a", first, other, Filled.None, ofMod).Use));
        Assert.Equal(ofMod ? (AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcWayRoundUnmeasured) : (AccessOutcomeKind.Accessible, null), Said(Fork(name + "b", Right, Right, Filled.Solid, ofMod).Use));
        Assert.Equal(ofMod ? (AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcBoxUnsettled) : (AccessOutcomeKind.Accessible, null), Said(Fork(name + "c", Right, Right, Filled.Box, ofMod).Use));
        var u = Fork(name + "d", first, other, Filled.Box, ofMod).Use;
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        Assert.Equal((0, 0, 0), (u.ReachedFrom.Count, u.Repairs.Count, u.Comparisons.Count(x => x.Verdict != AccessComparisonVerdict.Open)));
        Assert.Contains(u.Outcome.Reason!.Code, new[] { NotAssessedCode.NpcDoorPositionOpen, NotAssessedCode.NpcBoxUnsettled });
    }

    /// <summary>A host beyond the wall comes to the chair by neither way: the use is clear from the host in every position with the box standing, and not from the guest. Without the box it is clear from both.</summary>
    [Theory, InlineData("Dbc", Right, Left, false), InlineData("Dbd", Left, Right, false), InlineData("Dbi", Right, Left, true), InlineData("Dbj", Left, Right, true)]
    public void A_start_that_needs_neither_way_stays(string name, float first, float other, bool ofMod)
    {
        var (u, guest, host) = Fork(name, first, other, Filled.Box, ofMod, host: true);
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind); Assert.DoesNotContain(guest, u.ReachedFrom.Select(x => x.Subject)); Assert.Equal([new AccessStart(AccessStartKind.PlacedActor, host!)], u.ReachedFrom);
        var (without, g, h) = Fork(name + "n", first, other, Filled.None, ofMod, host: true);
        Assert.Equal(new[] { g, h! }.Order(StringComparer.Ordinal), without.ReachedFrom.Select(x => x.Subject).Order(StringComparer.Ordinal));
    }

    /// <summary>A mod's wall right across, before both gaps. Taken away it leaves the gap the door does not shut: in both positions a way without the box, and in one of them the box's gap alone with it. Without a box, or
    /// with one where the door leaves the left gap in every position, the use is lost and the wall is its repair. With a box the mod put there too, the earlier room is open in both positions, so the loss stands, but taking the wall away is not proved to repair it. With the master's own box the earlier room is itself not proved open in one position, so there is no loss either.</summary>
    [Theory, InlineData("Dbk", Right, Left, true), InlineData("Dbl", Left, Right, true), InlineData("Dbm", Right, Left, false), InlineData("Dbo", Left, Right, false)]
    public void A_repair_is_offered_only_where_it_holds_in_every_position_with_the_box(string name, float first, float other, bool ofMod)
    {
        AccessUseResult Walled(string name, bool box, float first, float other)
        {
            using var s = new Scene(name); var hall = s.BuildHall(outsideDoor: false); var m = s.F.Master;
            m.Wall(hall, new(512, 0), new(512, Left - 64)); m.Wall(hall, new(512, Left + 64), new(512, Right - 64)); m.Wall(hall, new(512, Right + 64), new(512, 512));
            // the short way leads through the left gap, and never past the box
            var chair = s.Chairs(hall, 1, 960, 960, Left)[0]; s.Focus(chair); m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, Left, 0));
            m.DoorOf(hall, s.F.DoorWith("Leaf", Leaf(first - 256, other - 256)), new(512, 256, 0), 0, true);
            var mod = s.F.Plugin("Mod"); if (box) (ofMod ? mod : m).Marker(hall, s.F.BareStatic("Bare"), new(512, Right, 60), new(16, 144, 120));
            mod.Solid(hall, new Vector3(400, 256, 0), new Vector3(16, 512, 256));
            var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json")).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
            output.WriteLine($"{name} {u.Outcome.Kind} {u.Outcome.Reason?.Code} repairs {u.Repairs.Count} needed {u.Needed.Count} stopped {u.Search?.StoppedAt?.Code} | {s.Sub(u.Search?.StoppedAt?.Sentence ?? "")}"); return u;
        }
        var without = Walled(name + "a", false, first, other); Assert.Equal((AccessOutcomeKind.Lost, 1), (without.Outcome.Kind, without.Repairs.Count));
        var leftOpen = Walled(name + "c", true, Right, Right); Assert.Equal((AccessOutcomeKind.Lost, 1), (leftOpen.Outcome.Kind, leftOpen.Repairs.Count));
        var with = Walled(name + "b", true, first, other); Assert.Equal((ofMod ? AccessOutcomeKind.Lost : AccessOutcomeKind.NotAssessed, 0, 0), (with.Outcome.Kind, with.Repairs.Count, with.Needed.Count)); if (ofMod) Assert.False(with.Search!.Complete);
    }

    /// <summary>What a run with boxes standing reads of a setup with a change put back: the room of that setup, its doors put in the position asked for, and then its boxes. The position is asked for without a setup's name, so that such a
    /// room is never taken for that of the setup the change was put back in; a setup by itself is asked for by its name. The door has another number of triangles in each position. A setup that names no
    /// earlier one to go back to is refused, and stays so: no door is moved for it.</summary>
    [Fact]
    public void A_setup_with_a_change_put_back_has_its_doors_moved_before_the_boxes_stand()
    {
        using var s = new Scene("Dbr"); var hall = s.BuildHall(outsideDoor: false); var m = s.F.Master; string cell = hall.Cell.ToString();
        m.Wall(hall, new(512, 0), new(512, Left - 64)); m.Wall(hall, new(512, Left + 64), new(512, Right - 64)); m.Wall(hall, new(512, Right + 64), new(512, 512));
        s.Focus(s.Chairs(hall, 1, 960, 960, Left)[0]); m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, Left, 0)); m.DoorOf(hall, s.F.DoorWith("Leaf", Leaf(Right - 256, Left - 256)), new(512, 256, 0), 0, true);
        var mod = s.F.Plugin("Mod"); mod.Marker(hall, s.F.BareStatic("Bare"), new(512, Right, 60), new(16, 144, 120)); var wall = mod.Solid(hall, new Vector3(400, 256, 0), new Vector3(16, 512, 256));
        var input = s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json"); var of = input.Scenes!;
        var undo = NpcAccessCheck.Run(input).Measurements.First(x => x.Undone.Count == 1 && x.Undone[0].FormKey == wall.Key.ToString()).Undone; string before = AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key;
        var whole = of.Build(AccessArms.Combined, []).View!.Scene(cell)!; var back = of.Build(AccessArms.Combined, undo, before).View!.Scene(cell)!; Assert.True(back.Collision.Count < whole.Collision.Count, "the wall was not taken away");
        var w = new AccessDoorWorld(new Dictionary<FormKey, int> { [Assert.Single(back.DoorsInQuestion).Key] = 1 }); var posed = back.Standing!(w); Assert.NotEqual(back.Collision.Count, posed.Collision.Count);
        var asked = new List<(string? Arm, string Cell)>();
        var source = new BoxesStandingSource(of, arm => of.Build(arm, []), (arm, c, x) => { asked.Add((arm, c)); return x.Standing!(w); }, new HashSet<FormKey>());
        var read = source.Build(AccessArms.Combined, undo, before).View!.Scene(cell)!;
        Assert.Equal([((string?)null, cell)], asked);
        var should = posed.WithBoxesStanding(); Assert.Single(read.BoxesStanding); Assert.Equal(should.BoxesStanding, read.BoxesStanding); Assert.Equal(should.Collision.Triangles, read.Collision.Triangles);
        foreach (var b in new[] { source.Build(AccessArms.Combined, []), source.Build(AccessArms.Combined, [], before) }) { asked.Clear(); _ = b.View!.Scene(cell); Assert.Equal([((string?)AccessArms.Combined, cell)], asked); }
        asked.Clear(); var (refused, told) = (of.Build(AccessArms.Combined, undo), source.Build(AccessArms.Combined, undo)); Assert.Null(refused.View); Assert.NotNull(refused.Failure); Assert.Equal((null, refused.Failure), (told.View, told.Failure)); Assert.Empty(asked);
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
