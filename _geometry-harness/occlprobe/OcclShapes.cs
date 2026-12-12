using SkyWright.Core;
using SkyWright.Engine;

/// <summary>One model/bounds reader for normal geometry and bounded replay, using the winning placement source.</summary>
sealed class OcclShapes(OcclModelSources sources)
{
    internal OcclShapes(AssetResolver assets) : this(new OcclModelSources(assets)) { }
    /// <summary>Bounds are the proof bounds (null when unknown or the model is partial); Nominees are the shapes that may
    /// still nominate views (equal to Bounds for a complete model).</summary>
    internal sealed record Model(string Mesh, PlacementSource? Source, string? Sha256, NifShapeBound[]? Bounds, bool ReadIncomplete,
        bool Partial = false, NifShapeBound[]? Nominees = null, bool DrawsNothing = false);
    readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<Model> Models => _models.Values;

    internal NifShapeBound[]? Stored(string mesh) => Read(mesh).Bounds;

    Model Read(string mesh)
    {
        if (_models.TryGetValue(mesh, out var hit)) return hit;
        var (identity, bytes) = sources.Read(mesh);
        var model = bytes is null ? null : NifGeometry.MeasureVisibleRender(bytes).Model;
        var (bounds, partial, nominees) = model is not null ? Subjects(model) : (null, false, null);
        bool drawsNothing = model is not null && !partial && !model.Shapes.Any(Drawn);
        return _models[mesh] = new(mesh, identity.Source, identity.Sha256, bounds, identity.ReadIncomplete, partial, nominees, drawsNothing);
    }

    /// <summary>Whether a shape is drawn in game, by the owner's rule (a decoded rigid shape is no particle and was read).</summary>
    static bool Drawn(NifShapeGeometry s) => ShapeDrawing.Drawn(s.Name, s.Hidden, particle: false, unread: false);

    /// <summary>The stored spheres of the shapes a view can show. A hidden shape (bit zero on it or an ancestor) is not
    /// drawn, so it is not a subject, nor is an editor marker (the owner: <see cref="ShapeDrawing.Drawn"/>); an effect-shader
    /// shape is one (the renderer reports its material as unsupported, not absent). A model read only in part cannot prove
    /// that nothing is hidden: a shape block the reader did not enumerate, or any shape, hidden ones too, posed at run time
    /// (controller, skin, switch or behaviour graph). Then Partial is set and Bounds is null, and its Nominees are the drawn
    /// shapes that are rigid and have a stored sphere: they may still find a hiding, never prove there is none.</summary>
    internal static (NifShapeBound[]? Bounds, bool Partial, NifShapeBound[]? Nominees) Subjects(NifGeometryModel model)
    {
        var drawn = model.Shapes.Where(Drawn).ToArray();
        if (!model.RenderComplete || model.Shapes.Any(s => s.PoseIssue is not null))
        {
            var rigid = drawn.Where(s => s.PoseIssue is null && s.StoredBound is not null).Select(s => s.StoredBound!).ToArray();
            return (null, true, rigid.Length > 0 ? rigid : null);
        }
        var bounds = drawn.Length > 0 && drawn.All(s => s.StoredBound is not null) ? drawn.Select(s => s.StoredBound!).ToArray() : null;
        return (bounds, false, bounds);
    }

    /// <summary>A pair's reason when its object's mesh was read only in part (<see cref="Subjects"/>).</summary>
    internal const string PartialModel = "the mesh could not be read completely, so SkyWright cannot tell whether a plane hides part of it; look at the object in the game to check";

    /// <summary>A pair's reason when its object's mesh was read but draws nothing a view could show.</summary>
    internal const string NothingDrawn = "cannot tell: the object's model was read, but every shape in it is hidden or an editor marker, so no view can show it; check the mesh in NifSkope";

    /// <summary>The model was read only in part.</summary>
    internal bool Partial(string mesh) => Read(mesh).Partial;

    /// <summary>Why a mesh gives no shape spheres, in one sentence: read only in part (<see cref="PartialModel"/>), read
    /// whole but drawing nothing (<see cref="NothingDrawn"/>), or not read (<see cref="OcclusionAttribution.ModelUnread"/>).</summary>
    internal string UnreadReason(string mesh)
    {
        var model = Read(mesh);
        return model.Partial ? PartialModel
            : model.DrawsNothing && !model.ReadIncomplete ? NothingDrawn : OcclusionAttribution.ModelUnread;
    }

    /// <summary>The attribution owner's answer (<paramref name="attribute"/>, given the shapes to use), with its
    /// "model could not be read" replaced by <see cref="UnreadReason"/> for the mesh behind it. The owner answers so
    /// right after a version's shapes come back null, so that version is the last one consulted.
    /// <paramref name="meshOf"/> names a version's mesh, null when it has none.</summary>
    internal Attribution? Explain(Func<Func<OcclusionVersion, IReadOnlyList<SphereBound>?>, Attribution?> attribute,
        Func<OcclusionVersion, IReadOnlyList<SphereBound>?> spheres, Func<OcclusionVersion, string?> meshOf)
    {
        string? unread = null;
        var answer = attribute(version =>
        {
            var found = spheres(version);
            unread = found is null ? meshOf(version) : null;
            return found;
        });
        return answer is { Reason: OcclusionAttribution.ModelUnread } && unread is not null
            ? answer with { Reason = UnreadReason(unread) } : answer;
    }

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
