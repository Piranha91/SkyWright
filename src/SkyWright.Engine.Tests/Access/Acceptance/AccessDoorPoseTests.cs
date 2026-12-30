using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A door that starts open is judged where its record says it stands after a load; where that is not settled, in every position it may have, and an answer that hangs on the position is no answer.</summary>
public class AccessDoorPoseTests(Xunit.Abstractions.ITestOutputHelper output)
{
    // a leaf across a gap 128 units wide in a wall at x 512 (box space: x along the way, y along the wall), and the same leaf lifted far over every head
    static readonly (Vector3 Min, Vector3 Max) Across = (new(-6, -72, 0), new(6, 72, 160)), Away = (new(-6, -72, 600), new(6, 72, 760)), Deep = (new(-50, -72, 0), new(50, 72, 160));

    internal static List<AccessTriangle> Box((Vector3 Min, Vector3 Max) b)
    {
        Vector3 V(int i) => new((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
        int[] q = [0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5];
        return Enumerable.Range(0, 12).Select(i => new AccessTriangle(V(q[3 * i]), V(q[3 * i + 1]), V(q[3 * i + 2]), AccessFixture.Static)).ToList();
    }

    static (Vector3 Min, Vector3 Max) Turned((Vector3 Min, Vector3 Max) b) => (new(b.Min.Y, b.Min.X, b.Min.Z), new(b.Max.Y, b.Max.X, b.Max.Z));

    /// <summary>A door mesh stored in one place, with where Close begins and Open ends (and, for a door something else moves, the closed ends: where it is stored).</summary>
    internal static FixtureMesh Door((Vector3 Min, Vector3 Max) stored, (Vector3 Min, Vector3 Max) closeStart, (Vector3 Min, Vector3 Max)? openEnd = null) =>
        new([], []) { Triangles = Box(stored).Select(t => new FixtureTriangle(t.A, t.B, t.C, t.Layer)).ToList(), DoorPoses = () => new(null, Box(closeStart), Box(openEnd ?? closeStart), Box(stored), Box(stored)) };

    /// <summary>A hall cut by a wall with gaps centred at the given places, a chair beyond it and a guest before it.</summary>
    static (Scene S, FixtureRoom Hall) Hall(string name, params float[] gaps)
    {
        var s = new Scene(name); var hall = s.BuildHall(outsideDoor: false);
        float from = 0;
        foreach (float g in gaps) { s.F.Master.Wall(hall, new(512, from), new(512, g - 64)); from = g + 64; }
        s.F.Master.Wall(hall, new(512, from), new(512, 512));
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        return (s, hall);
    }

    static AccessUseResult Judge(Scene s, Cal cal = Cal.Test, FixturePlugin? mod = null) =>
        NpcAccessCheck.Run(s.Input(cal, [s.F.Master, mod ?? s.F.Plugin("Mod")], testFile: "test-diagnostic-solids.json")).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));

    static string Said(AccessUseResult u) => u.Outcome.Kind + (u.Outcome.Reason is { } r ? $" {r.Code}" + (r.Parts.GetValueOrDefault("stands") is { } w ? $" {w}" + (r.Parts.GetValueOrDefault("detail") is { } d ? $" {d}" : "") : "") : "");
    const string Clear = "Accessible", Open = "NotAssessed NpcDoorPositionOpen ";

    static AccessUseResult One(string name, FixtureMesh mesh, bool startsOpen = true, float scale = 1, string? script = null, Mutagen.Bethesda.Skyrim.LockLevel? level = null, Action<Scene, FixtureRoom>? more = null, Cal cal = Cal.Test, bool added = false)
    {
        var (s, hall) = Hall(name, 256); using var _ = s;
        var leaf = s.F.DoorWith("Leaf", mesh, script); var mod = added ? s.F.Plugin("Mod") : null;
        (mod ?? s.F.Master).DoorOf(hall, leaf, new(512, 256, 0), 0, startsOpen, level, scale: scale);
        more?.Invoke(s, hall);
        return Judge(s, cal, mod);
    }

    [Fact]
    public void A_door_that_starts_open_is_judged_open_and_its_twin_without_the_flag_as_the_model_stores_it()
    {
        Assert.Equal(Clear, Said(One("Dpa", Door(Across, Away))));
        // with the shipped calibration a door across the one strip of navmesh is named
        static AccessUseResult Strip(string name, FixtureMesh mesh, bool startsOpen)
        {
            using var s = new Scene(name);
            var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
            s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
            s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
            s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf", mesh), new(512, 256, 0), 0, startsOpen);
            return Judge(s, Cal.Shipped);
        }
        (Vector3, Vector3) across = (new(-4, -96, 0), new(4, 96, 160));
        var twin = Strip("Dpb", Door(across, Away), false);
        Assert.Equal(("NotAssessed NpcWayClosedUnmeasured", "closed"), (Said(twin), twin.Outcome.Reason!.Parts.GetValueOrDefault("starts")));
        // stored out of the way and open across it: the record's flag decides the other way too, and the words say where it was judged
        var shut = Strip("Dpc", Door(Away, across), true);
        Assert.Equal(("NotAssessed NpcWayClosedUnmeasured", AccessDoorWords.Opened), (Said(shut), shut.Outcome.Reason!.Parts.GetValueOrDefault("starts")));
        Assert.Contains("judged where its record says it stands open after a load", shut.Outcome.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_door_turned_and_in_another_room_gives_the_same_answer()
    {
        string Turn(string name, FixtureMesh mesh)
        {
            using var s = new Scene(name); var hall = s.BuildHall("Long", outsideDoor: false, width: 512, depth: 1024);
            s.F.Master.Wall(hall, new(0, 512), new(192, 512)); s.F.Master.Wall(hall, new(320, 512), new(512, 512));
            s.Focus(s.Chairs(hall, 1, 256, 256, 900)[0]);
            s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(256, 200, 0)), "guest");
            s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf", mesh), new(256, 512, 0), MathF.PI / 2, true);
            return Said(Judge(s));
        }
        Assert.Equal((Clear, "AlreadyOutOfReachBefore", Open + "ends"), (Turn("Dpd", Door(Across, Away)), Turn("Dpe", Door(Away, Across)), Turn("Dpf", Door(Across, Away, Across))));
    }

    [Fact]
    public void An_object_put_in_the_open_doorway_is_still_found()
    {
        var put = One("Dpg", Door(Across, Away), more: (s, hall) => s.F.Master.Solid(hall, new(512, 256, 0), new(100, 140, 160)));
        Assert.NotEqual(AccessOutcomeKind.Accessible, put.Outcome.Kind);
        Assert.NotEqual(NotAssessedCode.NpcDoorPositionOpen, put.Outcome.Reason?.Code);
    }

    [Fact]
    public void Two_open_ends_that_differ_are_both_judged_and_neither_is_picked()
    {
        Assert.Equal(Open + "ends", Said(One("Dph", Door(Across, Away, Across))));
        Assert.Equal(Open + "ends", Said(One("Dpi", Door(Across, Across, Away))));
        Assert.Equal(Clear, Said(One("Dpj", Door(Across, Away, (new(-6, -72, 500), new(6, 72, 660))))));
    }

