using System.Numerics;
using SkyRender;
using SkyRender.Character;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

namespace ViewProbe;

// OCCLUSION PLANES — the engine's culling volumes, drawn as what they are.
//
// WHAT ONE IS, IN THE RECORDS. A placed object (REFR) whose base is the PlaneMarker static
// (000017:Skyrim.esm). The base carries the Is-Marker flag, so the engine never draws it and the
// marker filter drops it from the scene — which is why planes are invisible in viewprobe and in
// game alike, and why this file exists. The GEOMETRY is the ref's XPRM primitive: a PortalBox whose
// Bounds are (width, 2, height) — a two-unit-thick slab standing in the ref's local X–Z plane — or
// a Box with real thickness, whose culling semantics are a separate question for the game. Bounds
// are FULL extents about the ref's position: every unaltered vanilla plane that also carries the
// CK-era OcclusionPlane subrecord stores exactly Bounds.X/2 and Bounds.Z/2 there as Width and
// Height (measured 2026-09-04 over the rows that carry both; the Dragonborn and one Dawnguard row
// disagree because that subrecord went stale when the plane was resized — which is also why it is
// never read here). Placement is the REFR convention, SpatialOverlap.RefrRotation, never EulerZyx.
//
// PROVENANCE — who put the plane there — is the colour, because the audit this instrument serves
// asks about planes a location mod added, moved, or left standing in a cell it rearranged:
//   vanilla    defined by a Bethesda master, never changed, in a cell no mod touches;
//   inherited  the same plane, unchanged, in a cell a mod contests — the "left standing" candidate;
//   added      defined by a mod;
//   moved      an override changed its placement, extent, kind or enable flag — whoever did it.
// The history is the walk's own: every plugin's version of every PlaneMarker ref, in load order,
// compared with the version before it, on the changed-only rule PlacementHistory uses.

enum PlaneKind { PortalBox, Box }
enum PlaneProvenance { Vanilla, Inherited, Added, Moved }

// ORIGIN (item 60) — what the CHECKED MOD did to the plane, which is what the view's edges tell. It comes from the
// scene's own records alone, never from a plugin's name: which plugin first defines the plane, who changed it last in
// load order (the version that wins), the checked plugins' own headers (their masters) and whether a checked plugin
// places references in the plane's cell. PROVENANCE above is the planes report's older reading and is left as it was.
//   added      a checked plugin defines it;
//   moved      a checked plugin changed it (place, size, shape or switch), whether or not a later mod changed it again;
//   inherited  defined by a master of a checked plugin, unchanged by the checked mod, in a cell the checked mod edits;
//   standing   anything else, and every plane when no mod is checked.
enum PlaneOrigin { Standing, Inherited, Added, Moved }

/// <summary>Item 60, R63: which plugins place references in each cell the scene draws (the target and its ring), by the
/// records alone. A plane is judged against the cell it stands in, never against the cell the scene was opened on: the scene
/// draws a ring of cells, and a recentre moves among them without building the planes again.</summary>
sealed class PlanePlacers
{
    // R95: who places references is kept by PLACE: an interior cell, or an exterior grid square of a worldspace. An
    // ordinary reference counts at its holding cell's square; a worldspace's persistent reference, which the one persistent
    // cell holds wherever it stands (that cell "lies" at grid 0,0), counts at the square of its own position.
    readonly record struct Place(FormKey Cell, FormKey Worldspace, int X, int Y);
    readonly Dictionary<Place, HashSet<string>> _by = new();
    readonly Dictionary<FormKey, Place> _placeOf = new();

    static Place Square(FormKey ws, float x, float y) => new(FormKey.Null, ws, (int)MathF.Floor(x / 4096f), (int)MathF.Floor(y / 4096f));

    /// <summary>The cells the walk hands over that count: every cell of the target's worldspace (an edge or large-list
    /// reference admitted from beyond the ring is judged in its own square, and a persistent reference anywhere counts where
    /// it stands), and the target and ring cells (an interior target). Program.cs's walk calls exactly this, after
    /// <see cref="WinningRefWalk.Classify"/>.</summary>
    public void ObserveWalked(CellPlacements cp, string plugin, bool isTarget, bool inRing, FormKey targetWorldspace)
    {
        if (isTarget || inRing || (!cp.Interior && !targetWorldspace.IsNull && cp.Worldspace == targetWorldspace)) Observe(cp, plugin);
    }

    /// <summary>One drawn cell of one plugin that places references in it.</summary>
    public void Observe(CellPlacements cp, string plugin)
    {
        bool exterior = !cp.Interior && !cp.Worldspace.IsNull;
        // the persistent cell holds only persistent references and lies nowhere; any other exterior cell lies at its grid
        bool persistentCell = exterior && cp.Refs.Count > 0 && cp.Refs.All(r => r.Persistent);
        Place own = exterior && cp.Grid is { } g && !persistentCell ? new(FormKey.Null, cp.Worldspace, g.X, g.Y) : new(cp.Cell, FormKey.Null, 0, 0);
        if (!persistentCell) _placeOf[cp.Cell] = own;
        foreach (var r in cp.Refs)
            Add(exterior && r.Persistent ? Square(cp.Worldspace, r.Position.X, r.Position.Y) : own, plugin);
    }

    void Add(Place p, string plugin)
    {
        if (!_by.TryGetValue(p, out var set)) _by[p] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.Add(plugin);
    }

    public void Clear() { _by.Clear(); _placeOf.Clear(); }

    /// <summary>Owned copy for a prepared cell.</summary>
    public PlanePlacers Copy()
    {
        var c = new PlanePlacers();
        foreach (var (k, v) in _by) c._by[k] = new HashSet<string>(v, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in _placeOf) c._placeOf[k] = v;
        return c;
    }

