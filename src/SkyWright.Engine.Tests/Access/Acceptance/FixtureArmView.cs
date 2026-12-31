using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>One fixture arm as the access checks read it (IAccessArmView): the arm's plugins walked by the order reader the
/// probe uses (HarnessShared.AccessOrderRead), each cell's scene built by the engine's scene builder over the arm's own mesh
/// reader. The opened plugins are closed when the scene is disposed.</summary>
public sealed class FixtureArmView : IAccessArmView
{
    readonly AccessOrderRead _read;
    readonly AccessMeshReader _meshes;
    readonly CollisionLayerTable _layers;
    readonly IReadOnlyList<PrimitiveMeasurement>? _markers;
    readonly Dictionary<FormKey, AccessOrderRead.View> _views = new();
    readonly Dictionary<string, AccessScene?> _scenes = new(StringComparer.Ordinal);
    IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>>? _named;
    readonly Scene _scene;

    public AccessPlayableHeights? PlayableHeights => _scene.PlayableHeights;

    public FixtureArmView(Scene scene, IReadOnlyList<FixturePlugin> plugins, AccessMeshReader meshes, IReadOnlyList<PrimitiveMeasurement>? markers,
                          IReadOnlySet<(int P, FormKey Record)>? skip = null)
    {
        var mods = plugins.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(scene.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        foreach (var m in mods) if (m is IDisposable d) scene.Opened.Add(d);
        _read = AccessOrderRead.Walk(mods, plugins.Select(p => p.FileName).ToList(), skip);
        _layers = CollisionLayerTable.Of(mods);
        _meshes = meshes; _markers = markers; _scene = scene;
        Cells = _read.Cells.Select(c => c.ToString()).OrderBy(c => c, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<string> Cells { get; }

    AccessOrderRead.View View(FormKey cell) => _views.TryGetValue(cell, out var v) ? v : _views[cell] = _read.ViewOf(cell, _read.Combined);

    public AccessScene? Scene(string cell)
    {
        if (_scenes.TryGetValue(cell, out var s)) return s;
        if (!Cells.Contains(cell)) return _scenes[cell] = null;
        var v = View(FormKey.Factory(cell));
        AccessShapeRead Shape(string path) => _meshes(path) is { } f
            ? new AccessShapeRead(path, f.Provider, AccessSceneBuilder.FactsSha256(f), f, null)
            : new AccessShapeRead(path, null, null, null, "no file of this path is in the load order");
        return _scenes[cell] = AccessSceneBuilder.Build(v.Cell, v.Set.Name, Inputs(v), v.Navmeshes, v.BorderMismatch, Shape,
                                                       new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, _layers, _markers));
    }

    /// <summary>The order reader's references of a cell, each placed actor with the height factor the test scene gives its NPC
    /// base (the reader does not read race or NPC heights).</summary>
    List<AccessSceneInputRef> Inputs(AccessOrderRead.View v) =>
        _read.SceneInputs(v).Select(i => i.Ref.RecordType == "PlacedNpc" ? i with { ActorHeightFactor = _scene.HeightFactor(i.Ref.Base) } : i).ToList();

    /// <summary>The cell's uses as the order reader gives them: a named use's origin is its package's form key (plan 13.18).</summary>
    public IReadOnlyList<AccessCandidateUse> Uses(string cell) =>
        Cells.Contains(cell) ? _read.Population(View(FormKey.Factory(cell)), _named ??= _read.NamedTargets(_read.Combined), _ => null, model: file => _meshes(file)).Uses
                                    .Select(u => u with { Actors = ActorsOf(u) }).Select(u => _scene.UseHook?.Invoke(u) ?? u).ToList() : [];

    /// <summary>The NPCs a use speaks for, filled by hand as the reader will fill them (plan 13.70 (3)): a named use its actor
    /// (named for it); a use by the room's NPCs every NPC placed and enabled in the use's room. Door visitors are not listed.</summary>
    public IReadOnlyList<AccessUseActor> ActorsOf(AccessCandidateUse u)
    {
        if (!AccessActors.IsToken(u.Use.ActorOrClass))
            return FormKey.TryFactory(u.Use.ActorOrClass, out var a) && _read.LastOf(a) is { Interior: true } l && View(l.Cell).Of(a) is { } v
                ? [Actor(v, AccessActorTie.Named) with { PresenceUnread = !v.Presence.Resolved }] : [];
        return View(FormKey.Factory(FormKey.TryFactory(u.Use.Target, out var t) && CellOf(t) is { } at ? at : u.Cell)).Refs.Where(r => r.Ref.RecordType == "PlacedNpc" && (r.Presence.Enabled || !r.Presence.Resolved)
            && Said(r, AccessActorTie.Placed).Kind is AccessSpokenForKind.Npc or AccessSpokenForKind.NotRead).Select(r => Actor(r, AccessActorTie.Placed) is var a && r.Presence.Resolved ? a
            // whether this one is there at all is not read, so nothing is known of a body in the room
            : a with { KnownNpc = false, RaceHeight = null, OwnHeight = null, NotReadWhy = "the test scene's enable chain is not read to its end" }).ToList();
    }

    AccessSpokenFor Said(AccessOrderRead.ViewRef r, AccessActorTie tie) => _read.Spoken(r.Ref, "", tie, View(_read.LastOf(r.Ref.FormKey)!.Value.Cell).Set);

    AccessUseActor Actor(AccessOrderRead.ViewRef r, AccessActorTie tie)
    {
        var npc = r.Ref.Base;
        // who is an NPC is the records' to say, by the order reader's own rule; only the body of one that is may be set by hand
        var said = Said(r, tie);
        if (said.Kind != AccessSpokenForKind.Npc) return said.ForCheck();
        bool unread = _scene.HeightFactor(npc) is null;
        var (race, own, body) = npc is { } k && _scene.Bodies.TryGetValue(k, out var b) ? b : (SkyWright.Engine.Tests.Access.Acceptance.Scene.DefaultHeightFactor, 1f, AccessNpcBodyKind.Adult);
        var (kin, kinName, sex) = npc is { } kk && _scene.Races.TryGetValue(kk, out var of) ? of : (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        return new AccessUseActor(r.Ref.FormKey, Name(r.Ref.FormKey), unread ? null : race, unread ? null : own, r.Ref.Scale, tie)
        { Race = kin, RaceName = kinName, Sex = sex, Body = body, NotReadWhy = unread ? "the test scene leaves its height unread" : null };
    }

    public IReadOnlyList<string> RoomsBeyond(string cell) => !Cells.Contains(cell) ? []
        : View(FormKey.Factory(cell)).Refs.Select(r => r.Ref.Teleport is { } tp ? CellOf(tp.Door) ?? (_read.LastOf(tp.Door) is null ? $"beyond {r.Ref.FormKey}" : null) : null).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    public NpcLinksIn LinksInto(string cell) => NpcLinksIn.Of(Scene(cell)!.Navmeshes.Select(n => n.Geometry.FormKey).ToHashSet(), _read.NavmeshesOf(_read.Combined));

    public IReadOnlyList<AccessArrival> Arrivals(string cell)
    {
        var res = new List<AccessArrival>();
        foreach (var c in Cells)
            foreach (var r in View(FormKey.Factory(c)).Refs)
                if (r.Presence.Enabled && r.Ref.Teleport is { } tp && CellOf(tp.Door) == cell)
                    res.Add(new AccessArrival(tp.Door, new(tp.Arrival.X, tp.Arrival.Y, tp.Arrival.Z), c) { PresenceUnresolved = !r.Presence.Resolved });
        // an outdoor door is there when its enable chain in this arm's own order says so (a parent decides as its own flag
        // does), as the real reader decides since b151545c
        foreach (var (k, (_, _, r)) in _read.ExteriorRefs)
            if (r is { Teleport: { } tp } && _read.PresenceOf(k) is { Enabled: true } presence && CellOf(tp.Door) == cell)
                res.Add(new AccessArrival(tp.Door, new(tp.Arrival.X, tp.Arrival.Y, tp.Arrival.Z), null) { PresenceUnresolved = !presence.Resolved });
        return res;
    }

    /// <summary>The plugin whose version of a reference is its last sighting in this arm (a removal included).</summary>
    public string? WinnerPlugin(FormKey reference) => _read.LastOf(reference) is { } l ? _read.Names[l.P] : null;

    public AccessAtLoad? AtLoad(FormKey reference) => _read.AtLoad(reference);
    public EnableFacts? EnableOf(FormKey reference) => _read.EnableOf(reference);
    public string? EnableChangedBy(FormKey reference) => _read.EnableChangedBy(reference) is { } p ? _read.Names[p] : null;

    public AccessUnreadSwitch? SwitchUnread(FormKey reference) => _read.SwitchUnread(reference);

    IReadOnlyList<AccessSwitchNotRead>? _notRead;
    public IReadOnlyList<AccessSwitchNotRead> SwitchesNotRead => _notRead ??= _read.SwitchesNotRead(Name);

    public IReadOnlyDictionary<string, AccessLeftObjects> LeftWithoutSwitch(IEnumerable<FormKey> undone) => _read.LeftWithoutSwitch(undone);

    public string? CellOf(FormKey reference) => _read.LastOf(reference) is { Interior: true } l ? l.Cell.ToString() : null;

    public string Place(string cell) => _read.CellEditorId(FormKey.Factory(cell)) ?? cell;

    public string Name(FormKey reference)
    {
        string? edid = null;
        if (_read.LastOf(reference) is { Interior: true } l && View(l.Cell).Of(reference) is { } v) edid = v.Base?.EditorId ?? v.Ref.EditorId;
        return $"{edid ?? reference.ToString()} ({reference})";
    }
}
