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
    IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior)>>? _named;
    readonly Dictionary<string, FormKey> _packages = new(StringComparer.Ordinal);

    public FixtureArmView(Scene scene, IReadOnlyList<FixturePlugin> plugins, AccessMeshReader meshes, IReadOnlyList<PrimitiveMeasurement>? markers)
    {
        var mods = plugins.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(scene.Order.Paths[p.Key], AccessFixture.Rel)).ToList();
        foreach (var m in mods) if (m is IDisposable d) scene.Opened.Add(d);
        _read = AccessOrderRead.Walk(mods, plugins.Select(p => p.FileName).ToList());
        foreach (var m in mods) foreach (var pk in m.Packages) if (pk.EditorID is { Length: > 0 } e) _packages[e] = pk.FormKey;
        _layers = CollisionLayerTable.Of(mods);
        _meshes = meshes; _markers = markers;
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
        return _scenes[cell] = AccessSceneBuilder.Build(v.Cell, v.Set.Name, _read.SceneInputs(v), v.Navmeshes, v.BorderMismatch, Shape,
                                                       new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, _layers, _markers));
    }

    /// <summary>The cell's uses, each named use's package given by its form key as the row identity needs it (the order reader
    /// names a package by its editor id).</summary>
    public IReadOnlyList<AccessCandidateUse> Uses(string cell) =>
        Cells.Contains(cell)
            ? _read.Population(View(FormKey.Factory(cell)), _named ??= _read.NamedTargets(_read.Combined)).Uses
                   .Select(u => u.Use.OriginOrPackage is { } o && _packages.TryGetValue(o, out var k) ? u with { Use = u.Use with { OriginOrPackage = k.ToString() } } : u).ToList()
            : [];

    public IReadOnlyList<AccessArrival> Arrivals(string cell)
    {
        var res = new List<AccessArrival>();
        foreach (var c in Cells)
            foreach (var r in View(FormKey.Factory(c)).Refs)
                if (r.Presence.Enabled && r.Ref.Teleport is { } tp && CellOf(tp.Door) == cell)
                    res.Add(new AccessArrival(tp.Door, new(tp.Arrival.X, tp.Arrival.Y, tp.Arrival.Z), c));
        foreach (var (_, (_, _, r)) in _read.ExteriorRefs)
            if (r is { Teleport: { } tp } && !r.InitiallyDisabled && CellOf(tp.Door) == cell)
                res.Add(new AccessArrival(tp.Door, new(tp.Arrival.X, tp.Arrival.Y, tp.Arrival.Z), null));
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