    /// <summary>Whether a checked plugin places references where the plane stands: a persistent plane of a worldspace at
    /// the square of its position; any other plane at its holding cell's place.</summary>
    public bool EditedBy(PlacedRef plane, FormKey recordCell, FormKey worldspace, bool interior, IReadOnlySet<string> checkedPlugins)
    {
        Place at = !interior && plane.Persistent && !worldspace.IsNull ? Square(worldspace, plane.Position.X, plane.Position.Y)
                 : _placeOf.TryGetValue(recordCell, out var p) ? p : new(recordCell, FormKey.Null, 0, 0);
        return _by.TryGetValue(at, out var s) && s.Overlaps(checkedPlugins);
    }
}

/// <summary>Item 60, V2-1: the checked mod as the scene is told it. <c>--checked</c>: its plugins. <c>--checked-masters</c>:
/// their masters all the way down the chain, as the scan's scope reads them; an empty value is a known empty set (a plugin
/// with no master, or every master itself checked), never a missing one. <c>--checked-masters-unread</c>: a header on the
/// way down could not be read, so the masters may be more than those given (Codex Q8: the scene still opens, and a plane that
/// may be from an unread master says so on its hover and in the key).</summary>
sealed class CheckedScope
{
    public readonly HashSet<string> Plugins = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The masters given, or null when <c>--checked-masters</c> was not given at all.</summary>
    public HashSet<string>? Masters { get; private set; }
    public bool MastersUnread { get; private set; }

    public CheckedScope() { }
    public CheckedScope(IEnumerable<string> plugins, IEnumerable<string>? masters, bool mastersUnread = false)
    {
        Plugins.UnionWith(plugins);
        if (masters is not null) Masters = new HashSet<string>(masters, StringComparer.OrdinalIgnoreCase);
        MastersUnread = mastersUnread;
    }

    public const string PluginsFlag = "--checked", MastersFlag = "--checked-masters", UnreadFlag = "--checked-masters-unread";

