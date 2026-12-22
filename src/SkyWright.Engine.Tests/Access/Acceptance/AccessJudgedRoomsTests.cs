using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a: the rooms a real run judges (HarnessShared.AccessJudgedRooms): the rooms the scan measured, every room behind
// their load doors up to the check's own door depth in any arm, and a named actor's own room for a use in a listed room.

public class AccessJudgedRoomsTests
{
    static AccessOrderRead Walk(Scene s, params FixturePlugin[] order)
    {
        var mods = order.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        s.Opened.Add(new Closer(mods));
        return AccessOrderRead.Walk(mods, order.Select(p => p.FileName).ToList());
    }

    sealed class Closer(IEnumerable<ISkyrimModGetter> mods) : IDisposable
    {
        public void Dispose() { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    [Fact]
    public void Rooms_behind_doors_are_listed_up_to_the_checks_door_depth_in_either_arm_with_a_named_actors_room()
    {
        var s = new Scene("Jr1");
        using var _s = s;
        var m = s.F.Master;
        var r = "ABCDEFGHX".ToDictionary(c => c, c => s.F.Room(c.ToString()));
        foreach (var (x, y) in new[] { ('A', 'B'), ('B', 'C'), ('C', 'D'), ('D', 'E'), ('E', 'F') })
            m.LoadDoors(r[x], new(100, 0, 0), 0, new(100, 64, 0), r[y], new(200, 0, 0), 0, new(200, 64, 0));
        var later = s.F.Plugin("Later");
        later.LoadDoors(r['A'], new(300, 0, 0), 0, new(300, 64, 0), r['G'], new(300, 0, 0), 0, new(300, 64, 0));
        var chair = m.Place(r['A'], s.F.Chair(), new(400, 400, 0));
        var (npc, _) = s.F.Npc("Sitter", chair);
        m.Actor(r['H'], npc, new(50, 50, 0));
        m.Place(r['X'], s.F.Chair("ChairX"), new(10, 10, 0));

        var res = AccessJudgedRooms.Build([r['A'].EditorId, "NoSuchRoom"], Walk(s, m, later), [Walk(s, m)], AccessLimits.Default.DoorFollowDepth);

        var by = res.Rooms.ToDictionary(x => x.EditorId!);
        Assert.Equal(["Jr1A", "Jr1B", "Jr1C", "Jr1D", "Jr1E", "Jr1G", "Jr1H"], by.Keys.Order().ToList());
        Assert.Equal(["NoSuchRoom"], res.NotInterior);
        Assert.Equal((AccessJudgedRooms.Measured, 0), (by["Jr1A"].Reason, by["Jr1A"].Depth));
        Assert.Equal((AccessJudgedRooms.BehindDoor, 1, "Jr1A"), (by["Jr1B"].Reason, by["Jr1B"].Depth, by["Jr1B"].Via));
        Assert.Equal((AccessJudgedRooms.BehindDoor, 1), (by["Jr1G"].Reason, by["Jr1G"].Depth));   // a door the candidate arm alone has
        Assert.Equal(4, by["Jr1E"].Depth);
        Assert.Equal("Jr1D", by["Jr1E"].Via);
        Assert.False(by.ContainsKey("Jr1F"));                                                       // five doors away
        Assert.Equal((AccessJudgedRooms.ActorRoom, "Jr1A"), (by["Jr1H"].Reason, by["Jr1H"].Via));
        Assert.False(by.ContainsKey("Jr1X"));
        Assert.Equal(["Jr1A", "Jr1C"], by["Jr1B"].Neighbours.Order().ToList());
        Assert.Equal(["Jr1D", "Jr1F"], by["Jr1E"].Neighbours.Order().ToList());   // a neighbour past the depth is named, not listed
        Assert.True(by["Jr1A"].NpcUses >= 1);
        Assert.Equal(["Jr1A", "Jr1B", "Jr1G", "Jr1C", "Jr1D", "Jr1E", "Jr1H"], res.Rooms.Select(x => x.EditorId!).ToList());

        // the list file round-trips to the rooms' form keys
        string file = Path.Combine(s.Order.Folder, "rooms.tsv");
        File.WriteAllText(file, AccessJudgedRooms.Tsv(res));
        Assert.Equal(res.Rooms.Select(x => x.Cell).ToList(), AccessJudgedRooms.ReadList(file));
    }

    [Fact]
    public void A_name_two_rooms_carry_lists_both_rooms_each_by_its_own_form_key_and_says_so()
    {
        // review of 88e87793: a room asked for by an editor id that two cells carry was judged for one and dropped for the
        // other. Each twin has its own neighbour, so a mix-up shows; a third room whose editor id only begins with the name
        // (as the lab's ...UtilityCell and ...UtilityCellDUPLICATE001) is not taken
        var s = new Scene("Jr2");
        using var _s = s;
        var m = s.F.Master;
        var twin1 = s.F.Room("Twin"); var twin2 = s.F.Room("Twin"); var dup = s.F.Room("TwinDUPLICATE001");
        var n1 = s.F.Room("N1"); var n2 = s.F.Room("N2"); var n3 = s.F.Room("N3");
        foreach (var (x, y) in new[] { (twin1, n1), (twin2, n2), (dup, n3) })
            m.LoadDoors(x, new(100, 0, 0), 0, new(100, 64, 0), y, new(200, 0, 0), 0, new(200, 64, 0));
        Assert.Equal(twin1.EditorId, twin2.EditorId);

        var res = AccessJudgedRooms.Build([twin1.EditorId], Walk(s, m), [], AccessLimits.Default.DoorFollowDepth);

        var by = res.Rooms.ToDictionary(x => x.Cell);
        Assert.Equal(new[] { twin1, twin2, n1, n2 }.Select(r => r.Cell.ToString()).Order().ToList(), by.Keys.Order().ToList());
        Assert.Equal((AccessJudgedRooms.Measured, AccessJudgedRooms.Measured), (by[twin1.Cell.ToString()].Reason, by[twin2.Cell.ToString()].Reason));
        Assert.Equal(twin1.Cell.ToString(), by[n1.Cell.ToString()].ViaCell);
        Assert.Equal(twin2.Cell.ToString(), by[n2.Cell.ToString()].ViaCell);
        Assert.Equal([n1.Cell.ToString()], by[twin1.Cell.ToString()].NeighbourCells);
        Assert.Equal([n2.Cell.ToString()], by[twin2.Cell.ToString()].NeighbourCells);
        var shared = Assert.Single(res.SharedNames!);
        Assert.Equal(twin1.EditorId, shared.Name);
        Assert.Equal(new[] { twin1, twin2 }.Select(r => r.Cell.ToString()).Order().ToList(), shared.Cells.Order().ToList());
        // the list file names each twin by its own form key
        string file = Path.Combine(s.Order.Folder, "rooms.tsv");
        File.WriteAllText(file, AccessJudgedRooms.Tsv(res));
        Assert.Equal(res.Rooms.Select(x => x.Cell).ToList(), AccessJudgedRooms.ReadList(file));
        Assert.Contains($"# {twin1.EditorId} names 2 rooms", File.ReadAllText(file));
    }
}
