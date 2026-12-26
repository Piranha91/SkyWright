using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A proved repair saves the links between two navmeshes it restores, each with the triangle that holds it and as the load order
/// with the clash stores it, so the navigation check's warning for that link can host the use (brief S2 turn 15 item 4).</summary>
public class AccessRestoredLinksTests
{
    static readonly Vector3 P = new(512, 256, 0), Q = new(512, 320, 0);

    /// <summary>The hall's floor in two navmesh records that meet at x 512 and link over one edge there. The mod cuts the east record anew:
    /// its triangles are numbered otherwise, it links back to nothing, and the west record's link names a triangle it no longer has.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Cut, FixtureRef Guest, string East, int Source, int Target) TwoNavmeshes(string prefix, bool fromCellar = false)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var navs = m.Cell(hall).NavigationMeshes; navs.Clear();
        var east = m.NewKey();
        NavShape West() => NavShape.Grid(0, 0, 512, 512, 0, 64);
        NavShape East() => NavShape.Grid(512, 0, 1024, 512, 0, 64);
        int source = West().TriangleAt(P, Q), target = East().TriangleAt(P, Q);
        var west = West().LinkTo(P, Q, east, target);
        FixtureRef guest;
        var chair = s.Chairs(hall, 1, 860, 860, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(packs[0], "guest task");
        if (fromCellar)
        {
            var cellar = s.L(s.F.Room("Cellar"));
            m.Floor(cellar, 0, 0, 512, 512);
            var (hs, cs) = m.LoadDoors(hall, new Vector3(8, 384, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 384, 0),
                                       cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
            west.DoorAt(new Vector2(32, 384), hs.Key);
            m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cs.Key));
            guest = m.Actor(cellar, npc, new Vector3(256, 400, 0));
        }
        else guest = m.Actor(hall, npc, new Vector3(256, 256, 0));
        s.L(guest, "guest");
        m.Navmesh(hall, west);
        m.Navmesh(hall, East().LinkTo(P, Q, hall.Navmesh, source), east);
        var cut = s.F.Plugin("Cut");
        cut.Navmesh(hall, NavShape.Grid(640, 0, 1024, 512, 0, 64), east);
        return (s, hall, chair, cut, guest, east.ToString(), source, target);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_repair_names_the_restored_link_with_the_triangle_that_holds_it(bool fromCellar)
    {
        var (s, hall, chair, cut, _, east, source, target) = TwoNavmeshes(fromCellar ? "Rl2" : "Rl1", fromCellar);
        using var _s = s;
        var r = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, cut]))));
        var u = r.Uses.Single(x => x.Use.Target == chair.Key.ToString() && x.Use.OriginOrPackage is not null);
        Assert.Equal(AccessOutcomeKind.Lost, u.Outcome.Kind);
        var repair = Assert.Single(u.Repairs, x => x.Strength == RepairStrength.Proved);
        Assert.Equal([AccessConnections.NavmeshLink(hall.Navmesh.ToString(), east, target, source).Key],
                     repair.Restores.Where(x => x.Kind == AccessConnectionKind.NavmeshLink).Select(x => x.Key));
    }

    /// <summary>The hall's own navmesh is cut in two by the mod and the target lies behind a load door: the hall's edges are the repair's.</summary>
    [Fact]
    public void A_way_cut_before_a_load_door_saves_the_edges_restored_in_the_room_before_it()
    {
        var s = new Scene("Rl3");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var cellar = s.L(s.F.Room("Cellar"));
        m.Floor(cellar, 0, 0, 512, 512);
        var (hs, cs) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                   cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cs.Key));
        m.Cell(hall).NavigationMeshes.Clear();
        m.Navmesh(hall, s.HallNavWithDoor().DoorAt(new Vector2(992, 128), hs.Key));
        var chair = s.L(m.Place(cellar, s.F.Chair(), new Vector3(256, 440, 0), MathF.PI), "chair");
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(packs[0], "guest task"); s.L(m.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        var cut = s.F.Plugin("Cut");
        cut.Navmesh(hall, s.HallNavWithDoor((x, _) => x is > 512 and < 576).DoorAt(new Vector2(992, 128), hs.Key));
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, cut])).Uses.Single(x => x.Use.Target == chair.Key.ToString() && x.Use.OriginOrPackage is not null);
        Assert.Equal((AccessOutcomeKind.Lost, AccessStep.Start), (u.Outcome.Kind, u.Outcome.Step));
        var restores = Assert.Single(u.Repairs, x => x.Strength == RepairStrength.Proved).Restores;
        Assert.NotEmpty(restores);
        Assert.All(restores, x => Assert.Equal((AccessConnectionKind.NavmeshEdge, hall.Navmesh.ToString()), (x.Kind, x.Record)));
    }

    /// <summary>What the saved file gained: one kind of connection. A file from before it, or a repair with no such link, reads as before.</summary>
    [Fact]
    public void A_saved_link_reads_back_whole_and_a_file_without_one_reads_with_none()
    {
        var link = AccessConnections.NavmeshLink("0AAAAA:A.esm", "0BBBBB:B.esm", 7, 3);
        string json = AccessJson.Write(link);
        Assert.Contains("NavmeshLink", json, StringComparison.OrdinalIgnoreCase);
        var back = AccessJson.Read<AccessConnection>(json);
        Assert.Equal((link.Key, "3", "7", true), (back.Key, back.Transition.From, back.Transition.To, back.Transition.Directed));
        var unit = new RepairUnit(RepairUnitKind.NavmeshRecord, "0BBBBB:B.esm", "Cut.esp", UndoKind.NavmeshBackToBaseline, "navmesh");
        var older = AccessJson.Write(new AccessRepair("use", "ordinary", AccessStep.OnTheWay, [unit], RepairStrength.Proved, "m1", []));
        var node = System.Text.Json.Nodes.JsonNode.Parse(older)!.AsObject();
        foreach (var name in node.Select(x => x.Key).Where(k => k.Equals("restores", StringComparison.OrdinalIgnoreCase)).ToList()) node.Remove(name);
        Assert.Empty(AccessJson.Read<AccessRepair>(node.ToJsonString()).Restores);
    }
}
