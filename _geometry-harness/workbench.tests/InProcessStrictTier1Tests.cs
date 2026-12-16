using System.Security.Cryptography;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Decoupling stage 0c, tier 1 (PLAN v2.2): the write path's cases on repo fixtures, each state read from disk by
/// content (SHA-256 of every file, Mutagen for the patch), so the same run before and after houseCARL's code moves shows
/// the same destinations, bytes, refusals and undo. Cases that already existed elsewhere are listed in the stage's
/// RESULT.md; these are the ones the list lacked.</summary>
public sealed partial class InProcessStrictTests
{
    /// <summary>Every file under <paramref name="roots"/> by content.</summary>
    static SortedDictionary<string, string> Contents(params string[] roots) => new(
        roots.Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories))
             .ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(MetaIni.CanonicalCreated(File.ReadAllBytes(p))))),
        StringComparer.OrdinalIgnoreCase);

    static List<string> Diff(SortedDictionary<string, string> a, SortedDictionary<string, string> b) =>
        a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).Where(k => !a.TryGetValue(k, out var x) || !b.TryGetValue(k, out var y) || x != y)
         .Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A case's file hashes against fixtures/binder/tier1-bytes.json; with SKYWRIGHT_BINDER_RECORD set, written
    /// there instead and the test fails, so a recording never passes as a comparison.</summary>
    static void BytesHold(string name, SortedDictionary<string, string> hashes)
    {
        var got = new System.Text.Json.Nodes.JsonObject(hashes.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (System.Text.Json.Nodes.JsonNode?)kv.Value)));
        if (BinderInventoryTests.RecordDir is { } rec)
        {
            Directory.CreateDirectory(rec);
            File.WriteAllText(Path.Combine(rec, "tier1-" + name + ".json"), got.ToJsonString(BinderInventoryTests.Indented) + "\n");
            Assert.Fail($"recorded tier 1's {name} bytes to {rec}; nothing was compared.");
        }
        var file = Path.Combine(BinderInventoryTests.FixtureDir, "tier1-bytes.json");
        var want = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))![name]
                   ?? throw new Xunit.Sdk.XunitException($"no pinned bytes for {name} in {file}; record them with SKYWRIGHT_BINDER_RECORD.");
        Assert.Equal(want.ToJsonString(), got.ToJsonString());
    }

    static int PlacedCount(string esp, FormKey key) { using var m = SkyrimMod.CreateFromBinaryOverlay(esp, SkyrimRelease.SkyrimSE); return m.EnumerateMajorRecords<IPlacedObjectGetter>().Count(r => r.FormKey == key); }

    /// <summary>Before, trial, commit and revert, each captured on its own: which files exist in the trial folder and the
    /// Output Folder, their bytes, a read-back of the patch by Mutagen, and the instance's and game's files unchanged by
    /// content at every state. Rejects a state whose files are not exactly the expected ones.</summary>
    [Fact]
    public async Task Before_trial_commit_and_revert_each_hold_their_own_files_and_the_inputs_never_change()
    {
        using var w = new TiltedRefWorld();
        var o = NewOut(w.Root);
        var trials = Path.Combine(w.Root, "work", "trials", "1");
        Directory.CreateDirectory(trials);
        var game = Path.GetDirectoryName(w.DataDir)!;
        var after = Drawn with { Position = new Vec3(700f, -300f, 90f), Rotation = RefPlacementEdit.Turned(TiltedRefWorld.Rot, System.Numerics.Vector3.UnitZ, 0.6f) };
        var edit = new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, after) };
        var inputs = Contents(w.Instance, game);
        await using var p = Open(w, o);

        // before: nothing in either destination
        Assert.Empty(Contents(o, trials));

        // trial: a new patch in the trial folder only
        await p.CommitAsync(edit, "WbT1Trial", dryRun: false, outPath: trials);
        var trialFolder = Path.Combine(trials, "SkyWright - WbT1Trial");
        var trial = Contents(o, trials);
        Assert.Equal(new[] { Path.Combine(trialFolder, "meta.ini"), Path.Combine(trialFolder, "WbT1Trial.esp") }.Order(StringComparer.OrdinalIgnoreCase), trial.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(PatchFaults(Path.Combine(trialFolder, "WbT1Trial.esp"), TiltedRefWorld.Ref, after));
        Assert.Empty(Diff(inputs, Contents(w.Instance, game)));

        // commit: a new patch in the Output Folder, the trial's files untouched; the same edit gives the same plugin bytes
        await p.CommitAsync(edit, "WbT1", dryRun: false);
        var folder = Path.Combine(o, "SkyWright - WbT1");
        var esp = Path.Combine(folder, "WbT1.esp");
        var commit = Contents(o, trials);
        Assert.Equal(new[] { Path.Combine(folder, "meta.ini"), esp }.Order(StringComparer.OrdinalIgnoreCase), Diff(trial, commit), StringComparer.OrdinalIgnoreCase);
        Assert.Empty(PatchFaults(esp, TiltedRefWorld.Ref, after));
        Assert.Equal(trial[Path.Combine(trialFolder, "WbT1Trial.esp")], commit[esp]);
        Assert.Empty(Diff(inputs, Contents(w.Instance, game)));

        // revert: the override leaves the patch, the file and its meta.ini stay, nothing else changes
        await p.RevertWrittenAsync(TiltedRefWorld.Ref, folder);
        var reverted = Contents(o, trials);
        Assert.Equal(new[] { esp }, Diff(commit, reverted), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, PlacedCount(esp, TiltedRefWorld.Ref));
        Assert.Empty(Diff(inputs, Contents(w.Instance, game)));
        var (pos, _) = await p.ReadPlacementAsync(TiltedRefWorld.Ref.ToString());
        Assert.Equal(TiltedRefWorld.Pos.X, pos.X, 3);

        // the bytes of each state's files, pinned (meta.ini with its created= digits masked): the fixture is deterministic
        var meta = Path.Combine(folder, "meta.ini");
        BytesHold("before-trial-commit-revert", new()
        {
            ["trial esp"] = trial[Path.Combine(trialFolder, "WbT1Trial.esp")], ["trial meta.ini"] = trial[Path.Combine(trialFolder, "meta.ini")],
            ["commit esp"] = commit[esp], ["commit meta.ini"] = commit[meta], ["revert esp"] = reverted[esp], ["revert meta.ini"] = reverted[meta],
        });

        // the check rejects a wrong answer: a stray file in a destination is a difference
        File.WriteAllText(Path.Combine(o, "stray.txt"), "x");
        Assert.Contains(Path.Combine(o, "stray.txt"), Diff(reverted, Contents(o, trials)), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The default destination: a write with no out_path or into lands in a new SkyWright folder in the
    /// instance's mods folder, and nothing else of the instance or the game changes (the profile included).</summary>
    [Fact]
    public async Task A_write_with_no_destination_lands_in_its_own_new_folder_in_the_mods_folder_and_nowhere_else()
    {
        using var w = new TiltedRefWorld();
        var game = Path.GetDirectoryName(w.DataDir)!;
        var before = Contents(w.Instance, game);
        await using var p = Open(w, NewOut(w.Root));
        var said = await p.CallAsync("housecarl_apply", new() { ["ops"] = PatchWriter.Ops(new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, Drawn with { Position = new Vec3(600, -256, 64) }) }), ["patch"] = "WbT1Default" });
        var folder = Path.Combine(w.Instance, "mods", "SkyWright - WbT1Default");
        Assert.Equal(new[] { Path.Combine(folder, "meta.ini"), Path.Combine(folder, "WbT1Default.esp") }.Order(StringComparer.OrdinalIgnoreCase), Diff(before, Contents(w.Instance, game)), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, PlacedCount(Path.Combine(folder, "WbT1Default.esp"), TiltedRefWorld.Ref));
        Assert.Contains("wrote WbT1Default.esp", said);
    }

    /// <summary>The in-place destination (into= an owned patch) and the undo of a file that existed before the edit: the
    /// second reference is written into the first one's patch, and undoing it leaves exactly the first reference's
    /// override, at its pose. Rejects an undo that drops the earlier edit too.</summary>
    [Fact]
    public async Task An_edit_into_an_existing_patch_and_its_undo_leave_the_earlier_edit_as_it_was()
    {
        using var w = new CrowdWorld(2);
        var o = NewOut(w.Root);
        await using var p = PatchWriter.OpenInProcess(new WriteTarget(w.Instance, "Default", w.DataDir, o), Path.Combine(w.Root, "hcdata-into"), TestCorpus.Path, _ => { });
        RefPlacementEdit.Pose Pose(int i) => new(new Vec3(i * 10, 0, 0), new Vec3(0, 0, i * 0.01f), 1f);
        await p.CommitAsync(new[] { new PendingEdit(w.Refs[0], Pose(0), Pose(0) with { Position = new Vec3(5, 5, 5) }) }, "WbT1Into", dryRun: false);
        var folder = Path.Combine(o, "SkyWright - WbT1Into");
        var esp = Path.Combine(folder, "WbT1Into.esp");
        var first = Contents(folder);
        await p.CommitAsync(new[] { new PendingEdit(w.Refs[1], Pose(1), Pose(1) with { Position = new Vec3(15, 5, 5) }) }, "WbT1Into", dryRun: false, into: folder);
        Assert.Equal(new[] { esp }, Diff(first, Contents(folder)), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1, PlacedCount(esp, w.Refs[0])); Assert.Equal(1, PlacedCount(esp, w.Refs[1]));
        Assert.Single(Directory.GetDirectories(o));
        await p.RevertWrittenAsync(w.Refs[1], folder);
        Assert.Equal(1, PlacedCount(esp, w.Refs[0]));
        Assert.Equal(0, PlacedCount(esp, w.Refs[1]));
        var (pos, _) = await p.ReadPlacementAsync(w.Refs[0].ToString(), source: esp);
        Assert.Equal(5f, pos.X, 3);
        // the undo leaves the file as it was before the second edit, byte for byte
        Assert.Empty(Diff(first, Contents(folder)));
    }

    /// <summary>Review M1, RM1-4: a real write into an existing patch (<see cref="PatchWriter.CommitAsync"/> with into=) asks
    /// Gate F's commit rule first, as the app's other writes do: a rejected nudge is refused in its sentence before anything is
    /// read, backed up or written, so the patch's bytes and last-write time are unchanged and no file appears anywhere.</summary>
    [Fact]
    public async Task A_rejected_nudge_written_into_an_existing_patch_is_refused_and_the_patch_is_untouched()
    {
        using var w = new CrowdWorld(2);
        var o = NewOut(w.Root);
        var game = Path.GetDirectoryName(w.DataDir)!;
        await using var p = PatchWriter.OpenInProcess(new WriteTarget(w.Instance, "Default", w.DataDir, o), Path.Combine(w.Root, "hcdata-reject"), TestCorpus.Path, _ => { });
        RefPlacementEdit.Pose Pose(int i) => new(new Vec3(i * 10, 0, 0), new Vec3(0, 0, i * 0.01f), 1f);
        await p.CommitAsync(new[] { new PendingEdit(w.Refs[0], Pose(0), Pose(0) with { Position = new Vec3(5, 5, 5) }) }, "WbT1Reject", dryRun: false);
        var folder = Path.Combine(o, "SkyWright - WbT1Reject");
        var esp = Path.Combine(folder, "WbT1Reject.esp");
        var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(esp)));
        var stamp = File.GetLastWriteTimeUtc(esp);
        var before = Contents(w.Instance, game, o);
        var note = "moved 10 units from where the load order places it; " + NudgeRule.RejectedNote("it would block a walking route");
        var net = new[] { new PendingEdit(w.Refs[1], Pose(1), Pose(1) with { Position = new Vec3(20, 5, 5) }, Nudge: note) };
        var ex = await Record.ExceptionAsync(() => p.CommitAsync(net, "WbT1Reject", dryRun: false, into: folder));
        var sentence = $"Patch not written — {w.Refs[1]} failed its checks, so try Nudge again.";
        Assert.True(ex is InvalidOperationException && ex.Message == sentence,
            $"a rejected nudge written into an existing patch must be refused with \"{sentence}\"; it {(ex is null ? "was written" : $"failed with {ex.GetType().Name}: {ex.Message}")}");
        Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(esp))));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(esp));
        Assert.Equal(0, PlacedCount(esp, w.Refs[1]));
        Assert.Empty(Diff(before, Contents(w.Instance, game, o)));
        Assert.False(Directory.Exists(Path.Combine(w.Instance, ExistingPlugin.BackupFolder)), "a refused write made a backup folder");
    }

    /// <summary>The proof's outcomes through the app's own commit (<see cref="PatchWriter.CommitStagedAsync"/>, which
    /// <see cref="WorkbenchHost.CommitAsync"/> calls: Gate F, then the writer): a blocked and an incomplete proof refuse
    /// the commit and nothing is written anywhere; a held proof (every arm held, no walking route cut) writes the patch.</summary>
    [Fact]
    public async Task A_blocked_or_incomplete_proof_refuses_the_commit_with_nothing_written_and_a_held_one_writes()
    {
        using var w = new TiltedRefWorld();
        var o = NewOut(w.Root);
        var game = Path.GetDirectoryName(w.DataDir)!;
        var after = Drawn with { Position = new Vec3(560f, -256f, 64f) };
        var rc = new TrialRecheck(new RecheckResult(new RowVerdict("row", "resolved", "resolved", "resolved"), Array.Empty<RowVerdict>(), "clear", Array.Empty<string>(), "", 0),
                                  Array.Empty<RowVerdict>(), Array.Empty<string>(), "", ContactNew: [], Route: new RouteArmResult("held", "no walking route cut", Array.Empty<string>()));
        NudgeProved Proof(string word, TrialRecheck? r) => NudgeLane.Outcome(TiltedRefWorld.Ref, after, "48 units", new TrialVerdict(word, word, Array.Empty<string>()), r, "the object", "the other", s => s);
        await using var p = Open(w, o);
        var before = Contents(w.Instance, game, o);
        foreach (var (word, r) in new[] { ("route cut", rc with { Route = new RouteArmResult("cut", "the move cuts a walking route", Array.Empty<string>()) }), ("not confirmed", (TrialRecheck?)null), ("clear", rc with { ContactNew = null }), ("clear", rc with { Route = null }) })
        {
            var proof = Proof(word, r);
            Assert.False(proof.Confirmed);
            var net = new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, after, Nudge: proof.Note) };
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => p.CommitStagedAsync(net, "WbT1Blocked", dryRun: false, _ => false));
            if (word == "route cut") Assert.StartsWith($"Patch not written — {TiltedRefWorld.Ref} failed its checks", refused.Message);
            else Assert.Equal($"Patch not written — choose Nudge to check {TiltedRefWorld.Ref}.", refused.Message);
            Assert.Empty(Diff(before, Contents(w.Instance, game, o)));
        }
        var held = Proof("clear", rc);
        Assert.True(held.Confirmed);
        var ok = new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, after, Nudge: held.Note) };
        await p.CommitStagedAsync(ok, "WbT1Held", dryRun: false, _ => false);
        Assert.Empty(PatchFaults(Path.Combine(o, "SkyWright - WbT1Held", "WbT1Held.esp"), TiltedRefWorld.Ref, after));
    }

    /// <summary>M1 step 2: through the app's own commit to a new patch (<see cref="PatchWriter.CommitStagedAsync"/>), a nudge
    /// whose note is empty, or in words the app never writes, is not proven: refused in the not-yet-proven sentence, and no
    /// patch file is written anywhere.</summary>
    [Fact]
    public async Task A_nudge_whose_note_is_empty_or_in_words_the_app_never_writes_is_refused_and_no_patch_is_written()
    {
        using var w = new TiltedRefWorld();
        var o = NewOut(w.Root);
        var game = Path.GetDirectoryName(w.DataDir)!;
        var after = Drawn with { Position = new Vec3(560f, -256f, 64f) };
        await using var p = Open(w, o);
        var before = Contents(w.Instance, game, o);
        foreach (var (what, note) in new[] { ("an empty note", ""), ("a note in words the app never writes", "moved 48 units from where the load order places it; looks fine") })
        {
            var net = new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, after, Nudge: note) };
            var ex = await Record.ExceptionAsync(() => p.CommitStagedAsync(net, "WbT1Unknown", dryRun: false, _ => false));
            var sentence = $"Patch not written — choose Nudge to check {TiltedRefWorld.Ref}.";
            Assert.True(ex is InvalidOperationException && ex.Message == sentence,
                $"{what}: the commit to a new patch must be refused with \"{sentence}\"; it {(ex is null ? "was written" : $"failed with {ex.GetType().Name}: {ex.Message}")}");
            Assert.False(File.Exists(Path.Combine(o, "SkyWright - WbT1Unknown", "WbT1Unknown.esp")), $"{what}: the patch file was written");
            Assert.Empty(Diff(before, Contents(w.Instance, game, o)));
        }
    }

    /// <summary>Refused calls leave no stray file anywhere: a commit whose drawn placement is stale (not the load
    /// order's), and an in_place edit asked of the app's writer.</summary>
    [Fact]
    public async Task A_stale_commit_and_an_in_place_call_are_refused_and_leave_no_file_anywhere()
    {
        using var w = new TiltedRefWorld();
        var o = NewOut(w.Root);
        var game = Path.GetDirectoryName(w.DataDir)!;
        await using var p = Open(w, o);
        var before = Contents(w.Instance, game, o);
        var stale = new RefPlacementEdit.Pose(new Vec3(1f, 2f, 3f), TiltedRefWorld.Rot, 1f);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => p.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, stale, stale with { Position = new Vec3(9f, 9f, 9f) }) }, "WbT1Stale", dryRun: false));
        Assert.Contains("not the same configuration", ex.Message);
        var inPlace = await Assert.ThrowsAsync<InvalidOperationException>(() => p.CallAsync("housecarl_apply", new() { ["ops"] = PatchWriter.Ops(new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, Drawn with { Position = new Vec3(9f, 9f, 9f) }) }), ["in_place"] = TiltedRefWorld.Master.FileName.String }));
        Assert.Contains("Allow editing", inPlace.Message);
        Assert.Empty(Diff(before, Contents(w.Instance, game, o)));
    }

    /// <summary>An Output Folder that already holds a folder of the patch's name: one another tool made (no ownership
    /// marker) and one this writer made. Neither existing folder's bytes change; where the new patch goes is recorded
    /// by the assertions (a fresh folder beside them).</summary>
    [Fact]
    public async Task An_existing_foreign_or_owned_folder_of_the_patchs_name_is_never_overwritten()
    {
        using var w = new TiltedRefWorld();
        var o = NewOut(w.Root);
        var foreign = Path.Combine(o, "SkyWright - WbT1Taken");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "WbT1Taken.esp"), "another tool's bytes");
        await using var p = Open(w, o);
        var edit = new[] { new PendingEdit(TiltedRefWorld.Ref, Drawn, Drawn with { Position = new Vec3(610, -256, 64) }) };
        await p.CommitAsync(edit, "WbT1Owned", dryRun: false);
        var owned = Path.Combine(o, "SkyWright - WbT1Owned");
        var existing = Contents(foreign, owned);
        var foreignSaid = await Record(() => p.CommitAsync(edit, "WbT1Taken", dryRun: false));
        var ownedSaid = await Record(() => p.CommitAsync(edit, "WbT1Owned", dryRun: false));
        Assert.Empty(Diff(existing, Contents(foreign, owned)));
        Assert.Equal("another tool's bytes", File.ReadAllText(Path.Combine(foreign, "WbT1Taken.esp")));
        // what the writer did instead, as the pin does it: each name taken gets a new folder beside it
        var folders = Directory.GetDirectories(o).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.True(folders.Count == 4, $"folders after the two writes: {string.Join(", ", folders)}; the writer said: {foreignSaid} | {ownedSaid}");
        foreach (var f in folders.Except(new[] { "SkyWright - WbT1Taken", "SkyWright - WbT1Owned" }))
            Assert.Single(Directory.GetFiles(Path.Combine(o, f!), "*.esp"));

        static async Task<string> Record(Func<Task<string>> call) { try { return await call(); } catch (InvalidOperationException ex) { return "refused: " + ex.Message; } }
    }

    /// <summary>The tier-2 recorder (Python) spells the patch-folder prefix itself, to read back what the writer made;
    /// its spelling must be the owner's. Rejects a recorder line left on another prefix.</summary>
    [Fact]
    public void The_tier2_recorder_spells_the_patch_folder_prefix_as_its_owner_does()
    {
        var record = Path.Combine(HarnessShared.CheckoutLayout.FindRoot()!, "_geometry-harness", "tier2", "record.py");
        Assert.Contains($"PATCH_FOLDER_PREFIX = \"{SkyWright.Core.HousecarlOwnerMeta.FolderPrefix}\"", File.ReadAllText(record));
    }

    [Fact]
    public async Task An_old_generated_marker_cannot_extend_or_undo_and_the_app_requires_a_fresh_plugin_name()
    {
        using var w = new TiltedRefWorld();
        var mods = Path.Combine(w.Instance, "mods");
        var pose = Drawn with { Position = new Vec3(610, -256, 64) };
        await using (var seed = Open(w, mods))
            await seed.CommitAsync([new PendingEdit(TiltedRefWorld.Ref, Drawn, pose)], "Legacy", dryRun: false);
        var legacy = Path.Combine(mods, "houseCARL - Legacy");
        Directory.Move(Path.Combine(mods, "SkyWright - Legacy"), legacy);
        File.WriteAllText(Path.Combine(legacy, "meta.ini"),
            "[General]\r\ncomments=Generated by houseCARL - load-order patch\r\n[houseCARL]\r\ngenerated=true\r\nplugin=Legacy.esp\r\ncreated=2020-01-01T00:00:00Z\r\n");
        var profile = Path.Combine(w.Instance, "profiles", "Default");
        File.AppendAllText(Path.Combine(profile, "modlist.txt"), "+houseCARL - Legacy\r\n");
        File.AppendAllText(Path.Combine(profile, "plugins.txt"), "*Legacy.esp\r\n");
        File.AppendAllText(Path.Combine(profile, "loadorder.txt"), "Legacy.esp\r\n");
        var occupied = Path.Combine(mods, "SkyWright - Taken");
        Directory.CreateDirectory(occupied);
        File.WriteAllText(Path.Combine(occupied, "Taken.esp"), "another tool's untouched bytes");
        var before = Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories)
            .ToDictionary(p => p, File.ReadAllBytes);
        void ExistingBytesHold()
        {
            foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        void NothingWritten()
        {
            Assert.Equal(before.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
            ExistingBytesHold();
        }

        // Reopen the actual writer; neither named nor absolute into= may adopt the old marker.
        await using var p = Open(w, mods);
        var edit = new[] { new PendingEdit(TiltedRefWorld.Ref, pose, pose with { Position = new Vec3(620, -256, 64) }) };
        // An absolute folder without the mark: the sentence states the absent mark and the refusal, and does not say who
        // wrote the folder (a navmesh repair's own folder carries no patch mark either). One sentence, extend and undo.
        var byPath = $"the folder '{legacy}' carries no SkyWright patch mark (another tool's folder, or one SkyWright made for a navmesh repair), so SkyWright will not change or undo it; write a new patch instead, or disable or remove that folder in MO2 yourself.";
        foreach (var into in new[] { Path.GetFileName(legacy), legacy })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => p.CommitAsync(edit, "unused", dryRun: false, into: into));
            if (into == legacy) Assert.Contains(byPath, ex.Message);
            else Assert.Contains($"cannot extend: mod folder '{into}' carries no SkyWright patch mark (another tool's folder, or one SkyWright made for a navmesh repair), so SkyWright will not write into it", ex.Message);
            Assert.DoesNotContain("written by SkyWright", ex.Message);
            Assert.Contains("SkyWright", ex.Message);
            Assert.DoesNotContain("generated=true", ex.Message);
            Assert.DoesNotContain('\n', ex.Message);
            NothingWritten();
        }
        // the undo says it will not undo a folder without the mark, and what the modder can do instead
        var undo = await Assert.ThrowsAsync<InvalidOperationException>(() => p.RevertWrittenAsync(TiltedRefWorld.Ref, legacy));
        Assert.Contains(byPath, undo.Message);
        Assert.DoesNotContain("written by SkyWright", undo.Message);
        Assert.DoesNotContain("cannot extend", undo.Message);
        Assert.DoesNotContain('\n', undo.Message);
        NothingWritten();
        foreach (var name in new[] { "Legacy", "Taken" })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => p.CommitStagedAsync(edit, name, dryRun: false, _ => false));
            Assert.Contains("write to a new patch name", ex.Message);
            NothingWritten();
        }

        await p.CommitStagedAsync(edit, "Fresh", dryRun: false, _ => false);
        var fresh = Path.Combine(mods, "SkyWright - Fresh");
        Assert.Empty(PatchFaults(Path.Combine(fresh, "Fresh.esp"), TiltedRefWorld.Ref, edit[0].After));
        Assert.True(SkyWright.Core.HousecarlOwnerMeta.MarksOwned(fresh));
        ExistingBytesHold(); // This writer creates output only; no profile entry is added or changed.
        Assert.Equal(new[] { Path.Combine(fresh, "Fresh.esp"), Path.Combine(fresh, "meta.ini") }.Order(StringComparer.Ordinal),
            Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).Except(before.Keys).Order(StringComparer.Ordinal));
        var written = Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal);

        // The record lane's default name over the old folder: Legacy.esp is active there, so the new patch is suffixed.
        var said = await p.CallAsync("housecarl_apply", new() { ["ops"] = PatchWriter.Ops(edit), ["patch"] = "Legacy" });
        var suffixed = Path.Combine(mods, "SkyWright - Legacy_001");
        Assert.Contains("wrote Legacy_001.esp", said);
        Assert.Equal(new[] { Path.Combine(suffixed, "Legacy_001.esp"), Path.Combine(suffixed, "meta.ini") }.Order(StringComparer.Ordinal),
            Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).Except(written).Order(StringComparer.Ordinal));
        ExistingBytesHold();
        written = Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).ToHashSet(StringComparer.Ordinal);

        // A rider (placed files) into= the old folder is refused by the same mark, before any file is read or written.
        using (var svc = SkyWright.Patch.HousecarlCalls.Open(w.DataDir, mods, profile, Path.Combine(w.Root, "hcdata-rider"), TestCorpus.Path))
        {
            var placed = svc.PlaceAssets(new[] { new SkyWright.Patch.PlaceRequest(@"meshes\hcwb\box.nif", null) }, null, Path.GetFileName(legacy));
            Assert.StartsWith($"cannot extend: mod folder '{Path.GetFileName(legacy)}' carries no SkyWright patch mark", placed.Error);
        }
        Assert.Equal(written.Order(StringComparer.Ordinal), Directory.GetFiles(w.Instance, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        ExistingBytesHold();
    }

    /// <summary>An old-mark folder holding Foo.esp that the load order does NOT load: a new patch named Foo is refused,
    /// never written as a second Foo.esp. With a readable mod list the shadow sweep says so; without one (no mod named in
    /// modlist.txt, the plugins in the game's Data) the mods folder's copy keeps the name all the same. Nothing is written.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_disabled_plugin_in_an_old_mark_folder_keeps_its_name_from_a_second_copy(bool readableModList)
    {
        using var w = new TiltedRefWorld();
        var mods = Path.Combine(w.Instance, "mods");
        var profile = Path.Combine(w.Instance, "profiles", "Default");
        if (!readableModList)
        {
            File.Copy(Path.Combine(mods, "WorldMod", TiltedRefWorld.Master.FileName.String), Path.Combine(w.DataDir, TiltedRefWorld.Master.FileName.String));
            File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# header\r\n");
        }
        var pose = Drawn with { Position = new Vec3(610, -256, 64) };
        await using (var seed = Open(w, mods))
            await seed.CommitAsync([new PendingEdit(TiltedRefWorld.Ref, Drawn, pose)], "Foo", dryRun: false);
        var old = Path.Combine(mods, "houseCARL - Foo");
        Directory.Move(Path.Combine(mods, "SkyWright - Foo"), old);
        File.WriteAllText(Path.Combine(old, "meta.ini"), "[houseCARL]\r\ngenerated=true\r\nplugin=Foo.esp\r\n");
        if (readableModList)
        {
            File.AppendAllText(Path.Combine(profile, "modlist.txt"), "+houseCARL - Foo\r\n");
            File.AppendAllText(Path.Combine(profile, "plugins.txt"), "Foo.esp\r\n");   // listed, not ticked
            File.AppendAllText(Path.Combine(profile, "loadorder.txt"), "Foo.esp\r\n");
        }
        var before = Directory.GetFiles(w.Root, "*", SearchOption.AllDirectories).Where(f => !f.Contains("hcdata", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f, File.ReadAllBytes);

        await using var p = Open(w, mods);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            p.CallAsync("housecarl_apply", new() { ["ops"] = PatchWriter.Ops([new PendingEdit(TiltedRefWorld.Ref, Drawn, pose)]), ["patch"] = "Foo" }));
        Assert.StartsWith("SkyWright refused the write: cannot write 'Foo.esp': ", ex.Message);
        Assert.Contains(readableModList ? "which the load order is not loading"
            : "the mod folder 'houseCARL - Foo' already holds a 'Foo.esp', and SkyWright cannot read your profile's mod list", ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
        Assert.False(Directory.Exists(Path.Combine(mods, "SkyWright - Foo")));
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(mods, "Foo.esp", SearchOption.AllDirectories).Where(f => !f.StartsWith(old, StringComparison.OrdinalIgnoreCase)));
    }
}