    /// <summary>A door a mod adds shuts the way in both positions: a loss, with the repair that puts it right. In one alone the loss is not told, and the repair was tried in that position and in no other.</summary>
    [Fact]
    public void A_loss_found_in_one_position_alone_is_no_loss()
    {
        var both = One("Dpk", Door(Away, Deep, (Deep.Min, Deep.Max with { Z = 200 })), added: true);
        Assert.Equal((AccessOutcomeKind.Lost, 1), (both.Outcome.Kind, both.Repairs.Count));
        foreach (var one in new[] { One("Dpl", Door(Away, Deep, Away), added: true), One("Dpw", Door(Away, Away, Deep), added: true) })
            Assert.Equal((Open + "ends", 0, 0), (Said(one), one.Repairs.Count, one.Comparisons.Count));
    }

    /// <summary>A mod that changes whether a door starts open shuts the way in either direction; putting the door back is the repair, named by the reference as every other change of it is. The change is worded as what it is: a door
    /// that was not moved is not said to be, and one that was moved too has both told. Another placed door of the same model keeps its own position.</summary>
    [Theory]
    [InlineData("Dra", false, false, AccessDoorChange.StartsClosed, "Mod.esp's change that makes Leaf start closed")]
    [InlineData("Drb", true, false, AccessDoorChange.StartsOpen, "Mod.esp's change that makes Leaf start open")]
    [InlineData("Drc", false, true, AccessDoorChange.MovedAndStartsClosed, "Mod.esp's move of Leaf and its change that makes the door start closed")]
    [InlineData("Drd", true, true, AccessDoorChange.MovedAndStartsOpen, "Mod.esp's move of Leaf and its change that makes the door start open")]
    public void A_mod_that_flips_the_flag_is_found_worded_as_that_and_putting_the_door_back_repairs_it(string name, bool opens, bool moves, AccessDoorChange change, string words)
    {
        var mesh = opens ? Door(Away, Deep) : Door(Deep, Away);     // it shuts the way in the position the mod gives it
        AccessUseResult Flip(string name, bool twinOpen, bool back, out string door)
        {
            var (s, hall) = Hall(name, 256); using var _ = s;
            var leaf = s.F.DoorWith("Leaf", mesh);
            var it = s.F.Master.DoorOf(hall, leaf, new(512, 256, 0), 0, back ? opens : !opens); door = it.Key.ToString();
            s.F.Master.DoorOf(hall, leaf, new(100, 100, 0), 0, twinOpen);        // beside the way
            var mod = s.F.Plugin("Mod"); mod.StartsOpen(it, back ? !opens : opens, moves ? new(516, 256, 0) : null);
            return Judge(s, mod: mod);
        }
        foreach (bool twin in new[] { false, true })
        {
            var lost = Flip(name + (twin ? "a" : "b"), twin, false, out var door);
            Assert.Equal(AccessOutcomeKind.Lost, lost.Outcome.Kind);
            var unit = Assert.Single(Assert.Single(lost.Repairs).Units);
            Assert.Equal((change, new RepairUnit(RepairUnitKind.PlacedReference, door, unit.Plugin, UndoKind.ReferencePutBack).Identity, door), (unit.Door, unit.Identity, unit.Cause));
            Assert.Null(unit.Problem());
            string said = AccessWords.Of(new AccessNames(new Dictionary<string, AccessNamed> { [door] = new("Leaf", null) }), []).Change(unit);
            Assert.Equal(words, said.Replace(unit.Plugin, "Mod.esp"));
            Assert.Equal(unit, AccessJson.Read<RepairUnit>(AccessJson.Write(unit)));
            Assert.Equal(Clear, Said(Flip(name + (twin ? "c" : "d"), twin, true, out _)));
        }
    }

    [Fact]
    public void A_saved_change_of_a_door_that_no_scan_writes_is_a_fault()
    {
        var unit = new RepairUnit(RepairUnitKind.PlacedReference, "000D01:Dw.esp", "Mod.esp", UndoKind.ReferenceRemoved);
        Assert.Null(unit.Problem());
        Assert.NotNull((unit with { Door = AccessDoorChange.StartsOpen }).Problem());
        Assert.NotNull((unit with { Undo = UndoKind.ReferencePutBack, Door = (AccessDoorChange)9 }).Problem());
    }

    /// <summary>Two ways round, a door in each: with both in their first position the one is clear, with both in their second the other; with one of each both are shut.</summary>
    [Fact]
    public void Two_doors_are_not_cleared_by_moving_them_together()
    {
        AccessUseResult Two(string name, FixtureMesh a, FixtureMesh b)
        {
            var (s, hall) = Hall(name, 128, 384); using var _ = s;
            s.F.Master.DoorOf(hall, s.F.DoorWith("LeafA", a), new(512, 128, 0), 0, true);
            s.F.Master.DoorOf(hall, s.F.DoorWith("LeafB", b), new(512, 384, 0), 0, true);
            return Judge(s);
        }
        Assert.Equal(AccessOutcomeKind.NotAssessed, Two("Dpm", Door(Across, Across, Away), Door(Across, Away, Across)).Outcome.Kind);
        Assert.Equal(NotAssessedCode.NpcDoorPositionOpen, Two("Dpn", Door(Across, Across, Away), Door(Across, Away, Across)).Outcome.Reason!.Code);
        // a way clear of both doors in every position stays clear
        Assert.Equal(Clear, Said(Two("Dpo", Door(Across, Away), Door(Across, Away, Across))));
        // shut with both in their first position and with both in their second alike: still the one combination that is clear is found, and the reason is not kept
        Assert.Equal(NotAssessedCode.NpcDoorPositionOpen, Two("Dpp", Door(Across, Across, Away), Door(Across, Across)).Outcome.Reason!.Code);
    }

    [Fact]
    public void A_use_that_is_not_assessed_with_all_doors_moved_together_is_asked_of_the_mixed_positions_too()
    {
        // one way, two doors behind each other: A across at first, B across when moved; with A moved and B not, the way is clear
        var (s, hall) = Hall("Dpq", 256); using var _ = s;
        s.F.Master.DoorOf(hall, s.F.DoorWith("LeafA", Door(Across, Across, Away)), new(504, 256, 0), 0, true);
        s.F.Master.DoorOf(hall, s.F.DoorWith("LeafB", Door(Across, Away, Across)), new(520, 256, 0), 0, true);
        Assert.Equal(NotAssessedCode.NpcDoorPositionOpen, Judge(s).Outcome.Reason!.Code);
    }

