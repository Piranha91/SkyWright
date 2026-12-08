using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

// ======================================================================
//  WorldReadFile — ONE PLUGIN'S PREPARED FILE for the shared world read.
//
//  Layout (little-endian):
//    header   magic "SWWORLD1", schema (int32), reader source/parser identity (16 bytes), the plugin's content sha256 (32 bytes),
//             total file length (int64), section count (int32), then per section: kind (int32), offset (int64),
//             length (int64), sha256 of its bytes (32 bytes)
//    sections Placements (every cell's placed records, one blob per cell), Meta (plugin name, key table), Cells,
//             Directory, Bases; later schemas add kinds to the table. Schema 8 adds raw base/enable-parent -> cell memberships; 9 a primitive's colour.
//             Schema 6 adds conservative
//             navmesh vertex-grid bounds and completeness to cell rows, and duplicate bits to the navmesh directory. Schema 5 gives each cell row
//             the box of the grid squares its placed records stand in, and each directory row a duplicate bit. Schema 3 gives each
//             cell row where its record sits in the plugin (WorldCellLocation) and whether it holds a persistent reference.
//    end      "SWWEND!!"
//  A file whose header, length, end marker or a loaded section's hash does not match is not read: it is rebuilt from the
//  plugin. A cell blob is checked against its own hash when it is read. Every FormKey is stored against the file's own
//  key table (the plugin's masters and itself as Mutagen resolved them), so the file does not depend on the load order.
// ======================================================================

/// <summary>One placed record as a prepared file holds it.</summary>
/// <param name="RecordType">The placed arm's catalog name, kept for a record with no placement data (a DeletedRef carries it).</param>
readonly record struct WorldEntry(FormKey Key, PlacedRef? Ref, bool Persistent, bool Deleted, string? RecordType = null);

/// <summary>One cell as one plugin's prepared file holds it.</summary>
/// <param name="Interior">By the cell's group (unit 1's WorldCell rule); <paramref name="FcInterior"/>, <paramref name="FcWorldspace"/> and
/// <paramref name="FcGrid"/> are the facts <see cref="PlacementExtract.FromCell"/> gives (the record's own flag and grid).</param>
/// <param name="Offset">The cell's references blob; <paramref name="DataOffset"/> its navmesh and land blob, read only when asked.</param>
sealed record WorldFileCell(FormKey Cell, string? EditorId, bool Interior, FormKey? Worldspace, (int X, int Y)? Grid, bool IsPersistentCell,
                            long Offset, int Length, ulong Check,
                            bool FcInterior, FormKey FcWorldspace, (int X, int Y)? FcGrid, long DataOffset, int DataLength, ulong DataCheck,
                            bool HoldsPersistent, WorldCellLocation Location, (int MinX, int MinY, int MaxX, int MaxY)? PlacedSquares = null,
                            (int MinX, int MinY, int MaxX, int MaxY)? NavmeshSquares = null, bool NavmeshBoundsComplete = false);

/// <summary>Where a cell record sits in its plugin, as <see cref="PlacementExtract.FromMod"/> walks it: an interior by its
/// block, sub-block and place in the sub-block; a worldspace's persistent cell by the worldspace's place in the
/// worldspace group; an exterior by the worldspace's place, its block, sub-block and place in the sub-block.</summary>
public readonly record struct WorldCellLocation(WorldCellKind Kind, int A, int B, int C, int D);

/// <summary>Which of the plugin's cell groups a cell record is in.</summary>
public enum WorldCellKind : byte { Interior = 0, PersistentCell = 1, Exterior = 2 }

/// <summary>One record of a plugin, in its EnumerateMajorRecords order, as the Base Object Swapper's index notes it: a
/// record of a top-level group by its key only (the reader hands the live record over), any other record (a cell, a
/// placed record, a navmesh, a LAND, a dialogue child) with what <see cref="BosFormIndex.Note(FormKey, bool, string?, BosCellRecord?)"/> reads.</summary>
public readonly record struct BosEntry(FormKey Key, bool TopLevel, bool Deleted, string? EditorId, BosCellRecord? Cell);

/// <summary>A plugin's swapper section: every record in its own order, the cells the walk notes, every placed reference's
/// list membership in walk order.</summary>
public sealed record WorldBosSection(List<BosEntry> Records, List<(FormKey Cell, FormKey Worldspace)> Cells, List<(FormKey Reference, bool Persistent)> Placed);

/// <summary>A cell's navmesh and land content as a prepared file holds it.</summary>
sealed record WorldCellData(List<NavmeshGeometry> Navmeshes, float[,]? Land, string? LandUnreadableReason, bool LandDeclaresNoHeights,
                            List<DeletedNavmesh> DeletedNavmeshes);

/// <summary>One base record's facts as one plugin's prepared file holds them.</summary>
readonly record struct WorldFileBase(string TypeName, string? EditorId, string? Model, string? FemaleModel, Vec3? Obnd, bool IsMarker, bool LightCanBeCarried);

/// <summary>A prepared file's tables, loaded; the cell blobs stay on disk until a read asks for them.</summary>
sealed class WorldFile
{
    public required string FilePath { get; init; }
    public required string PluginName { get; init; }
    public required ModKey[] Keys { get; init; }
    public required Dictionary<ModKey, ushort> KeyIndex { get; init; }
    public required WorldFileCell[] Cells { get; init; }
    public required ulong[] DirKeys { get; init; }
    public required int[] DirCell { get; init; }
    public required byte[] DirFlags { get; init; }
    public required ulong[] BaseKeys { get; init; }
    public required WorldFileBase[] Bases { get; init; }
    public required Dictionary<ulong, int[]> BaseCells { get; init; }
    public required Dictionary<ulong, int[]> ParentCells { get; init; }
    public required ulong[] NavKeys { get; init; }
    public required int[] NavCell { get; init; }
    public required byte[] NavFlags { get; init; }
    /// <summary>The swapper section's place and hash; it is read only when asked (<see cref="ReadBos"/>).</summary>
    public required (long Off, long Len, byte[] Sha) BosAt { get; init; }

