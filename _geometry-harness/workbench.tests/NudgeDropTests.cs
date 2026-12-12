using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Owner's decision 5 (yes, 2026-11-28): a proved batch drops its rejected objects and commits the proven rest. A
/// remaining object stays proven only on the proof's own evidence (no row of its emits names it with a dropped object, no route
/// window reaches both) and only when neither the dropped object's home nor its batch place lies within placement contact's reach
/// of the remaining object's proven place; every other must be proved again, and a commit writes only proven places.</summary>
[Trait("tier", "unit")]
public sealed class NudgeDropTests
{
    static FormKey K(int id) => FormKey.Factory($"{id:X6}:HcWbDrop.esp");
    // X is rejected; R1 is far from X; R2's place is 2 units from X's home; R3 touched X in the proof; R4 shares a route window
    // with X; R5's place is 2 units from X's batch place
    static readonly FormKey X = K(0xD01), R1 = K(0xD02), R2 = K(0xD03), R3 = K(0xD04), R4 = K(0xD05), R5 = K(0xD06);
    // the floor reads (2026-11-29): R6 shares a route check that read X's floor; R7 shares only R8's own check (a moved object's,
    // which counts for R8 alone); R8's and R9's own checks read X's floor
    static readonly FormKey R6 = K(0xD07), R7 = K(0xD08), R8 = K(0xD09), R9 = K(0xD0A);
    static readonly (FormKey Key, float Home, float Staged)[] Layout =
        { (X, 0, 50), (R1, 300, 310), (R2, -200, -22), (R3, 600, 610), (R4, 900, 905), (R5, 1200, 72),
          (R6, 1500, 1510), (R7, 1800, 1810), (R8, 2100, 2110), (R9, 2400, 2410) };

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    static NudgeScope Scope() => new(new[] { "HcWbDrop.esp" }, new[] { false }, new[] { Box(10) },
        Layout.Select(l => new NudgeScope.Entry(l.Key.ToString(), 0, "000800:Skyrim.esm", 0, new Vec3(l.Home, 0, 0), new Vec3(0, 0, 0), 1f, "000900:Skyrim.esm", true)).ToList(),
        Array.Empty<(string, string, Vec3)>(), Layout.Select(l => l.Key.ToString()).ToList(), "fixture", new[] { "000900:Skyrim.esm" });

    static RefPlacementEdit.Pose At(float x) => new(new Vec3(x, 0, 0), new Vec3(0, 0, 0), 1f);
    const string Proven = "moved 50 units east from where the load order places it; chosen by the app's quick check and proved by the probes; clear of the other object, still supported and no walking route cut";

    static (EditSession S, string Batch) Staged(params FormKey[] keys)
    {
        var s = new EditSession(Layout.Select(l => DisableTests.Drawn(l.Key, new Vec3(l.Home, 0, 0), new Vec3(0, 0, 0), 1f)));
        var batch = NudgeRule.BatchId("cell Fixture (000900:Skyrim.esm)");
        var ls = Layout.Where(l => keys.Contains(l.Key)).ToList();
        s.StageBatch(ls.Select(l => (l.Key, At(l.Staged), "moved; " + NudgeRule.QuickChosen)).ToList(), batch);
        Assert.True(s.UpdateBatch(batch, ls.ToDictionary(l => l.Key, l => l.Key == X ? "moved 50 units east from where the load order places it; " + NudgeRule.RejectedNote("it would make a new clash or leave something in the air") : Proven),
                                  ls.ToDictionary(l => l.Key, l => At(l.Staged))), "the fixture's proof words were not taken");
        return (s, batch);
    }

