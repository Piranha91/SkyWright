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
    public static string ReadingKind(RoomsScope? scope) => scope is null ? Readings[0] : scope.ExteriorWhole ? Readings[2] : Readings[1];
    public static readonly string[] Readings = ["whole", "rooms", "rooms-outdoors-whole"];

    /// <summary>Write an extraction's content to <paramref name="w"/>: everything a walk replays but the cells, of which only the
    /// number is written (the shared world read holds the cells of the same plugin bytes).</summary>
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
            Key(x.Key); b.Write(x.RecordType); PlacementCodec.WriteStr(b, x.EditorId); PlacementCodec.WriteStr(b, x.Model); b.Write(x.MarkerFlag); b.Write(x.Deleted);
            b.Write(x.Markers.Count);
            foreach (var m in x.Markers)
            {
                b.Write(m.Index); b.Write(m.Enabled); b.Write(m.Animation);
                b.Write(m.Sides.HasValue);
                if (m.Sides is { } sides) b.Write((int)sides);
                b.Write((int)m.Disabled);
            }
            b.Write(x.Bounds is not null); if (x.Bounds is { } bb) { Vec(b, bb.Min); Vec(b, bb.Max); }
            b.Write(x.Plugin);
            b.Write(x.Scripts.Count); foreach (var s in x.Scripts) b.Write(s);
            Key(x.InteractionKeyword);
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
                    b.Write(n.Traits.TemplateFactions); b.Write(n.Traits.Factions.Count); foreach (var (f, rank) in n.Traits.Factions) { Key(f); b.Write(rank); }
                    b.Write(n.From.PackagesFromTemplate); b.Write(n.From.ListFromTemplate); Key(n.From.List);
                    break;
                case RaceRecord r:
                    b.Write((byte)2); Key(r.Key); PlacementCodec.WriteStr(b, r.EditorId); b.Write(r.Male); b.Write(r.Female); b.Write(r.Deleted); Keys(r.Keywords); b.Write(r.Child); b.Write(r.Playable);
                    foreach (var x in new[] { r.Body.Male, r.Body.Female }) { PlacementCodec.WriteStr(b, x.Graph); PlacementCodec.WriteStr(b, x.Skeleton); }
                    break;
                case LeveledNpcRecord l: b.Write((byte)3); Key(l.Key); PlacementCodec.WriteStr(b, l.EditorId); b.Write(l.Deleted); b.Write(l.Entries.Count); foreach (var x in l.Entries) Key(x); break;
                case PackageRecord pk: b.Write((byte)4); Key(pk.Key); PlacementCodec.WriteStr(b, pk.EditorId); Keys(pk.Targets);
                    Key(pk.Template); b.Write(pk.Data.Count); foreach (var d in pk.Data) { b.Write(d.Index); b.Write(d.Linked); Key(d.Keyword); Key(d.Reference); }
                    break;
                case FormListRecord l: b.Write((byte)10); Key(l.Key); Keys(l.Items); break;
                case AliasRecord a:
                    b.Write((byte)5); Key(a.Quest); b.Write(a.Id); PlacementCodec.WriteStr(b, a.QuestEditorId); b.Write(a.Name);
                    Key(a.Forced); Key(a.Unique); Keys(a.Packages); Keys(a.Factions);
                    break;
                case FactionRecord f: b.Write((byte)6); Key(f.Key); PlacementCodec.WriteStr(b, f.EditorId); b.Write(f.Deleted); break;
                case QuestRecord q: b.Write((byte)8); Key(q.Key); b.Write(q.Deleted); break;
                case NpcKeywordRecord k: b.Write((byte)7); Key(k.Key); b.Write((byte)k.Meaning); break;
                case NamingRecord n: b.Write((byte)9); Key(n.Key); b.Write(n.Package); Keys(n.Names); break;
                default: throw new InvalidDataException($"An extraction of {e.Name} holds a record of a kind the saved file does not know ({rec.GetType().Name}).");
            }
        b.Write(e.Cells.Count);
        b.Write(e.WholeExterior);
        b.Write(e.Terrain.Count);
        foreach (var (sq, token) in e.Terrain) { Key(sq.World); b.Write(sq.X); b.Write(sq.Y); b.Write(token); }
        b.Write(e.Locks.Count);
        foreach (var (r, lk, level) in e.Locks) { Key(r); b.Write(lk.Level); Key(lk.Key); b.Write(lk.Leveled); b.Write(level); }
        b.Write(e.Owners.Count);
        foreach (var (r, owner, rank) in e.Owners) { Key(r); Key(owner); b.Write(rank is not null); b.Write(rank ?? 0); }
        b.Flush();

        w.Write(e.Name);
        w.Write(table.Count); foreach (var t in table) w.Write(t);
        w.Write(body.Length); body.Position = 0; body.CopyTo(w.BaseStream);
    }

    const ushort NoKey = 0xFFFF, NullModKey = 0xFFFE;

    /// <summary>Read what <see cref="WriteExtract"/> wrote, as an extraction for <paramref name="scope"/> with the plugin's
    /// <paramref name="cells"/> as that reading reads them (asked for once the rest is read), whose later cells are
    /// read from the plugin through <paramref name="reopen"/>. Throws InvalidDataException or EndOfStreamException when the
    /// content is not whole.</summary>
    internal static PluginExtract ReadExtract(BinaryReader rd, RoomsScope? scope, Func<int, ICellGetter> reopen, Func<IReadOnlyList<CellPlacements>> cells)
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
        List<PackageDatum> Data() { int n = Count(rd); var l = new List<PackageDatum>(n); for (int i = 0; i < n; i++) l.Add(new(rd.ReadSByte(), rd.ReadBoolean(), NKey(), NKey())); return l; }
        List<FormKey?> NKeys() { int n = Count(rd); var l = new List<FormKey?>(n); for (int i = 0; i < n; i++) l.Add(NKey()); return l; }
        Vector3 Vec() => new(rd.ReadSingle(), rd.ReadSingle(), rd.ReadSingle());

        List<(FormKey, sbyte)> Ranks() { int n = Count(rd); var l = new List<(FormKey, sbyte)>(n); for (int i = 0; i < n; i++) l.Add((Key(), rd.ReadSByte())); return l; }
        List<string> Strings() { int n = Count(rd); var l = new List<string>(n); for (int i = 0; i < n; i++) l.Add(rd.ReadString()); return l; }
        int nm = Count(rd); var masters = new List<string>(nm); for (int i = 0; i < nm; i++) masters.Add(rd.ReadString());
        var e = new PluginExtract { Name = name, Scope = scope, Masters = masters, Reopen = reopen };
        int nb = Count(rd);
        for (int i = 0; i < nb; i++)
        {
            var k = Key(); string type = rd.ReadString(); var edid = PlacementCodec.ReadStr(rd); var model = PlacementCodec.ReadStr(rd); bool marker = rd.ReadBoolean(), deleted = rd.ReadBoolean();
            int nmk = Count(rd); var markers = new List<AccessFurnitureMarkerRecord>(nmk);
            for (int j = 0; j < nmk; j++) markers.Add(new AccessFurnitureMarkerRecord(rd.ReadInt32(), rd.ReadBoolean(), rd.ReadString(),
                rd.ReadBoolean() ? (AccessEntrySides)rd.ReadInt32() : null, (AccessEntrySides)rd.ReadInt32()));
            (Vector3, Vector3)? bounds = rd.ReadBoolean() ? (Vec(), Vec()) : null;
            e.Bases.Add(new AccessBaseRecord(k, type, edid, model, marker, markers, bounds, rd.ReadString()) { Deleted = deleted, Scripts = Strings(), InteractionKeyword = NKey() });
        }
        e.OtherBases.AddRange(Keys());
        int nr = Count(rd);
        for (int i = 0; i < nr; i++)
            e.Records.Add(rd.ReadByte() switch
            {
                1 => new NpcRecord(Key(), Keys(), new NpcTraits(PlacementCodec.ReadStr(rd), Key(), NKey(), rd.ReadBoolean(), rd.ReadBoolean(), rd.ReadSingle(), rd.ReadBoolean(), rd.ReadBoolean(), Ranks()), new NpcPackageSource(rd.ReadBoolean(), rd.ReadBoolean(), NKey())),
                2 => new RaceRecord(Key(), PlacementCodec.ReadStr(rd), rd.ReadSingle(), rd.ReadSingle(), rd.ReadBoolean(), Keys(), rd.ReadBoolean(), rd.ReadBoolean(), new RaceBody(new(PlacementCodec.ReadStr(rd), PlacementCodec.ReadStr(rd)), new(PlacementCodec.ReadStr(rd), PlacementCodec.ReadStr(rd)))),
                3 => new LeveledNpcRecord(Key(), PlacementCodec.ReadStr(rd), rd.ReadBoolean(), NKeys()),
                4 => new PackageRecord(Key(), PlacementCodec.ReadStr(rd), Keys(), NKey(), Data()),
                5 => new AliasRecord(Key(), rd.ReadUInt32(), PlacementCodec.ReadStr(rd), rd.ReadString(), NKey(), NKey(), Keys(), Keys()),
                6 => new FactionRecord(Key(), PlacementCodec.ReadStr(rd), rd.ReadBoolean()),
                8 => new QuestRecord(Key(), rd.ReadBoolean()),
                7 => new NpcKeywordRecord(Key(), (RaceKeyword)rd.ReadByte()),
                9 => new NamingRecord(Key(), rd.ReadBoolean(), Keys()),
                10 => new FormListRecord(Key(), Keys()),
                var t => throw new InvalidDataException($"a record of an unknown kind ({t})"),
            });
        int nc = rd.ReadInt32();
        e.WholeExterior = rd.ReadBoolean();
        int nt = Count(rd);
        for (int i = 0; i < nt; i++) e.Terrain.Add(((Key(), rd.ReadInt32(), rd.ReadInt32()), rd.ReadString()));
        int nl = Count(rd);
        for (int i = 0; i < nl; i++) e.Locks.Add((Key(), new AccessLockRecord(rd.ReadInt32(), NKey(), rd.ReadBoolean()), rd.ReadString()));
        int no = Count(rd);
        for (int i = 0; i < no; i++) { var (r, owner, asks, rank) = (Key(), Key(), rd.ReadBoolean(), rd.ReadInt32()); e.Owners.Add((r, owner, asks ? rank : null)); }
        if (rd.BaseStream.Position != rd.BaseStream.Length) throw new InvalidDataException("bytes are left after its content");
        var held = cells();
        if (held.Count != nc) throw new InvalidDataException($"it was made of {nc:N0} cells and the prepared plugin holds {held.Count:N0}");
        for (int i = 0; i < nc; i++) e.Cells.Add((held[i], scope is not null && held[i].Interior ? i : -1));
        return e;
    }

    static int Count(BinaryReader rd, int max = int.MaxValue)
    {
        int n = rd.ReadInt32();
        if (n < 0 || n > max || n > rd.BaseStream.Length - rd.BaseStream.Position) throw new InvalidDataException("a count is out of range");
        return n;
    }
}

