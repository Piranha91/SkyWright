using System.Numerics;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The one landing taken for both bodies where a door comes out on no footing (<see cref="AccessNpcGround.AssumedLanding"/>): the ground nearest to the
/// place that the generous body stands on, and how much of it the strict body stands on. The strict body need be tried no farther out than that ground lies.</summary>
public sealed class AccessAssumedLandingTests
{
    const float Crate = 64;

    /// <summary>A crate on the floor of a wide room. "under beams": beams over the ground round it, high enough for the generous body alone.
    /// "all under beams": over all the ground.</summary>
    static AccessNpcGround Ground(Scene s, string over)
    {
        var (m, at) = (s.F.Master, new Vector2(256, 256));
        var room = s.L(s.F.Room("Hall"));
        m.Floor(room, 0, 0, 1024, 512);
        m.Navmesh(room, NavShape.Grid(0, 0, 1024, 512, 0));
        m.Solid(room, new Vector3(at, Crate / 2), new Vector3(Crate, Crate, Crate));
        // four beams that leave the crate free, so none of them stands on the place itself
        void Beam(float x0, float y0, float x1, float y1) => m.Solid(room, new Vector3((x0 + x1) / 2, (y0 + y1) / 2, Crate * 1.5f), new Vector3(x1 - x0, y1 - y0, Crate));
        if (over != "free")
        {
            var (x0, y0, x1, y1) = over == "all under beams" ? (-64f, -64f, 1088f, 576f) : (128f, 128f, 384f, 384f);
            Beam(x0, y0, at.X - Crate / 2, y1); Beam(at.X + Crate / 2, y0, x1, y1);
            Beam(at.X - Crate / 2, y0, at.X + Crate / 2, at.Y - Crate / 2); Beam(at.X - Crate / 2, at.Y + Crate / 2, at.X + Crate / 2, y1);
        }
        return RealShapes.Ground(s, room);
    }

    /// <summary>The strict body is tried at no more places than the generous body's ground has within its distance, however wide the room is, and the landing is what
    /// it is with every place of the room tried.</summary>
    [Theory]
    [InlineData("free")]
    [InlineData("under beams")]
    [InlineData("all under beams")]
    public void The_strict_body_is_tried_no_farther_than_the_ground_the_landing_is(string over)
    {
        foreach (var at in new[] { new Vector3(256, 256, 0), new Vector3(248, 264, 0), new Vector3(256, 260, 4) })
        {
            using var s = new Scene("Al1");
            var whole = Ground(s, over);
            var (generous, strict) = (whole.NearestStanding(at, AccessPass.Generous), whole.NearestStanding(at, AccessPass.Strict));
            Assert.NotEmpty(generous);
            Assert.Equal(over == "all under beams", strict.Count == 0);
            Assert.Equal(over == "free", generous.Intersect(strict).Any());
            float far = generous.Max(k => Vector3.Distance(whole.Samples[k].P, at));
            int within = whole.Samples.Count(x => Vector3.Distance(x.P, at) <= far);
            Assert.True(within * 4 < whole.Samples.Count, $"{within} of {whole.Samples.Count} places lie that near: the room is too small for this test");

            using var s2 = new Scene("Al1");
            var g = Ground(s2, over);
            foreach (var pass in new[] { AccessPass.Generous, AccessPass.Strict, AccessPass.Strict })
            {
                var (ground, agreed) = g.AssumedLanding(at, pass);
                Assert.Equal(pass == AccessPass.Strict ? generous.Intersect(strict) : generous, ground);
                Assert.Equal(over == "free", agreed);
            }
            Assert.True(g.LandingPlacesTried > 0, "the strict body was tried nowhere");
            Assert.True(g.LandingPlacesTried <= within, $"the strict body was tried at {g.LandingPlacesTried} places; {within} lie as near as the ground");
            // what the landing looked up is not taken for the strict body's nearest ground
            Assert.Equal(strict, g.NearestStanding(at, AccessPass.Strict));
        }
    }

