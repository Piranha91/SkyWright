using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace HarnessShared;

// EACH PLUGIN'S EXTRACTION SAVED UNDER THE PLUGIN FILE'S DIGEST (stage S3 part a, turn 7, item 1). A later scan parses only the
// plugins whose bytes changed: every other plugin's extraction (AccessOrderRead.Extract) is loaded from the file saved for that
// plugin's content, its name and the reading, by the build that made it, and replayed in each setup's own order exactly as a
// fresh one is. The extraction does not depend on where the plugin stands in an order or on its masters' content (a plugin's
// records name their masters' records by the master's file name), so a moved plugin reuses its file and a master's change is
// read from the master's own file; it does depend on the plugin's own file name (its new records take their FormKeys from it),
// so the same bytes under another name are read again. A file that cannot be trusted is a miss with its reason; a store that
// cannot be written keeps every answer and says so once.

public sealed partial class AccessOrderRead
{
    /// <summary>The reading an extraction was made for, as its saved file names it: the content of an extraction depends on
    /// whether the reading is whole, for named rooms, or for named rooms with the outdoors whole, never on which rooms.</summary>
    public static string ReadingKind(RoomsScope? scope) => scope is null ? "whole" : scope.ExteriorWhole ? "rooms-outdoors-whole" : "rooms";

    /// <summary>Write an extraction's content (everything a walk replays) to <paramref name="w"/>.</summary>
    internal static void WriteExtract(BinaryWriter w, PluginExtract e)
    {
        var body = new MemoryStream();
        var b = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true);
        var table = new List<string>(); var index = new Dictionary<ModKey, ushort>();
        void Key(FormKey? k)
        {
            if (k is not { } x) { b.Write(NoKey); b.Write(0u); return; }
            if (x.ModKey.Equals(ModKey.Null)) { b.Write(NullModKey); b.Write(x.ID); return; }
            if (!index.TryGetValue(x.ModKey, out var i))
            {
                if (table.Count >= NullModKey) throw new InvalidDataException($"{e.Name} names more than {NullModKey} plugins.");
                index[x.ModKey] = i = (ushort)table.Count; table.Add(x.ModKey.FileName.String);
            }
            b.Write(i); b.Write(x.ID);
        }
        void Keys(IReadOnlyList<FormKey> l) { b.Write(l.Count); foreach (var k in l) Key(k); }
        static void Vec(BinaryWriter b, Vector3 v) { b.Write(v.X); b.Write(v.Y); b.Write(v.Z); }

