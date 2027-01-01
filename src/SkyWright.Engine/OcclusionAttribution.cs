using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHO MADE A PLANE HIDE AN OBJECT: the occlusion check's attribution rule (GATE-A-ADDENDUM.md, "Finding 3, revised").
// One owner; occlprobe calls it. A candidate needs BOTH mods: hidden in the full order, not hidden without the plane's
// mod, and not hidden without the content's mod. "Without a mod" is the last version of the record among the plugins
// that are not that mod's (the version chain), so the one load order decides it. An earlier version that still hides
// re-attributes that side to the earlier version's mod. Inside is the render's own test: a shape's stored sphere Inside
// the plane's shadow (OcclusionRule.Shadow, ConvexShadow.Classify).

/// <summary>One plugin's version of a placed record. <paramref name="Plugin"/> is its load-order index;
/// <paramref name="Mod"/> the mod that plugin belongs to (the base game's files share one label, the caller's).
/// <paramref name="Primitive"/> is set for an occlusion plane, already placed by this version (its position, rotation and
/// scale); <paramref name="Base"/> for content. <paramref name="FactsComplete"/> is false when a reader has a record
/// header but cannot supply placement/enable facts; an explicit deletion still establishes absence.</summary>
public sealed record OcclusionVersion(int Plugin, string Mod, bool Deleted, bool InitiallyDisabled, FormKey? EnableParent,
                                      bool Opposite, Vec3 Position, Vec3 Rotation, float Scale, FormKey? Base,
                                      OcclusionPrimitive? Primitive, bool FactsComplete = true)
{
    public static readonly FormKey PlaneMarker = FormKey.Factory("000017:Skyrim.esm");

    /// <summary>Project the shared placement facts into the attribution rule's input.</summary>
    public static OcclusionVersion FromPlacement(int plugin, string mod, PlacedRef r)
    {
        OcclusionPrimitive? primitive = null;
        if (r.Base == PlaneMarker && r.Primitive is { } x && x.Type is "Box" or "PortalBox")
            primitive = new(x.Type == "Box" ? OcclusionPrimitiveKind.Box : OcclusionPrimitiveKind.PortalBox,
                new(x.Bounds.X, x.Bounds.Y, x.Bounds.Z), new(r.Position.X, r.Position.Y, r.Position.Z), r.Rotation, r.Scale);
        return new(plugin, mod, r.Deleted, r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite,
            r.Position, r.Rotation, r.Scale, r.Base, primitive);
    }
}

/// <summary>Every plugin's version of every record the rule reads, in load order, and which plugins master which.</summary>
public sealed class OcclusionChains
{
    readonly Dictionary<FormKey, List<OcclusionVersion>> _chains = new();
    readonly Dictionary<int, HashSet<string>> _masterMods = new();
    Dictionary<FormKey, IReadOnlyList<OcclusionVersion>>? _frozen;

    /// <summary>Finish this snapshot before sharing it with discovery and viewpoint workers.</summary>
    public OcclusionChains Freeze()
    {
        if (_frozen is not null) return this;
        _frozen = _chains.ToDictionary(kv => kv.Key,
            kv => (IReadOnlyList<OcclusionVersion>)Array.AsReadOnly(kv.Value.ToArray()));
        _chains.Clear();
        return this;
    }

    void RequireBuilding()
    {
        if (_frozen is not null)
            throw new InvalidOperationException("The occlusion snapshot is frozen; build a new snapshot for changed inputs.");
    }

    /// <summary>Record <paramref name="v"/> as the next version of <paramref name="key"/>. Call in load order.</summary>
    public void Add(FormKey key, OcclusionVersion v)
    {
        RequireBuilding();
        if (!_chains.TryGetValue(key, out var list)) _chains[key] = list = new List<OcclusionVersion>();
        list.Add(v);
    }

