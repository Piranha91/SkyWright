using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The banner after a commit (follow-up of 2026-11-28: after a batch commit it still said "Nothing is written until you
/// commit"): a real write puts <see cref="NudgeRule.WrittenBanner"/> on the banner, naming what was written and where, and no
/// sentence from before the write stands. That the commit path calls it is shown by the app's screenshot (RESULT.md).</summary>
[Trait("tier", "unit")]
public sealed class NudgeWrittenTests
{
    static FormKey K(int id) => FormKey.Factory($"{id:X6}:HcWbWritten.esp");
    static RefPlacementEdit.Pose At(float x) => new(new Vec3(x, 0, 0), new Vec3(0, 0, 0), 1f);

    [Fact]
    public void After_a_batch_commit_the_banner_says_what_was_written_and_nothing_from_before()
    {
        var batch = NudgeRule.BatchId("cell Fixture (000900:Skyrim.esm)");
        const string Proven = "moved 50 units east from where the load order places it; chosen by the app's quick check and proved by the probes; clear of the other object, still supported and no walking route cut";
        var written = new List<PendingEdit>
        {
            new(K(0xE01), At(0), At(50), Nudge: Proven, Batch: batch),
            new(K(0xE02), At(100), At(140), Nudge: Proven, Batch: batch),
            new(K(0xE03), At(200), At(230), Nudge: Proven, Batch: batch),
            new(K(0xE04), At(300), At(300), Disable: true),
            new(K(0xE05), At(400), At(420)),
        };
        var said = NudgeRule.WrittenBanner(written, "WbWritten.esp");
        Assert.True(said.StartsWith("Wrote 5 edits to WbWritten.esp", StringComparison.Ordinal)
                    && said.Contains("3 nudged", StringComparison.Ordinal)
                    && said.Contains("1 disabled", StringComparison.Ordinal) && said.Contains("1 moved by hand", StringComparison.Ordinal),
            "the banner must say how many edits went to which patch, and what they are: " + said);
        Assert.EndsWith("enable the patch in your mod manager.", said);
        Assert.DoesNotContain(". ", said);
        foreach (var stale in new[] { "nothing is written", "not yet proven", "until you commit", "The probes proved all" })
            Assert.True(!said.Contains(stale, StringComparison.OrdinalIgnoreCase), $"the banner after the write still says \"{stale}\": {said}");
    }
}
