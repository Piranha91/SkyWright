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
        Assert.Contains($"{EditWorld.Edit} is byte for byte as it was before that write, so that write changed nothing in it and its 1 object(s) are as they were; the record was removed.", said);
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
        Assert.Contains("so that write changed nothing in it", Assert.Single(SaidAtOpen()));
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
    public void A_close_while_no_write_runs_closes_without_asking_and_one_during_a_write_asks_with_wait_as_the_answer_by_default()
    {
        Assert.Equal(ExistingPlugin.CloseChoice.Close, ExistingPlugin.OnClose(null, _ => throw new InvalidOperationException("asked while idle")));
        string? asked = null;
        Assert.Equal(ExistingPlugin.CloseChoice.Wait, ExistingPlugin.OnClose(EditWorld.Edit, s => { asked = s; return false; }));
        Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit), asked);
        Assert.Equal(ExistingPlugin.CloseChoice.Force, ExistingPlugin.OnClose(EditWorld.Edit, _ => true));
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
        Assert.Contains("so that write changed nothing in it", Assert.Single(SaidAtOpen()));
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
        var bare = new WriteCloser();
        bare.Begin(null, dryRun: false, backups: false);
        string? asked = null;
        bare.OnClosing(EditWorld.Edit, s => { asked = s; return false; });
        Assert.Equal(ExistingPlugin.CloseDuringWrite(EditWorld.Edit, ExistingPlugin.Underway.NoBackup), asked);
        Assert.DoesNotContain("back from its backup", asked);
        Assert.Contains("SkyWright cannot put it back", asked);
        asked = null;
        new WriteCloser().OnClosing("SwAePatch.esp", s => { asked = s; return false; });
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

    [Fact]
    public async Task A_second_close_request_during_a_forced_close_starts_nothing()
    {
        var closer = new WriteCloser();
        var mine = closer.Begin(null, dryRun: false);
        var write = new TaskCompletionSource<(string Said, PluginEditWrite? Done)>();
        closer.Track(mine, write.Task);
        Assert.Equal(ExistingPlugin.CloseChoice.Force, closer.OnClosing(EditWorld.Edit, _ => true));
        var force = closer.ForceAsync(TimeSpan.FromSeconds(10));
        // the modder closes again while the forced close waits for the write: no question, no second forced close
        bool askedAgain = false;
        Assert.Equal(ExistingPlugin.CloseChoice.Aborting, closer.OnClosing(EditWorld.Edit, _ => { askedAgain = true; return true; }));
        Assert.False(askedAgain, "a second close request during a forced close asked again");
        write.SetResult(("", null));
        closer.Ended(mine);
        await force;
        Assert.True(closer.Forced);
    }

    // ---- round 7, item 1: a forced close acts only on a write still running when the close was asked ----

    /// <summary>The window's write route as <see cref="WorkbenchHost.CommitIntoAsync"/> drives <paramref name="closer"/>:
    /// begun before the write takes its hold, noted before the writer, tracked, and ended with its result.
    /// <paramref name="gate"/>: the write waits on it once it holds the staged edits (a close asked meanwhile).</summary>
    async Task<PluginEditWrite?> ThroughCloser(WriteCloser closer, PatchWriter w, EditSession s, InPlaceWrites ledger, bool dryRun, Task? gate = null)
    {
        var mine = closer.Begin(s.WriteRunning, dryRun);
        var t = ledger.WriteAsync(s, EditWorld.Edit, async net =>
        {
            if (gate is not null) await gate;
            using (EditingSettings.UseForTest(On))
                return await w.CommitIntoAsync(net, EditWorld.Edit, dryRun, beforeWrite: x => closer.Noted(mine, x));
        });
        closer.Track(mine, t);
        try { return (await t).Done; }
        finally { closer.Ended(mine); }
    }

    [Fact]
    public async Task A_close_after_a_finished_write_never_puts_that_write_back_and_one_during_a_dry_run_closes_at_once()
    {
        var s = Scene();
        var ledger = new InPlaceWrites();
        await using var w = Writer();
        var closer = new WriteCloser();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 90f));
        var first = await ThroughCloser(closer, w, s, ledger, dryRun: false);
        Assert.NotNull(first);
        var h1 = Sha(_w.EditPath);

        // a write to a new patch runs next: Abort and force close during it acts on no plugin, so the finished write stays
        using (s.HoldStaging("SwAePatch.esp"))
        {
            Assert.Equal(ExistingPlugin.CloseChoice.Force, closer.OnClosing(s.WriteRunning, _ => true));
            var (said, undone) = await closer.ForceAsync(TimeSpan.FromSeconds(1));
            Assert.Null(undone);
            Assert.True(h1 == Sha(_w.EditPath), $"a close forced during a later patch write put back the finished write into {EditWorld.Edit}: {said}");
        }
        Assert.True(File.Exists(first!.BackupPath), "the finished write's backup was removed");

        // a second window's route: a finished write, then a dry run, and a close asked during the dry run
        var again = new WriteCloser();
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 95f));
        Assert.NotNull(await ThroughCloser(again, w, s, ledger, dryRun: false));
        var h2 = Sha(_w.EditPath);
        s.Stage(EditWorld.Ref, At(EditWorld.Pos, 99f));
        var gate = new TaskCompletionSource();
        var dry = ThroughCloser(again, w, s, ledger, dryRun: true, gate.Task);
        Assert.Equal(EditWorld.Edit, s.WriteRunning);
        bool asked = false;
        Assert.Equal(ExistingPlugin.CloseChoice.Close, again.OnClosing(s.WriteRunning, _ => { asked = true; return true; }));
        Assert.False(asked, "a close during a dry run asked to abort a write");
        // even a forced close then acts on no plugin
        var (said2, undone2) = await again.ForceAsync(TimeSpan.FromSeconds(1));
        Assert.Null(undone2);
        Assert.True(h2 == Sha(_w.EditPath), $"a close forced during a dry run put back the finished write into {EditWorld.Edit}: {said2}");
        gate.SetResult();
        await dry;
        Assert.Equal(h2, Sha(_w.EditPath));
        Assert.NotNull(s.InPlaceOf(EditWorld.Ref));

        // Wait during a write to a new patch closes the window when that write ends, and only then
        var waits = new WriteCloser();
        using (s.HoldStaging("SwAePatch.esp"))
            Assert.Equal(ExistingPlugin.CloseChoice.Wait, waits.OnClosing(s.WriteRunning, _ => false));
        Assert.True(waits.PatchEnded(), "the window did not close after the patch write it waited for");
        Assert.False(waits.PatchEnded(), "a Wait chosen once closed the window again after a later write");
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
        // the session holds it: Revert undoes it, and its record goes with it
        ledger.Revert(s, EditWorld.Ref);
        Assert.False(File.Exists(RecordPath));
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
}
