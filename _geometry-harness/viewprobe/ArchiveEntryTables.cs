using System.Collections.Concurrent;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>
/// The archive reads a scene build makes when SkyRender asks SkyWright to extract one file (<see cref="HcBsaProvider"/>):
/// each archive's table is read once for the life of this object, through <see cref="ArchiveReadScope"/> (the owner of
/// "one table read per pass"), instead of once per extracted file as <see cref="SkyWright.Core.AssetResolver.TryReadArchiveEntry"/>
/// does. A Markarth build extracts about 1,100 files from a dozen archives; each of those reads parsed the whole table of
/// an archive holding tens of thousands of entries.
///
/// <para>The bytes are the static read's (the first matching entry in table order, null when absent; an archive that
/// cannot be read throws), and an archive whose size or write time changed since its table was read refuses with
/// <see cref="IOException"/>, as the scope does. One scope and one lock per archive: reads of different archives run in
/// parallel, reads of one archive one at a time (nothing documents a Mutagen archive entry as safe to read from two
/// threads at once). A table is a dictionary of entry names; no file handle is held between reads.</para>
///
/// <para>Unlike <see cref="ArchiveReadScope"/>'s own one-pass use, the tables here live as long as the session's asset view
/// (one viewprobe run, the app's whole session): outside the session reuse's mesh budget, and never released before it
/// ends. Measured 2026-12-01 (round2/logs/tablemem.log, one scope over the game's twelve base archives): 0.1 to 12.3 MiB
/// per table, 48.6 MiB for the twelve, the meshes and misc archives largest (many small entries). After a table read
/// each archive could be opened exclusively, so no handle is held: Mutagen's reader opens a stream through its stream
/// getter on each access (the measure's stack shows BsaReader.GetStream), and a replaced archive is not locked.</para>
/// </summary>
internal sealed class ArchiveEntryTables
{
    sealed class One(SkyWright.Core.FileStamp stamp)
    {
        internal readonly ArchiveReadScope Scope = new();
        /// <summary>The archive's size and write time when this table was started (before its table is read).</summary>
        internal readonly SkyWright.Core.FileStamp Stamp = stamp;
    }

    readonly ConcurrentDictionary<string, One> _archives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each archive this object read, with its stamp when its table was read (SceneSessionReuse.ArchiveChanged).</summary>
    internal IEnumerable<(string Path, SkyWright.Core.FileStamp Stamp)> Stamps => _archives.Select(kv => (kv.Key, kv.Value.Stamp)).ToList();

    /// <summary>Archive tables read so far (one per archive used).</summary>
    internal int TablesRead => _archives.Values.Sum(a => { lock (a) return a.Scope.TablesRead; });

    /// <summary>Drop an archive's table (a session starting over because the archive changed on disk,
    /// SceneSessionReuse.Begin): its next read reads the table again and takes a new stamp; until then it is not among
    /// <see cref="Stamps"/>, so a session that reads nothing more from it does not start over again.</summary>
    internal void Forget(string archivePath) => _archives.TryRemove(Path.GetFullPath(archivePath), out _);

    /// <summary>As <see cref="SkyWright.Core.AssetResolver.TryReadArchiveEntry"/>, through this object's table of the archive.</summary>
    internal byte[]? TryRead(string archivePath, string entryPath)
    {
        var key = Path.GetFullPath(archivePath);
        var one = _archives.GetOrAdd(key, k => new One(SkyWright.Core.FileStamp.Of(k)));
        try { lock (one) return one.Scope.TryRead(archivePath, entryPath); }
        catch (IOException)
        {
            // the archive changed since its table was read (a mod reinstalled while the window is open), or the read
            // failed: read its table again, once; a second failure is the read's own error
            var fresh = new One(SkyWright.Core.FileStamp.Of(key));
            _archives[key] = fresh;
            lock (fresh) return fresh.Scope.TryRead(archivePath, entryPath);
        }
    }

    /// <summary>The tables of the archives one session's asset view reads: shared by every resolver built over the same
    /// <see cref="SkyWright.Core.AssetResolver"/>, and gone with it.</summary>
    internal static ArchiveEntryTables For(SkyWright.Core.AssetResolver assets) => Shared.GetValue(assets, _ => new ArchiveEntryTables());
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SkyWright.Core.AssetResolver, ArchiveEntryTables> Shared = new();
}
