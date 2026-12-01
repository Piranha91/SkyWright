using System.Collections.Concurrent;
using SkyRender;

namespace ViewProbe;

/// <summary>
/// What one session's whole-scene builds keep for the next one (the conflict review workbench opening cell after cell on
/// one load order, in one process). Before this, every scene made a new asset resolver, so a second open of the same cell
/// extracted every archived file again (1,091 files, 829 MiB for Markarth) and read every mesh again.
///
/// <para>Kept for the life of the session's <see cref="SkyWright.Core.AssetResolver"/> (one viewprobe run; the files the
/// resolver extracted live in the process's own extraction scratch, removed at exit as before):
/// <list type="bullet">
/// <item>the resolver and its decoded-pixel cache (<see cref="CellAssets"/>), for one key of data folder, mod folders and
/// texture policy. The resolver remembers what it extracted; the pixel cache is SkyRender's, bounded by its own byte
/// budget.</item>
/// <item>each distinct mesh's read (<see cref="TexturedScene.ReadAheadEntry"/>: identity, bounds, the built shapes),
/// bounded: when the meshes kept pass <see cref="MeshBudgetBytes"/>, those the scene just built did not use are dropped.</item>
/// </list>
/// Only the window's own scenes reuse (an interactive, whole-scene build with no measurement mode, no retained graphics and
/// no test hooks); a static capture, a cell lease and a live slice keep their own lifetimes.</para>
/// </summary>
internal sealed class SceneSessionReuse
{
    /// <summary>The meshes kept between scenes stop growing here (estimated from their arrays).</summary>
    internal const long MeshBudgetBytes = 768L * 1024 * 1024;

    string? _assetsKey;
    CellAssets? _assets;
    internal readonly ConcurrentDictionary<string, TexturedScene.ReadAheadEntry> Meshes = new(StringComparer.OrdinalIgnoreCase);
    long _meshBytes;

    /// <summary>This session's budget (<see cref="MeshBudgetBytes"/>; a test sets a small one).</summary>
    internal long BudgetBytes { get; init; } = MeshBudgetBytes;
    internal int AssetsMade { get; private set; }
    internal long MeshBytes => Interlocked.Read(ref _meshBytes);

    /// <summary>The session's resolver and pixel cache for <paramref name="key"/>; a different key makes new ones.</summary>
    internal CellAssets Assets(string key, Func<CellAssets> make)
    {
        if (_assets is null || _assetsKey != key)
        {
            _assets = make(); _assetsKey = key; AssetsMade++;
            Meshes.Clear(); Interlocked.Exchange(ref _meshBytes, 0);   // a mesh read belongs to the resolver that found it
        }
        return _assets;
    }

    /// <summary>Keep one mesh read for later scenes.</summary>
    internal void Keep(string rel, TexturedScene.ReadAheadEntry read)
    {
        if (Meshes.TryAdd(rel, read)) Interlocked.Add(ref _meshBytes, BytesOf(read));
    }

    /// <summary>After a build: past the budget, drop every kept mesh the build did not use. Returns how many it dropped.</summary>
    internal int Trim(IReadOnlySet<string> used)
    {
        if (MeshBytes <= BudgetBytes) return 0;
        int dropped = 0;
        foreach (var rel in Meshes.Keys.Where(k => !used.Contains(k)).ToList())
            if (Meshes.TryRemove(rel, out var gone)) { Interlocked.Add(ref _meshBytes, -BytesOf(gone)); dropped++; }
        return dropped;
    }

    internal static long BytesOf(TexturedScene.ReadAheadEntry read)
    {
        long b = 256;
        foreach (var m in read.Inline?.Built ?? [])
            b += 12L * ((m.Positions?.Length ?? 0) + (m.Normals?.Length ?? 0) + (m.Tangents?.Length ?? 0) + (m.Bitangents?.Length ?? 0))
               + 8L * (m.TextureCoordinates?.Length ?? 0) + 4L * (m.Indices?.Length ?? 0) + 16L * (m.VertexColors?.Length ?? 0) + 512;
        if (read.Source.Model is { } model) b += 256L * model.Shapes.Count;
        return b;
    }

    /// <summary>The session of the asset view <paramref name="assets"/>, made on first use and gone with it.</summary>
    internal static SceneSessionReuse For(SkyWright.Core.AssetResolver assets) => Sessions.GetValue(assets, _ => new SceneSessionReuse());
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkyWright.Core.AssetResolver, SceneSessionReuse> Sessions = new();
}
