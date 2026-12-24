using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Every NPC use in exactly one end state, with what ended its walk and what stands at a start no body can stand at (brief S3
// turn 10 item 1). The halls are flat and their numbers are worked by hand; an NPC's body is 22 u round its middle.

public class AccessNpcUseEndsTests
{
    static NpcUseEnd Of(Scene s, NpcUseEndsResult r, Func<NpcUseEnd, bool>? which = null) => Assert.Single(r.Ends, e => s.InFocus(e.Use.Use.Target) && (which?.Invoke(e) ?? true));
    static bool Named(NpcUseEnd e) => e.Use.Use.OriginOrPackage is not null;

    [Fact]
    public void Every_use_has_one_end_and_its_answer_is_the_checks_own()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master, strip]);
        var r = NpcAccessUseEnds.Run(input);
        var check = NpcAccessCheck.Run(input);
        Assert.Equal(check.Uses.Select(u => (u.Use, u.Outcome.Kind, u.Outcome.Step)), r.Ends.Select(e => (e.Use.Use, e.Use.Outcome.Kind, e.Use.Outcome.Step)));
        Assert.Equal(20, r.Ends.Count(e => e.State == NpcUseState.Lost));
    }

    [Fact]
    public void A_way_cut_in_the_walking_ground_ends_for_want_of_a_linked_way_and_the_earlier_setup_reaches()
    {
        // the squares from x 512 to 576 are gone: no solid is in the way, and the ground goes on at least 64 u further on
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        foreach (var e in NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, strip])).Ends.Where(e => e.State == NpcUseState.Lost))
        {
            Assert.Equal([NpcWalkEndKind.NoLinkedWay, NpcWalkEndKind.Reached], e.Walks.Select(w => w.Kind));
            Assert.InRange(e.Walks[0].Gap!.Value, 64, 128);
            Assert.Empty(e.Walks[0].Solids);
        }
    }

    [Fact]
    public void A_way_filled_by_a_box_ends_at_that_solid_with_its_heights()
    {
        // the south gap is filled in the master, the north one by the selected plugin: 256 u high, standing on the floor
        var (s, hall, _) = DividedHall.Build("Ue2");
        using var _s = s;
        DividedHall.South(s, s.F.Master, hall, "south box");
        var north = s.F.Plugin("North"); var box = DividedHall.North(s, north, hall, "north box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, north])));
        Assert.Equal(NpcUseState.Lost, e.State);
        Assert.Equal([NpcWalkEndKind.Solid, NpcWalkEndKind.Reached], e.Walks.Select(w => w.Kind));
        // the partition and the two boxes stand side by side across the hall
        var named = Assert.Single(e.Walks[0].Solids, x => x.Object == s.Name(box));
        Assert.Equal(north.FileName, named.Plugin);
        Assert.Equal(0, named.Underside, 1f);
        Assert.Equal(256, named.Top, 1f);
    }

    [Fact]
    public void A_way_closed_by_a_beam_under_head_height_ends_for_head_room()
    {
        var s = new Scene("Ue3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
        var bar = s.F.Plugin("Bar");
        var beam = s.L(bar.Solid(hall, new Vector3(600, 256, 100), new Vector3(32, 512, 16)), "beam");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, bar]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal(NpcUseState.Lost, e.State);
        Assert.Equal(NpcWalkEndKind.HeadRoom, e.Walks[0].Kind);
        var hung = Assert.Single(e.Walks[0].Solids);
        Assert.Equal(s.Name(beam), hung.Object);
        Assert.Equal(100, hung.Underside, 1f);
    }

    [Theory]
    [InlineData(true, NpcUseState.WorksBeforeAndAfter)]
    [InlineData(false, NpcUseState.WorksNow)]
    public void A_use_that_works_is_told_apart_by_the_setup_without_the_mods(bool whole, NpcUseState want)
    {
        // the master's hall is whole, or lacks a strip the selected plugin puts back
        var s = new Scene("Ue4");
        using var _s = s;
        var hall = s.BuildHall(omitNav: whole ? null : (x, _) => x > 512 && x < 576);
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var fix = s.F.Plugin("Fix");
        fix.Navmesh(hall, s.HallNavWithDoor());
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, fix]) with { Calibration = HeadRoom.Given() }));
        Assert.Equal(AccessOutcomeKind.Accessible, e.Use.Outcome.Kind);
        Assert.Equal(want, e.State);
    }

    /// <summary>A guest placed in the attic is sent to the hall's chair; the attic's door leads down to the cellar, and nothing leads
    /// into the hall, which has an NPC of its own on good ground. With <paramref name="cut"/> the attic's navmesh lacks the squares from x
    /// 256 to 320, so the door at its east end is not walked to.</summary>
    static (Scene S, NpcUseEnd End, FixtureRoom Attic, FixtureRoom Cellar, FixtureRef Down, FixtureRef Out) Away(string prefix, bool cut)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        FixtureRoom attic = s.L(s.F.Room("Attic")), cellar = s.L(s.F.Room("Cellar"));
        m.Floor(attic, 0, 0, 512, 512); m.Floor(cellar, 0, 0, 512, 512);
        var (down, up) = m.LoadDoors(attic, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(440, 256, 0),
                                     cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (outside, _) = m.LoadDoorOutside(cellar, new Vector3(256, 504, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(256, 440, 0),
                                             new Vector3(-512, 600, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(-600, 600, 0));
        m.Navmesh(attic, NavShape.Grid(0, 0, 512, 512, 0, 64, cut ? (x, _) => x > 256 && x < 320 : null).DoorAt(new Vector2(480, 256), down.Key));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), up.Key).DoorAt(new Vector2(256, 480), outside.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, attic, "Guest", new Vector3(100, 256, 0), chair);
        AccessSavedMovesTests.Guest(s, hall, "Host", new Vector3(200, 256, 0), chair);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var end = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [m, other]) with { Calibration = HeadRoom.Given() }), e => Named(e) && e.Walks.Count > 0);
        return (s, end, attic, cellar, down, outside);
    }

    [Fact]
    public void A_named_NPC_that_never_came_into_the_room_is_traced_from_its_own_place_and_not_counted_by_the_rooms_starts()
    {
        var (s, e, attic, cellar, down, outside) = Away("Ue8", cut: false);
        using var _s = s;
        Assert.Equal(NpcUseState.OutOfReachBefore, e.State);
        Assert.Equal(2, e.Walks.Count);   // the setup with the mod and the one without it, each with its own legs
        foreach (var w in e.Walks)
        {
            Assert.Equal((NpcWalkEndKind.NeverCameIn, 1, 1, attic.Cell.ToString()), (w.Kind, w.Starts, w.StartsWithGround, w.StartsIn));
            Assert.Equal([(attic.Cell.ToString(), down.Key, cellar.Cell.ToString(), NpcWalkLegEnd.Walked, false), (cellar.Cell.ToString(), outside.Key, (string?)null, NpcWalkLegEnd.LeadsOutdoors, true)],
                         w.Legs.Select(l => (l.From, l.Door, l.To, l.End, l.Unexamined)));
        }
    }

    [Fact]
    public void A_named_NPC_that_cannot_walk_to_the_door_of_its_own_room_is_said_to_stop_there()
    {
        var (s, e, attic, cellar, down, _) = Away("Ue9", cut: true);
        using var _s = s;
        foreach (var w in e.Walks)
        {
            Assert.Equal((NpcWalkEndKind.NeverCameIn, 1, 1, attic.Cell.ToString()), (w.Kind, w.Starts, w.StartsWithGround, w.StartsIn));
            Assert.Equal((attic.Cell.ToString(), down.Key, cellar.Cell.ToString(), NpcWalkLegEnd.DoorNotReached), Assert.Single(w.Legs.Select(l => (l.From, l.Door, l.To, l.End))));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Two_doors_into_one_room_each_keep_what_was_found_at_them(bool stepBlocked, bool badFirst)
    {
        // The attic has two doors into the cellar, at y 96 (bad) and y 400 (good), written in either order; nothing leads on to the
        // hall. The bad door's last step is stopped by a wall at x 444 to 452 between its ground and the place an NPC comes through
        // it (the ground is reached round the wall's end), or it brings an NPC out where the cellar has no navmesh.
        var s = new Scene("Ue10");
        using var _s = s;
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        FixtureRoom attic = s.L(s.F.Room("Attic")), cellar = s.L(s.F.Room("Cellar"));
        m.Floor(attic, 0, 0, 512, 512); m.Floor(cellar, 0, 0, 512, 512);
        (FixtureRef Down, FixtureRef Up) Doors(float y) => m.LoadDoors(attic, new Vector3(504, y, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(440, y, 0),
                                                                       cellar, new Vector3(8, y, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, y, 0));
        var first = Doors(badFirst ? 96 : 400); var second = Doors(badFirst ? 400 : 96);
        var (bad, good) = badFirst ? (first, second) : (second, first);
        m.Navmesh(attic, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(480, 96), bad.Down.Key).DoorAt(new Vector2(480, 400), good.Down.Key));
        var below = NavShape.Grid(0, 0, 512, 512, 0, 64, stepBlocked ? null : (x, y) => x < 192 && y < 256).DoorAt(new Vector2(32, 400), good.Up.Key);
        m.Navmesh(cellar, stepBlocked ? below.DoorAt(new Vector2(32, 96), bad.Up.Key) : below);
        if (stepBlocked) s.L(m.Solid(attic, new Vector3(448, 96, 0), new Vector3(8, 160, 200)), "wall");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        AccessSavedMovesTests.Guest(s, attic, "Guest", new Vector3(100, 256, 0), chair);
        AccessSavedMovesTests.Guest(s, hall, "Host", new Vector3(200, 256, 0), chair);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [m, other]) with { Calibration = HeadRoom.Given() }), e => Named(e) && e.Walks.Count > 0);
        foreach (var w in e.Walks)
        {
            Assert.Equal(NpcWalkEndKind.NeverCameIn, w.Kind);
            var ends = w.Legs.Where(l => l.From == attic.Cell.ToString()).ToDictionary(l => l.Door, l => l.End);
            Assert.Equal(2, ends.Count);
            Assert.Equal(stepBlocked ? NpcWalkLegEnd.LastStepBlocked : NpcWalkLegEnd.NoPlaceInside, ends[bad.Down.Key]);
            Assert.Equal(NpcWalkLegEnd.Walked, ends[good.Down.Key]);
        }
    }

    [Theory]
    [InlineData(0, 22)]     // the guest stands in the middle of the box
    [InlineData(42, 12)]    // the box's side is 10 u from the guest's middle: 12 u of the body's 22 are inside it
    public void A_start_inside_an_object_names_it_with_how_far_it_reaches_into_the_body(float aside, float overlap)
    {
        var s = new Scene("Ue5");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (_, placed) = AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(300, 256, 0), chair);
        var box = s.L(s.F.Master.Solid(hall, new Vector3(300 + aside, 256, 0), new Vector3(64, 64, 90)), "box");
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, other]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal((NpcUseState.NotAssessed, NotAssessedCode.NpcStartObstructed), (e.State, e.Use.Outcome.Reason!.Code));
        var at = Assert.Single(e.AtStarts);
        Assert.Equal((AccessStartKind.NamedActor, placed.Key, box.Key, s.F.Master.FileName, true), (at.StartKind, at.Start, at.Object, at.Plugin, at.AtStart));
        Assert.InRange(at.Overlap!.Value, overlap - 1.01f, overlap + 1.01f);
        Assert.Equal(90, at.Top, 1f);
        Assert.Equal(22, at.BodyRadius);
        Assert.False(at.ClearWithMeasuredHeadRoom);
    }

    [Theory]
    [InlineData(300, 256, 40, true, -40f, null)]     // 40 u over the floor: within the range
    [InlineData(300, 256, 100, false, -100f, null)]  // straight over the ground, higher than the check looks
    [InlineData(1054, 256, 0, false, null, 30f)]     // 30 u past the navmesh's east edge at x 1024
    public void The_navmesh_round_a_start_is_measured_whether_or_not_the_check_found_any(float x, float y, float z, bool found, float? straight, float? beside)
    {
        var s = new Scene("Ue6");
        using var _s = s;
        var g = RealShapes.Ground(s, s.BuildHall());
        var p = NpcStartPlace.Of(g, AccessStartKind.DoorArrival, g.Scene.Refs[0].Key, new Vector3(x, y, z));
        Assert.Equal((found, 64f), (p.Found, p.Within));
        Assert.Equal(straight, p.Straight);
        if (x > 1024) Assert.Equal(beside!.Value, p.Beside!.Value, 0.1f); else Assert.Equal(z <= 64, p.Beside is not null);
        Assert.Equal((new Vector3(0, 0, 0), new Vector3(1024, 512, 0)), p.Navmesh);
    }

    [Fact]
    public void A_start_stopped_only_by_a_ceiling_joined_to_the_floor_is_told_apart_from_one_inside_an_object()
    {
        // one mesh holds a floor triangle and a roof triangle that meet in one corner, as a vaulted room piece does; at the guest's
        // place the roof is 200 u up. The guest's height is unread, so the check gives its body no top, takes the two for one solid
        // and says the guest starts inside it; with the head room measured (136 u) the place is clear
        var s = new Scene("Ue7");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, _) = AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(300, 290, 0), chair);
        s.HeightFactors[npc] = null;
        var corner = new Vector3(100, 256, 1);
        var vault = RealShapes.Piece(s, hall, "vault", [new(corner, new(500, 0, 1), new(500, 512, 1), AccessFixture.Static),
                                                        new(corner, new(500, 0, 401), new(500, 512, 401), AccessFixture.Static)]);
        var other = s.F.Plugin("Other");
        s.L(other.Solid(hall, new Vector3(960, 100, 0), new Vector3(32, 32, 90)), "far box");
        var e = Of(s, NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, other]) with { Calibration = HeadRoom.Given() }), Named);
        Assert.Equal(NotAssessedCode.NpcStartObstructed, e.Use.Outcome.Reason!.Code);
        var at = Assert.Single(e.AtStarts);
        Assert.Equal((vault.Key, (bool?)true), (at.Object, at.ClearWithMeasuredHeadRoom));
    }
}