/// <summary>The cells of plugin files as the shared world read keeps them under <paramref name="cacheFolder"/>: one prepared file for
/// each plugin content and name, which the other checks and the app read too, made from the plugin when it is missing or damaged.
/// A plugin is asked for by its hold (<see cref="HeldPlugin"/>), so its cells are those of the bytes on disk.</summary>
public sealed class AccessPluginCells(string cacheFolder)
{
    readonly Dictionary<string, (WorldRead Read, int Plugin)> _open = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _order = new();
    Func<string, HeldPlugin>? _hold;

    /// <summary>Prepared files opened, and those of them made from their plugin in this run.</summary>
    public int Opened { get; private set; }
    public int Prepared { get; private set; }
    /// <summary>Bytes of cells read from prepared files, and the cells whose navmeshes and land were read.</summary>
    public long BytesRead { get; private set; }
    public long CellDataReads { get; private set; }

    /// <summary>The plugins of a load order about to be read, so that the first cells asked for open them together, each as
    /// <paramref name="hold"/> holds it.</summary>
    public void Order(IEnumerable<string> paths, Func<string, HeldPlugin> hold)
    {
        lock (_open) { _order.Clear(); _order.AddRange(paths.Select(Path.GetFullPath)); _hold = hold; }
    }

    /// <summary>The world read of a plugin and its place in it; one opened for other bytes of the same file is not used. Throws
    /// WorldReadException when the plugin cannot be read or its prepared file cannot be made.</summary>
    (WorldRead Read, int Plugin) At(HeldPlugin plugin)
    {
        if (_open.TryGetValue(plugin.Path, out var at) && at.Read.ContentSha(at.Plugin) == plugin.ContentSha) return at;
        var together = _hold is null ? [] : _order.Where(p => !_open.ContainsKey(p) && !p.Equals(plugin.Path, StringComparison.OrdinalIgnoreCase))
                                                  .Distinct(StringComparer.OrdinalIgnoreCase).Select(_hold).ToList();
        _order.Clear();
        // a plugin of the order that cannot be prepared costs the others nothing: the one asked for is then opened by itself
        try { Open([plugin, .. together]); }
        catch (WorldReadException) when (together.Count > 0) { Open([plugin]); }
        return _open[plugin.Path];
    }

