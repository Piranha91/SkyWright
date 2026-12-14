using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The review's must-fix 3: several writes into one plugin, or of one object, are kept as a stack per plugin.
/// Reverting the newest restores its backup and brings back the previous write's state, the scene redrawn from the file;
/// an older write is refused while a newer one stands; an object later written to a new patch no longer points at the
/// write into the plugin. Each step checks the plugin's bytes and the scene's placement.</summary>
[Trait("tier", "integration")]
public sealed class InPlaceWritesTests : IDisposable
{
    readonly EditWorld _w = new();
    public void Dispose() => _w.Dispose();

    static readonly EditingSettings On = new(AllowEditing: true, AutoBackups: true);

    WriteTarget Target() => new(_w.Instance, "SW-AllowEdit", _w.DataDir, Path.Combine(_w.Root, "out"));

    PatchWriter Writer()
    {
        Directory.CreateDirectory(Path.Combine(_w.Root, "out"));
        return PatchWriter.OpenInProcess(Target(), Path.Combine(_w.Root, "hcdata-" + Guid.NewGuid().ToString("N")[..6]), TestCorpus.Path, _ => { });
    }

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    static Task<(string Said, PluginEditWrite? Done)> Into(PatchWriter w, IReadOnlyList<PendingEdit> net, string plugin, bool dryRun, EditingSettings s) =>
        ExistingPluginWriteTests.Into(w, net, plugin, dryRun, s);

    static EditSession Scene() => new(new[]
    {
        DisableTests.Drawn(EditWorld.Ref, EditWorld.Pos, EditWorld.Rot, 1f),
        DisableTests.Drawn(EditWorld.Ref3, EditWorld.Pos3, EditWorld.Rot, 1f),
    });

    static RefPlacementEdit.Pose At(Vec3 p, float z) => new(new Vec3(p.X, p.Y, z), EditWorld.Rot, 1f);

    static void Placed(EditSession s, FormKey key, RefPlacementEdit.Pose want)
    {
        var now = s.Current(key);
        Assert.True(MathF.Abs(now.Position.X - want.Position.X) < 0.01f && MathF.Abs(now.Position.Y - want.Position.Y) < 0.01f
                    && MathF.Abs(now.Position.Z - want.Position.Z) < 0.01f, $"the scene places {key} at {EditSession.Describe(now)}, not {EditSession.Describe(want)}");
    }

    async Task<PluginEditWrite> Write(PatchWriter w, EditSession s, InPlaceWrites ledger)
    {
        (string Said, PluginEditWrite? Done) r = default;
        var ex = await Record.ExceptionAsync(async () => r = await Into(w, s.Net(), EditWorld.Edit, dryRun: false, On));
        Assert.Null(ex);
        ledger.Written(s, r.Done!);
        return r.Done!;
    }

    [Fact]
    public async Task Cancelling_restore_keeps_the_plugin_and_the_written_edit()
    {
        var session = Scene();
        var ledger = new InPlaceWrites();
        await using var writer = Writer();
        session.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var write = await Write(writer, session, ledger);
        var written = session.Written[EditWorld.Ref];
        var bytes = File.ReadAllBytes(_w.EditPath);

        var answer = await ledger.RevertWrittenAsync(session, EditWorld.Ref, shown =>
        {
            Assert.Same(write, shown);
            return false;
        });

        Assert.Equal($"Kept {EditWorld.Edit} as it is.", answer);
        Assert.Equal(bytes, File.ReadAllBytes(_w.EditPath));
        Assert.Equal(written, session.Written[EditWorld.Ref]);
        Assert.Same(write, ledger.ToRevert(session, EditWorld.Ref));
    }

    [Fact]
    public async Task Confirming_restore_replaces_the_whole_write_with_its_backup()
    {
        var session = Scene();
        var ledger = new InPlaceWrites();
        await using var writer = Writer();
        var original = File.ReadAllBytes(_w.EditPath);
        session.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        session.Stage(EditWorld.Ref3, At(EditWorld.Pos3, 20f));
        var write = await Write(writer, session, ledger);
        Assert.Equal(original, File.ReadAllBytes(write.BackupPath!));
        Assert.NotEqual(original, File.ReadAllBytes(_w.EditPath));
        Assert.Equal(2, session.Written.Count);

        await ledger.RevertWrittenAsync(session, EditWorld.Ref, shown => ReferenceEquals(shown, write));

        Assert.Equal(original, File.ReadAllBytes(_w.EditPath));
        Assert.Empty(session.Written);
        Assert.False(ledger.Routes(session, EditWorld.Ref));
        Assert.False(ledger.Routes(session, EditWorld.Ref3));
    }

