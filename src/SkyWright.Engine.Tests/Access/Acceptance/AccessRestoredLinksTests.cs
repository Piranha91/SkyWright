using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Two navmeshes of one room that a mod parts from each other, and the saved form of the links a repair restores.</summary>
public class AccessRestoredLinksTests
{
    static readonly Vector3 P = new(512, 256, 0), Q = new(512, 320, 0);

    /// <summary>The hall's floor in two navmesh records that meet at x 512 and link over one edge there. The mod edits both:
    /// neither links to the other any more, and the east one, its triangles numbered otherwise, has no ground by the chair.</summary>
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
        var west = West().LinkTo(P, Q, east, target); var apart = West();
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
            west.DoorAt(new Vector2(32, 384), hs.Key); apart.DoorAt(new Vector2(32, 384), hs.Key);
            m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cs.Key));
            guest = m.Actor(cellar, npc, new Vector3(256, 400, 0));
        }
        else guest = m.Actor(hall, npc, new Vector3(256, 256, 0));
        s.L(guest, "guest");
        m.Navmesh(hall, west);
        m.Navmesh(hall, East().LinkTo(P, Q, hall.Navmesh, source), east);
        var cut = s.F.Plugin("Cut");
        cut.Navmesh(hall, NavShape.Grid(576, 0, 1024, 512, 0, 64, (x, y) => x > 704 && y > 128), east);
        cut.Navmesh(hall, apart);
        return (s, hall, chair, cut, guest, east.ToString(), source, target);
    }

    /// <summary>With one of the two put back alone the records no longer fit each other, so that room cannot be read: nothing shows that both are needed, and the pair is told of as having worked together.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_linked_navmeshes_that_open_the_way_only_when_both_are_put_back_worked_together_and_are_not_proved(bool fromCellar)
    {
        var (s, hall, chair, cut, _, east, _, _) = TwoNavmeshes(fromCellar ? "Rl2" : "Rl1", fromCellar);
        using var _s = s;
        var r = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, cut]))));
        var u = r.Uses.Single(x => x.Use.Target == chair.Key.ToString());
        Assert.Equal(AccessOutcomeKind.Lost, u.Outcome.Kind);
        Assert.Empty(u.Repairs);
        Assert.Equal(new[] { hall.Navmesh.ToString(), east }.Order(StringComparer.Ordinal), Assert.Single(u.WorkedTogether).Units.Select(x => x.FormKey).Order(StringComparer.Ordinal));
        Assert.Equal(2, u.Search!.UntestedUndos.Count);   // each alone, with why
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
