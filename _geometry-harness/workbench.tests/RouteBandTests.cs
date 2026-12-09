using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 45: the test path is drawn as wide as the check's own walker; C5: what is in its way is the check's own answer
/// for the row (its object, and the stretch where the check found the path closed), never a rule of the app's.</summary>
[Trait("tier", "unit")]
public sealed class RouteBandTests
{
    static readonly IReadOnlyList<Vector3> Path = [new(0, 0, 100), new(400, 0, 100), new(400, 400, 100)];   // east, then north

    static Vector3 Sky(float[] f, int i) => new(f[6 * i], -f[6 * i + 2], f[6 * i + 1]);

    [Fact]
    public void TheBandIsTheChecksWalkerWideAndLiesOnThePath()
    {
        Assert.Equal(2 * RouteConnectivity.DefaultCapsuleRadius, RouteBand.Width);
        var f = RouteBand.Band(Path).ToArray();
        Assert.Equal(4, f.Length / 18);                                    // two pieces, two triangles each
        var pts = Enumerable.Range(0, f.Length / 6).Select(i => Sky(f, i)).ToList();
        Assert.All(pts, p => Assert.Equal(100 + RouteBand.Lift, p.Z, 3));
        Assert.All(Enumerable.Range(0, f.Length / 6), i => Assert.True(f[6 * i + 4] > 0.99f));   // facing up
        // across the first piece, at its start, the band runs from y = -22 to y = +22
        var atStart = pts.Where(p => MathF.Abs(p.X) < 0.01f).Select(p => p.Y).ToList();
        Assert.Equal(-RouteBand.Width / 2, atStart.Min(), 3);
        Assert.Equal(RouteBand.Width / 2, atStart.Max(), 3);
        // the bend is mitred: its outer corner sits half a width out on both axes, so the pieces meet without a gap
        Assert.Contains(pts, p => MathF.Abs(p.X - (400 + RouteBand.Width / 2)) < 0.01f && MathF.Abs(p.Y + RouteBand.Width / 2) < 0.01f);
    }

    /// <summary>C5: what is in the path's way is the check's answer for the row, its own object, never a second rule of the
    /// app's. A post across the path that is not the row's object is not tinted; the row's object is, every triangle of it,
    /// though it stands far off the path (the check, not the view, decides it).</summary>
    [Fact]
    public void OnlyTheRowsOwnObjectIsInTheWay()
    {
        var across = Boxes.Box(0xB01, new Vec3(200, 0, 100 + 70), new Vector3(10, 60, 40));          // a post across the path
        var rowObject = Boxes.Box(0xB02, new Vec3(200, 300, 100 + 70), new Vector3(10, 10, 40));     // the row's object, off the path
        var shapes = new[] { across, rowObject }.SelectMany(b => b.Shapes).Append(Boxes.Terrain(100)).ToList();
        var tris = RouteBand.Blocker(rowObject.Ref.RefKey, shapes);
        Assert.Equal(rowObject.Shapes.Sum(s => s.Tris.Length / 3) * 18, tris.Count);
        var pts = Enumerable.Range(0, tris.Count / 6).Select(i => Sky(tris.ToArray(), i)).ToList();
        Assert.All(pts, p => Assert.InRange(p.Y, 289.9f, 310.1f));                                   // all of them the row's object's
        Assert.Empty(RouteBand.Blocker(new Mutagen.Bethesda.Plugins.FormKey(across.Ref.RefKey.ModKey, 0xB99), shapes));   // not drawn: nothing
    }

    /// <summary>C5: the place the check found the path closed is the row's own stretch, laid on the band (lifted over it); one
    /// too short to see is drawn <see cref="RouteBand.ClosedAtLeast"/> long about its middle; a row with none marks nothing.</summary>
    [Fact]
    public void TheClosedPlaceIsTheChecksOwnStretch()
    {
        var f = RouteBand.Closed([new(100, 0, 100), new(130, 0, 100), new(160, 0, 100)]).ToArray();
        var pts = Enumerable.Range(0, f.Length / 6).Select(i => Sky(f, i)).ToList();
        Assert.Equal(4, f.Length / 18);
        Assert.Equal(100f, pts.Min(p => p.X), 3);
        Assert.Equal(160f, pts.Max(p => p.X), 3);
        Assert.All(pts, p => Assert.Equal(100 + 2 * RouteBand.Lift, p.Z, 3));
        Assert.Equal(RouteBand.Width / 2, pts.Max(p => p.Y), 3);
        var one = RouteBand.Closed([new(200, 50, 100), new(200, 50, 100)]).ToArray();               // the sweep met it at one sample
        var onePts = Enumerable.Range(0, one.Length / 6).Select(i => Sky(one, i)).ToList();
        Assert.Equal(RouteBand.ClosedAtLeast, onePts.Max(p => p.X) - onePts.Min(p => p.X), 3);
        Assert.Equal(200f, (onePts.Max(p => p.X) + onePts.Min(p => p.X)) / 2, 3);
        Assert.Empty(RouteBand.Closed(null));
    }

    /// <summary>C5: the app reads the place from the row the check wrote (route-cut's Closed) and carries it with the route.</summary>
    [Fact]
    public void TheRowsClosedPlaceIsRead()
    {
        var dir = Directory.CreateTempSubdirectory("wb-closed-").FullName;
        try
        {
            var path = System.IO.Path.Combine(dir, "route-cut.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                Probe = "blockprobe", Schema = "route-cut-rows/1",
                Rows = new object[]
                {
                    new { Verdict = "Blocked", FormKey = "000811:Mod.esp", Cell = "ModCell", Mesh = "m.nif", By = new[] { "Mod.esp" }, Touched = 3, Navcut = false, Why = "w",
                          Route = new[] { new[] { 0, 0, 100 }, new[] { 400, 0, 100 } }, Closed = new[] { new[] { 180, 0, 100 }, new[] { 220, 0, 101 } } },
                    new { Verdict = "Blocked", FormKey = "000812:Mod.esp", Cell = "ModCell", Mesh = "m.nif", By = new[] { "Mod.esp" }, Touched = 3, Navcut = false, Why = "w",
                          Route = new[] { new[] { 0, 0, 100 }, new[] { 400, 0, 100 } } },
                },
            }));
            var rows = FindingReaders.Read("geometry.route-cut", path, _ => null).Where(r => r.RefKey is not null).ToDictionary(r => r.RefKey!);
            Assert.Equal([new Vector3(180, 0, 100), new Vector3(220, 0, 101)], rows["000811:Mod.esp"].RouteClosed);
            Assert.Null(rows["000812:Mod.esp"].RouteClosed);
        }
        finally { Directory.Delete(dir, true); }
    }
}
