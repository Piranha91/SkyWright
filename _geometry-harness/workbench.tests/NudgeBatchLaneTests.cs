using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Gate D: the batch lane end to end over a fixture neighbourhood of boxes, judged by the real quick judge and staged
/// in the real session (GATE-2.md "not yet written", GATE-2-REVIEW.md finding 4): the batch's staged places never cross each
/// other or what the load order leaves where it stands; Abort during the search stages nothing; nothing staged says "resolved",
/// "clear of" or "still supported" before its proof; a mover with nothing clear within the cap hands its row to the other side.</summary>
[Trait("tier", "unit")]
public sealed class NudgeBatchLaneTests
{
    const string Cell = "000900:Skyrim.esm";
    const float Reach = NudgeRule.Cap + 30f;
    static FormKey K(int id) => FormKey.Factory($"{id:X6}:HcWbLane.esp");
    static readonly FormKey A = K(0xA01), O = K(0xA02), B = K(0xA03), P = K(0xA04);
    static readonly string[] Proven = { "resolved", "clear of", "still supported" };

    static TriangleSoup Box(float h)
    {
        var v = new Vector3[8];
        for (int i = 0; i < 8; i++) v[i] = new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h);
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return new TriangleSoup(v, f);
    }

    /// <summary>A crosses O (west of it) and B crosses P (east of it); A's nearest clear place is 8 east, and B's nearest place
    /// against A's old place (8 west) crosses A's new one.</summary>
    static readonly (FormKey Key, float X)[] Layout = { (A, 0), (O, -15), (B, 30), (P, 45) };

    static NudgeScope Scope()
    {
        var entries = Layout.Select(l => new NudgeScope.Entry(l.Key.ToString(), 0, "000800:Skyrim.esm", 0, new Vec3(l.X, 0, 0), new Vec3(0, 0, 0), 1f, Cell, true)).ToList();
        return new NudgeScope(new[] { "HcWbLane.esp" }, new[] { false }, new[] { Box(10) }, entries, Array.Empty<(string, string, Vec3)>(),
                              Layout.Select(l => l.Key.ToString()).ToList(), "fixture", new[] { Cell });
    }

    static RefPlacementEdit.Pose Home(FormKey k) => new(new Vec3(Layout.First(l => l.Key == k).X, 0, 0), new Vec3(0, 0, 0), 1f);

    static (EditSession S, NudgeBatchLane Lane) Setup(Func<FormKey, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose, string)>>? settle = null)
    {
        var s = new EditSession(Layout.Select(l => DisableTests.Drawn(l.Key, new Vec3(l.X, 0, 0), new Vec3(0, 0, 0), 1f)));
        var run = new NudgeBatchProofRun(new RecheckResult(new RowVerdict("r", "resolved", "repaired", "resolved"), Array.Empty<RowVerdict>(), "verdict : DIFFERENTIAL", Array.Empty<string>(), "one build", 1),
                                         "un.json", "pa.json", new Dictionary<FormKey, RouteArmResult>(), "population");
        var lane = new NudgeBatchLane((k, _) => settle?.Invoke(k) ?? (p => (p, "the drop found nothing below, so it keeps its height")),
            (moves, batch) => { s.StageBatch(moves, batch); return $"staged {moves.Count}"; },
            (edits, ct) => new TaskCompletionSource<NudgeBatchProofRun>().Task,           // the proof never ends in these tests
            (edits, ct) => Task.FromResult<IReadOnlyList<string>>(new[] { "Skyrim.esm", "HcWbLane.esp" }));
        return (s, lane);
    }

    static IReadOnlyList<NudgeMover> Movers() => new[] { new NudgeMover(A, new[] { O }, new[] { "row-a" }, 1), new NudgeMover(B, new[] { P }, new[] { "row-b" }, 2) };

    static Task<string> Run(NudgeBatchLane lane, EditSession s, CancellationToken ct, IReadOnlyList<NudgeMover>? movers = null)
        => lane.RunAsync("cell Fixture (000900:Skyrim.esm)", Scope(), movers ?? Movers(), Array.Empty<NudgeLeftAlone>(), Layout.ToDictionary(l => l.Key, l => Home(l.Key)),
                         _ => null, s.Net(), new Dictionary<string, Vec3>(), new HashSet<string>(), ct);

    static HashSet<string> Set(params FormKey[] k) => k.Select(x => x.ToString()).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public async Task The_batch_s_staged_places_never_cross_each_other_or_what_stays()
    {
        var (s, lane) = Setup();
        var said = await Run(lane, s, CancellationToken.None);
        var staged = s.Pending.ToDictionary(e => e.Ref, e => e.After.Position);
        Assert.True(staged.ContainsKey(A) && staged.ContainsKey(B), $"the lane staged [{string.Join(", ", staged.Keys)}] ({said}); both A and B have a clear place within the cap");
        var scope = Scope();
        // the fixture's premise (sabotage D2 found it too weak): B's nearest place against A's old place, 8 west at (22, 0), crosses
        // A's place 8 east at (8, 0)
        var (qb, _) = NudgeQuick.Prepare(scope, B.ToString(), Set(P), null, Reach, null, null);
        var (qb2, _) = NudgeQuick.Prepare(scope, B.ToString(), Set(P), null, Reach, new Dictionary<string, Vec3> { [A.ToString()] = new Vec3(8, 0, 0) }, null);
        Assert.True(NudgeJudgeRule.Word(qb!.Home, qb.PlaceAt(new Vec3(22, 0, 0))).Clear && !NudgeJudgeRule.Word(qb2!.Home, qb2.PlaceAt(new Vec3(22, 0, 0))).Clear,
            "the fixture's premise: (22, 0) is clear for B against A's old place and not against A's place at (8, 0)");
        foreach (var (k, others) in new[] { (A, Set(O)), (B, Set(P)) })
        {
            var moved = staged.Where(kv => kv.Key != k).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
            var (q, no) = NudgeQuick.Prepare(scope, k.ToString(), others, null, Reach, moved, null);
            var w = NudgeJudgeRule.Word(q!.Home, q.PlaceAt(staged[k]));
            Assert.True(w.Clear, $"{k} staged at ({staged[k].X}, {staged[k].Y}) is not clear at the batch's staged places: other hit {w.OtherHit}, new crossings [{string.Join(", ", w.NewCrossings.Select(c => c.Key))}]");
        }
    }

    [Fact]
    public async Task Abort_during_the_search_stages_nothing()
    {
        var (s, lane) = Setup();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        string said;
        try { said = await Run(lane, s, stop.Token); } catch (OperationCanceledException) { said = "stopped (thrown)"; }
        Assert.True(s.Pending.Count == 0, $"an aborted batch nudge staged [{string.Join(", ", s.Pending.Select(e => e.Ref))}] ({said}); nothing may be staged");
    }

    [Fact]
    public async Task Nothing_the_batch_stages_says_resolved_clear_of_or_still_supported_before_its_proof()
    {
        var (s, lane) = Setup();
        var said = await Run(lane, s, CancellationToken.None);
        Assert.True(s.Pending.Count > 0, $"the fixture's premise: the lane stages something ({said})");
        foreach (var e in s.Pending)
        {
            var line = s.Line(e, null);
            Assert.True(NudgeRule.Unproven(e.Nudge!), $"{e.Ref}'s staged note is not worded not yet proven: {e.Nudge}");
            foreach (var w in Proven) Assert.False(line.Contains(w, StringComparison.OrdinalIgnoreCase), $"{e.Ref}'s staged line says '{w}' before its proof: {line}");
        }
        foreach (var w in Proven) Assert.False(said.Contains(w, StringComparison.OrdinalIgnoreCase), $"the banner says '{w}' before the proof: {said}");
    }

    [Fact]
    public async Task A_mover_with_nothing_clear_within_the_cap_hands_its_row_to_the_other_side()
    {
        // every place of A falls 500 units on the drop (past the cap); O may move, and moves clear of A instead
        var (s, lane) = Setup(k => k == A ? p => (p with { Position = new Vec3(p.Position.X, p.Position.Y, p.Position.Z - 500) }, "fell 500 units") : null!);
        var said = await Run(lane, s, CancellationToken.None, new[] { new NudgeMover(A, new[] { O }, new[] { "row-a" }, 1) });
        Assert.True(s.Pending.Any(e => e.Ref == O) && !s.Pending.Any(e => e.Ref == A),
            $"A has no place within the cap, so its row's other object O moves instead; staged [{string.Join(", ", s.Pending.Select(e => e.Ref))}] ({said})");
    }

    // ---- owner's decision 9: a plugin's nudge asks before it moves other mods' objects ------------------------------------

    [Fact]
    public async Task A_plugin_nudge_asks_before_it_moves_other_mods_objects_and_on_No_leaves_their_rows_alone()
    {
        var asked = new List<string>();
        var (s, lane) = Setup();
        lane.Plugin = "HcWbLane.esp";
        lane.NotOwn = k => k == B ? "OtherMod.esp" : null;
        lane.Confirm = (q, ct) => { asked.Add(q); return Task.FromResult(false); };
        var said = await Run(lane, s, CancellationToken.None);
        Assert.True(asked.Count == 1, $"the nudge asked {asked.Count} time(s) before staging another mod's object; it must ask once ({said})");
        var q = asked[0];
        Assert.True(q.Contains("1 object from other mods", StringComparison.Ordinal) && q.Contains("1 of OtherMod.esp", StringComparison.Ordinal)
                    && q.Contains("leave those overlaps alone", StringComparison.Ordinal) && q.TrimEnd().EndsWith('?') && System.Text.RegularExpressions.Regex.Matches(q, @"[.?!]\s").Count == 0,
            $"the question must be one sentence naming how many objects, which mods own them and what No does: {q}");
        Assert.True(!s.Pending.Any(e => e.Ref == B) && s.Pending.Any(e => e.Ref == A),
            $"on No another mod's object was staged, or the plugin's own was not: staged [{string.Join(", ", s.Pending.Select(e => e.Ref))}]");
        Assert.True(lane.LeftAlone.FirstOrDefault(l => l.Key == B) is { } lb && lb.Why.Contains("OtherMod.esp", StringComparison.Ordinal) && lb.Why.Contains("left alone", StringComparison.Ordinal),
            $"on No the other mod's row must be left alone with the reason: {string.Join("; ", lane.LeftAlone.Select(l => $"{l.Key}: {l.Why}"))}");
        Assert.True(said.Contains("You left 1 object from another mod in place", StringComparison.Ordinal)
                    && !said.Contains("skipped", StringComparison.Ordinal) && !said.Contains("cannot be judged", StringComparison.Ordinal),
            $"the banner must count the objects left alone on No as other mods', not as objects that cannot be judged: {said}");

        var (s2, lane2) = Setup();
        lane2.Plugin = "HcWbLane.esp"; lane2.NotOwn = k => k == B ? "OtherMod.esp" : null;
        int asked2 = 0; lane2.Confirm = (q2, ct) => { asked2++; return Task.FromResult(true); };
        await Run(lane2, s2, CancellationToken.None);
        Assert.True(asked2 == 1 && s2.Pending.Any(e => e.Ref == B), "on Yes the other mod's object must be staged");

        var (s3, lane3) = Setup();
        lane3.Plugin = "HcWbLane.esp"; lane3.NotOwn = _ => null;
        int asked3 = 0; lane3.Confirm = (q3, ct) => { asked3++; return Task.FromResult(false); };
        await Run(lane3, s3, CancellationToken.None);
        Assert.True(asked3 == 0 && s3.Pending.Count(e => e.Ref == A || e.Ref == B) == 2, "a nudge moving only the plugin's own objects must not ask");
    }
}
