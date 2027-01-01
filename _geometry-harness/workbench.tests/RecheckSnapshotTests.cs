using System.Text.Json;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Proposal 03 R1: each way two runs can fail to be one proof of one patch, with emits built by hand, so every branch of
/// <see cref="RecheckSnapshot.Unbound"/> is reached even where a probe's own guard would fire first in a real run.</summary>
[Trait("tier", "unit")]
public sealed class RecheckSnapshotTests : IDisposable
{
    const string PatchSha = "aaaa000000000000000000000000000000000000000000000000000000000001";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-wb-snap-" + Guid.NewGuid().ToString("N"));
    public RecheckSnapshotTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    string Population(string patchSha = PatchSha)
    {
        var p = Path.Combine(_dir, "population-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        File.WriteAllText(p, JsonSerializer.Serialize(new { mods = Array.Empty<object>(), plugins = new[] { new { name = "WbP.esp", path = "x", sha256 = patchSha } }, schema = 1, targets = new[] { "WbP.esp" } }));
        return p;
    }

    static ConfigPlugin P(string name, string sha) => new(name, "C:\\" + name, sha, 1, "Data", false, false, Array.Empty<string>());
    static readonly ConfigPlugin[] Order = { P("Skyrim.esm", "11"), P("Mod.esp", "22") };

    static ConflictFile Emit(IEnumerable<ConfigPlugin> plugins, string population, string policy = "policy-1")
        => new("overlapprobe", "i", "t", Array.Empty<Conflict>(), Population: population, State: "baseline", MeasurementPolicy: policy,
               Configuration: new ConfigurationIdentity(1, "f", "candidate:x", plugins.ToList(), Array.Empty<ConfigProvider>(), Array.Empty<ConfigOverlay>(),
                                                        population, "baseline", Array.Empty<string>(), new Dictionary<string, string>()));

    static string Pop(string populationFile) => PopulationRules.Identity("load-time", RecheckDelta.Sha256Of(populationFile));
    static readonly PatchDelta Delta = new("WbP.esp", PatchSha, Array.Empty<DeltaRef>(), Array.Empty<string>(), Array.Empty<string>());

    (ConflictFile Un, ConflictFile Pa) Pair(string pop, string? patchSha = null, IEnumerable<ConfigPlugin>? patchedOrder = null, string? patchedPolicy = null, string? patchedPop = null)
        => (Emit(Order, pop), Emit((patchedOrder ?? Order).Append(P("WbP.esp", patchSha ?? PatchSha)), patchedPop ?? pop, patchedPolicy ?? "policy-1"));

    [Fact]
    public void Two_runs_of_one_load_order_and_the_patch_appended_are_bound()
    {
        var pf = Population();
        var (u, p) = Pair(Pop(pf));
        Assert.Null(RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    /// <summary>doorprobe takes no population file: it reads every door, so its runs are bound by the order and the patch alone.
    /// A probe that does take one is still refused without it.</summary>
    [Theory]
    [InlineData("doorprobe", true)]
    [InlineData("overlapprobe", false)]
    public void Only_a_probe_that_reads_the_whole_order_is_bound_without_a_population(string probe, bool bound)
    {
        var (u, p) = Pair("load-time");
        Assert.Equal(bound, RecheckSnapshot.Unbound(u with { Probe = probe }, p with { Probe = probe }, Delta, Population()) is null);
    }

    [Fact]
    public void A_patched_run_that_hashed_other_bytes_is_refused()
    {
        var pf = Population();
        var (u, p) = Pair(Pop(pf), patchSha: "bbbb0000000000000000000000000000000000000000000000000000000000ff");
        Assert.Contains("measured WbP.esp with content bbbb00000000", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    [Fact]
    public void A_patched_run_that_did_not_load_the_patch_last_is_refused()
    {
        var pf = Population();
        var (u, _) = Pair(Pop(pf));
        var p = Emit(Order.Append(P("Other.esp", PatchSha)), Pop(pf));
        Assert.Contains("did not load WbP.esp last", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    [Fact]
    public void Runs_of_load_orders_that_differ_beyond_the_patch_are_refused()
    {
        var pf = Population();
        var (u, p) = Pair(Pop(pf), patchedOrder: new[] { P("Skyrim.esm", "11"), P("Mod.esp", "23") });
        Assert.Contains("different load orders beyond the patch", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    [Fact]
    public void Runs_under_different_policies_are_refused()
    {
        var pf = Population();
        var (u, p) = Pair(Pop(pf), patchedPolicy: "policy-2");
        Assert.Contains("different policies", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    [Fact]
    public void A_run_of_another_population_is_refused()
    {
        var pf = Population();
        var (u, p) = Pair(Pop(pf), patchedPop: "load-time+population:000000000000");
        Assert.Contains("the patched overlapprobe run measured population", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    /// <summary>The population file is the one both runs name, but it records other bytes for the patch than the ones read back.</summary>
    [Fact]
    public void A_population_naming_other_patch_bytes_is_refused()
    {
        var pf = Population("cccc0000000000000000000000000000000000000000000000000000000000ff");
        var (u, p) = Pair(Pop(pf));
        Assert.Contains("the population written for the proof names WbP.esp with content cccc00000000", RecheckSnapshot.Unbound(u, p, Delta, pf));
    }

    static ArmReceipt Arm(string probe, string label, params (string Key, long N)[] unjudged)
        => new(probe, label, "e", "s", "d", "f", "p", null, true, unjudged.Sum(u => u.N), null) { UnjudgedBy = unjudged.ToDictionary(u => u.Key, u => u.N) };

    /// <summary>R3: an arm that judges less under the patch than before lost judgeability; the same or fewer is not a loss.</summary>
    [Fact]
    public void An_arm_that_judges_less_under_the_patch_lost_judgeability()
    {
        var lost = RecheckSnapshot.Lost(new[]
        {
            Arm("overlapprobe", "unpatched", ("candidate refs: NoGeometry", 3)), Arm("overlapprobe", "patched", ("candidate refs: NoGeometry", 4)),
            Arm("contactprobe", "unpatched", ("hosts: partial", 2)), Arm("contactprobe", "patched", ("hosts: partial", 1)),
        });
        Assert.Equal(new[] { "Object overlap · Additional items unchecked with the patch — 1 placed object (no shape to test)" }, lost);   // R126: never the key
        Assert.Empty(RecheckSnapshot.Lost(new[] { Arm("overlapprobe", "unpatched", ("a", 2)), Arm("overlapprobe", "patched", ("a", 2)) }));
        Assert.Single(RecheckSnapshot.Lost(new[] { Arm("overlapprobe", "unpatched"), Arm("overlapprobe", "patched", ("new kind", 1)) }));
    }

    /// <summary>R126: raw coverage keys reached the screen on the recheck path ("2 more contact pairs: Unmeasured").</summary>
    [Fact]
    public void Lost_judgeability_is_said_in_the_modders_words()
    {
        var lost = RecheckSnapshot.Lost(new[]
        {
            Arm("contactprobe", "unpatched", ("contact pairs: Unmeasured", 1)), Arm("contactprobe", "patched", ("contact pairs: Unmeasured", 3), ("contact pairs: SomeNewKey", 1)),
        });
        Assert.Equal(new[] { "Object support · Additional items unchecked with the patch — 2 object pairs (a contact not measured), 1 object pair (unrecognized reason)" }, lost);
        Assert.DoesNotContain("Unmeasured", string.Join(" ", lost));
    }

    /// <summary>R3: a lost arm refuses a proof a nudge words, and withholds "resolved" from the re-check after a commit.</summary>
    [Fact]
    public void Lost_judgeability_refuses_a_nudge_proof_and_withholds_resolved_after_a_commit()
    {
        var lost = new ProofCoverage(4, 0, 5, null) { Lost = new[] { "overlapprobe could not judge under the patch 1 more x" } };
        var clean = new ProofCoverage(4, 0, 4, null);
        Assert.Contains("not confirmed: overlapprobe could not judge", Recheck.LostRefusal(true, lost, "w"));
        Assert.Null(Recheck.LostRefusal(false, lost, "w"));
        Assert.Null(Recheck.LostRefusal(true, clean, "w"));
        var plain = new RecheckResult(new RowVerdict("open", "resolved", "repaired", "resolved."), Array.Empty<RowVerdict>(), "verdict", Array.Empty<string>(), "b", 1);
        Assert.DoesNotContain("not called resolved", Recheck.Banner(plain with { Coverage = clean }));
        Assert.Contains("resolved, but part of what the patch changed was not measured", Recheck.Banner(plain with { Coverage = lost }));
        var nudge = plain with { Nudged = "000810:HcWbWorld.esm", ContactNew = Array.Empty<RowVerdict>(), Route = new RouteArmResult("held", "no route cut", Array.Empty<string>()) };
        Assert.Equal("resolved", Recheck.NudgeOutcome(nudge with { Coverage = clean }));
        Assert.StartsWith("not called resolved: part of what the patch changed was not measured", Recheck.NudgeOutcome(nudge with { Coverage = lost }));
        Assert.Contains("not called resolved", Recheck.NudgeBanner(nudge with { Coverage = lost }, k => k));
    }

    [Fact]
    public void Two_probes_that_measured_different_load_orders_are_not_one_proof()
    {
        var pf = Population();
        var a = Emit(Order, Pop(pf)); var b = Emit(new[] { P("Skyrim.esm", "11") }, Pop(pf)) with { Probe = "contactprobe" };
        Assert.Contains("overlapprobe and contactprobe measured different load orders", RecheckSnapshot.SameSnapshot(a, b));
        Assert.Null(RecheckSnapshot.SameSnapshot(a, Emit(Order, Pop(pf))));
    }
}
