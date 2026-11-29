using System.Security.Cryptography;
using HousecarlCore;
using SkyWright.Engine;

/// <summary>One model/bounds reader for normal geometry and bounded replay, using the winning placement source.</summary>
sealed class OcclShapes(AssetResolver assets, bool captureIdentity = false)
{
    internal sealed record Model(string Mesh, PlacementSource? Source, string? Sha256, NifShapeBound[]? Bounds, bool ReadIncomplete);
    readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyCollection<Model> Models => _models.Values;

    internal NifShapeBound[]? Stored(string mesh)
    {
        if (_models.TryGetValue(mesh, out var hit)) return hit.Bounds;
        var full = mesh.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? mesh : Path.Combine("meshes", mesh);
        var resolution = assets.ResolveForPlacement(full);
        var source = resolution.Sources.FirstOrDefault();
        var bytes = source is null ? null : AssetResolver.ReadPlacementSource(source).Bytes;
        NifShapeBound[]? bounds = null;
        if (bytes is not null && NifGeometry.MeasureVisibleRender(bytes) is { Model: { } model })
        {
            var complete = model.Shapes.Where(s => s.StoredBound is not null).Select(s => s.StoredBound!).ToArray();
            if (complete.Length > 0 && complete.Length == model.Shapes.Count) bounds = complete;
        }
        _models[mesh] = new(mesh, source, bytes is null || !captureIdentity ? null : Convert.ToHexString(SHA256.HashData(bytes)), bounds, resolution.ReadIncomplete);
        return bounds;
    }

    internal bool ReadIncomplete(string mesh) => _models.TryGetValue(mesh, out var model) && model.ReadIncomplete;

    internal void ConfirmReadBytesUnchanged()
    {
        foreach (var model in _models.Values)
        {
            if (model.Source is null || model.Sha256 is null) continue;
            var bytes = AssetResolver.ReadPlacementSource(model.Source).Bytes;
            if (bytes is null || Convert.ToHexString(SHA256.HashData(bytes)) != model.Sha256)
                throw new IOException($"The model {model.Mesh} changed during the audit; retry with stable assets.");
        }
    }
}
