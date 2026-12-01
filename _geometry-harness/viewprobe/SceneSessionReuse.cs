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
/// <item>each distinct mesh's read (<see cref="TexturedScene.ReadAheadEntry"/>: identity, bounds, the built shapes), with
/// whether it read the identity and bounds and the stamp of the file it came from. When the meshes kept pass
/// <see cref="MeshBudgetBytes"/>, those the scene just built did not use are dropped: a soft budget, since one scene larger
/// than it keeps all of its own reads.</item>
/// </list>
/// A file changed during the session is read again: before each scene a kept read whose source stamp changed is dropped
/// (<see cref="ToRead"/>), and an archive changed since its table was read starts the session over
/// (<see cref="ArchiveChanged"/>), because the resolver would otherwise serve what it extracted from the old archive.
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
        // replaces a kept read: a read with the bounds a later scene needed completes one kept without them
        if (Meshes.TryRemove(rel, out var old)) Interlocked.Add(ref _meshBytes, -BytesOf(old));
        if (Meshes.TryAdd(rel, read)) Interlocked.Add(ref _meshBytes, BytesOf(read));
    }

    /// <summary>The meshes of a scene that must be read: every one not kept; every one kept from a file whose stamp
    /// (<see cref="StampOf"/>) is no longer <paramref name="stampNow"/>'s (that read is dropped here: the modder changed the
    /// file); and, where the scene needs identity and bounds (it has occlusion planes), every one kept without them (the
    /// new read replaces it through <see cref="Keep"/>, so the kept read then holds them for every later scene).</summary>
    internal List<string> ToRead(IEnumerable<string> rels, bool needBounds, Func<string, string> stampNow)
    {
        var read = new List<string>();
        foreach (var r in rels)
        {
            if (!Meshes.TryGetValue(r, out var kept)) { read.Add(r); continue; }
            if (!string.Equals(kept.Stamp, stampNow(r), StringComparison.Ordinal)) { Drop(r); read.Add(r); continue; }
            if (needBounds && !kept.BoundsRead) read.Add(r);
        }
        return read;
    }

    /// <summary>A kept read as a scene of this kind would have read it fresh: without occlusion planes a scene reads no
    /// identity or bounds (RenderToPng's ReadSource answers "model asset missing" and the renderer's read is not hashed), so a
    /// read kept with them is shown to it without them. The answers then never depend on the order cells were opened.</summary>
    internal static TexturedScene.ReadAheadEntry Project(TexturedScene.ReadAheadEntry kept, bool needBounds)
        => needBounds ? kept : kept with
        {
            Source = (null, "", "model asset missing"),
            Inline = kept.Inline is { } i ? i with { InputHash = "", Changed = false } : null,
        };

    /// <summary>The first archive whose size or write time differs from when this session first read its table, or null.
    /// The session's resolver serves what it extracted from the old archive, so a change starts the session over
    /// (<see cref="Restart"/>).</summary>
    internal string? ArchiveChanged(ArchiveEntryTables tables) => ChangedArchives(tables).FirstOrDefault();

    /// <summary>Every archive whose size or write time differs from when this session read its table.</summary>
    internal static List<string> ChangedArchives(ArchiveEntryTables tables)
        => tables.Stamps.Where(t => !SkyWright.Core.FileStamp.Of(t.Path).Equals(t.Stamp)).Select(t => t.Path).ToList();

    /// <summary>The start of one of the window's scenes (TexturedScene calls this, and the tests call it the same way):
    /// the session this scene keeps its reads in, or null when it keeps none. Not a reuse kind of build: null. The lean
    /// way: what the session kept is dropped and null (the scene makes its own). An archive changed since the session read
    /// its table: the session starts over, the changed archives' tables are dropped (so a later scene that reads nothing
    /// from them does not start over again; one that does reads the new table), and <paramref name="say"/> is given one
    /// line.</summary>
    internal static SceneSessionReuse? Begin(SkyWright.Core.AssetResolver assets, bool reuseKind, bool lean, Action<string> say)
    {
        if (!reuseKind) return null;
        var session = For(assets);
        if (lean) { session.Restart(); return null; }
        var tables = ArchiveEntryTables.For(assets);
        var changed = ChangedArchives(tables);
        if (changed.Count > 0)
        {
            session.Restart();
            foreach (var path in changed) tables.Forget(path);
            string names = Path.GetFileName(changed[0]) + (changed.Count > 1 ? $" and {changed.Count - 1} other archive(s)" : "");
            say($"session reuse: {names} changed on disk since this session read it; its files are read again and nothing earlier scenes read is reused");
        }
        return session;
    }

    /// <summary>Drop the resolver, its pixel cache and every kept read: the next scene makes new ones.</summary>
    internal void Restart()
    {
        _assets = null; _assetsKey = null;
        Meshes.Clear(); Interlocked.Exchange(ref _meshBytes, 0);
    }

    /// <summary>The stamp a kept read is checked against: the winning source of <paramref name="rel"/> in the session's
    /// load order with its size and write time, the archive's for an archived file. <paramref name="archives"/> caches an
    /// archive's stamp for one scene.</summary>
    internal static string StampOf(SkyWright.Core.AssetResolver assets, string rel, Dictionary<string, string> archives)
    {
        var src = assets.ResolveForPlacement(rel).Sources.FirstOrDefault();
        if (src is null) return "absent";
        if (src.ArchivePath is { Length: > 0 } a)
        {
            if (!archives.TryGetValue(a, out var s)) archives[a] = s = SkyWright.Core.FileStamp.Of(a).ToString();
            return "archive|" + a + "|" + s;
        }
        return "loose|" + src.LooseFilePath + "|" + (src.LooseFilePath is { } p ? SkyWright.Core.FileStamp.Of(p).ToString() : "");
    }

    void Drop(string rel)
    {
        if (Meshes.TryRemove(rel, out var gone)) Interlocked.Add(ref _meshBytes, -BytesOf(gone));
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
