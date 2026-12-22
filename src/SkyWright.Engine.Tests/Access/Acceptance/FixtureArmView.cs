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

    public FixtureArmView(Scene scene, IReadOnlyList<FixturePlugin> plugins, AccessMeshReader meshes, IReadOnlyList<PrimitiveMeasurement>? markers)
    {
        var mods = plugins.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(scene.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        foreach (var m in mods) if (m is IDisposable d) scene.Opened.Add(d);
        _read = AccessOrderRead.Walk(mods, plugins.Select(p => p.FileName).ToList());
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
        Cells.Contains(cell) ? _read.Population(View(FormKey.Factory(cell)), _named ??= _read.NamedTargets(_read.Combined)).Uses : [];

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

    public string? CellOf(FormKey reference) => _read.LastOf(reference) is { Interior: true } l ? l.Cell.ToString() : null;

    public string Place(string cell) => _read.CellEditorId(FormKey.Factory(cell)) ?? cell;

    public string Name(FormKey reference)
    {
        string? edid = null;
        if (_read.LastOf(reference) is { Interior: true } l && View(l.Cell).Of(reference) is { } v) edid = v.Base?.EditorId ?? v.Ref.EditorId;
        return $"{edid ?? reference.ToString()} ({reference})";
    }
}