    void Open(List<HeldPlugin> plugins)
    {
        var read = WorldRead.Open(plugins, cacheFolder);
        Opened += plugins.Count; Prepared += read.Prepared;
        for (int i = 0; i < plugins.Count; i++) _open[plugins[i].Path] = (read, i);
    }

    /// <summary>Every cell of a plugin in the plugin's own order, as <paramref name="scope"/>'s reading reads it (null: whole).</summary>
    public IReadOnlyList<CellPlacements> Of(HeldPlugin held, AccessOrderRead.RoomsScope? scope)
    {
        lock (_open)
        {
            var (read, plugin) = At(held);
            var cells = read.PluginCellsRead(plugin, c => AccessOrderRead.ReferencesOnly(scope, c.Interior), out var work);
            BytesRead += work.Bytes; CellDataReads += work.CellData;
            return cells;
        }
    }

    /// <summary>Makes sure the prepared file of a plugin just read is there and holds its <paramref name="cells"/> cells, so that a later
    /// scan finds them. Throws WorldReadException when it cannot be made or holds another number.</summary>
    public void Keep(HeldPlugin plugin, int cells)
    {
        lock (_open)
        {
            var (read, at) = At(plugin);
            int held = read.PluginCells(at).Count;
            if (held != cells) throw new WorldReadException($"the prepared file of {Path.GetFileName(plugin.Path)} holds {held:N0} cells and the plugin {cells:N0}", null, plugin.Path);
        }
    }
}