    static IEnumerable<string> Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Read one of the three options at <paramref name="i"/> (viewprobe's argument loop calls this); false when the
    /// argument is none of them.</summary>
    public bool Take(IReadOnlyList<string> args, ref int i)
    {
        if (args[i] == UnreadFlag) { MastersUnread = true; return true; }
        if (i + 1 >= args.Count) return false;
        if (args[i] == PluginsFlag) { Plugins.UnionWith(Names(args[++i])); return true; }
        if (args[i] == MastersFlag) { (Masters ??= new(StringComparer.OrdinalIgnoreCase)).UnionWith(Names(args[++i])); return true; }
        return false;
    }

    /// <summary>The three options read from a whole command line, as viewprobe's loop reads them.</summary>
    public static CheckedScope Read(IReadOnlyList<string> args)
    {
        var s = new CheckedScope();
        for (int i = 0; i < args.Count; i++) s.Take(args, ref i);
        return s;
    }

    /// <summary>Why the scene refuses: checked plugins came with no <c>--checked-masters</c> at all; null otherwise.</summary>
    public string? Refusal => Plugins.Count > 0 && Masters is null ? MissingMasters : null;

    public const string MissingMasters = "--checked was given without --checked-masters, so the planes from the checked mod's masters cannot be told apart; "
                                       + "give its masters with --checked-masters (an empty value when it has none), or leave out --checked.";

    /// <summary>The masters, empty when none were given.</summary>
    public IReadOnlySet<string> MasterSet => Masters ?? (IReadOnlySet<string>)new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

static class PlaneOrigins
{
    /// <summary>The plane's origin against the checked mod (see the header above). <paramref name="checkedPlugins"/> and
    /// <paramref name="masters"/> by file name, any case.</summary>
    public static PlaneOrigin Classify(string definedBy, IEnumerable<string> changedBy, IReadOnlySet<string> checkedPlugins,
                                       IReadOnlySet<string> masters, bool cellEditedByChecked)
        => checkedPlugins.Count == 0 ? PlaneOrigin.Standing
         : checkedPlugins.Contains(definedBy) ? PlaneOrigin.Added
         : changedBy.Any(checkedPlugins.Contains) ? PlaneOrigin.Moved
         : masters.Contains(definedBy) && cellEditedByChecked ? PlaneOrigin.Inherited
         : PlaneOrigin.Standing;

    /// <summary>One plane of the scene, judged against the cell it stands in (R63): what the scene asks for every plane it
    /// draws, the target cell's and the ring's alike.</summary>
    public static PlaneOrigin Of(PlacedRef plane, PlaneHistory? history, FormKey recordCell, FormKey worldspace, bool interior,
                                 PlanePlacers placers, IReadOnlySet<string> checkedPlugins, IReadOnlySet<string> masters)
        => Of(plane, history, recordCell, worldspace, interior, placers, new CheckedScope(checkedPlugins, masters)).Origin;

    /// <summary>V2-1, Codex Q8: the same, with whether the answer "left alone" may be wrong because the checked mod's masters
    /// could not all be read: the plane stands in a cell the checked mod edits and is defined by a plugin that is not among the
    /// masters read, so it may be from an unread master. What Program.cs asks for every plane it draws.</summary>
    public static (PlaneOrigin Origin, bool MaybeFromMaster) Of(PlacedRef plane, PlaneHistory? history, FormKey recordCell, FormKey worldspace,
                                                                bool interior, PlanePlacers placers, CheckedScope chk)
    {
        string definedBy = history?.DefinedBy ?? plane.FormKey.ModKey.FileName.String;
        bool edited = placers.EditedBy(plane, recordCell, worldspace, interior, chk.Plugins);
        var o = Classify(definedBy, history?.Edits.Select(e => e.Plugin) ?? Array.Empty<string>(), chk.Plugins, chk.MasterSet, edited);
        return (o, chk.MastersUnread && chk.Plugins.Count > 0 && o == PlaneOrigin.Standing && edited);
    }

    /// <summary>R68: the edge style each origin is drawn with, in the words the key and the static caption both use (this
    /// is their one owner).</summary>
    public static string EdgeWords(PlaneOrigin o) => o switch
    {
        PlaneOrigin.Added => "thick white edge",
        PlaneOrigin.Moved => "thick dashed white edge",
        PlaneOrigin.Inherited => "thin white edge",
        _ => "thin grey edge",
    };

    /// <summary>R68: the static render's caption for its planes: each edge style drawn, with what it means and how many,
    /// in the key's order; and the hidden part's dashes, which the static path draws.</summary>
    /// <summary>V2-5: what each edge style means, in the words the key, the static caption and the log all use (this is
    /// their one owner): the key's entry reads "occlusion plane " and this.</summary>
    public static string Meaning(PlaneOrigin o, bool anyChecked) => o switch
    {
        PlaneOrigin.Added => "the checked mod adds",
        PlaneOrigin.Moved => "the checked mod changes",
        PlaneOrigin.Inherited => "from a master, in a cell the checked mod edits",
        _ => anyChecked ? "the checked mod leaves alone" : "(no mod is being checked)",
    };

    /// <summary>RI1-6: the hidden part's style, in the words the key, the caption, the log and the layer's tip all use (their
    /// one owner).</summary>
    public const string HiddenWords = "thin short dashes";

    /// <summary>Codex Q30: the scene's edges drawn as one unbroken line because they cannot be cut into dashes where they
    /// stand, in the words the key, the viewer's status line and the log all use (their one owner).</summary>
    public static string UnbrokenWords(int edges) => edges == 1
        ? "1 plane edge drawn unbroken: too short to dash where it stands"
        : $"{edges} plane edges drawn unbroken: too short to dash where they stand";

    /// <summary>RI1-6: every edge style with what it means, in the key's order, on one line (the layer's tip and the viewer's
    /// help read this).</summary>
    public static string StylesLine(bool anyChecked) =>
        string.Join("; ", new[] { PlaneOrigin.Added, PlaneOrigin.Moved, PlaneOrigin.Inherited, PlaneOrigin.Standing }
            .Select(o => $"{EdgeWords(o)}: {Meaning(o, anyChecked)}"));

    public static string Caption(IReadOnlyDictionary<PlaneOrigin, int> counts, bool anyChecked, int maybeFromMaster = 0)
    {
        // V2-1, Codex Q8: when the checked mod's masters could not all be read, how many "left alone" may be from a master
        string Maybe(PlaneOrigin o) => o == PlaneOrigin.Standing && maybeFromMaster > 0 ? $" ({maybeFromMaster} may be from a master)" : "";
        var shown = new[] { PlaneOrigin.Added, PlaneOrigin.Moved, PlaneOrigin.Inherited, PlaneOrigin.Standing }
            .Where(o => counts.GetValueOrDefault(o) > 0).Select(o => $"{EdgeWords(o)}: {Meaning(o, anyChecked)} {counts[o]}{Maybe(o)}");
        return $"PLANES {counts.Values.Sum()}: {string.Join(" · ", shown)} — {HiddenWords} where hidden";
    }

    /// <summary>The origin in the hover's words.</summary>
    public static string Words(PlaneRender p) => p.Origin switch
    {
        PlaneOrigin.Added => $"added by the checked mod ({p.DefinedBy})",
        PlaneOrigin.Moved => Changes(p),
        PlaneOrigin.Inherited => $"from {p.DefinedBy}, a master of the checked mod, standing in a cell the checked mod edits",
        _ when p.MaybeFromMaster => $"left alone by the checked mod (defined by {p.DefinedBy}), unless {p.DefinedBy} is one of its masters: "
                                    + "not all of them could be read",
        _ => $"left alone by the checked mod (defined by {p.DefinedBy})",
    };

    /// <summary>Who changed the plane, from the checked mod's first change on, and what each of them changed.</summary>
    static string Changes(PlaneRender p)
    {
        var edits = p.Edits.SkipWhile(e => !p.CheckedPlugins.Contains(e.Plugin)).ToList();
        if (edits.Count == 0) return $"changed by the checked mod (defined by {p.DefinedBy})";
        return edits.Count == 1 ? $"{edits[0].What} by the checked mod ({edits[0].Plugin}; defined by {p.DefinedBy})"
            : $"changed by {string.Join(", then by ", edits.Select(e => e.Plugin))} "
              + $"({string.Join("; ", edits.Select(e => $"{e.Plugin}: {e.What}"))}; defined by {p.DefinedBy})";
    }
}

/// <summary>One occlusion plane as the winning state places it, with the provenance the load walk
/// established. <paramref name="Bounds"/> are the primitive's FULL extents (see the file header).</summary>
sealed record PlaneRender(
    FormKey Key,
    PlaneKind Kind,
    Vector3 Bounds,
    Vector3 Position,
    Vec3 Rotation,
    float Scale,
    PlaneProvenance Provenance,
    string DefinedBy,
    string? ChangedBy,
    IReadOnlyList<string> Chain,
    string RuntimeId)
{
    /// <summary>What the checked mod did to it (item 60): what the view's edge tells.</summary>
    public PlaneOrigin Origin { get; init; } = PlaneOrigin.Standing;
    /// <summary>V2-1, Codex Q8: "left alone" may be wrong: the checked mod's masters could not all be read, and this plane
    /// stands in a cell the checked mod edits, defined by a plugin not among the masters read.</summary>
    public bool MaybeFromMaster { get; init; }
    /// <summary>Every change to it in load order, and the checked plugins: what the hover says of a changed plane.</summary>
    public IReadOnlyList<PlaneEdit> Edits { get; init; } = Array.Empty<PlaneEdit>();
    public IReadOnlySet<string> CheckedPlugins { get; init; } = new HashSet<string>();
    Vector3[]? _corners;
    Vector3[]? _quad;

    public Vector3 Colour => PlanePalette.Of(Provenance);
    public string KindLabel => Kind == PlaneKind.PortalBox ? "PortalBox" : "Box";
    public string ExtentLabel => Kind == PlaneKind.PortalBox
        ? $"{Bounds.X:0}x{Bounds.Z:0} u"
        : $"{Bounds.X:0}x{Bounds.Y:0}x{Bounds.Z:0} u";
    public string ProvenanceLabel => PlanePalette.Name(Provenance);
    /// <summary>The provenance sentence, with who did it: "added by X", "moved by Y (defined by Skyrim.esm)".</summary>
    public string ProvenanceDetail => Provenance switch
    {
        PlaneProvenance.Added => $"added by {DefinedBy}",
        PlaneProvenance.Moved => $"moved by {ChangedBy ?? "?"} (defined by {DefinedBy})",
        PlaneProvenance.Inherited => $"inherited from {DefinedBy}, unchanged, in a contested cell",
        _ => $"vanilla ({DefinedBy})",
    };
    public string ChainLabel => string.Join(" -> ", Chain);

    /// <summary>The eight corners of the primitive's box in Skyrim space, indexed by axis bits (1 = +x, 2 = +y, 4 = +z).</summary>
    public Vector3[] Corners => _corners ??= PlaneGeometry.BoxCorners(this);
    /// <summary>The slab's mid-plane quad (local y = 0), ring-ordered, Skyrim space. For a Box this is the box's
    /// horizontal mid-section, which is only used for labels; a Box is drawn and tested by its faces.</summary>
    public Vector3[] Quad => _quad ??= PlaneGeometry.MidQuad(this);
    /// <summary>Unit normal of the slab: the ref's local +Y in the world.</summary>
    public Vector3 Normal => PlaneGeometry.Axis(this, Vector3.UnitY);
    public Vector3 Centre => Position;
    /// <summary>The plane as the Engine's rule and geometry read it.</summary>
    public OcclusionPrimitive Primitive => new(Kind == PlaneKind.Box ? OcclusionPrimitiveKind.Box : OcclusionPrimitiveKind.PortalBox,
                                               Bounds, Position, Rotation, Scale);
}

static class PlanePalette
{
    // Chosen clear of the reserved semantic colours — conflict RED, door ORANGE, diff VIOLET, cell
    // outline WHITE — and pre-divided by the overlay shader's x1.5 lift at draw time, so the drawn
    // colour is exactly the one named in the caption. Gold, magenta and teal sit near palette entries
    // the nav wire's auto-pick might choose, so each drawn colour is RESERVED from that pick, the way
    // the route's is.
    public static readonly Vector3 Vanilla = new(0.80f, 0.80f, 0.78f);
    public static readonly Vector3 Inherited = new(1.00f, 0.78f, 0.15f);
    public static readonly Vector3 Added = new(0.90f, 0.25f, 0.95f);
    public static readonly Vector3 Moved = new(0.10f, 0.80f, 0.75f);
    // The VIEW (item 60) no longer uses the four hues above (the planes report still does): a plane's faces are faint
    // white, and its origin is told by its edge, white or grey only.
    /// <summary>The faces in the filled style: white at the alpha the records store (XPRM colour; 120 of the 123 planes
    /// Capital Whiterun Expansion places carry white). The workbench passes its palette's "occlusion plane" instead.</summary>
    public static readonly Vector3 Face = new(1f, 1f, 1f);
    public const float FaceAlpha = 0.15f;
    /// <summary>The edges: white for a plane the checked mod is part of, grey for one it leaves alone.</summary>
    public static readonly Vector3 EdgeWhite = new(1f, 1f, 1f);
    public static readonly Vector3 EdgeGrey = new(0.55f, 0.55f, 0.55f);
    /// <summary>The tint a culled ref wears in the `diff` occlusion preview: a red wash, distinct from the
    /// finding's red outline by being a surface tint rather than a line.</summary>
    public static readonly Vector3 CulledTint = new(1.00f, 0.15f, 0.10f);

    public static Vector3 Of(PlaneProvenance p) => p switch
    {
        PlaneProvenance.Inherited => Inherited,
        PlaneProvenance.Added => Added,
        PlaneProvenance.Moved => Moved,
        _ => Vanilla,
    };
    public static string Name(PlaneProvenance p) => p switch
    {
        PlaneProvenance.Inherited => "inherited",
        PlaneProvenance.Added => "added",
        PlaneProvenance.Moved => "moved",
        _ => "vanilla",
    };
    public static string ColourName(PlaneProvenance p) => p switch
    {
        PlaneProvenance.Inherited => "gold",
        PlaneProvenance.Added => "magenta",
        PlaneProvenance.Moved => "teal",
        _ => "grey",
    };
}

/// <summary>One plugin's change to a plane, in the modder's words ("moved and resized").</summary>
sealed record PlaneEdit(string Plugin, string What);

/// <summary>Every plugin's version of one PlaneMarker ref, in load order, reduced to what provenance needs:
/// who defined it, who last changed it, and the chain of plugins that carry it.</summary>
sealed class PlaneHistory
{
    public string DefinedBy = "";
    public readonly List<string> Chain = new();
    /// <summary>Each version that differs from the one before it. A copy is no change.</summary>
    public readonly List<PlaneEdit> Edits = new();
    public string? ChangedBy;
    public bool Changed;
    string _type = "";
    Vec3 _pos, _rot, _bounds;
    float _scale;
    EnableFacts _enable;
    bool _deleted;

    /// <summary>Owned copy for a prepared cell. The history is built while plugin overlays are
    /// alive, then survives them; each shot gets its own copy because <see cref="Record"/> is a
    /// mutating accumulator.</summary>
    public PlaneHistory Copy()
    {
        var copy = new PlaneHistory
        {
            DefinedBy = DefinedBy,
            ChangedBy = ChangedBy,
            Changed = Changed,
            _type = _type,
            _pos = _pos,
            _rot = _rot,
            _bounds = _bounds,
            _scale = _scale,
            _enable = _enable,
            _deleted = _deleted,
        };
        copy.Chain.AddRange(Chain); copy.Edits.AddRange(Edits);
        return copy;
    }

    /// <summary>The five base masters. "Vanilla" here means one of these — Creation Club content and the
    /// unofficial patch are mods for this purpose, because the audit asks what a MOD did to the planes.</summary>
    static readonly HashSet<string> Bethesda = new(StringComparer.OrdinalIgnoreCase)
    { "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm" };

    public static bool IsBethesda(string plugin) => Bethesda.Contains(plugin);

    /// <summary>Record <paramref name="plugin"/>'s version of <paramref name="r"/>. Call in load order.</summary>
    public static void Record(Dictionary<FormKey, PlaneHistory> hist, PlacedRef r, string plugin)
    {
        string type = r.Primitive?.Type ?? "";
        var bounds = r.Primitive?.Bounds ?? default;
        var enable = new EnableFacts(r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite);
        if (!hist.TryGetValue(r.FormKey, out var h))
        {
            h = new PlaneHistory { DefinedBy = plugin };
            hist[r.FormKey] = h;
        }
        else
        {
            var what = new List<string>();
            if (r.Deleted != h._deleted) what.Add(r.Deleted ? "deleted" : "restored");
            if (!Same(r.Position, h._pos, 0.01f)) what.Add("moved");
            if (!Same(r.Rotation, h._rot, 1e-4f)) what.Add("turned");
            if (!Same(bounds, h._bounds, 0.01f) || MathF.Abs(r.Scale - h._scale) > 1e-4f) what.Add("resized");
            if (type != h._type) what.Add("given another shape");
            if (enable.Parent != h._enable.Parent || (enable.Parent is not null && enable.Opposite != h._enable.Opposite)) what.Add("given another enable parent");
            else if (!EnableFacts.Same(enable, h._enable)) what.Add(r.InitiallyDisabled ? "switched off" : "switched on");
            if (what.Count > 0)
            {
                h.Changed = true;
                h.ChangedBy = plugin;
                h.Edits.Add(new(plugin, what.Count == 1 ? what[0] : string.Join(", ", what.SkipLast(1)) + " and " + what[^1]));
            }
        }
        h.Chain.Add(plugin);
        h._type = type; h._pos = r.Position; h._rot = r.Rotation; h._bounds = bounds;
        h._scale = r.Scale; h._enable = enable; h._deleted = r.Deleted;
    }

    public PlaneProvenance Classify(bool cellContested)
        => Changed ? PlaneProvenance.Moved
         : !IsBethesda(DefinedBy) ? PlaneProvenance.Added
         : cellContested ? PlaneProvenance.Inherited
         : PlaneProvenance.Vanilla;

    static bool Same(Vec3 a, Vec3 b, float eps)
        => MathF.Abs(a.X - b.X) <= eps && MathF.Abs(a.Y - b.Y) <= eps && MathF.Abs(a.Z - b.Z) <= eps;
}

static class PlaneGeometry
{
    // Corners, mid-quad and axes are the Engine's (OcclusionPrimitiveGeometry), the geometry the rule reads.
    public static Vector3[] BoxCorners(PlaneRender p) => OcclusionPrimitiveGeometry.BoxCorners(p.Primitive);

    public static Vector3[] MidQuad(PlaneRender p) => OcclusionPrimitiveGeometry.MidQuad(p.Primitive);

    public static Vector3 Axis(PlaneRender p, Vector3 local) => OcclusionPrimitiveGeometry.Axis(p.Primitive, local);

    /// <summary>The box's twelve edges as corner-index pairs.</summary>
    public static readonly (int A, int B)[] BoxEdges =
    {
        (0, 1), (1, 3), (3, 2), (2, 0),
        (4, 5), (5, 7), (7, 6), (6, 4),
        (0, 4), (1, 5), (3, 7), (2, 6),
    };

    /// <summary>The box's six faces: ring-ordered corner indices and the outward LOCAL normal.</summary>
    public static readonly (int[] Ring, Vector3 LocalNormal)[] BoxFaces =
    {
        (new[] { 0, 4, 6, 2 }, -Vector3.UnitX),
        (new[] { 1, 3, 7, 5 }, Vector3.UnitX),
        (new[] { 0, 1, 5, 4 }, -Vector3.UnitY),
        (new[] { 2, 6, 7, 3 }, Vector3.UnitY),
        (new[] { 0, 2, 3, 1 }, -Vector3.UnitZ),
        (new[] { 4, 5, 7, 6 }, Vector3.UnitZ),
    };

    /// <summary>The triangles a ray test or a fill uses: the mid-quad for a PortalBox, the six faces for a Box.
    /// Skyrim space.</summary>
    public static (Vector3[] Verts, int[] Tris) PickTriangles(PlaneRender p)
    {
        if (p.Kind == PlaneKind.PortalBox)
            return (p.Quad, new[] { 0, 1, 2, 0, 2, 3 });
        var tris = new List<int>(36);
        foreach (var (ring, _) in BoxFaces)
        {
            tris.Add(ring[0]); tris.Add(ring[1]); tris.Add(ring[2]);
            tris.Add(ring[0]); tris.Add(ring[2]); tris.Add(ring[3]);
        }
        return (p.Corners, tris.ToArray());
    }

    /// <summary>An n×n lattice of points across the mid-quad, inset a little from its edges — where the report's
    /// collision rays start. Skyrim space.</summary>
    public static Vector3[] GridPoints(PlaneRender p, int n = 5)
    {
        var q = p.Quad;
        var pts = new Vector3[n * n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                float u = 0.05f + 0.9f * i / (n - 1), v = 0.05f + 0.9f * j / (n - 1);
                var bottom = Vector3.Lerp(q[0], q[1], u);
                var top = Vector3.Lerp(q[3], q[2], u);
                pts[i * n + j] = Vector3.Lerp(bottom, top, v);
            }
        return pts;
    }

    /// <summary>Nearest hit of a Skyrim-space ray against a plane's pick triangles (both faces), or null.</summary>
    public static float? RayHit(PlaneRender p, Vector3 o, Vector3 d, float limit)
    {
        var (v, idx) = PickTriangles(p);
        float? best = null;
        for (int i = 0; i + 2 < idx.Length; i += 3)
        {
            var a = v[idx[i]]; var e1 = v[idx[i + 1]] - a; var e2 = v[idx[i + 2]] - a;
            var pv = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, pv);
            if (MathF.Abs(det) < 1e-7f) continue;
            float inv = 1f / det;
            var s = o - a;
            float u = Vector3.Dot(s, pv) * inv;
            if (u < 0f || u > 1f) continue;
            var q = Vector3.Cross(s, e1);
            float w = Vector3.Dot(d, q) * inv;
            if (w < 0f || u + w > 1f) continue;
            float t = Vector3.Dot(e2, q) * inv;
            if (t > 1e-3f && t <= limit && (best is null || t < best)) best = t;
        }
        return best;
    }
}

/// <summary>The planes layer as overlay geometry (item 60): the faces, faint white (drawn in the filled style only);
/// the edge in its origin's style where it is seen (thin grey: the checked mod leaves it alone; thin white: inherited
/// from a master; thick white: added; thick white long dashes: moved); and the part of the edge hidden behind
/// something, as thin short dashes in the edge's colour (drawn where hidden only, when the host draws planes through).
/// The hidden part's dashes are thinner than a thin edge and short, so beside a moved plane's long thick dashes they
/// read apart by both width and length.</summary>
static class PlaneOverlay
{
    public const float ThickFactor = 2.5f;     // an added or a moved plane's edge, against a thin one
    public const float HiddenFactor = 0.6f;    // the hidden part's dashes, against a thin edge
    public const float MovedDash = 0.03f;      // the moved edge's dash length, per unit of distance from the eye
    public const float HiddenDash = 0.005f;    // the hidden part's dash length, per unit of distance from the eye
    /// <summary>V2-3: every edge of a moved plane holds at least this many dashes, the dash shortened to fit, so a short edge
    /// built far from the load-time eye never reads as one solid (added) line.</summary>
    public const int MovedMinDashes = 3;
    /// <summary>RI1-4: every edge's hidden part holds at least this many dashes too, so a short edge built far from the eye
    /// is never drawn hidden as one thin unbroken line (the key calls it thin short dashes).</summary>
    public const int HiddenMinDashes = 3;
    /// <summary>The overlay layer tags the scene gives the edges where seen and their hidden part (R73 (d): the draw loop
    /// draws the hidden part only where something stands in front, <see cref="TexturedScene.Overlay.DepthOf"/>).</summary>
    public const int EdgesTag = 6, HiddenTag = 7;

