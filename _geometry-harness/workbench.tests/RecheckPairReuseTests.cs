using Workbench;
using Xunit;

namespace WorkbenchTests;

[Trait("tier", "unit")]
public sealed class RecheckPairReuseTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "proof-pairs-" + Guid.NewGuid().ToString("N"));
    readonly RecheckPairReuse reuse = new();
    public RecheckPairReuseTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);
    RecheckPairReuse.Job Begin(string package = "folder:one", List<string>? args = null)
        => reuse.Prepare("overlapprobe", dir, dir, package, dir, args ?? new())!;
    RecheckPairReuse.Job Finish(string package = "folder:one")
    {
        var job = Begin(package); File.WriteAllText(job.Output, "completed pair answers");
        Assert.True(reuse.Complete(job, 0, package)); return job;
    }

    [Fact]
    public void Successful_baseline_answers_reach_patched_and_later_trials_with_fresh_output_names()
    {
        var baseline = Finish(); var args = new List<string> { "--population", "new-patch.json" };
        var patched = Begin(args: args);
        Assert.Equal(new[] { baseline.Output }, patched.Inputs);
        Assert.NotEqual(baseline.Output, patched.Output);
        Assert.Equal(new[] { "--population", "new-patch.json", "--pair-cache-read", baseline.Output, "--pair-cache-write", patched.Output }, args);
        File.WriteAllText(patched.Output, "patched answers"); Assert.True(reuse.Complete(patched, 0, "folder:one"));
        Assert.Equal(new[] { baseline.Output, patched.Output }, Begin().Inputs);
    }

    [Theory]
    [InlineData("contactprobe", true, false)]
    [InlineData("overlapprobe", false, false)]
    [InlineData("overlapprobe", true, true)]
    public void Other_probes_historical_builds_and_adapter_owned_caches_keep_their_commands(string probe, bool local, bool own)
    {
        var args = own ? new List<string> { "--pair-cache-read", "adapter.gz" } : new List<string> { "--emit", "rows.json" };
        var original = args.ToArray();
        Assert.Null(reuse.Prepare(probe, dir, local ? dir : dir + "-old", "folder:one", dir, args));
        Assert.Equal(original, args);
    }

    [Fact]
    public void Complete_package_identity_separates_inputs_and_rebuilds_never_publish()
    {
        var original = Finish(); Assert.Empty(Begin("folder:two").Inputs);
        var rebuilding = Begin(); File.WriteAllText(rebuilding.Output, "answers during rebuild");
        Assert.False(reuse.Complete(rebuilding, 0, "folder:two"));
        Assert.Equal(new[] { original.Output }, Begin().Inputs);
    }

    [Fact]
    public void Failed_aborted_missing_or_empty_outputs_never_publish()
    {
        var failed = Begin(); File.WriteAllText(failed.Output, "looks complete");
        Assert.False(reuse.Complete(failed, 3, failed.Package));
        var aborted = Begin(); File.WriteAllText(aborted.Output, "unfinished"); // cancellation never calls Complete
        Assert.False(reuse.Complete(Begin(), 0, "folder:one"));
        var empty = Begin(); File.WriteAllText(empty.Output, ""); Assert.False(reuse.Complete(empty, 0, empty.Package));
        Assert.Empty(Begin().Inputs);
    }

    [Fact]
    public void Same_length_changed_bytes_and_missing_files_are_misses()
    {
        var changed = Finish(); File.WriteAllText(changed.Output, "COMPLETED pair answers");
        Assert.Empty(Begin().Inputs);
        var missing = Finish(); File.Delete(missing.Output); Assert.Empty(Begin().Inputs);
    }

    [Fact]
    public void A_change_after_inputs_were_offered_refuses_the_proof()
    {
        var old = Finish(); var running = Begin(); RecheckPairReuse.VerifyInputs(running);
        File.WriteAllText(old.Output, "COMPLETED pair answers");
        Assert.Throws<InvalidOperationException>(() => RecheckPairReuse.VerifyInputs(running));
        File.Delete(old.Output);
        Assert.Throws<InvalidOperationException>(() => RecheckPairReuse.VerifyInputs(running));
    }

    [Fact]
    public void Session_receipts_are_bounded_without_deleting_proof_artifacts()
    {
        var jobs = Enumerable.Range(0, RecheckPairReuse.MaxFiles + 2).Select(_ => Finish()).ToArray();
        Assert.Equal(jobs.Skip(2).Select(j => j.Output), Begin().Inputs);
        Assert.All(jobs, j => Assert.True(File.Exists(j.Output)));
    }

    [Fact]
    public void Oversized_artifact_is_not_offered_and_prior_inputs_are_kept()
    {
        var prior = Finish(); var large = Begin();
        using (var f = File.Create(large.Output)) f.SetLength(RecheckPairReuse.MaxBytes + 1);
        Assert.False(reuse.Complete(large, 0, large.Package));
        Assert.Equal(new[] { prior.Output }, Begin().Inputs);
    }

    [Fact]
    public void Verified_scan_answers_are_available_to_the_first_arm_only_for_the_same_package()
    {
        var p = Path.Combine(dir, "scan.pair-results.jsonl.gz"); File.WriteAllText(p, "scan answers");
        var receipt = new RecheckPairReuse.Receipt("folder:scan", p, RecheckDelta.Sha256Of(p), new FileInfo(p).Length);
        Assert.True(reuse.Offer(receipt)); Assert.True(reuse.Offer(receipt));
        Assert.Equal(new[] { p }, Begin("folder:scan").Inputs);
        Assert.Empty(Begin("folder:different").Inputs);
        File.WriteAllText(p, "SCAN answers");
        Assert.False(reuse.Offer(receipt)); Assert.Empty(Begin("folder:scan").Inputs);
    }

    [Fact]
    public void Offering_the_original_scan_again_does_not_evict_later_proof_receipts()
    {
        var scan = Finish();
        var receipt = new RecheckPairReuse.Receipt(scan.Package, scan.Output, RecheckDelta.Sha256Of(scan.Output), new FileInfo(scan.Output).Length);
        var later = Finish(); Assert.True(reuse.Offer(receipt));
        Assert.Equal(new[] { scan.Output, later.Output }, Begin().Inputs);
    }
}