    /// <summary>The mods whose plugins <paramref name="plugin"/> lists as masters (for the stated approximation).</summary>
    public void SetMasterMods(int plugin, IEnumerable<string> mods)
    {
        RequireBuilding();
        _masterMods[plugin] = new HashSet<string>(mods, StringComparer.Ordinal);
    }

    public IReadOnlyList<OcclusionVersion>? Of(FormKey key) => _frozen is not null ? _frozen.GetValueOrDefault(key)
        : _chains.TryGetValue(key, out var l) ? l : null;
    public IEnumerable<FormKey> Keys => _frozen is not null ? _frozen.Keys : _chains.Keys;

    /// <summary>The last version among plugins whose mod is not in <paramref name="without"/>; null when none.</summary>
    public OcclusionVersion? Version(FormKey key, IReadOnlySet<string>? without)
    {
        if (Of(key) is not { } list) return null;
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

/// <summary>A diagnostic observation from the rule itself, in evaluation order. It is not a second verdict or a
/// loadable-order simulation. Removed mods and the version retained by that approximation are explicit.</summary>
public sealed record OcclusionAttributionStep(string Stage, IReadOnlyList<string> RemovedMods,
    OcclusionVersion? Version, string Outcome, bool ViaDependent);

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
    public const string RecordUnread = "cannot tell: a required record has no placement facts";

    /// <summary>The rule for plane <paramref name="plane"/> over content <paramref name="content"/> from
    /// <paramref name="eye"/>. <paramref name="shapes"/> gives the world spheres of a content version's shapes (its base's
    /// stored NIF spheres placed by the version), or null when the model cannot be read. <paramref name="baseGame"/> is the
    /// mod label the caller gives the base game's files.</summary>
    public static Attribution Attribute(FormKey plane, FormKey content, Vector3 eye, OcclusionRule rule, OcclusionChains chains,
                                        Func<OcclusionVersion, IReadOnlyList<SphereBound>?> shapes, string baseGame,
                                        Action<OcclusionAttributionStep>? observe = null)
    {
        void Note(string stage, OcclusionVersion? version, IReadOnlySet<string>? removed, string outcome)
        {
            if (observe is null) return;
            observe(new(stage, Array.AsReadOnly(removed?.OrderBy(m => m, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>()),
                version, outcome, version is not null && removed is not null && chains.FromDependent(version, removed)));
        }
        var p = chains.Version(plane, null);
        var r = chains.Version(content, null);
        if (p is { Deleted: true } || r is { Deleted: true })
        {
            Note("full", p is { Deleted: true } ? p : r, null, "deleted");
            return new(AttributionKind.NotHidden, p?.Mod, r?.Mod, NotHiddenText);
        }
        if (Incomplete(p) || Incomplete(r))
        {
            Note("full", Incomplete(p) ? p : r, null, "record unread");
            return new(AttributionKind.CannotTell, p?.Mod, r?.Mod, RecordUnread);
        }
        if (p?.Primitive is null || r is null)
        {
            Note("full", r, null, "plane or content absent");
            return new(AttributionKind.NotHidden, null, null, NotHiddenText);
        }
        var pe = Enabled(plane, p, chains, null);
        var re = Enabled(content, r, chains, null);
        Note("plane enable", p, null, pe is null ? "unresolved" : pe.Value ? "enabled" : "disabled");
        Note("content enable", r, null, re is null ? "unresolved" : re.Value ? "enabled" : "disabled");
        if (pe is null || re is null) return new(AttributionKind.CannotTell, p.Mod, r.Mod, EnableUnresolved);
        if (pe == false || re == false) return new(AttributionKind.NotHidden, p.Mod, r.Mod, NotHiddenText);
        var full = Inside(p, r, eye, rule, shapes);
        Note("full", r, null, full.Outcome);
        if (full.Refused) return new(AttributionKind.CannotTell, p.Mod, r.Mod, RuleRefuses);
        if (full.Unread) return new(AttributionKind.CannotTell, p.Mod, r.Mod, ModelUnread);
        if (!full.Hit) return new(AttributionKind.NotHidden, p.Mod, r.Mod, NotHiddenText);

        bool viaDependent = false;
        // the plane's side: without the plane's mod, does the (winning) object stay hidden? then the earlier version's mod
        string planeMod = p.Mod;
        var gone = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            gone.Add(planeMod);
            var earlier = chains.Version(plane, gone);
            if (Incomplete(earlier))
            {
                Note("without plane mod", earlier, gone, "record unread");
                return new(AttributionKind.CannotTell, planeMod, r.Mod, RecordUnread);
            }
            if (earlier?.Primitive is null) { Note("without plane mod", earlier, gone, "plane absent"); break; }
            var ee = Enabled(plane, earlier, chains, gone);
            if (ee != true) Note("without plane mod", earlier, gone, ee is null ? "enable unresolved" : "disabled");
            if (ee is null) return new(AttributionKind.CannotTell, planeMod, r.Mod, EnableUnresolved);
            if (ee == false) break;
            var still = Inside(earlier, r, eye, rule, shapes);
            Note("without plane mod", earlier, gone, still.Outcome);
            if (still.Unread) return new(AttributionKind.CannotTell, planeMod, r.Mod, ModelUnread);
            // Necessity needs a supported negative counterfactual, not an earlier shape the rule cannot judge.
            if (still.Refused) return new(AttributionKind.CannotTell, planeMod, r.Mod, RuleRefuses);
            if (!still.Hit) break;
            viaDependent |= chains.FromDependent(earlier, gone);
            planeMod = earlier.Mod;          // the hiding does not need planeMod: re-attribute to the earlier version's mod
        }
        // the content's side: without the content's mod, is the object still hidden by the (winning) plane?
        string contentMod = r.Mod;
        gone = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            gone.Add(contentMod);
            var earlier = chains.Version(content, gone);
            if (Incomplete(earlier))
            {
                Note("without content mod", earlier, gone, "record unread");
                return new(AttributionKind.CannotTell, planeMod, contentMod, RecordUnread);
            }
            if (earlier is null) { Note("without content mod", null, gone, "content absent"); break; }
            var ee = Enabled(content, earlier, chains, gone);
            if (ee != true) Note("without content mod", earlier, gone, ee is null ? "enable unresolved" : "disabled");
            if (ee is null) return new(AttributionKind.CannotTell, planeMod, contentMod, EnableUnresolved);
            if (ee == false) break;
            var still = Inside(p, earlier, eye, rule, shapes);
            Note("without content mod", earlier, gone, still.Outcome);
            if (still.Unread) return new(AttributionKind.CannotTell, planeMod, contentMod, ModelUnread);
            if (!still.Hit) break;
            viaDependent |= chains.FromDependent(earlier, gone);
            contentMod = earlier.Mod;        // the hiding does not need contentMod
        }
        // Something another mod switches on through its enable parent needs that mod too. Each side is then held by its
        // own record's mod and by the mod whose change to a switch keeps it enabled. Copies of a switch change nothing.
        var (planeEnabler, planeSwitchRead) = EnablerOf(plane, p, chains, "plane", Note);
        if (!planeSwitchRead) return new(AttributionKind.CannotTell, planeMod, contentMod, EnableUnresolved);
        var (contentEnabler, contentSwitchRead) = EnablerOf(content, r, chains, "content", Note);
        if (!contentSwitchRead) return new(AttributionKind.CannotTell, planeMod, contentMod, EnableUnresolved);
        // Two different mods, one needed on each side, make a candidate. The enabler is named first: without it the
        // record is there and does nothing.
        var planeNeeds = Needs(planeEnabler, planeMod); var contentNeeds = Needs(contentEnabler, contentMod);
        foreach (string ours in planeNeeds)
            foreach (string theirs in contentNeeds)
                if (ours != theirs) return new(AttributionKind.Candidate, ours, theirs, CandidateText, viaDependent);
        planeMod = planeNeeds.FirstOrDefault() ?? planeMod; contentMod = contentNeeds.FirstOrDefault() ?? contentMod;
        IReadOnlyList<string> Needs(string? enabler, string owner)
            => new[] { enabler, owner }.OfType<string>().Where(m => m != baseGame).Distinct(StringComparer.Ordinal).ToArray();
        bool pb = planeMod == baseGame, cb = contentMod == baseGame;
        if (pb && cb) return new(AttributionKind.Counted, planeMod, contentMod, BaseOverBase, viaDependent);
        if (cb) return new(AttributionKind.Counted, planeMod, contentMod, ModPlaneOverBase, viaDependent);
        if (pb) return new(AttributionKind.Counted, planeMod, contentMod, BasePlaneOverMod, viaDependent);
        return new(AttributionKind.Counted, planeMod, contentMod, OwnPlane, viaDependent);
    }