        b.Write(e.Masters.Count); foreach (var m in e.Masters) b.Write(m);
        b.Write(e.Bases.Count);
        foreach (var x in e.Bases)
        {
            Key(x.Key); b.Write(x.RecordType); PlacementCodec.WriteStr(b, x.EditorId); PlacementCodec.WriteStr(b, x.Model); b.Write(x.MarkerFlag);
            b.Write(x.Markers.Count);
            foreach (var m in x.Markers) { b.Write(m.Index); b.Write(m.Enabled); b.Write(m.Animation); b.Write((int)m.Sides); b.Write((int)m.Disabled); }
            b.Write(x.Bounds is not null); if (x.Bounds is { } bb) { Vec(b, bb.Min); Vec(b, bb.Max); }
            b.Write(x.Plugin);
        }
        Keys(e.OtherBases);
        b.Write(e.Records.Count);
        foreach (var rec in e.Records)
            switch (rec)
            {
                case NpcRecord n:
                    b.Write((byte)1); Key(n.Key); Keys(n.Packages);
                    PlacementCodec.WriteStr(b, n.Traits.EditorId); Key(n.Traits.Race); Key(n.Traits.Template);
                    b.Write(n.Traits.TemplateTraits); b.Write(n.Traits.Female); b.Write(n.Traits.Height); b.Write(n.Traits.Deleted);
                    break;
                case RaceRecord r:
                    b.Write((byte)2); Key(r.Key); PlacementCodec.WriteStr(b, r.EditorId); b.Write(r.Male); b.Write(r.Female); b.Write(r.Deleted); Keys(r.Keywords); b.Write(r.Child);
                    break;
                case LeveledNpcRecord l: b.Write((byte)3); Key(l.Key); PlacementCodec.WriteStr(b, l.EditorId); b.Write(l.Deleted); b.Write(l.Entries.Count); foreach (var x in l.Entries) Key(x); break;
                case PackageRecord pk: b.Write((byte)4); Key(pk.Key); PlacementCodec.WriteStr(b, pk.EditorId); Keys(pk.Targets); break;
                case AliasRecord a:
                    b.Write((byte)5); Key(a.Quest); b.Write(a.Id); PlacementCodec.WriteStr(b, a.QuestEditorId); b.Write(a.Name);
                    Key(a.Forced); Key(a.Unique); Keys(a.Packages);
                    break;
                case FactionRecord f: b.Write((byte)6); Key(f.Key); PlacementCodec.WriteStr(b, f.EditorId); break;
                case NpcKeywordRecord k: b.Write((byte)7); Key(k.Key); break;
                default: throw new InvalidDataException($"An extraction of {e.Name} holds a record of a kind the saved file does not know ({rec.GetType().Name}).");
            }
        b.Write(e.Cells.Count);
        foreach (var (cp, later) in e.Cells)
        {
            b.Write(later);
            Key(cp.Cell); PlacementCodec.WriteStr(b, cp.CellEditorId); b.Write(cp.Interior); Key(cp.Worldspace);
            b.Write(cp.Grid is not null); if (cp.Grid is { } g) { b.Write(g.X); b.Write(g.Y); }
            b.Write(cp.Refs.Count);
            foreach (var r in cp.Refs) { Key(r.FormKey); PlacementCodec.WriteRef(b, r, Key); }
            b.Write(cp.Navmeshes.Count);
            foreach (var n in cp.Navmeshes) PlacementCodec.WriteNavmesh(b, n, Key);
            b.Write(cp.Land is not null);
            if (cp.Land is { } land)
            {
                b.Write(land.GetLength(0)); b.Write(land.GetLength(1));
                for (int x = 0; x < land.GetLength(0); x++) for (int y = 0; y < land.GetLength(1); y++) b.Write(land[x, y]);
            }
            b.Write(cp.DeletedRefs?.Count ?? -1);
            foreach (var d in cp.DeletedRefs ?? []) { Key(d.FormKey); b.Write(d.RecordType); b.Write(d.Persistent); }
            PlacementCodec.WriteStr(b, cp.LandUnreadableReason); b.Write(cp.LandDeclaresNoHeights);
            b.Write(cp.DeletedNavmeshes?.Count ?? -1);
            foreach (var d in cp.DeletedNavmeshes ?? []) { Key(d.FormKey); b.Write(d.FlaggedDeleted); }
        }
        b.Write(e.WholeExterior);
        b.Write(e.Terrain.Count);
        foreach (var (sq, token) in e.Terrain) { Key(sq.World); b.Write(sq.X); b.Write(sq.Y); b.Write(token); }
        b.Write(e.Locks.Count);
        foreach (var (r, lk, level) in e.Locks) { Key(r); b.Write(lk.Level); Key(lk.Key); b.Write(lk.Leveled); b.Write(level); }
        b.Write(e.Owners.Count);
        foreach (var (r, owner) in e.Owners) { Key(r); Key(owner); }
        b.Flush();

