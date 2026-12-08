using System.Numerics;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 51, strict, on real geometry: the shapes the run copy's scene draws around the tilted scaffold 259CA7
/// (written by the state tools' <c>dump_shapes</c> in the app, path in WB_DROP_SCENE). The scaffold moved as Piranha moved
/// it drops onto a drawn surface under it or says there is none; a start that truly crosses another piece is refused.
/// WB_DROP_OUT, when set, receives what each case found (and the reconstruction of his 00AB48 landing).</summary>
public sealed class DropRealGeometryTests
{
    const string Scaffold = "259CA7:SurWR.esp";

    sealed record Scene(string Subject, List<PickShape> Shapes);

    static Scene Load()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("WB_DROP_SCENE")!));
        var refs = new Dictionary<string, SceneRef>();
        var shapes = new List<PickShape>();
        foreach (var e in doc.RootElement.GetProperty("shapes").EnumerateArray())
        {
            var f = e.GetProperty("verts").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var verts = Enumerable.Range(0, f.Length / 3).Select(i => TexturedScene.YUp(new Vector3(f[3 * i], f[3 * i + 1], f[3 * i + 2]))).ToArray();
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

    static readonly Dictionary<string, object?> Found = new();
    static void Note(string what, object? o)
    {
        lock (Found)
        {
            Found[what] = o;
            if (Environment.GetEnvironmentVariable("WB_DROP_OUT") is { } p) File.WriteAllText(p, JsonSerializer.Serialize(Found, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
    static object Said(CaptureViews.DropAnswer a) => new { a.Distance, a.Onto, a.OntoName, a.Refusal, a.Blocker, a.Detail };

    [WhenSetFact("WB_DROP_SCENE")]
    public void TheScaffoldMovedAsHeMovedItDropsOntoADrawnSurfaceOrSaysThereIsNone()
    {
        var sc = Load();
        Assert.Equal(Scaffold, sc.Subject);
        var (all, own) = Moved(sc, new Vector3(191, 12, 237));
        var a = CaptureViews.Drop(WorkbenchHost.DropScene(all, own), Scaffold);
        Note("moved 191 east, 12 north, 237 up", Said(a));
        Assert.Null(a.Blocker);                                            // not "already inside": it floats free
        if (a.Refusal is { } why) Assert.StartsWith("Nothing drawn lies within", why);
        else
        {
            Assert.NotNull(a.Onto);
            Assert.True(a.Onto == CaptureViews.TerrainKey || all.Any(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == a.Onto && WorkbenchHost.Pickable(s)),
                        $"it landed on {a.Onto}, which the view does not draw");
        }
        // his landing (staged total 161.86 east, 113.25 south, 489.23 up after a drop of 265.72): which shapes it reaches,
        // with every shape and with the drawn ones only
        var (hisAll, hisOwn) = Moved(sc, new Vector3(161.86f, -113.25f, 489.23f + 265.72f));
        Note("his 00AB48 landing, every shape", Said(CaptureViews.Drop(CaptureViews.FromPickShapes(hisAll), Scaffold)));
        Note("his 00AB48 landing, drawn shapes only", Said(CaptureViews.Drop(WorkbenchHost.DropScene(hisAll, hisOwn), Scaffold)));
        Note("00AB48 drawn in the dumped view", sc.Shapes.Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == "00AB48:SurWR.esp").Select(s => WorkbenchHost.Pickable(s)).ToList());
    }

    [WhenSetFact("WB_DROP_SCENE")]
    public void AStartThatTrulyCrossesAnotherPieceIsRefused()
    {
        var sc = Load();
        // the scaffold's centre put on the centre of the next piece of the same scaffold, 00593D: their planks cross
        Vector3 Centre(string key)
        {
            var v = sc.Shapes.Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey.ToString() == key).SelectMany(s => s.Verts).Select(y => new Vector3(y.X, -y.Z, y.Y)).ToList();
            return (v.Aggregate(Vector3.Min) + v.Aggregate(Vector3.Max)) * 0.5f;
        }
        var d = Centre("00593D:SurWR.esp") - Centre(Scaffold);
        var (all, own) = Moved(sc, d);
        var a = CaptureViews.Drop(WorkbenchHost.DropScene(all, own), Scaffold);
        Note("moved onto 00593D's centre", Said(a));
        Assert.Null(a.Distance);
        Assert.NotNull(a.Blocker);
        Assert.Matches("^WRScafGuardTowerBase01Test passes through .+ here\\. Move it clear, then drop\\.$", a.Refusal);
    }
}
