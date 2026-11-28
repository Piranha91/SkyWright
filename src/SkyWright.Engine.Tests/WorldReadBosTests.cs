using System.Diagnostics;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Xunit;
using Xunit.Abstractions;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

namespace SkyWright.Engine.Tests;

/// <summary>The Base Object Swapper's form index served from the world read's prepared files (schema 4, unit 2d): filled
/// by WorldRead.FillBosIndex, it equals, table by table, the index the walk over every record and every cell fills.</summary>
static class BosIndexFill
{
    /// <summary>The walk over every record and cell, as viewprobe's whole walk calls the index (Program.cs): per plugin in
    /// load order every record in EnumerateMajorRecords order, then every cell with placed content and its placed
    /// references; the load order last. Opened as viewprobe opens a plugin (PluginRead.Open).</summary>
    public static BosFormIndex Whole(IReadOnlyList<string> paths)
    {
        var idx = new BosFormIndex(); var order = new List<(ModKey, bool)>();
        foreach (var p in paths)
        {
            using var m = SkyrimMod.CreateFromBinaryOverlay(p, SkyrimRelease.SkyrimSE);
            order.Add((m.ModKey, m.IsSmallMaster || m.ModKey.Type == ModType.Light));
            foreach (var rec in m.EnumerateMajorRecords()) idx.Note(rec);
            foreach (var cp in HarnessShared.LastSighting.Cells(m))
            {
                if (!cp.HasPlacedContent) continue;
                idx.NoteCell(cp.Cell, cp.Worldspace);
                foreach (var r in cp.Refs) idx.NotePlaced(r.FormKey, r.Persistent);
            }
        }
        idx.SetLoadOrder(order);
        return idx;
    }

    /// <summary>The same index from the prepared files, the top-level records taken live from each plugin.</summary>
    public static BosFormIndex Replayed(IReadOnlyList<string> paths, string cache)
    {
        var read = WorldRead.Open(paths, cache);
        var idx = new BosFormIndex(); var order = new List<(ModKey, bool)>();
        for (int i = 0; i < paths.Count; i++)
        {
            using var m = SkyrimMod.CreateFromBinaryOverlay(paths[i], SkyrimRelease.SkyrimSE);
            order.Add((m.ModKey, m.IsSmallMaster || m.ModKey.Type == ModType.Light));
            read.FillBosIndex(idx, i, WorldRead.TopLevelRecords(m).ToList());
        }
        idx.SetLoadOrder(order);
        return idx;
    }

    /// <summary>The first line where two dumps differ, or null; and the number of lines compared.</summary>
    public static (string? Diff, int Lines) Compare(BosFormIndex want, BosFormIndex got)
    {
        var a = want.Dump().ToList(); var b = got.Dump().ToList();
        for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            string? x = i < a.Count ? a[i] : null, y = i < b.Count ? b[i] : null;
            if (x != y) return ($"line {i}: whole walk '{x ?? "(none)"}', replay '{y ?? "(none)"}'", a.Count);
        }
        return (null, a.Count);
    }
}

