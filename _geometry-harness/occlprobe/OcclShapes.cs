using SkyWright.Core;
using SkyWright.Engine;

/// <summary>One model/bounds reader for normal geometry and bounded replay, using the winning placement source.</summary>
sealed class OcclShapes(OcclModelSources sources)
{
    internal OcclShapes(AssetResolver assets) : this(new OcclModelSources(assets)) { }
    /// <summary>Bounds are the proof bounds (null when unknown or the model is partial); Nominees are the shapes that may
    /// still nominate views (equal to Bounds for a complete model).</summary>
    internal sealed record Model(string Mesh, PlacementSource? Source, string? Sha256, NifShapeBound[]? Bounds, bool ReadIncomplete,
        bool Partial = false, NifShapeBound[]? Nominees = null);
    readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<Model> Models => _models.Values;

    internal NifShapeBound[]? Stored(string mesh) => Read(mesh).Bounds;

    Model Read(string mesh)
    {
        if (_models.TryGetValue(mesh, out var hit)) return hit;
        var (identity, bytes) = sources.Read(mesh);
        var (bounds, partial, nominees) = bytes is not null && NifGeometry.MeasureVisibleRender(bytes) is { Model: { } model }
            ? Subjects(model) : (null, false, null);
        return _models[mesh] = new(mesh, identity.Source, identity.Sha256, bounds, identity.ReadIncomplete, partial, nominees);
    }

    /// <summary>The stored spheres of the shapes a view can show. A hidden shape (bit zero on it or an ancestor) is not
    /// drawn, so it is not a subject, nor is an editor marker (the owner: <see cref="ShapeDrawing.Drawn"/>); an effect-shader
    /// shape is one (the renderer reports its material as unsupported, not absent). A model read only in part cannot prove
    /// that nothing is hidden: a shape block the reader did not enumerate, or any shape, hidden ones too, posed at run time
    /// (controller, skin, switch or behaviour graph). Then Partial is set and Bounds is null, and its Nominees are the drawn
    /// shapes that are rigid and have a stored sphere: they may still find a hiding, never prove there is none.</summary>
    internal static (NifShapeBound[]? Bounds, bool Partial, NifShapeBound[]? Nominees) Subjects(NifGeometryModel model)
    {
        var drawn = model.Shapes.Where(s => ShapeDrawing.Drawn(s.Name, s.Hidden, particle: false, unread: false)).ToArray();
        if (!model.RenderComplete || model.Shapes.Any(s => s.PoseIssue is not null))
        {
            var rigid = drawn.Where(s => s.PoseIssue is null && s.StoredBound is not null).Select(s => s.StoredBound!).ToArray();
            return (null, true, rigid.Length > 0 ? rigid : null);
        }
        var bounds = drawn.Length > 0 && drawn.All(s => s.StoredBound is not null) ? drawn.Select(s => s.StoredBound!).ToArray() : null;
        return (bounds, false, bounds);
    }

    /// <summary>A pair's reason when its object's mesh was read only in part (<see cref="Subjects"/>).</summary>
    internal const string PartialModel = "the mesh could not be read completely, so SkyWright cannot tell whether a plane hides part of it";

    /// <summary>The model was read only in part.</summary>
    internal bool Partial(string mesh) => Read(mesh).Partial;

    /// <summary>The world spheres of the mesh's subject shapes placed by <paramref name="version"/>, or null when unknown.</summary>
    internal IReadOnlyList<SphereBound>? Place(string mesh, OcclusionVersion version)
    {
        var stored = Stored(mesh);
        return ReadIncomplete(mesh) ? null : OcclCandidates.PlaceAll(stored, version);
    }

    /// <summary>The world spheres of the shapes that may nominate views (<see cref="Subjects"/>), placed by
    /// <paramref name="version"/>, or null when there are none. For a partial model they prove no absence.</summary>
    internal IReadOnlyList<SphereBound>? Nominate(string mesh, OcclusionVersion version)
    {
        var nominees = Read(mesh).Nominees;
        return ReadIncomplete(mesh) ? null : OcclCandidates.PlaceAll(nominees, version);
    }

    internal bool ReadIncomplete(string mesh) => _models.TryGetValue(mesh, out var model) && model.ReadIncomplete;

    internal void ConfirmReadBytesUnchanged() => sources.ConfirmUnchanged();
}