    public static float HalfWidthAt(float d) => Math.Clamp(d * 0.0015f, 0.5f, 20f);

    /// <summary>The layer's geometry. Codex Q30: <c>Unbroken</c> counts the plane edges (each edge once, however many of its
    /// passes) drawn as one unbroken line because they cannot be cut into dashes where they stand
    /// (<see cref="PlaneOrigins.UnbrokenWords"/> says so on screen); <c>NotFinite</c> the edges with a corner that is not a
    /// finite position, which cannot be drawn at all.</summary>
    public static (List<float> Faces, List<float> Edges, List<float> Hidden, int Unbroken, int NotFinite)
        Build(IReadOnlyList<PlaneRender> planes, Vector3 eye, Vector3? faceColour = null)
    {
        var faces = new List<float>(); var edges = new List<float>(); var hidden = new List<float>();
        int unbroken = 0, notFinite = 0;
        var face = (faceColour ?? PlanePalette.Face) / 1.5f;   // a caller's own colour (the workbench's palette), else viewprobe's
        foreach (var p in planes)
        {
            var lines = new List<Vector3[]>();
            if (p.Kind == PlaneKind.PortalBox)
            {
                var q = p.Quad;
                Fill(faces, q, face);
                lines.Add(new[] { q[0], q[1], q[2], q[3], q[0] });
            }
            else
            {
                var c = p.Corners;
                foreach (var (ring, _) in PlaneGeometry.BoxFaces)
                    Fill(faces, new[] { c[ring[0]], c[ring[1]], c[ring[2]], c[ring[3]] }, face);
                foreach (var (a, b) in PlaneGeometry.BoxEdges) lines.Add(new[] { c[a], c[b] });
            }
            foreach (var pts in lines)
            {
                var (u, n) = Edge(edges, hidden, pts, p.Origin, eye);
                unbroken += u; notFinite += n;
            }
        }
        return (faces, edges, hidden, unbroken, notFinite);
    }

