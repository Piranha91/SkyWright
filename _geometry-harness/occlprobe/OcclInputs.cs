using System.Numerics;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Which mod a plugin belongs to, and one placed reference as the attribution rule reads it.</summary>
static class OcclMods
{
    /// <summary>The placed base every occlusion primitive is placed from (PlaneMarker).</summary>
    public static readonly FormKey PlaneMarker = FormKey.Factory("000017:Skyrim.esm");

    /// <summary>The mod of <paramref name="plugin"/> at <paramref name="path"/>: the base game's files share
    /// <paramref name="baseGame"/> (each its own name with <paramref name="officialAsMods"/>); a plugin in an MO2 mod
    /// folder is that folder; any other plugin is its own file name.</summary>
    public static string Of(string plugin, string path, string modsDir, bool officialAsMods, string baseGame) => "";   // RED STUB

    /// <summary>One plugin's version of a placed reference; an occlusion plane (a PlaneMarker with a Box or PortalBox
    /// primitive) carries its primitive placed by this version.</summary>
    public static OcclusionVersion Version(int plugin, string mod, PlacedRef r)
        => new OcclusionVersion(plugin, mod, r.Deleted, r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite,   // RED STUB: no primitive
                                r.Position, r.Rotation, r.Scale, r.Base, null);
}

/// <summary>One standing place: a station's id and its eye.</summary>
readonly record struct StandingPlace(string Id, Vector3 Pos);

/// <summary>A viewprobe --stations file (stations-&lt;worldspace&gt;.json): its worldspace and its accepted stations' eyes.</summary>
sealed record StationFile(string Path, FormKey Worldspace, IReadOnlyList<StandingPlace> Eyes)
{
    public static StationFile Read(string path) => new(path, FormKey.Null, Array.Empty<StandingPlace>());   // RED STUB
}