public sealed class WorldReadBosTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wr-bos-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    static readonly SkyrimRelease Rel = WrPlugins.Rel;

    static PlacedObject Named(FormKey key, FormKey baseKey, float x, string? edid) { var r = WrPlugins.Ref(key, baseKey, x, 0); r.EditorID = edid; return r; }

    /// <summary>The fixture order: a master, an override and a light plugin.
    /// - "Shared1": the master's STAT, then a placed record in the master's interior cell (top-level first in one plugin).
    /// - "Shared2": a placed record in the master's worldspace, then the master's QUST (placed first: QUST follows WRLD).
    /// - "Cross1": the master's placed record, then the override's STAT; "Cross2": the master's STAT, then the override's
    ///   placed record (across two plugins, both orders); "Shared1" again from the light plugin's STAT.
    /// - A deleted placed record with no placement data, in the override's E00.
    /// - Cell I1 overridden by the override with another location and region, and nothing placed in it.
    /// - A dialogue topic with a child; a keyword, locations with a parent and keywords, regions, an encounter zone, a
    ///   leveled item, a keyworded MISC, a worldspace with a parent and a location.</summary>
    IReadOnlyList<string> Fixture()
    {
        var mk = new ModKey("WbMaster", ModType.Master); var ak = new ModKey("WbA", ModType.Plugin); var lk = new ModKey("WbL", ModType.Light);
        FormKey M(uint id) => new(mk, id);
        FormKey s1 = M(0x801), sCross2 = M(0x802), kw = M(0x803), locA = M(0x804), locB = M(0x805), regA = M(0x806), regB = M(0x807),
                ez = M(0x808), lvl = M(0x809), misc = M(0x80A), quest = M(0x80B), topic = M(0x80C), info = M(0x80D),
                w = M(0x830), top = M(0x831), e00 = M(0x840), w2 = M(0x860), i1 = M(0x850),
                r1 = M(0x901), r2 = M(0x902), r3 = M(0x903), r4 = M(0x904), rCross1 = M(0x905);
        var dir = Path.Combine(_dir, "plugins");

        var master = new SkyrimMod(mk, Rel);
        master.Statics.Add(new Static(s1, Rel) { EditorID = "Shared1", Model = new Model { File = "meshes\\wb\\s1.nif" } });
        master.Statics.Add(new Static(sCross2, Rel) { EditorID = "Cross2", Model = new Model { File = "meshes\\wb\\s2.nif" } });
        master.Keywords.Add(new Keyword(kw, Rel) { EditorID = "WbKw" });
        var la = new Location(locA, Rel) { EditorID = "WbLocA" };
        var lb = new Location(locB, Rel) { EditorID = "WbLocB" }; lb.ParentLocation.SetTo(locA);
        lb.Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { new FormLink<IKeywordGetter>(kw) };
        master.Locations.Add(la); master.Locations.Add(lb);
        master.Regions.Add(new Region(regA, Rel) { EditorID = "WbRegA" }); master.Regions.Add(new Region(regB, Rel) { EditorID = "WbRegB" });
        master.EncounterZones.Add(new EncounterZone(ez, Rel) { EditorID = "WbEz" });
        var lv = new LeveledItem(lvl, Rel) { EditorID = "WbLvl", Entries = new ExtendedList<LeveledItemEntry>() };
        var le = new LeveledItemEntry { Data = new LeveledItemEntryData { Level = 1, Count = 1 } }; le.Data.Reference.SetTo(s1); lv.Entries.Add(le);
        master.LeveledItems.Add(lv);
        master.MiscItems.Add(new MiscItem(misc, Rel) { EditorID = "WbMisc", Keywords = new ExtendedList<IFormLinkGetter<IKeywordGetter>> { new FormLink<IKeywordGetter>(kw) } });
        master.Quests.Add(new Quest(quest, Rel) { EditorID = "Shared2" });
        var dt = new DialogTopic(topic, Rel) { EditorID = "WbTopic" };
        dt.Responses.Add(new DialogResponses(info, Rel) { EditorID = "WbInfo" });
        master.DialogTopics.Add(dt);
        var mI1 = WrPlugins.Int(i1); mI1.EditorID = "WbCellI1"; mI1.Location.SetTo(locA);
        mI1.Regions = new ExtendedList<IFormLinkGetter<IRegionGetter>> { new FormLink<IRegionGetter>(regA) }; mI1.EncounterZone.SetTo(ez);
        mI1.Temporary.Add(Named(r1, s1, 10, "Shared1"));
        mI1.Temporary.Add(Named(r2, s1, 20, null));
        mI1.Temporary.Add(Named(rCross1, s1, 30, "Cross1"));
        mI1.Persistent.Add(Named(r3, s1, 40, "WbPers"));
        WrPlugins.FileInterior(master, mI1);
        var mE00 = WrPlugins.Ext(e00, 0, 0);
        mE00.Temporary.Add(Named(r4, s1, 100, "Shared2"));
        var wsRec = WrPlugins.World(w, WrPlugins.Top(top), mE00); wsRec.EditorID = "WbWorld"; wsRec.Location.SetTo(locB);
        master.Worldspaces.Add(wsRec);
        var ws2 = new Worldspace(w2, Rel) { EditorID = "WbWorld2", Parent = new WorldspaceParent { Worldspace = new FormLink<IWorldspaceGetter>(w) } };
        master.Worldspaces.Add(ws2);
        var mPath = WrPlugins.Save(dir, master);
        using var mOv = SkyrimMod.CreateFromBinaryOverlay(mPath, Rel);

        var a = new SkyrimMod(ak, Rel);
        a.Statics.Add(new Static(new FormKey(ak, 0x801), Rel) { EditorID = "Cross1", Model = new Model { File = "meshes\\wb\\a1.nif" } });
        var aI1 = WrPlugins.Int(i1); aI1.EditorID = "WbCellI1"; aI1.Location.SetTo(locB);
        aI1.Regions = new ExtendedList<IFormLinkGetter<IRegionGetter>> { new FormLink<IRegionGetter>(regB) };
        WrPlugins.FileInterior(a, aI1);
        var aE00 = WrPlugins.Ext(e00, 0, 0);
        aE00.Temporary.Add(WrPlugins.Deleted(r4));                                   // deleted, no placement data
        aE00.Temporary.Add(Named(new FormKey(ak, 0x901), sCross2, 200, "Cross2"));
        aE00.Temporary.Add(Named(r3, s1, 300, "WbPers"));                            // the master's persistent one, temporary here
        a.Worldspaces.Add(WrPlugins.World(w, null, aE00));
        var aPath = WrPlugins.Save(dir, a, mOv);

        var l = new SkyrimMod(lk, Rel) { IsSmallMaster = true };
        l.Statics.Add(new Static(new FormKey(lk, 0x801), Rel) { EditorID = "Shared1", Model = new Model { File = "meshes\\wb\\l1.nif" } });
        var lI2 = WrPlugins.Int(new FormKey(lk, 0x850)); lI2.EditorID = "WbCellL";
        lI2.Temporary.Add(Named(new FormKey(lk, 0x901), new FormKey(lk, 0x801), 0, "WbLightRef"));
        lI2.Temporary.Add(WrPlugins.Ref(new FormKey(lk, 0x902), s1, 5, 0));
        WrPlugins.FileInterior(l, lI2);
        var lPath = WrPlugins.Save(dir, l, mOv);
        return new[] { mPath, aPath, lPath };
    }

    [Fact]
    public void Rule24_the_swapper_index_from_the_prepared_files_equals_the_whole_walks_on_every_table()
    {
        var paths = Fixture();
        var want = BosIndexFill.Whole(paths);
        var dump = want.Dump().ToList();
        // the fixture reaches every table it is meant to
        Assert.True(want.EditorIdCollisions >= 4 && dump.Any(d => d.StartsWith("others shared2 ")) && dump.Any(d => d.StartsWith("temporary "))
                    && dump.Count(d => d.StartsWith("cell ")) >= 3 && dump.Any(d => d.StartsWith("light ")) && dump.Any(d => d.StartsWith("deleted "))
                    && dump.Any(d => d.StartsWith("location ")) && dump.Any(d => d.StartsWith("leveled ")) && dump.Any(d => d.StartsWith("basekeywords "))
                    && dump.Any(d => d.StartsWith("worldspace ") && !d.EndsWith(" - -")) && dump.Any(d => d.StartsWith("exists ") && d.Contains("00080D")),
            "[rule 24] the fixture must reach every table of the index: " + string.Join(" | ", dump.Where(d => !d.StartsWith("exists "))));
        var got = BosIndexFill.Replayed(paths, Path.Combine(_dir, "cache"));
        var (diff, lines) = BosIndexFill.Compare(want, got);
        Assert.True(diff is null, $"[rule 24] the index filled from the prepared files must equal the whole walk's ({lines} lines): {diff}");
    }

    [Fact]
    public void Rule25_a_damaged_swapper_section_is_rebuilt_once_and_answered()
    {
        var paths = Fixture();
        string cache = Path.Combine(_dir, "cache");
        var read = WorldRead.Open(paths, cache);
        var file = Directory.GetFiles(cache, "*.swr", SearchOption.AllDirectories).OrderByDescending(f => new FileInfo(f).Length).First();
        // the swapper section (kind 7) found by its row in the header, one byte of it changed
        int kindsAt = 8 + 4 + 16 + 32 + 8 + 4;
        var bytes = File.ReadAllBytes(file);
        for (int s = 0; s < 7; s++)
        {
            int row = kindsAt + s * (4 + 8 + 8 + 32);
            if (BitConverter.ToInt32(bytes, row) != 7) continue;
            long off = BitConverter.ToInt64(bytes, row + 4);
            bytes[off + 2] ^= 0xFF;
        }
        File.WriteAllBytes(file, bytes);
        var idx = new BosFormIndex(); var order = new List<(ModKey, bool)>();
        for (int i = 0; i < paths.Count; i++)
        {
            using var m = SkyrimMod.CreateFromBinaryOverlay(paths[i], SkyrimRelease.SkyrimSE);
            order.Add((m.ModKey, m.IsSmallMaster || m.ModKey.Type == ModType.Light));
            read.FillBosIndex(idx, i, WorldRead.TopLevelRecords(m).ToList());
        }
        idx.SetLoadOrder(order);
        Assert.True(read.Rebuilt == 1, $"[rule 25] a damaged swapper section must be rebuilt once, then read; rebuilt {read.Rebuilt}");
        var (diff, _) = BosIndexFill.Compare(BosIndexFill.Whole(paths), idx);
        Assert.True(diff is null, $"[rule 25] the index read after the rebuild must equal the whole walk's: {diff}");
    }
}