    /// <summary>The edge colour of an origin, before the overlay shader's x1.5 lift.</summary>
    public static Vector3 EdgeColour(PlaneOrigin o) => o == PlaneOrigin.Standing ? PlanePalette.EdgeGrey : PlanePalette.EdgeWhite;

    static void Fill(List<float> dst, Vector3[] ring, Vector3 col)
    {
        void V(Vector3 s) => TexturedScene.Overlay.Vertex(dst, TexturedScene.YUp(s), col, Vector3.Zero);
        V(ring[0]); V(ring[1]); V(ring[2]);
        V(ring[0]); V(ring[2]); V(ring[3]);
    }

    /// <summary>One edge line (a Box edge, or a PortalBox's ring of four edges), seen and hidden; returns how many of its edges
    /// (its pieces, each counted once over both passes) were drawn unbroken, and how many could not be drawn (Codex Q30).</summary>
    static (int Unbroken, int NotFinite) Edge(List<float> edges, List<float> hidden, Vector3[] pts, PlaneOrigin origin, Vector3 eye)
    {
        var col = EdgeColour(origin) / 1.5f;                // pre-divided for the overlay shader's x1.5 lift
        float d = Vector3.Distance((pts[0] + pts[^1]) * 0.5f, eye) is var e && float.IsFinite(e) ? MathF.Max(1f, e) : 1f;
        bool thick = origin is PlaneOrigin.Added or PlaneOrigin.Moved;
        var unbroken = new HashSet<int>(); var notFinite = new HashSet<int>();
        if (origin == PlaneOrigin.Moved)
            TexturedScene.Overlay.DashedPolyline(edges, pts, col, HalfWidthAt(d) * ThickFactor, eye, MovedDash, crossed: true, minDashes: MovedMinDashes,
                                                 unbroken: unbroken, notFinite: notFinite);
        else
            TexturedScene.Overlay.SolidPolyline(edges, pts, col, x => HalfWidthAt(x) * (thick ? ThickFactor : 1f), eye, crossed: true);
        // P16: crossed, so the layer built for the load-time eye keeps an edge's width from wherever the camera moves
        TexturedScene.Overlay.DashedPolyline(hidden, pts, col, HalfWidthAt(d) * HiddenFactor, eye, HiddenDash, crossed: true, minDashes: HiddenMinDashes,
                                             unbroken: unbroken, notFinite: notFinite);
        return (unbroken.Count, notFinite.Count);
    }
}

// Per-shape stored-bound predictions and same-shape visibility evidence.
// ShapeCullPolicy carries the separate, explicit empirical support boundary.

/// <summary>Reference identity and per-NIF-block parts. The uploaded world AABB remains
/// display metadata for picking and summaries; it never decides engine culling.</summary>
sealed class RefOcclusion
{
    public SceneRef Ref;
    public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
    public readonly List<GlMesh> Meshes = new();
    public readonly List<PickShape> Shapes = new();
    public readonly List<ShapeOcclusion> Parts = new();
    public string AssetHash = "";
    public string? Issue;
    public bool Culled;
    public PlaneRender? CulledBy;
    /// <summary>Report only: at least one predicted-culled shape has its own visible raster
    /// samples. Coverage and viewpoint evidence still govern interpretation.</summary>
    public bool Visible => Parts.Any(s => s.Visible);
    public Vector3 Size => Max - Min;
    public float Volume => MathF.Max(Size.X, 1f) * MathF.Max(Size.Y, 1f) * MathF.Max(Size.Z, 1f);

