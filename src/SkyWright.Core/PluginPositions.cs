using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Abstractions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Analysis;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>Reads a plugin's wanted records from their file positions, through a small plugin of just those records
/// served to Mutagen's own overlay; whatever this does not deliver goes to the walk. Contract in
/// docs/architecture/read-engine.md.</summary>
public sealed class PluginPositions
{
    const int HeaderLength = 24;
    const uint Grup = 0x50555247;   // "GRUP", little-endian
    const int WorldChildren = 1, CellChildren = 6, TopicChildren = 7;

    /// <summary>Test seam: false sends every read to the walk, so a test can set the two routes side by side.</summary>
    internal static bool Enabled { get; set; } = true;

    /// <summary>Test seam: runs with the fetch's read handle open and the map not yet checked.</summary>
    internal static Action<string>? AfterHandleOpen { get; set; }

    /// <summary>Test seam: runs before a map is built, and may throw.</summary>
    internal static Action<string>? BeforeMapBuild { get; set; }

    readonly CostCounters _counters;
    readonly ConcurrentDictionary<string, Held> _maps = new(StringComparer.OrdinalIgnoreCase);

    public PluginPositions(CostCounters counters) => _counters = counters;

    /// <summary>What the held maps retain, in bytes of their arrays.</summary>
    public long RetainedBytes => _maps.Values.Sum(h => h.Map?.RetainedBytes ?? 0);

    /// <summary>Plugins a map is held for.</summary>
    public int MapCount => _maps.Count;

    /// <summary>Take over the previous resolver's maps for the plugins this order still holds; each is keyed on its file's stamp, so a stale one rebuilds.</summary>
    public void AdoptFrom(PluginPositions previous, IEnumerable<string> paths)
    {
        foreach (var path in paths)
            if (previous._maps.TryGetValue(path, out var map)) _maps.TryAdd(path, map);
    }

    /// <summary>What is known of one version of a file: its map, or null when the locator refused that version, so the walk reads it without a rebuild per read.</summary>
    sealed record Held(FileStamp Stamp, Map? Map);

    /// <summary>One plugin's record positions: ids sorted per defining plugin, then parallel arrays.</summary>
    sealed class Map
    {
        public required FileStamp Stamp;
        public required Dictionary<ModKey, (uint[] Ids, int[] Rec)> ByMod;
        public required uint[] Start;       // sorted
        public required int[] Length;
        public required int[] Group;        // the record's innermost group
        public required uint[] GroupStart;
        public required int[] GroupParent;  // -1 for a top-level group

        public long RetainedBytes =>
            ByMod.Values.Sum(m => 8L * m.Ids.Length) + 12L * Start.Length + 8L * GroupStart.Length;

        /// <summary>The record for a FormKey; a FormKey the file holds twice answers false, so the walk's own order decides it.</summary>
        public bool TryFind(FormKey fk, out int rec)
        {
            rec = -1;
            if (!ByMod.TryGetValue(fk.ModKey, out var m)) return false;
            int k = Array.BinarySearch(m.Ids, fk.ID);
            if (k < 0) return false;
            rec = m.Rec[k];
            return rec >= 0;
        }

        /// <summary>The record ending exactly where a group starts: that group's owner.</summary>
        public bool TryRecordEndingAt(uint pos, out int rec)
        {
            int k = Array.BinarySearch(Start, pos);
            rec = k < 0 ? ~k - 1 : k - 1;
            return rec >= 0 && Start[rec] + (uint)Length[rec] == pos;
        }

        public static Map Build(string path, FileStamp stamp, CostCounters counters)
        {
            Interlocked.Increment(ref counters.PositionMapBuilds);
            BeforeMapBuild?.Invoke(path);
            var r = RecordLocator.GetLocations(new ModPath(ModKey.FromFileName(Path.GetFileName(path)), path), GameRelease.SkyrimSE, null);
            var listed = r.ListedRecords.Values;
            int n = listed.Count;
            var start = new uint[n];
            var length = new int[n];
            var group = new int[n];
            var groupIndex = new Dictionary<long, int>();
            var groupStart = new List<uint>();
            var groupParent = new List<int>();
            var perMod = new Dictionary<ModKey, List<(uint Id, int Rec)>>();
            int i = 0;
            foreach (var v in listed)
            {
                start[i] = checked((uint)v.Location.Min);
                length[i] = checked((int)(v.Location.Max + 1 - v.Location.Min));
                int inner = -1, child = -1;
                foreach (var g in r.GetContainingGroupLocations(v.FormKey))   // innermost first
                {
                    if (!groupIndex.TryGetValue(g, out int gi))
                    {
                        gi = groupIndex[g] = groupStart.Count;
                        groupStart.Add(checked((uint)g));
                        groupParent.Add(-1);
                    }
                    if (child >= 0) groupParent[child] = gi;
                    if (inner < 0) inner = gi;
                    child = gi;
                }
                group[i] = inner;
                if (!perMod.TryGetValue(v.FormKey.ModKey, out var l)) perMod[v.FormKey.ModKey] = l = new();
                l.Add((v.FormKey.ID, i));
                i++;
            }
            var byMod = new Dictionary<ModKey, (uint[], int[])>(perMod.Count);
            foreach (var (mod, l) in perMod)
            {
                l.Sort((a, b) => a.Id.CompareTo(b.Id));
                var ids = new List<uint>(l.Count);
                var recs = new List<int>(l.Count);
                foreach (var (id, rec) in l)
                {
                    if (ids.Count > 0 && ids[^1] == id) { recs[^1] = -1; continue; }
                    ids.Add(id);
                    recs.Add(rec);
                }
                byMod[mod] = (ids.ToArray(), recs.ToArray());
            }
            return new Map
            {
                Stamp = stamp, ByMod = byMod, Start = start, Length = length, Group = group,
                GroupStart = groupStart.ToArray(), GroupParent = groupParent.ToArray(),
            };
        }
    }