    static NudgeDropEvidence Evidence() => new(
        new HashSet<string>(StringComparer.Ordinal) { NudgeDropEvidence.Pair(R3.ToString(), X.ToString()) },
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["0aa001:skyrim.esm"] = new[] { R4.ToString().ToLowerInvariant(), X.ToString().ToLowerInvariant() } },
        null);

    [Fact]
    public void Dropping_the_rejected_keeps_only_what_the_proof_shows_a_return_cannot_reach()
    {
        var (s, batch) = Staged(X, R1, R2, R3, R4, R5);
        var plan = NudgeBatchDrop.Plan(s.BatchOf(batch), Evidence(), Scope());
        string Of(FormKey k) => plan.ProveAgain.FirstOrDefault(a => a.Key == k).Why ?? "stays proven";
        Assert.True(plan.Dropped.SequenceEqual(new[] { X }), $"the dropped objects must be the rejected one: [{string.Join(", ", plan.Dropped)}]");
        Assert.True(plan.StayProven.SequenceEqual(new[] { R1 }),
            $"only R1 may stay proven: kept [{string.Join(", ", plan.StayProven)}]; R2 {Of(R2)}; R3 {Of(R3)}; R4 {Of(R4)}; R5 {Of(R5)}");
        Assert.True(Of(R2).Contains("home", StringComparison.Ordinal) && Of(R3).Contains("touching", StringComparison.Ordinal)
                    && Of(R4).Contains("walking-route", StringComparison.Ordinal) && Of(R5).Contains("batch place", StringComparison.Ordinal),
            $"each object to prove again must say why: R2 {Of(R2)}; R3 {Of(R3)}; R4 {Of(R4)}; R5 {Of(R5)}");

        Assert.True(s.DropFromBatch(batch, plan), "the drop was refused on the batch as staged");
        Assert.True(!s.Pending.Any(e => e.Ref == X) && s.Current(X).Position.X == 0f, $"the rejected object is not back where the load order places it: at {s.Current(X).Position.X}");
        Assert.True(s.Pending.Last(e => e.Ref == R1).Nudge == Proven, "the object that stays proven lost its proof's words");
        foreach (var k in new[] { R2, R3, R4, R5 })
            Assert.True(s.Pending.Last(e => e.Ref == k).Nudge is { } n && NudgeRule.Unproven(n), $"{k} must be not yet proven after the drop: {s.Pending.Last(e => e.Ref == k).Nudge}");
        var refusal = NudgeRule.CommitRefusal(s.Net(), _ => false);
        Assert.True(refusal is not null && refusal.Contains("changed after it was checked", StringComparison.Ordinal), $"a commit with places to prove again must be refused: {refusal ?? "allowed"}");
    }

    static string L(FormKey k) => k.ToString().ToLowerInvariant();

    /// <summary>The route arm's evidence with its floor reads: J1 admitted R4 and X but read no floor under X; J2 admitted R6 and X
    /// and read X's floor; R8's own row admitted R7 and read X's floor; R9's own row read X's floor.</summary>
    static NudgeDropEvidence FloorEvidence(bool withFloor) => new(
        new HashSet<string>(StringComparer.Ordinal),
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["0aa001:skyrim.esm"] = new[] { L(R4), L(X) }, ["0aa002:skyrim.esm"] = new[] { L(R6), L(X) },
            [L(R8)] = new[] { L(R7), L(R8), L(X) }, [L(R9)] = new[] { L(R9) },
        }, null)
    {
        FloorFrom = !withFloor ? null : new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["0aa001:skyrim.esm"] = new[] { L(R4) }, ["0aa002:skyrim.esm"] = new[] { L(X) }, [L(R8)] = new[] { L(X) }, [L(R9)] = new[] { L(X), L(R9) },
            [L(R1)] = Array.Empty<string>(), [L(R7)] = Array.Empty<string>(),
        },
    };

    [Fact]
    public void With_the_floor_reads_only_a_route_check_that_counts_for_R_and_read_X_s_floor_sends_R_back()
    {
        var (s, batch) = Staged(X, R1, R4, R6, R7, R8, R9);
        var plan = NudgeBatchDrop.Plan(s.BatchOf(batch), FloorEvidence(withFloor: true), Scope());
        string Of(FormKey k) => plan.ProveAgain.FirstOrDefault(a => a.Key == k).Why ?? "stays proven";
        Assert.True(plan.StayProven.OrderBy(k => k.ID).SequenceEqual(new[] { R1, R4, R7 }),
            $"R1, R4 (its shared check read no floor under X) and R7 (it shares only R8's own check) must stay proven: kept [{string.Join(", ", plan.StayProven)}]; R4 {Of(R4)}; R6 {Of(R6)}; R7 {Of(R7)}; R8 {Of(R8)}; R9 {Of(R9)}");
        Assert.True(Of(R6).Contains("could change a floor the walking-route check of", StringComparison.Ordinal)
                    && Of(R8).Contains("own walking-route check", StringComparison.Ordinal) && Of(R9).Contains("own walking-route check", StringComparison.Ordinal),
            $"each object to prove again must say why: R6 {Of(R6)}; R8 {Of(R8)}; R9 {Of(R9)}");

        // a proof from before the floor reads: a shared window alone sends R back, as it always did
        var coarse = NudgeBatchDrop.Plan(s.BatchOf(batch), FloorEvidence(withFloor: false), Scope());
        Assert.True(coarse.ProveAgain.Select(a => a.Key).ToHashSet().SetEquals(new[] { R4, R6, R7, R8 }) && coarse.StayProven.OrderBy(k => k.ID).SequenceEqual(new[] { R1, R9 }),
            $"without the floor reads R4, R6, R7 and R8 prove again on their shared windows: kept [{string.Join(", ", coarse.StayProven)}], again [{string.Join(", ", coarse.ProveAgain.Select(a => a.Key))}]");
    }

    [Fact]
    public void The_floor_reads_are_used_only_when_both_route_runs_list_them()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-drop-floor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var f in new[] { "unpatched.json", "patched.json", "contact-unpatched.json", "contact-patched.json" }) File.WriteAllText(Path.Combine(dir, f), """{"Conflicts":[]}""");
            string Row(bool floor) => $$"""{"Judged":[{"FormKey":"{{R4}}","Cell":"C","Verdict":"Clipped","Navcut":false,"NearOf":["{{R4}}","{{X}}"]{{(floor ? $",\"FloorFrom\":[\"{R4}\"]" : "")}}}]}""";
            File.WriteAllText(Path.Combine(dir, "route-batch-unpatched.route-cut-rows.json"), Row(true));
            File.WriteAllText(Path.Combine(dir, "route-batch-patched.route-cut-rows.json"), Row(true));
            var both = NudgeDropEvidence.Read(dir);
            Assert.True(both.Unread is null && both.FloorFrom is { } ff && ff.GetValueOrDefault(L(R4)) is { } r4 && r4.SequenceEqual(new[] { L(R4) }),
                $"both runs list the floor reads: they must be read ({both.Unread ?? "read"}; {(both.FloorFrom is null ? "none" : string.Join("; ", both.FloorFrom.Select(kv => kv.Key + " " + string.Join("+", kv.Value))))})");
            File.WriteAllText(Path.Combine(dir, "route-batch-patched.route-cut-rows.json"), Row(false));
            Assert.True(NudgeDropEvidence.Read(dir).FloorFrom is null, "a run whose rows do not list the floor reads must leave the coarse rule in place");
            File.Delete(Path.Combine(dir, "route-batch-patched.route-cut-rows.json"));
            Assert.True(NudgeDropEvidence.Read(dir).FloorFrom is null, "the unpatched run alone never read a remaining object's own route where it was proved");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_commit_of_the_remainder_writes_only_proven_places()
    {
        var (s, batch) = Staged(X, R1);
        var plan = NudgeBatchDrop.Plan(s.BatchOf(batch), Evidence(), Scope());
        Assert.True(plan.StayProven.SequenceEqual(new[] { R1 }) && plan.ProveAgain.Count == 0, $"R1 must stay proven: {string.Join("; ", plan.ProveAgain.Select(a => a.Why))}");
        Assert.True(s.DropFromBatch(batch, plan), "the drop was refused");
        Assert.Null(NudgeRule.CommitRefusal(s.Net(), _ => false));
        var net = s.Net();
        Assert.True(net.Count == 1 && net[0].Ref == R1 && net[0].After.Position.X == 310f && net[0].Nudge == Proven,
            $"the commit must write R1 at its proven place and nothing else: [{string.Join(", ", net.Select(e => $"{e.Ref} at {e.After.Position.X}"))}]");
        Assert.Contains("commit writes only those 1", NudgeBatchDrop.Words("cell Fixture", plan), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_proof_s_evidence_nothing_stays_proven()
    {
        var (s, batch) = Staged(X, R1);
        var dir = Path.Combine(Path.GetTempPath(), "sw-drop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var none = NudgeDropEvidence.Read(dir);
            var plan = NudgeBatchDrop.Plan(s.BatchOf(batch), none, Scope());
            Assert.True(none.Unread is not null && plan.StayProven.Count == 0 && plan.ProveAgain.Single().Key == R1,
                $"with no emits on disk nothing may stay proven (unread: {none.Unread ?? "no"}; kept {plan.StayProven.Count})");
            File.WriteAllText(Path.Combine(dir, "unpatched.json"), $$"""{"Conflicts":[{"Kind":"OVERLAP","Necessary":[{"FormKey":"{{R1}}"}],"Alternative":[{"FormKey":"{{X}}"}]}]}""");
            foreach (var f in new[] { "patched.json", "contact-unpatched.json", "contact-patched.json" }) File.WriteAllText(Path.Combine(dir, f), """{"Conflicts":[]}""");
            var read = NudgeDropEvidence.Read(dir);
            var plan2 = NudgeBatchDrop.Plan(s.BatchOf(batch), read, Scope());
            Assert.True(read.Unread is null && read.Pairs.Contains(NudgeDropEvidence.Pair(R1.ToString(), X.ToString())) && plan2.StayProven.Count == 0,
                $"a row of the proof's emits naming R1 and X must keep R1 from staying proven (unread: {read.Unread ?? "no"}; pairs {read.Pairs.Count})");
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
