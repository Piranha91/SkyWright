using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace SkyWright.Engine.Tests;

/// <summary>
/// Rules 26 to 28 (schema 5, the nudge's first press): each cell row's placed-square box, the directory's duplicate bit, and
/// the one grid rule. Order: SqMaster.esm (0), SqDup.esp (1). World W: persistent cell T, grid cells E00 (0,0) and E22 (2,2),
/// a grid-less exterior cell G; interior I.
///
///   T    persistent Q1 (100,100) grid (0,0); Q2 (9000,-5000) grid (2,-2)          box (0,-2)-(2,0)
///   E00  Q3 (10,10) (0,0); Q4 misfiled (16389,3) grid (4,0)                       box (0,0)-(4,0)
///   G    Q5 (-5000,8200) grid (-2,2)                                              box (-2,2)-(-2,2)
///   E22  only a deletion of Q6, no placement data                                 box null
///   I    Q7 (0,0)                                                                 box (0,0)-(0,0)
///   SqDup: D1 in E00 and again in T (two cells); D2 twice in E00 (one cell); D3 once     duplicate: D1, D2; not D3, Q3
/// </summary>
public sealed class WorldReadSquaresTests : IDisposable
{
    static readonly ModKey M = new("SqMaster", ModType.Master), Dup = new("SqDup", ModType.Plugin);
    static FormKey Mk(uint id) => new(M, id);
    static readonly FormKey S = Mk(0x801), W = Mk(0x830), T = Mk(0x831), E00 = Mk(0x840), E22 = Mk(0x842), G = Mk(0x843), I = Mk(0x850);
    static readonly FormKey Q1 = Mk(0x901), Q2 = Mk(0x902), Q3 = Mk(0x903), Q4 = Mk(0x904), Q5 = Mk(0x905), Q6 = Mk(0x906), Q7 = Mk(0x907);
    static readonly FormKey D1 = new(Dup, 0x951), D2 = new(Dup, 0x952), D3 = new(Dup, 0x953);

    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-wrsquares-" + Guid.NewGuid().ToString("N"));
    readonly WorldRead _read;

    public WorldReadSquaresTests()
    {
        var rel = WrPlugins.Rel;
        string plugins = Path.Combine(_dir, "plugins");
        var m = new SkyrimMod(M, rel);
        m.Statics.Add(new Static(S, rel) { EditorID = "SqS", Model = new Model { File = "meshes\\sq\\s.nif" } });
        var t = WrPlugins.Top(T);
        t.Persistent.Add(WrPlugins.Ref(Q1, S, 100, 100)); t.Persistent.Add(WrPlugins.Ref(Q2, S, 9000, -5000));
        var e00 = WrPlugins.Ext(E00, 0, 0);
        e00.Temporary.Add(WrPlugins.Ref(Q3, S, 10, 10)); e00.Temporary.Add(WrPlugins.Ref(Q4, S, 4 * 4096 + 5, 3));
        var g = new SkCell(G, rel) { Flags = default };
        g.Temporary.Add(WrPlugins.Ref(Q5, S, -5000, 8200));
        var e22 = WrPlugins.Ext(E22, 2, 2);
        e22.Temporary.Add(WrPlugins.Deleted(Q6));
        m.Worldspaces.Add(WrPlugins.World(W, t, e00, g, e22));
        var i = WrPlugins.Int(I); i.Temporary.Add(WrPlugins.Ref(Q7, S, 0, 0)); WrPlugins.FileInterior(m, i);
        var mPath = WrPlugins.Save(plugins, m);

        var d = new SkyrimMod(Dup, rel);
        var dt = WrPlugins.Top(T); dt.Persistent.Add(WrPlugins.Ref(D1, S, 50, 50));
        var de = WrPlugins.Ext(E00, 0, 0);
        de.Temporary.Add(WrPlugins.Ref(D1, S, 60, 60)); de.Temporary.Add(WrPlugins.Ref(D2, S, 70, 70)); de.Temporary.Add(WrPlugins.Ref(D2, S, 80, 80));
        de.Temporary.Add(WrPlugins.Ref(D3, S, 90, 90)); de.Temporary.Add(WrPlugins.Ref(Q3, S, 11, 10));
        d.Worldspaces.Add(WrPlugins.World(W, dt, de));
        var dPath = Path.Combine(plugins, d.ModKey.FileName.String);
        d.BeginWrite.ToPath(dPath).WithLoadOrder(m).NoFormIDUniquenessCheck().Write();   // D1 and D2 are held twice on purpose
        _read = WorldRead.Open(new[] { mPath, dPath }, Path.Combine(_dir, "cache"));
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Rule26_each_cell_row_states_the_box_of_the_squares_its_placed_records_stand_in()
    {
        var rows = _read.PluginCells(0).ToDictionary(c => c.Cell, c => c.PlacedSquares);
        var want = new Dictionary<FormKey, (int, int, int, int)?>
        {
            [T] = (0, -2, 2, 0), [E00] = (0, 0, 4, 0), [G] = (-2, 2, -2, 2), [E22] = null, [I] = (0, 0, 0, 0),
        };
        var wrong = want.Where(kv => !rows.TryGetValue(kv.Key, out var got) || !Equals(got, kv.Value))
                        .Select(kv => $"{kv.Key}: want {kv.Value?.ToString() ?? "null"}, got {(rows.TryGetValue(kv.Key, out var g) ? g?.ToString() ?? "null" : "no row")}").ToList();
        Assert.True(wrong.Count == 0, "[rule 26] each cell row's placed-square box must be the least and greatest grid square of its placed records: " + string.Join("; ", wrong));
    }

    [Fact]
    public void Rule27_the_directory_marks_a_reference_its_plugin_holds_twice()
    {
        bool DupAt(FormKey k) => _read.ReferenceHolders(k).Any(h => h.Plugin == 1 && h.Duplicate);
        var got = new[] { D1, D2, D3, Q3 }.Select(k => $"{k}={DupAt(k)}").ToList();
        Assert.True(DupAt(D1) && DupAt(D2) && !DupAt(D3) && !DupAt(Q3) && !_read.ReferenceHolders(Q3).Any(h => h.Plugin == 0 && h.Duplicate),
                    "[rule 27] the duplicate bit must be set for D1 (two cells) and D2 (two records in one cell) only: " + string.Join(", ", got));
    }

    [Fact]
    public void Rule28_the_grid_rule_floors_each_axis_by_4096_units()
    {
        var cases = new (float X, float Y, int GX, int GY)[]
        {
            (0, 0, 0, 0), (4095.99f, -0.001f, 0, -1), (4096, 4096, 1, 1), (-4096, -4096.5f, -1, -2), (16389, 3, 4, 0), (-5000, 8200, -2, 2),
        };
        var wrong = cases.Where(c => WorldGrid.Of(new Vec3(c.X, c.Y, 0)) != (c.GX, c.GY))
                         .Select(c => $"({c.X}, {c.Y}): want ({c.GX}, {c.GY}), got {WorldGrid.Of(new Vec3(c.X, c.Y, 0))}").ToList();
        Assert.True(wrong.Count == 0, "[rule 28] a position's grid square is floor(x / 4096), floor(y / 4096): " + string.Join("; ", wrong));
    }
}
