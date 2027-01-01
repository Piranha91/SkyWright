using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

// THE CONTACT GEOMETRY per base record (Program.cs's resolver): the actor-solid collision as the host surface, every solid
// body as the dependent's, the render soup as a labelled fallback, OBND as the last resort. Held in its own class so
// --self-test builds the contact index with the probe's own rule; the asset lookup stays the caller's (a mesh path under
// meshes\ to the winning provider's bytes, or null when none supplies it).
sealed class StateGeometry
{
    readonly Func<string, byte[]?> _read;
    /// <summary>One holder at a time reads an asset and parses a NIF: neither the asset view nor the NIF library is known to be safe concurrently.</summary>
    public static readonly object MeshGate = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (RefGeometry? Geometry, string? Error)> _byMesh = new(StringComparer.OrdinalIgnoreCase);
    public long MeshesMeasured, ObndFallback, NoGeometry;
    /// <summary>The contact index this geometry serves; set once it is built (it reads the base records' meshes and bounds).</summary>
    public ContactIndex? Contact { get; set; }

    public StateGeometry(Func<string, byte[]?> read) => _read = read;

    // Cache the cause with the mesh. Two bases sharing a file can have different bounds.
    internal static (RefGeometry? Geometry, string? Error) Decode(NifGeometryModel? m)
    {
        if (m is null) return (null, "a nearby object's mesh could not be read");
        var (host, hs, dep, ds) = CollisionLayers.RoleSoups(m, out var renderSurface);
        var box = SpatialOverlap.SoupBounds(host).Union(SpatialOverlap.SoupBounds(dep));
        var bodies = m.CollisionBodies?.Where(b => b.Solid).Select(b => (b.Layer, b.MotionSystem)).ToList() ?? [];
        bool phantom = m.HasCollision && !m.HasSolidCollision;
        // Neither a render failure nor a successfully read empty mesh implies missing collision data.
        string? error = !m.CollisionComplete && m.HasCollision ? "part of a nearby object's collision could not be read" : null;
        RefGeometry? g = box.IsEmpty && renderSurface != false ? null :
            new RefGeometry(box, host, dep, hs, ds, HostUsable: hs == 'c', bodies, phantom)
            { HasRenderSurface = renderSurface };
        return (g, error);
    }

    // A loose item's core and its outer shell serve different roles. Only a query
    // against a measured marker needs the latter. Avoid re-decoding the whole order.
    readonly Dictionary<string, TriangleSoup?> _itemShells = new(StringComparer.OrdinalIgnoreCase);
    public TriangleSoup? ItemShell(FormKey key)
    {
        if (!Contact!.Index.BaseMesh.TryGetValue(key, out var rel)) return null;
        var path = rel.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? rel : Path.Combine("meshes", rel);
        lock (MeshGate)
        {
            if (_itemShells.TryGetValue(path, out var hit)) return hit;
            var model = _read(path) is { } bytes
                ? NifGeometry.Measure(bytes, includeTriangles: true, collisionRadius: true).Model : null;
            var shell = model is { CollisionComplete: true }
                ? model.CollisionSoupFor(b => b.Solid && b.Layer != "SKYL_NONCOLLIDABLE") : null;
            return _itemShells[path] = shell is { TriangleCount: > 0 } ? shell : null;
        }
    }

    readonly Dictionary<string, (TriangleSoup? Soup, string? Reason)> _render = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _shut = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The base's model was measured with its own lids and doors shut (after <see cref="Surface"/>).</summary>
    public bool MeasuredShut(FormKey key) => Contact!.Index.BaseMesh.TryGetValue(key, out var rel)
        && _shut.Contains(rel.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? rel : Path.Combine("meshes", rel));
    public (TriangleSoup? Soup, string? Reason) Surface(FormKey key)
    {
        if (!Contact!.Index.BaseMesh.TryGetValue(key, out var rel)) return (null, "no model path");
        var path = rel.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? rel : Path.Combine("meshes", rel);
        if (_render.TryGetValue(path, out var cached)) return cached;
        if (_read(path) is not { } bytes) return _render[path] = (null, "the model could not be loaded");
        var result = NifOverlapGeometry.Measure(bytes, includeTriangles: true);
        if (result.Model is { } model && OverlapIndex.OnlyEditorMarkers(model.Shapes))
            return _render[path] = (null, "only editor markers");
        if (result.ClosedPose) _shut.Add(path);
        return _render[path] = result.UsableForSurfaceIntersection
            ? (result.Soup, null) : (null, result.Reason ?? result.Status.ToString());
    }

    public RefGeometry? Of(FormKey baseKey)
    {
        RefGeometry? g = null;
        if (Contact!.Index.BaseMesh.TryGetValue(baseKey, out var rel))
        {
            var full = rel.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? rel : Path.Combine("meshes", rel);
            if (!_byMesh.TryGetValue(full, out var reading))
            lock (MeshGate)
            if (!_byMesh.TryGetValue(full, out reading))
            {
                var bytes = _read(full);
                var model = bytes is null ? null : NifGeometry.Measure(bytes, includeTriangles: true).Model;
                if (model is not null) Interlocked.Increment(ref MeshesMeasured);
                _byMesh[full] = reading = Decode(model);
            }
            g = reading.Geometry;
            if (reading.Error is { } reason) Contact.SupportReadErrors[baseKey] = reason;
        }
        if (g is null)
        {
            var ob = Contact.Index.ObndBox(baseKey);
            if (!ob.IsEmpty) { Interlocked.Increment(ref ObndFallback); g = new RefGeometry(ob, ContactIndex.BoxSoup(ob), ContactIndex.BoxSoup(ob), 'o', 'o', HostUsable: false, Array.Empty<(string, string)>(), false); }
            else Interlocked.Increment(ref NoGeometry);
        }
        return g;
    }
}