    static bool Incomplete(OcclusionVersion? version) => version is { Deleted: false, FactsComplete: false };

    readonly record struct InsideResult(bool Hit, bool Refused, bool Unread)
    {
        public string Outcome => Refused ? "rule refuses" : Unread ? "model unread" : Hit ? "hidden" : "outside";
    }

    static InsideResult Inside(OcclusionVersion plane, OcclusionVersion content, Vector3 eye, OcclusionRule rule,
                      Func<OcclusionVersion, IReadOnlyList<SphereBound>?> shapes)
    {
        var (shadow, issue) = rule.Shadow(plane.Primitive!.Value, eye);
        if (shadow is null) return new(false, issue is not null, false);
        var spheres = shapes(content);
        if (spheres is null) return new(false, false, true);
        foreach (var s in spheres)
            if (shadow.Classify(s) == ShadowRelation.Inside) return new(true, false, false);
        return new(false, false, false);
    }

    /// <summary>The mod whose change to a switch on <paramref name="key"/>'s enable-parent chain keeps it enabled, nearest
    /// switch first; null when no mod's change does. The versions of a switch are taken away from the last one back, so a
    /// mod that only copied it is passed over. <c>Read</c> is false when an earlier state does not resolve.</summary>
    static (string? Mod, bool Read) EnablerOf(FormKey key, OcclusionVersion v, OcclusionChains chains, string side,
        Action<string, OcclusionVersion?, IReadOnlySet<string>?, string> note)
    {
        var seen = new HashSet<FormKey> { key };
        for (var at = v.EnableParent; at is { } k && k.ID != EnableState.PlayerRefId && seen.Add(k) && chains.Version(k, null) is { } last; at = last.EnableParent)
        {
            var gone = new HashSet<string>(StringComparer.Ordinal);
            // A switch with no earlier version is new, not changed: nothing says what the reference did without it.
            for (var version = last; ; )
            {
                gone.Add(version.Mod);
                if (chains.Version(k, gone) is not { } earlier) break;
                var on = Enabled(key, v, chains, gone);
                note($"without {side} enabler mod", v, gone, on is null ? "enable unresolved" : on.Value ? "enabled" : "disabled");
                if (on is null) return (null, false);
                if (on == false) return (version.Mod, true);
                version = earlier;
            }
        }
        return (null, true);
    }

    /// <summary>The version's runtime enable state with every other reference on its parent chain taken without the same
    /// mods: true / false, or null when the chain does not resolve (EnableState's own fallback is not trusted).</summary>
    static bool? Enabled(FormKey key, OcclusionVersion v, OcclusionChains chains, IReadOnlySet<string>? without)
    {
        if (v.Deleted) return false;
        EnableFacts? Facts(FormKey k)
        {
            var x = k == key ? v : chains.Version(k, without);
            if (x is null || Incomplete(x)) return null;
            // A deleted parent cannot inherit an enabled state from its own parent.
            return x.Deleted ? new EnableFacts(true, null, false) : new EnableFacts(x.InitiallyDisabled, x.EnableParent, x.Opposite);
        }
        var res = EnableState.Resolve(key, Facts);
        return res.Resolved ? res.Enabled : null;
    }
}