public sealed class BosOrderFactAttribute : FactAttribute
{
    public BosOrderFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WR_LAB_ORDER") is not { Length: > 0 } && Environment.GetEnvironmentVariable("WR_BOS_ORDERS") is not { Length: > 0 })
            Skip = "set WR_LAB_ORDER and/or WR_BOS_ORDERS (files of ordered plugin paths, ';'-separated) and WR_LAB_CACHE to compare the swapper index on real load orders";
    }
}

[Trait("tier", "real-run")]
public sealed class WorldReadBosLabTests(ITestOutputHelper o)
{
    [BosOrderFact]
    public void The_swapper_index_from_the_prepared_files_equals_the_whole_walks_on_real_orders()
    {
        var files = new[] { Environment.GetEnvironmentVariable("WR_LAB_ORDER") }.Concat((Environment.GetEnvironmentVariable("WR_BOS_ORDERS") ?? "").Split(';'))
            .Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!.Trim()).ToList();
        var cache = Environment.GetEnvironmentVariable("WR_LAB_CACHE") ?? throw new Xunit.Sdk.XunitException("set WR_LAB_CACHE");
        var fails = new List<string>();
        foreach (var f in files)
        {
            var paths = File.ReadAllLines(f).Where(l => l.Trim().Length > 0).Select(l => l.Trim()).ToList();
            var sw = Stopwatch.StartNew();
            var want = BosIndexFill.Whole(paths); double whole = sw.Elapsed.TotalSeconds; sw.Restart();
            var got = BosIndexFill.Replayed(paths, cache); double replay = sw.Elapsed.TotalSeconds;
            var (diff, lines) = BosIndexFill.Compare(want, got);
            string line = $"{Path.GetFileName(f)}: {paths.Count} plugins, {want.RecordsSeen:N0} records noted, {lines:N0} index lines compared, "
                        + $"{(diff is null ? "0 differing" : "DIFFERING at " + diff)}; whole walk {whole:0.0} s, from the prepared files {replay:0.0} s";
            o.WriteLine(line);
            if (Environment.GetEnvironmentVariable("WR_LAB_REPORT") is { Length: > 0 } rep) File.AppendAllText(rep, line + Environment.NewLine);
            if (diff is not null) fails.Add(line);
        }
        Assert.True(fails.Count == 0, "[lab] " + string.Join(" | ", fails));
    }
}
