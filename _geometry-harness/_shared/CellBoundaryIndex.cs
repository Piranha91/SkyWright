using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace HarnessShared;

// CELL BOUNDARY INDEX — every plugin's word on a cell's WATER and its LANDSCAPE, in load order, as a
// changed-only history the way PlacementHistory keeps placements (2026-09-04, roadmap 4.9).
//
// Two classes read it. The water pass (waterprobe) wants, per cell, the truth tuple (the last Bethesda
// or USSEP contributor), the pre-Update tuple (the earliest contributor) and the winner's — and the
// winning LAND to say whether the winner's surface is under the ground. The seam pass (seamprobe) wants,
// per pair of edge-adjacent cells, the two winning heightmaps and which plugin's heights put them apart.
// Both replay the histories in load order, so the plugin named is the one whose change did it, never a
// later one that copied it. One walk fills both; the decisions are DetectorModel's.
//
// Who a plugin IS is settled after the walk, not during it: Bethesda, USSEP and the generated outputs
// are filenames (PluginKinds.ByName).
//
// Values are COPIED out of the getters. Every overlay is opened in a `using` by the caller and disposed
// at the end of its iteration; a retained getter is a use-after-free that happens to work until it doesn't.

public static class PluginKinds
{
    /// <summary>The unofficial patch's file name (<see cref="BaseGamePlugins.Ussep"/>).</summary>
    public const string Ussep = BaseGamePlugins.Ussep;
    /// <summary>The fixed filenames the retired <c>tool-output-awareness</c> skill listed (patchprobe carries the same set). A Synthesis
    /// output folder's other plugins are named by its pipeline and are NOT caught by name — a stated limit.</summary>
    static readonly HashSet<string> Generated = new(StringComparer.OrdinalIgnoreCase)
    { "DynDOLOD.esm", "DynDOLOD.esp", "Occlusion.esp", "PGPatcher.esp", "PG_1.esp", "Synthesis.esp", "Requiem for the Indifferent.esp", "TexGen_Output.esp" };

    /// <summary>The base-game files (<see cref="BaseGamePlugins"/>) plus the published Creation Club plugins: Bethesda-on-Bethesda is a
    /// population of its own (rule 12), reported apart.</summary>
    public static bool IsBethesda(string fileName) => BaseGamePlugins.IsBaseGame(fileName) || BaseGamePlugins.IsCreationClub(fileName);
    public static bool IsUssep(string fileName) => BaseGamePlugins.IsUssep(fileName);
    public static bool IsGenerated(string fileName) => Generated.Contains(fileName);

    /// <summary>By name alone: Bethesda / Ussep / Generated / Other.</summary>
    public static PluginKind ByName(string fileName)
        => IsBethesda(fileName) ? PluginKind.Bethesda : IsUssep(fileName) ? PluginKind.Ussep : IsGenerated(fileName) ? PluginKind.Generated : PluginKind.Other;
}

/// <summary>One plugin's statement of a cell's water.</summary>
public readonly record struct WaterSnap(int Plugin, DetectorModel.WaterTuple Tuple);

/// <summary>One plugin's statement of a worldspace's water: its WATR, LOD water and height, the default water
/// height its cells fall back to, and the NoLodWater flag.</summary>
public readonly record struct WorldWaterSnap(int Plugin, string? Water, string? LodWater, float? LodWaterHeight, float? DefaultWaterHeight, bool NoLodWater)
{
    public bool SameAs(WorldWaterSnap o) => string.Equals(Water ?? "", o.Water ?? "", StringComparison.OrdinalIgnoreCase)
        && string.Equals(LodWater ?? "", o.LodWater ?? "", StringComparison.OrdinalIgnoreCase)
        && DetectorModel.HeightsEqual(LodWaterHeight, o.LodWaterHeight) && DetectorModel.HeightsEqual(DefaultWaterHeight, o.DefaultWaterHeight)
        && NoLodWater == o.NoLodWater;
}

/// <summary>One plugin's statement of a cell's LAND: the VHGT offset and gradients, the base texture of each quadrant
/// (BottomLeft, BottomRight, TopLeft, TopRight — Mutagen's Quadrant order), decoded to heights on demand.</summary>
public sealed class LandSnap
{
    public int Plugin { get; }
    public float Offset { get; }
    public sbyte[,] Gradients { get; }
    public string?[] QuadBase { get; }
    float[,]? _heights;

    public LandSnap(int plugin, float offset, sbyte[,] gradients, string?[] quadBase)
    { Plugin = plugin; Offset = offset; Gradients = gradients; QuadBase = quadBase; }

    /// <summary>World-unit heights [x, y], decoded once through SkyWright.Engine.LandHeight.</summary>
    public float[,] Heights => _heights ??= LandHeight.Decode(Offset, Gradients);

