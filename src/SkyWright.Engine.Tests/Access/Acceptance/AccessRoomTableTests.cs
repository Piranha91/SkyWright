using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 14 items 3 and 4: a room's uses are answered from one table per body, each start apart, with the answers the walk
// from every start gives. Every fixture run compares the two (Scene.Input sets AccessCheckInput.CompareWalks); here the table is
// compared with a plain search on random directed moves, and the counters say what a use still costs.

public class AccessRoomTableTests
{
    [Fact]
    public void Every_start_reaches_in_the_table_what_a_plain_search_reaches_on_random_one_way_moves()
    {
        int apart = 0, oneWay = 0;
        for (int seed = 1; seed <= 300; seed++)
        {
            var rnd = new Random(seed);
            int samples = rnd.Next(1, 40), strips = rnd.Next(0, 4), all = samples + strips, density = rnd.Next(0, 4);
            var moves = Enumerable.Range(0, all).Select(_ => Enumerable.Range(0, rnd.Next(0, density + 1)).Select(_ => rnd.Next(all)).Distinct().ToArray()).ToArray();
            var table = new AccessNpcRoomTable(samples, strips);
            var kept = new List<(int[] Starts, AccessNpcReach Reach)>();
            for (int q = 0; q < 6; q++)
            {
                var starts = Enumerable.Range(0, rnd.Next(0, 3)).Select(_ => rnd.Next(samples)).Distinct().ToArray();
                kept.Add((starts, table.From(starts, n => moves[n])));
            }
            // a reach taken early still answers after later starts grouped more ground
            foreach (var (starts, reach) in kept)
            {
                var want = Search(starts);
                Assert.True(want.SetEquals(reach) && Enumerable.Range(0, samples).All(k => reach.Contains(k) == want.Contains(k)) && reach.Count == want.Count,
                            $"seed {seed}: from {string.Join(",", starts)} the table reaches {string.Join(",", reach.Order())}, the search {string.Join(",", want.Order())}");
                var goal = Enumerable.Range(0, 2).Select(_ => rnd.Next(samples)).ToArray();
                var back = want.Where(k => Search([k]).Overlaps(goal.Where(want.Contains))).ToHashSet();
                Assert.True(back.SetEquals(table.LeadingTo(reach, goal)), $"seed {seed}: the ground leading to {string.Join(",", goal)} differs");
                oneWay += want.Count(k => !starts.All(s => Search([k]).Contains(s)));
            }
            apart += kept.Count(a => kept.Any(b => a.Starts.Length > 0 && b.Starts.Length > 0 && !a.Reach.ToHashSet().SetEquals(b.Reach)));
            Assert.Equal(table.SamplesGrouped, Enumerable.Range(0, samples).Count(k => table.PieceOf(k) >= 0));

            HashSet<int> Search(IEnumerable<int> from)
            {
                var seen = from.ToHashSet(); var next = new Queue<int>(seen);
                while (next.TryDequeue(out var n)) foreach (var m in moves[n]) if (seen.Add(m)) next.Enqueue(m);
                seen.RemoveWhere(n => n >= samples);
                return seen;
            }
        }
        Assert.True(apart > 200 && oneWay > 200, $"the cases hold {apart} starts that differ and {oneWay} one-way pairs");
    }

