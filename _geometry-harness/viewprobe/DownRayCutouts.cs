using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

namespace ViewProbe;

// An index or a name match can indicate a replacement. Conflicting identifiers cannot
// establish which diffuse applies, so a possible match also makes the sample unresolved.
internal readonly record struct AlternateShape(string Name, int Index)
{
    public bool MayReplace(ShapeAlphaRule rule) => Index == rule.Shape
        || string.Equals(Name, rule.Name, StringComparison.OrdinalIgnoreCase)
        || (Index < 0 && string.IsNullOrWhiteSpace(Name));
}

/// <summary>Only downward clear-at rays ask about texture holes. Use original corners for UVs,
/// even when the render-shape projection compacted vertices or removed whole triangles.</summary>
internal sealed class DownRayCutouts(Func<string, AlphaPlane?> load)
{
    readonly Dictionary<string, Func<int, float, float, AlternateShape[]?, bool?>> _meshes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AlphaPlane?> _textures = new(StringComparer.OrdinalIgnoreCase);
    public DownRayCutouts(AssetResolver assets) : this(Loader(assets)) { }

    static Func<string, AlphaPlane?> Loader(AssetResolver assets)
    {
        var read = TextureAlpha.Reader(assets);
        return path =>
        {
            var (bytes, where) = read(path);
            return bytes is null || where.Ambiguous ? null : TextureAlpha.DecodeDds(bytes, path).Plane;
        };
    }

    public void Note(string mesh, NifGeometryModel model, int[]? kept)
    {
        if (model.Cutouts is not { } cutouts || model.SoupShapeOfTriangle is not { } map
            || model.Soup is not { } soup || map.Count != soup.TriangleCount) return;
        var indices = soup.Indices;
        _meshes[mesh] = (triangle, u, v, swaps) =>
        {
            int source = kept?[triangle] ?? triangle;
            if (!cutouts.TryGetValue(map[source], out var shape)) return true;
            if (swaps is not null)
                foreach (var swap in swaps)
                    if (swap.MayReplace(shape.Rule)) return null;
            if (shape.Rule.Refusal is not null || TextureAlpha.NormalizePath(shape.Rule.TexturePath) is not { } path) return null;
            if (!_textures.TryGetValue(path, out var plane))
            {
                _textures[path] = plane = load(path);
            }
            int i = source * 3;
            return shape.Passes(plane, indices[i], indices[i + 1], indices[i + 2], u, v);
        };
    }

    // Geometry and DDS planes are shared by path. The winning base controls each query.
    public Func<int, float, float, bool?>? For(string mesh, AlternateShape[]? swaps)
        => _meshes.TryGetValue(mesh, out var sample) ? (triangle, u, v) => sample(triangle, u, v, swaps) : null;
}
