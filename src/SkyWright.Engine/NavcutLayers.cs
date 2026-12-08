using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>Which placed references are navcut boxes, from the record (item 46's recognition, its one owner since item 47):
/// a reference whose XTRI collision layer index (an INDEX into the COLL table, not a form ID) names a COLL layer flagged
/// NavmeshObstacle. blockprobe's NavcutRule and viewprobe's Markers places both ask here.</summary>
public static class NavcutLayers
{
    /// <summary>Whether a reference on collision layer <paramref name="layerIndex"/> (its XTRI; null when it has none) is a
    /// navcut box, given which layer indexes are flagged NavmeshObstacle.</summary>
    public static bool IsNavcut(uint? layerIndex, Func<uint, bool> navmeshObstacle) => layerIndex is { } i && navmeshObstacle(i);

    /// <summary>Note one plugin's COLL records into <paramref name="into"/> (index → flagged NavmeshObstacle), the later
    /// plugin winning, as the game takes them in load order.</summary>
    public static void Note(ISkyrimModGetter mod, IDictionary<uint, bool> into)
    {
        foreach (var c in mod.CollisionLayers) into[c.Index] = c.Flags.HasFlag(CollisionLayer.Flag.NavmeshObstacle);
    }
}
