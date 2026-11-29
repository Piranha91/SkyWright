using System.Numerics;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Broad-phase eligibility must never turn unread geometry into a negative answer.</summary>
static class OcclCandidates
{
    /// <summary>A partial set cannot prove exclusion: preserve an unreadable result if any source bound fails.</summary>
    public static IReadOnlyList<SphereBound>? PlaceAll(IReadOnlyList<NifShapeBound>? stored, OcclusionVersion version)
    {
        if (stored is not { Count: > 0 }) return null;
        var result = new List<SphereBound>(stored.Count);
        foreach (var source in stored)
        {
            if (SphereBound.Place(source, version.Rotation, version.Scale, version.Position) is not { } sphere) return null;
            result.Add(sphere);
        }
        return result;
    }

    public static Attribution? Evaluate(FormKey plane, FormKey content, Vector3 eye, ConvexShadow? shadow,
        OcclusionRule rule, OcclusionChains chains, Func<OcclusionVersion, IReadOnlyList<SphereBound>?> shapes, string baseGame)
    {
        // Only known shape bounds against an admitted shadow can prove this pair ineligible.
        // An unread mesh or unsupported shadow must reach the rule's explicit refusal path.
        var version = chains.Version(content, null);
        if (shadow is not null && version is { FactsComplete: true } && shapes(version) is { } bounds
            && !bounds.Any(s => shadow.Classify(s) == ShadowRelation.Inside)) return null;
        return OcclusionAttribution.Attribute(plane, content, eye, rule, chains, shapes, baseGame);
    }
}

/// <summary>Which mod a plugin belongs to, and one placed reference as the attribution rule reads it.</summary>
static class OcclMods
{
    /// <summary>The placed base every occlusion primitive is placed from (PlaneMarker).</summary>
    public static readonly FormKey PlaneMarker = FormKey.Factory("000017:Skyrim.esm");

    /// <summary>The mod of <paramref name="plugin"/> at <paramref name="path"/>: the base game's files share
    /// <paramref name="baseGame"/> (each its own name with <paramref name="officialAsMods"/>); a plugin in an MO2 mod
    /// folder is that folder; any other plugin is its own file name.</summary>
    public static string Of(string plugin, string path, string modsDir, bool officialAsMods, string baseGame)
    {
        if (BaseGamePlugins.IsBaseGame(plugin)) return officialAsMods ? plugin : baseGame;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        var parent = Path.GetDirectoryName(dir) ?? "";
        return string.Equals(Path.GetFullPath(parent).TrimEnd('\\'), Path.GetFullPath(modsDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(dir) : plugin;
    }

    /// <summary>One plugin's version of a placed reference; an occlusion plane (a PlaneMarker with a Box or PortalBox
    /// primitive) carries its primitive placed by this version.</summary>
    public static OcclusionVersion Version(int plugin, string mod, PlacedRef r)
    {
        OcclusionPrimitive? prim = null;
        if (r.Base == PlaneMarker && r.Primitive is { } x && (x.Type == "Box" || x.Type == "PortalBox"))
            prim = new OcclusionPrimitive(x.Type == "Box" ? OcclusionPrimitiveKind.Box : OcclusionPrimitiveKind.PortalBox,
                                          new Vector3(x.Bounds.X, x.Bounds.Y, x.Bounds.Z),
                                          new Vector3(r.Position.X, r.Position.Y, r.Position.Z), r.Rotation, r.Scale);
        return new OcclusionVersion(plugin, mod, r.Deleted, r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite,
                                    r.Position, r.Rotation, r.Scale, r.Base, prim);
    }
}

/// <summary>One standing place: a station's id and its eye.</summary>
readonly record struct StandingPlace(string Id, Vector3 Pos);

/// <summary>A viewprobe --stations file (stations-&lt;worldspace&gt;.json): its worldspace and its accepted stations' eyes.</summary>
sealed record StationFile(string Path, FormKey Worldspace, IReadOnlyList<StandingPlace> Eyes)
{
    public static StationFile Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        if (!root.TryGetProperty("worldspace", out var ws) || ws.GetString() is not { Length: > 0 } wsText)
            throw new InvalidDataException("it names no worldspace");
        var eyes = new List<StandingPlace>();
        foreach (var s in root.GetProperty("stations").EnumerateArray())
        {
            if (!s.TryGetProperty("accepted", out var acc) || acc.ValueKind != JsonValueKind.True) continue;
            eyes.Add(new StandingPlace(s.GetProperty("id").GetString() ?? "",
                new Vector3(s.GetProperty("x").GetSingle(), s.GetProperty("y").GetSingle(), s.GetProperty("eyeZ").GetSingle())));
        }
        return new StationFile(path, FormKey.Factory(wsText), eyes);
    }
}
