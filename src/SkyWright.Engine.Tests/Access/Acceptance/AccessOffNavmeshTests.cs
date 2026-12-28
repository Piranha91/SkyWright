using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A target that stands where no navmesh is: the walk may count any navmesh at its height, wherever that lies, and that is never a way to the target. Whatever else is open is said beside that.</summary>
public class AccessOffNavmeshTests
{
    static List<NotAssessedReason> Reasons(AccessUseResult u) => [.. u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).OfType<NotAssessedReason>()];

    /// <summary>The guest starts in a room whose only door leads outdoors; the marker it goes to is in a hall whose only door comes from outdoors. The marker stands on the hall's navmesh, or on
    /// bare floor 84 u past the last of it, or 100 u up where the only navmesh of that height is a ledge of its own that joins nothing, onto which the door leads: then the way outdoors is not all that is open.</summary>
    [Theory]
    [InlineData("on")] [InlineData("past")] [InlineData("ledge")]
    public void A_way_outdoors_does_not_hide_that_the_target_stands_off_the_navmesh(string where)
    {
        using var s = new Scene("Ofo" + where); var m = s.F.Master; bool off = where != "on"; float z = where == "ledge" ? 100 : 0;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 256, 256);
        var hall = s.L(s.F.Room("Hall")); m.Floor(hall, 0, 0, 512, 256);
        var nav = NavShape.Grid(0, 0, 256, 256, 0, 64);
        var a = m.LoadDoorOutside(home, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
        nav.DoorAt(new Vector2(32, 128), a.Inside.Key); m.Navmesh(home, nav);
        var b = m.LoadDoorOutside(hall, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, z), new Vector3(7000, 3000, 0), Review.Facing(0, -1), new Vector3(7000, 2940, 0));
        var there = where == "ledge" ? NavShape.Grid(192, 0, 512, 256, 0, 64).AddGrid(0, 0, 128, 256, z, 64) : NavShape.Grid(0, 0, off ? 256 : 512, 256, 0, 64); there.DoorAt(new Vector2(32, 128), b.Inside.Key); m.Navmesh(hall, there);
        var idle = s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(340, 128, z)), "idle01"); s.Focus(idle);
        s.L(m.Actor(home, s.F.Npc("Guest", idle).Npc, new Vector3(160, 128, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(hall, new Vector3(200, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        var codes = Reasons(u).Select(r => r.Code).ToHashSet(); string all = u.Outcome.Kind + " " + string.Join(" | ", Reasons(u).Select(r => r.Code));
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        Assert.True(codes.Contains(NotAssessedCode.OutdoorLegUnmeasured), "the way outdoors is said: " + all);
        Assert.True(off == codes.Contains(NotAssessedCode.NpcUsePointOffWalkingGround), "the marker off the navmesh is said where it is: " + all);
    }

    /// <summary>The height over a start says the way on is not shown also where the only navmesh at the marker's height is a ledge elsewhere in the room, joined to nothing.</summary>
    [Fact]
    public void A_height_over_a_start_takes_no_ledge_elsewhere_for_a_way_to_a_place_off_the_navmesh()
    {
        using var s = new Scene("Ofl"); var room = s.L(s.F.Room("Room"));
        var (floor, walls, ceiling) = RealShapes.RoomTriangles(); RealShapes.Piece(s, room, "room piece", [.. floor, .. walls, .. ceiling]);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 192, RealShapes.RoomY, 0).AddGrid(256, 0, 320, 64, 100));
        var idle = s.L(s.F.Master.Place(room, s.F.IdleMarker("Idle"), new Vector3(340, 200, 100)), "idle01"); s.Focus(idle);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", idle).Npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        string all = u.Outcome.Kind + " " + string.Join(" | ", Reasons(u).Select(r => r.Sentence));
        Assert.True(Reasons(u).Any(r => r.Code == NotAssessedCode.NpcUsePointOffWalkingGround), all);
        var height = Reasons(u).FirstOrDefault(r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured); Assert.True(height is not null, all);
        Assert.True(height.Parts["chosen"] == "AtStart" && height.Sentence.Contains("because no navmesh was found where that object stands", StringComparison.Ordinal), all);
    }

    /// <summary>A load door the navmesh's door table names no triangle for, with the navmesh under it, or ending 4 u before it (the walk stands within 16 u of it), or 6 u before it (no place of the walk is that near).</summary>
    [Theory]
    [InlineData(388f, false)] [InlineData(388f, true)] [InlineData(390f, true)]
    public void A_load_door_off_the_navmesh_that_the_walk_stands_beside_is_said_to_be_off_it(float x, bool off)
    {
        using var s = new Scene("Ofd" + (int)x + off); var m = s.F.Master;
        var hall = s.L(s.F.Room("Hall")); m.Floor(hall, 0, 0, 512, 256);
        var other = s.L(s.F.Room("Other")); m.Floor(other, 0, 0, 256, 256);
        var a = m.LoadDoorOutside(hall, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(7000, 3000, 0), Review.Facing(0, -1), new Vector3(7000, 2940, 0));
        var d = m.LoadDoors(hall, new Vector3(x, 128, 0), Review.Facing(-1, 0), new Vector3(300, 128, 0), other, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
        var nav = NavShape.Grid(0, 0, off ? 384 : 512, 256, 0, 64); nav.DoorAt(new Vector2(32, 128), a.Inside.Key); m.Navmesh(hall, nav);
        var far = NavShape.Grid(0, 0, 256, 256, 0, 64); far.DoorAt(new Vector2(32, 128), d.There.Key); m.Navmesh(other, far);
        s.Focus(s.L(d.Here, "door01"));
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(hall, new Vector3(200, 40, 0), new Vector3(16, 16, 16)), "crate");
        var uses = NpcAccessCheck.Run(s.Input(Cal.Test, [m, rug])).Uses.Where(x => s.InFocus(x.Use.Target)).ToList();
        string all = uses.Count + " uses: " + string.Join("; ", uses.Select(u => u.Use.Kind + " " + u.Outcome.Kind + " at " + u.Outcome.Step + " " + string.Join(" | ", Reasons(u).Select(r => r.Sentence))));
        Assert.True(uses.Count > 0 && uses.All(u => off == Reasons(u).Any(r => r.Code == NotAssessedCode.NpcUsePointOffWalkingGround)), all);
        // no body was measured against anything between the walk and a door that has no navmesh, so nothing is said of one
        if (off) Assert.All(uses, u => Assert.Single(Reasons(u)));
    }

    /// <summary>Where nobody is in the room and nobody comes in, no walk to the marker is in question and nothing is said of the ground it stands on.</summary>
    [Fact]
    public void A_marker_off_the_navmesh_that_nobody_could_walk_to_is_said_to_have_nobody()
    {
        using var s = new Scene("Ofn"); var m = s.F.Master; var hall = s.L(s.F.Room("Hall")); m.Floor(hall, 0, 0, 512, 256); m.Navmesh(hall, NavShape.Grid(0, 0, 256, 256, 0, 64));
        s.Focus(s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(340, 128, 0)), "idle01"));
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(hall, new Vector3(200, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = Assert.Single(NpcAccessCheck.Run(s.Input(Cal.Test, [m, rug])).Uses, x => s.InFocus(x.Use.Target));
        Assert.Equal([NotAssessedCode.NpcNoStart], Reasons(u).Select(r => r.Code));
    }

    /// <summary>The guest starts in a room of its own and the marker stands 84 u past the hall's navmesh. No door leads out of the guest's room, now or before; or the way outdoors was open before
    /// and a wall closes it now. What was not settled before, or that no route was found, and that the marker stands off the navmesh now, are two reasons.</summary>
    [Theory]
    [InlineData(false, NotAssessedCode.NpcRouteNotFound)] [InlineData(true, NotAssessedCode.OutdoorLegUnmeasured)]
    public void An_NPC_that_never_gets_out_of_its_room_does_not_hide_where_the_target_stands(bool wasOpen, NotAssessedCode besides)
    {
        using var s = new Scene("Ofw" + wasOpen); var m = s.F.Master;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 256, 256); var hall = s.L(s.F.Room("Hall")); m.Floor(hall, 0, 0, 512, 256);
        var nav = NavShape.Grid(0, 0, 256, 256, 0, 64); var there = NavShape.Grid(0, 0, 256, 256, 0, 64);
        if (wasOpen)
        {
            var a = m.LoadDoorOutside(home, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
            nav.DoorAt(new Vector2(32, 128), a.Inside.Key);
        }
        var b = m.LoadDoorOutside(hall, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(7000, 3000, 0), Review.Facing(0, -1), new Vector3(7000, 2940, 0));
        there.DoorAt(new Vector2(32, 128), b.Inside.Key); m.Navmesh(home, nav); m.Navmesh(hall, there);
        var idle = s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(340, 128, 0)), "idle01"); s.Focus(idle);
        s.L(m.Actor(home, s.F.Npc("Guest", idle).Npc, new Vector3(208, 128, 0)), "guest");
        var mod = s.F.Plugin("Rug"); s.L(mod.Solid(hall, new Vector3(200, 40, 0), new Vector3(16, 16, 16)), "crate");
        if (wasOpen) s.L(mod.Wall(home, new Vector2(128, 0), new Vector2(128, 256)), "wall");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        Assert.Equal(new[] { besides, NotAssessedCode.NpcUsePointOffWalkingGround }.Order(), Reasons(u).Select(r => r.Code).Order());
        Assert.Equal(besides, u.Outcome.Reason!.Code);
    }

    /// <summary>The one NPC of the hall is picked from a list that holds none: nobody walks to the marker, so nothing is said of its ground. With a local NPC beside the list somebody does.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_marker_off_the_navmesh_whose_only_NPC_is_picked_from_an_empty_list_is_said_to_have_nobody(bool local)
    {
        using var h = new AccessPossibleNpcsTests.Hall("Ofe" + local, 150); if (local) h.M.Actor(h.Room, h.Person("NordRace a"), new Vector3(300, 320, 0));
        var idle = h.S.L(h.M.Place(h.Room, h.S.F.IdleMarker("Idle"), new Vector3(200, 900, 0)), "idle01"); h.S.Focus(idle);
        var u = h.Uses().Single(x => x.Use.Target == idle.Key.ToString() && AccessActors.IsToken(x.Use.ActorOrClass));
        if (local) Assert.Contains(NotAssessedCode.NpcUsePointOffWalkingGround, Reasons(u).Select(r => r.Code));
        else Assert.Equal([NotAssessedCode.NpcListEmpty], Reasons(u).Select(r => r.Code));
    }
}
