using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>Only downward clear-at rays ask about texture holes. Use original corners for UVs,
/// even when the render-shape projection compacted vertices or removed whole triangles.</summary>
internal sealed class DownRayCutouts(AssetResolver assets)
{
    readonly Dictionary<string, Func<int, float, float, bool?>> _meshes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AlphaPlane?> _textures = new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string, (byte[]? Bytes, TextureProvenance Where)> _read = TextureAlpha.Reader(assets);

    public void Note(string mesh, NifGeometryModel model, int[]? kept)
    {
        if (model.Cutouts is not { } cutouts || model.SoupShapeOfTriangle is not { } map
            || model.Soup is not { } soup || map.Count != soup.TriangleCount) return;
        var indices = soup.Indices;
        _meshes[mesh] = (triangle, u, v) =>
        {
            int source = kept?[triangle] ?? triangle;
            if (!cutouts.TryGetValue(map[source], out var shape)) return true;
            if (shape.Rule.Refusal is not null || TextureAlpha.NormalizePath(shape.Rule.TexturePath) is not { } path) return null;
            if (!_textures.TryGetValue(path, out var plane))
            {
                var (bytes, where) = _read(path);
                plane = bytes is null || where.Ambiguous ? null : TextureAlpha.DecodeDds(bytes, path).Plane;
                _textures[path] = plane;
            }
            int i = source * 3;
            return shape.Passes(plane, indices[i], indices[i + 1], indices[i + 2], u, v);
        };
    }

    public Func<int, float, float, bool?>? For(string mesh) => _meshes.GetValueOrDefault(mesh);
}