    /// <summary>The search itself, over places a body stands on or not: stopped at the farthest candidate it keeps the same candidates as the whole search. A nearer place that is
    /// no candidate shuts out candidates more than a raster step past it; none, one at the very edge of the step, and places equally far count as in the whole search.</summary>
    [Theory]
    [InlineData("a nearer place that is no candidate", "1:40 2:60 3:70", "2 3", "1 2 3", "")]
    [InlineData("a nearer place within the step", "1:50 2:60 3:70", "2 3", "1 2 3", "2")]
    [InlineData("none stands", "1:40 2:60 3:70", "1 2", "", "")]
    [InlineData("only one past the candidates stands", "1:40 2:50 3:70", "1 2", "3", "")]
    [InlineData("one at the edge of the step", "1:40 2:56 3:57", "1 2 3", "1 2 3", "1 2")]
    [InlineData("equally far", "1:40 2:40 3:40", "1 2", "2 3", "2")]
    [InlineData("no candidate", "1:40 2:41", "", "1 2", "")]
    public void Stopped_at_the_farthest_candidate_the_search_keeps_the_same_ones(string _, string places, string candidates, string stands, string kept)
    {
        var order = places.Split(' ').Select(x => x.Split(':')).Select(x => (K: int.Parse(x[0]), D: float.Parse(x[1]))).ToList();
        HashSet<int> Set(string s) => [.. s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
        var (of, on, want) = (Set(candidates), Set(stands), Set(kept).Order());
        float far = order.Where(x => of.Contains(x.K)).Select(x => x.D).DefaultIfEmpty(float.NegativeInfinity).Max();
        var asked = new List<int>();
        Assert.Equal(want, AccessNpcGround.NearestOf(order, on.Contains, float.PositiveInfinity).Where(of.Contains));
        Assert.Equal(want, AccessNpcGround.NearestOf(order, k => { asked.Add(k); return on.Contains(k); }, far).Where(of.Contains));
        Assert.All(asked, k => Assert.True(order.Single(x => x.K == k).D <= far, $"{k} lies past the farthest candidate"));
    }

    /// <summary>Where the generous body stands nowhere there is no such ground, and nothing is tried for the strict body, with the room table or without.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nothing_is_tried_for_the_strict_body_where_there_is_no_ground_at_all(bool table)
    {
        using var s = new Scene("Al2");
        var room = s.L(s.F.Room("Hall"));
        // a strip one place wide, with the side of a box along the middle of it, higher than a body steps up (64 in the test calibration):
        // inside a box a body meets no side, so a box over the strip would stop none
        s.F.Master.Floor(room, 0, 0, 16, 64);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 16, 64, 0, cell: 16));
        s.F.Master.Solid(room, new Vector3(40, 32, 0), new Vector3(64, 128, 2 * Crate));
        var scene = new FixtureSceneSource(s, [s.F.Master], []).Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!;
        var g = new AccessNpcGround(scene, Scene.Calibration(Cal.Test)) { Table = table };
        var at = new Vector3(8, 32, 0);
        Assert.NotEmpty(g.Samples);
        string Met(Vector3 p) => $"at {p} the generous body meets [{string.Join("; ", g.RunsAt(p, AccessPass.Generous).Select(r => $"{r.Underside}..{r.Top} stops {r.Stops} named {r.Named.Count}"))}]";
        Assert.All(g.Samples, x => Assert.True(g.RunsAt(x.P, AccessPass.Generous).Any(r => r.Underside <= x.P.Z && r.Top > x.P.Z + Crate), $"the premise fails, no side from the feet to above the step: {Met(x.P)}"));
        Assert.All(g.Samples, x => Assert.True(g.StoppersAt(x.P, AccessPass.Generous).Any(), $"the premise fails, nothing stops it: {Met(x.P)}"));
        Assert.True(g.NearestStanding(at, AccessPass.Generous).Count == 0, "the premise fails: the generous body stands somewhere in this room");
        long before = g.Work.Values.Sum(w => w.BodyTests);
        Assert.True(before > 0, "no body test was counted at all");
        var (ground, agreed) = g.AssumedLanding(at, AccessPass.Generous);
        Assert.Empty(ground); Assert.True(agreed);
        Assert.True(g.LandingPlacesTried == 0, $"the strict body was tried at {g.LandingPlacesTried} places where there is no ground to come to");
        Assert.Equal(before, g.Work.Values.Sum(w => w.BodyTests));
    }

    /// <summary>What stands on the landing itself is the same for both bodies: with the room table it is looked for once, however often the landing is asked for.</summary>
    [Theory]
    [InlineData("free")]
    [InlineData("under beams")]
    [InlineData("all under beams")]
    public void What_stands_on_the_landing_is_looked_for_once(string over)
    {
        using var s = new Scene("Al3");
        var g = Ground(s, over);
        var at = new Vector3(256, 256, 0);
        Assert.NotEmpty(g.StandingAt(at, [.. g.StartPlaces(at).Select(k => g.Samples[k].P)]));
        foreach (var pass in new[] { AccessPass.Generous, AccessPass.Strict, AccessPass.Generous }) Assert.NotNull(g.AssumedLanding(at, pass).Ground);
        Assert.True(g.PlacesLookedAbove == 1, $"what stands on the landing was looked for {g.PlacesLookedAbove} times");
    }
}
