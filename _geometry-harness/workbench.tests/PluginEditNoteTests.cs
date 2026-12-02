using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's ruling (decisions rows 194 and 195): a write into an existing plugin leaves its note in the plugin's
/// own header, one line at the end of the description saying SkyWright edited it and when, the author's text kept whole and
/// the line updated by a later write; nothing goes to the mod's meta.ini any more.</summary>
[Trait("tier", "integration")]
public sealed class PluginEditNoteTests : IDisposable
{
    readonly EditWorld _w = new();
    public void Dispose() => _w.Dispose();

    /// <summary>When the test began: a write that crosses midnight may carry either day, so a note is checked against both.</summary>
    readonly DateTime _began = DateTime.Now;

    /// <summary><paramref name="kept"/> followed by the line of a day this test ran on.</summary>
    void AssertNoted(string kept, string? actual) =>
        Assert.Contains(actual, new[] { _began, DateTime.Now }.Select(d => kept + PluginEditNote.Line(d)));

    static readonly EditingSettings On = new(AllowEditing: true, AutoBackups: true);
    const string Authors = "Moves the door in the keep.\r\nRequires the world master.";
    static readonly Regex NoteLine = new(@"^Edited by SkyWright \d{4}-\d{2}-\d{2}\.$");

    WriteTarget Target() => new(_w.Instance, "SW-AllowEdit", _w.DataDir, Path.Combine(_w.Root, "out"));

    PatchWriter Writer()
    {
        Directory.CreateDirectory(Path.Combine(_w.Root, "out"));
        return PatchWriter.OpenInProcess(Target(), Path.Combine(_w.Root, "hcdata-" + Guid.NewGuid().ToString("N")[..6]), TestCorpus.Path, _ => { });
    }

    /// <summary>The reference moved from height <paramref name="from"/> (where the last write left it; the fixture's by default) to <paramref name="z"/>.</summary>
    static PendingEdit[] Move(float z, float? from = null) =>
        [new PendingEdit(EditWorld.Ref, At(from ?? EditWorld.Pos.Z), At(z))];

