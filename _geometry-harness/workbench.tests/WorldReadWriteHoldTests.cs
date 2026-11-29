using Mutagen.Bethesda;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Risk 1 of the shared world read (2026-11-28): a patch the app writes while the world read is preparing that
/// patch's file must land. The write is the app's own (PatchWriter.CommitAsync into the patch's folder, houseCARL's write
/// path compiled in, ending at AtomicFile.Commit's File.Replace); the preparation is held at its parse by the Engine's seam.</summary>
[Trait("tier", "integration")]
public sealed class WorldReadWriteHoldTests
{
    [Fact]
    public async Task WH1_a_patch_written_while_its_world_read_file_is_being_prepared_lands()
    {
        using var w = new TiltedRefWorld();
        var mods = Path.Combine(w.Instance, "mods");
        string cache = Path.Combine(w.Root, "wr-cache");
        await using var writer = PatchWriter.OpenInProcess(new WriteTarget(w.Instance, "Default", w.DataDir, mods),
            Path.Combine(w.Root, "hcdata"), TestCorpus.Path, _ => { });

        // the patch as a modder has it: written once by the app
        var (pos0, rot0) = await writer.ReadPlacementAsync(TiltedRefWorld.Ref.ToString());
        var before = new RefPlacementEdit.Pose(pos0, rot0, 1f);
        var first = before with { Position = new Vec3(700f, -300f, 90f) };
        await writer.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, before, first) }, "WbHold", dryRun: false);
        var patch = Directory.GetFiles(mods, "WbHold*.esp", SearchOption.AllDirectories).Single();
        var master = Path.Combine(mods, "WorldMod", TiltedRefWorld.Master.FileName.String);

        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        WorldRead.WhilePreparing = p => { if (p == patch && !inside.IsSet) { inside.Set(); release.Wait(TimeSpan.FromSeconds(60)); } };
        Task<WorldRead> background;
        string? answer = null; Exception? err = null;
        try
        {
            background = Task.Run(() => WorldRead.Open(new[] { master, patch }, cache));
            Assert.True(inside.Wait(TimeSpan.FromSeconds(30)), "[WH-1] precondition: the world read must be inside the patch's preparation");
            // the app writes into that patch while it is being prepared
            var (pos1, rot1) = await writer.ReadPlacementAsync(TiltedRefWorld.Ref.ToString());
            var now = new RefPlacementEdit.Pose(pos1, rot1, 1f);
            var second = now with { Position = new Vec3(800f, -300f, 90f) };
            try { answer = await writer.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, now, second) }, "WbHold", dryRun: false, into: Path.GetDirectoryName(patch)); }
            catch (Exception e) { err = e; }
        }
        finally { release.Set(); WorldRead.WhilePreparing = null; }
        var prepared = background.Result;

        Assert.True(err is null, $"[WH-1] a patch write landing while the world read prepares that patch must succeed; it failed: {err?.GetType().Name}: {err?.Message}");
        float? written;
        using (var back = SkyrimMod.CreateFromBinaryOverlay(patch, SkyrimRelease.SkyrimSE))
            written = back.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>().SingleOrDefault()?.Placement?.Position.X;
        Assert.True(written == 800f, $"[WH-1] the patch on disk must hold the second write: x 800 expected, got {written?.ToString() ?? "nothing"}; the writer said: {answer}");
        var x = prepared.Lookup(TiltedRefWorld.Ref)?.Ref?.Position.X;
        Assert.True(x == 700f, $"[WH-1] the preparation must answer from the content it hashed at its open: x 700 expected, got {x?.ToString() ?? "nothing"}");
        var again = WorldRead.Open(new[] { master, patch }, cache);
        var x2 = again.Lookup(TiltedRefWorld.Ref)?.Ref?.Position.X;
        Assert.True(again.Prepared == 1 && x2 == 800f,
            $"[WH-1] a later open must prepare the written patch again and read it: prepared {again.Prepared}, x {x2?.ToString() ?? "nothing"} (1, 800 expected)");
    }
}
