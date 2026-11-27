using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// RED STUB (unit 2, first commit): Attribute answers nothing yet.
// WHO MADE A PLANE HIDE AN OBJECT: the occlusion check's attribution rule (GATE-A-ADDENDUM.md, "Finding 3, revised").
// One owner; occlprobe calls it. A candidate needs BOTH mods: hidden in the full order, not hidden without the plane's
// mod, and not hidden without the content's mod. "Without a mod" is the last version of the record among the plugins
// that are not that mod's (the version chain), so the one load order decides it. An earlier version that still hides
// re-attributes that side to the earlier version's mod. Inside is the render's own test: a shape's stored sphere Inside
// the plane's shadow (OcclusionRule.Shadow, ConvexShadow.Classify).

/// <summary>One plugin's version of a placed record. <paramref name="Plugin"/> is its load-order index;
/// <paramref name="Mod"/> the mod that plugin belongs to (the base game's files share one label, the caller's).
/// <paramref name="Primitive"/> is set for an occlusion plane, already placed by this version (its position, rotation and
/// scale); <paramref name="Base"/> for content.</summary>
public sealed record OcclusionVersion(int Plugin, string Mod, bool Deleted, bool InitiallyDisabled, FormKey? EnableParent,
                                      bool Opposite, Vec3 Position, Vec3 Rotation, float Scale, FormKey? Base,
                                      OcclusionPrimitive? Primitive);

/// <summary>Every plugin's version of every record the rule reads, in load order, and which plugins master which.</summary>
public sealed class OcclusionChains
{
    readonly Dictionary<FormKey, List<OcclusionVersion>> _chains = new();
    readonly Dictionary<int, HashSet<string>> _masterMods = new();

    /// <summary>Record <paramref name="v"/> as the next version of <paramref name="key"/>. Call in load order.</summary>
    public void Add(FormKey key, OcclusionVersion v)
    {
        if (!_chains.TryGetValue(key, out var list)) _chains[key] = list = new List<OcclusionVersion>();
        list.Add(v);
    }

    /// <summary>The mods whose plugins <paramref name="plugin"/> lists as masters (for the stated approximation).</summary>
    public void SetMasterMods(int plugin, IEnumerable<string> mods) => _masterMods[plugin] = new HashSet<string>(mods, StringComparer.Ordinal);

    public IReadOnlyList<OcclusionVersion>? Of(FormKey key) => _chains.TryGetValue(key, out var l) ? l : null;
    public IEnumerable<FormKey> Keys => _chains.Keys;

    /// <summary>The last version among plugins whose mod is not in <paramref name="without"/>; null when none.</summary>
    public OcclusionVersion? Version(FormKey key, IReadOnlySet<string>? without)
    {
        if (!_chains.TryGetValue(key, out var list)) return null;
        for (int i = list.Count - 1; i >= 0; i--)
            if (without is null || !without.Contains(list[i].Mod)) return list[i];
        return null;
    }

    /// <summary>Whether <paramref name="v"/> comes from a plugin that masters one of the removed mods (kept although the
    /// game would not load it without them: the approximation the rule states).</summary>
    public bool FromDependent(OcclusionVersion v, IReadOnlySet<string> without)
        => _masterMods.TryGetValue(v.Plugin, out var m) && m.Overlaps(without);
}

/// <summary>The rule's answer for one (plane, content reference, view).</summary>
public enum AttributionKind { NotHidden, Candidate, Counted, CannotTell }

/// <summary><paramref name="Reason"/> is one of the <see cref="OcclusionAttribution"/> constants.
/// <paramref name="ViaDependent"/>: an earlier version the answer rests on came from a plugin that masters a removed mod.</summary>
public sealed record Attribution(AttributionKind Kind, string? PlaneMod, string? ContentMod, string Reason, bool ViaDependent = false);

public static class OcclusionAttribution
{
    public const string NotHiddenText = "not hidden in the full order";
    public const string CandidateText = "hidden by the combination of the two mods";
    public const string ModPlaneOverBase = "a mod's plane over base game content";
    public const string BasePlaneOverMod = "a base game plane over a mod's content";
    public const string BaseOverBase = "a base game plane over base game content";
    public const string OwnPlane = "a mod's own plane over its own content";
    public const string RuleRefuses = "cannot tell: the rule refuses this plane from here";
    public const string ModelUnread = "cannot tell: the object's model could not be read";
    public const string EnableUnresolved = "cannot tell: the enable chain does not resolve";

    /// <summary>The rule for plane <paramref name="plane"/> over content <paramref name="content"/> from
    /// <paramref name="eye"/>. <paramref name="shapes"/> gives the world spheres of a content version's shapes (its base's
    /// stored NIF spheres placed by the version), or null when the model cannot be read. <paramref name="baseGame"/> is the
    /// mod label the caller gives the base game's files.</summary>
    public static Attribution Attribute(FormKey plane, FormKey content, Vector3 eye, OcclusionRule rule, OcclusionChains chains,
                                        Func<OcclusionVersion, IReadOnlyList<SphereBound>?> shapes, string baseGame)
        => new(AttributionKind.CannotTell, null, null, "red stub");   // RED STUB: the rule follows
}
