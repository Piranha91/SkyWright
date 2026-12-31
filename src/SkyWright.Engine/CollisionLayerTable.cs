using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>The load order's collision layer (COLL) table, by INDEX: the number a placed reference's XTRI carries, which is
/// not a form ID (B12, B28/C12). The one place SkyWright reads COLL records: blockprobe, the overlap index (and through it the
/// switch census and stateprobe), proofprobe, viewprobe, strandprobe and the workbench all build their table here. Note the
/// plugins in load order: a later COLL record with the same index replaces the earlier one, as the game takes them.
/// Whether a layer cuts the navmesh is <see cref="NavcutLayers"/>'s rule.</summary>
public sealed class CollisionLayerTable
{
    /// <summary>One collision layer under the winner: its record, editor id, flags (kept as their number, so a copied table
    /// holds no Mutagen type: viewprobe's prepared cells refuse one) and the records it collides with.</summary>
    public sealed record Layer(uint Index, FormKey FormKey, string? EditorId, uint FlagBits, IReadOnlyList<FormKey> CollidesWith)
    {
        public CollisionLayer.Flag Flags => (CollisionLayer.Flag)FlagBits;
        /// <summary>Flagged NavmeshObstacle: a reference on this layer is a navcut box (<see cref="NavcutLayers.CutsNavmesh(CollisionLayer.Flag)"/>).</summary>
        public bool NavmeshObstacle => NavcutLayers.CutsNavmesh(Flags);
        public bool TriggerVolume => Flags.HasFlag(CollisionLayer.Flag.TriggerVolume);
        public bool Sensor => Flags.HasFlag(CollisionLayer.Flag.Sensor);
    }

    readonly Dictionary<uint, Layer> _layers = new();

    /// <summary>Every layer, by index.</summary>
    public IReadOnlyDictionary<uint, Layer> Layers => _layers;

    /// <summary>Note one COLL record; a later call for the same index wins.</summary>
    public void Note(ICollisionLayerGetter c) =>
        Note(new Layer(c.Index, c.FormKey, c.EditorID, (uint)c.Flags, (c.CollidesWith ?? []).Select(l => l.FormKey).ToList()));

    /// <summary>Note a layer already read (a copied table, a test's layer); a later call for the same index wins.</summary>
    public void Note(Layer layer) => _layers[layer.Index] = layer;

    /// <summary>Note one plugin's COLL records.</summary>
    public void Note(ISkyrimModGetter mod)
    {
        foreach (var c in mod.CollisionLayers) Note(c);
    }

    /// <summary>Let the bodies of two layers touch, in both records: for a made load order's own COLL records.</summary>
    public static void LetTouch(CollisionLayer a, CollisionLayer b)
    {
        (a.CollidesWith ??= new()).Add(new FormLink<ICollisionLayerGetter>(b.FormKey));
        if (!ReferenceEquals(a, b)) (b.CollidesWith ??= new()).Add(new FormLink<ICollisionLayerGetter>(a.FormKey));
    }

    /// <summary>The table of a load order: each plugin's COLL records noted in order.</summary>
    public static CollisionLayerTable Of(IEnumerable<ISkyrimModGetter> modsInLoadOrder)
    {
        var t = new CollisionLayerTable();
        foreach (var m in modsInLoadOrder) t.Note(m);
        return t;
    }

    public bool TryGet(uint index, out Layer layer) => _layers.TryGetValue(index, out layer!);

    /// <summary>Whether the layer at this index cuts the navmesh; false for an index the table does not hold.</summary>
    public bool CutsNavmesh(uint index) => _layers.TryGetValue(index, out var l) && l.NavmeshObstacle;

    /// <summary>Whether a reference on collision layer <paramref name="layerIndex"/> (its XTRI; null when it has none) is a
    /// navcut box.</summary>
    public bool IsNavcut(uint? layerIndex) => NavcutLayers.IsNavcut(layerIndex, CutsNavmesh);

    public void Clear() => _layers.Clear();

    /// <summary>A copy: the same layers, its own table and lists.</summary>
    public CollisionLayerTable Copy()
    {
        var t = new CollisionLayerTable();
        foreach (var l in _layers.Values) t.Note(l with { CollidesWith = l.CollidesWith.ToList() });
        return t;
    }
}
