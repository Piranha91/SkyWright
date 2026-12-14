using System.Reflection;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Gate D: a cell's or a plugin's overlap rows nudged as one batch (C:/hc-runs/2026-11-28-nudge-gate-d/GATE-1.md,
/// GATE-1-REVIEW.md). The real session, session file, refusal, proof and route rules: which object of each row moves; what the
/// batch starts from (staged moves and disables outside it); one Undo takes the whole batch back; a batch is saved and restored
/// whole or not at all; a batch not yet proven, rejected or changed after its proof is refused at commit in one sentence; a
/// rejection is attributed to its object and only it; a proof that fails as a whole leaves every line unproven; the master
/// count is refused past Mutagen's limit. The quick judge's batch rules are SkyWright.Engine.Tests' NudgeBatchTests.</summary>
[Trait("tier", "unit")]
public sealed class NudgeBatchTests
{
    static RefPlacementEdit.Pose P(float x, float y, float z) => new(new Vec3(x, y, z), new Vec3(0, 0, 0), 1f);
    static FormKey K(int id, string plugin = "HcWbBatch.esp") => FormKey.Factory($"{id:X6}:{plugin}");
    static readonly FormKey A = K(0xA01), B = K(0xA02), C = K(0xA03), D = K(0xA04), Outside = K(0xA05), Gone = K(0xA06);
    static readonly string Unproven = "moved 8 units (8 west) from where the load order places it; " + NudgeRule.QuickChosen;
    static readonly string[] Proven = { "resolved", "clear of", "still supported" };

    static EditSession Session(params FormKey[] keys)
        => new(keys.Select((k, i) => DisableTests.Drawn(k, new Vec3(i * 100, 0, 0), new Vec3(0, 0, 0), 1f)));

    static IReadOnlyList<(FormKey, RefPlacementEdit.Pose, string)> Moves(EditSession s, string note, params FormKey[] keys)
        => keys.Select(k => (k, s.Current(k) with { Position = new Vec3(s.Current(k).Position.X - 8, s.Current(k).Position.Y, s.Current(k).Position.Z) }, note)).ToList();

    static bool OneSentence(string s) => s.TrimEnd().EndsWith('.') && Regex.Matches(s, @"\.\s").Count == 0;

    // ---- which object moves (GATE-1.md section 1; Q2 accepted) ----------------------------------------------------------

    [Fact]
    public void The_mover_is_the_row_s_necessary_record_unless_it_is_refused_and_a_plugin_batch_moves_the_plugin_s_object()
    {
        FormKey P1 = K(0xB01), Q1 = K(0xB02), Q2 = K(0xB03), R = K(0xB04), S = K(0xB05), T = K(0xB06), U = K(0xB07);
        var refused = new Dictionary<FormKey, string> { [R] = $"{R} is a door, so a nudge does not move it.", [T] = $"{T} is a marker, so a nudge does not move it.", [U] = $"{U} has a move staged, and an object takes one fix." };
        var rows = new[] { new NudgeBatchRow("r1", P1, Q1, 1), new NudgeBatchRow("r2", R, S, 2), new NudgeBatchRow("r3", T, U, 3), new NudgeBatchRow("r5", P1, Q2, 5) };
        var (movers, left) = NudgeBatchPlan.Movers(rows, k => refused.GetValueOrDefault(k));
        string Said() => $"movers [{string.Join("; ", movers.Select(m => $"{m.Key} clear of {string.Join("+", m.Others)}"))}], left alone [{string.Join("; ", left.Select(l => $"{l.Key}: {l.Why}"))}]";
        Assert.True(movers.Count == 2 && movers.Any(m => m.Key == P1 && m.Others.ToHashSet().SetEquals(new[] { Q1, Q2 })) && movers.Any(m => m.Key == S && m.Others.SequenceEqual(new[] { R })),
            $"the Necessary record P1 moves once, clear of both its others, and S moves for the refused door R: {Said()}");
        Assert.True(left.Count == 2 && left.Any(l => l.Key == T && l.Why == refused[T]) && left.Any(l => l.Key == U && l.Why == refused[U]) && !movers.Any(m => m.Key == R || m.Key == T || m.Key == U),
            $"a row whose two objects are both refused is left alone, each with its own sentence, and no refused object moves: {Said()}");
        // a plugin batch: the plugin's object moves when only one side is the plugin's
        FormKey X = K(0xC01, "Other.esp"), Y = K(0xC02, "Plug.esp");
        var (pm, _) = NudgeBatchPlan.Movers(new[] { new NudgeBatchRow("r4", X, Y, 1) }, _ => null, k => k.ModKey.FileName == "Plug.esp");
        Assert.True(pm.Count == 1 && pm[0].Key == Y, $"a plugin batch of Plug.esp moves the plugin's object Y of a row whose Necessary record is another plugin's; it moved [{string.Join(", ", pm.Select(m => m.Key))}]");
    }

    // ---- what the batch starts from (review finding 2) ------------------------------------------------------------------

    [Fact]
    public void A_batch_starts_from_the_staged_moves_and_disables_outside_it()
    {
        var s = Session(A, Outside, Gone);
        s.Stage(Outside, P(150, 20, 0) with { Rotation = new Vec3(0, 0, 1) });                      // a manual move outside the batch
        s.StageDisable(Gone);                                 // a staged disable outside the batch
        var (moved, removed, placements) = NudgeBatchPlan.Seed(s, new HashSet<FormKey> { A });
        Assert.True(moved.TryGetValue(Outside.ToString(), out var at) && at.X == 150 && at.Y == 20,
            $"an object staged elsewhere outside the batch must be judged where it is staged (150, 20); the batch's places hold [{string.Join(", ", moved.Select(m => $"{m.Key} at {m.Value.X},{m.Value.Y}"))}]");
        Assert.True(removed.Contains(Gone.ToString()) && !moved.ContainsKey(Gone.ToString()),
            $"an object staged to be disabled must leave the neighbourhood; removed holds [{string.Join(", ", removed)}]");
        Assert.Equal(new Vec3(0, 0, 1), placements[Outside.ToString()].Rotation);
        Assert.False(moved.ContainsKey(A.ToString()), "an object of the batch itself is not a place to start from");
    }

    [Fact]
    public void A_proven_nudge_becomes_unproven_when_another_staged_pose_changes()
    {
        var s = Session(A, Outside); var at = P(-8, 0, 0);
        s.Stage(A, at, Unproven);
        Assert.True(s.UpdateNudge(A, at, "resolved; clear of the other object and still supported"));
        s.Stage(Outside, P(30, 0, 0) with { Rotation = new Vec3(0, 0, 1) });
        Assert.True(NudgeRule.Unproven(s.Net().Single(e => e.Ref == A).Nudge!));
    }

    [Fact]
    public void A_staged_other_in_a_batch_row_remains_part_of_the_seed()
    {
        var s = Session(A, Outside);
        s.Stage(Outside, P(30, 20, 0) with { Rotation = new Vec3(0, 0, 1) });
        var (movers, _) = NudgeBatchPlan.Movers(new[] { new NudgeBatchRow("row", A, Outside, 0) }, k => NudgeRule.OneFix(s, k));
        var seed = NudgeBatchPlan.Seed(s, movers.Select(m => m.Key).ToHashSet());
        Assert.Single(movers); Assert.Equal(A, movers[0].Key);
        Assert.Equal(new Vec3(0, 0, 1), seed.Placements[Outside.ToString()].Rotation);
    }

    // ---- one undo (GATE-1.md section 4) ---------------------------------------------------------------------------------

    [Fact]
    public void One_undo_reverts_the_whole_batch_and_only_it()
    {
        var s = Session(A, B, C, D);
        s.Stage(D, P(300, 30, 0));                                       // a single edit before the batch
        s.StageBatch(Moves(s, Unproven, A, B, C), "batch-1");
        var undone = s.Undo();
        Assert.True(s.Pending.Count == 1 && s.Pending[0].Ref == D,
            $"one Undo after a batch of three left [{string.Join(", ", s.Pending.Select(e => e.Ref))}]; it must take back all three and keep the single edit before it");
        foreach (var (k, x) in new[] { (A, 0f), (B, 100f), (C, 200f) })
            Assert.True(s.Current(k).Position.X == x, $"{k} is at {s.Current(k).Position.X} after the batch's Undo, not back at {x}");
    }

    // ---- save and restore, whole or not at all --------------------------------------------------------------------------

    static SessionData Saved(EditSession s) => new("plan", "baseline", null, null, null, SessionFile.StagedOf(s), Array.Empty<SavedWritten>());

    static SessionData RoundTrip(SessionData d)
    {
        var path = Path.Combine(Path.GetTempPath(), "skywright-batch-tests", "session-" + Guid.NewGuid().ToString("N") + ".json");
        SessionFile.Write(path, d);
        try { return SessionFile.Read(path)!; } finally { File.Delete(path); }
    }

    [Fact]
    public void A_batch_survives_a_session_save_and_restore_as_one_batch_not_yet_proven()
    {
        var s = Session(A, B, C);
        s.StageBatch(Moves(s, Unproven, A, B, C), "batch-1");
        var fresh = Session(A, B, C);
        SessionFile.Restore(fresh, RoundTrip(Saved(s)), (_, _) => null);
        Assert.True(fresh.Pending.Count == 3 && fresh.Pending.All(e => e.Batch == "batch-1"),
            $"restored [{string.Join(", ", fresh.Pending.Select(e => $"{e.Ref} batch {e.Batch ?? "none"}"))}]; all three must come back as batch-1");
        Assert.True(fresh.Undo() is not null && fresh.Pending.Count == 0, $"one Undo of the restored batch left {fresh.Pending.Count} edit(s)");
    }

    [Fact]
    public void A_batch_whose_member_changed_is_restored_not_at_all_and_one_sentence_names_it()
    {
        var s = Session(A, B, C);
        s.StageBatch(Moves(s, Unproven, A, B, C), "batch-1");
        // reopened with B placed elsewhere by the load order now
        var fresh = new EditSession(new[] { DisableTests.Drawn(A, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f), DisableTests.Drawn(B, new Vec3(555, 0, 0), new Vec3(0, 0, 0), 1f),
                                            DisableTests.Drawn(C, new Vec3(200, 0, 0), new Vec3(0, 0, 0), 1f) });
        var notes = SessionFile.Restore(fresh, RoundTrip(Saved(s)), (_, _) => null);
        Assert.True(fresh.Pending.Count == 0, $"a batch one of whose objects changed was restored in part: [{string.Join(", ", fresh.Pending.Select(e => e.Ref))}]");
        Assert.True(notes.Any(n => n.Contains(B.ToString()) && OneSentence(n)), $"no one sentence names {B}: [{string.Join(" | ", notes)}]");
    }

    // ---- commit (GATE-1.md section 7) -----------------------------------------------------------------------------------

    [Fact]
    public void A_batch_not_yet_proven_rejected_or_changed_after_its_proof_is_refused_at_commit_in_one_sentence()
    {
        var s = Session(A, B, C);
        s.StageBatch(Moves(s, Unproven, A, B, C), "batch-1");
        var running = NudgeRule.CommitRefusal(s.Net(), _ => true);
        Assert.True(running is not null && OneSentence(running) && running.Contains("wait for the checks", StringComparison.Ordinal) && running.Contains("Patch not written", StringComparison.Ordinal) && running.Contains("3 objects", StringComparison.Ordinal),
            $"a batch of 3 not yet proven was refused as: {running ?? "allowed"}; expected one sentence naming the batch (3 objects) and asking the user to wait for the checks");
        var rejected = Session(A, B, C);
        var notes = new[] { "moved; " + NudgeRule.Words(true), "moved; " + NudgeRule.RejectedNote("it would block a walking route"), "moved; " + NudgeRule.Words(true) };
        rejected.StageBatch(new[] { A, B, C }.Select((k, i) => (k, P(i * 100 - 8, 0, 0), notes[i])).ToList(), "batch-2");
        var r = NudgeRule.CommitRefusal(rejected.Net(), _ => false);
        Assert.True(r is not null && OneSentence(r) && r.Contains("1 of 3", StringComparison.Ordinal) && r.Contains("Patch not written", StringComparison.Ordinal) && r.Contains("Drop rejected moves", StringComparison.Ordinal),
            $"a batch with one rejected place was refused as: {r ?? "allowed"}; expected one sentence reporting 1 of 3 failed moves and offering Drop rejected moves");
        // a proven batch one of whose objects is reverted: the rest were judged against its batch place, so they are unproven again
        var changed = Session(A, B, C);
        changed.StageBatch(new[] { A, B, C }.Select((k, i) => (k, P(i * 100 - 8, 0, 0), NudgeRule.ProvedNote("8 units", "", true))).ToList(), "batch-3");
        Assert.Null(NudgeRule.CommitRefusal(changed.Net(), _ => false));
        changed.Revert(B);
        var c = NudgeRule.CommitRefusal(changed.Net(), _ => false);
        Assert.True(c is not null && OneSentence(c) && c.Contains("Patch not written", StringComparison.Ordinal) && c.Contains("changed after the check", StringComparison.Ordinal),
            $"a proven batch one of whose objects was reverted was refused as: {c ?? "allowed"}; the rest must be proved again");
    }

    [Fact]
    public void A_press_of_Nudge_on_one_object_of_a_staged_batch_is_refused_in_one_sentence()
    {
        var s = Session(A, B);
        s.StageBatch(Moves(s, Unproven, A, B), "batch-1");
        var (action, refusal) = NudgeRule.Press(s, A);
        Assert.True(action == "refused" && refusal is not null && OneSentence(refusal) && refusal.Contains("undo", StringComparison.OrdinalIgnoreCase),
            $"a press on one object of a staged batch gave {action}: {refusal}; it must be refused (revert it to nudge it alone, or undo the batch)");
    }

    // ---- the proof, per object (GATE-1.md section 5) --------------------------------------------------------------------

    /// <summary>An overlap emit with <paramref name="rows"/>, and the predicates a patched run carries for the base's rows it no
    /// longer lists (<paramref name="gone"/>: re-measured Gone, as the probe's --base carries them).</summary>
    static string Emit(string dir, string name, (FormKey A, FormKey B)[] gone, params (FormKey A, FormKey B, string Physical)[] rows)
    {
        var path = Path.Combine(dir, name);
        var cs = string.Join(",\n", rows.Select(r => $$"""{ "Kind": "OVERLAP", "A": "a", "B": "b", "Summary": "s", "Necessary": [ { "FormKey": "{{r.A}}", "Role": "placed-ref", "Physical": "{{r.Physical}}" } ], "Alternative": [ { "FormKey": "{{r.B}}", "Role": "placed-ref" } ] }"""));
        var ps = string.Join(",\n", rows.Select(r => (r.A, r.B, r.Physical)).Concat(gone.Select(g => (g.A, g.B, Physical: "Gone"))).Select(r => $$"""{ "Kind": "OVERLAP", "A": "a", "B": "b", "FormKey": "{{r.A}}", "Other": "{{r.B}}", "Physical": "{{r.Physical}}" }"""));
        File.WriteAllText(path, $$"""{ "Conflicts": [ {{cs}} ], "Predicates": [ {{ps}} ] }""");
        return path;
    }

    [Fact]
    public void A_rejection_is_attributed_to_its_object_and_only_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "skywright-batch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        FormKey a = K(0xD01), b = K(0xD02), c = K(0xD03), z = K(0xD09);
        // unpatched: the three batch rows hold. patched: all three gone, and a new crossing of B with Z
        var un = Emit(dir, "unpatched.json", Array.Empty<(FormKey, FormKey)>(), (A, a, "Holds"), (B, b, "Holds"), (C, c, "Holds"));
        var pa = Emit(dir, "patched.json", new[] { (A, a), (B, b), (C, c) }, (B, z, "Holds"));
        var credited = HarnessShared.DifferentialRows.Credit(HarnessShared.ConflictIo.Read(un), HarnessShared.ConflictIo.Read(pa));
        string Id(FormKey x, FormKey y) => HarnessShared.ConflictIo.RowIdentity("OVERLAP", x.ToString(), y.ToString(), "a");
        var whole = new RecheckResult(RecheckRule.Of(credited, Id(A, a)), RecheckRule.NewRows(credited), "verdict : DIFFERENTIAL", Array.Empty<string>(), "one build", 100,
                                      ContactNew: Array.Empty<RowVerdict>());
        var movers = new[] { new NudgeMover(A, new[] { a }, new[] { Id(A, a) }, 1), new NudgeMover(B, new[] { b }, new[] { Id(B, b) }, 2), new NudgeMover(C, new[] { c }, new[] { Id(C, c) }, 3) };
        var held = new RouteArmResult("held", "no walking route cut", Array.Empty<string>());
        var per = NudgeBatchProof.PerObject(whole, un, pa, movers, movers.ToDictionary(m => m.Key, _ => held), "population: 1 plugin(s)");
        var words = movers.ToDictionary(m => m.Key, m => NudgeProofRule.Verdict(per[m.Key]).Word);
        string Said() => string.Join(", ", words.Select(w => $"{w.Key}: {w.Value}"));
        Assert.True(words[B] == "new conflict", $"B's place made a new crossing with Z, and B's word is not a rejection: {Said()}");
        Assert.True(words[A] == "clear" && words[C] == "clear", $"only B's new crossing was found, and A or C took it too: {Said()}");
    }

    [Fact]
    public void A_new_crossing_between_two_moved_objects_is_attributed_to_both()
    {
        var dir = Path.Combine(Path.GetTempPath(), "skywright-batch-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        FormKey a = K(0xD01), b = K(0xD02), c = K(0xD03);
        // the batch's three rows hold before; under the patch all three are gone and A and B, both moved, now cross each other
        var un = Emit(dir, "unpatched.json", Array.Empty<(FormKey, FormKey)>(), (A, a, "Holds"), (B, b, "Holds"), (C, c, "Holds"));
        var pa = Emit(dir, "patched.json", new[] { (A, a), (B, b), (C, c) }, (A, B, "Holds"));
        var credited = HarnessShared.DifferentialRows.Credit(HarnessShared.ConflictIo.Read(un), HarnessShared.ConflictIo.Read(pa));
        string Id(FormKey x, FormKey y) => HarnessShared.ConflictIo.RowIdentity("OVERLAP", x.ToString(), y.ToString(), "a");
        var whole = new RecheckResult(RecheckRule.Of(credited, Id(A, a)), RecheckRule.NewRows(credited), "verdict : DIFFERENTIAL", Array.Empty<string>(), "one build", 100,
                                      ContactNew: Array.Empty<RowVerdict>());
        var movers = new[] { new NudgeMover(A, new[] { a }, new[] { Id(A, a) }, 1), new NudgeMover(B, new[] { b }, new[] { Id(B, b) }, 2), new NudgeMover(C, new[] { c }, new[] { Id(C, c) }, 3) };
        var held = new RouteArmResult("held", "no walking route cut", Array.Empty<string>());
        var per = NudgeBatchProof.PerObject(whole, un, pa, movers, movers.ToDictionary(m => m.Key, _ => held), "population: 1 plugin(s)");
        var words = movers.ToDictionary(m => m.Key, m => NudgeProofRule.Verdict(per[m.Key]).Word);
        string Said() => string.Join(", ", words.Select(w => $"{w.Key}: {w.Value}"));
        Assert.True(words[A] == "new conflict" && words[B] == "new conflict" && words[C] == "clear",
            $"a new crossing between the moved A and B must reject both and leave C clear: {Said()}");
    }

    [Fact]
    public void A_cut_reached_only_by_one_moved_object_s_window_rejects_it_alone_and_one_reached_by_two_rejects_both()
    {
        static RouteRun Run(params (string Key, string Verdict, string[] NearOf)[] judged)
            => new(judged.ToDictionary(j => j.Key.ToLowerInvariant(), j => new RouteJudged(j.Key, j.Verdict, "cell", false, null)), null, "rows.json", null,
                   judged.ToDictionary(j => j.Key.ToLowerInvariant(), j => (IReadOnlyList<string>)j.NearOf.Select(n => n.ToLowerInvariant()).ToList()));
        string a = A.ToString(), b = B.ToString(), r1 = K(0xE01).ToString(), r2 = K(0xE02).ToString();
        var all = new HashSet<string>(new[] { a.ToLowerInvariant(), b.ToLowerInvariant() });
        // R1 is reached by B's window only and is cut after the move
        var un = Run((a, "Clear", new[] { a }), (b, "Clear", new[] { b }), (r1, "Clear", new[] { b }));
        var pa = Run((a, "Clear", new[] { a }), (b, "Clear", new[] { b }), (r1, "Blocked", new[] { b }));
        var wa = RouteCutProof.JudgeOf(un, pa, a, all); var wb = RouteCutProof.JudgeOf(un, pa, b, all);
        Assert.True(wa.Word == "held" && wb.Word == "cut", $"a cut reached only by B's window reads {wa.Word} for A ({wa.Sentence}) and {wb.Word} for B; it must reject B alone");
        // R2 is reached by both windows: both are rejected
        var un2 = Run((a, "Clear", new[] { a }), (b, "Clear", new[] { b }), (r2, "Clear", new[] { a, b }));
        var pa2 = Run((a, "Clear", new[] { a }), (b, "Clear", new[] { b }), (r2, "Blocked", new[] { a, b }));
        Assert.True(RouteCutProof.JudgeOf(un2, pa2, a, all).Word == "cut" && RouteCutProof.JudgeOf(un2, pa2, b, all).Word == "cut", "a cut reached by both moved objects' windows must reject both");
    }

    [Fact]
    public void A_proof_that_fails_as_a_whole_leaves_every_line_not_yet_proven_and_says_so()
    {
        var s = Session(A, B, C);
        var batch = s.StageBatch(Moves(s, Unproven, A, B, C), "batch-1");
        var notes = NudgeBatchProof.Notes(batch, null, "conflictdiff refused a gate (the share of pairs the probe cannot decide rose from 0 of 62 to 3 of 70)");
        foreach (var e in batch)
        {
            var n = notes[e.Ref];
            Assert.True(NudgeRule.Unproven(n) && n.Contains("could not finish", StringComparison.Ordinal), $"after a proof that failed as a whole, {e.Ref}'s note reads: {n}");
            foreach (var w in Proven) Assert.False(n.Contains(w, StringComparison.OrdinalIgnoreCase), $"{e.Ref}'s note after a failed proof says '{w}': {n}");
        }
    }

    // ---- the master count (GATE-1.md section 9; review finding 4) -------------------------------------------------------

    /// <summary>The test's own read of Mutagen's limit, independent of the app's.</summary>
    static int MutagenLimit()
    {
        var t = typeof(Mutagen.Bethesda.Plugins.Exceptions.TooManyMastersException).Assembly.GetType("Mutagen.Bethesda.Plugins.Internals.Constants", throwOnError: true)!;
        return (int)t.GetField("PluginMasterLimit", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;
    }

    static IReadOnlyList<string> Masters(int n) => Enumerable.Range(0, n).Select(i => $"Plugin{i:000}.esp").ToList();

    [Fact]
    public void The_master_limit_is_Mutagen_s_own()
    {
        Assert.Equal(MutagenLimit(), NudgeMasters.Limit());
    }

    [Fact]
    public void The_master_count_is_refused_past_the_limit_in_one_sentence_and_allowed_at_it()
    {
        int limit = MutagenLimit();
        var over = NudgeMasters.Refusal(Masters(limit + 1), "cell MarkarthOrigin (020EE7)");
        Assert.True(over is not null && OneSentence(over) && over.Contains((limit + 1).ToString()) && over.Contains(limit.ToString()) && over.Contains("nothing is staged", StringComparison.Ordinal),
            $"{limit + 1} masters were refused as: {over ?? "allowed"}; one sentence with both numbers, that nothing is staged, and what to try");
        Assert.Null(NudgeMasters.Refusal(Masters(limit), "cell MarkarthOrigin (020EE7)"));
    }

    [Fact]
    public void A_limit_that_cannot_be_read_refuses_the_batch_in_one_sentence()
    {
        var r = NudgeMasters.Refusal(Masters(3), "plugin Plug.esp", () => null);
        Assert.True(r is not null && OneSentence(r) && r.Contains("could not be read", StringComparison.Ordinal),
            $"with the limit unreadable a batch of 3 masters was {(r is null ? "allowed" : "refused as: " + r)}; there is no silent default");
    }
}
