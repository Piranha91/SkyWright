using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>Which placed references are navcut boxes, from the record (item 46's recognition, its one owner since item 47):
/// a reference whose XTRI collision layer index (an INDEX into the COLL table, not a form ID) names a COLL layer flagged
/// NavmeshObstacle. Every reader asks here (B12), through the one COLL table (<see cref="CollisionLayerTable"/>, B28):
/// blockprobe's NavcutRule, viewprobe's Markers places, the switch census (WorldState's SwitchIndex and OverlapIndex),
/// stateprobe's route test, proofprobe's population proof and the workbench.</summary>
public static class NavcutLayers
{
    /// <summary>Whether a reference on collision layer <paramref name="layerIndex"/> (its XTRI; null when it has none) is a
    /// navcut box, given which layer indexes are flagged NavmeshObstacle.</summary>
    public static bool IsNavcut(uint? layerIndex, Func<uint, bool> navmeshObstacle) => layerIndex is { } i && navmeshObstacle(i);

    /// <summary>Whether a COLL layer with these flags cuts the navmesh: it is flagged NavmeshObstacle.</summary>
    public static bool CutsNavmesh(CollisionLayer.Flag flags) => flags.HasFlag(CollisionLayer.Flag.NavmeshObstacle);
}
