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

    /// <summary>The joined file of this check alone, written and opened again. The player check was not run, so the view is of one check and is not verified, which is no refusal: it holds the check's own uses.</summary>
    static AccessJoinResult Opened(AccessCheckResult r)
    {
        var read = AccessJoinFile.Read(AccessJoinFile.Write(AccessOnlyCreaturesTests.Saved(r))); Assert.Null(read.Refusal); var j = read.Saved!.Join;
        Assert.Equal((false, 0), (j.Verified, j.Refusals.Count)); Assert.Equal([AccessCheckKind.NpcAccess], j.Checks); Assert.Contains(AccessJoin.OneCheckOnly, j.View, StringComparison.Ordinal);
        return j;
    }

    // ---- each start once, whatever the doors do ----

    /// <summary>Two rooms joined by a load door; the hall is cut by two walls with a gap each. NPCs come in between the walls, the chair stands beyond the second and the guest before the first, whose gap the door shuts in one of
    /// its two positions. One more NPC is walled in. The records send the guest and the walled-in NPC to the chair.</summary>
    static (AccessCheckResult Result, AccessUseResult Use, string Arrival, string Guest, string Inside) Starts(string name, bool openFirst, int doors = 1, bool unread = false)
    {
        using var s = new Scene(name); var m = s.F.Master; FixtureRoom hall = s.L(s.F.Room("Hall")), side = s.L(s.F.Room("Side"));
        foreach (var r in new[] { hall, side }) m.Floor(r, 0, 0, 1024, 512);
        foreach (float x in new[] { 384f, 640f }) { m.Wall(hall, new(x, 0), new(x, 192)); m.Wall(hall, new(x, 320), new(x, 512)); }
        m.Wall(hall, new(40, 360), new(180, 360)); m.Wall(hall, new(180, 360), new(180, 500)); m.Wall(hall, new(180, 500), new(40, 500)); m.Wall(hall, new(40, 500), new(40, 360));
        float up = Scene.FacingYaw(new(0, 1));
        var (here, there) = m.LoadDoors(hall, new(512, 8, 0), up, new(512, 64, 0), side, new(512, 8, 0), up, new(512, 64, 0));
        m.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), here.Key)); m.Navmesh(side, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), there.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var guest = s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest"); var inside = s.L(m.Actor(hall, s.F.Npc("Inside").Npc, new Vector3(110, 430, 0)), "inside");
        (Vector3, Vector3) across = (new(-6, -72, 0), new(6, 72, 160)), away = (new(-6, -72, 600), new(6, 72, 760));
        for (int i = 0; i < doors; i++) m.DoorOf(hall, s.F.DoorWith("Leaf" + i, AccessDoorPoseTests.Door(across, openFirst ? away : across, openFirst ? across : away)), new(384, 256, 0), 0, true);
        var mod = s.F.Plugin("Mod"); if (unread) AccessRealScenesTests.Hang(mod, mod.Solid(hall, new Vector3(800, 80, 0), new Vector3(32, 32, 120)), new FormKey(m.Key, 0xABCDE));
        var sent = new AccessObjectUsers(AccessUsersKind.People, []) { People = [.. new[] { guest, inside }.Select(a => new AccessPersonUser(a.Key.ToString(), s.Name(a), AccessUserTie.Package, AccessUserWay.Link, AccessAtLoad.On))] };
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = sent } : u;
        var result = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json"));
        return (result, result.Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)), here.Key.ToString(), guest.Key.ToString(), inside.Key.ToString());
    }

    /// <summary>The way in from the other room is proved in both positions of the door, the guest's in one alone, and the walled-in NPC has none in either. Each is said once: the first as a start of the clear way, the guest as one
    /// proved with the door in one position, never as one no way was found for, and the last as in both. The users who did not get there are worked out from that. The result opens again, and says the same in either order of the positions.</summary>
    [Fact]
    public void Every_start_is_said_once_whichever_position_of_the_door_comes_first()
    {
        var both = new[] { Starts("Dbs", true), Starts("Dbs", false) };
        foreach (var x in both)
        {
            output.WriteLine(AccessStanding.Headline(x.Use) ?? "no headline");
            Assert.Equal(AccessOutcomeKind.Accessible, x.Use.Outcome.Kind);
            Assert.Equal([new AccessStart(AccessStartKind.DoorArrival, x.Arrival)], x.Use.ReachedFrom);
            Assert.Equal(new[] { (x.Guest, AccessStartGap.InOneDoorPosition), (x.Inside, AccessStartGap.NoWayFound) }.Order(), (x.Use.NotReachedFrom ?? []).Select(n => (n.Subject, n.Gap)).Order());
            Assert.Equal(new[] { (x.Guest, AccessStartGap.InOneDoorPosition), (x.Inside, AccessStartGap.NoWayFound) }.Order(), (x.Use.UsersNotReaching ?? []).Select(n => (n.Actor, n.Gap)).Order());
            Assert.Null(AccessStanding.Contradiction(x.Result));
            var again = AccessJson.Read<AccessCheckResult>(AccessJson.Write(x.Result)); Assert.Null(AccessStanding.Contradiction(again));
            var j = Opened(x.Result); Assert.Equal([], j.NotSettled.Where(n => n.Use.Equals(x.Use.Use)));
            string line = AccessObjects.InRoomOnly(Assert.Single(j.ClearInRoom!, c => c.Use.Equals(x.Use.Use)), AccessNames.None); output.WriteLine("LINE " + line);
            Assert.EndsWith(": The approach is clear from a door of this room. It was not shown to be clear in every door position for any of the 2 NPCs who start in it. The records identify DbsGuest as a user of DbsChair. DbsGuest starts in this room, and the check found a way to DbsChair from there with the doors in one position, but could not confirm one for every position the doors might be in after loading. "
                            + "The records identify DbsInside as a user of DbsChair. DbsInside starts in this room, and no way to DbsChair was found from there.", line, StringComparison.Ordinal);
        }
        Assert.Equal(AccessJson.Write(both[0].Use), AccessJson.Write(both[1].Use));
    }

    /// <summary>Four such doors, with more ways to stand than are judged one by one: they are judged as first taken and all in every position at once. The walled-in NPC falls short in the same way both times, and that way is said of
    /// it, as without a door, and no word of a door, which nothing here ties to it. The guest got there once. That not every combination was judged is said once, of the use.</summary>
    [Fact]
    public void A_start_short_in_the_same_way_in_every_judging_keeps_its_own_reason()
    {
        var x = Starts("Dbt", true, doors: 4);
        Assert.Equal([new AccessStart(AccessStartKind.DoorArrival, x.Arrival)], x.Use.ReachedFrom);
        Assert.Equal(new[] { (x.Guest, AccessStartGap.InOneDoorPosition), (x.Inside, AccessStartGap.NoWayFound) }.Order(), (x.Use.NotReachedFrom ?? []).Select(n => (n.Subject, n.Gap)).Order()); Assert.Null(AccessStanding.Contradiction(x.Result));
        Assert.Equal("DbtChair in a room from DbtMaster.esm (reference 0000400C in DbtMaster.esm): The approach is clear from a door of this room. It was not shown to be clear in every door position for any of the 2 NPCs who start in it. "
                   + "The records identify DbtGuest as a user of DbtChair. DbtGuest starts in this room, and the check found a way to DbtChair from there with the doors in one position, but could not confirm one for every position the doors might be in after loading. "
                   + "The records identify DbtInside as a user of DbtChair. DbtInside starts in this room, and no way to DbtChair was found from there. The check read 4 doors whose position after loading is not settled. It tested them in one position each, and in a layout with every position occupied at once. Other combinations might allow a route to DbtChair from the starting points not shown to reach it.", AccessObjects.InRoomOnly(Assert.Single(Opened(x.Result).ClearInRoom!, c => c.Use.Equals(x.Use.Use)), AccessNames.None));
        // a field of the row, there after reopening too; with one door of two positions every combination was judged
        Assert.Equal((4, 4), (x.Use.DoorsNotInEveryCombination, AccessJson.Read<AccessCheckResult>(AccessJson.Write(x.Result)).Uses.Single(u => u.Use.Equals(x.Use.Use)).DoorsNotInEveryCombination)); Assert.Null(Starts("Dbs", true).Use.DoorsNotInEveryCombination);
        Assert.Single(x.Use.Covers, $"The check read 4 doors whose position after loading is not settled. It tested them in one position each, and in a layout with every position occupied at once. Other combinations might allow a route to DbtChair ({x.Use.Use.Target}) from the starting points not shown to reach it.");
        // it stands beside starts that fell short of a clear way alone
        AccessCheckResult With(AccessUseResult u) => x.Result with { Uses = [.. x.Result.Uses.Select(r => r.Use.Equals(x.Use.Use) ? u : r)] };
        Assert.NotNull(AccessStanding.Contradiction(With(x.Use with { NotReachedFrom = null, StartsNotOneNpc = null, UsersNotReaching = null }))); Assert.NotNull(AccessStanding.Contradiction(With(x.Use with { DoorsNotInEveryCombination = 0 })));
    }

    /// <summary>The same four doors, and an object the records do not place for sure: the use is not assessed. It names no start that fell short, so nothing is left of what was not tried for one, neither the number nor the sentence made of it.</summary>
    [Fact]
    public void What_an_unread_object_leaves_open_says_nothing_of_the_combinations_not_judged()
    {
        var x = Starts("Dbw", true, doors: 4, unread: true); Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.ObjectPresenceUnread), (x.Use.Outcome.Kind, x.Use.Outcome.Reason!.Code));
        var again = AccessJson.Read<AccessCheckResult>(AccessJson.Write(x.Result)); Assert.Null(AccessStanding.Contradiction(again));
        foreach (var u in new[] { x.Use, again.Uses.Single(u => u.Use.Equals(x.Use.Use)) })
        {
            Assert.Equal((null, null, null, null), (u.DoorsNotInEveryCombination, u.NotReachedFrom, u.StartsNotOneNpc, u.UsersNotReaching));
            Assert.DoesNotContain(u.Covers, c => c.StartsWith("The check read ", StringComparison.Ordinal));
        }
    }

    // ---- whom the records send survives the doors and the boxes ----

    /// <summary>A chair in a hall no NPC stands in, to which NPCs come by a load door alone: whom the records send there is said beside every answer the doors and the boxes give, and never becomes nobody.</summary>
    (AccessCheckResult Result, AccessUseResult Use) Nobody(string name, AccessObjectUsers sent, bool door, bool box, bool shut)
    {
        using var s = new Scene(name); var m = s.F.Master; FixtureRoom hall = s.L(s.F.Room("Hall")), side = s.L(s.F.Room("Side"));
        foreach (var r in new[] { hall, side }) m.Floor(r, 0, 0, 1024, 512);
        m.Wall(hall, new(512, 0), new(512, 192)); m.Wall(hall, new(512, 320), new(512, 512)); float up = Scene.FacingYaw(new(0, 1));
        var (here, there) = m.LoadDoors(hall, new(256, 8, 0), up, new(256, 64, 0), side, new(512, 8, 0), up, new(512, 64, 0));
        m.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(256, 32), here.Key)); m.Navmesh(side, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), there.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        (Vector3, Vector3) across = (new(-6, -72, 0), new(6, 72, 160)), away = (new(-6, 90, 0), new(6, 190, 160));   // along the wall beside the gap, over nobody's way
        if (door) m.DoorOf(hall, s.F.DoorWith("Leaf", AccessDoorPoseTests.Door(away, away, shut && !box ? across : away with { Item2 = new(8, 190, 160) })), new(512, 256, 0), 0, true);
        if (box) m.Marker(hall, s.F.BareStatic("Bare"), shut ? new(512, 256, 60) : new(900, 60, 60), new(16, shut ? 144 : 16, 120));
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = sent } : u;
        var result = NpcAccessCheck.Run(s.Input(Cal.Test, [m, s.F.Plugin("Mod")], testFile: "test-diagnostic-solids.json"));
        var u = result.Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)); var cost = result.SearchWork.Rooms;
        output.WriteLine($"{name} {sent.Kind} {u.Outcome.Kind} {u.Outcome.Reason?.Code} from {u.ReachedFrom.Count} doors {cost.Sum(x => x.DoorPositionJudgings)} boxes {cost.Sum(x => x.UsesJudgedWithBoxes)} | {s.Sub(u.Outcome.UsersNotJudged ?? u.Outcome.TiedToNobody ?? "NOTHING SAID")}");
        Assert.Equal((door, box), (cost.Sum(x => x.DoorPositionJudgings) > 0, cost.Sum(x => x.UsesJudgedWithBoxes) > 0));   // of all uses of the scan, those of the load doors too
        Assert.Equal(0, u.SpeaksFor);   // a known none, no value left out
        return (result, u);
    }

    public static TheoryData<AccessUsersKind, bool, bool, bool> WhomAndWhat()
    {
        var all = new TheoryData<AccessUsersKind, bool, bool, bool>();
        foreach (var kind in new[] { AccessUsersKind.NotRead, AccessUsersKind.NotNamed, AccessUsersKind.People }) foreach (var (door, box, shut) in new[] { (true, false, false), (false, true, false), (true, true, false), (true, false, true), (false, true, true), (true, true, true) }) all.Add(kind, door, box, shut);
        return all;
    }

    /// <summary>The use is clear, or it is withheld for the door or the box (<paramref name="shut"/>). Its users and what is said of them are those of the same use without a door or a box, in the result, in the result opened again and in the joined file.</summary>
    [Theory, MemberData(nameof(WhomAndWhat))]
    public void Whom_the_records_send_is_said_whatever_the_doors_and_boxes_leave(AccessUsersKind kind, bool door, bool box, bool shut)
    {
        var sent = new AccessObjectUsers(kind, [])
        {
            NotRead = kind == AccessUsersKind.NotRead ? [AccessUsersGap.NamedOtherwise] : [],
            People = kind == AccessUsersKind.People ? [new AccessPersonUser("000F02:Us.esm", "Lod", AccessUserTie.Package, AccessUserWay.Link, AccessAtLoad.On)] : [],
        };
        var (before, plain) = Nobody("Dbu", sent, false, false, false); var (r, u) = Nobody("Dbu", sent, door, box, shut);
        Assert.Equal((AccessOutcomeKind.Accessible, shut ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Accessible), (plain.Outcome.Kind, u.Outcome.Kind));
        Assert.NotNull(kind == AccessUsersKind.NotNamed ? plain.Outcome.TiedToNobody : plain.Outcome.UsersNotJudged);
        Assert.Null(AccessStanding.Contradiction(r)); var again = AccessJson.Read<AccessCheckResult>(AccessJson.Write(r)); Assert.Null(AccessStanding.Contradiction(again));
        foreach (var x in new[] { u, again.Uses.Single(x => x.Use.Equals(u.Use)) })
            Assert.Equal((sent, plain.Outcome.TiedToNobody, plain.Outcome.UsersNotJudged), (x.Users, x.Outcome.TiedToNobody, x.Outcome.UsersNotJudged));
        // the line beside the count, as the joined file opened again has it: word for word that of the room without a door or a box
        static List<(AccessUsersKind?, string)> Line(AccessJoinResult j, AccessUseResult u) => (j.ClearInRoom ?? []).Where(x => x.Use.Equals(u.Use)).Select(x => (x.Users, AccessObjects.InRoomOnly(x, AccessNames.None))).ToList();
        var j = Opened(r); Assert.Equal(shut ? 1 : 0, j.NotSettled.Count(x => x.Use.Equals(u.Use)));
        if (kind == AccessUsersKind.NotNamed || shut) Assert.Empty(Line(j, u)); else { Assert.Equal(kind, Assert.Single(Line(j, u)).Item1); Assert.Equal(Line(Opened(before), plain), Line(j, u)); }
    }

    /// <summary>A clear use with one start that gets there and one that does not, beside an object the records do not place for sure: the use is not assessed, and the row no longer lists who did not get there, which is said of a clear use
    /// alone. It is saved and opened again without a refusal.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_use_an_unread_object_leaves_open_lists_no_start_that_fell_short(bool unread)
    {
        using var s = new Scene("Dbv" + (unread ? "a" : "b")); var m = s.F.Master; var hall = s.BuildHall(outsideDoor: false);
        m.Wall(hall, new(40, 360), new(180, 360)); m.Wall(hall, new(180, 360), new(180, 500)); m.Wall(hall, new(180, 500), new(40, 500)); m.Wall(hall, new(40, 500), new(40, 360));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair); var guest = m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)); var inside = m.Actor(hall, s.F.Npc("Inside").Npc, new Vector3(110, 430, 0));
        var mod = s.F.Plugin("Mod"); var crate = mod.Solid(hall, new Vector3(700, 80, 0), new Vector3(32, 32, 120)); if (unread) AccessRealScenesTests.Hang(mod, crate, new FormKey(m.Key, 0xABCDE));
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Actors = u.Actors?.Select(a => a.Actor == inside.Key ? a with { KnownNpc = false } : a).ToList() } : u;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json")); var u = r.Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        output.WriteLine($"Dbv {u.Outcome.Kind} {u.Outcome.Reason?.Code} reached {u.ReachedFrom.Count} not {u.NotReachedFrom?.Count} fills {u.StartsNotOneNpc?.Count}");
        if (unread) { Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.ObjectPresenceUnread), (u.Outcome.Kind, u.Outcome.Reason!.Code)); Assert.Equal((null, null, null), (u.NotReachedFrom, u.StartsNotOneNpc, u.UsersNotReaching)); }
        else { Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind); Assert.Equal([new AccessStart(AccessStartKind.PlacedActor, guest.Key.ToString())], u.ReachedFrom); Assert.Equal([inside.Key.ToString()], u.NotReachedFrom!.Select(x => x.Subject)); Assert.Equal([new AccessStartNotOneNpc(inside.Key.ToString(), AccessStartFill.NotRead)], u.StartsNotOneNpc); }
        Assert.Null(AccessStanding.Contradiction(r)); Assert.Null(AccessStanding.Contradiction(AccessJson.Read<AccessCheckResult>(AccessJson.Write(r))));
        Assert.Equal(unread ? 1 : 0, Opened(r).NotSettled.Count(x => x.Use.Equals(u.Use)));
    }

    // ---- one use does not change another's answer ----

    /// <summary>The setups of a source with the uses of every room in another order, or some of them alone.</summary>
    sealed class Ordered(IAccessSceneSource of, Func<IReadOnlyList<AccessCandidateUse>, IReadOnlyList<AccessCandidateUse>> order) : IAccessSceneSource
    {
        AccessArmBuild In(AccessArmBuild b) => b.View is { } v ? b with { View = new View(v, order) } : b;
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => In(of.Build(arm, undo));
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline) => In(of.Build(arm, undo, baseline));

        sealed class View(IAccessArmView of, Func<IReadOnlyList<AccessCandidateUse>, IReadOnlyList<AccessCandidateUse>> order) : IAccessArmView
        {
            public IReadOnlyList<AccessCandidateUse> Uses(string cell) => order(of.Uses(cell));
            public IReadOnlyList<AccessCandidateUse> UsesOf(string cell) => order(of.UsesOf(cell));
            public AccessScene? Scene(string cell) => of.Scene(cell);
            public IReadOnlyList<string> Cells => of.Cells;
            public AccessPlayableHeights? PlayableHeights => of.PlayableHeights;
            public IReadOnlyList<AccessArrival> Arrivals(string cell) => of.Arrivals(cell);
            public bool? LeadsOutdoors(string cell) => of.LeadsOutdoors(cell);
            public string? CellOf(FormKey reference) => of.CellOf(reference);
            public IReadOnlyList<string>? RoomsBeyond(string cell) => of.RoomsBeyond(cell);
            public AccessAtLoad? AtLoad(FormKey reference) => of.AtLoad(reference);
            public AccessUnreadSwitch? SwitchUnread(FormKey reference) => of.SwitchUnread(reference);
            public IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead => of.SwitchesNotRead;
            public string Name(FormKey reference) => of.Name(reference);
            public string Place(string cell) => of.Place(cell);
            public string? WinnerPlugin(FormKey reference) => of.WinnerPlugin(reference);
            public IReadOnlyList<AccessUseActor>? ActorsOf(AccessCandidateUse use) => of.ActorsOf(use);
        }
    }

    /// <summary>Two markers beyond one and two walls a mod adds, an invisible box, and a door that stands in one of two gaps between them and the guest. The far marker's search registers changes the near one has no part in. Judged in the
    /// order of the records, in the other order, and each alone, with the door in either position first, each use has one row and rests on one list of setups and rooms.</summary>
    [Theory, InlineData("Dbo", true), InlineData("Dbp", false)]
    public void The_order_in_which_uses_are_judged_changes_no_answer(string name, bool openFirst)
    {
        (Dictionary<string, string> Rows, Dictionary<string, string> On, List<string> Order) Judge(Func<IReadOnlyList<AccessCandidateUse>, IReadOnlyList<AccessCandidateUse>> order)
        {
            using var s = new Scene(name); var m = s.F.Master; var room = s.F.Room("Room"); m.Solid(room, new(384, 384, -16), new(768, 768, 16)); m.Navmesh(room, NavShape.Grid(0, 0, 768, 768, 0, 64));
            FormKey idle = s.F.IdleMarker("Idle"), bare = s.F.BareStatic("Bare");
            var far = m.Place(room, idle, new(128, 392, 0)); var near = m.Place(room, idle, new(392, 392, 0)); m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(700, 200, 0));
            (Vector3, Vector3) across = (new(-6, -72, 0), new(6, 72, 160)), away = (new(-6, -72, 600), new(6, 72, 760));
            m.DoorOf(room, s.F.DoorWith("Leaf", AccessDoorPoseTests.Door(across, openFirst ? away : across, openFirst ? across : away)), new(600, 500, 0), 0, true);
            var mod = s.F.Plugin("Mod"); mod.Solid(room, new(480, 384, 0), new(16, 832, 256)); mod.Solid(room, new(256, 384, 0), new(16, 832, 256)); mod.Marker(room, bare, new(560, 384, 100), new(12, 832, 200));
            var input = s.Input(Cal.Test, [m, mod]); var on = new Dictionary<string, string>(); var judged = new List<string>();
            string Who(string target) => target == far.Key.ToString() ? "far" : target == near.Key.ToString() ? "near" : target;
            var r = NpcAccessCheck.Run(input with { Scenes = new Ordered(input.Scenes!, order) }, new NpcAccessOptions { RestsOn = (u, its) => { judged.Add(Who(u.Target)); on[Who(u.Target)] = string.Join("\n", its.Select(x => x.Arm + " @ " + x.Cell)); } });
            string Row(AccessUseResult u)
            {
                string key = AccessIdentity.Use(u.Use); var its = r.Measurements.Where(x => AccessIdentity.Same.Equals(x.UseKey, key)).ToList(); string text = AccessJson.Write(u) + AccessJson.Write(its);
                for (int i = 0; i < its.Count; i++) text = text.Replace($"\"{its[i].Id}\"", $"\"its {i}\"", StringComparison.Ordinal);
                return text;
            }
            foreach (var u in r.Uses) output.WriteLine($"{Who(u.Use.Target)} {u.Outcome.Kind} {u.Outcome.Reason?.Code} repairs {u.Repairs.Count} rests on {on.GetValueOrDefault(Who(u.Use.Target))?.Split('\n').Length}");
            return (r.Uses.ToDictionary(u => Who(u.Use.Target), Row), on, judged.Distinct().ToList());
        }
        var asRead = Judge(u => u); var back = Judge(u => [.. u.Reverse()]);
        Assert.Equal(2, asRead.Order.Count); Assert.Equal(asRead.Order.AsEnumerable().Reverse(), back.Order);
        foreach (string which in asRead.Order)
        {
            int at = asRead.Order.IndexOf(which); var alone = Judge(u => u.Count > at ? [u[at]] : u); Assert.Equal([which], alone.Order);
            foreach (var other in new[] { back, alone }) { Assert.Equal(asRead.Rows[which], other.Rows[which]); Assert.Equal(asRead.On[which], other.On[which]); }
        }
    }

    // ---- no walk for animals ----

    /// <summary>A chair only animals are sent to, in a hall with a guest, a door in two positions and an unsettled box: no reach is worked out for it and it is judged in no position of the door and with no box. With a person among its users it is.</summary>
    [Theory, InlineData(AccessUsersKind.CreaturesOnly, false), InlineData(AccessUsersKind.People, true)]
    public void No_way_is_searched_to_an_object_only_animals_are_sent_to(AccessUsersKind sent, bool walked)
    {
        using var s = new Scene("Dbw" + (walked ? "a" : "b")); var hall = s.BuildHall(outsideDoor: false); var m = s.F.Master;
        m.Wall(hall, new(512, 0), new(512, 64)); m.Wall(hall, new(512, 192), new(512, 320)); m.Wall(hall, new(512, 448), new(512, 512));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0));
        (Vector3, Vector3) At(float y) => (new(-6, y - 72, 0), new(6, y + 72, 160));
        m.DoorOf(hall, s.F.DoorWith("Leaf", AccessDoorPoseTests.Door(At(128), At(128), At(-128))), new(512, 256, 0), 0, true);
        var mod = s.F.Plugin("Mod"); mod.Marker(hall, s.F.BareStatic("Bare"), new(700, 60, 60), new(40, 40, 120));
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = AccessOnlyCreaturesTests.Skeevers with { Kind = sent } } : u;
        var grounds = new List<AccessNpcGround>();
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json"), new NpcAccessOptions { GroundBuilt = grounds.Add });
        var u = Assert.Single(r.Uses); int reaches = grounds.Sum(g => g.Work.Values.Sum(w => w.Reaches)); var rooms = r.SearchWork.Rooms;
        output.WriteLine($"{u.Outcome.Kind} grounds {grounds.Count} reaches {reaches} doors {rooms.Sum(x => x.DoorPositionJudgings)} boxes {rooms.Sum(x => x.UsesJudgedWithBoxes)}");
        Assert.Equal(walked, u.Outcome.Kind != AccessOutcomeKind.OnlyCreatures); Assert.NotEmpty(grounds);
        Assert.Equal((walked, walked, walked), (reaches > 0, rooms.Sum(x => x.DoorPositionJudgings) > 0, rooms.Sum(x => x.UsesJudgedWithBoxes) > 0));
    }
}