    /// <summary>The hall with four chairs, two guests on either side of a wall a plugin builds, and a crate.</summary>
    static (Scene S, FixturePlugin Mod) Hall(string prefix, bool wall = true)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 4, 300, 960, 440);
        s.Focus(chairs);
        AccessSavedMovesTests.Guest(s, hall, "GuestA", new Vector3(200, 256, 0), chairs[0]);
        AccessSavedMovesTests.Guest(s, hall, "GuestB", new Vector3(900, 256, 0), chairs[0]);
        var mod = s.F.Plugin("Mod");
        if (wall) s.L(mod.Wall(hall, new Vector2(600, 0), new Vector2(600, 512)), "wall");
        s.L(mod.Solid(hall, new Vector3(420, 200, 0), new Vector3(40, 40, 100)), "crate");
        return (s, mod);
    }

    [Theory]
    [InlineData("test-measured.json")]
    [InlineData("test-diagnostic-solids.json")]
    public void Two_NPCs_of_one_room_on_either_side_of_a_wall_each_keep_their_own_answer(string calibration)
    {
        var (s, mod) = Hall("Rt1" + calibration[5]);
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], testFile: calibration));
        var chair = r.Uses.Where(u => u.Use.OriginOrPackage is not null).Select(u => (s.Sub(u.Use.ActorOrClass), u.Outcome.Kind)).ToList();
        Assert.Equal(2, chair.Count);
        Assert.Single(chair, c => c.Kind == AccessOutcomeKind.Lost);
        Assert.Single(chair, c => c.Kind == AccessOutcomeKind.Accessible);
    }

    [Fact]
    public void No_use_searches_every_sample_and_each_start_is_found_once()
    {
        var (s, mod) = Hall("Rt2");
        using var _s = s;
        var tables = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])).SearchWork.Tables;
        Assert.NotEmpty(tables);
        Assert.All(tables, t => Assert.True(t.SampleScans == 0, $"{t.Setup} {t.Pass}: {t.SampleScans} searches over every sample"));
        var combined = tables.Where(t => t.Setup == AccessArms.Combined).ToList();
        Assert.All(combined, t => Assert.InRange(t.Starts, 1, 12));
        Assert.Contains(combined, t => t.Pieces > 1 && t.Moves > 0 && t.BodyTests > 0);
    }

    [Fact]
    public void Rooms_are_let_go_after_their_last_use_and_none_is_read_again()
    {
        var s = new Scene("Rt3");
        using var _s = s;
        var mod = s.F.Plugin("Mod");
        var chairs = Enumerable.Range(0, 3).Select(i =>
        {
            var room = RealShapes.Plain(s, "Room" + i);
            s.L(mod.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate" + i);
            s.L(s.F.Master.Actor(room, s.F.Npc("Guest" + i).Npc, new Vector3(96, 72, 0)), "guest" + i);
            // two chairs in each room, so a room let go too early is read again for its second
            return new[] { 72f, 200f }.Select((y, k) => s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, y, 0), MathF.PI), $"chair{i}{k}"));
        }).SelectMany(x => x).ToArray();
        s.Focus(chairs);
        var work = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])).SearchWork;
        Assert.Equal(0, work.RoomsReadAgain);
        Assert.True(work.Tables.Count(t => t.BytesReleased > 0) >= 2, string.Join("\n", work.Tables));
    }

    [Fact]
    public void A_room_read_early_through_a_door_is_kept_for_its_own_uses()
    {
        // the hall is judged first and its guest walks there from the home through a door, so the home is read for the hall's use;
        // the home's own chair, which anyone may use, comes after
        var s = new Scene("Rt4");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 512).DoorAt(new Vector2(32, 256), d.Here.Key));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, new Vector3(400, 256, 0), chair);
        var own = s.L(m.Place(home, s.F.Chair(), new Vector3(296, 400, 0), MathF.PI), "home chair");
        s.Focus(chair, own);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(500, 100, 0), new Vector3(16, 16, 16)), "crate");
        s.L(mod.Solid(home, new Vector3(200, 100, 0), new Vector3(16, 16, 16)), "box");
        var run = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]));
        var cells = run.Uses.Where(u => s.InFocus(u.Use.Target)).Select(u => u.Cell).Distinct().ToList();
        Assert.Equal([hall.Cell.ToString(), home.Cell.ToString()], cells);
        Assert.Equal(0, run.SearchWork.RoomsReadAgain);
        Assert.Contains(run.SearchWork.Tables, t => t.Cell == hall.Cell.ToString() && t.BytesReleased > 0);
    }

    [Fact]
    public void Counting_the_input_shares_builds_no_further_walking_ground()
    {
        // room 000A98 outgrew 6 GB while its shares were counted: the count built both setups' ground once more, for a body no use
        // was measured with. Here the wall makes the check walk the earlier
        // setup too, and what the rooms hold when they are let go is the same with the count and without it
        long Held(string prefix, bool shares)
        {
            var s = new Scene(prefix);
            using var _s = s;
            var hall = s.BuildHall();
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
            s.Focus(chair);
            AccessSavedMovesTests.Guest(s, hall, "Guest", new Vector3(200, 256, 0), chair);
            var mod = s.F.Plugin("Mod"); s.L(mod.Wall(hall, new Vector2(600, 0), new Vector2(600, 512)), "wall");
            var work = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]), new NpcAccessOptions { InputShares = shares }).SearchWork;
            Assert.Equal(shares, work.Shares.Any(x => x.Cell == hall.Cell.ToString()));
            return work.Tables.Where(t => t.Cell == hall.Cell.ToString()).Sum(t => t.Samples + t.Starts + t.BytesReleased);
        }
        Assert.Equal(Held("Rs8", false), Held("Rs9", true));
    }

    static AccessInputShare Share(string prefix, Action<Scene, FixturePlugin, FixtureRoom> change)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var mod = s.F.Plugin("Mod");
        change(s, mod, hall);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]), new NpcAccessOptions { InputShares = true });
        return Assert.Single(r.SearchWork.Shares, x => x.Cell == hall.Cell.ToString());
    }

    /// <summary>A 64 x 64 plate 100 u over the floor cut into 2 x <paramref name="n"/> triangles.</summary>
    static FixtureMesh Plate(int n)
    {
        var tris = new List<FixtureTriangle>();
        for (int i = 0; i < n; i++)
        {
            float a = -32 + 64f * i / n, b = -32 + 64f * (i + 1) / n;
            tris.Add(new(new(a, -32, 100), new(b, -32, 100), new(b, 32, 100), AccessFixture.Static));
            tris.Add(new(new(a, -32, 100), new(b, 32, 100), new(a, 32, 100), AccessFixture.Static));
        }
        return new FixtureMesh([], []) { Triangles = tris };
    }

    [Fact]
    public void The_share_counts_the_samples_round_a_changed_object_and_not_those_of_a_surface_cut_otherwise()
    {
        var added = Share("Rs1", (s, mod, hall) => mod.Solid(hall, new Vector3(300, 200, 0), new Vector3(64, 64, 100)));
        // the crate is 64 across and a body's surroundings reach a body's width and one step on: nothing beyond 64 u of it differs
        Assert.True(added.SameRaster && added.Surface > 16 && added.Differ == added.Surface && added.Share < 0.05, added.ToString());

        var recut = Share("Rs2", (s, mod, hall) =>
        {
            var plate = s.L(s.F.Master.Place(hall, s.F.StaticOf("Plate", Plate(1)), new Vector3(300, 200, 0)), "plate");
            mod.Rebase(plate, s.F.StaticOf("PlateCut", Plate(4)));
        });
        Assert.True(recut.SameRaster && recut.Samples > 100 && recut.Differ == 0, recut.ToString());
    }
}