    /// <summary>What the judging with every door in all its positions at once rests on is that a solid more never clears a way. A bar that hangs stops an NPC; over a block that touches it, it is a step. With both doors in all
    /// positions the block is there under the bar; with the bar down and the block away it hangs, and the way is shut.</summary>
    [Fact]
    public void A_door_that_would_ground_another_in_one_position_clears_nothing()
    {
        (Vector3, Vector3) bar = (new(-8, -72, 30), new(8, 72, 40)), block = (new(-8, -72, 1), new(8, 72, 32));
        AccessUseResult Two(string name, FixtureMesh a, FixtureMesh b)
        {
            var (s, hall) = Hall(name, 256); using var _ = s;
            s.F.Master.DoorOf(hall, s.F.DoorWith("Bar", a), new(512, 256, 0), 0, true);
            s.F.Master.DoorOf(hall, s.F.DoorWith("Block", b), new(512, 256, 0), 0, true);
            return Judge(s);
        }
        Assert.Equal(Clear, Said(Two("Dpr", Door(Across, bar), Door(Across, block))));                     // grounded for good: a step
        Assert.NotEqual(Clear, Said(Two("Dps", Door(Across, bar), Door(Across, Away))));                   // hanging for good: shut
        Assert.Equal(NotAssessedCode.NpcDoorPositionOpen, Two("Dpt", Door(Across, Away, bar), Door(Across, Away, block)).Outcome.Reason?.Code);
    }

