using SkyWright.Core;
using SkyWright.Engine;

/// <summary>One model/bounds reader for normal geometry and bounded replay, using the winning placement source.</summary>
sealed class OcclShapes(OcclModelSources sources)
{
    internal OcclShapes(AssetResolver assets) : this(new OcclModelSources(assets)) { }
    internal sealed record Model(string Mesh, PlacementSource? Source, string? Sha256, NifShapeBound[]? Bounds, bool ReadIncomplete);
    readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<Model> Models => _models.Values;

    internal NifShapeBound[]? Stored(string mesh)
    {
        if (_models.TryGetValue(mesh, out var hit)) return hit.Bounds;
        var (identity, bytes) = sources.Read(mesh);
        NifShapeBound[]? bounds = null;
        if (bytes is not null && NifGeometry.MeasureVisibleRender(bytes) is { Model: { } model })
        {
            var complete = model.Shapes.Where(s => s.StoredBound is not null).Select(s => s.StoredBound!).ToArray();
            if (complete.Length > 0 && complete.Length == model.Shapes.Count) bounds = complete;
        }
        _models[mesh] = new(mesh, identity.Source, identity.Sha256, bounds, identity.ReadIncomplete);
        return bounds;
    }

    internal bool ReadIncomplete(string mesh) => _models.TryGetValue(mesh, out var model) && model.ReadIncomplete;

    internal void ConfirmReadBytesUnchanged() => sources.ConfirmUnchanged();
}