    /// <summary>Grow the bounds by a Y-up viewer-space vertex (the upload's own space, un-swapped here).</summary>
    public void Grow(Vector3 yUp)
    {
        var s = new Vector3(yUp.X, -yUp.Z, yUp.Y);
        Min = Vector3.Min(Min, s); Max = Vector3.Max(Max, s);
    }
}

/// <summary>The preview's state: every candidate ref, every plane, and the last answer. <see cref="Apply"/>
/// re-evaluates for an eye and a mode and pushes the result onto the meshes — hidden in `on`, tinted in
/// `diff` — and onto the pick shapes' <see cref="PickShape.Culled"/> flag, which the fly-through's clip
/// folds into visibility so the two knives cannot disagree about a shape.</summary>
sealed class OcclusionState
{
    public readonly List<RefOcclusion> Refs = new();
    public readonly IReadOnlyList<PlaneRender> Planes;
    public readonly List<string> SceneIssues = new();
    public readonly List<string> DepthIssues = new();
    /// <summary>The model paths whose drawn depth is in doubt; true when some of the geometry is missing or wrong,
    /// false when it can only move.</summary>
    public readonly Dictionary<string, bool> DepthDoubts = new(StringComparer.OrdinalIgnoreCase);
    public string? SceneDepthHash;
    public string? SceneDepthPath;
    public const int DefaultVisibilityBudget = 256;
    public const int MaximumVisibilityBudget = 16384;
    public int VisibilityBudget = DefaultVisibilityBudget;
    public int VisibilityDraws;
    /// <summary>Per plane, the refs it culls from the last eye (a ref culled by several planes is listed under each).</summary>
    public readonly Dictionary<PlaneRender, List<RefOcclusion>> CulledByPlane = new(ReferenceEqualityComparer.Instance);
    /// <summary>Per plane, the refs that reach into its shadow without being contained — the straddlers, kept.</summary>
    public readonly Dictionary<PlaneRender, int> StraddlingByPlane = new(ReferenceEqualityComparer.Instance);
    public int CulledCount;
    /// <summary>Report only: culled refs the eye would see — set by <see cref="MarkVisible"/>.</summary>
    public int VisibleCulledCount;
    public Vector3 LastEye;
    public string LastMode = "off";