    /// <summary>The map describing the file as it stands, or null when the locator refuses this version. Called with a read handle open, so no
    /// writer can move the file under it. An out-of-memory isn't kept: it says nothing about the file, so the next read builds again.</summary>
    Map? MapFor(string path)
    {
        var stamp = FileStamp.Of(path);
        if (_maps.TryGetValue(path, out var held) && held.Stamp == stamp) return held.Map;
        Map? map = null;
        try { map = Map.Build(path, stamp, _counters); }
        catch (OutOfMemoryException) { throw; }
        catch (Exception) { Interlocked.Increment(ref _counters.PositionFaults); }
        _maps[path] = new Held(stamp, map);
        return map;
    }

    sealed class Node
    {
        public required byte[] Header;
        public readonly SortedDictionary<uint, object> Items = new();   // a Node, or the (uint) end of a raw range
    }

    /// <summary>Fill <paramref name="sink"/> with the wanted records whose parsed FormKey is the one asked for. Any fault here leaves
    /// the rest to the caller's walk, which raises whatever it raises: this route is never a second error path, even out of memory. Cancellation propagates.</summary>
    internal void Fetch(string path, BinaryReadParameters read, IReadOnlyCollection<FormKey> wanted, IDictionary<FormKey, IMajorRecordGetter> sink)
    {
        if (!Enabled) return;
        try
        {
            byte[] bytes;
            int size;
            HashSet<FormKey> remaining;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess))
            {
                AfterHandleOpen?.Invoke(path);
                if (MapFor(path) is not { } map) return;
                remaining = new HashSet<FormKey>();
                (bytes, size) = Compose(file, map, wanted, sink, remaining);
            }
            if (remaining.Count == 0) return;
            var fs = new SmallPluginFileSystem(path, bytes, size, _counters);
            var ov = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE, read with { FileSystem = fs });
            try
            {
                // Opened: from here on the path is the real file, which an owner field's type lookup reopens.
                if (!fs.StopServing()) throw new InvalidOperationException("the overlay did not open the small plugin");
                Interlocked.Increment(ref _counters.PositionFetches);
                foreach (var rec in ov.EnumerateMajorRecords())
                    if (remaining.Remove(rec.FormKey))        // served under its own parsed FormKey, never by where it sat
                    {
                        sink[rec.FormKey] = rec;
                        if (remaining.Count == 0) break;
                    }
            }
            finally { (ov as IDisposable)?.Dispose(); }       // bodies hold the memory, not this stream
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { Interlocked.Increment(ref _counters.PositionFaults); }
    }

    static (byte[] Bytes, int Size) Compose(FileStream file, Map map, IReadOnlyCollection<FormKey> wanted,
                                            IDictionary<FormKey, IMajorRecordGetter> sink, HashSet<FormKey> remaining)
    {
        var picks = new List<(FormKey Fk, int Rec, uint Start, uint End)>();
        foreach (var fk in wanted)
        {
            if (sink.ContainsKey(fk) || !map.TryFind(fk, out int rec)) continue;
            uint start = map.Start[rec], end = start + (uint)map.Length[rec];
            var head = ReadAt(file, start, HeaderLength);
            // The map must describe these bytes: a major record of this length, not a group.
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) == Grup
                || BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) + HeaderLength != (uint)map.Length[rec])
                continue;
            // A record owning a children group is read with it: the overlay reads those children from right after the record.
            var after = ReadAt(file, end, HeaderLength, partial: true);
            if (after.Length == HeaderLength && BinaryPrimitives.ReadUInt32LittleEndian(after) == Grup
                && BinaryPrimitives.ReadInt32LittleEndian(after.AsSpan(12)) is WorldChildren or CellChildren or TopicChildren
                && BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(8)) == BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(12)))
                end += BinaryPrimitives.ReadUInt32LittleEndian(after.AsSpan(4));
            picks.Add((fk, rec, start, end));
        }
        if (picks.Count == 0) return (Array.Empty<byte>(), 0);

        var outer = new List<(uint Start, uint End)>();       // the picks' outermost ranges, sorted
        foreach (var p in picks.OrderBy(p => p.Start))
        {
            if (outer.Count > 0 && p.Start < outer[^1].End) continue;
            outer.Add((p.Start, p.End));
        }

        var top = new Node { Header = Array.Empty<byte>() };
        var nodes = new Dictionary<int, Node>();
        long size = 0;
        foreach (var (fk, rec, start, end) in picks)
        {
            remaining.Add(fk);
            int o = outer.BinarySearch((start, 0), Comparer<(uint Start, uint End)>.Create((a, b) => a.Start.CompareTo(b.Start)));
            if (o < 0) continue;                               // inside another pick's own group: its range brings this one
            var chain = new List<int>();
            for (int g = map.Group[rec]; g >= 0; g = map.GroupParent[g]) chain.Add(g);
            var at = top;
            for (int c = chain.Count - 1; c >= 0; c--)
            {
                int g = chain[c];
                if (!nodes.TryGetValue(g, out var n))
                {
                    uint gs = map.GroupStart[g];
                    n = nodes[g] = new Node { Header = ReadAt(file, gs, HeaderLength) };
                    if (BinaryPrimitives.ReadUInt32LittleEndian(n.Header) != Grup) throw new InvalidDataException("no group where the map has one");
                    at.Items[gs] = n;
                    size += HeaderLength;
                    // A children group sits right after its owner, and the overlay reads it from there.
                    if (BinaryPrimitives.ReadInt32LittleEndian(n.Header.AsSpan(12)) is WorldChildren or CellChildren or TopicChildren)
                    {
                        if (!map.TryRecordEndingAt(gs, out int owner)) throw new InvalidDataException("a children group with no owner ahead of it");
                        at.Items[map.Start[owner]] = map.Start[owner] + (uint)map.Length[owner];
                        size += map.Length[owner];
                    }
                }
                at = n;
            }
            if (at.Items.TryGetValue(start, out var had) && had is uint h) size -= h - start;
            at.Items[start] = end;
            size += end - start;
        }

        var tes4 = ReadAt(file, 0, HeaderLength);
        int tes4Length = HeaderLength + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(tes4.AsSpan(4)));
        var bytes = new byte[checked(tes4Length + (int)size)];
        file.Position = 0;
        file.ReadExactly(bytes, 0, tes4Length);
        int pos = tes4Length;
        foreach (var item in top.Items.Values) pos = Emit((Node)item, file, bytes, pos);
        return (bytes, pos);
    }

    static int Emit(Node n, FileStream file, byte[] bytes, int pos)
    {
        int headerAt = pos;
        n.Header.CopyTo(bytes, pos);
        pos += HeaderLength;
        foreach (var (start, item) in n.Items)
        {
            if (item is Node child) { pos = Emit(child, file, bytes, pos); continue; }
            int length = checked((int)((uint)item - start));
            file.Position = start;
            file.ReadExactly(bytes, pos, length);
            pos += length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerAt + 4), checked((uint)(pos - headerAt)));
        return pos;
    }

    static byte[] ReadAt(FileStream f, long pos, int length, bool partial = false)
    {
        f.Position = pos;
        var b = new byte[length];
        int got = f.ReadAtLeast(b, length, throwOnEndOfStream: !partial);
        return got == length ? b : b[..got];
    }

    /// <summary>Serves the small plugin while the overlay opens; every other path, and that path afterwards, is the real file.</summary>
    sealed class SmallPluginFileSystem : FileSystem
    {
        readonly SmallPluginFile _file;
        public SmallPluginFileSystem(string path, byte[] bytes, int size, CostCounters counters) => _file = new SmallPluginFile(this, path, bytes, size, counters);
        public override IFile File => _file;
        /// <summary>End the serving; true when the small plugin was what got opened.</summary>
        public bool StopServing() { _file.Serving = false; return _file.Served > 0; }
    }

    sealed class SmallPluginFile : FileWrapper
    {
        readonly string _path;
        readonly byte[] _bytes;
        readonly int _size;
        readonly CostCounters _counters;
        public bool Serving = true;
        public int Served;

        public SmallPluginFile(IFileSystem fs, string path, byte[] bytes, int size, CostCounters counters) : base(fs)
        {
            _counters = counters;
            _path = Path.GetFullPath(path);
            _bytes = bytes;
            _size = size;
        }

        public override FileSystemStream OpenRead(string path)
        {
            if (Serving && string.Equals(Path.GetFullPath(path), _path, StringComparison.OrdinalIgnoreCase))
            {
                Served++;
                Interlocked.Increment(ref _counters.SmallPluginServes);
                return new MemoryFileStream(new MemoryStream(_bytes, 0, _size, writable: false), path);
            }
            return base.OpenRead(path);
        }
    }

    sealed class MemoryFileStream : FileSystemStream
    {
        public MemoryFileStream(Stream s, string path) : base(s, path, false) { }
    }
}