        w.Write(e.Name);
        w.Write(table.Count); foreach (var t in table) w.Write(t);
        w.Write(body.Length); body.Position = 0; body.CopyTo(w.BaseStream);
    }

    const ushort NoKey = 0xFFFF, NullModKey = 0xFFFE;

    /// <summary>Read what <see cref="WriteExtract"/> wrote, as an extraction for <paramref name="scope"/> whose later cells are
    /// read from the plugin through <paramref name="reopen"/>. Throws InvalidDataException or EndOfStreamException when the
    /// content is not whole.</summary>
    internal static PluginExtract ReadExtract(BinaryReader rd, RoomsScope? scope, Func<int, ICellGetter> reopen)
    {
        string name = rd.ReadString();
        var keys = new ModKey[Count(rd, 0xFFFD)];
        for (int i = 0; i < keys.Length; i++) keys[i] = ModKey.FromFileName(rd.ReadString());
        long length = rd.ReadInt64();
        if (length != rd.BaseStream.Length - rd.BaseStream.Position) throw new InvalidDataException("its body is not the length it states");
        FormKey? NKey()
        {
            ushort i = rd.ReadUInt16(); uint id = rd.ReadUInt32();
            if (i == NoKey) return null;
            if (i == NullModKey) return new FormKey(ModKey.Null, id);
            if (i >= keys.Length) throw new InvalidDataException("a key names a plugin its table does not hold");
            return new FormKey(keys[i], id);
        }
        FormKey Key() => NKey() ?? throw new InvalidDataException("a key that must be there is not");
        List<FormKey> Keys() { int n = Count(rd); var l = new List<FormKey>(n); for (int i = 0; i < n; i++) l.Add(Key()); return l; }
        List<FormKey?> NKeys() { int n = Count(rd); var l = new List<FormKey?>(n); for (int i = 0; i < n; i++) l.Add(NKey()); return l; }
        Vector3 Vec() => new(rd.ReadSingle(), rd.ReadSingle(), rd.ReadSingle());

        int nm = Count(rd); var masters = new List<string>(nm); for (int i = 0; i < nm; i++) masters.Add(rd.ReadString());
        var e = new PluginExtract { Name = name, Scope = scope, Masters = masters, Reopen = reopen };
        int nb = Count(rd);
        for (int i = 0; i < nb; i++)
        {
            var k = Key(); string type = rd.ReadString(); var edid = PlacementCodec.ReadStr(rd); var model = PlacementCodec.ReadStr(rd); bool marker = rd.ReadBoolean();
            int nmk = Count(rd); var markers = new List<AccessFurnitureMarkerRecord>(nmk);
            for (int j = 0; j < nmk; j++) markers.Add(new AccessFurnitureMarkerRecord(rd.ReadInt32(), rd.ReadBoolean(), rd.ReadString(), (AccessEntrySides)rd.ReadInt32(), (AccessEntrySides)rd.ReadInt32()));
            (Vector3, Vector3)? bounds = rd.ReadBoolean() ? (Vec(), Vec()) : null;
            e.Bases.Add(new AccessBaseRecord(k, type, edid, model, marker, markers, bounds, rd.ReadString()));
        }
        e.OtherBases.AddRange(Keys());
        int nr = Count(rd);
        for (int i = 0; i < nr; i++)
            e.Records.Add(rd.ReadByte() switch
            {
                1 => new NpcRecord(Key(), Keys(), new NpcTraits(PlacementCodec.ReadStr(rd), Key(), NKey(), rd.ReadBoolean(), rd.ReadBoolean(), rd.ReadSingle(), rd.ReadBoolean())),
                2 => new RaceRecord(Key(), PlacementCodec.ReadStr(rd), rd.ReadSingle(), rd.ReadSingle(), rd.ReadBoolean(), Keys(), rd.ReadBoolean()),
                3 => new LeveledNpcRecord(Key(), PlacementCodec.ReadStr(rd), rd.ReadBoolean(), NKeys()),
                4 => new PackageRecord(Key(), PlacementCodec.ReadStr(rd), Keys()),
                5 => new AliasRecord(Key(), rd.ReadUInt32(), PlacementCodec.ReadStr(rd), rd.ReadString(), NKey(), NKey(), Keys()),
                6 => new FactionRecord(Key(), PlacementCodec.ReadStr(rd)),
                7 => new NpcKeywordRecord(Key()),
                var t => throw new InvalidDataException($"a record of an unknown kind ({t})"),
            });
        int nc = Count(rd);
        for (int i = 0; i < nc; i++)
        {
            int later = rd.ReadInt32();
            var cell = Key(); var edid = PlacementCodec.ReadStr(rd); bool interior = rd.ReadBoolean(); var world = Key();
            (int, int)? grid = rd.ReadBoolean() ? (rd.ReadInt32(), rd.ReadInt32()) : null;
            int nrf = Count(rd); var refs = new List<PlacedRef>(nrf);
            for (int j = 0; j < nrf; j++) { var fk = Key(); refs.Add(PlacementCodec.ReadRef(rd, fk, Key, NKey)); }
            int nn = Count(rd); var navs = new List<NavmeshGeometry>(nn);
            for (int j = 0; j < nn; j++) navs.Add(PlacementCodec.ReadNavmesh(rd, Key));
            float[,]? land = null;
            if (rd.ReadBoolean())
            {
                int a = Count(rd, 4096), c = Count(rd, 4096);
                land = new float[a, c];
                for (int x = 0; x < a; x++) for (int y = 0; y < c; y++) land[x, y] = rd.ReadSingle();
            }
            int nd = rd.ReadInt32(); List<DeletedRef>? dels = nd < 0 ? null : new List<DeletedRef>(nd);
            for (int j = 0; j < nd; j++) dels!.Add(new DeletedRef(Key(), rd.ReadString(), rd.ReadBoolean()));
            var landWhy = PlacementCodec.ReadStr(rd); bool landNone = rd.ReadBoolean();
            int ndn = rd.ReadInt32(); List<DeletedNavmesh>? dnavs = ndn < 0 ? null : new List<DeletedNavmesh>(ndn);
            for (int j = 0; j < ndn; j++) dnavs!.Add(new DeletedNavmesh(Key(), rd.ReadBoolean()));
            e.Cells.Add((new CellPlacements(cell, edid, interior, world, grid, refs, navs, land, dels, landWhy, landNone, dnavs), later));
        }
        e.WholeExterior = rd.ReadBoolean();
        int nt = Count(rd);
        for (int i = 0; i < nt; i++) e.Terrain.Add(((Key(), rd.ReadInt32(), rd.ReadInt32()), rd.ReadString()));
        int nl = Count(rd);
        for (int i = 0; i < nl; i++) e.Locks.Add((Key(), new AccessLockRecord(rd.ReadInt32(), NKey(), rd.ReadBoolean()), rd.ReadString()));
        int no = Count(rd);
        for (int i = 0; i < no; i++) e.Owners.Add((Key(), Key()));
        if (rd.BaseStream.Position != rd.BaseStream.Length) throw new InvalidDataException("bytes are left after its content");
        return e;
    }

    static int Count(BinaryReader rd, int max = int.MaxValue)
    {
        int n = rd.ReadInt32();
        if (n < 0 || n > max || n > rd.BaseStream.Length - rd.BaseStream.Position) throw new InvalidDataException("a count is out of range");
        return n;
    }
}