    /// <summary>Join culling and otherwise-visible pixels of the SAME shape. The renderer owns
    /// the full scene and isolated shape depth passes; reference centres are never sampled.</summary>
    public void MarkVisible(Func<RefOcclusion, ShapeOcclusion, ShapeVisibility> visibility, IReadOnlySet<ShapeOcclusion>? selected = null)
    {
        VisibleCulledCount = 0;
        foreach (var r in Refs)
        {
            foreach (var shape in r.Parts)
            {
                shape.VisibilityMask = null; shape.IsolatedDepthHash = null;
                shape.Visibility = !shape.Culled || shape.Issue is not null ? null
                    : selected is not null && !selected.Contains(shape)
                        ? new ShapeVisibility(0, 0, 0, "shape omitted by explicit measurement selection")
                        : visibility(r, shape);
            }
            if (r.Visible) VisibleCulledCount++;
        }
    }
    readonly Dictionary<GlMesh, (bool Emissive, bool GlowMap, bool Enabled, Vector3 Colour, float Multiple)> _tintSaved = new();
    bool _applied;

    public OcclusionState(IReadOnlyList<PlaneRender> planes) => Planes = planes;

    /// <summary>Re-evaluate for <paramref name="eye"/> and <paramref name="mode"/>. Returns true when anything was
    /// recomputed (the eye moved, the mode changed, or <paramref name="force"/>). <paramref name="ownsVisibility"/>:
    /// the static path, which has no clip to fold into — the meshes' IsRendering is written here.</summary>
    public bool Apply(Vector3 eye, string mode, bool ownsVisibility, bool force = false)
    {
        if (_applied && !force && mode == LastMode && (LastEye - eye).LengthSquared() < 1e-4f) return false;
        _applied = true; LastEye = eye; LastMode = mode;

        Evaluate(eye, mode != "off", honourCanary: true);

        foreach (var r in Refs)
        {
            foreach (var part in r.Parts)
            {
                bool canary = Environment.GetEnvironmentVariable("VP_OCCL_TINT_ALL") == "1";
                bool hide = mode == "on" && (part.Culled || canary);
                bool tint = mode == "diff" && (part.Culled || canary);
                foreach (var m in part.Meshes) SetTint(m, tint);
                if (ownsVisibility) foreach (var m in part.Meshes) m.IsRendering = !hide;
                foreach (var s in part.Picks) s.Culled = hide;
            }
        }
        return true;
    }

