using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>Which placed references are navcut boxes, from the record (item 46's recognition, its one owner since item 47):
/// a reference whose XTRI collision layer index (an INDEX into the COLL table, not a form ID) names a COLL layer flagged
/// NavmeshObstacle. Every reader asks here (B12): blockprobe's NavcutRule and its COLL table, viewprobe's Markers places, the
/// switch census (WorldState's SwitchIndex and OverlapIndex's COLL table), stateprobe's route test, proofprobe's population
/// proof and the workbench's record read through the server.</summary>
public static class NavcutLayers
{
    /// <summary>Whether a reference on collision layer <paramref name="layerIndex"/> (its XTRI; null when it has none) is a
    /// navcut box, given which layer indexes are flagged NavmeshObstacle.</summary>
    public static bool IsNavcut(uint? layerIndex, Func<uint, bool> navmeshObstacle) => layerIndex is { } i && navmeshObstacle(i);

    /// <summary>Whether a COLL layer with these flags cuts the navmesh: it is flagged NavmeshObstacle.</summary>
    public static bool CutsNavmesh(CollisionLayer.Flag flags) => flags.HasFlag(CollisionLayer.Flag.NavmeshObstacle);

    /// <summary>The same, from the flags as text (a record read through the server: "NavmeshObstacle, Trigger" or a number);
    /// false when the text names no flags.</summary>
    public static bool CutsNavmesh(string? flagsText) =>
        flagsText is { Length: > 0 } t && Enum.TryParse<CollisionLayer.Flag>(t, ignoreCase: true, out var f) && CutsNavmesh(f);

    /// <summary>Note one plugin's COLL records into <paramref name="into"/> (index → flagged NavmeshObstacle), the later
    /// plugin winning, as the game takes them in load order.</summary>
    public static void Note(ISkyrimModGetter mod, IDictionary<uint, bool> into)
    {
        foreach (var c in mod.CollisionLayers) into[c.Index] = CutsNavmesh(c.Flags);
    }
}