    [Fact]
    public async Task A_write_started_during_confirmation_blocks_the_restore()
    {
        var session = Scene();
        var ledger = new InPlaceWrites();
        await using var writer = Writer();
        session.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var write = await Write(writer, session, ledger);
        var bytes = File.ReadAllBytes(_w.EditPath);
        IDisposable? active = null;
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ledger.RevertWrittenAsync(session, EditWorld.Ref, _ =>
                {
                    active = session.HoldStaging("Other.esp");
                    return true;
                }));
            Assert.Equal(EditSession.WhileWriting("Other.esp"), error.Message);
            Assert.Same(write, ledger.ToRevert(session, EditWorld.Ref));
            Assert.Equal(bytes, File.ReadAllBytes(_w.EditPath));
        }
        finally { active?.Dispose(); }
    }

    [Fact]
    public async Task A_newer_write_recorded_during_confirmation_cannot_be_restored_by_the_old_answer()
    {
        var session = Scene();
        var ledger = new InPlaceWrites();
        await using var writer = Writer();
        session.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var first = await Write(writer, session, ledger);
        session.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        // Complete the second file write now and dispatch its completion while the question is open.
        var second = (await Into(writer, session.Net(), EditWorld.Edit, dryRun: false, On)).Done!;
        var latest = File.ReadAllBytes(_w.EditPath);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ledger.RevertWrittenAsync(session, EditWorld.Ref, shown =>
            {
                Assert.Same(first, shown);
                ledger.Written(session, second);
                return true;
            }));

        Assert.Equal($"Review the latest edits to {EditWorld.Edit} before restoring its backup.", error.Message);
        Assert.Same(second, ledger.ToRevert(session, EditWorld.Ref));
        Assert.Equal(latest, File.ReadAllBytes(_w.EditPath));
        Placed(session, EditWorld.Ref, At(EditWorld.Pos, 95f));
    }

    [Fact]
    public async Task Two_writes_moving_one_object_revert_newest_first_with_the_file_and_the_scene_agreeing_at_each_step()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        var a = At(EditWorld.Pos, 90f);
        s.Stage(EditWorld.Ref, a);
        await Write(w, s, ledger);
        var h1 = Sha(_w.EditPath);
        Placed(s, EditWorld.Ref, a);
        var b = At(EditWorld.Pos, 95f);
        s.Stage(EditWorld.Ref, b);
        await Write(w, s, ledger);
        var h2 = Sha(_w.EditPath);
        Assert.NotEqual(h1, h2);
        Placed(s, EditWorld.Ref, b);

        // the newest is reverted: the plugin is as the first write left it, and the scene draws the first write's place
        Assert.True(ledger.Routes(s, EditWorld.Ref));
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", ledger.Revert(s, EditWorld.Ref));
        Assert.Equal(h1, Sha(_w.EditPath));
        Placed(s, EditWorld.Ref, a);
        Assert.True(s.Written.ContainsKey(EditWorld.Ref), "the first write stands, so the object is still written");
        Assert.True(ledger.Routes(s, EditWorld.Ref));

        // then the first: the plugin's original bytes, and the scene draws the original place
        ledger.Revert(s, EditWorld.Ref);
        Assert.Equal(h0, Sha(_w.EditPath));
        Placed(s, EditWorld.Ref, new RefPlacementEdit.Pose(EditWorld.Pos, EditWorld.Rot, 1f));
        Assert.False(s.Written.ContainsKey(EditWorld.Ref));
    }

    [Fact]
    public async Task A_write_into_a_plugin_is_marked_in_the_session_file_and_after_a_restart_revert_is_refused_naming_the_backup()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        var a = At(EditWorld.Pos, 90f);
        s.Stage(EditWorld.Ref, a);
        var done = await Write(w, s, ledger);
        var h1 = Sha(_w.EditPath);
        var saved = Assert.Single(SessionFile.WrittenOf(s, _ => null));
        Assert.True(saved.InPlace, "the session file keeps a write into a plugin as a patch write");
        Assert.Equal(EditWorld.Edit, saved.Patch);
        Assert.Equal(Path.GetDirectoryName(_w.EditPath), saved.PatchFolder);
        Assert.Equal(done.BackupPath, saved.Backup);

        // a restart: a fresh scene (built from the load order, which places the object where the write put it) and no record of the write
        var again = new EditSession(new[] { DisableTests.Drawn(EditWorld.Ref, a.Position, EditWorld.Rot, 1f) });
        var notes = SessionFile.Restore(again, new SessionData("plan", "arm", null, null, null, [], [saved]),
                                        (k, sw) => InPlaceWrites.ReadFromFile(Path.Combine(sw.PatchFolder, sw.Patch), k).Pose);
        Assert.Empty(notes);
        Assert.True(new InPlaceWrites().Routes(again, EditWorld.Ref), "after a restart Revert takes the patch route for a write into a plugin");
        var ex = Record.Exception(() => new InPlaceWrites().Revert(again, EditWorld.Ref));
        Assert.Equal(InPlaceWrites.EarlierSession(EditWorld.Ref, new InPlaceMark(EditWorld.Edit, _w.EditPath, done.BackupPath)), ex?.Message);
        Assert.Contains(done.BackupPath!, ex!.Message);
        Assert.Equal(h1, Sha(_w.EditPath));
    }

    [Fact]
    public async Task An_older_write_is_refused_while_a_newer_one_into_the_same_plugin_stands()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        s.Stage(EditWorld.Ref3, At(EditWorld.Pos3, 20f));
        await Write(w, s, ledger);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        await Write(w, s, ledger);
        var h2 = Sha(_w.EditPath);
        // Ref3 was written only by the first write, which a later write into EditMe.esp follows
        var ex = Record.Exception(() => ledger.Revert(s, EditWorld.Ref3));
        Assert.IsType<InvalidOperationException>(ex);
        Assert.Contains("revert the later write first", ex.Message);
        Assert.Equal(h2, Sha(_w.EditPath));
        Placed(s, EditWorld.Ref3, At(EditWorld.Pos3, 20f));
    }

    [Fact]
    public async Task An_object_written_into_a_plugin_then_to_a_new_patch_no_longer_points_at_the_write_into_the_plugin()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        var a = At(EditWorld.Pos, 90f);
        s.Stage(EditWorld.Ref, a);
        await Write(w, s, ledger);
        var h1 = Sha(_w.EditPath);
        // the same object, then written to a new patch
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 99f));
        var ex = await Record.ExceptionAsync(() => w.CommitAsync(s.Net(), "SwAePatch", dryRun: false));
        Assert.Null(ex);
        s.MarkWritten("SwAePatch.esp");
        Assert.False(ledger.Routes(s, EditWorld.Ref), "Revert of an object written to a new patch went to the write into the plugin");
        Assert.Equal(h1, Sha(_w.EditPath));
        // its patch override removed: the object points at the write into the plugin again, drawn where the plugin places it
        var folder = Recheck.PatchFolder(Target().PatchRoot, "SwAePatch.esp");
        await w.RevertWrittenAsync(EditWorld.Ref, folder);
        s.ForgetWritten(EditWorld.Ref);
        ledger.Remark(s, EditWorld.Ref);
        Placed(s, EditWorld.Ref, a);
        Assert.True(ledger.Routes(s, EditWorld.Ref));
        Assert.Equal(h1, Sha(_w.EditPath));
        ledger.Revert(s, EditWorld.Ref);
        Assert.Equal(h0, Sha(_w.EditPath));
    }

    // ---- round 3: what is recorded is what was written ----

    /// <summary>The scene, the Edits list and the plugin's file agree: each object's drawn place is where the file places
    /// it, it is listed as written into the plugin, and nothing of it is still staged.</summary>
    void Agree(EditSession s, params FormKey[] keys)
    {
        foreach (var k in keys)
        {
            var (pose, _) = InPlaceWrites.ReadFromFile(_w.EditPath, k);
            Placed(s, k, pose!.Value);
            Assert.True(s.Written.ContainsKey(k) && s.InPlaceOf(k) is not null, $"{k} is in the file as written but the Edits list does not show it written into {EditWorld.Edit}");
            Assert.DoesNotContain(s.Pending, e => e.Ref == k);
            Assert.Contains(k, s.Edited());
        }
    }

    /// <summary>The window's write route (<see cref="InPlaceWrites.WriteAsync"/>) with <paramref name="during"/> run while
    /// the plugin is being written, as a click during the seconds a write takes.</summary>
    async Task<PluginEditWrite?> WriteWith(PatchWriter w, EditSession s, InPlaceWrites ledger, Action during)
    {
        var (_, done) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: _ => during());
        });
        return done;
    }

    // ---- round 6: the record of a write under way lives beside its backup ----

    string Roots => Path.Combine(_w.Instance, ExistingPlugin.BackupFolder);
    IReadOnlyList<string> SaidAtOpen() => WriteRecord.Said([Roots]);
    string RecordPath => WriteRecord.PathFor(Path.Combine(Roots, "EditMod"), EditWorld.Edit);

    [Fact]
    public async Task A_write_whose_record_cannot_be_written_is_refused_before_any_byte_changes()
    {
        var before = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var staged = s.Pending.ToList();
        bool wrote = false;
        // the record's place cannot take a file (a folder holds its name), after the backup was made
        Directory.CreateDirectory(RecordPath);
        var ex = await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: _ => wrote = true);
        }));
        Assert.StartsWith($"The record of the write into {EditWorld.Edit} could not be written to {RecordPath} (", ex?.Message);
        Assert.EndsWith("so the write was not started and nothing was written; make sure that folder can be written to, then try again.", ex?.Message);
        Assert.False(wrote, "the write went on after its record could not be written");
        Assert.Equal(before, Sha(_w.EditPath));
        Assert.False(Directory.EnumerateFiles(Roots, "*", SearchOption.AllDirectories).Any(), "a refused write left a backup or a record");
        Assert.Equal(staged, s.Pending);
        Assert.Null(s.WriteRunning);
    }

    [Fact]
    public async Task A_write_from_the_open_bar_with_no_work_folder_has_its_record_beside_the_backup_while_it_runs()
    {
        // the Open bar with no Work Folder: no session file is kept (no save is given); the Output Folder is the instance's
        // mods folder (a target with no Output Folder at all refuses every write, so it cannot reach a plugin)
        var target = new WriteTarget(_w.Instance, "SW-AllowEdit", _w.DataDir, _w.Mods);
        await using var w = PatchWriter.OpenInProcess(target, Path.Combine(_w.Root, "hcdata-bare"), TestCorpus.Path, _ => { });
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        WriteRecordData? seen = null;
        string? seenBackup = null;
        var (_, done) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: x =>
                {
                    seenBackup = x.BackupPath;
                    seen = File.Exists(RecordPath) ? System.Text.Json.JsonSerializer.Deserialize<WriteRecordData>(File.ReadAllText(RecordPath)) : null;
                });
        });
        Assert.NotNull(done);
        Assert.True(seen is not null, "no record stood beside the backup before the plugin's first byte changed");
        Assert.Equal(_w.EditPath, seen!.PluginPath);
        Assert.Equal(h0, seen.HashBefore);
        Assert.Equal(seenBackup, seen.Backup);
        Assert.Equal(Path.GetDirectoryName(seenBackup), Path.GetDirectoryName(RecordPath));
        Assert.Equal(new[] { EditWorld.Ref.ToString() }, seen.Refs);
        // recorded in the session: the record is gone, and the next scene says nothing
        Assert.False(File.Exists(RecordPath), "the record of a write recorded in the session was left");
        Assert.Empty(SaidAtOpen());
        // and Revert of it leaves none either
        ledger.Revert(s, EditWorld.Ref);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public async Task A_throw_while_recording_the_write_then_a_dry_run_then_a_restart_still_says_the_write()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        PluginEditWrite? noted = null;
        bool armed = false;
        // a view handler fails while the finished write is being marked (the plugin already holds the new bytes)
        s.Replacing += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
        var failed = await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: x => { noted = x; armed = true; });
        }));
        armed = false;
        // one plain sentence: the plugin WAS written, what could not be shown, and how to undo it by hand (Revert cannot)
        Assert.Equal(InPlaceWrites.NotShown(noted!, "a view handler failed"), failed?.Message);
        Assert.StartsWith($"{EditWorld.Edit} was written, but SkyWright could not show that write (a view handler failed)", failed!.Message);
        Assert.Contains($"copy {noted!.BackupPath} over {_w.EditPath}, then delete {RecordPath}.", failed.Message);
        Assert.DoesNotContain('\n', failed.Message);
        Assert.NotEqual(h0, Sha(_w.EditPath));
        // the modder's next step: a dry run of the edits still staged (said or refused, it holds the staged edits and
        // releases them), then SkyWright closes
        await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: true);
        }));
        Assert.Null(s.WriteRunning);
        // the restart: the scene that opens says the write and its backup, and says it again until it is dealt with
        foreach (var round in new[] { 1, 2 })
        {
            var said = Assert.Single(SaidAtOpen());
            // what is known, never why it stands: SkyWright did not stop here, the recording failed while it ran on
            Assert.StartsWith($"A record of a write into {EditWorld.Edit} at {noted!.At:yyyy-MM-dd HH:mm:ss} stands at {RecordPath}, and {EditWorld.Edit} is no longer as it was before that write: ", said);
            Assert.DoesNotContain("stopped", said);
            Assert.DoesNotContain("did not finish", said);
            Assert.Contains($"copy {noted!.BackupPath} over {_w.EditPath}", said);
            Assert.Contains($"delete {RecordPath}", said);
        }
        // a new real write into that plugin is refused while it stands, with the plugin untouched
        var now = Sha(_w.EditPath);
        bool wrote = false;
        var refused = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { wrote = true; return Task.FromResult("wrote"); }));
        Assert.False(wrote, "a write ran while the record of an unfinished one stood");
        Assert.StartsWith($"A record of a write into {EditWorld.Edit} at ", refused?.Message);
        Assert.Contains($"{EditWorld.Edit} is no longer as it was before that write, so this write was not started: ", refused!.Message);
        Assert.DoesNotContain("did not finish", refused.Message);
        Assert.Equal(now, Sha(_w.EditPath));
        // the modder keeps the plugin and deletes the record: nothing more is said
        File.Delete(RecordPath);
        Assert.Empty(SaidAtOpen());
    }

    [Fact]
    public async Task A_stop_between_the_backup_and_the_write_is_said_at_the_next_open_as_nothing_written()
    {
        var h0 = Sha(_w.EditPath);
        // a stop once the backup and the record are made and before the writer changes a byte: the write ends with its
        // record left and never recorded in a session, as the next start finds it (the record is no longer held then)
        var (_, done) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => Task.FromResult("changed nothing"));
        Assert.True(File.Exists(RecordPath), "no record stood once the backup was made");
        var said = Assert.Single(SaidAtOpen());
        Assert.Contains($"{EditWorld.Edit} is byte for byte as it was before that write, so {EditWorld.Edit} holds nothing of that write and its 1 object(s) are as they were before it; the record was removed.", said);
        Assert.DoesNotContain("stopped", said);
        Assert.False(File.Exists(RecordPath), "the record of a write that changed nothing was kept after it was said");
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.NotNull(done);
    }

    [Fact]
    public async Task A_stop_after_the_plugin_changed_is_said_at_the_next_open_with_its_backup_until_dealt_with()
    {
        PluginEditWrite? noted = null;
        // a stop after the writer changed the plugin, before anything recorded the write (the record left, no longer held)
        await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ =>
        {
            File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]);
            return Task.FromResult("wrote");
        }, beforeWrite: x => noted = x);
        var first = Assert.Single(SaidAtOpen());
        Assert.Contains($"copy {noted!.BackupPath} over {_w.EditPath}", first);
        Assert.Equal(first, Assert.Single(SaidAtOpen()));      // said again: it stays until the modder deals with it
        Assert.True(File.Exists(RecordPath));
    }

    // ---- round 7, item 5: the sentence when recording a write fails follows what the session holds ----

    [Fact]
    public async Task A_view_failing_after_a_write_was_marked_says_revert_undoes_it_and_revert_does()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        bool armed = false;
        PluginEditWrite? noted = null;
        // the last view handler fails once the write is marked (the marks are set and the write is on its stack)
        s.WrittenChanged += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
        var failed = await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Edit, net => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]); return Task.FromResult("wrote"); }, beforeWrite: x => { noted = x; armed = true; })));
        armed = false;
        Assert.Equal(InPlaceWrites.ShownNotDrawn(noted!, "a view handler failed"), failed?.Message);
        Assert.DoesNotContain("Revert cannot", failed!.Message);
        // and it is true: Revert reaches the write and undoes it
        Assert.StartsWith($"Returned {EditWorld.Edit} to its backup from ", ledger.Revert(s, EditWorld.Ref));
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public async Task A_failed_write_left_changed_keeps_its_own_sentence_when_it_cannot_be_recorded_either()
    {
        foreach (var marked in new[] { true, false })
        {
            var s = Scene();
            var ledger = new InPlaceWrites();
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
            bool armed = false;
            PluginEditWrite? noted = null;
            // a view handler fails while the failed write is being recorded: after its marks, or before them
            if (marked) s.WrittenChanged += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
            else s.Replacing += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
            var plugin = _w.Path_("LaterMod", EditWorld.Later);
            var ex = await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Later, net => ExistingPlugin.WriteAsync(Target(), EditWorld.Later, OnNoBackups(), false, [EditWorld.Ref],
                _ => { File.WriteAllBytes(plugin, [.. File.ReadAllBytes(plugin), 7]); throw new IOException("the writer failed"); }, beforeWrite: x => { noted = x; armed = true; })));
            armed = false;
            var own = ExistingPlugin.LeftChangedNoBackup(EditWorld.Later, "the writer failed");
            if (marked) Assert.Equal(own, ex?.Message);
            else
            {
                Assert.Equal(InPlaceWrites.LeftChangedNotShown(own, noted!, "a view handler failed"), ex?.Message);
                Assert.StartsWith(own.TrimEnd('.'), ex!.Message);
                Assert.DoesNotContain($"{EditWorld.Later} was written", ex.Message);
            }
            File.Delete(WriteRecord.PathFor(Path.Combine(Roots, "LaterMod"), EditWorld.Later));
        }
    }

    [Fact]
    public async Task A_failed_write_whose_put_back_failed_and_that_cannot_be_recorded_never_offers_revert()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        bool armed = false;
        s.Replacing += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
        FileStream? held = null;
        try
        {
            // the writer changes the plugin, another program then holds it readable but not writable, and the writer fails:
            // the put-back fails while the plugin's bytes can still be read (the sentence that would offer Revert)
            var ex = await Record.ExceptionAsync(() => ledger.WriteAsync(s, EditWorld.Edit, net => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
                _ => { Append(_); held = new FileStream(_w.EditPath, FileMode.Open, FileAccess.Read, FileShare.Read); throw new IOException("the writer failed"); },
                beforeWrite: _ => armed = true)));
            armed = false;
            Assert.NotNull(ex);
            Assert.Contains("stays changed", ex!.Message);
            Assert.Contains("Revert cannot reach it", ex.Message);
            Assert.False(ex.Message.Contains("press Revert", StringComparison.Ordinal), $"the sentence offers Revert and says Revert cannot reach it: {ex.Message}");
            Assert.Contains($" over {_w.EditPath} yourself", ex.Message);
        }
        finally { held?.Dispose(); }
    }

    // ---- round 7, item 4: a write under way holds its record ----

    [Fact]
    public async Task A_record_held_by_a_running_write_is_neither_judged_nor_removed_by_a_scene_that_opens_meanwhile()
    {
        var h0 = Sha(_w.EditPath);
        var stuck = new TaskCompletionSource<string>();
        // a write between its record and the writer's swap: the plugin is still as before
        var running = ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => stuck.Task);
        Assert.Equal(h0, Sha(_w.EditPath));
        // another SkyWright opens a scene now: it cannot take the record for a write that changed nothing
        var said = Assert.Single(SaidAtOpen());
        Assert.True(File.Exists(RecordPath), $"a scene that opened during a write removed that write's record: {said}");
        Assert.StartsWith($"A record of a write into {EditWorld.Edit} at ", said);
        Assert.Contains("is held open by a running program", said);
        Assert.DoesNotContain("changed nothing", said);
        // and a write into that plugin from it is not started
        var other = WriteRecord.Standing(Path.GetDirectoryName(RecordPath)!, EditWorld.Edit);
        Assert.Contains("is held open by a running program", other);
        Assert.EndsWith($"so this write into {EditWorld.Edit} was not started; wait for that write to end, then try again.", other);
        // the write ends: its record is no longer held, and is judged as usual
        stuck.SetResult("changed nothing");
        await running;
        Assert.Contains($"so {EditWorld.Edit} holds nothing of that write", Assert.Single(SaidAtOpen()));
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public void Opening_another_result_set_during_a_write_says_the_write_is_running()
    {
        var s = Scene();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        Assert.Equal("opening another bundle would drop 1 staged edit(s); write or undo them first.", Workbench.Program.OpenBundleRefusal(s));
        using (s.HoldStaging(EditWorld.Edit))
            Assert.Equal(EditSession.WhileWriting(EditWorld.Edit), Workbench.Program.OpenBundleRefusal(s));
        Assert.Null(Workbench.Program.OpenBundleRefusal(Scene()));
    }

    [Fact]
    public void A_session_file_that_cannot_be_written_leaves_no_half_written_temporary_file()
    {
        var path = Path.Combine(_w.Root, "sessions", "plan-arm.json");
        Directory.CreateDirectory(path);   // the move onto the session file fails: a folder holds its name
        var ex = Record.Exception(() => SessionFile.Write(path, new SessionData("plan", "arm", null, null, null, [], [])));
        Assert.True(ex is IOException or UnauthorizedAccessException, $"the write did not fail as the test needs: {ex}");
        Assert.False(File.Exists(path + ".tmp"), "a failed session save left its temporary file behind");
    }

    [Fact]
    public async Task A_second_write_while_one_runs_is_refused_as_not_started()
    {
        var s = Scene();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        using (s.HoldStaging("SwAePatch.esp"))
        {
            bool wrote = false;
            var ex = await Record.ExceptionAsync(() => new InPlaceWrites().WriteAsync(s, EditWorld.Edit, net => { wrote = true; return Task.FromResult(("", (PluginEditWrite?)null)); }));
            Assert.Equal(ExistingPlugin.Busy("SwAePatch.esp"), ex?.Message);
            Assert.False(wrote);
            Assert.Equal(ExistingPlugin.Busy("SwAePatch.esp"), Record.Exception(() => s.HoldStaging("WbWire.esp"))?.Message);
        }
    }

    [Fact]
    public async Task An_undo_pressed_during_a_write_changes_nothing_and_the_scene_the_list_and_the_file_agree()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        s.Stage(EditWorld.Ref3, At(EditWorld.Pos3, 20f));
        string? said = null;
        s.Undone += x => said = x;
        PendingEdit? undone = null;
        var done = await WriteWith(w, s, ledger, () => undone = s.Undo());
        Assert.NotNull(done);
        Assert.Null(undone);
        Assert.Equal(EditSession.WhileWriting(EditWorld.Edit), said);
        // both went into the file, and both are shown written there
        Assert.Equal(new[] { EditWorld.Ref, EditWorld.Ref3 }, done!.Refs);
        Agree(s, EditWorld.Ref, EditWorld.Ref3);
        Placed(s, EditWorld.Ref3, At(EditWorld.Pos3, 20f));
        Assert.Null(s.WriteRunning);
    }

    [Fact]
    public async Task A_move_staged_during_a_write_is_refused_and_the_scene_the_list_and_the_file_agree()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        Exception? refused = null;
        var done = await WriteWith(w, s, ledger, () => refused = Record.Exception(() => s.Stage(EditWorld.Ref, At(EditWorld.Pos, 120f))));
        Assert.NotNull(done);
        Assert.Equal(EditSession.WhileWriting(EditWorld.Edit), refused?.Message);
        Agree(s, EditWorld.Ref);
        Placed(s, EditWorld.Ref, At(EditWorld.Pos, 90f));
        // the hold ends with the write: a move is staged again as usual
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 120f));
        Placed(s, EditWorld.Ref, At(EditWorld.Pos, 120f));
    }

    [Fact]
    public async Task An_undo_during_a_write_to_a_new_patch_changes_nothing_and_what_was_written_is_marked()
    {
        var s = Scene();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        s.Stage(EditWorld.Ref3, At(EditWorld.Pos3, 20f));
        // the window's patch route: the staged edits held from the start of the write to their marking
        using (s.HoldStaging("SwAePatch.esp"))
        {
            var staged = s.Pending.ToList();
            var net = s.Net();
            Assert.Null(s.Undo());
            Assert.Throws<InvalidOperationException>(() => s.Revert(EditWorld.Ref3));
            Assert.Null(await Record.ExceptionAsync(() => w.CommitAsync(net, "SwAePatch", dryRun: false)));
            s.MarkWritten("SwAePatch.esp", null, net, staged);
        }
        var file = Path.Combine(Recheck.PatchFolder(Target().PatchRoot, "SwAePatch.esp"), "SwAePatch.esp");
        foreach (var k in new[] { EditWorld.Ref, EditWorld.Ref3 })
        {
            Placed(s, k, InPlaceWrites.ReadFromFile(file, k).Pose!.Value);
            Assert.Equal("SwAePatch.esp", s.Written[k].Patch);
        }
        Assert.Empty(s.Pending);
    }

    // ---- round 6, item 5: closing the window during a write ----

    [Fact]
    public async Task A_close_while_no_write_runs_closes_without_asking_and_one_during_a_write_asks_with_wait_as_the_answer_by_default()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win();
        var c = win.Closer(ledger, s);
        Assert.False(Ask(c), "a close while nothing runs was cancelled");
        Assert.Empty(win.Asked);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var release = new TaskCompletionSource<string>();
        var route = RouteInto(c, s, ledger, _ => release.Task);
        await Noted(c);
        Assert.True(Ask(c), "a close during a write was not held");
        Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit), Assert.Single(win.Asked));
        Assert.Equal(0, win.Closes);
        release.SetResult("changed nothing");
        await route;
        Assert.Equal(1, win.Closes);
    }

    [Fact]
    public async Task A_close_forced_before_the_first_byte_stops_the_write_and_leaves_no_backup_and_no_record()
    {
        var h0 = Sha(_w.EditPath);
        bool wrote = false;
        PluginEditWrite? noted = null;
        // the host's note of the write throws once the modder chose Abort and force close
        var ex = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { wrote = true; return Task.FromResult("wrote"); },
            beforeWrite: x => { noted = x; throw new InvalidOperationException(ExistingPlugin.AbortedBeforeWrite(x.Plugin)); }));
        Assert.Equal(ExistingPlugin.AbortedBeforeWrite(EditWorld.Edit), ex?.Message);
        Assert.False(wrote, "the writer ran after the close was forced");
        var (said, back) = ExistingPlugin.ForceEnd(noted, ended: true);
        Assert.True(back, said);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.Empty(Directory.EnumerateFiles(Roots, "*", SearchOption.AllDirectories));
        Assert.Empty(SaidAtOpen());
    }

    [Fact]
    public async Task A_close_forced_after_the_plugin_changed_puts_it_back_from_its_backup_and_removes_the_record()
    {
        var h0 = Sha(_w.EditPath);
        var (_, done) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref],
            _ => { File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]); return Task.FromResult("wrote"); });
        Assert.NotEqual(h0, Sha(_w.EditPath));
        var (said, back) = ExistingPlugin.ForceEnd(done, ended: true);
        Assert.True(back, said);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.False(File.Exists(RecordPath), "the record of a write put back by a forced close was kept");
        Assert.True(File.Exists(done!.BackupPath), "the backup was removed");
        Assert.Empty(SaidAtOpen());
    }

    [Fact]
    public async Task A_close_forced_while_the_write_never_returns_puts_the_plugin_back_and_keeps_the_record_for_the_next_start()
    {
        var h0 = Sha(_w.EditPath);
        var never = new TaskCompletionSource<string>();
        PluginEditWrite? noted = null;
        var running = ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ =>
        {
            File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]);
            return never.Task;   // stuck inside the writer
        }, beforeWrite: x => noted = x);
        Assert.False(running.IsCompleted);
        var (said, back) = ExistingPlugin.ForceEnd(noted, ended: false);
        Assert.True(back, said);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.True(File.Exists(RecordPath), "the record of a write that had not ended was removed");
        Assert.Contains("had not ended", said);
        // while the stuck writer runs, its record is held: a scene that opens leaves it alone
        Assert.Contains("is held open by a running program", Assert.Single(SaidAtOpen()));
        Assert.True(File.Exists(RecordPath));
        // once the writer has gone (here: it returns; at a real close, the process ends), the next start finds the plugin
        // as it was before: says so once and removes the record
        never.SetResult("wrote");
        await Record.ExceptionAsync(() => running);
        Assert.Contains($"so {EditWorld.Edit} holds nothing of that write", Assert.Single(SaidAtOpen()));
        Assert.False(File.Exists(RecordPath));

        // with Auto backups off there is nothing to put back: the record stays and the next start says what to do
        var stuck = new TaskCompletionSource<string>();
        PluginEditWrite? bare = null;
        var running2 = ExistingPlugin.WriteAsync(Target(), EditWorld.Later, OnNoBackups(), false, [EditWorld.Ref2], _ =>
        {
            File.WriteAllBytes(_w.Path_("LaterMod", EditWorld.Later), [.. File.ReadAllBytes(_w.Path_("LaterMod", EditWorld.Later)), 7]);
            return stuck.Task;
        }, beforeWrite: x => bare = x);
        var (said2, back2) = ExistingPlugin.ForceEnd(bare, ended: false);
        Assert.False(back2, said2);
        stuck.SetResult("wrote");
        await Record.ExceptionAsync(() => running2);
        Assert.Contains("restore it from your mod manager", Assert.Single(SaidAtOpen()));
    }

    static EditingSettings OnNoBackups() => new(AllowEditing: true, AutoBackups: false);

    // ---- round 7, item 2: the record's sentences say what is known ----

    [Fact]
    public void Every_record_sentence_says_what_is_known_and_never_that_a_write_did_not_finish()
    {
        var dir = Path.Combine(Roots, "EditMod");
        var w = new PluginEditWrite(EditWorld.Edit, Path.Combine(_w.Root, "gone", EditWorld.Edit), Path.Combine(dir, "EditMe.esp.backup.x"), "0", "",
                                    new DateTime(2026, 12, 1, 9, 0, 0), [EditWorld.Ref], RecordPath);
        var all = new List<string>();
        // the plugin it names is not there: whether it is as before is not known, and the sentence says so
        WriteRecord.Begin(RecordPath, w).Dispose();
        var gone = Assert.Single(SaidAtOpen());
        Assert.StartsWith($"A record of a write into {EditWorld.Edit} at 2026-12-01 09:00:00 stands at {RecordPath}, and {EditWorld.Edit} could not be read to compare it with before that write (", gone);
        all.Add(gone);
        all.Add(WriteRecord.Standing(dir, EditWorld.Edit)!);
        // a record that cannot be removed: the write is done, the modder deletes it
        using (new FileStream(RecordPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var left = WriteRecord.End(w);
            Assert.StartsWith($"The record {RecordPath} of that write could not be removed (", left);
            Assert.EndsWith($"; the write itself is done, so delete {RecordPath} yourself, or every scene that opens will name it.", left);
            all.Add(left!);
        }
        // a record that cannot be read
        File.WriteAllText(RecordPath, "not a record");
        var unread = Assert.Single(SaidAtOpen());
        Assert.StartsWith($"A record of a write into a plugin is at {RecordPath} but could not be read (", unread);
        all.Add(unread);
        all.Add(WriteRecord.Standing(dir, EditWorld.Edit)!);
        foreach (var s in all)
            foreach (var never in new[] { "did not finish", "did not complete", "not complete", "stopped" })
                Assert.False(s.Contains(never, StringComparison.OrdinalIgnoreCase), $"a record's sentence says \"{never}\": {s}");
    }

    // ---- round 7, item 7: the forced close's own sentences are true; a second close request starts nothing ----

    [Fact]
    public async Task The_close_prompt_and_the_forced_close_say_only_what_abort_can_do_and_did()
    {
        // the prompt: with Auto backups off it promises no put-back; during a patch write it names no plugin of the modder's
        var win = new Win();
        var bare = win.Closer(new InPlaceWrites(), Scene());
        bare.Begin(null, EditWorld.Edit, dryRun: false, backups: false);
        Ask(bare);
        var asked = Assert.Single(win.Asked);
        Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit, ExistingPlugin.Underway.NoBackup), asked);
        Assert.DoesNotContain("back from its backup", asked);
        Assert.Contains("SkyWright cannot put it back", asked);
        var win2 = new Win();
        var patch = win2.Closer(new InPlaceWrites(), Scene());
        using (patch.BeginPatch(null, "SwAePatch.esp")) Ask(patch);
        asked = Assert.Single(win2.Asked);
        Assert.Equal(ExistingPlugin.CloseDuringWrite("SwAePatch.esp", ExistingPlugin.Underway.Patch), asked);
        Assert.DoesNotContain("back from its backup", asked);

        // a write that ended and was recorded with Auto backups off: the whole write is there, and its record is gone
        var plugin = _w.Path_("LaterMod", EditWorld.Later);
        var (_, done) = await ExistingPlugin.WriteAsync(Target(), EditWorld.Later, OnNoBackups(), false, [EditWorld.Ref2],
            _ => { File.WriteAllBytes(plugin, [.. File.ReadAllBytes(plugin), 7]); return Task.FromResult("wrote"); });
        Assert.Null(WriteRecord.End(done!));   // as the session's recording does
        var (said, back) = ExistingPlugin.ForceEnd(done, ended: true, recorded: true);
        Assert.False(back, said);
        Assert.StartsWith($"{EditWorld.Later} keeps the whole write, which had ended and been recorded before it could be aborted", said);
        Assert.DoesNotContain("part of", said);
        Assert.DoesNotContain("stays", said);

        // a write whose writer had not changed the plugin at the limit: nothing was put back, and the sentence says so
        var h0 = Sha(_w.EditPath);
        var stuck = new TaskCompletionSource<string>();
        PluginEditWrite? noted = null;
        var running = ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => stuck.Task, beforeWrite: x => noted = x);
        var (said2, back2) = ExistingPlugin.ForceEnd(noted, ended: false);
        Assert.True(back2, said2);
        Assert.Equal($"{EditWorld.Edit} had not been changed when the write was aborted (it had not ended after 15 s), so nothing was put back; its record {RecordPath} stays and the next scene checks {EditWorld.Edit} again.", said2);
        Assert.Equal(h0, Sha(_w.EditPath));
        stuck.SetResult("changed nothing");
        await running;
    }

    // ---- round 8: the close decision is one owner (WriteCloser), driven through the host's own routes and window side ----

    /// <summary>The window as the closer sees it: <see cref="WorkbenchHost.ClosingWindow"/>, the host's own side, with
    /// only the dialog, the banner, the log and the window's Close stood in for.</summary>
    sealed class Win
    {
        public readonly List<string> Asked = [], Banners = [], Said = [];
        public int Closes, Saves;
        public Func<string, bool> Answer = _ => false;   // Wait, the dialog's default
        public bool KeepOpen;                             // another Closing handler keeps the window open
        public bool CancelAfter;                          // the dispatcher shuts down: AfterEvent is cancelled
        public bool Refuse;                               // the window's Close throws
        int _inClosing;                                   // the window's Closing event is on the stack (nested requests count)
        readonly List<TaskCompletionSource> _after = [];
        public WriteCloser Closer(InPlaceWrites ledger, EditSession s, TimeSpan? limit = null)
        {
            // the host's own construction (MakeCloser), with no scan running unless a test gives one
            var c = WorkbenchHost.MakeCloser(ledger, () => s, () => { Saves++; return true; }, q => { Asked.Add(q); return Answer(q); },
                Banners.Add, Said.Add, () =>
                {
                    // as WPF's Window.Close: refused while the window is inside its Closing event
                    if (Refuse) throw new InvalidOperationException("the window refused to close");
                    if (Volatile.Read(ref _inClosing) > 0) throw new InvalidOperationException("Cannot set Visibility to Visible or call Show, ShowDialog, Close, or WindowInteropHelper.EnsureHandle while a Window is closing.");
                    Closes++; return !KeepOpen;
                }, AfterEvent, () => null, () => throw new InvalidOperationException("the scan's question was asked with no scan running"),
                () => Task.FromResult("no scan")) ;
            c.Limit = limit ?? TimeSpan.FromSeconds(15);
            Of.AddOrUpdate(c, this);
            return c;
        }
        Task AfterEvent()
        {
            lock (_after)
            {
                if (CancelAfter) return Task.FromCanceled(new CancellationToken(true));
                if (Volatile.Read(ref _inClosing) == 0) return Task.CompletedTask;
                var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _after.Add(t);
                return t.Task;
            }
        }
        /// <summary>A close request, as the window's Closing event runs it: the closer decides inside the event; what it
        /// posted for after the event runs once the event has returned.</summary>
        public bool Request(WriteCloser c)
        {
            Interlocked.Increment(ref _inClosing);
            try { return c.Closing(); }
            finally
            {
                if (Interlocked.Decrement(ref _inClosing) == 0)
                    lock (_after) { foreach (var t in _after) t.SetResult(); _after.Clear(); }
            }
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WriteCloser, Win> Of = new();

    /// <summary>A close request to <paramref name="c"/>'s window, through the host's own Closing handler.</summary>
    static bool Ask(WriteCloser c) => Of.TryGetValue(c, out var w) ? w.Request(c) : c.Closing();

    [Fact]
    public void With_no_scene_the_deferred_scan_question_closes_when_the_scan_had_ended_keeps_on_keep_and_stops_on_stop()
    {
        int closes = 0;
        Assert.False(Shell.StopAfterAsk(Shell.ScanClose(false, () => throw new InvalidOperationException("asked with no scan")), () => closes++));
        Assert.True(closes == 1, "the window stayed open with no question after the scan had ended");
        Assert.False(Shell.StopAfterAsk(Shell.ScanClose(true, () => false), () => closes++));
        Assert.True(Shell.StopAfterAsk(Shell.ScanClose(true, () => true), () => closes++));
        Assert.Equal(1, closes);
    }

    [Fact]
    public void The_hosts_closing_handler_leaves_a_close_alone_unless_its_scene_is_current_and_cancels_only_when_told()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win();
        var c = win.Closer(ledger, s);
        using var patch = c.BeginPatch(null, "SwAePatch.esp");   // a write runs: the closer holds the close (Wait)
        var e = new System.ComponentModel.CancelEventArgs();
        WorkbenchHost.HandleClosing(c, current: false, e);
        Assert.False(e.Cancel, "a scene that is not the current one cancelled the close");
        Assert.Empty(win.Asked);
        WorkbenchHost.HandleClosing(c, current: true, e);
        Assert.True(e.Cancel, "the current scene's closer held the close but the handler let it go");
        Assert.Single(win.Asked);
        var idle = new Win().Closer(ledger, s);
        var e2 = new System.ComponentModel.CancelEventArgs();
        WorkbenchHost.HandleClosing(idle, current: true, e2);
        Assert.False(e2.Cancel, "a close with nothing running was cancelled");
        // the host's construction gives the closer the running scan as its second question
        int scanAsked = 0;
        var running = new TaskCompletionSource();
        var withScan = WorkbenchHost.MakeCloser(ledger, () => s, () => true, _ => false, _ => { }, _ => { }, () => true, () => Task.CompletedTask,
                                                () => running.Task, () => { scanAsked++; return false; }, () => Task.FromResult("stopped"));
        var e3 = new System.ComponentModel.CancelEventArgs();
        WorkbenchHost.HandleClosing(withScan, current: true, e3);
        Assert.True(scanAsked == 1 && e3.Cancel, $"the host's closer did not ask about the running scan (asked {scanAsked}, cancelled {e3.Cancel})");
    }

    /// <summary>The forced close has run to its end (a throw out of it is the window's, and the asserts after it judge that).</summary>
    static async Task Settled(WriteCloser c)
    {
        try { await c.Forcing!; } catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { }
    }

    TaskCompletionSource _atNote = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The write route has noted its write (backup and record made, the writer about to run).</summary>
    Task Noted(WriteCloser _) => _atNote.Task.WaitAsync(TimeSpan.FromSeconds(60));

    /// <summary>A write into EditMe.esp through the host's own route (<see cref="WorkbenchHost.WriteThroughCloser"/>) with
    /// <paramref name="writer"/> as the writer: <paramref name="gate"/> holds it before its backup; <paramref name="atNote"/>
    /// runs once it is noted (a close asked right then).</summary>
    Task<(string Said, PluginEditWrite? Done)> RouteInto(WriteCloser c, EditSession s, InPlaceWrites ledger, Func<string, Task<string>> writer,
        bool dryRun = false, EditingSettings? set = null, Task? gate = null, Action? atNote = null)
    {
        _atNote = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = set ?? On;
        return WorkbenchHost.WriteThroughCloser(c, ledger, s, EditWorld.Edit, dryRun, settings.AutoBackups, async (net, noted) =>
        {
            if (gate is not null) await gate;
            return await ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, settings, dryRun, [EditWorld.Ref], writer,
                beforeWrite: x => { noted(x); _atNote.TrySetResult(); atNote?.Invoke(); });
        });
    }

    Task<string> Append(string _) { File.WriteAllBytes(_w.EditPath, [.. File.ReadAllBytes(_w.EditPath), 7]); return Task.FromResult("wrote"); }

    [Fact]
    public async Task A_close_during_a_dry_run_or_after_a_write_ended_asks_nothing_and_acts_on_no_plugin()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win { Answer = _ => true };
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var (_, first) = await RouteInto(c, s, ledger, Append);
        Assert.NotNull(first);
        var h1 = Sha(_w.EditPath);
        // a finished write: nothing asked, the window closes, the write stays
        Assert.False(Ask(c), "a close after a finished write was held");
        Assert.Empty(win.Asked);
        // a dry run: it changes no file, so a close during it closes at once, unasked
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        var gate = new TaskCompletionSource();
        var dry = RouteInto(c, s, ledger, _ => Task.FromResult("dry"), dryRun: true, gate: gate.Task);
        Assert.Equal(EditWorld.Edit, s.WriteRunning);
        Assert.False(Ask(c), "a close during a dry run was held");
        Assert.Empty(win.Asked);
        gate.SetResult();
        await dry;
        Assert.Equal(h1, Sha(_w.EditPath));
        Assert.NotNull(s.InPlaceOf(EditWorld.Ref));
        Assert.Null(c.Forcing);
        // a write that has ended whose end the window has not taken yet: nothing asked either
        var late = c.Begin(null, EditWorld.Edit, dryRun: false);
        c.Track(late, Task.FromResult<(string, PluginEditWrite?)>(("wrote", null)));
        Assert.False(Ask(c), "a close after a write had ended was held");
        Assert.Empty(win.Asked);
    }

    [Fact]
    public async Task A_close_before_the_backup_is_waited_for_or_aborted_and_the_abort_writes_nothing()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        // Wait: the window closes once the write has ended, not before
        var win = new Win();
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var gate = new TaskCompletionSource();
        var route = RouteInto(c, s, ledger, Append, gate: gate.Task);
        Assert.True(Ask(c));
        Assert.Equal($"The window closes once the write into {EditWorld.Edit} has ended.", Assert.Single(win.Banners));
        Assert.Equal(0, win.Closes);
        gate.SetResult();
        await route;
        Assert.Equal(1, win.Closes);
        ledger.Revert(s, EditWorld.Ref);
        Assert.Equal(h0, Sha(_w.EditPath));

        // Abort: the write stops at its note, its backup and record are taken back, and the window closes
        var win2 = new Win { Answer = _ => true };
        var c2 = win2.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 91f));
        var gate2 = new TaskCompletionSource();
        var route2 = RouteInto(c2, s, ledger, Append, gate: gate2.Task);
        Assert.True(Ask(c2));
        gate2.SetResult();
        var ex = await Record.ExceptionAsync(() => route2);
        Assert.Equal(ExistingPlugin.AbortedBeforeWrite(EditWorld.Edit), ex?.Message);
        await Settled(c2);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.False(File.Exists(RecordPath));
        Assert.Equal(1, win2.Closes);
        Assert.StartsWith("forced close: ", Assert.Single(win2.Said));
        Assert.Empty(SaidAtOpen());
    }

    [Fact]
    public async Task A_close_inside_the_writer_waits_for_it_or_puts_the_plugin_back_and_takes_the_write_off_the_session()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        // Wait, asked once the write is noted: the window closes after the write was recorded and saved
        var win = new Win();
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var (_, done) = await RouteInto(c, s, ledger, Append, atNote: () => Assert.True(Ask(c)));
        Assert.NotNull(done);
        Assert.Equal(1, win.Closes);
        Assert.NotNull(ledger.Held(done!));
        ledger.Revert(s, EditWorld.Ref);
        Assert.Equal(h0, Sha(_w.EditPath));

        // Abort: the write ends within the limit and is recorded; then it is put back and taken off the session
        var win2 = new Win { Answer = _ => true };
        var c2 = win2.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 91f));
        var (_, done2) = await RouteInto(c2, s, ledger, Append, atNote: () => Assert.True(Ask(c2)));
        await Settled(c2);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.True(ledger.Held(done2!) is null, "a write a forced close put back is still on the session");
        Assert.Null(s.InPlaceOf(EditWorld.Ref));
        Assert.Equal(1, win2.Saves);
        Assert.Equal(1, win2.Closes);
        Assert.Empty(SaidAtOpen());

        // Abort of a write that fails after changing the plugin: its own failure path puts it back; nothing more to undo
        var win3 = new Win { Answer = _ => true };
        var c3 = win3.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 92f));
        var ex = await Record.ExceptionAsync(() => RouteInto(c3, s, ledger, p => { Append(p); throw new IOException("the disk is full"); },
                                                             atNote: () => Assert.True(Ask(c3))));
        Assert.NotNull(ex);
        await Settled(c3);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.Equal(1, win3.Closes);
        // the write had changed the plugin before its own failure path put it back: the sentence claims nothing about that
        Assert.Equal($"forced close: {EditWorld.Edit} is as it was before the aborted write.", Assert.Single(win3.Said));
        Assert.Empty(SaidAtOpen());
    }

    [Fact]
    public async Task A_forced_close_takes_a_write_it_put_back_off_the_session_even_when_the_writes_task_failed_after_recording_it()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        bool armed = false;
        // a view handler fails after the write was marked: the session holds the write, and the write's task fails
        s.WrittenChanged += () => { if (armed) throw new InvalidOperationException("a view handler failed"); };
        var win = new Win { Answer = _ => true };
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var ex = await Record.ExceptionAsync(() => RouteInto(c, s, ledger, Append, atNote: () => { armed = true; Assert.True(Ask(c)); }));
        armed = false;
        Assert.StartsWith($"{EditWorld.Edit} was written and Revert on one of its objects undoes that write", ex?.Message);
        await Settled(c);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.Null(s.InPlaceOf(EditWorld.Ref));
        Assert.True(win.Saves == 1, $"the session was not updated after the forced close put the write back: {string.Join(" | ", win.Said)}");
        Assert.Equal(1, win.Closes);
    }

    [Fact]
    public async Task A_close_forced_while_the_writer_runs_past_the_limit_puts_the_plugin_back_and_keeps_the_record()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win { Answer = _ => true };
        var c = win.Closer(ledger, s, TimeSpan.FromSeconds(1));
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var stuck = new TaskCompletionSource<string>();
        var route = RouteInto(c, s, ledger, p => { Append(p); return stuck.Task; });
        await Noted(c);
        Assert.True(Ask(c));
        await Settled(c);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.True(File.Exists(RecordPath), "the record of a write that had not ended was removed");
        Assert.Contains("had not ended", Assert.Single(win.Said));
        Assert.Equal(1, win.Closes);
        stuck.SetResult("wrote");
        await Record.ExceptionAsync(() => route);
    }

    [Fact]
    public async Task A_write_that_ends_while_the_close_question_is_open_is_put_back_on_abort_and_closes_at_once_on_wait()
    {
        await Task.Run(async () =>
        {
            var h0 = Sha(_w.EditPath);
            var s = Scene();
            var ledger = new InPlaceWrites();
            // Abort: the question promised to put the plugin back, so the write that ended meanwhile is put back
            var win = new Win();
            var c = win.Closer(ledger, s);
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
            var release = new TaskCompletionSource<string>();
            var route = RouteInto(c, s, ledger, p => { Append(p); return release.Task; });
            await Noted(c);
            win.Answer = _ => { release.SetResult("wrote"); Assert.True(route.Wait(TimeSpan.FromSeconds(60))); return true; };
            Assert.True(Ask(c));
            await Settled(c);
            var done = route.Result.Done!;
            Assert.True(h0 == Sha(_w.EditPath), $"the write that ended while the question was open was kept: {string.Join(" | ", win.Said)}");
            Assert.True(ledger.Held(done) is null, "the write put back is still on the session");
            Assert.DoesNotContain(win.Said, l => l.Contains("no write into a plugin was running", StringComparison.Ordinal));
            Assert.Equal($"forced close: {EditWorld.Edit} was put back from its backup {done.BackupPath}: the write into it ended while you were asked whether to close, and {EditWorld.Edit} is as it was before that write.",
                         Assert.Single(win.Said));
            Assert.Equal(1, win.Closes);
            Assert.Empty(SaidAtOpen());

            // Abort with Auto backups off: the question promised nothing, so the plugin keeps the write, and the log says so
            var winB = new Win();
            var cB = winB.Closer(ledger, s);
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 93f));
            var releaseB = new TaskCompletionSource<string>();
            var routeB = RouteInto(cB, s, ledger, p => { Append(p); return releaseB.Task; }, set: OnNoBackups());
            await Noted(cB);
            winB.Answer = _ => { releaseB.SetResult("wrote"); Assert.True(routeB.Wait(TimeSpan.FromSeconds(60))); return true; };
            Assert.True(Ask(cB));
            await Settled(cB);
            var kept = routeB.Result.Done!;
            Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit, ExistingPlugin.Underway.NoBackup), Assert.Single(winB.Asked));
            Assert.NotEqual(h0, Sha(_w.EditPath));
            Assert.NotNull(ledger.Held(kept));
            Assert.Equal($"forced close: {EditWorld.Edit} keeps the write into it, which ended while you were asked whether to close: no backup was made, because Auto backups is off, so it cannot be put back; to undo it, restore {EditWorld.Edit} from your mod manager (reinstall the mod).",
                         Assert.Single(winB.Said));
            Assert.Equal(1, winB.Closes);

            // Wait: the write it waited for has ended, so the window closes at once; a later write closes nothing
            var win2 = new Win();
            var c2 = win2.Closer(ledger, s);
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 91f));
            var release2 = new TaskCompletionSource<string>();
            var route2 = RouteInto(c2, s, ledger, p => { Append(p); return release2.Task; });
            await Noted(c2);
            win2.Answer = _ => { release2.SetResult("wrote"); Assert.True(route2.Wait(TimeSpan.FromSeconds(60))); return false; };
            Assert.False(Ask(c2), "Wait for a write that ended while it was asked kept the window open");
            Assert.Empty(win2.Banners);
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 92f));
            await RouteInto(c2, s, ledger, Append);
            Assert.Equal(0, win2.Closes);
        });
    }

    [Fact]
    public async Task Wait_during_a_patch_write_closes_the_window_when_that_write_ends_whether_it_succeeds_or_fails()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win();
        var c = win.Closer(ledger, s);
        // a successful patch write through the host's own route: Wait, then the window closes at its end
        var said = await WorkbenchHost.PatchThroughCloser(c, s, "SwAePatch.esp", dryRun: false, () =>
        {
            Assert.True(Ask(c));
            Assert.Equal(0, win.Closes);
            return Task.FromResult("wrote SwAePatch.esp");
        });
        Assert.Equal("wrote SwAePatch.esp", said);
        Assert.Equal($"The window closes once the write of the new patch SwAePatch.esp has ended.", Assert.Single(win.Banners));
        Assert.Equal(1, win.Closes);
        // a later write closes nothing more
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        await RouteInto(c, s, ledger, Append);
        await WorkbenchHost.PatchThroughCloser(c, s, "SwAePatch.esp", dryRun: false, () => Task.FromResult("wrote"));
        Assert.Equal(1, win.Closes);

        // a failed one
        var win2 = new Win();
        var c2 = win2.Closer(ledger, s);
        await Record.ExceptionAsync(() => WorkbenchHost.PatchThroughCloser<string>(c2, s, "SwAePatch.esp", dryRun: false, () =>
        {
            Assert.True(Ask(c2));
            throw new InvalidOperationException("refused");
        }));
        Assert.Equal(1, win2.Closes);

        // Abort during a patch write: no plugin of the modder's is put back, and the window closes
        var h = Sha(_w.EditPath);
        var win3 = new Win { Answer = _ => true };
        var c3 = win3.Closer(ledger, s);
        await WorkbenchHost.PatchThroughCloser(c3, s, "SwAePatch.esp", dryRun: false, () => { Assert.True(Ask(c3)); return Task.FromResult("wrote"); });
        await Settled(c3);
        Assert.Equal(h, Sha(_w.EditPath));
        Assert.Equal("forced close: " + WriteCloser.PatchAborted("SwAePatch.esp"), Assert.Single(win3.Said));
        Assert.Equal(1, win3.Closes);
    }

    [Fact]
    public async Task A_second_close_request_during_a_question_or_a_forced_close_asks_nothing_and_starts_nothing()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win();
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var release = new TaskCompletionSource<string>();
        var route = RouteInto(c, s, ledger, p => { Append(p); return release.Task; });
        await Noted(c);
        // a second request while the question is open: held, not asked again
        win.Answer = _ => { if (win.Asked.Count == 1) Assert.True(Ask(c)); return true; };
        Assert.True(Ask(c));
        Assert.Single(win.Asked);
        // a second request while the forced close waits for the write: held, nothing asked, no second forced close
        var forcing = c.Forcing;
        Assert.True(Ask(c));
        Assert.Same(forcing, c.Forcing);
        Assert.Single(win.Asked);
        release.SetResult("wrote");
        await route;
        await Settled(c);
        Assert.True(c.Forced);
        Assert.Equal(1, win.Closes);
    }

    // ---- round 8, step 4: a second kind of running thing with its own close question (a stand-in for a scan) ----

    /// <summary>A scan as the closer sees it: running until stopped or ended; its question's answer; its stop.</summary>
    sealed class Scan
    {
        public bool Running = true, StopAnswer;
        public int Asked, Stops;
        public readonly TaskCompletionSource<string> Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WriteCloser.Other For(WriteCloser c) => new(() => Running, () => { Asked++; return StopAnswer; }, () => { Stops++; return Stopped.Task; });
        public void End(WriteCloser c, string said = "the scan stopped") { Running = false; Stopped.TrySetResult(said); c.OtherEnded(); }
    }

    static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) await Task.Delay(50);
    }

    [Fact]
    public async Task A_scan_alone_is_asked_about_keep_keeps_the_window_and_stop_closes_it_once_the_scan_has_ended()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win();
        var c = win.Closer(ledger, s);
        var scan = new Scan();
        c.Second = scan.For(c);
        Assert.True(Ask(c), "Keep scanning closed the window");
        Assert.Equal(1, scan.Asked);
        Assert.Empty(win.Asked);
        scan.StopAnswer = true;
        Assert.True(Ask(c));
        Assert.Equal(1, scan.Stops);
        Assert.Equal("The window closes once the scan has stopped.", win.Banners[^1]);
        Assert.Equal(0, win.Closes);
        scan.End(c);
        await Until(() => win.Closes == 1);
        Assert.Equal(1, win.Closes);
        // Keep scanning when the scan ended while it was asked: the window stays open, as the button says
        var winE = new Win();
        var cE = winE.Closer(ledger, s);
        var scanE = new Scan();
        cE.Second = new WriteCloser.Other(() => scanE.Running, () => { scanE.Running = false; return false; }, () => Task.FromResult("stopped"));
        Assert.True(Ask(cE), "Keep scanning closed the window because the scan had ended while it was asked");
        Assert.Equal(0, winE.Closes);
        // no scan: closes unasked
        var win2 = new Win();
        var c2 = win2.Closer(ledger, s);
        c2.Second = new Scan { Running = false }.For(c2);
        Assert.False(Ask(c2));
    }

    [Fact]
    public async Task With_a_write_and_a_scan_running_the_write_is_asked_first_and_the_window_closes_only_when_both_have_ended()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        foreach (var writeEndsFirst in new[] { true, false })
        {
            var win = new Win();
            var c = win.Closer(ledger, s);
            var scan = new Scan { StopAnswer = true };
            var order = new List<string>();
            win.Answer = _ => { order.Add("write"); Assert.True(c.Busy, "the write's question was open but the closer was not busy"); return false; };
            c.Second = new WriteCloser.Other(() => scan.Running, () => { order.Add("scan"); return true; }, () => { scan.Stops++; return scan.Stopped.Task; });
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, writeEndsFirst ? 90f : 91f));
            var release = new TaskCompletionSource<string>();
            var route = RouteInto(c, s, ledger, _ => release.Task);
            await Noted(c);
            Assert.True(Ask(c));
            Assert.Equal(new[] { "write", "scan" }, order);
            Assert.Equal($"The window closes once the write into {EditWorld.Edit} has ended and the scan has stopped.", win.Banners[^1]);
            if (writeEndsFirst) { release.SetResult("changed nothing"); await route; Assert.Equal(0, win.Closes); scan.End(c); await Until(() => win.Closes == 1); }
            else { scan.End(c); await Task.Delay(200); Assert.Equal(0, win.Closes); release.SetResult("changed nothing"); await route; }
            Assert.Equal(1, win.Closes);
        }

        // Wait, then Keep scanning: the window stays open, and the write's end closes nothing
        var winK = new Win();
        var cK = winK.Closer(ledger, s);
        var scanK = new Scan();
        cK.Second = scanK.For(cK);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 92f));
        var releaseK = new TaskCompletionSource<string>();
        var routeK = RouteInto(cK, s, ledger, _ => releaseK.Task);
        await Noted(cK);
        Assert.True(Ask(cK));
        Assert.Equal(1, scanK.Asked);
        releaseK.SetResult("changed nothing");
        await routeK;
        Assert.Equal(0, winK.Closes);
        Assert.Equal(0, scanK.Stops);

        // Abort: after it nothing asks; the scan is stopped without a question, and the window closes
        var winA = new Win { Answer = _ => true };
        var cA = winA.Closer(ledger, s);
        var scanA = new Scan();
        cA.Second = new WriteCloser.Other(() => scanA.Running, () => { scanA.Asked++; return false; }, () => { scanA.Stops++; scanA.Running = false; return Task.FromResult("the scan stopped"); });
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 93f));
        var releaseA = new TaskCompletionSource<string>();
        var routeA = RouteInto(cA, s, ledger, _ => releaseA.Task);
        await Noted(cA);
        Assert.True(Ask(cA));
        Assert.True(cA.Busy, "a forced close was under way but the closer was not busy");
        releaseA.SetResult("changed nothing");
        await routeA;
        await Settled(cA);
        Assert.Equal(0, scanA.Asked);
        Assert.Equal(1, scanA.Stops);
        Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit) + " If a scan is still running, aborting also tells it and every check it started to stop.", Assert.Single(winA.Asked));
        Assert.Equal(1, winA.Closes);
        Assert.False(cA.Busy);
    }

    // ---- round 8, step 5: the Start page lane's scan question, through the host's own ScanSide ----

    [Fact]
    public async Task The_scans_question_through_the_hosts_scan_side_follows_the_write_and_keep_never_leaves_the_write_side_aborting()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        // each order of answers: (Wait, Stop), (Wait, Keep), (Abort), and no write with (Stop) and (Keep)
        foreach (var (write, abort, stop) in new[] { (true, false, true), (true, false, false), (true, true, false), (false, false, true), (false, false, false) })
        {
            var scanTask = new TaskCompletionSource();
            var order = new List<string>();
            int stops = 0;
            var win = new Win();
            var c = win.Closer(ledger, s);
            win.Answer = _ => { order.Add("write"); Assert.True(Ask(c), "a second request during the write's question was let through"); return abort; };
            c.Second = WorkbenchHost.ScanSide(() => scanTask.Task, () => { order.Add("scan"); return stop; },
                                              () => { stops++; return Task.Run(async () => { await Task.Delay(20); scanTask.TrySetResult(); return "the scan and every check it started were stopped"; }); });
            Task<(string Said, PluginEditWrite? Done)>? route = null;
            var release = new TaskCompletionSource<string>();
            if (write)
            {
                s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f + order.Count + stops + (abort ? 3 : 0) + (stop ? 5 : 0)));
                route = RouteInto(c, s, ledger, _ => release.Task);
                await Noted(c);
            }
            Assert.True(Ask(c), "the close went through with a scan running");
            var label = $"write {write}, abort {abort}, stop {stop}";
            Assert.True((write ? (abort ? new[] { "write" } : new[] { "write", "scan" }) : new[] { "scan" }).SequenceEqual(order), $"{label}: asked {string.Join(", ", order)}");
            if (!abort && !stop) Assert.False(c.Aborting || c.Busy, $"{label}: Keep scanning left the closer aborting or busy");
            if (write) { release.TrySetResult("changed nothing"); await route!; }
            if (abort) await Settled(c);
            if (stop || abort) await Until(() => win.Closes > 0);
            // Keep: the window stays open whatever ends; otherwise it closes once, when both have ended
            Assert.True((stop || abort ? 1 : 0) == win.Closes, $"{label}: closed {win.Closes} time(s)");
            Assert.Equal(stop || abort ? 1 : 0, stops);
            if (!stop && !abort) { scanTask.TrySetResult(); c.OtherEnded(); Assert.Equal(0, win.Closes); Assert.False(c.Aborting); }
        }
    }

    /// <summary>Review of Start page round 9, must-fix 1. The scan's question closes itself as "Keep scanning" when the scan
    /// ends under it (Shell.AskStopScan), so a "not stopped" answer with the scan ended is no click on Keep: a Wait chosen on
    /// the write's question keeps its promise, "the window then closes by itself". Through the host's own ScanSide.</summary>
    [Fact]
    public async Task A_wait_on_the_write_stands_when_the_scan_ends_under_its_question()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        // the write still running: the window closes when it ends
        var scan = new TaskCompletionSource();
        var win = new Win();
        var c = win.Closer(ledger, s);
        c.Second = WorkbenchHost.ScanSide(() => scan.Task, () => { scan.TrySetResult(); return false; }, () => Task.FromResult("stopped"));
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 94f));
        var release = new TaskCompletionSource<string>();
        var route = RouteInto(c, s, ledger, _ => release.Task);
        await Noted(c);
        Assert.True(Ask(c), "the window closed while the write it was to wait for still ran");
        Assert.Equal($"The window closes once the write into {EditWorld.Edit} has ended.", win.Banners.LastOrDefault());
        Assert.Equal(0, win.Closes);
        release.SetResult("changed nothing");
        await route;
        await Until(() => win.Closes == 1);
        Assert.Equal(1, win.Closes);

        // the write ended while its own question was open: Wait closes at once, once the scan has ended under its question
        var scanE = new TaskCompletionSource();
        var winE = new Win();
        var cE = winE.Closer(ledger, s);
        cE.Second = WorkbenchHost.ScanSide(() => scanE.Task, () => { scanE.TrySetResult(); return false; }, () => Task.FromResult("stopped"));
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        var releaseE = new TaskCompletionSource<string>();
        Task<(string Said, PluginEditWrite? Done)>? routeE = null;
        winE.Answer = _ => { releaseE.SetResult("changed nothing"); routeE!.Wait(); return false; };
        routeE = RouteInto(cE, s, ledger, _ => releaseE.Task);
        await Noted(cE);
        Assert.False(Ask(cE), "Wait on a write that had ended kept the window open after the scan ended under its question");

        // unchanged: no write, the scan ended under its question: the window stays open, showing the finished scan
        var scanD = new TaskCompletionSource();
        var winD = new Win();
        var cD = winD.Closer(ledger, s);
        cD.Second = WorkbenchHost.ScanSide(() => scanD.Task, () => { scanD.TrySetResult(); return false; }, () => Task.FromResult("stopped"));
        Assert.True(Ask(cD));
        Assert.Equal(0, winD.Closes);
        // unchanged: Wait, then Keep while the scan still runs: The_scans_question_through_the_hosts_scan_side_… (Wait, Keep)
    }

    [Fact]
    public async Task A_forced_close_that_another_handler_keeps_open_resets_the_closer_so_later_writes_are_not_refused()
    {
        var h0 = Sha(_w.EditPath);
        var s = Scene();
        var ledger = new InPlaceWrites();
        var win = new Win { Answer = _ => true, KeepOpen = true };
        var c = win.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        await RouteInto(c, s, ledger, Append, atNote: () => Assert.True(Ask(c)));
        await Settled(c);
        Assert.Equal(h0, Sha(_w.EditPath));
        Assert.False(c.Aborting || c.Forced, "the closer stayed aborting after the window stayed open");
        // a later write goes ahead
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 91f));
        var (_, done) = await RouteInto(c, s, ledger, Append);
        Assert.NotNull(done);
        Assert.NotEqual(h0, Sha(_w.EditPath));

        // a window whose Close throws: the owner is reset and the log says the window stayed open
        var winR = new Win { Answer = _ => true, Refuse = true };
        var cR = winR.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 92f));
        await RouteInto(cR, s, ledger, Append, atNote: () => Assert.True(Ask(cR)));
        await Settled(cR);
        Assert.False(cR.Aborting || cR.Forced, "the closer stayed aborting after the window's Close threw");
        Assert.Equal("The window stayed open, so SkyWright goes on; close it again to close SkyWright.", winR.Banners[^1]);
        Assert.Contains(winR.Said, l => l.StartsWith("closing: the window could not be closed then (the window refused to close), so it stays open", StringComparison.Ordinal));
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 93f));
        var (_, after) = await RouteInto(cR, s, ledger, Append);
        Assert.NotNull(after);

        // the dispatcher shuts down while the forced close waits for the Closing event to return: the put-back still runs
        var h1 = Sha(_w.EditPath);
        var winC = new Win { Answer = _ => true, CancelAfter = true };
        var cC = winC.Closer(ledger, s);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 94f));
        await RouteInto(cC, s, ledger, Append, atNote: () => Assert.True(Ask(cC)));
        await Settled(cC);
        Assert.True(h1 == Sha(_w.EditPath), $"the write was not put back when the wait for the Closing event was cancelled: {string.Join(" | ", winC.Said)}");
        Assert.Equal(1, winC.Closes);
    }

    [Fact]
    public async Task A_write_that_ends_after_its_window_closed_keeps_its_record_and_does_not_save_the_closed_windows_session()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        int saves = 0;
        bool open = true;
        // the window closes while the plugin is being written; the write's continuation runs on after it
        var (_, done) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false, beforeWrite: _ => open = false);
        }, save: () => { saves++; return true; }, live: () => open);
        Assert.NotNull(done);
        Assert.Equal(0, saves);
        // no session file keeps the write, so its record stays and the next scene says it (round 5's guarantee)
        Assert.True(File.Exists(RecordPath), "the record of a write no session file kept was removed");
        Assert.Contains($"{EditWorld.Edit} is no longer as it was before that write", Assert.Single(SaidAtOpen()));
    }

    [Fact]
    public async Task A_write_whose_session_file_cannot_be_saved_keeps_its_record_and_says_so()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var (said, done) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false);
        }, save: () => false);
        Assert.NotNull(done);
        Assert.True(File.Exists(RecordPath), "the record of a write the session file could not keep was removed");
        Assert.EndsWith("\n" + InPlaceWrites.NotSaved(done!), said);
        // SkyWright closed before a later save (a new session's ledger knows nothing of it): the record stays and refuses
        // a new write into the plugin while the plugin holds that write, as the sentence says
        Assert.Contains($"if this scene or SkyWright is closed before such a save, the record stays, and while {EditWorld.Edit} holds that write it refuses every new write into {EditWorld.Edit} until you delete the record", said);
        var refused = await Record.ExceptionAsync(() => ExistingPlugin.WriteAsync(Target(), EditWorld.Edit, On, false, [EditWorld.Ref], _ => Task.FromResult("wrote")));
        Assert.Contains("so this write was not started", refused?.Message);
        // the session holds it: Revert undoes it, and its record goes with it
        ledger.Revert(s, EditWorld.Ref);
        Assert.False(File.Exists(RecordPath));
    }

    [Fact]
    public async Task A_record_left_because_the_session_could_not_be_saved_goes_when_a_later_save_succeeds()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var (_, done) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false);
        }, save: () => false);
        Assert.True(File.Exists(RecordPath));
        // a later write's save succeeds: the session file keeps the earlier write now, so its record goes
        s.Stage(EditWorld.Ref3, At(EditWorld.Pos3, 90f));
        await ledger.WriteAsync(s, EditWorld.Edit, net => Task.FromResult<(string, PluginEditWrite?)>(("nothing written", null)), save: () => true);
        Assert.False(File.Exists(RecordPath), "the record stayed after a later save of the session succeeded");
        Assert.NotNull(ledger.Held(done!));
        // an ordinary save (no write) does the same
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        var (_, done2) = await ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun: false);
        }, save: () => false);
        Assert.True(File.Exists(done2!.Record));
        // a save made after this window's scene stopped being the current one keeps none of its writes: the record stays
        int saves = 0;
        Assert.True(WorkbenchHost.SaveKept(ledger, live: () => false, () => saves++, _ => { }));
        Assert.True(File.Exists(done2.Record), "a save of another scene's session removed the record of this scene's write");
        // the window's own save (through the host's SaveKept)
        var saidBySave = new List<string>();
        Assert.True(WorkbenchHost.SaveKept(ledger, live: () => true, () => saves++, saidBySave.Add));
        Assert.Empty(saidBySave);   // the clearing save says nothing when the record goes
        Assert.Equal(2, saves);
        Assert.False(File.Exists(done2.Record), "the record stayed after the session file was saved");
    }

    [Fact]
    public async Task A_new_write_after_a_restart_keeps_the_pointer_to_the_earlier_sessions_backup()
    {
        var s = Scene();
        await using var w = Writer();
        var a = At(EditWorld.Pos, 90f);
        s.Stage(EditWorld.Ref, a);
        var first = await Write(w, s, new InPlaceWrites());
        var saved = Assert.Single(SessionFile.WrittenOf(s, _ => null));

        // a restart, then a new write of the same object and its revert
        var again = new EditSession(new[] { DisableTests.Drawn(EditWorld.Ref, a.Position, EditWorld.Rot, 1f) });
        Assert.Empty(SessionFile.Restore(again, new SessionData("plan", "arm", null, null, null, [], [saved]),
                                         (k, sw) => InPlaceWrites.ReadFromFile(Path.Combine(sw.PatchFolder, sw.Patch), k).Pose));
        var ledger = new InPlaceWrites();
        again.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        await Write(w, again, ledger);
        ledger.Revert(again, EditWorld.Ref);
        Placed(again, EditWorld.Ref, a);
        // the plugin holds the first session's write again, and the object points at that write's backup
        Assert.Equal(first.BackupPath, again.InPlaceOf(EditWorld.Ref)?.Backup);
        Assert.Equal(first.BackupPath, Assert.Single(SessionFile.WrittenOf(again, _ => null)).Backup);
        var ex = Record.Exception(() => ledger.Revert(again, EditWorld.Ref));
        Assert.Contains("also undoes every later write into " + EditWorld.Edit, ex?.Message);
    }

    // ---- maintainability finding 1 (M1): only a nudge the probes proved in this session is written into a plugin ----

    static readonly string ProvenNote = NudgeRule.ProvedNote("50 units east", "", true);
    static string RejectedNudge => "moved 50 units east from where the load order places it; " + NudgeRule.RejectedNote("it would make a new clash or leave something in the air");
    static string QuickNudge => "moved 50 units east from where the load order places it; " + NudgeRule.QuickChosen;
    static string NotProvenSentence => $"Patch not written — choose Nudge to check {EditWorld.Ref}.";

    /// <summary>The window's Write to EditMe.esp end to end: the host's route (<see cref="WorkbenchHost.WriteThroughCloser"/>, with
    /// the host's own closer) and the app's own in-place writer (<see cref="PatchWriter.CommitIntoAsync"/>, which backs up, records
    /// and writes the plugin through Mutagen) as <see cref="WorkbenchHost.CommitIntoAsync"/> calls it. Only the window's dialog,
    /// banner and Close stand in (<see cref="Win"/>), and the Allow editing settings are given rather than read.</summary>
    static async Task<(string Said, PluginEditWrite? Done)> WindowWrite(PatchWriter w, EditSession s, InPlaceWrites ledger, bool dryRun)
    {
        var c = new Win().Closer(ledger, s);
        return await WorkbenchHost.WriteThroughCloser(c, ledger, s, EditWorld.Edit, dryRun, On.AutoBackups, async (net, noted) =>
        {
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun, nameOf: s.NameOf, beforeWrite: noted);
        });
    }

    bool AnyBackup() => Directory.Exists(Roots) && Directory.EnumerateFiles(Roots, "*", SearchOption.AllDirectories).Any();

    /// <summary>A real write of what <paramref name="s"/> stages is refused with <paramref name="sentence"/>, and the plugin is
    /// untouched: same bytes, same last-write time, no backup or record, nothing marked written, the staged edits as they were.</summary>
    async Task RefusedUntouched(PatchWriter w, EditSession s, InPlaceWrites ledger, string what, string sentence)
    {
        var h0 = Sha(_w.EditPath);
        var t0 = File.GetLastWriteTimeUtc(_w.EditPath);
        var staged = s.Pending.ToList();
        var ex = await Record.ExceptionAsync(() => WindowWrite(w, s, ledger, dryRun: false));
        Assert.True(ex is InvalidOperationException && ex.Message == sentence,
            $"{what}: a real write into {EditWorld.Edit} must be refused with \"{sentence}\"; it {(ex is null ? "was written" : $"failed with {ex.GetType().Name}: {ex.Message}")}");
        Assert.True(h0 == Sha(_w.EditPath), $"{what}: {EditWorld.Edit}'s bytes changed");
        Assert.True(t0 == File.GetLastWriteTimeUtc(_w.EditPath), $"{what}: {EditWorld.Edit}'s last-write time changed");
        Assert.False(AnyBackup(), $"{what}: a backup or a record was made under {Roots}");
        Assert.True(s.Written.Count == 0, $"{what}: {s.Written.Count} edit(s) were marked written");
        Assert.Equal(staged, s.Pending);
        Assert.Null(s.WriteRunning);
    }

    [Fact]
    public async Task A_rejected_nudge_or_one_still_being_proved_is_not_written_into_the_plugin_and_a_dry_run_of_it_runs()
    {
        await using var w = Writer();
        var pose = At(EditWorld.Pos, 90f);
        foreach (var (what, note, proving, sentence) in new[]
        {
            ("rejected", RejectedNudge, false, $"Patch not written — {EditWorld.Ref} failed its checks, so try Nudge again."),
            ("being proved", QuickNudge, true, $"Patch not written — wait for the checks on {EditWorld.Ref}."),
        })
        {
            var s = Scene();
            var ledger = new InPlaceWrites();
            s.Stage(EditWorld.Ref, pose, note);
            if (proving) s.ProofStarted(EditWorld.Ref);
            await RefusedUntouched(w, s, ledger, what, sentence);

            // a dry run of the same edits is not gated: it runs and writes nothing
            var h0 = Sha(_w.EditPath);
            var t0 = File.GetLastWriteTimeUtc(_w.EditPath);
            (string Said, PluginEditWrite? Done) dry = default;
            var ex = await Record.ExceptionAsync(async () => dry = await WindowWrite(w, s, ledger, dryRun: true));
            Assert.True(ex is null, $"{what}: the dry run failed: {ex?.Message}");
            Assert.Null(dry.Done);
            Assert.True(h0 == Sha(_w.EditPath) && t0 == File.GetLastWriteTimeUtc(_w.EditPath), $"{what}: the dry run changed {EditWorld.Edit}");
            Assert.False(AnyBackup(), $"{what}: the dry run made a backup or a record");
            Assert.Empty(s.Written);
        }
    }

    [Fact]
    public async Task A_proved_nudge_restored_from_the_session_file_is_not_yet_proven_and_is_not_written_into_the_plugin()
    {
        await using var w = Writer();
        var home = new RefPlacementEdit.Pose(EditWorld.Pos, EditWorld.Rot, 1f);
        var home3 = new RefPlacementEdit.Pose(EditWorld.Pos3, EditWorld.Rot, 1f);
        SessionData Saved(params SavedEdit[] staged) => new("plan", "arm", null, null, null, staged, []);

        // a single nudge saved proved
        var s = Scene();
        Assert.Empty(SessionFile.Restore(s, Saved(new SavedEdit(EditWorld.Ref.ToString(), home, At(EditWorld.Pos, 90f), false, ProvenNote)), (_, _) => null));
        Assert.Equal(NotProvenSentence, NudgeRule.CommitRefusal(s.Net(), _ => false));
        await RefusedUntouched(w, s, new InPlaceWrites(), "a restored proved nudge", NotProvenSentence);

        // a batch saved proved, and a batch one of whose members was saved with no note
        string batchRefusal = "Patch not written — repeat the same Nudge command to check cell SwAeCell (2 objects).";
        foreach (var (what, second) in new[] { ("a restored proved batch", (string?)ProvenNote), ("a restored batch with a member saved with no note", null) })
        {
            var b = Scene();
            var batch = "cell SwAeCell#0a1b2c3d";
            Assert.Empty(SessionFile.Restore(b, Saved(new SavedEdit(EditWorld.Ref.ToString(), home, At(EditWorld.Pos, 90f), false, ProvenNote, batch),
                                                      new SavedEdit(EditWorld.Ref3.ToString(), home3, At(EditWorld.Pos3, 20f), false, second, batch)), (_, _) => null));
            Assert.True(b.Pending.Count == 2 && b.Pending.All(e => e.Batch == batch), $"{what}: the batch was not restored whole");
            Assert.True(NudgeRule.CommitRefusal(b.Net(), _ => false) == batchRefusal, $"{what}: refused as \"{NudgeRule.CommitRefusal(b.Net(), _ => false) ?? "allowed"}\"");
            await RefusedUntouched(w, b, new InPlaceWrites(), what, batchRefusal);
        }
    }

    [Fact]
    public async Task A_nudge_whose_note_is_empty_or_in_words_the_app_never_writes_is_not_written_into_the_plugin()
    {
        await using var w = Writer();
        foreach (var (what, note) in new[] { ("an empty note", ""), ("a note in words the app never writes", "moved 50 units east from where the load order places it; looks fine") })
        {
            var s = Scene();
            s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f), note);
            await RefusedUntouched(w, s, new InPlaceWrites(), what, NotProvenSentence);
        }
    }

    [Fact]
    public async Task Control_a_proved_nudge_and_a_move_by_hand_are_still_written_into_the_plugin()
    {
        await using var w = Writer();
        foreach (var (what, note) in new[] { ("a nudge proved in this session", (string?)ProvenNote), ("a move by hand", null) })
        {
            var s = Scene();
            var ledger = new InPlaceWrites();
            var pose = At(EditWorld.Pos, note is null ? 95f : 90f);
            s.Stage(EditWorld.Ref, pose, note);
            var h0 = Sha(_w.EditPath);
            (string Said, PluginEditWrite? Done) r = default;
            var ex = await Record.ExceptionAsync(async () => r = await WindowWrite(w, s, ledger, dryRun: false));
            Assert.True(ex is null, $"{what}: the write was refused: {ex?.Message}");
            Assert.NotNull(r.Done);
            Assert.NotEqual(h0, Sha(_w.EditPath));
            Assert.True(s.Written.ContainsKey(EditWorld.Ref), $"{what}: not marked written");
            Assert.Equal(pose.Position.Z, InPlaceWrites.ReadFromFile(_w.EditPath, EditWorld.Ref).Pose!.Value.Position.Z, 3);
            ledger.Revert(s, EditWorld.Ref);
            Assert.Equal(h0, Sha(_w.EditPath));
        }
    }
}