    /// <summary>The answer alone — which refs each plane culls from <paramref name="eye"/>, which straddle — with
    /// nothing pushed onto a mesh. The report reads this; the preview reads it and then pushes.</summary>
    /// <param name="honourCanary">The preview's positive control, VP_OCCL_TINT_ALL=1: every ref counts as culled, so
    /// a `diff` frame must come out washed red and an `on` frame empty. A well-placed plane's cull changes no pixel
    /// (its shadow lies inside the shadow of the wall it stands in), which is indistinguishable from a preview that
    /// failed — this is what tells the two apart. The report never honours it.</param>
    public void Evaluate(Vector3 eye, bool active = true, bool honourCanary = false)
    {
        foreach (var r in Refs)
        {
            r.Culled = false; r.CulledBy = null;
            foreach (var s in r.Parts) { s.CulledBy.Clear(); s.Relations.Clear(); s.Visibility = null; }
        }
        CulledByPlane.Clear(); StraddlingByPlane.Clear(); CulledCount = 0;
        if (!active) return;
        if (honourCanary && Environment.GetEnvironmentVariable("VP_OCCL_TINT_ALL") == "1")
        {
            foreach (var r in Refs) r.Culled = true;
            CulledCount = Refs.Count;
        }
        else
            foreach (var p in Planes)
            {
                var (shadow, planeIssue) = ShapeCullPolicy.Shadow(p, eye);
                List<RefOcclusion>? list = null; int straddle = 0;
                foreach (var r in Refs)
                {
                    bool inside = false, touches = false;
                    foreach (var s in r.Parts)
                    {
                        string? issue = r.Issue ?? s.Issue ?? planeIssue;
                        if (issue is not null || s.World is not { } bound || shadow is null)
                        { s.Relations[p] = "unassessed: " + (issue ?? "missing stored sphere"); continue; }
                        var relation = shadow.Classify(bound);
                        s.Relations[p] = relation.ToString();
                        if (relation == ShadowRelation.Inside) { s.CulledBy.Add(p); inside = true; }
                        else if (relation == ShadowRelation.Crossing) touches = true;
                    }
                    if (inside)
                    {
                        (list ??= new()).Add(r);
                        if (!r.Culled) { r.Culled = true; r.CulledBy = p; CulledCount++; }
                    }
                    else if (touches) straddle++;
                }
                if (list is not null) CulledByPlane[p] = list;
                if (straddle > 0) StraddlingByPlane[p] = straddle;
            }
    }

    /// <summary>The `diff` wash: the material shader's own emissive term, exactly the hover highlight's
    /// mechanism — it brightens a surface in proportion to its own albedo, so a dark stone and a pale banner both
    /// read as tinted without either becoming a flat repaint. Saved once per mesh and handed back when the
    /// wash comes off.</summary>
    void SetTint(GlMesh m, bool on)
    {
        if (on)
        {
            if (!_tintSaved.ContainsKey(m))
                _tintSaved[m] = (m.HasEmissive, m.HasGlowMap, m.EmissiveEnabled, m.EmissiveColor, m.EmissiveMultiple);
            m.HasEmissive = true; m.HasGlowMap = false; m.EmissiveEnabled = true;
            m.EmissiveColor = PlanePalette.CulledTint; m.EmissiveMultiple = 0.9f;
        }
        else if (_tintSaved.Remove(m, out var g))
        {
            m.HasEmissive = g.Emissive; m.HasGlowMap = g.GlowMap; m.EmissiveEnabled = g.Enabled;
            m.EmissiveColor = g.Colour; m.EmissiveMultiple = g.Multiple;
        }
    }

    /// <summary>The console's summary of the last answer.</summary>
    public string Summary(string mode)
    {
        if (mode == "off") return "occlusion preview: off";
        int planesCulling = CulledByPlane.Count;
        int boxCulls = CulledByPlane.Where(kv => kv.Key.Kind == PlaneKind.Box).Sum(kv => kv.Value.Count);
        int straddlers = StraddlingByPlane.Values.Sum();
        return $"occlusion research preview ({mode}): {Refs.Sum(r => r.Parts.Count(s => s.Culled)):N0} stored-bound shape(s) in {CulledCount:N0} of {Refs.Count:N0} ref(s) predicted culled"
             + $" — affected shapes {(mode == "on" ? "not drawn" : "tinted red")}; {planesCulling} of {Planes.Count} plane(s) predict culling"
             + (boxCulls > 0 ? $" ({boxCulls:N0} cull(s) by Box-kind planes, counted apart)" : "")
             + $"; {straddlers:N0} straddler(s) kept (reach into a shadow without being inside it)";
    }
}