    static RefPlacementEdit.Pose At(float z) => new(new Vec3(EditWorld.Pos.X, EditWorld.Pos.Y, z), EditWorld.Rot, 1f);

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>EditMe.esp re-saved with an author and <paramref name="description"/> in its header.</summary>
    void Describe(string? description, string? author = "A Modder")
    {
        var mod = SkyrimMod.CreateFromBinary(_w.EditPath, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Author = author;
        mod.ModHeader.Description = description;
        mod.BeginWrite.ToPath(_w.EditPath).WithLoadOrder(EditWorld.Master)
            .WithKnownMasters(new KeyedMasterStyle(EditWorld.Master, MasterStyle.Full)).Write();
    }

    /// <summary>The header of a plugin as Mutagen reads it: what a write must keep, and the description.</summary>
    static (string? Author, string? Description, int Flags, ushort FormVersion, float Version, string Masters) Header(string path)
    {
        using var mod = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
        var h = mod.ModHeader;
        return (h.Author, h.Description, (int)h.Flags, h.FormVersion, h.Stats.Version,
                string.Join(",", h.MasterReferences.Select(m => m.Master.FileName.String)));
    }

    [Fact]
    public async Task A_write_leaves_one_dated_line_at_the_end_of_the_plugins_own_description_and_keeps_the_rest()
    {
        Describe(Authors);
        var before = Header(_w.EditPath);
        await using var w = Writer();
        var (_, done) = await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        Assert.NotNull(done);
        var after = Header(_w.EditPath);
        Assert.NotNull(after.Description);
        Assert.StartsWith(Authors + "\r\n", after.Description);                       // the author's text whole, then a line of its own
        var added = after.Description![(Authors.Length + 2)..];
        Assert.Matches(NoteLine, added);                                              // one line, saying SkyWright edited it and when
        AssertNoted("", added);
        // nothing else in the header the game reads changes: author, flags, form version, version, masters
        Assert.Equal((before.Author, before.Flags, before.FormVersion, before.Version, before.Masters),
                     (after.Author, after.Flags, after.FormVersion, after.Version, after.Masters));
        // the read-back check passed on the bytes the note is part of
        Assert.Equal(Sha(_w.EditPath), done!.HashAfter);
    }

    [Fact]
    public async Task A_later_write_updates_the_line_and_never_adds_a_second()
    {
        Describe(Authors);
        await using var w = Writer();
        await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        await ExistingPluginWriteTests.Into(w, Move(78f, from: 77f), EditWorld.Edit, dryRun: false, On);
        var d = Header(_w.EditPath).Description!;
        AssertNoted(Authors + "\r\n", d);
        Assert.Single(Regex.Matches(d, "Edited by SkyWright"));
    }

    [Fact]
    public async Task A_plugin_with_no_description_gets_the_line_alone()
    {
        Describe(null, author: null);
        await using var w = Writer();
        await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        AssertNoted("", Header(_w.EditPath).Description);
        Assert.Null(Header(_w.EditPath).Author);
    }

    [Fact]
    public async Task Nothing_is_written_to_the_mods_meta_ini_and_an_old_line_there_is_left_alone()
    {
        var meta = Path.Combine(Path.GetDirectoryName(_w.EditPath)!, "meta.ini");
        var old = "[General]\r\nmodid=0\r\n\r\n[houseCARL]\r\neditedInPlace=2026-11-30T10:00:00.0000000Z\r\n";
        File.WriteAllText(meta, old);
        var metaBefore = File.ReadAllBytes(meta);
        await using var w = Writer();
        await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        Assert.Equal(metaBefore, File.ReadAllBytes(meta));
        // and a mod folder with no meta.ini gets none
        File.Delete(meta);
        await ExistingPluginWriteTests.Into(w, Move(79f, from: 77f), EditWorld.Edit, dryRun: false, On);
        Assert.False(File.Exists(meta), "the write made a meta.ini");
    }

    /// <summary>One write into EditMe.esp by <paramref name="lane"/>, called on the core's service directly; its error, or null.</summary>
    string? WriteBy(string lane, out string? note)
    {
        using var svc = SkyWright.Patch.HousecarlCalls.Open(_w.DataDir, _w.Mods, _w.Profile, Path.Combine(_w.Root, "hcdata-" + lane), TestCorpus.Path);
        var refId = EditWorld.Ref.ToString();
        (string? error, note) = lane switch
        {
            "apply" => svc.ApplyEdits([new SkyWright.Patch.BulkOp { Formid = refId, FieldPath = "Placement.Position", Value = "1,2,3" }], null, null,
                                         target: EditWorld.Edit, inPlace: true, acknowledge: true) is var r ? (r.Error, r.Note) : default,
            "forward" => svc.ForwardRecords([refId], EditWorld.Master.FileName.String, null, null, target: EditWorld.Edit, inPlace: true, acknowledge: true) is var r ? (r.Error, r.Note) : default,
            "remove" => svc.RemoveRecords([refId], null, target: EditWorld.Edit, inPlace: true, acknowledge: true) is var r ? (r.Error, r.Note) : default,
            "create" => svc.CreateRecordsBatch([new SkyWright.Patch.CreateOp { RecordType = "Keyword", Editorid = "EditMeNoteKeyword" }], null, null,
                                                  target: EditWorld.Edit, inPlace: true, acknowledge: true) is var r ? (r.Error, r.Note) : default,
            "compact" => svc.CompactPlugin(EditWorld.Edit, esl: false, inPlace: true, acknowledge: true) is var r ? (r.Error, r.Note) : default,
            _ => throw new ArgumentException(lane),
        };
        return error;
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("forward")]
    [InlineData("remove")]
    [InlineData("create")]
    [InlineData("compact")]
    public void Every_lane_that_writes_into_a_plugin_leaves_the_same_note(string lane)
    {
        Describe(Authors);
        var meta = Path.Combine(Path.GetDirectoryName(_w.EditPath)!, "meta.ini");
        Assert.Null(WriteBy(lane, out _));
        // every lane the same, compaction included: it keeps the author's description (b074003d) and the note follows it
        AssertNoted(Authors + "\r\n", Header(_w.EditPath).Description);
        Assert.False(File.Exists(meta), $"the {lane} lane made a meta.ini");
    }

    [Fact]
    public void A_description_with_no_room_is_left_as_it_was_the_write_stands_and_the_result_says_so()
    {
        var full = new string('x', 490);                        // 490 + CRLF + the 31-byte line + its zero passes 512
        Describe(full);
        var before = Header(_w.EditPath);
        Assert.Null(WriteBy("apply", out var note));
        var after = Header(_w.EditPath);
        Assert.Equal(full, after.Description);
        Assert.Equal((before.Author, before.Flags, before.Masters), (after.Author, after.Flags, after.Masters));
        Assert.Contains(PluginEditNote.NoRoom(EditWorld.Edit), note);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_w.EditPath)!, "meta.ini")), "the note went to meta.ini instead");
        // the edit itself is in the plugin
        using var mod = SkyrimMod.CreateFromBinaryOverlay(_w.EditPath, SkyrimRelease.SkyrimSE);
        var placed = mod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(r => r.FormKey == EditWorld.Ref);
        Assert.Equal(3f, placed.Placement!.Position.Z);
    }

    [Fact]
    public async Task The_modder_hears_when_the_note_did_not_fit_and_only_then()
    {
        var full = new string('x', 490);
        Describe(full);
        await using var w = Writer();
        var (said, done) = await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        Assert.NotNull(done);
        Assert.Contains(PluginEditNote.NoRoom(EditWorld.Edit), said);
        Assert.Equal(full, Header(_w.EditPath).Description);
        // a description with room: no such sentence
        Describe(Authors);
        var (said2, _) = await ExistingPluginWriteTests.Into(w, Move(78f, from: 77f), EditWorld.Edit, dryRun: false, On);
        Assert.DoesNotContain("was not added to its description", said2);
    }

    [Fact]
    public void A_description_that_just_fits_takes_the_line()
    {
        var line = PluginEditNote.Line(new DateTime(2026, 12, 2));
        var fits = new string('y', PluginEditNote.MaxDescriptionBytes - 1 - 2 - line.Length);   // exactly 512 with CRLF, line and zero
        Assert.Equal(fits + "\r\n" + line, PluginEditNote.With(fits, line, s => s.Length));
        Assert.Null(PluginEditNote.With(fits + "y", line, s => s.Length));
        // an earlier note is replaced in place, so a description holding one still fits
        Assert.Equal(fits + "\r\n" + line, PluginEditNote.With(fits + "\r\nEdited by SkyWright 2025-01-31.", line, s => s.Length));
    }

    [Fact]
    public async Task Revert_returns_the_header_with_everything_else()
    {
        Describe(Authors);
        var before = File.ReadAllBytes(_w.EditPath);
        await using var w = Writer();
        var (_, done) = await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: false, On);
        AssertNoted(Authors + "\r\n", Header(_w.EditPath).Description);   // the note in between
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", ExistingPlugin.Undo(done!));
        Assert.Equal(before, File.ReadAllBytes(_w.EditPath));
        Assert.Equal(Authors, Header(_w.EditPath).Description);
    }

    [Theory]
    [InlineData("th-TH")]   // Buddhist calendar by default
    [InlineData("ar-SA")]   // Um al-Qura (Hijri) calendar by default
    [InlineData("fa-IR")]   // Persian calendar by default
    public void The_date_is_the_Gregorian_one_whatever_the_machines_calendar(string culture)
    {
        var was = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            Assert.Equal("Edited by SkyWright 2026-12-02.", PluginEditNote.Line(new DateTime(2026, 12, 2, 23, 59, 0)));
            // and a line written so is recognised as the earlier note by a later write under the same culture
            Assert.Equal("A.\r\nEdited by SkyWright 2027-01-05.",
                         PluginEditNote.With("A.\r\nEdited by SkyWright 2026-12-02.", PluginEditNote.Line(new DateTime(2027, 1, 5)), s => s.Length));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = was; }
    }

    [Fact]
    public void The_no_room_sentence_says_the_size_is_SkyWrights_and_to_what_size_to_shorten()
    {
        Assert.Equal("The note that SkyWright edited EditMe.esp was not added to its description, because with it the description " +
                     "would pass the 512 bytes SkyWright keeps a description to; the write is done, and to have the note after the next " +
                     "write, shorten the description in xEdit (File Header) to at most 478 bytes.", PluginEditNote.NoRoom("EditMe.esp"));
        // the size it names is true: a description of that many bytes takes the note, one more byte does not
        var line = PluginEditNote.Line(new DateTime(2026, 12, 2));
        Assert.NotNull(PluginEditNote.With(new string('a', 478), line, s => s.Length));
        Assert.Null(PluginEditNote.With(new string('a', 479), line, s => s.Length));
    }

    [Fact]
    public void The_no_room_sentence_is_found_whatever_the_case_of_the_plugins_name()
    {
        // the core names the file as it resolved it, the window as it did: Windows takes the two as the same file
        var core = "edited EDITME.ESP IN PLACE\n" + PluginEditNote.NoRoom("EDITME.ESP");
        Assert.True(PluginEditNote.SaysNoRoom(core, "EditMe.esp"));
        Assert.False(PluginEditNote.SaysNoRoom("edited EditMe.esp IN PLACE", "EditMe.esp"));
        Assert.False(PluginEditNote.SaysNoRoom(PluginEditNote.NoRoom("Other.esp"), "EditMe.esp"));
    }

    /// <summary>The raw bytes of a plugin's header description (TES4 SNAM, its zero included), or null when it has none.</summary>
    static byte[]? SnamBytes(string path)
    {
        var b = File.ReadAllBytes(path);
        int size = BitConverter.ToInt32(b, 4), i = 24, end = 24 + size;
        while (i + 6 <= end)
        {
            var type = System.Text.Encoding.ASCII.GetString(b, i, 4);
            int n = BitConverter.ToUInt16(b, i + 4);
            if (type == "SNAM") return b[(i + 6)..(i + 6 + n)];
            i += 6 + n;
        }
        return null;
    }

    [Fact]
    public void A_description_already_past_the_size_is_left_byte_for_byte_and_the_write_stands()
    {
        var over = string.Concat(Enumerable.Repeat("An author's long description. ", 20));   // 600 bytes before the note
        Describe(over);
        var before = SnamBytes(_w.EditPath);
        Assert.Equal(601, before!.Length);
        Assert.Null(WriteBy("apply", out var note));
        Assert.Equal(before, SnamBytes(_w.EditPath));
        Assert.Contains(PluginEditNote.NoRoom(EditWorld.Edit), note);
        using var mod = SkyrimMod.CreateFromBinaryOverlay(_w.EditPath, SkyrimRelease.SkyrimSE);
        Assert.Equal(3f, mod.EnumerateMajorRecords<IPlacedObjectGetter>().Single(r => r.FormKey == EditWorld.Ref).Placement!.Position.Z);
    }

    [Fact]
    public void The_room_is_counted_in_bytes_of_the_plugins_own_encoding()
    {
        var line = PluginEditNote.Line(new DateTime(2026, 12, 2));
        var utf8 = System.Text.Encoding.UTF8;
        // 239 two-byte letters are 478 bytes in UTF-8: they fit; 240 (480 bytes) do not, though 240 characters would
        Assert.NotNull(PluginEditNote.With(new string('é', 239), line, s => utf8.GetByteCount(s)));
        Assert.Null(PluginEditNote.With(new string('é', 240), line, s => utf8.GetByteCount(s)));
        // the same 240 letters in a one-byte encoding (the language default) take the note
        Assert.NotNull(PluginEditNote.With(new string('é', 240), line, s => System.Text.Encoding.Latin1.GetByteCount(s)));
    }

    [Fact]
    public async Task The_dry_run_writes_no_note()
    {
        Describe(Authors);
        var before = Sha(_w.EditPath);
        await using var w = Writer();
        await ExistingPluginWriteTests.Into(w, Move(77f), EditWorld.Edit, dryRun: true, On);
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_w.EditPath)!, "meta.ini")), "the dry run made a meta.ini");
    }
}
