using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>Which references each worldspace's large-reference lists (RNAM) name, as the union over every provider of
/// that worldspace: the game adds the lists up (measured 2026-10-11), and a worldspace uses its own lists only, not its
/// parent's. The harness reads the same rule for drawing (HarnessShared.LargeReferenceLists); this is the sweep's copy of
/// the read, because housecarl-core cannot reference the harness.</summary>
public sealed class WorldspaceLargeReferences
{
    readonly Dictionary<FormKey, HashSet<FormKey>> _byWorld = new();
    readonly Dictionary<FormKey, string> _names = new();

    /// <summary>Every provider's version of every worldspace in the order.</summary>
    public static WorldspaceLargeReferences InOrder(LoadOrderResolver.IndexView view)
    {
        var w = new WorldspaceLargeReferences();
        using var session = view.OpenSession();
        foreach (var (fk, _, body) in view.WinnerRecordsOfType(new[] { typeof(IWorldspaceGetter) }))
        {
            if (view.StreamTree(session, fk) is { } nodes)
                foreach (var n in nodes) w.Add(n.Record as IWorldspaceGetter);
            else w.Add(body as IWorldspaceGetter);
        }
        return w;
    }

    /// <summary>Adds one plugin file's own worldspace records (an off-order file's overrides).</summary>
    public WorldspaceLargeReferences With(ISkyrimModGetter mod)
    {
        foreach (var ws in mod.Worldspaces) Add(ws);
        return this;
    }

    /// <summary>The name of the worldspace whose lists name <paramref name="reference"/>. With <paramref name="worldspace"/>
    /// known, only that worldspace's lists count; unknown, any worldspace's list does.</summary>
    public string? ListedBy(FormKey reference, FormKey? worldspace)
    {
        if (worldspace is { } w)
            return _byWorld.TryGetValue(w, out var set) && set.Contains(reference) ? _names[w] : null;
        foreach (var (k, set) in _byWorld)
            if (set.Contains(reference)) return _names[k];
        return null;
    }

    /// <summary>Each placed reference in <paramref name="mod"/> to the worldspace it stands in (FormKey.Null for an interior
    /// cell), walking every group, so every reference counts.</summary>
    public static Dictionary<FormKey, FormKey> WorldOfRefs(ISkyrimModGetter mod)
    {
        var map = new Dictionary<FormKey, FormKey>();
        void Cell(ICellGetter c, FormKey w)
        {
            foreach (var p in c.Persistent) map.TryAdd(p.FormKey, w);
            foreach (var p in c.Temporary) map.TryAdd(p.FormKey, w);
        }
        foreach (var block in mod.Cells.Records)
            foreach (var sub in block.SubBlocks)
                foreach (var c in sub.Cells) Cell(c, FormKey.Null);
        foreach (var w in mod.Worldspaces)
        {
            if (w.TopCell is { } top) Cell(top, w.FormKey);
            foreach (var block in w.SubCells)
                foreach (var sub in block.Items)
                    foreach (var c in sub.Items) Cell(c, w.FormKey);
        }
        return map;
    }

    void Add(IWorldspaceGetter? ws)
    {
        if (ws is null) return;
        if (!_byWorld.TryGetValue(ws.FormKey, out var set)) _byWorld[ws.FormKey] = set = new HashSet<FormKey>();
        if (!string.IsNullOrEmpty(ws.EditorID) || !_names.ContainsKey(ws.FormKey))
            _names[ws.FormKey] = string.IsNullOrEmpty(ws.EditorID) ? FormIdToken.Of(ws.FormKey) : ws.EditorID!;
        foreach (var g in ws.LargeReferences)
            foreach (var r in g.References)
                if (!r.Reference.IsNull) set.Add(r.Reference.FormKey);
    }
}
