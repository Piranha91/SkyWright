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
}
