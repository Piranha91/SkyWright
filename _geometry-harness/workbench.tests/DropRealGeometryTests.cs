using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 51, strict, on real geometry (C4): the shapes the run copy's scene drew around the tilted scaffold 259CA7,
/// as the app's state tools dumped them (<c>dump_shapes</c>), trimmed to what the three placements below can reach and kept as
/// a fixture (fixtures/drop/scene-259CA7.json.gz). Each answer is asserted exactly: the sentence, and the landing to the
/// hundredth.</summary>
[Trait("tier", "unit")]
public sealed class DropRealGeometryTests
{
    const string Scaffold = "259CA7:SurWR.esp";

    sealed record Scene(string Subject, List<PickShape> Shapes);

    static readonly Lazy<Scene> Fixture = new(Load);

    static Scene Load()
    {
        using var gz = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "drop", "scene-259CA7.json.gz")), CompressionMode.Decompress);
        return Load(gz);
    }

    static Scene Load(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var refs = new Dictionary<string, SceneRef>();
        var shapes = new List<PickShape>();
        foreach (var e in doc.RootElement.GetProperty("shapes").EnumerateArray())
        {
            var f = e.GetProperty("verts").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var verts = Enumerable.Range(0, f.Length / 3).Select(i => TexturedScene.YUp(new Vector3(f[3 * i], f[3 * i + 1], f[3 * i + 2]))).ToArray();   // stored in Skyrim space
            var tris = e.GetProperty("tris").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            var mesh = new GlMesh { IsHiddenByHost = !e.GetProperty("drawn").GetBoolean() };
            PickShape s;
            if (e.GetProperty("kind").GetString() == "terrain")
                s = new PickShape { Kind = PickKind.Terrain, Verts = verts, Tris = tris, Mesh = mesh };
            else
            {
                var key = e.GetProperty("key").GetString()!;
                if (!refs.TryGetValue(key, out var r))
                    refs[key] = r = new SceneRef("meshes\\dump.nif", new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, false, RefKey: FormKey.Factory(key),
                                                 BaseEditorId: e.GetProperty("name").GetString());
                s = new PickShape { Kind = PickKind.Ref, Verts = verts, Tris = tris, Ref = r, Mesh = mesh };
            }
            s.ComputeBounds();
            shapes.Add(s);
        }
        return new Scene(doc.RootElement.GetProperty("subject").GetString()!, shapes);
    }

    /// <summary>The scene with the scaffold's shapes moved by a staged move of <paramref name="d"/> (east, north, up).</summary>
    static (List<PickShape> All, List<PickShape> Own) Moved(Scene sc, Vector3 d)
    {
        var dy = TexturedScene.YUp(d);
        var own = sc.Shapes.Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == Scaffold)
                           .Select(s => { var m = new PickShape { Kind = s.Kind, Verts = s.Verts.Select(v => v + dy).ToArray(), Tris = s.Tris, Ref = s.Ref, Mesh = s.Mesh }; m.ComputeBounds(); return m; }).ToList();
        return (sc.Shapes.Where(s => !(s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == Scaffold)).Concat(own).ToList(), own);
    }

    static CaptureViews.DropAnswer DropAt(Vector3 d) => DropAt(Fixture.Value, d);

    /// <summary>The scene with the scaffold lowered by <paramref name="down"/> from <paramref name="d"/>: what the contact read
    /// says it crosses there. This shares no code with the drop's casts (R56).</summary>
    static HashSet<string> CrossingAt(Vector3 d, float down)
    {
        var (all, own) = Moved(Fixture.Value, d - new Vector3(0, 0, down));
        return CaptureViews.Contacts(WorkbenchHost.DropScene(all, own, terrainShown: true), Scaffold).Crossing;
    }

    /// <summary>R56, an oracle that is not the casts: Drop's own answer at each landing is put to the contact read's crossing
    /// test, which says the scaffold crosses nothing a twentieth of a unit short of that answer, and crosses the object it
    /// landed on a quarter unit past it.</summary>
    [Theory]
    [InlineData(191f, 12f, 237f, 175.73, "0013D2:Update.esm")]
    [InlineData(161.86f, -113.25f, 489.23f, 449.66, "00AB48:SurWR.esp")]
    public void TheLandingIsWhereTheContactReadsOwnCrossingBegins(float e, float n, float up, double distance, string onto)
    {
        var d = new Vector3(e, n, up);
        var answer = DropAt(d);
        Assert.Null(answer.Refusal);
        Assert.Equal(onto, answer.Onto);
        Assert.Equal(distance, answer.Distance!.Value, 2);
        Assert.Empty(CrossingAt(d, answer.Distance.Value - 0.05f));
        Assert.Contains(onto, CrossingAt(d, answer.Distance.Value + 0.25f));
    }

    /// <summary>R52 (c), on the real pieces: 259CA7 set where its own drop lands it, resting on 00AB48's planks, and flat ground
    /// 100 units under 00AB48's lowest point (the two pieces alone: in the mod's own scene 00AB48 passes through its
    /// neighbours, which Drop refuses before it measures). The upper piece already rests on the lower. The lower one, with the
    /// upper resting on it, lowers 100 onto the ground, never "0 units onto another WRScafGuardTowerBase01Test".</summary>
    [Fact]
    public void TheLowerPieceWithTheNextRestingOnItStillLowersOntoTheGround()
    {
        const string Lower = "00AB48:SurWR.esp";
        var start = new Vector3(161.86f, -113.25f, 489.23f);
        var landed = DropAt(start);
        Assert.Equal(Lower, landed.Onto);
        var (all, own) = Moved(Fixture.Value, start - new Vector3(0, 0, landed.Distance!.Value));
        var lower = all.Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == Lower).ToList();
        var used = lower.SelectMany(s => s.Tris.Select(i => s.Verts[i])).ToList();          // Y-up: the height is Y
        var ground = Boxes.Terrain(used.Min(v => v.Y) - 100f, used.Average(v => v.X), -used.Average(v => v.Z));
        var scene = lower.Concat(own).Append(ground).ToList();

        var upper = CaptureViews.Drop(WorkbenchHost.DropScene(scene, own, terrainShown: true), Scaffold);
        Assert.Equal("WRScafGuardTowerBase01Test already rests on another WRScafGuardTowerBase01Test; there is nothing to lower.", upper.Refusal);
        Assert.Equal(Lower, upper.Blocker);

        var a = CaptureViews.Drop(WorkbenchHost.DropScene(scene, lower, terrainShown: true), Lower);
        Assert.True(a.Refusal is null, "refused: " + a.Refusal);
        Assert.Equal(CaptureViews.TerrainKey, a.Onto);
        Assert.Equal(100f, a.Distance!.Value, 2);
    }

    static CaptureViews.DropAnswer DropAt(Scene sc, Vector3 d)
    {
        var (all, own) = Moved(sc, d);
        return CaptureViews.Drop(WorkbenchHost.DropScene(all, own, terrainShown: true), Scaffold);
    }

    /// <summary>The trim kept what the drops reach: on the whole dump (WB_DROP_SCENE, the s8 run's i51/scene-259CA7.json) each
    /// placement gets the answer it gets on the fixture, to the hundredth.</summary>
    [WhenSetFact("WB_DROP_SCENE")]
    public void TheTrimmedFixtureAnswersAsTheWholeDumpDoes()
    {
        using var f = File.OpenRead(Environment.GetEnvironmentVariable("WB_DROP_SCENE")!);
        var whole = Load(f);
        foreach (var d in new[] { new Vector3(191, 12, 237), new Vector3(161.86f, -113.25f, 489.23f + 265.72f), new Vector3(161.86f, -113.25f, 489.23f), new Vector3(0, 0, 0) })
        {
            var (a, b) = (DropAt(whole, d), DropAt(d));
            Assert.Equal((a.Refusal, a.Onto, a.Distance is { } x ? MathF.Round(x, 2) : (float?)null), (b.Refusal, b.Onto, b.Distance is { } y ? MathF.Round(y, 2) : (float?)null));
        }
    }

    [Fact]
    public void TheFixtureIsTheScaffoldsScene() => Assert.Equal(Scaffold, Fixture.Value.Subject);

    /// <summary>Moved 191 east, 12 north and 237 up: its planks first touch a mountain flower 175.73 down (a triangle of the
    /// scaffold over a vertex of the flower). The old rule cast only from its lowest 16 units, which were vertices no triangle
    /// uses (80 of each piece's 236, down to 495 units below the planks), and said nothing lay below.</summary>
    [Fact]
    public void TheScaffoldMovedUpAndEastStopsOnTheFirstThingItsPlanksTouch()
    {
        var a = DropAt(new Vector3(191, 12, 237));
        Assert.True(a.Refusal is null, "refused: " + a.Refusal);
        Assert.Equal("0013D2:Update.esm", a.Onto);
        Assert.Equal("TreeFloraMountainFlower02Blue", a.OntoName);
        Assert.Equal(175.73f, a.Distance!.Value, 2);
    }

    /// <summary>His own drop, where he had staged the scaffold before it (161.86 east, 113.25 south, 489.23 + 265.72 up): nothing
    /// drawn lies within reach below its planks. The 265.72 he saw was measured from the vertices no triangle uses, which met
    /// 00AB48's plank while the planks themselves stayed in the air.</summary>
    [Fact]
    public void WhereHeStagedItNothingDrawnLiesWithinReachBelowItsPlanks()
    {
        var a = DropAt(new Vector3(161.86f, -113.25f, 489.23f + 265.72f));
        Assert.Null(a.Distance);
        Assert.Equal("Nothing drawn lies within 512 units below WRScafGuardTowerBase01Test. Drop lowers only, onto a drawn surface.", a.Refusal);
    }

    /// <summary>Where his drop left the scaffold (489.23 up, after the 265.72): its planks were still 449.66 above 00AB48's.
    /// Dropped from there it lands on 00AB48 (a vertex of a plank over a triangle of 00AB48's).</summary>
    [Fact]
    public void WhereHisDropLeftItThePlanksStoodAboveTheNextPiece()
    {
        var a = DropAt(new Vector3(161.86f, -113.25f, 489.23f));
        Assert.True(a.Refusal is null, "refused: " + a.Refusal);
        Assert.Equal("00AB48:SurWR.esp", a.Onto);
        Assert.Equal("WRScafGuardTowerBase01Test", a.OntoName);
        Assert.Equal(449.66f, a.Distance!.Value, 2);
    }

    /// <summary>The scaffold's centre put on the centre of the next piece of the same scaffold, 00593D: their planks cross.</summary>
    [Fact]
    public void AStartThatTrulyCrossesAnotherPieceIsRefused()
    {
        var sc = Fixture.Value;
        Vector3 Centre(string key)
        {
            var v = sc.Shapes.Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == key).SelectMany(s => s.Verts).Select(y => new Vector3(y.X, -y.Z, y.Y)).ToList();
            return (v.Aggregate(Vector3.Min) + v.Aggregate(Vector3.Max)) * 0.5f;
        }
        var a = DropAt(Centre("00593D:SurWR.esp") - Centre(Scaffold));
        Assert.Null(a.Distance);
        Assert.Equal("00593D:SurWR.esp", a.Blocker);
        Assert.Equal("WRScafGuardTowerBase01Test already passes through another WRScafGuardTowerBase01Test. Move it clear, then drop.", a.Refusal);
    }
}