    /// <summary>A hall in three parts, a gap 128 wide between each two; NPCs come in by a load door in the middle part.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRef Door) Three(string name)
    {
        var s = new Scene(name); var m = s.F.Master; FixtureRoom hall = s.L(s.F.Room("Hall")), side = s.L(s.F.Room("Side"));
        foreach (var r in new[] { hall, side }) m.Floor(r, 0, 0, 1024, 512);
        foreach (float x in new[] { 384f, 640f }) { m.Wall(hall, new(x, 0), new(x, 192)); m.Wall(hall, new(x, 320), new(x, 512)); }
        float up = Scene.FacingYaw(new(0, 1));
        var (here, there) = m.LoadDoors(hall, new(512, 8, 0), up, new(512, 64, 0), side, new(512, 8, 0), up, new(512, 64, 0));
        m.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), here.Key)); m.Navmesh(side, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), there.Key));
        return (s, hall, here);
    }

    /// <summary>What two positions say of one answer does not hang on which comes first: what one alone says is left out, never taken from the first. A field added to a result fails here until it is decided what several positions say of it;
    /// until then it is left empty.</summary>
    [Fact]
    public void What_two_positions_share_does_not_hang_on_their_order()
    {
        static AccessUseResult One(int i) => new(new AccessUse(AccessCheckKind.NpcAccess, AccessActions.Sit, "004000:M.esm", AccessActors.NpcsInRoom), "002000:M.esm", new(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that is tested")), null, "note " + i)
            { TiedToNobody = i == 1 ? "nobody" : null }, [], [], [], null, "", ["shared", "only " + i])
        {
            HeadRoom = new("body", 1, 100, true, null), ObstacleDepth = i, WalkedPastHeadRoom = i == 1, PreviousState = i == 1 ? AccessPreviousState.BaseGameAlone : null, Covers = ["covers", "covers " + i], WayNotProved = null,
            ReachedFrom = [new(AccessStartKind.PlacedActor, "0000A" + i + ":M.esm"), new(AccessStartKind.DoorArrival, "0000B0:M.esm")],
        };
        var (there, back) = (NpcAccessRun.Shared([One(1), One(2)]), NpcAccessRun.Shared([One(2), One(1)]));
        Assert.Equal(AccessJson.Write(there), AccessJson.Write(back));
        Assert.Equal(new AccessHeadRoomBasis("body", 1, 100, true, null), there.HeadRoom);
        Assert.Equal((null, null, null, null, null), (there.ObstacleDepth, there.WalkedPastHeadRoom, there.PreviousState, there.Outcome.Note, there.Outcome.TiedToNobody));
        Assert.Equal(["shared"], there.Notes); Assert.Equal(["covers"], there.Covers); Assert.Equal([new AccessStart(AccessStartKind.DoorArrival, "0000B0:M.esm")], there.ReachedFrom);
        // of a clear use: got there from in both, short of it alike in both, got there from in one alone, short of it otherwise in each, and said by one alone: a start one of them says nothing of is no agreement
        static AccessStart At(string id) => new(AccessStartKind.PlacedActor, id + ":M.esm"); static AccessStartNotReaching Not(string id, AccessStartGap gap) => new(AccessStartKind.PlacedActor, id + ":M.esm", gap);
        static AccessUseResult Starts(int i) => One(i) with
        {
            Outcome = new(AccessOutcomeKind.Accessible, AccessStep.OnTheWay) { UsersNotJudged = "whom" }, Users = new(AccessUsersKind.NotRead, []), ReachedFrom = i == 1 ? [At("0000C1"), At("0000C3")] : [At("0000C1")],
            NotReachedFrom = i == 1 ? [Not("0000C2", AccessStartGap.NoPlace), Not("0000C4", AccessStartGap.NoPlace), Not("0000C5", AccessStartGap.NoWayFound)] : [Not("0000C4", AccessStartGap.NoWayFound), Not("0000C3", AccessStartGap.NoWayFound), Not("0000C2", AccessStartGap.NoPlace)],
            StartsNotOneNpc = i == 1 ? [new("0000C5:M.esm", AccessStartFill.NotRead)] : [new("0000C2:M.esm", AccessStartFill.LevelledList)],
        };
        foreach (var each in new[] { new[] { Starts(1), Starts(2) }, [Starts(2), Starts(1)] })
        {
            var x = NpcAccessRun.Shared(each); Assert.Equal([At("0000C1")], x.ReachedFrom); Assert.Equal((new AccessObjectUsers(AccessUsersKind.NotRead, []), "whom"), (x.Users, x.Outcome.UsersNotJudged));
            Assert.Equal([Not("0000C2", AccessStartGap.NoPlace), Not("0000C3", AccessStartGap.InOneDoorPosition), Not("0000C4", AccessStartGap.HangsOnDoor), Not("0000C5", AccessStartGap.HangsOnDoor)], x.NotReachedFrom);
            Assert.Equal([new AccessStartNotOneNpc("0000C2:M.esm", AccessStartFill.LevelledList), new("0000C5:M.esm", AccessStartFill.NotRead)], x.StartsNotOneNpc);
        }
        // a use that is not clear says of no start that it fell short, and keeps those that got there in both
        Assert.Equal((null, null), (there.NotReachedFrom, there.StartsNotOneNpc));
        Assert.Equal(typeof(AccessUseResult).GetProperties().Where(p => p.SetMethod is not null).Select(p => p.Name).Order(StringComparer.Ordinal),
                     NpcAccessRun.OfTheRecords.Concat(NpcAccessRun.Decided).Concat(NpcAccessRun.NotYetSet).Order(StringComparer.Ordinal));
    }

    /// <summary>A use clear in both positions stays clear, from the starts both prove: the door NPCs come in by is kept and nothing else, whichever position is judged first. The NPC whose way one position alone proves is neither
    /// counted nor denied; the sentence beside says on which door that hangs, also when the saved result is opened again.</summary>
    [Fact]
    public void A_use_clear_in_every_position_stays_clear_from_the_starts_they_share()
    {
        AccessUseResult Use(FixtureMesh mesh, out FixtureRef arrival)
        {
            var (s, hall, here) = Three("Dpv"); using var _ = s; arrival = here;
            s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
            s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
            s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf", mesh), new(384, 256, 0), 0, true);
            return Judge(s);
        }
        var open = Use(Door(Across, Away), out _);
        Assert.Equal((Clear, 2, 0), (Said(open), open.ReachedFrom.Count, open.Covers.Count));
        var both = new[] { Use(Door(Across, Away, Across), out var by), Use(Door(Across, Across, Away), out _) };
        foreach (var u in both.Concat(both.Select(u => AccessJson.Read<AccessUseResult>(AccessJson.Write(u)))))
        {
            Assert.Equal((Clear, AccessAssessment.Unchanged), (Said(u), u.Assessment));
            Assert.True(u.Furniture?.Holds(AccessActions.Sit));
            Assert.Equal(AccessJson.Write(open.Furniture!), AccessJson.Write(u.Furniture!));
            Assert.Equal([new AccessStart(AccessStartKind.DoorArrival, by.Key.ToString())], u.ReachedFrom);
            Assert.Equal(2, u.Covers.Count);
            Assert.StartsWith("This covers the walk to ", u.Covers[0], StringComparison.Ordinal);
            Assert.Matches("^The check proved a way to .* from where .* stands with .* from Dpv.* in one position, but not in every position\\. Where the door stands after a load is not settled, so that way is not counted\\.$", u.Covers[1]);
            Assert.Equal(both[0].Covers, u.Covers);
        }
    }

    /// <summary>More doors than are judged position by position, all of them in the one NPC's way: clear from the door NPCs come in by, which is proved with every door in all its positions at once. The first position proves that
    /// NPC's way too; it is not taken from there.</summary>
    [Fact]
    public void Of_too_many_doors_only_the_starts_proved_with_all_of_them_at_once_are_kept()
    {
        var (s, hall, here) = Three("Dqi"); using var _ = s;
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        for (int i = 0; i < 4; i++) s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf" + i, Door(Across, Away, Across)), new(384, 256, 0), 0, true);
        var u = Judge(s);
        Assert.Equal(Clear, Said(u));
        Assert.Equal([new AccessStart(AccessStartKind.DoorArrival, here.Key.ToString())], u.ReachedFrom);
        Assert.Contains(" and 3 other doors in one position, but not in every position. Where these doors stand after a load is not settled, so that way is not counted.", u.Covers[^2], StringComparison.Ordinal);
        // and, of the use, that not every combination was judged: once, with the four doors counted
        Assert.Equal(4, u.DoorsNotInEveryCombination); Assert.Single(u.Covers, c => c.StartsWith("The check read ", StringComparison.Ordinal)); Assert.StartsWith("The check read 4 doors whose position after loading is not settled. ", u.Covers[^1], StringComparison.Ordinal);
    }

    /// <summary>Clear in each position, but from another start in each: nothing is shared, so nothing is said, and nothing of the first position is kept. The same where the door has a third position with both starts, so that each two share one and all three none.</summary>
    [Theory]
    [InlineData("Dpy", 1f, "ends")] [InlineData("Dqj", 1.003f, "scale 1.003")]
    public void A_use_clear_from_another_start_in_each_position_is_not_assessed_and_keeps_nothing_of_the_first(string name, float scale, string why)
    {
        var (s, hall) = Hall(name, 256); using var _ = s; var m = s.F.Master;      // the guest is before the wall at 512
        m.Wall(hall, new(768, 0), new(768, 192)); m.Wall(hall, new(768, 320), new(768, 512));
        s.L(m.Actor(hall, s.F.Npc("Host").Npc, new Vector3(900, 256, 0)), "host");
        var chair = s.Chairs(hall, 1, 640, 640, 100)[0];
        // one door with one leaf: across the one gap or across the other
        List<AccessTriangle> At(float x) => Box((new(x - 6, -72, 0), new(x + 6, 72, 160)));
        var mesh = new FixtureMesh([], []) { Triangles = At(scale == 1 ? -128 : 0).Select(t => new FixtureTriangle(t.A, t.B, t.C, t.Layer)).ToList(), DoorPoses = () => new(null, At(-128), At(128), At(-128), At(128)) };
        m.DoorOf(hall, s.F.DoorWith("Leaf", mesh), new(640, 256, 0), 0, true, scale: scale);
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, s.F.Plugin("Mod")], testFile: "test-diagnostic-solids.json")).Uses.Single(x => x.Use.Target == chair.Key.ToString() && AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal(Open + why, Said(u));
        foreach (var x in new[] { u, AccessJson.Read<AccessUseResult>(AccessJson.Write(u)) })
            Assert.Equal((0, 0, 0, 0, 0), (x.ReachedFrom.Count, x.Covers.Count, x.BySetup.Count, x.Comparisons.Count, x.Repairs.Count));
    }

    /// <summary>A box a mod adds shuts the way for everybody, for one NPC named for the chair too: one warning. The fix makes a door on that NPC's own way start open, in a position that is not settled, and the room's row works
    /// again: by the box taken away, or, the box still there, by another door NPCs come in by. That NPC's row is never answered from the room's. With the box gone its use is not measured, and the cause is gone for both, so the
    /// warning is cleared with that use counted apart. With the box still there that NPC is shut off in either position of the door, so it is still lost, and the warning is not cleared for the room having found another way.</summary>
    [Theory]
    [InlineData("Dpz", true)] [InlineData("Dqh", false)]
    public void A_repair_of_the_rooms_row_answers_nothing_for_an_NPC_whose_own_way_hangs_on_a_door(string name, bool boxGone)
    {
        var (s, hall, here) = Three(name); using var _s = s; var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var door = m.DoorOf(hall, s.F.DoorWith("Leaf", Door(Away, Away, Across)), new(384, 256, 0), 0);
        var mod = s.F.Plugin("Mod"); var box = s.L(mod.Solid(hall, new(640, 256, 0), new(100, 140, 160)), "box");
        var fix = s.F.Plugin("Fix", mod); fix.StartsOpen(door, true);
        if (boxGone) fix.Disable(box);
        else
        {
            var yard = s.L(s.F.Room("Yard")); fix.Floor(yard, 0, 0, 1024, 512); float up = Scene.FacingYaw(new(0, 1));
            var (a, b) = fix.LoadDoors(hall, new(850, 8, 0), up, new(850, 64, 0), yard, new(512, 8, 0), up, new(512, 64, 0));
            fix.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), here.Key).DoorAt(new(850, 32), a.Key)); fix.Navmesh(yard, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), b.Key));
        }
        var before = s.Run(Cal.Test, [m, mod], testFile: "test-diagnostic-solids.json");
        var lost = before.Npc!.Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
        Assert.Equal((2, 2), (lost.Count, lost.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost)));
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod, fix], baseResult: before.Npc, testFile: "test-diagnostic-solids.json") with { FixPlugins = [fix.FileName] });
        string Now(bool token) => Said(after.Uses.Single(u => s.InFocus(u.Use.Target) && AccessActors.IsToken(u.Use.ActorOrClass) == token));
        Assert.Equal((Clear, boxGone ? Open + "ends" : "Lost"), (Now(true), Now(false)));
        var rec = AccessRecheck.Of(before.Join, after, null, fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        RowStatus Row(bool token) => rec.Rows.Single(r => r.Key.Contains(AccessActors.NpcsInRoom, StringComparison.OrdinalIgnoreCase) == token).Value;
        Assert.Equal((UseStatus.WorksAgain, boxGone ? UseStatus.NotMeasured : UseStatus.StillOutOfReach), (Row(true).Use, Row(false).Use));
        var warning = Assert.Single(rec.Warnings);
        Assert.Equal((boxGone, 1, boxGone ? 0 : 1, boxGone ? 1 : 0), (warning.Cleared, warning.UsesWorkAgain, warning.UsesStillOut, warning.UsesNotMeasured));
        if (!boxGone) return;
        // that NPC's way not settled for what was found in the one position the door was judged in: neither gone nor still so, and the position is said with the reason
        var own = after.Uses.Single(u => s.InFocus(u.Use.Target) && !AccessActors.IsToken(u.Use.ActorOrClass));
        NotAssessedReason Leaf(string stands, string detail) => NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen, ("object", "Leaf"), ("mod", "Fix.esp"), ("place", "Hall"), ("target", "Chair"), ("stands", stands), ("detail", detail));
        var closed = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, Leaf("script", "Closer")) { AlsoWithheldBy = [new(AccessStep.OnTheWay, Leaf("judged open", "open 000D01:Fix.esp"))] };
        var limited = AccessRecheck.Of(before.Join, after with { BaseAnswers = [], Uses = [.. after.Uses.Select(u => u == own ? u with { Outcome = closed, Repairs = [], Comparisons = [] } : u)] }, null, fixPlugins: [fix.FileName]);
        var said = limited.Rows.Single(r => !r.Key.Contains(AccessActors.NpcsInRoom, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(UseStatus.NotMeasured, said.Value.Use);
        Assert.Contains("The check used the open position at the start of the closing animation for Leaf.", said.Value.UseWhy, StringComparison.Ordinal);
        Assert.Equal(AccessMemberState.NotMeasured, limited.Members.Single(m => m.Identity == said.Key).State);
        Assert.Contains("The check used the open position at the start of the closing animation for Leaf.", limited.Members.Single(m => m.Identity == said.Key).Words, StringComparison.Ordinal);
    }

    /// <summary>A chair entered from a side the calibration cannot place, or whose record names none.</summary>
    static FixtureRef Sideless(Scene s, FixtureRoom hall, string sides = "") => s.Chairs(hall, 1, 850, 850, 100, s.F.Chair("Sideless", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", sides)]))[0];

    /// <summary>A seat whose side is not known: nothing any door does settles that, wherever a door moves, so no other position is judged, and the result says that the reason holds wherever the doors stand. The other chair of the hall is
    /// clear, and is judged once more, with every door in all of its positions at once.</summary>
    [Theory]
    [InlineData("Dsa", 300f)] [InlineData("Dsb", 790f)]
    public void A_seat_whose_side_is_not_known_is_not_judged_again_and_a_clear_use_once(string name, float x)
    {
        var (s, hall) = Hall(name, 256); using var _ = s;
        for (int i = 0; i < 3; i++) s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf" + i, Door(Across, Across, Away)), new(i == 0 ? x : 320, 100, 0), 0, true);
        Sideless(s, hall, "Left");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, s.F.Plugin("Mod")]) with { Calibration = AccessWalkerTests.SidesOpen() });
        Assert.Equal(["Accessible", "NotAssessed EntrySideSenseUnmeasured"], r.Uses.Select(Said).Order(StringComparer.Ordinal));
        Assert.Equal((1, 0), Judgings(r));
        Assert.Equal("wherever open+open+open", Limit(r.Uses.Single(u => u.Outcome.Kind == AccessOutcomeKind.NotAssessed)));
    }

    static (int, int) Judgings(AccessCheckResult r) => (r.SearchWork.Rooms.Sum(w => w.DoorPositionJudgings), r.SearchWork.Rooms.Sum(w => w.UsesWithDoorCombinations));

    /// <summary>What a use says beside its reasons, last, of the door positions they were found in.</summary>
    static string? Limit(AccessUseResult u) => u.Outcome.AlsoWithheldBy is [.., var last] && AccessDoorPoseWords.IsLimit(last.Reason) ? last.Reason.Parts["stands"] + " " + string.Join("+", last.Reason.Parts["detail"].Split('|').Select(d => d.Split(' ')[0])) : null;

    /// <summary>A hall in two halves joined by strips of navmesh, a chair of an unknown side in the far one.</summary>
    static (AccessCheckResult Result, string Said) Strips(string name, Func<float, bool> joined, params (Vector3 At, FixtureMesh Mesh)[] doors)
    {
        using var s = new Scene(name); var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && !joined(y), outsideDoor: false);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        for (int i = 0; i < doors.Length; i++) s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf" + i, doors[i].Mesh), doors[i].At, 0, true);
        Sideless(s, hall, "Left");
        var r = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, s.F.Plugin("Mod")]));
        return (r, Said(Assert.Single(r.Uses)));
    }
    static readonly (Vector3, Vector3) Shut = (new(-4, -96, 0), new(4, 96, 160));

    /// <summary>The seat's own reason is read from its record and the navmesh. A door that shuts the one way in its other position does not make it false, so it stands, no position is judged for it, and the result says that the way was
    /// not looked at in every position. The same with two ways and a door in each.</summary>
    [Fact]
    public void The_seats_own_reason_stands_wherever_the_doors_do_and_says_that_the_way_was_not_looked_at()
    {
        foreach (var (r, said) in new[] {
            Strips("Dsc", y => y is > 192 and < 320, (new(512, 256, 0), Door(Shut, Away, Shut)), (new(320, 100, 0), Door(Across, Across, Away))),
            Strips("Dsi", y => y is > 64 and < 192 or > 320 and < 448, (new(512, 128, 0), Door(Shut, Away, Shut)), (new(512, 384, 0), Door(Shut, Away, Shut))) })
        {
            Assert.Equal(("NotAssessed EntrySideSenseUnmeasured", "wherever open+open", (0, 0)), (said, Limit(r.Uses[0]), Judgings(r)));
            Assert.Matches("^This holds wherever .*Leaf0 .* and 1 other door stand after loading\\. The way there was not checked in every position\\.$", r.Uses[0].Outcome.AlsoWithheldBy[^1].Reason.Sentence);
            Assert.Single(AccessReasons.Of(r.Uses[0].Outcome));
        }
    }

    /// <summary>A door across the one strip of navmesh where it is judged first, and out of the way in its other position. That it closes the way was found in one position alone: the reason is kept, none is judged again, and the result
    /// says how each door stood: the first of a door at scale 1 is where it begins to close from, that of a scaled one where its model stores it. The saved result opens again with that beside the reason, and one that holds it as no
    /// scan saves it is damaged.</summary>
    [Theory]
    [InlineData("Dsj", 1f, "judged open open", "^The check used the open position at the start of the closing animation for \\S*Leaf \\(\\w{6}:DsjMaster\\.esm\\)\\. The door may stand differently after loading, which could change the route\\.$")]
    [InlineData("Dsn", 1.003f, "judged as stored stored", "^The check used the position stored in the model for \\S*Leaf \\(\\w{6}:DsnMaster\\.esm\\)\\. The door may stand ")]
    [InlineData("Dso", 1f, "judged open open+open+stored", "^The check used the open position at the start of the closing animation for \\S+ \\(\\w{6}:DsoMaster\\.esm\\) and 1 other door, and the position stored in the model for 1 other\\. They may stand differently after loading, which could change the route\\.$")]
    public void A_reason_a_door_can_make_false_is_kept_for_the_position_it_was_found_in(string name, float scale, string limit, string says)
    {
        using var s = new Scene(name); var hall = s.BuildHall(omitNav: (x, y) => x is > 448 and < 576 && y is not (> 192 and < 320), outsideDoor: false);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]); s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf", scale == 1 ? Door(Away, Shut, Away) : Door(Shut, Away)), new(512, 256, 0), 0, true, scale: scale);
        if (limit.EndsWith("open+stored", StringComparison.Ordinal))
            foreach (float at in new[] { 1f, 1.003f }) s.F.Master.DoorOf(hall, s.F.DoorWith("Far" + (at == 1 ? "A" : "B"), Door(Across, Away, Across)), new(at == 1 ? 200 : 300, 60, 0), 0, true, scale: at);
        var r = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, s.F.Plugin("Mod")])); var u = Assert.Single(r.Uses);
        Assert.Equal(("NotAssessed NpcWayClosedUnmeasured", limit, (0, 0)), (Said(u), Limit(u), Judgings(r)));
        Assert.Equal((0, 0), (u.Repairs.Count, u.Needed.Count)); Assert.All(u.Comparisons, x => Assert.Equal(AccessComparisonVerdict.Open, x.Verdict));
        Assert.Matches(says, u.Outcome.AlsoWithheldBy[^1].Reason.Sentence);
        // it is a note on the reason, and counts as no reason: one is counted, and the page says the note with it
        Assert.Equal(new[] { (NotAssessedCode.NpcWayClosedUnmeasured, 1, 1) }, AccessReasons.Counts([u])); Assert.DoesNotContain("main reason", AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)).Join.Words!.NotSettled, StringComparison.Ordinal);
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u))); var read = AccessJoinFile.Read(file);
        Assert.Null(read.Refusal); Assert.Equal(limit, Limit(Assert.Single(read.Saved!.Join.NotSettled)));
        var alone = u with { Outcome = u.Outcome with { Reason = u.Outcome.AlsoWithheldBy[^1].Reason, AlsoWithheldBy = [] } };
        var twice = u with { Outcome = u.Outcome with { AlsoWithheldBy = [.. u.Outcome.AlsoWithheldBy, u.Outcome.AlsoWithheldBy[^1] with { Step = AccessStep.Start }] } };
        Assert.All([alone, twice], x => Assert.NotNull(AccessJoinFile.Read(AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(x)))).Refusal));
    }

    /// <summary>Two ways, shut by turns: clear as first taken, and not with both doors in all of their positions at once. That judging is the only one, it leaves the way open, and nothing is called lost.</summary>
    [Fact]
    public void A_clear_use_is_judged_once_more_and_a_failure_there_is_no_loss()
    {
        var (s, hall) = Hall("Dsk", 128, 384); using var _ = s;
        s.F.Master.DoorOf(hall, s.F.DoorWith("LeafA", Door(Across, Across, Away)), new(512, 128, 0), 0, true);
        s.F.Master.DoorOf(hall, s.F.DoorWith("LeafB", Door(Across, Away, Across)), new(512, 384, 0), 0, true);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, s.F.Plugin("Mod")], testFile: "test-diagnostic-solids.json")); var u = Assert.Single(r.Uses);
        Assert.Equal((Open + "several 2", (1, 0), 0, 0), (Said(u), Judgings(r), u.Repairs.Count, u.Comparisons.Count));
    }

    /// <summary>A box a mod adds shuts the one way of a hall with three doors of two positions each beside it: the loss is judged in all eight combinations before it is told, with its one repair.</summary>
    [Fact]
    public void A_loss_is_judged_in_every_combination_of_three_doors()
    {
        (AccessUseResult Use, double Seconds, (int, int) Judged, double Doors) Lost(string name, int doors)
        {
            var (s, hall) = Hall(name, 256); using var _ = s; var mod = s.F.Plugin("Mod"); mod.Solid(hall, new(512, 256, 0), new(100, 140, 160));
            for (int i = 0; i < doors; i++) s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf" + i, Door(Across, Across, Away)), new(200 + 80 * i, 100, 0), 0, true);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], testFile: "test-diagnostic-solids.json"));
            return (Assert.Single(r.Uses), clock.Elapsed.TotalSeconds, Judgings(r), r.SearchWork.Rooms.Sum(w => w.DoorPositionSeconds));
        }
        var none = Lost("Dsl", 0); var three = Lost("Dsm", 3);
        output.WriteLine(FormattableString.Invariant($"LOSS TIMING no door {none.Seconds:F2} s; three doors {three.Seconds:F2} s, of it other positions {three.Doors:F2} s for {three.Judged}"));
        Assert.Equal(("Lost", "Lost", (7, 1), 1), (Said(none.Use), Said(three.Use), three.Judged, three.Use.Repairs.Count));
        Assert.Single(three.Use.Repairs[0].Units);
    }

    /// <summary>An NPC's way to the chair goes outdoors, which is not measured, and more doors than are judged one by one stand in the hall. Where they change nothing of that, the walk outdoors is all that is said; where one of them can shut
    /// the way out both are said, the walk outdoors first, in the order all reasons are put in.</summary>
    [Theory]
    [InlineData("Dsd", false)] [InlineData("Dse", true)]
    public void A_walk_outdoors_that_was_not_measured_is_said_whatever_the_doors_do(string name, bool shuts)
    {
        var (s, hall, _, block) = AccessRoomsAskedTests.Build(name); using var _s = s; var m = s.F.Master;
        m.Wall(hall, new(130, 0), new(130, 192)); m.Wall(hall, new(130, 320), new(130, 512));
        for (int i = 0; i < 4; i++) m.DoorOf(hall, s.F.DoorWith("Leaf" + i, i == 0 && shuts ? Door(Across, Away, Across) : Door(Across, Across, Away)), new(i == 0 && shuts ? 130 : 500, 256, 0), 0, true);
        var u = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [m, block], testFile: "test-diagnostic-solids.json")).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        Assert.Equal("NotAssessed OutdoorLegUnmeasured", Said(u));
        Assert.Equal(shuts ? [NotAssessedCode.NpcDoorPositionOpen] : [], u.Outcome.AlsoWithheldBy.Select(x => x.Reason.Code));
    }

    /// <summary>Who the records name for a chair hangs on no door: that a levelled list picks the NPC is said where the doors leave the use open, and where the seat's own record does beside a door of which nothing is known.</summary>
    [Theory]
    [InlineData("Dsf", 4, false, Open + "several 4")] [InlineData("Dsg", 1, false, Open + "ends")] [InlineData("Dsh", 1, true, "NotAssessed SeatNamesNoEntrySide")]
    public void What_a_levelled_list_leaves_open_is_said_whatever_the_doors_do(string name, int doors, bool sideless, string says)
    {
        using var h = new AccessPossibleNpcsTests.Hall(name, float.NaN, "NordRace a", "NordRace b"); var m = h.M;
        m.Wall(h.Room, new(512, 0), new(512, 192)); m.Wall(h.Room, new(512, 320), new(512, 512));
        for (int i = 0; i < doors; i++) m.DoorOf(h.Room, h.S.F.DoorWith("Leaf" + i, Door(Across, i == 0 ? Away : Across, i == 0 ? Across : Away), sideless ? "LeafScript" : null), new(512, 256, 0), 0, true);
        var chair = sideless ? Sideless(h.S, h.Room) : h.Chair;
        h.S.Focus(chair);
        var u = h.Uses().Single(x => x.Use.Target == chair.Key.ToString() && AccessActors.IsToken(x.Use.ActorOrClass));
        Assert.Equal(says, Said(u));
        Assert.Contains(u.Covers, x => x.Contains("It lists 2 possible NPCs", StringComparison.Ordinal));
    }

    /// <summary>Past the most combinations the doors are counted and nothing found with some of them is told; a reason that is about the seat alone stays, whatever the doors do, and with a door nothing is known of too.</summary>
    [Fact]
    public void Too_many_doors_withhold_a_verdict_but_not_a_reason_that_is_about_the_seat_alone()
    {
        AccessUseResult Many(string name, int doors, bool side, string? script = null)
        {
            var (s, hall) = Hall(name, 256); using var _ = s;
            for (int i = 0; i < doors; i++) s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf" + i, Door(Across, i == 0 ? Away : Across, i == 0 ? Across : Away), i == 0 ? script : null), new(512, 256, 0), 0, true);
            if (side) return Judge(s);
            s.Focus(s.Chairs(hall, 1, 850, 850, 100, s.F.Chair("Sideless", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "")]))[0]);
            return NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, s.F.Plugin("Mod")], testFile: "test-diagnostic-solids.json")).Uses
                .Single(x => x.Outcome.Reason?.Code == NotAssessedCode.SeatNamesNoEntrySide && AccessActors.IsToken(x.Use.ActorOrClass));
        }
        Assert.Equal(Open + "several 4", Said(Many("Dre", 4, true)));
        Assert.Equal("NotAssessed SeatNamesNoEntrySide", Said(Many("Drf", 4, false)));
        Assert.Equal("NotAssessed SeatNamesNoEntrySide", Said(Many("Drg", 1, false, "LeafScript")));
    }

    /// <summary>The door stands across the straight way to the chair or across the way to a door out of the room, the only other way round. In its first position the walk never leaves the room, so of the room beyond only
    /// the door's own side is read, and nothing behind it; in the other it goes through that room, the room behind that is read too, and with it a door of which nothing is known. The way back in comes out beside the chair, and its door stands where the walk begins, so that no door is reached beside the chair.</summary>
    [Fact]
    public void A_door_met_in_another_position_alone_is_asked_about_too()
    {
        string Round(string name, string? script)
        {
            using var s = new Scene(name); var m = s.F.Master;
            FixtureRoom hall = s.L(s.F.Room("Hall")), side = s.L(s.F.Room("Side")), behind = s.L(s.F.Room("Behind"));
            foreach (var r in new[] { hall, side, behind }) m.Floor(r, 0, 0, 1024, 512);
            foreach (float x in new[] { 384f, 640f }) { m.Wall(hall, new(x, 0), new(x, 192)); m.Wall(hall, new(x, 320), new(x, 512)); }
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(512, 256, 0), chair);
            List<AccessTriangle> At(float x) => Box((new(x - 6, -72, 0), new(x + 6, 72, 160)));
            var mesh = new FixtureMesh([], []) { Triangles = At(-128).Select(t => new FixtureTriangle(t.A, t.B, t.C, t.Layer)).ToList(), DoorPoses = () => new(null, At(-128), At(128), At(-128), At(128)) };
            m.DoorOf(hall, s.F.DoorWith("LeafA", mesh), new(512, 256, 0), 0, true);
            float up = Scene.FacingYaw(new(0, 1));
            var (a1, a2) = m.LoadDoors(hall, new(200, 8, 0), up, new(200, 64, 0), side, new(200, 8, 0), up, new(200, 64, 0));
            var (b1, b2) = m.LoadDoors(hall, new(300, 8, 0), up, new(850, 64, 0), side, new(850, 8, 0), up, new(850, 64, 0));
            m.Navmesh(hall, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(200, 32), a1.Key).DoorAt(new(300, 32), b1.Key));
            var (c1, c2) = m.LoadDoors(side, new(512, 8, 0), up, new(512, 64, 0), behind, new(512, 8, 0), up, new(512, 64, 0));
            m.Navmesh(side, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(200, 32), a2.Key).DoorAt(new(850, 32), b2.Key).DoorAt(new(512, 32), c1.Key));
            m.Navmesh(behind, NavShape.Grid(0, 0, 1024, 512, 0).DoorAt(new(512, 32), c2.Key));
            if (script is not null) m.DoorOf(behind, s.F.DoorWith("LeafB", Door(Away, Away), script), new(512, 400, 0), 0, true);
            // the widest body is stopped by walls here too, so that no walk of the first position goes through one to the room beyond
            return Said(NpcAccessCheck.Run(s.Input(Cal.Test, [m, s.F.Plugin("Mod")], testFile: "test-measured.json")).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null));
        }
        Assert.Equal(Clear, Round("Dqg", null));
        Assert.Equal(Open + "script LeafScript", Round("Dqf", "LeafScript"));
    }

    [Theory]
    [InlineData("scale", "scale 1.003")] [InlineData("script", "script LeafScript")] [InlineData("lock", "lock")] [InlineData("parent", "parent")] [InlineData("pair", "no pair")]
    public void A_door_whose_open_position_is_not_known_or_not_the_only_one_is_said_to_be_so(string what, string says)
    {
        var u = what switch
        {
            "scale" => One("Dqa", Door(Across, Away), scale: 1.003f), "script" => One("Dqb", Door(Across, Away), script: "LeafScript"),
            "lock" => One("Dqc", Door(Across, Away), level: Mutagen.Bethesda.Skyrim.LockLevel.Novice),
            "pair" => One("Dqd", Door(Across, Away) with { DoorPoses = () => AccessDoorPoses.None(AccessDoorPoseWords.Pair) }),
            _ => Parented(),
        };
        Assert.Equal(Open + says, Said(u));
        var why = u.Outcome.Reason!;
        // a saved result with this reason opens again, with the same words
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)));
        var read = AccessJoinFile.Read(file);
        Assert.Null(read.Refusal);
        Assert.Contains("starts open by its record", why.Sentence, StringComparison.Ordinal);
        if (what == "scale") Assert.Contains("placed at scale 1.003.", why.Sentence, StringComparison.Ordinal);

        static AccessUseResult Parented()
        {
            var (s, hall) = Hall("Dqe", 256); using var _ = s;
            var door = s.F.Master.DoorOf(hall, s.F.DoorWith("Leaf", Door(Across, Away)), new(512, 256, 0), 0, true);
            var on = s.F.Master.Solid(hall, new(100, 100, 0), new(8, 8, 8));
            s.F.Master.Parent(door, on);
            return Judge(s);
        }
    }

    /// <summary>One rule says what a scaled door is, where the reason is made and where it is read, and the number is written so that it reads back. The leaf's model is drawn larger by as much as the door is placed smaller.</summary>
    [Theory]
    [InlineData("Dta", 0.00001f, "NotAssessed NpcDoorPositionOpen scale 0.00001")] [InlineData("Dtb", 1.0001f, "Accessible")] [InlineData("Dtc", 1.0006f, "NotAssessed NpcDoorPositionOpen scale 1.0006")]
    [InlineData("Dtd", -1f, "NotAssessed NpcDoorPositionOpen no size")] [InlineData("Dte", float.NaN, "NotAssessed NpcDoorPositionOpen no size")]
    public void The_scale_of_a_door_is_written_as_it_is_read(string name, float scale, string says)
    {
        float by = scale is > 0 and < 0.5f ? scale : 1; (Vector3, Vector3) Model((Vector3 Min, Vector3 Max) b) => (b.Min / by, b.Max / by);
        var u = One(name, Door(Model(Across), Model(Away)), scale: scale);
        Assert.Equal(says, Said(u));
        Assert.Null(AccessJoinFile.Read(AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)))).Refusal);
        if (says.EndsWith("no size", StringComparison.Ordinal)) Assert.Contains("but the scale in its record is not a number above zero.", u.Outcome.Reason!.Sentence, StringComparison.Ordinal);
    }

    /// <summary>Parts that no check may write are refused where a reason is made, before a file holds them.</summary>
    [Theory]
    [InlineData("scale", "1.0001")] [InlineData("scale", "1E-05")] [InlineData("scale", "NaN")] [InlineData("scale", "-1")] [InlineData("scale", null)] [InlineData("several", "1")] [InlineData("several", "02")]
    [InlineData("judged open", "open 057D41:Skyrim.esm|OPEN 066CBA:Skyrim.esm")] [InlineData("judged as stored", "open 057D41:Skyrim.esm")]
    public void A_reason_is_not_made_of_parts_no_check_writes(string stands, string? detail) => Assert.Throws<ArgumentException>(() => NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen,
        [("object", "The door (000D01:Dw.esp)"), ("mod", "Dw.esp"), ("place", "Hall"), ("target", "Chair"), ("stands", stands), .. detail is null ? Array.Empty<(string, string)>() : [("detail", detail)]]));

    /// <summary>How each door stood is read exactly, the later ones as the first. The list is that of use 058683 in Mzinchaleft; a plugin's name may stand in any case.</summary>
    [Theory]
    [InlineData("open 057D41:Skyrim.esm|open 066CBA:Skyrim.esm", true)] [InlineData("open 057D41:Skyrim.esm|OPEN 066CBA:Skyrim.esm", false)] [InlineData("open 057D41:Skyrim.esm|Stored 066CBA:Skyrim.esm", false)]
    [InlineData("open 057D41:Skyrim.esm|open 066CBA:SKYRIM.ESM", true)] [InlineData("open 057D41:Skyrim.esm|open 057D41:SKYRIM.ESM", false)] [InlineData("open 057D41:Skyrim.esm|", false)]
    public void A_saved_list_of_doors_is_read_word_for_word(string list, bool read)
    {
        const string real = "open 057D41:Skyrim.esm|open 066CBA:Skyrim.esm";
        var limit = NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen, ("object", "The door (057D41:Skyrim.esm)"), ("mod", "Skyrim.esm"), ("place", "Hall"), ("target", "Chair"), ("stands", "judged open"), ("detail", real));
        var why = NotAssessedReason.Of(NotAssessedCode.NpcWayRoundUnmeasured, ("object", "The wardrobe (000D02:Dw.esp)"), ("mod", "Dw.esp"), ("target", "Chair"));
        var u = new AccessUseResult(ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, why) { AlsoWithheldBy = [new(AccessStep.OnTheWay, limit)] }, [], [], [], null, "test", []);
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u))); Assert.Contains(real, file, StringComparison.Ordinal);
        Assert.Equal(read ? null : AccessJoinFile.Damaged, AccessJoinFile.Read(file.Replace(real, list)).Refusal);
        Assert.Contains("for The door (057D41:Skyrim.esm) and 1 other door. They may", limit.Sentence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stands", "ajar")] [InlineData("detail", "wide")] [InlineData("detail", "1")] [InlineData("detail", "1.0001")] [InlineData("detail", "1E-05")] [InlineData("detail", "0.80")] [InlineData("detail", "NaN")] [InlineData("detail", "Infinity")] [InlineData("detail", "0")] [InlineData("detail", "-1")]
    [InlineData("stands", "judged open")]
    public void A_saved_reason_that_no_scan_writes_is_a_damaged_result(string part, string value)
    {
        var why = NotAssessedReason.Of(NotAssessedCode.NpcDoorPositionOpen, ("object", "The door (000D01:Dw.esp)"), ("mod", "Dw.esp"), ("place", "Hall"), ("target", "Chair"), ("stands", "scale"), ("detail", "0.8"));
        var u = new AccessUseResult(ResultBuilder.Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, why), [], [], [], null, "test", []);
        string file = AccessJoinFile.Write(AccessNamedWalkCase.Saved(AccessNamedWalkCase.Of(u)));
        Assert.Null(AccessJoinFile.Read(file).Refusal);
        string edited = System.Text.RegularExpressions.Regex.Replace(file, $"\"{part}\":(\\s*)\"[^\"]*\"", $"\"{part}\":$1\"{value}\"");
        Assert.NotEqual(file, edited);
        Assert.Equal(AccessJoinFile.Damaged, AccessJoinFile.Read(edited).Refusal);
    }
}
