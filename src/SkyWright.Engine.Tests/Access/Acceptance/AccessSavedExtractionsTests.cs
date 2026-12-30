using System.Collections;
using System.Numerics;
using System.Reflection;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;
using SkActivator = Mutagen.Bethesda.Skyrim.Activator;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a, turn 7, item 1: each plugin's extraction saved under the plugin file's SHA-256, its name and the reading
// (AccessExtractStore through AccessPluginReads). A loaded extraction must be the one parsing the plugin gives, and replay to the
// same walk in every order; a plugin whose bytes changed, or the same bytes under another name, is read again; the same bytes in
// another place in the order, or a master's change, reuse every other plugin's file and still give the fresh walk; a saved file
// that cannot be trusted is a miss with its reason; two writers leave a whole file; a store that cannot be written keeps every
// reading and says so once.

public class AccessSavedExtractionsTests
{
    static AccessOrderRead.RoomsScope? ScopeOf(string reading, FixtureRoom hall, FixtureRoom side) => reading switch
    {
        "whole" => null,
        "rooms" => new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hall.Cell.ToString(), side.EditorId }),
        _ => new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hall.Cell.ToString() }, ExteriorWhole: true),
    };

    /// <summary>A store at <paramref name="dir"/> with its plugins' cells in a world-read folder beside it.</summary>
    static AccessExtractStore Store(string dir) => new(dir, new AccessPluginCells(dir + "-world"));

    static string StoreDir() => Path.Combine(Path.GetTempPath(), "access-extracts-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>Walk <paramref name="order"/> through <paramref name="reads"/> (shared and, with a store, saved readings).</summary>
    static AccessReadArmView Walk(Scene s, FixturePlugin[] order, AccessOrderRead.RoomsScope? scope, AccessPluginReads reads)
    {
        var names = order.Select(p => p.FileName).ToList();
        var paths = order.Select(p => s.Order.Paths[p.Key]).ToList();
        var read = AccessOrderRead.Walk(names, scope, p => reads.Extract(paths[p], names[p], scope));
        return new AccessReadArmView(read, read.Combined, path => new AccessShapeRead(path, null, null, null, "not read here"),
                                     CollisionLayerTable.Of(paths.Select(reads.Open).ToList()), null, null);
    }

    /// <summary>Everything the check reads of a walk, as text: each room's inputs, the outdoors kept, who names what.</summary>
    static string Reading(AccessReadArmView v, params FixtureRoom[] rooms)
    {
        var r = v.Read;
        var lines = rooms.SelectMany(room => AccessRoomsReading.Digest(v, room.Cell.ToString())).ToList();
        lines.AddRange(r.ExteriorRefs.OrderBy(x => x.Key.ToString()).Select(x => $"ext {x.Key} {x.Value.P} {x.Value.World} {(x.Value.R is null ? "-" : AccessJson.Write(x.Value.R))}"));
        lines.AddRange(r.ExteriorNavmeshes.OrderBy(x => x.Key.ToString()).Select(x => $"extnav {x.Key} {x.Value.P} {(x.Value.G is null ? "-" : AccessOrderRead.NavToken(x.Value.G))}"));
        lines.AddRange(r.ExteriorTerrain.OrderBy(x => x.Key.ToString()).Select(x => $"land {x.Key} {x.Value}"));
        lines.AddRange(r.NamedTargets().OrderBy(x => x.Key.ToString()).Select(x => $"named {x.Key} {string.Join(";", x.Value)}"));
        return AccessRoomsReading.Text(lines);
    }

    /// <summary>The first place two objects differ, field by field (null: equal); floats bit for bit. The extraction's links to
    /// its open plugin (kept cells, the reopening function, the reading it was asked for) are not content and are skipped.</summary>
    static string? Diff(object? a, object? b, string at = "")
    {
        if (a is null || b is null) return a is null && b is null ? null : $"{at}: one is null";
        var t = a.GetType();
        // two lists of the same items are the same reading whatever list type holds them (an empty [] against a List)
        if (a is IEnumerable ea0 && b is IEnumerable eb0 && a is not string && b is not string)
        {
            var ea = ea0.Cast<object?>().ToList(); var eb = eb0.Cast<object?>().ToList();
            if (ea.Count != eb.Count) return $"{at}: {ea.Count} items against {eb.Count}";
            for (int i = 0; i < ea.Count; i++) if (Diff(ea[i], eb[i], $"{at}[{i}]") is { } d) return d;
            return null;
        }
        if (t != b.GetType()) return $"{at}: {t.Name} against {b.GetType().Name}";
        if (a is float fa) return BitConverter.SingleToInt32Bits(fa) == BitConverter.SingleToInt32Bits((float)b) ? null : $"{at}: {fa:R} against {b:R}";
        if (a is double da) return BitConverter.DoubleToInt64Bits(da) == BitConverter.DoubleToInt64Bits((double)b) ? null : $"{at}: {da:R} against {b:R}";
        if (t.IsPrimitive || t.IsEnum || a is string || a is FormKey || a is ModKey || a is decimal) return Equals(a, b) ? null : $"{at}: {a} against {b}";
        if (a is Array aa)
        {
            var ba = (Array)b;
            if (aa.Rank != ba.Rank || Enumerable.Range(0, aa.Rank).Any(d => aa.GetLength(d) != ba.GetLength(d))) return $"{at}: arrays of other sizes";
            var ea = aa.Cast<object?>().ToList(); var eb = ba.Cast<object?>().ToList();
            for (int i = 0; i < ea.Count; i++) if (Diff(ea[i], eb[i], $"{at}[{i}]") is { } d) return d;
            return null;
        }
        if (a is IEnumerable la && t.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true)
        {
            var ea = la.Cast<object?>().ToList(); var eb = ((IEnumerable)b).Cast<object?>().ToList();
            if (ea.Count != eb.Count) return $"{at}: {ea.Count} items against {eb.Count}";
            for (int i = 0; i < ea.Count; i++) if (Diff(ea[i], eb[i], $"{at}[{i}]") is { } d) return d;
            return null;
        }
        for (var ty = t; ty is not null && ty != typeof(object); ty = ty.BaseType)
            foreach (var f in ty.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (typeof(Delegate).IsAssignableFrom(f.FieldType) || f.Name.Contains("LaterCells") || f.Name.Contains("Scope") || f.Name.Contains("EqualityContract")) continue;
                if (Diff(f.GetValue(a), f.GetValue(b), $"{at}.{f.Name}") is { } d) return d;
            }
        return null;
    }

    [Theory]
    [InlineData("whole")]
    [InlineData("rooms")]
    [InlineData("rooms-outdoors-whole")]
    public void A_saved_extraction_is_the_one_parsing_gives_and_replays_to_the_same_walk(string reading)
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build((_, m, _, _) =>
        {
            // a race whose record says child: the field that keeps an adult's measured body from being claimed for it
            m.Mod.Races.Add(new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "Rr1ChildRace", Flags = Race.Flag.Child });
            // a deleted base: the field that keeps its missing model from being read as none
            m.Mod.Activators.Add(new SkActivator(m.NewKey(), AccessFixture.Rel) { EditorID = "Rr1GoneBase", IsDeleted = true });
            m.Mod.AcousticSpaces.Add(new AcousticSpace(m.NewKey(), AccessFixture.Rel) { EditorID = "Rr1Acoustics" });
        });
        using var _s = s;
        var scope = ScopeOf(reading, hall, side);
        var store = Store(StoreDir());
        using (var first = new AccessPluginReads(store))
        {
            Walk(s, order, scope, first);
            Assert.Equal((3, 0, 3), (first.Reads, first.Loaded, first.Saved));
            Assert.Null(first.SaveProblem);
        }
        // each saved extraction is, field for field, the extraction parsing its plugin gives
        foreach (var p in order)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[p.Key], AccessFixture.Rel);
            var fresh = AccessOrderRead.Extract(mod, p.FileName, scope);
            using var held = HeldPlugin.Hold(s.Order.Paths[p.Key]);
            var (loaded, why) = store.Find(held, p.FileName, scope, _ => throw new InvalidOperationException("not reopened here"));
            Assert.True(loaded is not null, $"{p.FileName}: {why}");
            if (p == order[0]) Assert.True(fresh.Cells.Count > 0 && fresh.Bases.Count > 0, "the master's extraction is empty");
            if (p == order[0]) Assert.Contains(fresh.Bases, x => x is { Deleted: true, RecordType: "Activator" });
            if (p == order[0]) Assert.Contains(fresh.Bases, x => x is { Deleted: false, RecordType: "AcousticSpace", Model: null });
            Assert.Null(Diff(fresh, loaded, p.FileName));
        }
        // a later scan loads every plugin, parses none, and walks to what each plugin read for itself gives
        var (alone, _) = AccessRoomsReadingTests.Open(s, order, scope);
        using (var later = new AccessPluginReads(store))
        {
            var v = Walk(s, order, scope, later);
            Assert.Equal((0, 3), (later.Reads, later.Loaded));
            Assert.Equal(Reading(alone, hall, side, far), Reading(v, hall, side, far));
            Assert.Empty(later.Refused);
        }
        // the extraction does not depend on which rooms are named: another list of rooms loads the same files
        if (scope is not null)
        {
            var other = new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { far.Cell.ToString() }, scope.ExteriorWhole);
            var (alone2, _) = AccessRoomsReadingTests.Open(s, order, other);
            using var reads = new AccessPluginReads(store);
            var v = Walk(s, order, other, reads);
            Assert.Equal((0, 3), (reads.Reads, reads.Loaded));
            Assert.Equal(Reading(alone2, hall, side, far), Reading(v, hall, side, far));
        }
    }

    /// <summary>A plugin whose bytes changed is read again and every other plugin's file is used; a master's change reaches
    /// every room a dependent's records stand in, because the dependent's extraction names the master's records by name and the
    /// replay takes the master's new extraction.</summary>
    /// <summary>The plugins of <paramref name="y"/> whose file differs from the plugin of that name in <paramref name="x"/>,
    /// and the number whose bytes are the same.</summary>
    static (HashSet<string> Changed, int Same) Changed(Scene x, FixturePlugin[] ox, Scene y, FixturePlugin[] oy)
    {
        var before = ox.ToDictionary(p => p.FileName, p => AccessExtractStore.FileDigest(x.Order.Paths[p.Key]), StringComparer.OrdinalIgnoreCase);
        var changed = oy.Where(p => before[p.FileName] != AccessExtractStore.FileDigest(y.Order.Paths[p.Key])).Select(p => p.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (changed, oy.Length - changed.Count);
    }

    [Fact]
    public void A_plugin_whose_bytes_changed_is_read_again_and_a_masters_change_reaches_its_dependents()
    {
        var (a, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _a = a;
        var store = Store(StoreDir());
        foreach (var reading in new[] { "whole", "rooms" })
        {
            var scope = ScopeOf(reading, hall, side);
            using (var r = new AccessPluginReads(store)) Walk(a, order, scope, r);
            var before = Reading(AccessRoomsReadingTests.Open(a, order, scope).View, hall, side, far);

            // the master changed: its chair base is renamed, so the chair the later plugin moved (the later plugin's record, on
            // the master's base) reads the master's new base
            var (b, orderB, hallB, sideB, farB, _, _, _) = AccessRoomsReadingTests.Build((s, m, later, h) =>
            {
                foreach (var f in m.Mod.Furniture.Records) f.EditorID += "Renamed";
            });
            using var _b = b;
            using (var r = new AccessPluginReads(store))
            {
                var v = Walk(b, orderB, scope, r);
                var (changed, same) = Changed(a, order, b, orderB);
                // only the master's file changed: the dependents' saved extractions are the ones loaded
                Assert.Equal([orderB[0].FileName], changed);
                Assert.Equal(2, same);
                Assert.Equal((1, 2), (r.Reads, r.Loaded));
                var fresh = Reading(AccessRoomsReadingTests.Open(b, orderB, scope).View, hallB, sideB, farB);
                Assert.Equal(fresh, Reading(v, hallB, sideB, farB));
                Assert.NotEqual(before, fresh);
                Assert.Contains(AccessRoomsReading.Digest(v, hallB.Cell.ToString()), l => l.StartsWith("ref ", StringComparison.Ordinal) && l.Contains($" {orderB[1].FileName} ", StringComparison.Ordinal) && l.Contains("Renamed", StringComparison.Ordinal));
            }

            // the later plugin changed: it also places another of the master's chairs in the hall (a new base would be filed in
            // the master)
            var (c, orderC, hallC, sideC, farC, _, _, _) = AccessRoomsReadingTests.Build((s, m, later, h) =>
            {
                later.Place(h, m.Mod.Furniture.Records.First().FormKey, new Vector3(1500, 800, 0));
            });
            using var _c = c;
            using (var r = new AccessPluginReads(store))
            {
                var v = Walk(c, orderC, scope, r);
                var (changed, same) = Changed(a, order, c, orderC);
                Assert.Equal([orderC[1].FileName], changed);
                Assert.Equal((1, 2), (r.Reads, r.Loaded));
                var fresh = Reading(AccessRoomsReadingTests.Open(c, orderC, scope).View, hallC, sideC, farC);
                Assert.Equal(fresh, Reading(v, hallC, sideC, farC));
                Assert.NotEqual(before, fresh);
            }
        }
    }

    /// <summary>The same bytes in another place in the order load the same file and replay there; the same bytes under another
    /// file name are read again, since a plugin's own new records take their FormKeys from its name.</summary>
    [Fact]
    public void The_same_bytes_in_another_place_are_loaded_and_under_another_name_are_read_again()
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var (m, later, outdoors) = (order[0], order[1], order[2]);
        var scope = ScopeOf("rooms", hall, side);
        var store = Store(StoreDir());
        using (var r = new AccessPluginReads(store)) Walk(s, order, scope, r);
        var moved = new[] { m, outdoors, later };
        using (var r = new AccessPluginReads(store))
        {
            var v = Walk(s, moved, scope, r);
            Assert.Equal((0, 3), (r.Reads, r.Loaded));
            Assert.Equal(Reading(AccessRoomsReadingTests.Open(s, moved, scope).View, hall, side, far), Reading(v, hall, side, far));
        }
        // the same bytes under the same name supplied by another mod (another folder): the same extraction
        string otherMod = Path.Combine(Path.GetDirectoryName(s.Order.Paths[later.Key])!, "another-mod", later.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(otherMod)!);
        File.Copy(s.Order.Paths[later.Key], otherMod);
        using (var r = new AccessPluginReads(store))
        {
            r.Extract(otherMod, later.FileName, scope);
            Assert.Equal((0, 1), (r.Reads, r.Loaded));
        }
        string renamed = Path.Combine(Path.GetDirectoryName(s.Order.Paths[later.Key])!, "renamed", "Rr1Renamed.esp");
        Directory.CreateDirectory(Path.GetDirectoryName(renamed)!);
        File.Copy(s.Order.Paths[later.Key], renamed);
        Assert.Equal(AccessExtractStore.FileDigest(s.Order.Paths[later.Key]), AccessExtractStore.FileDigest(renamed));
        using (var r = new AccessPluginReads(store))
        {
            var e = r.Extract(renamed, "Rr1Renamed.esp", scope);
            Assert.Equal((1, 0), (r.Reads, r.Loaded));
            Assert.Equal("Rr1Renamed.esp", e.Name);
        }
        using (var r = new AccessPluginReads(store))
        {
            r.Extract(renamed, "Rr1Renamed.esp", scope);
            Assert.Equal((0, 1), (r.Reads, r.Loaded));
        }
    }

    /// <summary>A saved extraction that cannot be trusted is a miss with its reason, and the plugin is read again: a file cut
    /// short, one with a changed byte, one that is not a saved extraction, one of another plugin, one held by another program.</summary>
    [Fact]
    public void A_saved_extraction_that_cannot_be_used_is_a_miss_with_its_reason_and_the_plugin_is_read_again()
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms", hall, side);
        var store = Store(StoreDir());
        using (var r = new AccessPluginReads(store)) Walk(s, order, scope, r);
        var m = order[0];
        string digest = AccessExtractStore.FileDigest(s.Order.Paths[m.Key]);
        string file = store.PathOf(digest, m.FileName, "rooms");
        var good = File.ReadAllBytes(file);
        var other = File.ReadAllBytes(store.PathOf(AccessExtractStore.FileDigest(s.Order.Paths[order[1].Key]), order[1].FileName, "rooms"));
        var fresh = Reading(AccessRoomsReadingTests.Open(s, order, scope).View, hall, side, far);
        var flipped = (byte[])good.Clone(); flipped[good.Length / 2] ^= 0x5A;
        foreach (var (what, bytes, why) in new (string, byte[]?, string)[]
                 {
                     ("cut short", good[..(good.Length / 3)], "its saved extraction is cut short or not a saved extraction"),
                     ("a changed byte", flipped, "its saved extraction does not match its own checksum"),
                     ("not a saved extraction", "not an extraction at all"u8.ToArray(), "its saved extraction is cut short or not a saved extraction"),
                     // the format before the records that say whom an object is for: its reading would find nobody
                     ("from before the presence of each furniture entry field was saved", [.. good[..8], .. BitConverter.GetBytes(7), .. good[12..]], "its saved extraction is of another format"),
                     ("of another plugin", other, "its saved extraction belongs to another plugin, reading or build"),
                     ("empty", [], "its saved extraction is cut short or not a saved extraction"),
                     ("of the format before a door's scripts were kept", [.. good[..8], .. BitConverter.GetBytes(4), .. good[12..]], "its saved extraction is of another format"),
                     ("held by another program", null, "its saved extraction could not be read"),
                 })
        {
            FileStream? held = null;
            if (bytes is null) held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            else File.WriteAllBytes(file, bytes);
            try
            {
                using var plugin = HeldPlugin.Hold(s.Order.Paths[m.Key]);
                var (hit, reason) = store.Find(plugin, m.FileName, scope, _ => throw new InvalidOperationException("not reopened here"));
                Assert.True(hit is null, $"{what}: a damaged file was used");
                Assert.True(reason?.StartsWith(why, StringComparison.Ordinal) == true, $"{what}: {reason}");
                using var r = new AccessPluginReads(store);
                AccessReadArmView v = null!;
                var escaped = Record.Exception(() => v = Walk(s, order, scope, r));
                Assert.True(escaped is null, $"{what}: the walk let an exception escape: {escaped}");
                Assert.Equal((1, 2), (r.Reads, r.Loaded));
                Assert.Contains(r.Refused, x => x.Plugin == m.FileName && x.Why.StartsWith(why, StringComparison.Ordinal));
                Assert.Equal(fresh, Reading(v, hall, side, far));
            }
            finally { held?.Dispose(); }
            File.WriteAllBytes(file, good);
        }
    }

    /// <summary>A loaded extraction reads a room's walking ground from the plugin later, and only while the file is the one that
    /// was hashed: a plugin whose time of last change is another by then is refused in one sentence, never read as the old one.
    /// Its content is not looked at again, and the sentence says so: here it did not change, for the scan holds the file.</summary>
    [Fact]
    public void A_plugin_changed_while_its_loaded_extraction_is_in_use_is_refused()
    {
        var (s, order, hall, side, _, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms", hall, side);
        var store = Store(StoreDir());
        string path = s.Order.Paths[order[0].Key], name = order[0].FileName;
        using (var r = new AccessPluginReads(store)) r.Extract(path, name, scope);
        using (var r = new AccessPluginReads(store))
        {
            var e = r.Extract(path, name, scope);
            Assert.Equal((0, 1), (r.Reads, r.Loaded));
            int later = e.Cells.First(c => c.Later >= 0).Later;
            var written = File.GetLastWriteTimeUtc(path);
            Assert.IsType<IOException>(Record.Exception(() => File.AppendAllText(path, "x")));
            File.SetLastWriteTimeUtc(path, written.AddMinutes(1));
            var ex = Record.Exception(() => e.LaterCell(later));
            Assert.True(ex is InvalidDataException, $"a plugin changed after it was hashed was read: {ex}");
            Assert.Equal($"{name} has another time of last change than when this scan first read it ({Path.GetFullPath(path)}). Its size is the same, and its content was not compared again; check that no other program is changing it, then run the scan again.", ex.Message);
        }
    }

    /// <summary>What a later look at a plugin file finds is said as what it was: nothing changed, only the time, the size, the file gone, or a
    /// file that could not be looked at.</summary>
    [Theory]
    [InlineData("nothing", null)]
    [InlineData("time", "P.esp has another time of last change than when this scan first read it (@). Its size is the same, and its content was not compared again; check that no other program is changing it, then run the scan again.")]
    [InlineData("size", "P.esp is 4 bytes long, and it was 3 when this scan first read it (@), so its content changed; check that no other program is changing it, then run the scan again.")]
    [InlineData("gone", "P.esp is no longer at @, where this scan first read it; put it back or take it out of the load order, then run the scan again.")]
    [InlineData("denied", "P.esp could not be looked at again (Access to the path '@' is denied), so whether it is as this scan first read it is not known; check that the file can be read, then run the scan again.")]
    public void A_later_look_at_a_plugin_file_says_what_it_found(string what, string? told)
    {
        var folder = Directory.CreateDirectory(Path.Combine(StoreDir(), "look")); string path = Path.Combine(folder.FullName, "P.esp");
        File.WriteAllText(path, "abc");
        var written = File.GetLastWriteTimeUtc(path);
        void Deny(FileSystemInfo at, FileSystemRights right, bool on)
        {
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, right, AccessControlType.Deny);
            if (at is DirectoryInfo d) { var a = d.GetAccessControl(); if (on) a.AddAccessRule(rule); else a.RemoveAccessRule(rule); d.SetAccessControl(a); }
            else { var f = (FileInfo)at; var a = f.GetAccessControl(); if (on) a.AddAccessRule(rule); else a.RemoveAccessRule(rule); f.SetAccessControl(a); }
        }
        if (what == "time") File.SetLastWriteTimeUtc(path, written.AddMinutes(1));
        if (what == "size") { File.WriteAllText(path, "abcd"); File.SetLastWriteTimeUtc(path, written); }
        if (what == "gone") File.Delete(path);
        if (what == "denied") { Deny(new FileInfo(path), FileSystemRights.ReadAttributes, true); Deny(folder, FileSystemRights.ListDirectory, true); }
        try { Assert.Equal(told?.Replace("@", path), AccessPluginReads.Changed("P.esp", path, 3, written)); }
        finally { if (what == "denied") { Deny(folder, FileSystemRights.ListDirectory, false); Deny(new FileInfo(path), FileSystemRights.ReadAttributes, false); } }
    }

    /// <summary>The ways another program puts new content at a plugin's path: into the file, or a new file in its place.</summary>
    static void Put(string way, string content, string path)
    {
        if (way == "write in place") { File.Copy(content, path, overwrite: true); return; }
        File.Copy(content, path + ".new", overwrite: true);
        try { if (way == "move over") File.Move(path + ".new", path, overwrite: true); else File.Replace(path + ".new", path, null); }
        finally { File.Delete(path + ".new"); }
    }

    static bool Refused(Exception? ex) => ex is IOException or UnauthorizedAccessException;

    /// <summary>One plugin (A) in a folder of its own and a second version of it (B) with other placements and as many cells.</summary>
    static (string Path, string A, string B, string Name, AccessOrderRead.RoomsScope? Scope, AccessOrderRead.PluginExtract OfA, AccessOrderRead.PluginExtract OfB, List<CellPlacements> LaterOfA, AccessExtractStore Store, IDisposable Files) TwoVersions()
    {
        var (s, order, hall, side, _, _, _, _) = AccessRoomsReadingTests.Build();
        var (o, orderB, _, _, _, _, _, _) = AccessRoomsReadingTests.Build((_, m, later, h) => later.Place(h, m.Mod.Furniture.Records.First().FormKey, new Vector3(1500, 800, 0)));
        var scope = ScopeOf("rooms", hall, side);
        string dir = StoreDir(), name = order[1].FileName, path = Path.Combine(dir, name), a = path + ".a", b = path + ".b";
        Directory.CreateDirectory(dir);
        using (s) File.Copy(s.Order.Paths[order[1].Key], a);
        using (o) File.Copy(o.Order.Paths[orderB[1].Key], b);
        (AccessOrderRead.PluginExtract E, List<CellPlacements> Later) Of(string version)
        {
            File.Copy(version, path, overwrite: true);
            using var r = new AccessPluginReads();
            var e = r.Extract(path, name, scope);
            return (e, ReadLater(e));
        }
        var (ofB, ofA) = (Of(b), Of(a));
        Assert.Equal(ofA.E.Cells.Count, ofB.E.Cells.Count);
        Assert.NotNull(Diff(ofA.E, ofB.E));
        Assert.NotNull(Diff(ofA.Later, ofB.Later));
        return (path, a, b, name, scope, ofA.E, ofB.E, ofA.Later, Store(Path.Combine(dir, "store")), new Folder(dir));
    }

    /// <summary>The cells a walk reads whole later, read now.</summary>
    static List<CellPlacements> ReadLater(AccessOrderRead.PluginExtract e) =>
        e.Cells.Where(c => c.Later >= 0).Select(c => PlacementExtract.FromCell(e.LaterCell(c.Later), FormKey.Null)).ToList();

    sealed class Folder(string dir) : IDisposable
    {
        // a file still held is the test's own finding, never hidden behind the clean-up's error
        public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch (Exception ex) when (Refused(ex)) { } }
    }

    /// <summary>A plugin that another program tries to replace after it was hashed and before it is parsed, and that is itself again
    /// afterwards: what is saved under a digest is the reading of the bytes of that digest, so the next scan never takes the other
    /// version's records for this one's.</summary>
    [Theory]
    [InlineData("write in place")]
    [InlineData("move over")]
    [InlineData("File.Replace")]
    public void A_plugin_replaced_between_its_digest_and_its_parse_is_never_saved_under_the_old_digest(string way)
    {
        var (path, a, b, name, scope, ofA, ofB, _, store, files) = TwoVersions();
        using var _f = files;
        Exception? told = null;
        bool asked = false;
        using (var r = new AccessPluginReads(store) { BeforeParse = p => { asked = true; told = Record.Exception(() => Put(way, b, p)); } })
            r.Extract(path, name, scope);
        Assert.True(asked);
        File.Copy(a, path, overwrite: true);
        using (var r = new AccessPluginReads(store))
        {
            var next = r.Extract(path, name, scope);
            Assert.Null(Diff(ofA, next, "the next scan"));
            Assert.Equal((0, 1), (r.Reads, r.Loaded));
        }
        Assert.True(Refused(told), $"the other program was not told that the plugin is in use: {told}");
        // the scan has ended: the other version goes in, is read as itself and is saved under its own digest
        Put(way, b, path);
        using (var r = new AccessPluginReads(store)) { Assert.Null(Diff(ofB, r.Extract(path, name, scope), "the other version")); Assert.Equal((1, 0), (r.Reads, r.Loaded)); }
        using (var r = new AccessPluginReads(store)) { Assert.Null(Diff(ofB, r.Extract(path, name, scope), "the other version again")); Assert.Equal((0, 1), (r.Reads, r.Loaded)); }
    }

    /// <summary>A loaded extraction reads a room's walking ground from the plugin later: from its first use to the end of the scan the
    /// plugin cannot be replaced, so what is read later is still the version whose digest found the extraction.</summary>
    [Theory]
    [InlineData("write in place")]
    [InlineData("move over")]
    [InlineData("File.Replace")]
    public void A_plugin_cannot_be_replaced_while_its_loaded_extraction_is_in_use(string way)
    {
        var (path, _, b, name, scope, ofA, _, laterOfA, store, files) = TwoVersions();
        using var _f = files;
        using (var r = new AccessPluginReads(store)) r.Extract(path, name, scope);
        using (var r = new AccessPluginReads(store))
        {
            var e = r.Extract(path, name, scope);
            Assert.Equal((0, 1), (r.Reads, r.Loaded));
            var told = Record.Exception(() => Put(way, b, path));
            Assert.True(Refused(told), $"the plugin was replaced while a loaded extraction of it was in use: {told}");
            Assert.Null(Diff(ofA, e, "loaded"));
            Assert.Null(Diff(laterOfA, ReadLater(e), "read later"));
        }
    }

    /// <summary>A scan lets its plugins go however it ends: finished, stopped by an error or cancelled, and also when the file is no
    /// plugin at all.</summary>
    [Theory]
    [InlineData("finished")]
    [InlineData("error")]
    [InlineData("cancelled")]
    [InlineData("not a plugin")]
    public void A_plugin_can_be_replaced_again_once_the_scan_has_ended(string end)
    {
        var (path, _, b, name, scope, _, ofB, _, store, files) = TwoVersions();
        using var _f = files;
        if (end == "not a plugin") File.WriteAllText(path, "this is no plugin, only text long enough to be read as a header");
        var ended = Record.Exception(() =>
        {
            using var r = new AccessPluginReads(store)
            {
                BeforeParse = _ => { if (end == "error") throw new InvalidOperationException("stopped"); if (end == "cancelled") throw new OperationCanceledException(); },
            };
            r.Extract(path, name, scope);
        });
        Assert.Equal(end == "finished", ended is null);
        Assert.Null(Record.Exception(() => Put("write in place", b, path)));
        using var next = new AccessPluginReads(store);
        Assert.Null(Diff(ofB, next.Extract(path, name, scope), "the next scan"));
        Assert.Equal((1, 0), (next.Reads, next.Loaded));
    }

    /// <summary>A version put in between two scans is seen by its bytes: one of the same length with the same time is read again.</summary>
    [Fact]
    public void Another_version_of_the_same_length_and_time_is_not_taken_for_the_saved_one()
    {
        var (path, _, _, name, _, _, _, _, store, files) = TwoVersions();
        using var _f = files;
        using (var r = new AccessPluginReads(store)) r.Extract(path, name, null);
        var time = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        var (was, now) = ("Rr1Side\0"u8.ToArray(), "Rr1Sidf\0"u8.ToArray());
        int at = bytes.AsSpan().IndexOf(was);
        Assert.True(at >= 0, "the fixture's plugin no longer names the room Rr1Side");
        now.CopyTo(bytes, at);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, time);
        Assert.Equal((bytes.LongLength, time), (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)));
        using (var r = new AccessPluginReads(store))
        {
            var e = r.Extract(path, name, null);
            Assert.Equal((1, 0), (r.Reads, r.Loaded));
            Assert.Contains(e.Cells, c => c.Cp.CellEditorId == "Rr1Sidf");
        }
    }

    /// <summary>What a later scan reads for its plugins' cells: references alone for every room, whose navmeshes and land are read only
    /// outdoors and only when the outdoors is kept whole; a room looked into is read from its plugin then, and no other room is.</summary>
    [Theory]
    [InlineData("rooms")]
    [InlineData("rooms-outdoors-whole")]
    [InlineData("whole")]
    public void A_later_scan_reads_no_rooms_navmeshes_until_the_room_is_looked_into(string reading)
    {
        var (s, order, hall, side, _, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf(reading, hall, side);
        string dir = StoreDir();
        int cells = 0, outdoors = 0;
        using (var first = new AccessPluginReads(Store(dir)))
            foreach (var p in order)
            {
                var e = first.Extract(s.Order.Paths[p.Key], p.FileName, scope);
                cells += e.Cells.Count; outdoors += e.Cells.Count(c => !c.Cp.Interior);
            }
        Assert.True(outdoors > 0 && cells > outdoors, "the fixture holds rooms and outdoor cells");
        var store = Store(dir);
        using var later = new AccessPluginReads(store);
        later.Order(order.Select(p => s.Order.Paths[p.Key]));
        var ex = order.Select(p => later.Extract(s.Order.Paths[p.Key], p.FileName, scope)).ToList();
        Assert.Equal((0, 3), (later.Reads, later.Loaded));
        Assert.Equal((3, 0), (store.Cells.Opened, store.Cells.Prepared));
        Assert.Equal(reading switch { "rooms" => 0, "whole" => cells, _ => outdoors }, store.Cells.CellDataReads);
        Assert.Equal(0, later.PluginsReopened);
        if (reading == "whole") return;
        var (at, room) = ex.Select(e => (e, e.Cells.FirstOrDefault(c => c.Cp.Cell == hall.Cell))).First(x => x.Item2.Cp is not null);
        at.LaterCell(room.Later);
        Assert.Equal((1, room.Later + 1), (later.PluginsReopened, later.CellRecordsWalked));
        Assert.Equal(reading == "rooms" ? 0 : outdoors, store.Cells.CellDataReads);
    }

    /// <summary>The prepared plugins are the one copy of the cells: one that is gone or damaged is made again from the plugin, with the
    /// same answers and no plugin read again for the check.</summary>
    [Theory]
    [InlineData("gone")]
    [InlineData("damaged")]
    [InlineData("cut short")]
    public void A_prepared_plugin_that_is_missing_or_damaged_is_made_again_with_the_same_answers(string how)
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms-outdoors-whole", hall, side);
        string dir = StoreDir();
        using (var first = new AccessPluginReads(Store(dir))) Walk(s, order, scope, first);
        var files = Directory.GetFiles(dir + "-world", "*.swr", SearchOption.AllDirectories);
        Assert.Equal(3, files.Length);
        foreach (var f in files)
            if (how == "gone") File.Delete(f);
            else
            {
                var b = File.ReadAllBytes(f);
                if (how == "cut short") b = b[..(b.Length / 2)]; else for (int i = b.Length / 3; i < b.Length; i += 7) b[i] ^= 0x5A;
                File.WriteAllBytes(f, b);
            }
        using var later = new AccessPluginReads(Store(dir));
        Assert.Equal(Reading(AccessRoomsReadingTests.Open(s, order, scope).View, hall, side, far), Reading(Walk(s, order, scope, later), hall, side, far));
        Assert.Equal((0, 3), (later.Reads, later.Loaded));
    }

    /// <summary>Plugins opened together keep their own cells, also when one's name ends in the other's.</summary>
    [Fact]
    public void Plugins_opened_together_keep_their_own_cells()
    {
        var (path, a, b, _, _, _, _, _, _, files) = TwoVersions();
        using var _f = files;
        string dir = Path.GetDirectoryName(path)!, hall = Path.Combine(dir, "Hall.esp"), old = Path.Combine(dir, "OldHall.esp");
        File.Copy(a, old); File.Copy(b, hall);
        using var ho = HeldPlugin.Hold(old); using var hh = HeldPlugin.Hold(hall);
        var cells = new AccessPluginCells(Path.Combine(dir, "world"));
        cells.Order([old, hall], p => p == old ? ho : hh);
        var alone = new AccessPluginCells(Path.Combine(dir, "alone"));
        Assert.Null(Diff(alone.Of(ho, null), cells.Of(ho, null)));
        Assert.Null(Diff(alone.Of(hh, null), cells.Of(hh, null)));
        Assert.Equal((2, 2), (cells.Opened, cells.Prepared));
    }

    static Dictionary<string, string> FilesIn(params string[] folders) => folders.Where(Directory.Exists)
        .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories)).ToDictionary(f => f, AccessExtractStore.FileDigest);

    /// <summary>A plugin let go and replaced by its other version is read as what it is now: while its first version is still open here,
    /// by a later run that finds the first version's prepared file, and by one that finds none. The new version's prepared file is the
    /// one file written, and the first version, put back, is read as itself again.</summary>
    [Theory]
    [InlineData("still open here")]
    [InlineData("a later run")]
    [InlineData("a later run with no prepared files")]
    public void A_plugin_let_go_and_replaced_is_read_as_what_it_is_now(string when)
    {
        var (path, a, b, _, _, _, _, _, _, files) = TwoVersions();
        using var _f = files;
        string dir = Path.GetDirectoryName(path)!, world = Path.Combine(dir, "world");
        IReadOnlyList<CellPlacements> Alone(string which) { using var h = HeldPlugin.Hold(path); return new AccessPluginCells(Path.Combine(dir, "alone-" + which)).Of(h, null); }
        var ofA = Alone("a");
        var cells = new AccessPluginCells(world);
        using (var h = HeldPlugin.Hold(path)) Assert.Null(Diff(ofA, cells.Of(h, null)));
        if (when != "still open here") cells = new AccessPluginCells(world);
        if (when == "a later run with no prepared files") Directory.Delete(world, recursive: true);
        var before = FilesIn(world);
        File.Copy(b, path, overwrite: true);
        var ofB = Alone("b");
        Assert.NotNull(Diff(ofA, ofB));
        using (var h = HeldPlugin.Hold(path)) Assert.Null(Diff(ofB, cells.Of(h, null)));
        var after = FilesIn(world);
        Assert.Equal(before.Count + 1, after.Count);
        Assert.All(before, f => Assert.Equal(f.Value, after[f.Key]));
        File.Copy(a, path, overwrite: true);
        using (var h = HeldPlugin.Hold(path)) Assert.Null(Diff(ofA, cells.Of(h, null)));
        Assert.All(after, f => Assert.Equal(f.Value, FilesIn(world)[f.Key]));
    }

    /// <summary>While a plugin's prepared file is being made, another program that keeps trying to put another version in its place is
    /// refused every time, and the one file made is the held version's.</summary>
    [Fact]
    public void A_plugin_cannot_be_replaced_while_its_prepared_file_is_made()
    {
        var (path, _, b, _, _, _, _, _, _, files) = TwoVersions();
        using var _f = files;
        string dir = Path.GetDirectoryName(path)!, world = Path.Combine(dir, "world");
        using var held = HeldPlugin.Hold(path);
        int tried = 0, replaced = 0; bool done = false;
        using var trying = new ManualResetEventSlim();
        var other = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                try { File.Copy(b, path, overwrite: true); replaced++; } catch (Exception ex) when (Refused(ex)) { }
                tried++; trying.Set();
            }
        });
        other.Start();
        IReadOnlyList<CellPlacements> got;
        try { trying.Wait(); got = new AccessPluginCells(world).Of(held, null); }
        finally { Volatile.Write(ref done, true); other.Join(); }
        Assert.True(tried > 0 && replaced == 0, $"the held plugin was replaced {replaced} times in {tried}");
        Assert.Equal(held.ContentSha, AccessExtractStore.FileDigest(path));
        Assert.Null(Diff(new AccessPluginCells(Path.Combine(dir, "alone")).Of(held, null), got));
        Assert.Single(FilesIn(world));
    }

    /// <summary>A plugin that was let go may have changed: nothing is saved under the hash it had, nothing is given for it, and nothing
    /// is written.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("read")]
    [InlineData("cells")]
    public void A_plugin_that_was_let_go_is_refused_and_nothing_is_written(string what)
    {
        var (path, _, b, name, scope, ofA, _, _, store, files) = TwoVersions();
        using var _f = files;
        var held = HeldPlugin.Hold(path);
        if (what != "save") store.Save(held, ofA);
        held.Dispose();
        File.Copy(b, path, overwrite: true);
        var before = FilesIn(store.Folder, store.Folder + "-world");
        Assert.Throws<ObjectDisposedException>(() =>
        {
            if (what == "save") store.Save(held, ofA);
            else if (what == "read") store.Find(held, name, scope, _ => throw new InvalidOperationException());
            else store.Cells.Of(held, scope);
        });
        Assert.Equal(before, FilesIn(store.Folder, store.Folder + "-world"));
    }

    /// <summary>A hold keeps other programs from writing, moving, replacing or deleting the plugin and lets them read it, from the moment
    /// it is taken until it is let go; a plugin that could not be hashed is not held.</summary>
    [Fact]
    public void A_held_plugin_can_be_read_and_not_changed_until_it_is_let_go()
    {
        var (path, a, b, _, _, _, _, _, _, files) = TwoVersions();
        using var _f = files;
        string put = path + ".put", moved = path + ".moved";
        void Changes(Action<Action> each)
        {
            each(() => File.WriteAllBytes(path, File.ReadAllBytes(b)));
            each(() => { File.Copy(b, put, overwrite: true); File.Move(put, path, overwrite: true); });
            each(() => { File.Copy(b, put, overwrite: true); File.Replace(put, path, null); });
            each(() => { File.Move(path, moved); File.Move(moved, path); });
            each(() => { File.Delete(path); File.Copy(b, path); });
        }
        using (var held = HeldPlugin.Hold(path))
        {
            Changes(change => Assert.True(Refused(Record.Exception(change)), "a held plugin was changed"));
            Assert.Equal((AccessExtractStore.FileDigest(a), AccessExtractStore.FileDigest(path)), (held.ContentSha, held.ContentSha));
        }
        Changes(change => change());
        using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            reader.Lock(0, reader.Length);
            Assert.IsType<IOException>(Record.Exception(() => HeldPlugin.Hold(path)));
            reader.Unlock(0, reader.Length);
        }
        Changes(change => change());
    }

    /// <summary>The saved readings and the prepared plugins removed while a scan is between two plugins: the scan's answers are the ones
    /// each plugin read for itself gives.</summary>
    [Fact]
    public void Saved_readings_removed_during_a_scan_leave_its_answers_the_same()
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms-outdoors-whole", hall, side);
        string dir = StoreDir();
        using (var first = new AccessPluginReads(Store(dir))) Walk(s, order, scope, first);
        using var r = new AccessPluginReads(Store(dir));
        r.Extract(s.Order.Paths[order[0].Key], order[0].FileName, scope);
        Assert.Equal((0, 1), (r.Reads, r.Loaded));
        Directory.Delete(dir, true); Directory.Delete(dir + "-world", true);
        Assert.Equal(Reading(AccessRoomsReadingTests.Open(s, order, scope).View, hall, side, far), Reading(Walk(s, order, scope, r), hall, side, far));
        Assert.Equal((2, 1, 2), (r.Reads, r.Loaded, r.Saved));
    }

    /// <summary>A folder for the prepared plugins that cannot be used costs the reading nothing: the plugins are read, nothing is saved
    /// without its cells, and the run says so once.</summary>
    [Fact]
    public void Prepared_plugins_that_cannot_be_kept_leave_every_reading_and_are_said_once()
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms", hall, side);
        string dir = StoreDir();
        File.WriteAllText(dir + "-world", "a file where the folder would be");
        using var r = new AccessPluginReads(Store(dir));
        Assert.Equal(Reading(AccessRoomsReadingTests.Open(s, order, scope).View, hall, side, far), Reading(Walk(s, order, scope, r), hall, side, far));
        Assert.Equal((3, 0, 0), (r.Reads, r.Loaded, r.Saved));
        string first = order[0].FileName;
        Assert.StartsWith($"The readings of 3 plugins ({first}, {order[1].FileName} and {order[2].FileName}) were not saved to {Path.GetFullPath(dir)}: saving stopped at {first} (", r.SaveProblem);
        Assert.EndsWith("check that the folder of prepared plugins can be written and has free space.", r.SaveProblem);
        Assert.Contains(Path.GetFullPath(dir + "-world"), r.SaveProblem);
        Assert.False(Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.extract", SearchOption.AllDirectories).Any(), "an extraction was saved whose cells are nowhere");
    }

    /// <summary>Two writers of one plugin's extraction leave one whole file and a reader meanwhile sees one of the two whole
    /// extractions or none, never part of one; no temporary file is left.</summary>
    [Fact]
    public void Two_writers_of_one_extraction_leave_a_whole_file_and_a_reader_never_sees_part_of_one()
    {
        var (s, order, hall, side, _, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("whole", hall, side);
        var m = order[0];
        using var mod = SkyrimMod.CreateFromBinaryOverlay(s.Order.Paths[m.Key], AccessFixture.Rel);
        var a = AccessOrderRead.Extract(mod, m.FileName, scope);
        var b = AccessOrderRead.Extract(mod, m.FileName, scope);
        // b differs from a by one owner more, so a reader can tell the two whole files apart
        b.Owners.Add((new FormKey(ModKey.FromFileName(m.FileName), 0xABC), new FormKey(ModKey.FromFileName(m.FileName), 0xABD), null));
        static int OwnersOf(AccessOrderRead.PluginExtract e) => e.Owners.Count;
        int na = OwnersOf(a), nb = OwnersOf(b);
        var store = Store(StoreDir());
        using var plugin = HeldPlugin.Hold(s.Order.Paths[m.Key]);
        string digest = plugin.ContentSha;
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        bool done = false;
        var reader = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                var (hit, why) = store.Find(plugin, m.FileName, scope, _ => throw new InvalidOperationException());
                if (hit is not null && OwnersOf(hit) != na && OwnersOf(hit) != nb) errors.Enqueue("a reader saw an extraction that is neither writer's");
                if (hit is null && why is not null) errors.Enqueue("a reader saw part of a file: " + why);
            }
        });
        reader.Start();
        var writers = new[] { a, b }.Select(e => new Thread(() =>
        {
            for (int i = 0; i < 40; i++)
                try { store.Save(plugin, e); } catch (Exception ex) { errors.Enqueue("a writer failed: " + ex.Message); }
        })).ToList();
        foreach (var w in writers) w.Start();
        foreach (var w in writers) w.Join();
        Volatile.Write(ref done, true);
        reader.Join();
        Assert.True(errors.IsEmpty, string.Join("\n", errors.Distinct()));
        string folder = Path.GetDirectoryName(store.PathOf(digest, m.FileName, "whole"))!;
        Assert.Equal([Path.GetFileName(store.PathOf(digest, m.FileName, "whole"))], Directory.GetFiles(folder).Select(Path.GetFileName));
        var (last, _) = store.Find(plugin, m.FileName, scope, _ => throw new InvalidOperationException());
        Assert.True(last is not null && (OwnersOf(last) == na || OwnersOf(last) == nb));
    }

    /// <summary>A store that cannot be written keeps every reading: the walk is the one each plugin read for itself gives, and
    /// the run says once, in one sentence, what went wrong and what to try.</summary>
    [Fact]
    public void A_store_that_cannot_be_written_keeps_every_reading_and_says_so_once()
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms", hall, side);
        string notAFolder = StoreDir();
        File.WriteAllText(notAFolder, "a file where the store's folder would be");
        var store = Store(notAFolder);
        using var r = new AccessPluginReads(store);
        AccessReadArmView v = null!;
        var escaped = Record.Exception(() => v = Walk(s, order, scope, r));
        Assert.True(escaped is null, $"a store that cannot be written failed the walk: {escaped}");
        Assert.Equal((3, 0, 0), (r.Reads, r.Loaded, r.Saved));
        Assert.Equal(Reading(AccessRoomsReadingTests.Open(s, order, scope).View, hall, side, far), Reading(v, hall, side, far));
        Assert.NotNull(r.SaveProblem);
        string first = order[0].FileName;
        Assert.StartsWith($"The readings of 3 plugins ({first}, {order[1].FileName} and {order[2].FileName}) were not saved to {store.Folder}: saving stopped at {first} (", r.SaveProblem);
        Assert.EndsWith("). Later scans may need to read those plugins again; check that the folder is an ordinary one, can be written and has free space.", r.SaveProblem);
    }

    /// <summary>One plugin's reading cannot be put in place: the ones before it are saved and stay, it and the ones after it are named as not
    /// saved, and the next scan loads the saved ones.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_scan_that_saved_some_readings_names_the_plugins_it_did_not_save(int stopped)
    {
        var (s, order, hall, side, far, _, _, _) = AccessRoomsReadingTests.Build();
        using var _s = s;
        var scope = ScopeOf("rooms", hall, side);
        string dir = StoreDir();
        string at;
        using (var held = HeldPlugin.Hold(s.Order.Paths[order[stopped].Key])) at = Store(dir).PathOf(held.ContentSha, order[stopped].FileName, "rooms");
        Directory.CreateDirectory(at);   // a folder where the reading's file would be
        var names = order.Select(o => o.FileName).ToList();
        using (var r = new AccessPluginReads(Store(dir)))
        {
            Walk(s, order, scope, r);
            Assert.Equal((3, 0, stopped), (r.Reads, r.Loaded, r.Saved));
            Assert.StartsWith(stopped == 2 ? $"The reading of {names[2]} was not saved to {Path.GetFullPath(dir)} ("
                : $"The readings of 2 plugins ({names[1]} and {names[2]}) were not saved to {Path.GetFullPath(dir)}: saving stopped at {names[1]} (", r.SaveProblem);
            Assert.Contains($"Later scans may need to read {(stopped == 2 ? "that plugin" : "those plugins")} again;", r.SaveProblem);
        }
        Directory.Delete(at);
        using var next = new AccessPluginReads(Store(dir));
        Walk(s, order, scope, next);
        Assert.Equal((3 - stopped, stopped, 3 - stopped, null), (next.Reads, next.Loaded, next.Saved, next.SaveProblem));
    }
}