    public bool SameHeightsAs(LandSnap o)
    {
        if (Offset != o.Offset) return false;
        for (int y = 0; y < LandHeight.Side; y++)
            for (int x = 0; x < LandHeight.Side; x++)
                if (Gradients[x, y] != o.Gradients[x, y]) return false;
        return true;
    }
    public bool SameTexturesAs(LandSnap o)
    {
        for (int q = 0; q < 4; q++)
            if (!string.Equals(QuadBase[q] ?? "", o.QuadBase[q] ?? "", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}

public sealed class CellInfo
{
    public FormKey Key { get; init; }
    public FormKey Worldspace { get; init; }          // Null for an interior
    public int GX { get; init; }
    public int GY { get; init; }
    public bool Interior => Worldspace.IsNull;
    /// <summary>An exterior cell with a grid position: false for an interior and for a worldspace's persistent cell, whose
    /// GX and GY hold the int.MinValue sentinel (never arithmetic on them: Math.Abs of it throws).</summary>
    public bool HasGrid => !Interior && GX != int.MinValue;
    public string? EditorId { get; set; }
    public string? Name { get; set; }
    /// <summary>The plugin that defined the record (its FormKey's mod, when loaded; else the first provider seen).</summary>
    public int Definer { get; set; } = -1;
    /// <summary>The last plugin to PROVIDE the record's data — the load-order winner, whether or not it changed anything.
    /// A partial-form copy (SkyWright.Core.PartialForms) provides no data and does not win over a full copy.</summary>
    public int Winner { get; set; } = -1;
    /// <summary>The winner's copy is a partial form: only when every copy so far is one (the resolver's fallback).</summary>
    public bool WinnerPartial { get; set; }
    public List<WaterSnap> Water { get; } = new(1);
    public List<LandSnap> Land { get; } = new(1);
    /// <summary>Providers whose LAND could not be decoded (a truncated record, or a VHGT missing although the DATA flag
    /// says it has heights); counted, never guessed at.</summary>
    public int LandUnreadable { get; set; }
    /// <summary>Providers whose LAND declares no heights (<see cref="LandHeight.LandKind.DeclaresNone"/>: no VHGT, DATA
    /// flag clear). The engine draws no ground on such a square; counted, never folded into the heights history.</summary>
    public int LandDeclaresNone { get; set; }
    /// <summary>The last LAND statement for this cell declares no heights, so <see cref="Land"/>'s last entry is NOT the
    /// winner's ground: the winner has none, and a rule reading heights must not measure against the earlier ones.</summary>
    public bool LandWinnerDeclaresNone { get; set; }
    /// <summary>The last LAND statement for this cell could not be read, so <see cref="Land"/>'s last entry is an older plugin's
    /// ground and not the winner's.</summary>
    public bool LandWinnerUnreadable => LandStatements.Count > 0 && LandStatements[^1].Kind == LandHeight.LandKind.Unreadable;
    /// <summary>The winning ground, or null when the cell has none, its winner declares none, or its winner cannot be read.</summary>
    public LandSnap? WinningLand => LandStatements.Count > 0 && LandStatements[^1].Kind == LandHeight.LandKind.Heights ? Land[^1] : null;
    /// <summary>Some LAND statement for this cell exists: heights, one that declares none, or one that cannot be read.</summary>
    public bool HasLandStatement => LandStatements.Count > 0;
    /// <summary>Every LAND provision for this cell in load order, with what it says (heights, none, unreadable) and why when
    /// unreadable. <see cref="Land"/> keeps only the heights and drops repeats; this keeps who declared no ground and who wrote a
    /// map no reader can trust, which the terrain-support pass attributes (TerrainContactIndex). Its last entry says whether the winning ground can be used.</summary>
    public List<(int Plugin, LandHeight.LandKind Kind, string? Reason)> LandStatements { get; } = new(1);
}

public sealed class CellBoundaryIndex
{
    readonly Dictionary<FormKey, CellInfo> _cells = new();
    readonly Dictionary<(FormKey Ws, int X, int Y), List<FormKey>> _byGrid = new();
    readonly Dictionary<FormKey, List<WorldWaterSnap>> _worlds = new();
    readonly Dictionary<FormKey, string?> _worldEdid = new();
    /// <summary>Whether each worldspace's effective statement so far came from a partial copy (see <see cref="Takes"/>).</summary>
    readonly Dictionary<FormKey, bool> _worldPartial = new();
    readonly Dictionary<FormKey, string> _watrEdid = new();
    readonly Dictionary<FormKey, int> _watrDefiner = new();
    readonly Dictionary<int, string> _pluginName = new();
    readonly Dictionary<int, ModKey> _pluginKey = new();
    readonly Dictionary<int, HashSet<int>> _closure = new();

    public IReadOnlyDictionary<FormKey, CellInfo> Cells => _cells;
    public IReadOnlyDictionary<FormKey, List<WorldWaterSnap>> Worlds => _worlds;
    public IReadOnlyDictionary<FormKey, string?> WorldEditorId => _worldEdid;
    public IReadOnlyDictionary<FormKey, string> WatrEditorId => _watrEdid;
    public IReadOnlyDictionary<FormKey, int> WatrDefiner => _watrDefiner;
    public long WaterSnaps { get; private set; }
    public long LandSnaps { get; private set; }
    public long CellProvisions { get; private set; }
    /// <summary>LAND provisions, over all cells, that declare no heights (<see cref="CellInfo.LandDeclaresNone"/>).</summary>
    public long LandDeclaresNoneProvisions { get; private set; }

    public string PluginName(int p) => p >= 0 && _pluginName.TryGetValue(p, out var n) ? n : "(none)";

    /// <summary>Who plugin <paramref name="p"/> is, by its file name (<see cref="PluginKinds.ByName"/>).</summary>
    public PluginKind KindOf(int p) => p < 0 ? PluginKind.Other : PluginKinds.ByName(PluginName(p));

    public IReadOnlyList<FormKey>? AtGrid(FormKey ws, int x, int y) => _byGrid.TryGetValue((ws, x, y), out var l) ? l : null;

    /// <summary>The cell at a grid point when exactly one record sits there; null when none or more than one.</summary>
    public CellInfo? Single(FormKey ws, int x, int y)
        => AtGrid(ws, x, y) is { Count: 1 } l ? _cells[l[0]] : null;

    /// <summary>Every exterior grid point with more than one CELL record — the wrinkle the harbour line showed.</summary>
    public IEnumerable<((FormKey Ws, int X, int Y) Grid, IReadOnlyList<FormKey> Keys)> DuplicateGridPoints()
        => _byGrid.Where(kv => kv.Value.Count > 1).Select(kv => (kv.Key, (IReadOnlyList<FormKey>)kv.Value));

    public void Ingest(int p, ISkyrimModGetter mod, bool land = true)
    {
        _pluginName[p] = mod.ModKey.FileName.String;
        _pluginKey[p] = mod.ModKey;
        // The master closure over the plugins ingested before it, the rule DetectorModel.MasterClosure applies for the callers.
        var closure = new HashSet<int>();
        try
        {
            var masters = mod.ModHeader.MasterReferences.Select(m => m.Master).ToHashSet();
            foreach (var (q, k) in _pluginKey)
                if (q < p && masters.Contains(k)) { closure.Add(q); if (_closure.TryGetValue(q, out var qc)) closure.UnionWith(qc); }
        }
        catch { }
        _closure[p] = closure;

        // WATR: the definer of each.
        foreach (var w in mod.Waters.Records)
        {
            if (!string.IsNullOrEmpty(w.EditorID)) _watrEdid[w.FormKey] = w.EditorID!;
            if (w.FormKey.ModKey == mod.ModKey) _watrDefiner.TryAdd(w.FormKey, p);
        }

        // Worldspaces and their exterior cells.
        foreach (var ws in mod.Worldspaces.Records)
        {
            if (!_worlds.TryGetValue(ws.FormKey, out var wh)) _worlds[ws.FormKey] = wh = new List<WorldWaterSnap>(1);
            // A partial form states none of the worldspace's data (SkyWright.Core.PartialForms decides which copy is one;
            // measured for the water fields 2026-11-30, C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md), so the
            // effective statement stays the latest full copy's. Its cells are records of their own and are still read.
            bool partial = PartialInEffect(ws, mod.ModKey);
            bool anyEarlier = _worldPartial.TryGetValue(ws.FormKey, out var earlierPartial);
            if (Takes(anyEarlier, earlierPartial, partial))
            {
                _worldPartial[ws.FormKey] = partial;
                if (!string.IsNullOrEmpty(ws.EditorID)) _worldEdid[ws.FormKey] = ws.EditorID;
                else _worldEdid.TryAdd(ws.FormKey, null);
                var snap = new WorldWaterSnap(p,
                    Key(ws.Water.FormKeyNullable), Key(ws.LodWater.FormKeyNullable),
                    ws.LodWaterHeight, DefaultWaterHeight(ws),
                    ws.Flags.HasFlag(Worldspace.Flag.NoLodWater));
                if (wh.Count == 0 || !wh[^1].SameAs(snap)) wh.Add(snap);
            }

            // The persistent cell: gridless whatever its XCLC says (small worldspaces stamp it (0,0), which
            // collides with the real (0,0) cell and read as a duplicate grid point on the first run).
            if (ws.TopCell is { } tc) IngestCell(p, mod, tc, ws.FormKey, land, persistent: true);
            foreach (var blk in ws.SubCells)
                foreach (var sub in blk.Items)
                    foreach (var c in sub.Items)
                        IngestCell(p, mod, c, ws.FormKey, land);
        }

        // Interiors: water is a placed basin with no grid, but the tuple still travels with the CELL record.
        foreach (var blk in mod.Cells.Records)
            foreach (var sub in blk.SubBlocks)
                foreach (var c in sub.Cells)
                    IngestCell(p, mod, c, FormKey.Null, false);
    }

    static string? Key(FormKey? k) => k is { } f && !f.IsNull ? f.ToString() : null;

    /// <summary>The default water height a worldspace copy gives its deferring cells. A copy without DNAM (no land
    /// defaults) and without a parent worldspace gives the engine's own default, 0: measured on SkyrimSE 1.7.104
    /// (2026-11-30, C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md) for an unflagged EDID-only Tamriel override,
    /// where the sea rose to 0 and the body swam; a defining copy without DNAM is read the same by extension (no base-game
    /// worldspace is one: every WRLD of the five base masters without DNAM has a parent). A copy with a parent keeps
    /// "unset": what the parent supplies is not measured and not modelled here.</summary>
    static float? DefaultWaterHeight(IWorldspaceGetter ws)
        => SkyWright.Core.WorldWater.DefaultHeight(ws);

    /// <summary>Whether this copy is a partial form in effect, asked of the rule's one owner,
    /// <see cref="SkyWright.Core.PartialForms"/>, directly on the getter already being walked.</summary>
    static bool PartialInEffect(IMajorRecordGetter record, ModKey plugin)
        => SkyWright.Core.PartialForms.InEffect(record, plugin);

    /// <summary>Whether this copy becomes the record's effective statement, the resolver's stacking: a full copy always
    /// does, a partial one only while every earlier copy was partial too (the first copy always does).</summary>
    static bool Takes(bool anyEarlier, bool earlierPartial, bool partial)
        => !anyEarlier || SkyWright.Core.PartialForms.LaterCopyWins(earlierPartial, partial);

    void IngestCell(int p, ISkyrimModGetter mod, ICellGetter c, FormKey worldspace, bool land, bool persistent = false)
    {
        CellProvisions++;
        if (!_cells.TryGetValue(c.FormKey, out var info))
        {
            int gx = 0, gy = 0;
            if (!worldspace.IsNull && !persistent && c.Grid?.Point is { } gp) { gx = gp.X; gy = gp.Y; }
            else if (!worldspace.IsNull) { gx = int.MinValue; gy = int.MinValue; }   // the worldspace's persistent cell has no grid
            info = new CellInfo { Key = c.FormKey, Worldspace = worldspace, GX = gx, GY = gy };
            _cells[c.FormKey] = info;
            if (!worldspace.IsNull && gx != int.MinValue)
            {
                if (!_byGrid.TryGetValue((worldspace, gx, gy), out var l)) _byGrid[(worldspace, gx, gy)] = l = new List<FormKey>(1);
                l.Add(c.FormKey);
            }
        }
        // A partial form states none of the cell's data (SkyWright.Core.PartialForms decides; measured 2026-11-30 for the
        // water height of an ordinary exterior, non-persistent cell, C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md;
        // interior and persistent cells and the other fields by extension): it does not win and its water is not read.
        // Its LAND is a record of its own and is still read below.
        bool partial = PartialInEffect(c, mod.ModKey);
        if (Takes(info.Winner >= 0, info.WinnerPartial, partial)) { info.WinnerPartial = partial; StateCell(p, mod, c, info); }
        if (!land || info.Interior) return;
        IngestLand(p, c, info);
    }

    void StateCell(int p, ISkyrimModGetter mod, ICellGetter c, CellInfo info)
    {
        if (info.Definer < 0 && (c.FormKey.ModKey == mod.ModKey || info.Winner < 0)) info.Definer = p;
        info.Winner = p;
        if (!string.IsNullOrEmpty(c.EditorID)) info.EditorId = c.EditorID;
        if (c.Name?.String is { Length: > 0 } nm) info.Name = nm;

        var waterKey = c.Water.FormKeyNullable;
        var tuple = new DetectorModel.WaterTuple(
            c.Flags.HasFlag(Mutagen.Bethesda.Skyrim.Cell.Flag.HasWater), c.Flags.HasFlag(Mutagen.Bethesda.Skyrim.Cell.Flag.NoLodWater),
            Key(waterKey), c.WaterHeight,
            c.WaterVelocity is { } wv ? new Vector3(wv.Angle.X, wv.Angle.Y, wv.Angle.Z) : null,
            c.WaterVelocity is { } wv2 ? new Vector3(wv2.Offset.X, wv2.Offset.Y, wv2.Offset.Z) : null,
            string.IsNullOrEmpty(c.WaterNoiseTexture) ? null : c.WaterNoiseTexture,
            string.IsNullOrEmpty(c.WaterEnvironmentMap) ? null : c.WaterEnvironmentMap);
        if (info.Water.Count == 0 || DetectorModel.WaterDiff(info.Water[^1].Tuple, tuple).Count > 0)
        { info.Water.Add(new WaterSnap(p, tuple)); WaterSnaps++; }
    }

    void IngestLand(int p, ICellGetter c, CellInfo info)
    {
        ILandscapeGetter? ls;
        try { ls = c.Landscape; } catch (Exception ex) { info.LandUnreadable++; info.LandStatements.Add((p, LandHeight.LandKind.Unreadable, "LAND unreadable: " + ex.GetType().Name)); return; }
        if (ls is null) return;   // no LAND in this provision: the earlier statement stands
        // The one rule every terrain reader uses (LandHeight.Classify): heights, declares none, or unreadable. Each is a
        // state the reader can see; none is dropped.
        var lc = LandHeight.Classify(ls);
        info.LandStatements.Add((p, lc.Kind, lc.Reason));
        if (lc.Kind == LandHeight.LandKind.DeclaresNone)
        { info.LandDeclaresNone++; info.LandWinnerDeclaresNone = true; LandDeclaresNoneProvisions++; return; }
        if (lc.Kind != LandHeight.LandKind.Heights) { info.LandUnreadable++; return; }
        info.LandWinnerDeclaresNone = false;
        var grad = lc.Gradients!;
        var quad = new string?[4];
        try
        {
            foreach (var layer in ls.Layers)
            {
                if (layer is IAlphaLayerGetter) continue;
                int qi = layer.Header is { } lh ? (int)lh.Quadrant : -1;
                if (qi is >= 0 and < 4 && quad[qi] is null) quad[qi] = Key(layer.Header?.Texture.FormKeyNullable);
            }
        }
        catch { }
        var snap = new LandSnap(p, lc.Offset, grad, quad);
        // A restatement is dropped only when it repeats a plugin in its own closure: the authoring view walks the closure,
        // so a repeat of a plugin it never saw is the ground it authored and is kept.
        var last = info.Land.Count > 0 ? info.Land[^1] : null;
        if (last is null || !last.SameHeightsAs(snap) || !last.SameTexturesAs(snap) || last.Plugin != p && !_closure[p].Contains(last.Plugin))
        { info.Land.Add(snap); LandSnaps++; }
    }

    // ---- queries the rules need ----------------------------------------------------------------

    /// <summary>The last snap by a plugin in <paramref name="kinds"/> (the truth rule), or null.</summary>
    public static WaterSnap? LastOfKind(IReadOnlyList<WaterSnap> h, Func<int, PluginKind> kindOf, params PluginKind[] kinds)
    {
        for (int i = h.Count - 1; i >= 0; i--)
            if (Array.IndexOf(kinds, kindOf(h[i].Plugin)) >= 0) return h[i];
        return null;
    }

    /// <summary>The authoring view of a LAND: the last snap by <paramref name="byPlugin"/> or a plugin in its closure.</summary>
    public static LandSnap? LandAsSeenBy(IReadOnlyList<LandSnap> h, int byPlugin, IReadOnlyList<HashSet<int>> closure)
    {
        for (int i = h.Count - 1; i >= 0; i--)
            if (h[i].Plugin == byPlugin || closure[byPlugin].Contains(h[i].Plugin)) return h[i];
        return null;
    }

    /// <summary>The state before <paramref name="byPlugin"/>'s own edit: the last snap by a plugin in its closure, itself excluded.</summary>
    public static LandSnap? LandBefore(IReadOnlyList<LandSnap> h, int byPlugin, IReadOnlyList<HashSet<int>> closure)
    {
        for (int i = h.Count - 1; i >= 0; i--)
            if (h[i].Plugin != byPlugin && closure[byPlugin].Contains(h[i].Plugin)) return h[i];
        return null;
    }

    /// <summary>The worldspace's winning water statement, or null when no plugin stated the worldspace.</summary>
    public WorldWaterSnap? WorldWinner(FormKey ws) => _worlds.TryGetValue(ws, out var h) && h.Count > 0 ? h[^1] : null;

    /// <summary>The worldspace as the last plugin of <paramref name="kinds"/> left it.</summary>
    public WorldWaterSnap? WorldOfKind(FormKey ws, Func<int, PluginKind> kindOf, params PluginKind[] kinds)
    {
        if (!_worlds.TryGetValue(ws, out var h)) return null;
        for (int i = h.Count - 1; i >= 0; i--)
            if (Array.IndexOf(kinds, kindOf(h[i].Plugin)) >= 0) return h[i];
        return null;
    }

    /// <summary>A cell's tuple resolved through a worldspace statement, with the engine's precedence.</summary>
    public static DetectorModel.ResolvedWater Resolve(DetectorModel.WaterTuple t, WorldWaterSnap? ws, bool exterior = true)
    {
        string? water = t.Water ?? ws?.Water;
        // HasWater cleared on an EXTERIOR cell that defers to the worldspace default does not remove the sea: measured
        // 2026-09-04 on the constructed harbour fixture (the swimmer swam, `GetActualWaterLevel` −14,000, the frames
        // identical). The flag is honoured where the cell states its own height, which is the case NOT measured.
        bool has = t.HasWater || (exterior && ws is not null && DetectorModel.HeightKind(t.Height) is WaterHeightKind.Unset or WaterHeightKind.UnsignedWrapped
                                  && DetectorModel.HeightKind(ws.Value.DefaultWaterHeight) == WaterHeightKind.Real);
        // The engine's reading (measured 2026-09-04): +3.4028235E+38 and the wrapped 4.29e9 both defer to the worldspace
        // default (a saturating int conversion); the negative sentinels are no surface at all.
        float? z = DetectorModel.SurfaceHeight(t.Height, ws?.DefaultWaterHeight);
        return new DetectorModel.ResolvedWater(has, water, z);
    }

    /// <summary>The share of a heightmap's vertices that lie BELOW <paramref name="surfaceZ"/> — the water is visible there.</summary>
    public static float VisibleShare(float[,] heights, float surfaceZ)
    {
        int below = 0, n = LandHeight.Side * LandHeight.Side;
        for (int y = 0; y < LandHeight.Side; y++)
            for (int x = 0; x < LandHeight.Side; x++)
                if (heights[x, y] < surfaceZ) below++;
        return (float)below / n;
    }

    // ---- the fact assembly the probes and the proof share -------------------------------------
    // The DECISIONS are DetectorModel's; this is where the index turns a cell's history into the facts
    // those decisions take, so that waterprobe, seamprobe and proofprobe cannot assemble them three ways.

    /// <summary>A cell's water and ground once plugin <paramref name="Plugin"/> has loaded. <paramref name="Ground"/> is null when
    /// the cell has no ground or the ground there cannot be read; <paramref name="Shown"/> is the share of the cell the water
    /// shows over (0 with none), null when it cannot be measured.</summary>
    public sealed record WaterStep(int Plugin, DetectorModel.WaterTuple Tuple, WorldWaterSnap? World, DetectorModel.ResolvedWater Water, LandSnap? Ground, float? Shown)
    {
        /// <summary>The height is not known: the cell defers to a worldspace default no record states (a parent worldspace's).</summary>
        public bool HeightUnknown => Water.Has && Water.Z is null;
    }

    /// <summary>Water that showed and no longer does: the cell just before (<paramref name="Before"/>) and just after
    /// (<paramref name="After"/>) the plugin that hid or removed it, and the plugin whose water it was.</summary>
    public sealed record WaterLoss(WaterStep Before, WaterStep After, int Owner) { public int By => After.Plugin; }

    /// <summary>One cell judged: the tuples, the verdict, the cell replayed in load order, the resolved surfaces under both arms,
    /// the visible shares, and the water it lost, if any. <paramref name="Changer"/> is the plugin that last changed the water
    /// fields; the record's winner may only have copied them. <paramref name="Touched"/>: a mod changed the cell's water or ground.</summary>
    public sealed record CellWaterJudgement(CellInfo Cell, DetectorModel.WaterTuple First, DetectorModel.WaterTuple Truth, int TruthPlugin,
        DetectorModel.WaterTuple Winner, int Changer, PluginKind WinnerKind, bool AuthorTruth, bool Duplicate,
        WaterVerdict Verdict, WaterBlocker Blocker, string Why,
        IReadOnlyList<WaterStep> Steps, WaterStep TruthStep, bool Touched,
        DetectorModel.ResolvedWater RTruth, DetectorModel.ResolvedWater RWin, float? VisTruth, float? VisWin,
        WaterLoss? Loss, PhysicalState Physical, string MissingWhy)
    {
        public bool Missing => Loss is not null;
    }

    static LandSnap? GroundAt(CellInfo c, int p)
    {
        int i = c.LandStatements.FindLastIndex(s => s.Plugin <= p);
        return i < 0 || c.LandStatements[i].Kind != LandHeight.LandKind.Heights ? null : c.Land.FindLast(l => l.Plugin <= p);
    }

    static WaterStep Step(int p, DetectorModel.WaterTuple t, WorldWaterSnap? ws, LandSnap? ground, bool exterior)
    {
        var r = Resolve(t, ws, exterior);
        // HasWater with a height the engine reads as no surface (int-min) shows no water.
        if (!DetectorModel.HasSurface(t.Height)) r = r with { Has = false };
        float? below = ground is not null && r.Has && r.Z is { } z ? VisibleShare(ground.Heights, z) : null;
        return new WaterStep(p, t, ws, r, ground, DetectorModel.WaterShown(r, below));
    }

    /// <summary>The cell replayed in load order: one step per plugin that changed its water, its worldspace's water or its ground.</summary>
    List<WaterStep> Steps(CellInfo c)
    {
        var world = c.Interior ? null : _worlds.GetValueOrDefault(c.Worldspace);
        IEnumerable<int> at = c.Water.Select(s => s.Plugin);
        if (world is not null) at = at.Concat(world.Select(w => w.Plugin));
        at = at.Concat(c.LandStatements.Select(l => l.Plugin));
        var steps = new List<WaterStep>();
        foreach (int p in at.Where(p => p >= c.Water[0].Plugin).Distinct().OrderBy(p => p))
        {
            var ground = GroundAt(c, p);
            var tuple = c.Water.FindLast(s => s.Plugin <= p).Tuple;
            int w = world?.FindLastIndex(x => x.Plugin <= p) ?? -1;
            WorldWaterSnap? ws = w < 0 ? null : world![w];
            var s = Step(p, tuple, ws, ground, !c.Interior);
            if (steps.Count == 0 || steps[^1].Water != s.Water || !SameGround(steps[^1].Ground, s.Ground)) steps.Add(s);
        }
        return steps;
        static bool SameGround(LandSnap? a, LandSnap? b) => ReferenceEquals(a, b) || a is not null && b is not null && a.SameHeightsAs(b);
    }

    /// <summary>The plugin whose water stands in the cell once <paramref name="upTo"/> has loaded: the last to change its flag,
    /// height or type, or the worldspace's default where the cell uses it.</summary>
    public int WaterOwner(CellInfo c, int upTo = int.MaxValue)
    {
        int owner = c.Water[0].Plugin; var t = c.Water[0].Tuple;
        foreach (var s in c.Water.Skip(1).Where(s => s.Plugin <= upTo))
        {
            if (DetectorModel.WaterDiff(t, s.Tuple).Any(f => f is "HasWater" or "Height" or "Water")) owner = s.Plugin;
            t = s.Tuple;
        }
        bool defers = DetectorModel.HasSurface(t.Height) && DetectorModel.HeightKind(t.Height) != WaterHeightKind.Real;
        if (c.Interior || !defers && t.Water is not null || !_worlds.TryGetValue(c.Worldspace, out var world)) return owner;
        for (int i = 1; i < world.Count && world[i].Plugin <= upTo; i++)
            if (defers && !DetectorModel.HeightsEqual(world[i].DefaultWaterHeight, world[i - 1].DefaultWaterHeight)
                || t.Water is null && !string.Equals(world[i].Water ?? "", world[i - 1].Water ?? "", StringComparison.OrdinalIgnoreCase))
                owner = Math.Max(owner, world[i].Plugin);
        return owner;
    }

    /// <summary>Judge one cell's water. Null when the cell carries no water statement at all.</summary>
    public CellWaterJudgement? JudgeWater(CellInfo c, Func<int, PluginKind> kindOf, float minVisible, ISet<(FormKey, int, int)>? duplicateGrid = null)
    {
        var h = c.Water;
        if (h.Count == 0) return null;
        bool Base(int p) => kindOf(p) is PluginKind.Bethesda or PluginKind.Ussep;
        var first = h[0].Tuple;
        int t = h.FindLastIndex(s => Base(s.Plugin));
        bool authorTruth = t < 0;
        var truthSnap = h[Math.Max(t, 0)];
        var truth = truthSnap.Tuple;
        var winner = h[^1].Tuple;
        var wKind = kindOf(h[^1].Plugin);
        bool dup = !c.Interior && c.GX != int.MinValue
                && (duplicateGrid?.Contains((c.Worldspace, c.GX, c.GY)) ?? (AtGrid(c.Worldspace, c.GX, c.GY)?.Count ?? 0) > 1);
        var (verdict, blocker, why) = DetectorModel.ClassifyWater(
            new DetectorModel.WaterFacts(truth, first, winner, wKind, authorTruth, dup, PutBack: h[^1].Plugin != truthSnap.Plugin));

        // The truth arm: the base game's water, worldspace and ground (the definer's, where the base game has none).
        var landTruth = c.Land.FindLast(l => Base(l.Plugin)) ?? c.Land.FirstOrDefault();
        WorldWaterSnap? wsTruth = c.Interior ? null : WorldOfKind(c.Worldspace, kindOf, PluginKind.Bethesda, PluginKind.Ussep)
                                                     ?? (_worlds.TryGetValue(c.Worldspace, out var wh) && wh.Count > 0 ? wh[0] : null);
        var truthStep = Step(truthSnap.Plugin, truth, wsTruth, landTruth, !c.Interior);
        var steps = Steps(c);
        var last = steps[^1];
        bool touched = steps.Skip(1).Any(s => !Base(s.Plugin));
        var (loss, physical, missingWhy) = Lost(c, steps, touched, dup, Base, minVisible);
        return new CellWaterJudgement(c, first, truth, truthSnap.Plugin, winner, h[^1].Plugin, wKind, authorTruth, dup, verdict, blocker, why,
                                      steps, truthStep, touched, truthStep.Water, last.Water,
                                      truthStep.Water.Has ? truthStep.Shown : null, last.Water.Has ? last.Shown : null, loss, physical, missingWhy);
    }

    /// <summary>Whether the cell's water showed at some point in the load order and no longer does, and which plugin did it.</summary>
    (WaterLoss? Loss, PhysicalState Physical, string Why) Lost(CellInfo c, List<WaterStep> steps, bool touched, bool dup, Func<int, bool> isBase, float min)
    {
        var now = steps[^1];
        if (dup) return (null, PhysicalState.Unmeasured, "Two cell records share this grid square, so which one the game uses is not known.");
        if (now.Shown >= min) return (null, PhysicalState.Gone, $"The water shows over {now.Shown:P0} of the cell.");
        if (now.HeightUnknown) return (null, PhysicalState.Unmeasured, "No record states the height of this cell's water.");
        // Before "untouched": an unreadable landscape over a cell that had none adds no step, so the cell would read as untouched.
        if (now.Shown is null && c.LandWinnerUnreadable)
            return (null, PhysicalState.Unmeasured, "The winning landscape cannot be read, so whether the water shows is not known.");
        if (now.Shown is null && !touched) return (null, PhysicalState.Gone, "No mod changes this cell's water or ground.");
        if (now.Shown is null) return (null, PhysicalState.Unmeasured, "There is no landscape here to measure the water against.");
        // Water over a cell with no ground to hide it counts as showing when what went is the water itself.
        bool Showed(WaterStep s) => s.Shown is { } v ? v >= min : !now.Water.Has && s.Water.Has && !s.HeightUnknown;
        bool Hidden(WaterStep s) => s.Shown is { } v && v < min;
        int i = steps.FindLastIndex(Showed);
        if (i < 0)
            return steps.Any(s => s.Shown is null)
                ? (null, PhysicalState.Unmeasured, "Whether the water showed here before is not known.")
                : (null, PhysicalState.Gone, "No plugin's water shows here, so there is none to lose.");
        var after = steps.Skip(i + 1).First(Hidden);
        if (isBase(after.Plugin)) return (null, PhysicalState.Gone, "The base game itself leaves no water showing here.");
        return (new WaterLoss(steps[i], after, WaterOwner(c, steps[i].Plugin)), PhysicalState.Holds,
                now.Water.Has ? $"The water shows over {now.Shown:P0} of the cell." : "The cell has no water.");
    }

    /// <summary>How the water of A and B (across <paramref name="edgeOfA"/>) meets, in one state of each.</summary>
    public static WaterBorder BorderOf(WaterStep a, WaterStep b, CellEdge edgeOfA, float eps)
        => DetectorModel.Border(a.Water, b.Water, ShowsAt(a, edgeOfA), ShowsAt(b, Across(edgeOfA)), eps);

    static bool? ShowsAt(WaterStep s, CellEdge e)
        => !s.Water.Has || s.Water.Z is not { } z || s.Ground is null ? null : LandHeight.Edge(s.Ground.Heights, e).Any(g => g < z);

    static CellEdge Across(CellEdge e) => e switch { CellEdge.East => CellEdge.West, CellEdge.North => CellEdge.South, CellEdge.West => CellEdge.East, _ => CellEdge.North };

    /// <summary>The plugin whose change last turned the border of A and B into a visible mismatch, and the side it changed: the
    /// one whose water it changed, else the one whose ground. Null when the border never became one.</summary>
    public static (int Plugin, bool SideA, bool Ground)? BorderBrokenBy(CellWaterJudgement a, CellWaterJudgement b, CellEdge edgeOfA, float eps)
    {
        (int, bool, bool)? made = null; var was = WaterBorder.Dry;
        WaterStep? pa = null, pb = null;
        foreach (int p in a.Steps.Concat(b.Steps).Select(s => s.Plugin).Distinct().OrderBy(p => p))
        {
            var na = a.Steps.LastOrDefault(s => s.Plugin <= p); var nb = b.Steps.LastOrDefault(s => s.Plugin <= p);
            if (na is not null && nb is not null)
            {
                var now = BorderOf(na, nb, edgeOfA, eps);
                if (now == WaterBorder.Apart && was != WaterBorder.Apart)
                {
                    bool aw = na.Water != pa?.Water, bw = nb.Water != pb?.Water;
                    made = (p, aw || !bw && !ReferenceEquals(na, pa), !aw && !bw);
                }
                was = now;
            }
            (pa, pb) = (na, nb);
        }
        return made;
    }

    /// <summary>One edge-adjacent pair measured: the winners' edge, the plugin whose heights made the step (<paramref name="Later"/>),
    /// its view, the state before it, the textures along the edge, and the rule's verdict. <paramref name="MaxDelta"/> and
    /// <paramref name="OverEps"/> are the whole edge; <paramref name="StepDelta"/> and <paramref name="StepPoints"/> only the points
    /// where the gap is wider than the base game's own. <paramref name="BaseGame"/>: there are none, so the step is Bethesda's.
    /// <paramref name="OtherPlugin"/> last changed the other side's heights on this edge.</summary>
    public sealed record LandPairMeasure(CellInfo A, CellInfo B, CellEdge EdgeOfA, CellInfo LaterCell, CellInfo OtherCell, int Later, int OtherPlugin,
        float MaxDelta, int OverEps, float StepDelta, int StepPoints, bool BaseGame, float ViewDelta, float? PrevDelta, bool OtherSeen,
        LandSeamVerdict Verdict, SeamOrigin? Origin, SeamSight? Sight, string Why, bool TextureSeam, string TexWhy);

    /// <summary>Two gaps within this many u are the same gap; a height map steps in 8 u.</summary>
    const float SameGap = 1f;

    /// <summary>Measure the pair (A, B) where B is A's neighbour across <paramref name="edgeOfA"/> (East: B = A + (1,0);
    /// North: B = A + (0,1)). Null when either side's winning LAND gives no heights: it has none, declares none, or cannot be
    /// read. An earlier plugin's heights are not the winner's, so the pair is not measured against them.</summary>
    public static LandPairMeasure? MeasurePair(CellInfo a, CellInfo b, CellEdge edgeOfA, IReadOnlyList<HashSet<int>> closure, float eps, Func<int, PluginKind> kindOf)
    {
        if (a.WinningLand is not { } wa || b.WinningLand is not { } wb) return null;
        var edgeOfB = Across(edgeOfA);
        float[] EA(LandSnap l) => LandHeight.Edge(l.Heights, edgeOfA); float[] EB(LandSnap l) => LandHeight.Edge(l.Heights, edgeOfB);
        var ea = EA(wa); var eb = EB(wb);
        var win = DetectorModel.EdgeMismatch(ea, eb, eps);

        // Textures along the edge: A's two quadrants against B's two. Quadrant order is BottomLeft, BottomRight, TopLeft,
        // TopRight; east is BR+TR, west BL+TL, north TL+TR, south BL+BR.
        static int[] Q(CellEdge e) => e switch { CellEdge.East => new[] { 1, 3 }, CellEdge.West => new[] { 0, 2 }, CellEdge.North => new[] { 2, 3 }, _ => new[] { 0, 1 } };
        var qa = Q(edgeOfA); var qb = Q(edgeOfB);
        bool texSeam = false; var texWhy = new List<string>();
        for (int k = 0; k < 2; k++)
        {
            var ta = wa.QuadBase[qa[k]]; var tb = wb.QuadBase[qb[k]];
            if (!string.Equals(ta ?? "", tb ?? "", StringComparison.OrdinalIgnoreCase)) { texSeam = true; texWhy.Add($"{ta ?? "(none)"} | {tb ?? "(none)"}"); }
        }

        float Gap(float[]? x, float[]? y, int i) => x is null || y is null ? 0f : MathF.Abs(x[i] - y[i]);
        float Widest(float[]? x, float[]? y, IEnumerable<int> at) => at.Select(i => Gap(x, y, i)).DefaultIfEmpty(0f).Max();
        var over = Enumerable.Range(0, ea.Length).Where(i => Gap(ea, eb, i) > eps).ToList();
        if (over.Count == 0)
        {
            bool aLast = wa.Plugin >= wb.Plugin;
            var (v0, _, _, why0) = DetectorModel.LandSeam(new DetectorModel.LandSeamFacts(win.MaxDelta, 0f, null, false), eps);
            return new LandPairMeasure(a, b, edgeOfA, aLast ? a : b, aLast ? b : a, Math.Max(wa.Plugin, wb.Plugin), Math.Min(wa.Plugin, wb.Plugin),
                                       win.MaxDelta, 0, 0f, 0, false, 0f, null, false, v0, null, null, why0, texSeam, string.Join("; ", texWhy));
        }

        // The mods' part: the points where the gap is wider than the base game's own ground leaves it.
        var ba = a.Land.FindLast(l => kindOf(l.Plugin) == PluginKind.Bethesda); var bb = b.Land.FindLast(l => kindOf(l.Plugin) == PluginKind.Bethesda);
        float[]? bea = ba is null ? null : EA(ba), beb = bb is null ? null : EB(bb);
        var mods = bea is null || beb is null ? over : over.Where(i => Gap(ea, eb, i) > Gap(bea, beb, i) + SameGap).ToList();
        bool baseGame = mods.Count == 0;
        var at = baseGame ? over : mods;

        // Replay the edge in load order. The plugin that last widened the gap at those points made the step; a later plugin that
        // repaints the cell, or copies its heights, changes nothing here.
        float[]? ha = null, hb = null, beforeA = null, beforeB = null; var widened = new List<int>();
        int later = -1; bool sideA = true;
        foreach (int p in a.Land.Concat(b.Land).Select(l => l.Plugin).Distinct().OrderBy(p => p))
        {
            var na = a.Land.FindLast(l => l.Plugin == p) is { } la ? EA(la) : ha; var nb = b.Land.FindLast(l => l.Plugin == p) is { } lb ? EB(lb) : hb;
            if (na is not null && nb is not null)
            {
                var w = at.Where(i => Gap(na, nb, i) > Gap(ha, hb, i) + SameGap).ToList();
                if (w.Count > 0) { later = p; widened = w; (beforeA, beforeB) = (ha, hb); sideA = ha is null || w.Any(i => na[i] != ha[i]); }
            }
            (ha, hb) = (na, nb);
        }

        var (laterCell, otherCell) = sideA ? (a, b) : (b, a);
        float[] EL(LandSnap l) => sideA ? EA(l) : EB(l); float[] EO(LandSnap l) => sideA ? EB(l) : EA(l);
        int otherPlugin = otherCell.Land[0].Plugin;
        for (int i = 1; i < otherCell.Land.Count; i++)
            if (!EO(otherCell.Land[i]).SequenceEqual(EO(otherCell.Land[i - 1]))) otherPlugin = otherCell.Land[i].Plugin;
        // The view of the plugin that made the step: the other side as it could see it. Never saw one: it matched nothing (Blind).
        var otherSeen = LandAsSeenBy(otherCell.Land, later, closure); var own = LandAsSeenBy(laterCell.Land, later, closure);
        float view = otherSeen is null || own is null ? 0f : Widest(EL(own), EO(otherSeen), widened);
        float? prev = beforeA is null || beforeB is null ? null : Widest(beforeA, beforeB, widened);
        bool seen = otherPlugin == later || closure[later].Contains(otherPlugin);
        float step = Widest(ea, eb, at);
        var (verdict, origin, sight, why) = DetectorModel.LandSeam(new DetectorModel.LandSeamFacts(step, view, prev, seen), eps);
        return new LandPairMeasure(a, b, edgeOfA, laterCell, otherCell, later, otherPlugin, win.MaxDelta, win.OverEps, step, at.Count, baseGame, view, prev, seen,
                                   verdict, origin, sight, why, texSeam, string.Join("; ", texWhy));
    }
}