/// <summary>Why a plugin's saved extraction was not used (the plugin is then read again).</summary>
public sealed record AccessExtractMiss(string Plugin, string Why);

/// <summary>The saved extractions of plugin files, one file per plugin content, plugin name, reading and build, under
/// <c>&lt;folder&gt;/&lt;build&gt;/</c>, with the plugins' cells from <paramref name="cells"/>. Nothing is trusted by file time or by name
/// alone: the key is the plugin file's SHA-256.</summary>
public sealed class AccessExtractStore(string folder, AccessPluginCells cells)
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("SWACCEX1"), End = Encoding.ASCII.GetBytes("SWACXEND");
    // Format 8 preserves whether the record states the marker's entry field.
    const int Format = 8;   // 2: without the cells, which the world read holds; 3: whether a race is playable; 4: who is in a faction, and the rank an owned object asks for; 5 and 6 were each written by branches of different content; 7: all of it: which records name a placed reference (a load door's other door and an enable parent do not), which linked references an NPC's packages target, a race's body files, the scripts on a door's base record, whether a base record is deleted, and acoustic spaces as base records

    public string Folder { get; } = Path.GetFullPath(folder);
    public AccessPluginCells Cells => cells;
    /// <summary>Bytes of saved extractions read in this run.</summary>
    public long BytesRead { get; private set; }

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
        return Path.Combine(Folder, (build ?? Build)[..16], FileName(digest, name, reading));
    }

    /// <summary>The store's folder in the folder of saved results.</summary>
    public const string FolderName = "plugins";

    static string FileName(string digest, string name, string reading) =>
        string.Concat(name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_')) + $".{reading}.{digest}.extract";

    /// <summary>Whether <paramref name="file"/> is a name this store gives a plugin's extraction, or its writer's temporary file: the name
    /// is taken apart and made again, and only one that comes out the same is the store's.</summary>
    public static bool IsFileName(string file)
    {
        file = AccessSavedFile.FinalName(file);
        int digestAt = file.Length - 64 - ".extract".Length;
        if (digestAt < 1 || !file.EndsWith(".extract", StringComparison.Ordinal)) return false;
        string digest = file.Substring(digestAt, 64);
        return AccessSavedKey.IsDigest(digest) && AccessOrderRead.Readings.Any(r =>
            digestAt - r.Length - 2 is > 0 and var n && Path.GetExtension(file[..n]) is ".esp" or ".esm" or ".esl" && FileName(digest, file[..n], r) == file);
    }

    /// <summary>Whether <paramref name="name"/> is a folder name of this store: the first 16 digits of a build.</summary>
    public static bool IsBuildFolder(string name) => name.Length == 16 && AccessSavedKey.IsDigest(name.PadRight(64, '0'));

    /// <summary>The saved extraction of <paramref name="plugin"/>, which the order names <paramref name="name"/>, for
    /// <paramref name="scope"/>'s reading: the extraction, or null with why not (null why: nothing was saved for it).</summary>
    public (AccessOrderRead.PluginExtract? Hit, string? Why) Find(HeldPlugin plugin, string name, AccessOrderRead.RoomsScope? scope, Func<int, ICellGetter> reopen, string? build = null)
    {
        string digest = plugin.ContentSha;
        string reading = AccessOrderRead.ReadingKind(scope);
        string file = PathOf(digest, name, reading, build);
        byte[] raw;
        try
        {
            if (AccessSavedFile.Redirected(Folder, file) is { } link) return (null, $"its saved extraction was not used ({link})");
            if (!File.Exists(file)) return (null, null);
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            raw = new byte[fs.Length];
            fs.ReadExactly(raw);
            BytesRead += raw.Length;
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
            var e = AccessOrderRead.ReadExtract(body, scope, reopen, () => cells.Of(plugin, scope));
            if (!string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return (null, "its saved extraction belongs to another plugin, reading or build");
            return (e, null);
        }
        catch (WorldReadException ex) { return (null, $"its cells could not be taken from the prepared plugins ({ex.Message.TrimEnd('.')})"); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException or FormatException or OverflowException)
        {
            return (null, $"its saved extraction cannot be decoded ({ex.Message.TrimEnd('.')})");
        }
    }

    /// <summary>Save an extraction of <paramref name="plugin"/> under its bytes' hash: written to a temporary file of this
    /// writer in the same folder, then put in place in one step, so a reader sees the old file or the new one, never part of one.
    /// The cells are not in it: the plugin's prepared file is made sure of first. Throws on a store that cannot be written (the caller
    /// keeps the extraction and says so).</summary>
    public string Save(HeldPlugin plugin, AccessOrderRead.PluginExtract e, string? build = null)
    {
        string digest = plugin.ContentSha;
        AccessSavedFile.Refuse(Folder, PathOf(digest, e.Name, AccessOrderRead.ReadingKind(e.Scope), build));
        cells.Keep(plugin, e.Cells.Count);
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
        AccessSavedFile.Replace(Folder, path, file.GetBuffer().AsSpan(0, (int)file.Length));
        return path;
    }
}
