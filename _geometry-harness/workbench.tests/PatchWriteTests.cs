using HousecarlCore;
using SkyWright.Engine;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The write path end to end: the edit staged in the workbench, written by houseCARL's code compiled into the
/// app (rewritten from the server path at step 4), read back from the written file.</summary>
[Trait("tier", "integration")]
public class PatchWriteTests : IClassFixture<TiltedRefWorld>
{
    readonly TiltedRefWorld _w;
    public PatchWriteTests(TiltedRefWorld w) => _w = w;

    Task<PatchWriter> Start() => Task.FromResult(PatchWriter.OpenInProcess(
        new WriteTarget(_w.Instance, "Default", _w.DataDir, Path.Combine(_w.Instance, "mods")),
        Path.Combine(_w.Root, "hcdata-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { }));

    [Fact]
    public async Task A_staged_move_and_turn_is_written_as_one_override_whose_placement_reads_back_as_staged()
    {
        var before = new RefPlacementEdit.Pose(TiltedRefWorld.Pos, TiltedRefWorld.Rot, 1f);
        var after = before with
        {
            Position = new Vec3(700f, -300f, 90f),
            Rotation = RefPlacementEdit.Turned(TiltedRefWorld.Rot, System.Numerics.Vector3.UnitZ, 0.6f),
        };
        await using var w = await Start();
        var answer = await w.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, before, after) }, "WbReadback", dryRun: false);

        var written = Directory.GetFiles(Path.Combine(_w.Instance, "mods"), "WbReadback*.esp", SearchOption.AllDirectories);
        Assert.True(written.Length == 1, $"expected one written patch, found {written.Length}; the server said: {answer}");
        using var patch = SkyrimMod.CreateFromBinaryOverlay(written[0], SkyrimRelease.SkyrimSE);
        var refs = patch.EnumerateMajorRecords<IPlacedObjectGetter>().ToList();
        Assert.Single(refs);
        Assert.Equal(TiltedRefWorld.Ref, refs[0].FormKey);
        Assert.Contains(patch.ModHeader.MasterReferences, mr => mr.Master == TiltedRefWorld.Master);

        var (pos, rot) = await w.ReadPlacementAsync(TiltedRefWorld.Ref.ToString(), source: Path.GetFileName(written[0]));
        Assert.Equal(after.Position.X, pos.X, 3); Assert.Equal(after.Position.Y, pos.Y, 3); Assert.Equal(after.Position.Z, pos.Z, 3);
        // The written angles, rebuilt by the detectors' convention, are the rotation the preview drew.
        var drawn = SpatialOverlap.RefrRotation(after.Rotation);
        var back = SpatialOverlap.RefrRotation(rot);
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) Assert.Equal(drawn[r, c], back[r, c], 4);
    }

    // The lab-only guard's test is replaced by OutputFolderRuleTests and ManualWriteTests.H2a.

    [Fact]
    public async Task A_commit_is_refused_when_the_scene_drew_a_different_placement_than_the_server_reads()
    {
        var stale = new RefPlacementEdit.Pose(new Vec3(1f, 2f, 3f), TiltedRefWorld.Rot, 1f);
        await using var w = await Start();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            w.CommitAsync(new[] { new PendingEdit(TiltedRefWorld.Ref, stale, stale with { Position = new Vec3(9f, 9f, 9f) }) }, "WbStale", dryRun: true));
        Assert.Contains("not the same configuration", ex.Message);
    }
}