    /// <summary>The swapper section, checked against the hash the header states.</summary>
    public WorldBosSection ReadBos()
    {
        byte[] buf;
        if (Bytes is { } all) buf = all.AsSpan(checked((int)BosAt.Off), checked((int)BosAt.Len)).ToArray();
        else
        {
            buf = new byte[checked((int)BosAt.Len)];
            using var h = File.OpenHandle(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            int got = 0;
            while (got < buf.Length)
            {
                int n = RandomAccess.Read(h, buf.AsSpan(got), BosAt.Off + got);
                if (n <= 0) throw new WorldFileUnreadable("swapper section cut short");
                got += n;
            }
        }
        if (!SHA256.HashData(buf).AsSpan().SequenceEqual(BosAt.Sha)) throw new WorldFileUnreadable("swapper section hash differs");
        return WorldReadFile.DecodeBos(buf, Keys);
    }
    /// <summary>The whole file, held in memory when it could not be renamed into place (another reader held the old
    /// one): its temporary copy is then deleted at once, so none is left behind.</summary>
    public byte[]? Bytes { get; set; }

    /// <summary><see cref="FlagDuplicate"/> (references from schema 5, navmeshes from schema 6): the plugin holds more than one record; the row is the
    /// last one walked.</summary>
    public const byte FlagPersistent = 1, FlagDeleted = 2, FlagPlacement = 4, FlagDuplicate = 8;

    /// <summary>The directory row of a reference, or -1 when this plugin holds no record of it.</summary>
    public int Find(FormKey key) => Search(DirKeys, key);
    public int FindBase(FormKey key) => Search(BaseKeys, key);
    /// <summary>The navmesh directory row of a navmesh, or -1 when this plugin holds no record of it.</summary>
    public int FindNav(FormKey key) => Search(NavKeys, key);

    public IReadOnlyList<int> PlacementCells(FormKey key, bool parent)
        => KeyIndex.TryGetValue(key.ModKey, out var li)
            && (parent ? ParentCells : BaseCells).TryGetValue(((ulong)li << 32) | key.ID, out var rows) ? rows : Array.Empty<int>();

    int Search(ulong[] keys, FormKey key)
    {
        if (!KeyIndex.TryGetValue(key.ModKey, out var li)) return -1;
        int i = Array.BinarySearch(keys, ((ulong)li << 32) | key.ID);
        return i < 0 ? -1 : i;
    }

    /// <summary>One cell's placed records, checked against the hash its table row states.</summary>
    public List<WorldEntry> ReadCell(int cellIndex)
    {
        var c = Cells[cellIndex];
        return WorldReadFile.DecodeCell(Blob(c.Offset, c.Length, c.Check), Keys);
    }

    /// <summary>One cell's navmeshes and land, checked against the hash its table row states.</summary>
    public WorldCellData ReadCellData(int cellIndex)
    {
        var c = Cells[cellIndex];
        return WorldReadFile.DecodeCellData(Blob(c.DataOffset, c.DataLength, c.DataCheck), Keys);
    }

    byte[] Blob(long offset, int length, ulong check)
    {
        byte[] buf;
        if (Bytes is { } all) buf = all.AsSpan(checked((int)offset), length).ToArray();
        else
        {
            buf = new byte[length];
            using var h = File.OpenHandle(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            int got = 0;
            while (got < buf.Length)
            {
                int n = RandomAccess.Read(h, buf.AsSpan(got), offset + got);
                if (n <= 0) throw new WorldFileUnreadable("cell blob cut short");
                got += n;
            }
        }
        if (WorldReadFile.Check(buf) != check) throw new WorldFileUnreadable("cell blob hash differs");
        return buf;
    }
}

/// <summary>A prepared file that cannot be read as it stands; the reader rebuilds it.</summary>
sealed class WorldFileUnreadable(string why) : Exception(why);

static class WorldReadFile
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("SWWORLD1"), EndMarker = Encoding.ASCII.GetBytes("SWWEND!!");
    const int KindPlacements = 1, KindMeta = 2, KindCells = 3, KindDirectory = 4, KindBases = 5, KindNavDirectory = 6, KindBos = 7, KindPlacementLinks = 8;
    const int FixedHeader = 8 + 4 + 16 + 32 + 8 + 4, SectionRow = 4 + 8 + 8 + 32;
    static readonly int[] Kinds = { KindPlacements, KindMeta, KindCells, KindDirectory, KindBases, KindNavDirectory, KindBos, KindPlacementLinks };
    /// <summary>The header's length; the first cell's data starts here.</summary>
    internal static int HeaderLength => FixedHeader + Kinds.Length * SectionRow;

    /// <summary>Where the prepared file of a plugin with this content and name lives in the cache folder. The name is
    /// part of the key because a plugin's own records take their FormKeys from its file name.</summary>
    /// <remarks>Inside <see cref="BuildFolder"/>: Debug and Release builds, or two worktrees, sharing one cache folder keep
    /// one set of files each instead of re-preparing each other's.</remarks>
    internal static string PathFor(string cacheFolder, string contentSha, string pluginName, int? schema = null, Guid? engine = null)
    {
        var tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pluginName.ToLowerInvariant())))[..16].ToLowerInvariant();
        return Path.Combine(BuildFolder(cacheFolder, schema ?? WorldRead.Schema, engine ?? WorldRead.EngineVersion), $"{contentSha}-{tag}.swr");
    }

    /// <summary>The folder of one schema's and one Engine build's prepared files: <c>s{schema}-{first 12 hex of the build's
    /// module version id}</c> under the cache folder.</summary>
    internal static string BuildFolder(string cacheFolder, int schema, Guid engine) =>
        Path.Combine(cacheFolder, $"s{schema}-{engine.ToString("N")[..12]}");

    /// <summary>The sha256 of a file's content, lower-case hex.</summary>
    internal static string ContentSha(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>The sha256 of a loaded parser library, lower-case hex. Opened sharing read, write and delete: the library is
    /// in use by this and other processes (the app and a preload it starts share one folder's files), and a handle any of
    /// them holds, or one a launcher's file hooks hold (Mod Organizer 2's), must not stop it being read (item 8). A file
    /// changed while it is read gives a hash no prepared file has, so its facts are prepared again, never wrongly reused.</summary>
    internal static string LibrarySha(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>The sha256 of a stream's content from its start, lower-case hex.</summary>
    internal static string ContentSha(Stream s)
    {
        s.Position = 0;
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    internal static ulong Check(ReadOnlySpan<byte> data) => BitConverter.ToUInt64(SHA256.HashData(data), 0);

    /// <summary>Prepare <paramref name="pluginPath"/> into <paramref name="outPath"/>, stating the given content hash,
    /// schema and Engine version in its header: written to a temporary file in the same folder, flushed, then renamed.
    /// Returns the path the file was left at.</summary>
    internal static string WriteFor(string pluginPath, string contentSha, string outPath, int schema, Guid engine, byte[]? content = null)
    {
        var tmp = outPath + ".partial-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
            {
                Write(fs, pluginPath, content, contentSha, schema, engine);
                fs.Flush(flushToDisk: true);
            }
            try { File.Move(tmp, outPath, overwrite: true); return outPath; }
            catch (IOException) { return tmp; }   // another process holds the old file open: this reader uses its own complete copy
            catch (UnauthorizedAccessException) { return tmp; }
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    // ---------------------------------------------------------------- preparing

    sealed class KeyTable
    {
        public readonly List<ModKey> Keys = new();
        readonly Dictionary<ModKey, ushort> _ix = new();
        public ushort Of(ModKey k)
        {
            if (_ix.TryGetValue(k, out var i)) return i;
            if (Keys.Count >= 0xFFFE) throw new InvalidOperationException("more than 65,534 masters");
            i = (ushort)Keys.Count; Keys.Add(k); _ix[k] = i; return i;
        }
        public ulong Packed(FormKey k) => ((ulong)Of(k.ModKey) << 32) | k.ID;
    }

    sealed class CellBuild
    {
        public required FormKey Cell; public string? EditorId; public bool Interior; public FormKey? Worldspace; public (int, int)? Grid; public bool IsPersistent;
        public WorldCellLocation Location;
        public readonly List<WorldEntry> Entries = new();
        public required CellPlacements Cp;   // FromCell's own answer: its facts, navmeshes and land are written as given
    }

    /// <summary>Open the plugin as a lazy overlay: from the file, or, given its <paramref name="content"/>, from those bytes,
    /// with the strings and archives looked for where an open from the file looks for them (the plugin's own folder).</summary>
    static ISkyrimModDisposableGetter OpenMod(string pluginPath, byte[]? content, bool textEncoding)
    {
        var param = textEncoding ? PluginTextEncoding.ReadFor(pluginPath) : null;
        if (content is null) return SkyrimMod.CreateFromBinaryOverlay(pluginPath, SkyrimRelease.SkyrimSE, param);
        string dir = Path.GetDirectoryName(Path.GetFullPath(pluginPath))!;
        var p = param ?? Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryReadParameters.Default;
        p = p with { StringsParam = (p.StringsParam ?? new Mutagen.Bethesda.Strings.StringsReadParameters()) with { StringsFolderOverride = Path.Combine(dir, "Strings"), BsaFolderOverride = dir } };
        return SkyrimMod.CreateFromBinaryOverlay(new MemoryStream(content, writable: false), SkyrimRelease.SkyrimSE, ModKey.FromFileName(Path.GetFileName(pluginPath)), p);
    }

    static ((int MinX, int MinY, int MaxX, int MaxY)? Squares, bool Complete) NavBounds(CellPlacements cell)
    {
        bool complete = cell.DeletedNavmeshes?.All(n => n.FlaggedDeleted) ?? false;
        (int MinX, int MinY, int MaxX, int MaxY)? bounds = null;
        foreach (var mesh in cell.Navmeshes)
        {
            if (mesh.Deleted) continue;
            if (mesh.Vertices.Count == 0 || mesh.Triangles.Any(t => t.A < 0 || t.B < 0 || t.C < 0
                || t.A >= mesh.Vertices.Count || t.B >= mesh.Vertices.Count || t.C >= mesh.Vertices.Count)) complete = false;
            foreach (var v in mesh.Vertices)
            {
                if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)
                    || Math.Abs((double)v.X / WorldGrid.Size) >= int.MaxValue - 1
                    || Math.Abs((double)v.Y / WorldGrid.Size) >= int.MaxValue - 1)
                { complete = false; continue; }
                var g = WorldGrid.Of(v);
                bounds = bounds is { } b ? (Math.Min(b.MinX, g.X), Math.Min(b.MinY, g.Y),
                    Math.Max(b.MaxX, g.X), Math.Max(b.MaxY, g.Y)) : (g.X, g.Y, g.X, g.Y);
            }
        }
        return (bounds, complete);
    }

    static void Write(FileStream fs, string pluginPath, byte[]? content, string contentSha, int schema, Guid engine)
    {
        var keys = new KeyTable();
        var cells = new List<CellBuild>();
        var bases = new Dictionary<FormKey, WorldFileBase>();
        var bos = new List<BosEntry>();
        string name = Path.GetFileName(pluginPath);
        ModKey self;

        // The cell walk and the base walk each open the plugin on their own, so they run side by side.
        using (var mod = OpenMod(pluginPath, content, textEncoding: true))
        {
            self = mod.ModKey;
            var baseWalk = Task.Run(() => WalkBases(pluginPath, content, bases));
            var bosWalk = Task.Run(() => WalkBos(pluginPath, content, bos));
            WalkCells(mod, cells);
            baseWalk.GetAwaiter().GetResult();
            bosWalk.GetAwaiter().GetResult();
        }
        keys.Of(self);

        var hdr = new byte[FixedHeader + Kinds.Length * SectionRow];
        fs.Write(hdr);
        var rows = new List<(int Kind, long Off, long Len, byte[] Sha)>();
        var cellRows = new List<(long Off, int Len, ulong Check, long DOff, int DLen, ulong DCheck)>(cells.Count);

        // Placements: one blob per cell.
        {
            long start = fs.Position;
            using var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var ms = new MemoryStream();
            foreach (var c in cells)
            {
                ms.SetLength(0);
                EncodeCell(new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true), c.Entries, keys);
                var blob = ms.GetBuffer().AsSpan(0, (int)ms.Length);
                long off = fs.Position; int len = blob.Length; ulong chk = Check(blob);
                fs.Write(blob); inc.AppendData(blob);
                ms.SetLength(0);
                EncodeCellData(new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true), c.Cp, keys);
                var data = ms.GetBuffer().AsSpan(0, (int)ms.Length);
                cellRows.Add((off, len, chk, fs.Position, data.Length, Check(data)));
                fs.Write(data); inc.AppendData(data);
            }
            rows.Add((KindPlacements, start, fs.Position - start, inc.GetHashAndReset()));
        }

        // Every key the plugin's records name is in the key table now except the bases' and cells' own; add them first.
        foreach (var k in bases.Keys) keys.Of(k.ModKey);
        foreach (var c in cells) { keys.Of(c.Cell.ModKey); if (c.Worldspace is { } w) keys.Of(w.ModKey); if (!c.Cp.Worldspace.IsNull) keys.Of(c.Cp.Worldspace.ModKey); }

        void Section(int kind, Action<BinaryWriter> body)
        {
            var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true)) body(bw);
            var bytes = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            long off = fs.Position;
            fs.Write(bytes);
            rows.Add((kind, off, bytes.Length, SHA256.HashData(bytes)));
        }

        // Cells and Directory first so that the key table is complete when Meta is written last of the three.
        var cellsBytes = new MemoryStream();
        using (var bw = new BinaryWriter(cellsBytes, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(cells.Count);
            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                WriteKey(bw, c.Cell, keys); WriteStr(bw, c.EditorId);
                bw.Write((byte)((c.Interior ? 1 : 0) | (c.Worldspace is not null ? 2 : 0) | (c.Grid is not null ? 4 : 0) | (c.IsPersistent ? 8 : 0)
                                | (c.Cp.Refs.Any(r => r.Persistent) ? 16 : 0)));
                if (c.Worldspace is { } w) WriteKey(bw, w, keys);
                if (c.Grid is { } g) { bw.Write(g.Item1); bw.Write(g.Item2); }
                bw.Write(cellRows[i].Off); bw.Write(cellRows[i].Len); bw.Write(cellRows[i].Check);
                bw.Write((byte)((c.Cp.Interior ? 1 : 0) | (c.Cp.Grid is not null ? 2 : 0)));
                WriteKey(bw, c.Cp.Worldspace.IsNull ? null : c.Cp.Worldspace, keys);
                if (c.Cp.Grid is { } fg) { bw.Write(fg.X); bw.Write(fg.Y); }
                bw.Write(cellRows[i].DOff); bw.Write(cellRows[i].DLen); bw.Write(cellRows[i].DCheck);
                bw.Write((byte)c.Location.Kind); bw.Write(c.Location.A); bw.Write(c.Location.B); bw.Write(c.Location.C); bw.Write(c.Location.D);
                // schema 5: the grid squares its placed records stand in, as a box (the nudge's neighbourhood reads by position)
                var squares = c.Entries.Where(e => e.Ref is not null).Select(e => WorldGrid.Of(e.Ref!.Position)).ToList();
                bw.Write(squares.Count > 0);
                if (squares.Count > 0) { bw.Write(squares.Min(q => q.X)); bw.Write(squares.Min(q => q.Y)); bw.Write(squares.Max(q => q.X)); bw.Write(squares.Max(q => q.Y)); }
                // Conservative vertex bounds, not the filed cell or untrusted authored Min/Max. This is computed
                // during the existing preparation walk; callers can select cell blobs without loading their meshes.
                var navBounds = NavBounds(c.Cp);
                bw.Write(navBounds.Complete); bw.Write(navBounds.Squares is not null);
                if (navBounds.Squares is { } nb) { bw.Write(nb.MinX); bw.Write(nb.MinY); bw.Write(nb.MaxX); bw.Write(nb.MaxY); }
            }
        }

        // Directory: every placed record, sorted by packed key; a duplicate keeps the last one walked.
        var dir = new Dictionary<ulong, (int Cell, byte Flags)>();
        var seen = new HashSet<ulong>(); var twice = new HashSet<ulong>();
        for (int i = 0; i < cells.Count; i++)
            foreach (var e in cells[i].Entries)
            {
                var pk = keys.Packed(e.Key);
                if (!seen.Add(pk)) twice.Add(pk);
                dir[pk] = (i, (byte)((e.Persistent ? WorldFile.FlagPersistent : 0) | (e.Deleted ? WorldFile.FlagDeleted : 0) | (e.Ref is not null ? WorldFile.FlagPlacement : 0)));
            }
        foreach (var pk in twice) dir[pk] = (dir[pk].Cell, (byte)(dir[pk].Flags | WorldFile.FlagDuplicate));
        var dirKeys = dir.Keys.ToArray(); Array.Sort(dirKeys);

        var baseList = bases.Select(kv => (Packed: keys.Packed(kv.Key), kv.Value)).OrderBy(x => x.Packed).ToArray();

        Section(KindCells, bw => bw.Write(cellsBytes.GetBuffer().AsSpan(0, (int)cellsBytes.Length)));
        Section(KindDirectory, bw =>
        {
            bw.Write(dirKeys.Length);
            bw.Write(MemoryMarshal.AsBytes(dirKeys.AsSpan()));
            var cellIx = new int[dirKeys.Length]; var flags = new byte[dirKeys.Length];
            for (int i = 0; i < dirKeys.Length; i++) { var d = dir[dirKeys[i]]; cellIx[i] = d.Cell; flags[i] = d.Flags; }
            bw.Write(MemoryMarshal.AsBytes(cellIx.AsSpan()));
            bw.Write(flags);
        });
        Section(KindBases, bw =>
        {
            bw.Write(baseList.Length);
            foreach (var (packed, _) in baseList) bw.Write(packed);
            foreach (var (_, b) in baseList)
            {
                bw.Write(b.TypeName); WriteStr(bw, b.EditorId); WriteStr(bw, b.Model); WriteStr(bw, b.FemaleModel);
                bw.Write((byte)((b.Obnd is not null ? 1 : 0) | (b.IsMarker ? 2 : 0) | (b.LightCanBeCarried ? 4 : 0)));
                if (b.Obnd is { } o) { bw.Write(o.X); bw.Write(o.Y); bw.Write(o.Z); }
            }
        });
        var nav = new Dictionary<ulong, (int Cell, byte Flags)>();
        void NoteNav(FormKey key, int cell, bool deleted)
        {
            var packed = keys.Packed(key);
            byte flags = (byte)(deleted ? WorldFile.FlagDeleted : 0);
            if (nav.ContainsKey(packed)) flags |= WorldFile.FlagDuplicate;
            nav[packed] = (cell, flags);
        }
        for (int i = 0; i < cells.Count; i++)
        {
            foreach (var n in cells[i].Cp.Navmeshes) NoteNav(n.FormKey, i, n.Deleted);
            foreach (var d in cells[i].Cp.DeletedNavmeshes!) NoteNav(d.FormKey, i, d.FlaggedDeleted);
        }
        var navKeys = nav.Keys.ToArray(); Array.Sort(navKeys);
        Section(KindNavDirectory, bw =>
        {
            bw.Write(navKeys.Length);
            bw.Write(MemoryMarshal.AsBytes(navKeys.AsSpan()));
            var cellIx = new int[navKeys.Length]; var flags = new byte[navKeys.Length];
            for (int i = 0; i < navKeys.Length; i++) { var d = nav[navKeys[i]]; cellIx[i] = d.Cell; flags[i] = d.Flags; }
            bw.Write(MemoryMarshal.AsBytes(cellIx.AsSpan()));
            bw.Write(flags);
        });
        Section(KindBos, bw =>
        {
            bw.Write(bos.Count);
            foreach (var e in bos)
            {
                if (e.TopLevel) { bw.Write((byte)1); WriteKey(bw, e.Key, keys); continue; }
                bw.Write((byte)((e.Deleted ? 2 : 0) | (e.EditorId is not null ? 4 : 0) | (e.Cell is not null ? 8 : 0)));
                WriteKey(bw, e.Key, keys);
                if (e.EditorId is { } ed) bw.Write(ed);
                if (e.Cell is { } c)
                {
                    bw.Write(c.Interior); WriteKey(bw, c.Location, keys); WriteKey(bw, c.EncounterZone, keys);
                    bw.Write(c.Regions.Length); foreach (var r in c.Regions) WriteKey(bw, r, keys);
                }
            }
            // The cells the walk notes, and every placed reference's list membership, in walk order (Program.cs's cell loop).
            var noted = cells.Where(c => c.Cp.HasPlacedContent).ToList();
            bw.Write(noted.Count);
            foreach (var c in noted) { WriteKey(bw, c.Cp.Cell, keys); WriteKey(bw, c.Cp.Worldspace.IsNull ? null : c.Cp.Worldspace, keys); }
            bw.Write(cells.Sum(c => c.Cp.Refs.Count));
            foreach (var c in cells) foreach (var r in c.Cp.Refs) { WriteKey(bw, r.FormKey, keys); bw.Write(r.Persistent); }
        });
        Section(KindPlacementLinks, bw =>
        {
            // Raw per-plugin memberships, including old/disabled/deleted placements and duplicates. These locate
            // cell payloads; they are not a winning-reference or an enable-state judgment.
            foreach (bool parent in new[] { false, true })
            {
                var links = new Dictionary<ulong, SortedSet<int>>();
                for (int row = 0; row < cells.Count; row++)
                    foreach (var e in cells[row].Entries)
                    {
                        var link = parent ? e.Ref?.EnableParent : e.Ref?.Base;
                        if (link is not { } key || key.IsNull) continue;
                        var packed = keys.Packed(key);
                        if (!links.TryGetValue(packed, out var found)) links[packed] = found = new();
                        found.Add(row);
                    }
                bw.Write(links.Count);
                foreach (var (key, found) in links.OrderBy(v => v.Key))
                {
                    bw.Write(key); bw.Write(found.Count);
                    foreach (int row in found) bw.Write(row);
                }
            }
        });
        Section(KindMeta, bw =>
        {
            bw.Write(name);
            bw.Write(keys.Keys.Count);
            foreach (var k in keys.Keys) bw.Write(k.FileName.String);
        });

        fs.Write(EndMarker);
        long total = fs.Position;

        // The header last: a file cut short anywhere fails its length or its end marker.
        using (var hw = new BinaryWriter(new MemoryStream(hdr), Encoding.UTF8))
        {
            hw.Write(Magic); hw.Write(schema); hw.Write(engine.ToByteArray()); hw.Write(Convert.FromHexString(contentSha));
            hw.Write(total); hw.Write(rows.Count);
            foreach (var kind in Kinds)
            {
                var r = rows.Single(x => x.Kind == kind);
                hw.Write(r.Kind); hw.Write(r.Off); hw.Write(r.Len); hw.Write(r.Sha);
            }
        }
        fs.Position = 0; fs.Write(hdr); fs.Position = total;
    }

    /// <summary>Every cell's placed records, walked by group as <see cref="PlacementExtract.FromMod"/> walks them:
    /// interior blocks, then each worldspace's persistent cell and its exterior blocks. A record with no placement data
    /// is kept (a deletion, nearly always): it is still the reference's record in this plugin.</summary>
    static void WalkCells(ISkyrimModGetter mod, List<CellBuild> cells)
    {
        // Every cell record is its own row, in walk order, as FromMod(includeEmpty, includeDeletions) yields them.
        void Add(ICellGetter cell, FormKey? ws, bool persistentCell, WorldCellLocation at)
        {
            var cp = PlacementExtract.FromCell(cell, ws ?? FormKey.Null);
            var cb = new CellBuild
            {
                Cell = cell.FormKey, EditorId = cell.EditorID, Interior = ws is null, Worldspace = ws, IsPersistent = persistentCell,
                Grid = ws is not null && !persistentCell && cell.Grid is { } g ? (g.Point.X, g.Point.Y) : null, Cp = cp, Location = at,
            };
            cells.Add(cb);
            foreach (var r in cp.Refs) cb.Entries.Add(new WorldEntry(r.FormKey, r, r.Persistent, r.Deleted));
            foreach (var d in cp.DeletedRefs!) cb.Entries.Add(new WorldEntry(d.FormKey, null, d.Persistent, true, d.RecordType));
            // FromCell drops a record with no placement that is not flagged deleted; it is still the reference's record here.
            if (cp.Refs.Count + cp.DeletedRefs!.Count != cell.Persistent.Count + cell.Temporary.Count)
            {
                foreach (var p in cell.Persistent) if (p.Placement is null && !p.IsDeleted) cb.Entries.Add(new WorldEntry(p.FormKey, null, true, false));
                foreach (var p in cell.Temporary) if (p.Placement is null && !p.IsDeleted) cb.Entries.Add(new WorldEntry(p.FormKey, null, false, false));
            }
        }
        int bi = 0;
        foreach (var block in mod.Cells.Records)
        {
            int si = 0;
            foreach (var sub in block.SubBlocks)
            {
                int ci = 0;
                foreach (var cell in sub.Cells) Add(cell, null, false, new WorldCellLocation(WorldCellKind.Interior, bi, si, ci++, 0));
                si++;
            }
            bi++;
        }
        int wi = 0;
        foreach (var wrld in mod.Worldspaces.Records)
        {
            if (wrld.TopCell is { } top) Add(top, wrld.FormKey, true, new WorldCellLocation(WorldCellKind.PersistentCell, wi, 0, 0, 0));
            int wb = 0;
            foreach (var block in wrld.SubCells)
            {
                int wsb = 0;
                foreach (var sub in block.Items)
                {
                    int wc = 0;
                    foreach (var cell in sub.Items) Add(cell, wrld.FormKey, false, new WorldCellLocation(WorldCellKind.Exterior, wi, wb, wsb, wc++));
                    wsb++;
                }
                wb++;
            }
            wi++;
        }
    }

    /// <summary>The swapper section's records: every record of the plugin in its EnumerateMajorRecords order, read with the
    /// parameters the render's own walk opens a plugin with (viewprobe's PluginRead.Open: no encoding override), so an
    /// editor id is the string that walk sees. A record of a top-level group (<see cref="WorldRead.TopLevelRecords"/>) is
    /// kept by its key; any other with its deleted flag, editor id and, for a cell, its swapper facts.</summary>
    static void WalkBos(string pluginPath, byte[]? content, List<BosEntry> seq)
    {
        using var mod = OpenMod(pluginPath, content, textEncoding: false);
        var top = new Dictionary<FormKey, int>();
        foreach (var r in WorldRead.TopLevelRecords(mod)) top[r.FormKey] = top.GetValueOrDefault(r.FormKey) + 1;
        foreach (var rec in mod.EnumerateMajorRecords())
        {
            if (top.TryGetValue(rec.FormKey, out var n) && n > 0) { top[rec.FormKey] = n - 1; seq.Add(new BosEntry(rec.FormKey, true, false, null, null)); continue; }
            seq.Add(new BosEntry(rec.FormKey, false, rec.IsDeleted, rec.EditorID, rec is ICellGetter c ? BosFormIndex.CellRecordOf(c) : null));
        }
    }

    internal static WorldBosSection DecodeBos(byte[] blob, ModKey[] keys)
    {
        var rd = new BinaryReader(new MemoryStream(blob, writable: false), Encoding.UTF8);
        int n = rd.ReadInt32();
        var recs = new List<BosEntry>(n);
        for (int i = 0; i < n; i++)
        {
            byte f = rd.ReadByte();
            var key = ReadKey(rd, keys);
            if ((f & 1) != 0) { recs.Add(new BosEntry(key, true, false, null, null)); continue; }
            string? ed = (f & 4) != 0 ? rd.ReadString() : null;
            BosCellRecord? cell = null;
            if ((f & 8) != 0)
            {
                bool interior = rd.ReadBoolean(); var loc = ReadNKey(rd, keys); var ez = ReadNKey(rd, keys);
                var regions = new FormKey[rd.ReadInt32()];
                for (int k = 0; k < regions.Length; k++) regions[k] = ReadKey(rd, keys);
                cell = new BosCellRecord(loc, regions, ez, interior);
            }
            recs.Add(new BosEntry(key, false, (f & 2) != 0, ed, cell));
        }
        int nc = rd.ReadInt32();
        var cells = new List<(FormKey, FormKey)>(nc);
        for (int i = 0; i < nc; i++) cells.Add((ReadKey(rd, keys), ReadNKey(rd, keys) ?? FormKey.Null));
        int np = rd.ReadInt32();
        var placed = new List<(FormKey, bool)>(np);
        for (int i = 0; i < np; i++) placed.Add((ReadKey(rd, keys), rd.ReadBoolean()));
        return new WorldBosSection(recs, cells, placed);
    }

    /// <summary>The facts of every modeled base record the plugin holds, as the whole-order pass reads them
    /// (OverlapIndex.Ingest): armour by its world models, any other modeled record by its Model.</summary>
    static void WalkBases(string pluginPath, byte[]? content, Dictionary<FormKey, WorldFileBase> bases)
    {
        using var mod = OpenMod(pluginPath, content, textEncoding: true);
        static Vec3 Extents(Noggog.P3Int16 first, Noggog.P3Int16 second)
            => new(MathF.Abs(second.X - first.X), MathF.Abs(second.Y - first.Y), MathF.Abs(second.Z - first.Z));
        foreach (var rec in mod.EnumerateMajorRecords())
        {
            if (rec is IPlacedGetter) continue;
            bool marker = (rec.MajorRecordFlagsRaw & EnableState.IsMarkerFlag) != 0;
            string type = rec.GetType().Name.Replace("BinaryOverlay", "");
            if (rec is IArmorGetter ar)
                bases[ar.FormKey] = new WorldFileBase(type, ar.EditorID, BaseModel.Of(ar), BaseModel.FemaleOf(ar), ar.ObjectBounds is { } ab ? Extents(ab.First, ab.Second) : null, marker, false);
            else if (rec is IModeledGetter && rec is ISkyrimMajorRecordGetter sm)
                bases[sm.FormKey] = new WorldFileBase(type, sm.EditorID, BaseModel.Of(rec), null,
                    rec is IObjectBoundedGetter ob && ob.ObjectBounds is { } bnd ? Extents(bnd.First, bnd.Second) : null, marker,
                    rec is ILightGetter lg && lg.Flags.HasFlag(Light.Flag.CanBeCarried));
        }
    }

    // ---------------------------------------------------------------- encoding

    const ushort NullKey = 0xFFFF;
    static void WriteKey(BinaryWriter w, FormKey k, KeyTable t) { w.Write(t.Of(k.ModKey)); w.Write(k.ID); }
    static void WriteKey(BinaryWriter w, FormKey? k, KeyTable t) { if (k is { } x) WriteKey(w, x, t); else { w.Write(NullKey); w.Write(0u); } }
    static void WriteStr(BinaryWriter w, string? s) { w.Write(s is not null); if (s is not null) w.Write(s); }
    static void WriteVec(BinaryWriter w, Vec3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }

    static FormKey ReadKey(BinaryReader r, ModKey[] keys) { var i = r.ReadUInt16(); var id = r.ReadUInt32(); return new FormKey(keys[i], id); }
    static FormKey? ReadNKey(BinaryReader r, ModKey[] keys) { var i = r.ReadUInt16(); var id = r.ReadUInt32(); return i == NullKey ? null : new FormKey(keys[i], id); }
    static string? ReadStr(BinaryReader r) => r.ReadBoolean() ? r.ReadString() : null;
    static Vec3 ReadVec(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    static void EncodeCell(BinaryWriter w, List<WorldEntry> entries, KeyTable t)
    {
        w.Write(entries.Count);
        foreach (var e in entries)
        {
            w.Write((byte)((e.Persistent ? 1 : 0) | (e.Deleted ? 2 : 0) | (e.Ref is not null ? 4 : 0)));
            WriteKey(w, e.Key, t);
            if (e.Ref is not { } r) { WriteStr(w, e.RecordType); continue; }
            w.Write(r.RecordType); WriteStr(w, r.EditorId);
            WriteVec(w, r.Position); WriteVec(w, r.Rotation); w.Write(r.Scale);
            WriteKey(w, r.Base, t);
            w.Write((byte)((r.Persistent ? 1 : 0) | (r.InitiallyDisabled ? 2 : 0) | (r.Deleted ? 4 : 0) | (r.EnableParentOpposite ? 8 : 0) | (r.OpenByDefault ? 16 : 0)));
            WriteKey(w, r.EnableParent, t);
            w.Write(r.LinkedReferences?.Count ?? -1);
            foreach (var l in r.LinkedReferences ?? Array.Empty<PlacedLink>()) { WriteKey(w, l.Reference, t); WriteKey(w, l.Keyword, t); }
            w.Write(r.ActivateParents?.Count ?? -1);
            foreach (var a in r.ActivateParents ?? Array.Empty<PlacedActivateParent>()) { WriteKey(w, a.Reference, t); w.Write(a.Delay); }
            w.Write(r.Primitive is not null);
            if (r.Primitive is { } pr) { w.Write(pr.Type); WriteVec(w, pr.Bounds); w.Write(pr.Colour is not null); if (pr.Colour is { } pc) WriteVec(w, pc); }
            WriteKey(w, r.EncounterZone, t);
            w.Write(r.CollisionLayerIndex is not null); if (r.CollisionLayerIndex is { } cl) w.Write(cl);
            w.Write(r.RecordFlags);
            w.Write(r.Scripts?.Count ?? -1);
            foreach (var s in r.Scripts ?? Array.Empty<string>()) w.Write(s);
            WriteKey(w, r.ArmBase, t); WriteStr(w, r.ArmBaseLink);
            w.Write(r.Teleport is not null);
            if (r.Teleport is { } teleport)
            {
                WriteKey(w, teleport.Door.IsNull ? (FormKey?)null : teleport.Door, t);
                WriteVec(w, teleport.Arrival); WriteVec(w, teleport.Rotation); w.Write(teleport.NoAlarm);
            }
        }
    }

    internal static List<WorldEntry> DecodeCell(byte[] blob, ModKey[] keys)
    {
        var rd = new BinaryReader(new MemoryStream(blob, writable: false), Encoding.UTF8);
        int n = rd.ReadInt32();
        var list = new List<WorldEntry>(n);
        for (int i = 0; i < n; i++)
        {
            byte f = rd.ReadByte();
            var key = ReadKey(rd, keys);
            if ((f & 4) == 0) { list.Add(new WorldEntry(key, null, (f & 1) != 0, (f & 2) != 0, ReadStr(rd))); continue; }
            string type = rd.ReadString(); var edid = ReadStr(rd);
            var pos = ReadVec(rd); var rot = ReadVec(rd); float scale = rd.ReadSingle();
            var baseKey = ReadNKey(rd, keys);
            byte b = rd.ReadByte();
            var ep = ReadNKey(rd, keys);
            int nl = rd.ReadInt32(); List<PlacedLink>? links = nl < 0 ? null : new List<PlacedLink>(nl);
            for (int k = 0; k < nl; k++) links!.Add(new PlacedLink(ReadKey(rd, keys), ReadNKey(rd, keys)));
            int na = rd.ReadInt32(); List<PlacedActivateParent>? aps = na < 0 ? null : new List<PlacedActivateParent>(na);
            for (int k = 0; k < na; k++) aps!.Add(new PlacedActivateParent(ReadKey(rd, keys), rd.ReadSingle()));
            PlacedPrimitiveInfo? prim = rd.ReadBoolean() ? new PlacedPrimitiveInfo(rd.ReadString(), ReadVec(rd), rd.ReadBoolean() ? ReadVec(rd) : null) : null;
            var ez = ReadNKey(rd, keys);
            uint? cl = rd.ReadBoolean() ? rd.ReadUInt32() : null;
            uint rf = rd.ReadUInt32();
            int ns = rd.ReadInt32(); List<string>? scripts = ns < 0 ? null : new List<string>(ns);
            for (int k = 0; k < ns; k++) scripts!.Add(rd.ReadString());
            var armBase = ReadNKey(rd, keys); var armLink = ReadStr(rd);
            PlacedTeleport? teleport = rd.ReadBoolean()
                ? new PlacedTeleport(ReadNKey(rd, keys) ?? FormKey.Null, ReadVec(rd), ReadVec(rd), rd.ReadBoolean()) : null;
            var r = new PlacedRef(key, type, edid, pos, rot, scale, baseKey, (b & 1) != 0, (b & 2) != 0, (b & 4) != 0, ep, (b & 8) != 0,
                                  links, aps, prim, ez, cl, (b & 16) != 0, rf, scripts, armBase, armLink, teleport);
            list.Add(new WorldEntry(key, r, (f & 1) != 0, (f & 2) != 0));
        }
        return list;
    }

    static void EncodeCellData(BinaryWriter w, CellPlacements cp, KeyTable t)
    {
        w.Write(cp.Navmeshes.Count);
        foreach (var n in cp.Navmeshes)
        {
            WriteKey(w, n.FormKey, t); w.Write(n.Deleted); WriteVec(w, n.Min); WriteVec(w, n.Max);
            w.Write(n.Vertices.Count); foreach (var v in n.Vertices) WriteVec(w, v);
            w.Write(n.Triangles.Count);
            foreach (var tr in n.Triangles) { w.Write(tr.A); w.Write(tr.B); w.Write(tr.C); w.Write(tr.Flags); w.Write(tr.EdgeLink01); w.Write(tr.EdgeLink12); w.Write(tr.EdgeLink20); }
            w.Write(n.EdgeLinks?.Count ?? -1);
            foreach (var e in n.EdgeLinks ?? Array.Empty<NavEdgeLink>()) { WriteKey(w, e.Mesh, t); w.Write(e.TriangleIndex); w.Write(e.Type); }
            w.Write(n.DoorTriangles?.Count ?? -1);
            foreach (var d in n.DoorTriangles ?? Array.Empty<NavDoorTriangle>()) { WriteKey(w, d.Door, t); w.Write(d.TriangleBeforeDoor); }
        }
        w.Write(cp.Land is not null);
        if (cp.Land is { } land)
        {
            w.Write(land.GetLength(0)); w.Write(land.GetLength(1));
            for (int x = 0; x < land.GetLength(0); x++) for (int y = 0; y < land.GetLength(1); y++) w.Write(land[x, y]);
        }
        WriteStr(w, cp.LandUnreadableReason); w.Write(cp.LandDeclaresNoHeights);
        w.Write(cp.DeletedNavmeshes!.Count);
        foreach (var d in cp.DeletedNavmeshes!) { WriteKey(w, d.FormKey, t); w.Write(d.FlaggedDeleted); }
    }

    internal static WorldCellData DecodeCellData(byte[] blob, ModKey[] keys)
    {
        var rd = new BinaryReader(new MemoryStream(blob, writable: false), Encoding.UTF8);
        int nn = rd.ReadInt32();
        var navs = new List<NavmeshGeometry>(nn);
        for (int i = 0; i < nn; i++)
        {
            var key = ReadKey(rd, keys); bool del = rd.ReadBoolean(); var min = ReadVec(rd); var max = ReadVec(rd);
            int nv = rd.ReadInt32(); var verts = new List<Vec3>(nv); for (int k = 0; k < nv; k++) verts.Add(ReadVec(rd));
            int nt = rd.ReadInt32(); var tris = new List<NavTri>(nt);
            for (int k = 0; k < nt; k++) tris.Add(new NavTri(rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt32(), rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt16()));
            int ne = rd.ReadInt32(); List<NavEdgeLink>? links = ne < 0 ? null : new List<NavEdgeLink>(ne);
            for (int k = 0; k < ne; k++) links!.Add(new NavEdgeLink(ReadKey(rd, keys), rd.ReadInt16(), rd.ReadInt32()));
            int nd = rd.ReadInt32(); List<NavDoorTriangle>? doors = nd < 0 ? null : new List<NavDoorTriangle>(nd);
            for (int k = 0; k < nd; k++) doors!.Add(new NavDoorTriangle(ReadKey(rd, keys), rd.ReadInt16()));
            navs.Add(new NavmeshGeometry(key, verts, tris, min, max, links, doors, del));
        }
        float[,]? land = null;
        if (rd.ReadBoolean())
        {
            int a = rd.ReadInt32(), b = rd.ReadInt32();
            land = new float[a, b];
            for (int x = 0; x < a; x++) for (int y = 0; y < b; y++) land[x, y] = rd.ReadSingle();
        }
        var why = ReadStr(rd); bool none = rd.ReadBoolean();
        int ndn = rd.ReadInt32(); var dnavs = new List<DeletedNavmesh>(ndn);
        for (int i = 0; i < ndn; i++) dnavs.Add(new DeletedNavmesh(ReadKey(rd, keys), rd.ReadBoolean()));
        return new WorldCellData(navs, land, why, none, dnavs);
    }

    // ---------------------------------------------------------------- loading

    /// <summary>Load a prepared file's tables, or throw <see cref="WorldFileUnreadable"/> when it is absent, cut short,
    /// made by another schema or Engine build, for other content, or does not match its own hashes.</summary>
    internal static WorldFile Load(string path, string contentSha, string pluginName, int schema, Guid engine)
    {
        if (!File.Exists(path)) throw new WorldFileUnreadable("absent");
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = RandomAccess.GetLength(h);
        int hdrLen = FixedHeader + Kinds.Length * SectionRow;
        if (length < hdrLen + EndMarker.Length) throw new WorldFileUnreadable("shorter than its header");
        var hdr = ReadAt(h, 0, hdrLen);
        var hr = new BinaryReader(new MemoryStream(hdr), Encoding.UTF8);
        if (!hr.ReadBytes(8).AsSpan().SequenceEqual(Magic)) throw new WorldFileUnreadable("not a prepared file");
        if (hr.ReadInt32() != schema) throw new WorldFileUnreadable("another schema");
        if (new Guid(hr.ReadBytes(16)) != engine) throw new WorldFileUnreadable("another Engine build");
        if (!hr.ReadBytes(32).AsSpan().SequenceEqual(Convert.FromHexString(contentSha))) throw new WorldFileUnreadable("other content");
        if (hr.ReadInt64() != length) throw new WorldFileUnreadable("length differs");
        if (!ReadAt(h, length - EndMarker.Length, EndMarker.Length).AsSpan().SequenceEqual(EndMarker)) throw new WorldFileUnreadable("no end marker");
        int count = hr.ReadInt32();
        if (count != Kinds.Length) throw new WorldFileUnreadable("section count differs");
        var sections = new Dictionary<int, (long Off, long Len, byte[] Sha)>();
        for (int i = 0; i < count; i++)
        {
            int kind = hr.ReadInt32(); long off = hr.ReadInt64(), len = hr.ReadInt64(); var sha = hr.ReadBytes(32);
            if (off < hdrLen || len < 0 || off + len > length - EndMarker.Length) throw new WorldFileUnreadable("section out of range");
            sections[kind] = (off, len, sha);
        }
        byte[] Sec(int kind)
        {
            if (!sections.TryGetValue(kind, out var s)) throw new WorldFileUnreadable("section missing");
            var bytes = ReadAt(h, s.Off, checked((int)s.Len));
            if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(s.Sha)) throw new WorldFileUnreadable("section hash differs");
            return bytes;
        }

        var meta = new BinaryReader(new MemoryStream(Sec(KindMeta)), Encoding.UTF8);
        var storedName = meta.ReadString();
        if (!string.Equals(storedName, pluginName, StringComparison.OrdinalIgnoreCase)) throw new WorldFileUnreadable("another plugin name");
        var keys = new ModKey[meta.ReadInt32()];
        for (int i = 0; i < keys.Length; i++) keys[i] = ModKey.FromFileName(meta.ReadString());
        var keyIndex = new Dictionary<ModKey, ushort>();
        for (int i = 0; i < keys.Length; i++) keyIndex[keys[i]] = (ushort)i;

        var cr = new BinaryReader(new MemoryStream(Sec(KindCells)), Encoding.UTF8);
        var cells = new WorldFileCell[cr.ReadInt32()];
        for (int i = 0; i < cells.Length; i++)
        {
            var key = ReadKey(cr, keys); var edid = ReadStr(cr); byte f = cr.ReadByte();
            FormKey? ws = (f & 2) != 0 ? ReadKey(cr, keys) : null;
            (int, int)? grid = (f & 4) != 0 ? (cr.ReadInt32(), cr.ReadInt32()) : null;
            long off = cr.ReadInt64(); int len = cr.ReadInt32(); ulong chk = cr.ReadUInt64();
            byte ff = cr.ReadByte();
            var fws = ReadNKey(cr, keys) ?? FormKey.Null;
            (int, int)? fgrid = (ff & 2) != 0 ? (cr.ReadInt32(), cr.ReadInt32()) : null;
            long doff = cr.ReadInt64(); int dlen = cr.ReadInt32(); ulong dchk = cr.ReadUInt64();
            var loc = new WorldCellLocation((WorldCellKind)cr.ReadByte(), cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32());
            (int, int, int, int)? squares = cr.ReadBoolean() ? (cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32()) : null;
            bool navComplete = cr.ReadBoolean();
            (int, int, int, int)? navSquares = cr.ReadBoolean() ? (cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32(), cr.ReadInt32()) : null;
            cells[i] = new WorldFileCell(key, edid, (f & 1) != 0, ws, grid, (f & 8) != 0, off, len, chk,
                                         (ff & 1) != 0, fws, fgrid, doff, dlen, dchk, (f & 16) != 0, loc, squares, navSquares, navComplete);
        }

        var dirBytes = Sec(KindDirectory);
        int dn = BitConverter.ToInt32(dirBytes, 0);
        var dirKeys = MemoryMarshal.Cast<byte, ulong>(dirBytes.AsSpan(4, dn * 8)).ToArray();
        var dirCell = MemoryMarshal.Cast<byte, int>(dirBytes.AsSpan(4 + dn * 8, dn * 4)).ToArray();
        var dirFlags = dirBytes.AsSpan(4 + dn * 12, dn).ToArray();

        var navBytes = Sec(KindNavDirectory);
        int nn = BitConverter.ToInt32(navBytes, 0);
        var navKeys = MemoryMarshal.Cast<byte, ulong>(navBytes.AsSpan(4, nn * 8)).ToArray();
        var navCell = MemoryMarshal.Cast<byte, int>(navBytes.AsSpan(4 + nn * 8, nn * 4)).ToArray();
        var navFlags = navBytes.AsSpan(4 + nn * 12, nn).ToArray();

        var br = new BinaryReader(new MemoryStream(Sec(KindBases)), Encoding.UTF8);
        int bn = br.ReadInt32();
        var baseKeys = new ulong[bn];
        for (int i = 0; i < bn; i++) baseKeys[i] = br.ReadUInt64();
        var bases = new WorldFileBase[bn];
        for (int i = 0; i < bn; i++)
        {
            string type = br.ReadString(); var edid = ReadStr(br); var model = ReadStr(br); var female = ReadStr(br); byte f = br.ReadByte();
            Vec3? obnd = (f & 1) != 0 ? ReadVec(br) : null;
            bases[i] = new WorldFileBase(type, edid, model, female, obnd, (f & 2) != 0, (f & 4) != 0);
        }

        using var linksReader = new BinaryReader(new MemoryStream(Sec(KindPlacementLinks)));
        Dictionary<ulong, int[]> LinkCells()
        {
            int count = linksReader.ReadInt32();
            if (count < 0 || count > (linksReader.BaseStream.Length - linksReader.BaseStream.Position) / 12)
                throw new WorldFileUnreadable("placement link count out of range");
            var found = new Dictionary<ulong, int[]>(count);
            ulong previous = 0;
            for (int i = 0; i < count; i++)
            {
                ulong key = linksReader.ReadUInt64(); int n = linksReader.ReadInt32();
                if ((key >> 32) >= (ulong)keys.Length || (i > 0 && key <= previous) || n <= 0 || n > cells.Length
                    || n > (linksReader.BaseStream.Length - linksReader.BaseStream.Position) / 4)
                    throw new WorldFileUnreadable("placement link row out of range");
                var at = new int[n];
                for (int r = 0; r < n; r++)
                {
                    at[r] = linksReader.ReadInt32();
                    if (at[r] < 0 || at[r] >= cells.Length || (r > 0 && at[r] <= at[r - 1]))
                        throw new WorldFileUnreadable("placement link cell out of range");
                }
                found.Add(key, at); previous = key;
            }
            return found;
        }
        var baseCells = LinkCells(); var parentCells = LinkCells();
        if (linksReader.BaseStream.Position != linksReader.BaseStream.Length) throw new WorldFileUnreadable("placement link trailing bytes");
        return new WorldFile
        {
            FilePath = path, PluginName = pluginName, Keys = keys, KeyIndex = keyIndex, Cells = cells,
            DirKeys = dirKeys, DirCell = dirCell, DirFlags = dirFlags, BaseKeys = baseKeys, Bases = bases,
            BaseCells = baseCells, ParentCells = parentCells,
            NavKeys = navKeys, NavCell = navCell, NavFlags = navFlags, BosAt = sections.TryGetValue(KindBos, out var bs) ? bs : throw new WorldFileUnreadable("section missing"),
        };
    }

    static byte[] ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle h, long off, int len)
    {
        var buf = new byte[len];
        int got = 0;
        while (got < len)
        {
            int n = RandomAccess.Read(h, buf.AsSpan(got), off + got);
            if (n <= 0) throw new WorldFileUnreadable("cut short");
            got += n;
        }
        return buf;
    }
}