/// <summary>Why a plugin's saved extraction was not used (the plugin is then read again).</summary>
public sealed record AccessExtractMiss(string Plugin, string Why);

/// <summary>The saved extractions of plugin files, one file per plugin content, plugin name, reading and build, under
/// <c>&lt;folder&gt;/&lt;build&gt;/</c>. Nothing is trusted by file time or by name alone: the key is the plugin file's SHA-256.</summary>
public sealed class AccessExtractStore(string folder)
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("SWACCEX1"), End = Encoding.ASCII.GetBytes("SWACXEND");
    const int Format = 2;

    public string Folder { get; } = Path.GetFullPath(folder);

    /// <summary>The build an extraction depends on: SHA-256 over the libraries that read a plugin into it (the walk's own code,
    /// the engine's placement reading and the plugin library), computed once per process.</summary>
    public static string Build => _build ??= AccessSavedKey.Of(string.Join("\n", new[] { typeof(AccessOrderRead), typeof(PlacementExtract), typeof(SkyrimMod) }
        .Select(t => t.Assembly.Location).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => AccessSavedKey.Of(File.ReadAllBytes(p)))));
    static string? _build;

    /// <summary>SHA-256 of a file's bytes, read so that another program may hold it open.</summary>
    public static string FileDigest(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        return AccessSavedKey.Hex(SHA256.HashData(fs));
    }

    static string KeyText(string digest, string name, string reading, string build) => $"{digest}\n{name.ToLowerInvariant()}\n{reading}\n{build}";

    /// <summary>Where the extraction of a plugin of this content and name, for this reading, by this build, is kept.</summary>
    public string PathOf(string digest, string name, string reading, string? build = null)
    {
        string safe = string.Concat(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
        return Path.Combine(Folder, (build ?? Build)[..16], $"{safe}.{reading}.{digest}.extract");
    }

    /// <summary>The saved extraction of the plugin <paramref name="name"/> whose bytes have <paramref name="digest"/>, for
    /// <paramref name="scope"/>'s reading: the extraction, or null with why not (null why: nothing was saved for it).</summary>
    public (AccessOrderRead.PluginExtract? Hit, string? Why) Find(string digest, string name, AccessOrderRead.RoomsScope? scope, Func<int, ICellGetter> reopen, string? build = null)
    {
        string reading = AccessOrderRead.ReadingKind(scope);
        string path = PathOf(digest, name, reading, build);
        byte[] raw;
        try
        {
            if (!File.Exists(path)) return (null, null);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            raw = new byte[fs.Length];
            fs.ReadExactly(raw);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, $"its saved extraction could not be read ({ex.Message.TrimEnd('.')})"); }
        try
        {
            var rd = new BinaryReader(new MemoryStream(raw, writable: false), Encoding.UTF8);
            if (raw.Length < Magic.Length + End.Length + 8 || !rd.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) return (null, "its saved extraction is cut short or not a saved extraction");
            if (rd.ReadInt32() != Format) return (null, "its saved extraction is of another format");
            if (rd.ReadString() != KeyText(digest, name, reading, build ?? Build)) return (null, "its saved extraction belongs to another plugin, reading or build");
            long len = rd.ReadInt64(); var sha = rd.ReadBytes(32);
            long at = rd.BaseStream.Position;
            if (len < 0 || at + len + End.Length != raw.Length || !raw.AsSpan(raw.Length - End.Length).SequenceEqual(End))
                return (null, "its saved extraction is cut short or not a saved extraction");
            if (!SHA256.HashData(raw.AsSpan((int)at, (int)len)).AsSpan().SequenceEqual(sha)) return (null, "its saved extraction does not match its own checksum");
            var body = new BinaryReader(new MemoryStream(raw, (int)at, (int)len, writable: false), Encoding.UTF8);
            var e = AccessOrderRead.ReadExtract(body, scope, reopen);
            if (!string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return (null, "its saved extraction belongs to another plugin, reading or build");
            return (e, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or FormatException or OverflowException)
        {
            return (null, $"its saved extraction cannot be decoded ({ex.Message.TrimEnd('.')})");
        }
    }

    /// <summary>Save an extraction for the plugin whose bytes have <paramref name="digest"/>: written to a temporary file of this
    /// writer in the same folder, then put in place in one step, so a reader sees the old file or the new one, never part of one.
    /// Throws on a store that cannot be written (the caller keeps the extraction and says so).</summary>
    public string Save(string digest, AccessOrderRead.PluginExtract e, string? build = null)
    {
        string reading = AccessOrderRead.ReadingKind(e.Scope);
        string path = PathOf(digest, e.Name, reading, build);
        var body = new MemoryStream();
        using (var bw = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true)) AccessOrderRead.WriteExtract(bw, e);
        var file = new MemoryStream();
        using (var w = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic); w.Write(Format); w.Write(KeyText(digest, e.Name, reading, build ?? Build));
            w.Write(body.Length); w.Write(SHA256.HashData(body.GetBuffer().AsSpan(0, (int)body.Length)));
            w.Write(body.GetBuffer(), 0, (int)body.Length); w.Write(End);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AccessSavedFile.Replace(path, file.GetBuffer().AsSpan(0, (int)file.Length));
        return path;
    }
}
