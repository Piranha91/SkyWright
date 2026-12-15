using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Gate F, the fast nudge: the place the app's quick check chooses is staged at once, worded "not yet proven", and the
/// probes prove it in the background; their words replace the quick ones, a rejection says so and what to try, and nothing
/// says "resolved", "clear of" or "still supported" before the proof. The search stops at the nearest clear place; the cap,
/// the refusals and one fix per object hold on this path; the unproven state survives a session save and restore; a nudge
/// not yet proven is refused at commit. The quick judge's own rule and its agreement with overlapprobe --nudge are held by
/// overlapprobe --self-test (NJ-7, NJ-8) and SkyWright.Engine.Tests (NudgeFootprintTests).</summary>
[Trait("tier", "integration")]
public sealed class NudgeFastTests : IClassFixture<DisableWorld>
{
    readonly DisableWorld _w;
    public NudgeFastTests(DisableWorld w) => _w = w;

    static readonly string[] Proven = { "resolved", "clear of", "still supported" };
    static Aabb Bx(float x0, float y0, float z0, float x1, float y1, float z1) => new(new Vec3(x0, y0, z0), new Vec3(x1, y1, z1), false);
    static RefPlacementEdit.Pose P(float x, float y, float z) => new(new Vec3(x, y, z), new Vec3(0, 0, 0), 1f);
    static float Dist(RefPlacementEdit.Pose a, RefPlacementEdit.Pose b)
        => MathF.Sqrt(MathF.Pow(a.Position.X - b.Position.X, 2) + MathF.Pow(a.Position.Y - b.Position.Y, 2) + MathF.Pow(a.Position.Z - b.Position.Z, 2));
    static readonly FormKey Plain = DisableWorld.Plain;
    static readonly Aabb SubjectBox = Bx(-10, -10, 0, 10, 10, 20), OtherBox = Bx(5, -10, 0, 25, 10, 20);

    static TrialRecheck Proof(string word) =>
        new(new RecheckResult(new RowVerdict("open", word, word, word + ": as the re-run measured it."), Array.Empty<RowVerdict>(), "verdict : DIFFERENTIAL",
                              Array.Empty<string>(), "overlapprobe: one build for both arms", 70),
            Array.Empty<RowVerdict>(), Array.Empty<string>(), "population: 1 plugin(s), 1 cell", Array.Empty<RowVerdict>(),
            Route: new RouteArmResult("held", "no walking route cut by the move", Array.Empty<string>()));

    /// <summary>A session holding one plain object, and a lane over a quick judge that calls every place clear but the first
    /// <paramref name="notClear"/>, whose proof answers what <paramref name="proof"/> gives once it is released.</summary>
    static (EditSession S, NudgeLane Lane, TaskCompletionSource<TrialRecheck> Release) Setup(
        int notClear = 0, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose, string)>? settle = null,
        NudgeLane.Dependencies? dependencies = null, Action? startingProbes = null)
    {
        var s = new EditSession(new[] { DisableTests.Drawn(Plain, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f) });
        var release = new TaskCompletionSource<TrialRecheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lane = new NudgeLane(settle ?? (p => (p, "the drop found nothing below, so it keeps its height")),
            (req, ct) => Task.FromResult(new NudgeJudgeAnswer(req.Candidates.Select(c => new NudgeJudged(c.N, c.N > notClear, c.N <= notClear, Array.Empty<string>(), Array.Empty<string>())).ToList(),
                                                              Array.Empty<string>(), 4, 0, 0)),
            dependencies ?? ((_, _) => Task.FromResult<(string?, string?)>((null, null))),
            (edit, n, ct) => { startingProbes?.Invoke(); return release.Task; },
            (pose, note) => { s.Stage(Plain, pose, note); s.ProofStarted(Plain); return "staged: nudge"; });
        return (s, lane, release);
    }

    static Task<string> Press(NudgeLane lane, IReadOnlyList<Vec3>? exclude = null)
        => lane.RunAsync(Plain, "HcWbPlain", P(0, 0, 0), SubjectBox, OtherBox, CancellationToken.None, exclude: exclude);

    static void Settle(EditSession s, NudgeProved r) => s.UpdateNudge(Plain, r.Pose, r.Note);

    // ---- the words: not yet proven until the proof's arms have run -------------------------------------------------------

    [Fact]
    public async Task A_place_the_quick_check_stages_is_worded_not_yet_proven_and_nothing_says_resolved_clear_of_or_still_supported()
    {
        var (s, lane, release) = Setup();
        var said = await Press(lane);
        var e = s.Pending.Single();
        var line = s.Line(e, "HcWbPlain");
        Assert.True(line.Contains("awaiting checks", StringComparison.Ordinal) && said.Contains("awaiting checks", StringComparison.Ordinal),
            $"the staged line or the banner does not say the place is not yet proven: line '{line}'; banner '{said}'");
        foreach (var word in Proven)
        {
            Assert.False(line.Contains(word, StringComparison.OrdinalIgnoreCase), $"before the proof the staged line says '{word}': {line}");
            Assert.False(said.Contains(word, StringComparison.OrdinalIgnoreCase), $"before the proof the banner says '{word}': {said}");
        }
        release.SetResult(Proof("resolved"));
        var r = await lane.Proof!;
        Settle(s, r);
        var after = s.Line(s.Pending.Single(), "HcWbPlain");
        Assert.True(r.Confirmed && after.Contains("clear of the other object", StringComparison.Ordinal) && !after.Contains("awaiting checks", StringComparison.Ordinal),
            $"the proof's words did not replace the quick check's: {after}");
    }

    [Fact]
    public async Task While_the_proof_runs_the_line_says_which_arms_have_reported_and_which_are_still_to_report()
    {
        var (s, lane, release) = Setup();
        await Press(lane);
        var e = s.Pending.Single();
        Assert.Contains("Checking dependencies", s.Line(e, "HcWbPlain"));
        s.ArmReported(Plain, "dependencies");
        Assert.Contains("Checking overlap, object support and walking routes", s.Line(e, "HcWbPlain"));
        s.ArmReported(Plain, "probe");
        var one = s.Line(e, "HcWbPlain");
        Assert.True(one.Contains("Checked overlap", StringComparison.Ordinal) && one.Contains("Checking object support and walking routes", StringComparison.Ordinal),
            $"after the conflict's own probe reported the line does not say so: {one}");
        s.ArmReported(Plain, "contact"); s.ArmReported(Plain, "route");
        var all = s.Line(e, "HcWbPlain");
        Assert.True(all.Contains("walking routes · Waiting for the result", StringComparison.Ordinal) && all.Contains("awaiting checks", StringComparison.Ordinal),
            $"with all three arms reported and the word not yet given the line reads: {all}");
        release.SetResult(Proof("resolved"));
        Settle(s, await lane.Proof!);
        Assert.DoesNotContain("Checking ", s.Line(s.Pending.Single(), "HcWbPlain"));
    }

    [Fact]
    public void The_banner_while_a_nudge_s_re_check_runs_names_all_three_arms()
    {
        var b = Recheck.RunningBanner("OVERLAP", "GateFNudge.esp", disabled: false, nudged: true, routeInScan: true);
        Assert.True(b.Contains("object support", StringComparison.Ordinal) && b.Contains("walking routes", StringComparison.Ordinal), $"the running banner does not name the route check: {b}");
        var noRoute = Recheck.RunningBanner("OVERLAP", "GateFNudge.esp", disabled: false, nudged: true, routeInScan: false);
        Assert.Contains("did not check walking routes", noRoute);
    }

    // ---- the proof's word replaces the quick one --------------------------------------------------------------------------

    [Fact]
    public async Task A_proof_that_rejects_the_staged_place_says_so_and_what_to_try()
    {
        var (s, lane, release) = Setup();
        await Press(lane);
        release.SetResult(Proof("still there"));
        var r = await lane.Proof!;
        Settle(s, r);
        var line = s.Line(s.Pending.Single(), "HcWbPlain");
        Assert.True(!r.Confirmed && line.Contains("rejected", StringComparison.Ordinal) && line.Contains("next place", StringComparison.Ordinal) && line.Contains("Discard edit", StringComparison.Ordinal),
            $"after a rejection the line does not say so and what to try: {line}");
        Assert.False(line.Contains("awaiting checks", StringComparison.Ordinal), $"a rejected place is still worded as the quick check's: {line}");
        foreach (var word in Proven) Assert.False(line.Contains(word, StringComparison.OrdinalIgnoreCase), $"a rejected place says '{word}': {line}");
        Assert.True(r.Banner.Contains("rejected", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.Matches(r.Banner, @"\.\s").Count == 0, $"the banner is not one sentence: {r.Banner}");
        Assert.True(s.Pending.Count == 1, "the rejected place was removed; it must stay staged until the modder undoes it or presses Nudge again");
        Assert.Equal("next", NudgeRule.Press(s, Plain).Action);
    }

    [Fact]
    public async Task The_next_press_after_a_rejection_stages_the_next_place()
    {
        var (s, lane, release) = Setup();
        await Press(lane);
        var first = s.Pending.Single().After;
        release.SetResult(Proof("still there"));
        Settle(s, await lane.Proof!);
        s.Revert(Plain);                                                       // the host undoes the rejected place first
        var (s2, lane2, _) = Setup();
        await Press(lane2, new[] { first.Position });
        var next = s2.Pending.Single().After;
        Assert.True(next != first && Dist(P(0, 0, 0), next) >= Dist(P(0, 0, 0), first) - 1e-3f, $"the next press staged {next.Position}, the rejected place was {first.Position}");
    }

    // ---- the search: nearest first, early stop, the cap ------------------------------------------------------------------

    [Fact]
    public async Task The_early_stop_finds_the_place_judging_every_candidate_finds()
    {
        var home = P(0, 0, 0);
        var cands = NudgeSearch.Candidates(SubjectBox, OtherBox);
        // a drop that lowers by up to 30 units, more the farther east; clear only south of y = -20 and east of x = 8
        (RefPlacementEdit.Pose, string) Drop(RefPlacementEdit.Pose p) => (p with { Position = new Vec3(p.Position.X, p.Position.Y, p.Position.Z - Math.Clamp(p.Position.X, 0, 30)) }, "lowered");
        bool Clear(RefPlacementEdit.Pose p) => p.Position.Y < -20 && p.Position.X > 8;
        var all = NudgeSearch.Settled(home, cands, Drop);
        var brute = all.FirstOrDefault(x => Clear(x.Pose));
        var asked = 0;
        var (best, settled, judged, _) = await NudgeSearch.NearestAsync(home, cands, Drop,
            (batch, ct) => { asked += batch.Count; return Task.FromResult<IReadOnlyDictionary<int, bool>>(batch.ToDictionary(b => b.Candidate.N, b => Clear(b.Pose))); },
            null, NudgeRule.Cap, NudgeLane.Batch, CancellationToken.None);
        Assert.True(brute is not null && best is not null && best.Candidate.N == brute.Candidate.N,
            $"the early stop chose {best?.Candidate.N} ({best?.Pose.Position}), judging every candidate chooses {brute?.Candidate.N} ({brute?.Pose.Position})");
        Assert.True(settled < cands.Count && judged < all.Count, $"the early stop did not stop early: {settled} of {cands.Count} settled, {judged} of {all.Count} judged");
    }

    [Fact]
    public async Task On_the_fast_path_no_place_past_the_cap_is_judged_or_staged()
    {
        var home = P(0, 0, 0);
        var asked = new List<NudgeSettled>();
        var (best, _, _, _) = await NudgeSearch.NearestAsync(home, NudgeSearch.Candidates(SubjectBox, OtherBox),
            p => (p with { Position = new Vec3(p.Position.X, p.Position.Y, p.Position.Z - 60) }, "lowered 60 units"),
            (batch, ct) => { asked.AddRange(batch); return Task.FromResult<IReadOnlyDictionary<int, bool>>(batch.ToDictionary(b => b.Candidate.N, b => b.Candidate.Move.Length() > 85)); },
            null, NudgeRule.Cap, NudgeLane.Batch, CancellationToken.None);
        var past = asked.Where(a => Dist(home, a.Pose) > NudgeRule.Cap + 1e-3f).ToList();
        Assert.True(past.Count == 0, $"{past.Count} place(s) past the cap counting the drop were judged, the first {(past.Count > 0 ? Dist(home, past[0].Pose) : 0):0.#} units away");
        Assert.True(best is not null && Dist(home, best.Pose) <= NudgeRule.Cap + 1e-3f, $"the place chosen is past the cap or none: {best?.Pose.Position}");
    }

    // ---- refusals and one fix per object, on the fast path ---------------------------------------------------------------

    async Task<(string? Refusal, string? Note)> Check(FormKey key)
    {
        var output = Path.Combine(_w.Root, "fast-out"); Directory.CreateDirectory(output);
        await using var w = PatchWriter.OpenInProcess(new WriteTarget(_w.Instance, "Default", _w.DataDir, output),
            Path.Combine(_w.Root, "hcdata-" + Guid.NewGuid().ToString("N")), TestCorpus.Path, _ => { });
        return await NudgeRule.CheckDependenciesAsync(new ServerContextSource(Task.FromResult(w), _ => null), key, Kinds, CancellationToken.None);
    }

    static NudgeKinds Kinds => NudgeKinds.Load(Path.Combine(Path.GetDirectoryName(TestBuild.Layout.PathOf(CheckoutLayout.Piece.Registry))!, NudgeKinds.FileName));

    [Fact]
    public async Task The_background_check_keeps_the_furniture_refusal_and_allows_the_plain_reference()
    {
        var (refusal, _) = await Check(DisableWorld.FurnitureRef);
        Assert.Contains("furniture", refusal, StringComparison.OrdinalIgnoreCase);
        Assert.Null((await Check(Plain)).Refusal);
    }

    [Fact]
    public async Task Dependencies_wait_until_staged_and_a_refusal_blocks_write_without_rotating_the_choice()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<(string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0, trials = 0;
        var (s, lane, release) = Setup(dependencies: (_, _) =>
        {
            entered.TrySetResult();
            return ++reads == 1 ? answer.Task : Task.FromResult<(string?, string?)>((null, "Check the quest."));
        }, startingProbes: () => trials++);
        await Press(lane).WaitAsync(TimeSpan.FromSeconds(5));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var preview = Assert.Single(s.Pending);
        Assert.Equal("checking dependencies", lane.Phase);
        Assert.NotNull(NudgeRule.CommitRefusal(s.Net(), s.Proving));
        Assert.Equal(0, trials);
        answer.SetResult(("A linked reference needs this position.", null));
        var blocked = await lane.Proof!;
        Assert.False(blocked.Confirmed);
        Assert.Equal("dependency refused", blocked.Word);
        Assert.Equal(0, trials);
        Settle(s, blocked);
        Assert.Contains("linked reference", s.Line(s.Pending.Single(), null));
        Assert.Contains("linked reference", NudgeRule.CommitRefusal(s.Net(), s.Proving));
        Assert.Equal("prove", NudgeRule.Press(s, Plain).Action);
        var pose = s.Current(Plain);
        Assert.Equal(preview.After, pose);
        s.ProofStarted(Plain);
        var retry = lane.ProveStaged(Plain, null, preview.Before, pose, null, CancellationToken.None);
        release.SetResult(Proof("resolved"));
        var result = await retry;
        Assert.True(result.Confirmed);
        Assert.Equal(2, reads);
        Assert.Equal(1, trials);
        Assert.Contains("Check the quest.", result.Banner);
        Settle(s, result);
        Assert.Null(NudgeRule.CommitRefusal(s.Net(), s.Proving));
    }

    [Fact]
    public async Task An_unread_dependency_stays_unproven_even_if_the_error_contains_proof_words()
    {
        int trials = 0;
        var (s, lane, _) = Setup(dependencies: (_, _) => throw new IOException("read failed " + NudgeRule.ProvedMark),
            startingProbes: () => trials++);
        await Press(lane);
        var r = await lane.Proof!;
        Assert.Equal(0, trials);
        Assert.False(r.Confirmed);
        Assert.Contains("read failed", r.Banner);
        Settle(s, r);
        Assert.False(NudgeRule.Proved(r.Note));
        Assert.NotNull(NudgeRule.CommitRefusal(s.Net(), s.Proving));
        Assert.Equal("prove", NudgeRule.Press(s, Plain).Action);
        Assert.Equal(r.Note, NudgeRule.RestoredNote(r.Note, P(0, 0, 0), r.Pose));
    }

    sealed class DelayedIndex : IContextSource
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<IReadOnlyList<(string Key, string Field)>> Names = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int MarkerReads;
        public Task<DisableFacts> DisableFactsAsync(FormKey key) => Task.FromResult(new DisableFacts(key.ToString(),
            "PlacedObject", 0, false, null, null, false, null, Array.Empty<(string, string)>(), 0)
            { BaseType = "MiscItem", BaseMarkerFlag = false, MarkerModelRead = () => { MarkerReads++; return false; } });
        public Task<IReadOnlyList<(string Key, string Field)>> NamesAsync(FormKey key) { Started.TrySetResult(); return Names.Task; }
        public Task<IReadOnlyList<string>> DoorsNearAsync(FormKey key, double within) => throw new NotSupportedException();
        public Task<(string? FarDoor, string? FarCell, Vec3? Arrival)> DestinationAsync(string door) => throw new NotSupportedException();
        public Task<string?> BaseTypeAsync(string key) => throw new NotSupportedException();
        public Task<string?> EnableParentAsync(FormKey key) => throw new NotSupportedException();
        public Task<string?> MismatchAsync(FormKey key) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_preview_honours_incoming_links_and_the_carryable_quest_exception()
    {
        var src = new DelayedIndex();
        src.Names.SetResult(new[] { ("000001:Other.esp", "LinkedReferences") });
        var blocked = await NudgeRule.CheckDependenciesAsync(src, Plain, Kinds, CancellationToken.None);
        Assert.Contains("000001:Other.esp", blocked.Refusal);
        Assert.DoesNotContain("does not move it", blocked.Refusal);
        Assert.Null(blocked.Note);
        var loose = new DelayedIndex();
        loose.Names.SetResult(new[] { ("000002:Other.esp", "Quest FetchItem") });
        var allowed = await NudgeRule.CheckDependenciesAsync(loose, Plain, Kinds, CancellationToken.None);
        Assert.Null(allowed.Refusal);
        Assert.Contains("000002:Other.esp", allowed.Note);
    }

    [Fact]
    public async Task Stopping_a_dependency_read_releases_the_preview_without_waiting_for_the_shared_index()
    {
        using var stop = new CancellationTokenSource();
        var src = new DelayedIndex();
        int trials = 0;
        var (s, lane, _) = Setup(dependencies: (k, ct) => NudgeRule.CheckDependenciesAsync(src, k, Kinds, ct),
            startingProbes: () => trials++);
        await lane.RunAsync(Plain, null, P(0, 0, 0), SubjectBox, OtherBox, stop.Token);
        await src.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        var r = await lane.Proof!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("stopped", r.Word);
        Settle(s, r);
        Assert.Equal("prove", NudgeRule.Press(s, Plain).Action);
        Assert.NotNull(NudgeRule.CommitRefusal(s.Net(), s.Proving));
        src.Names.SetResult(Array.Empty<(string, string)>());
        Assert.Equal(0, trials);
        Assert.Equal(0, src.MarkerReads);
    }

    [Fact]
    public async Task A_late_dependency_result_cannot_change_an_undone_then_restaged_pose()
    {
        var answer = new TaskCompletionSource<(string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (s, lane, _) = Setup(dependencies: (_, _) => answer.Task);
        await Press(lane);
        var original = Assert.Single(s.Pending);
        s.Undo();
        var replacement = s.Stage(Plain, original.After, NudgeRule.QuickChosen);
        answer.SetResult(("The original move is blocked.", null));
        var r = await lane.Proof!;
        Assert.False(s.UpdateNudge(Plain, r.Pose, r.Note, original));
        Assert.Same(replacement, Assert.Single(s.Pending));
    }

    [Fact]
    public void The_fast_path_keeps_one_fix_per_object()
    {
        var s = new EditSession(new[] { DisableTests.Drawn(Plain, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f) });
        s.Stage(Plain, P(5, 0, 0));
        Assert.True(NudgeRule.Press(s, Plain) is { Action: "refused", Refusal: { } moved } && moved.Contains("one fix", StringComparison.Ordinal), "an object with a staged move was not refused");
        s.Undo();
        s.StageDisable(Plain);
        Assert.True(NudgeRule.Press(s, Plain) is { Action: "refused", Refusal: { } off } && off.Contains("one fix", StringComparison.Ordinal), "an object staged to be disabled was not refused");
        s.Undo();
        s.Stage(Plain, P(-8, 0, 0), "moved 8 units; " + NudgeRule.QuickChosen);
        s.ProofStarted(Plain);
        Assert.True(NudgeRule.Press(s, Plain) is { Action: "refused", Refusal: { } running } && running.Contains("being checked", StringComparison.Ordinal), "a nudge being proved was nudged again");
        s.ProofEnded(Plain);
        Assert.Equal("prove", NudgeRule.Press(s, Plain).Action);
        s.UpdateNudge(Plain, P(-8, 0, 0), NudgeRule.ProvedNote("8 units", "", true));
        Assert.True(NudgeRule.Press(s, Plain) is { Action: "refused" }, "a proven staged nudge was nudged again; it takes one fix");
    }

    /// <summary>Review M1, RM1-1: the Edits line and Press read "proved" by the gate's own owner (<see cref="NudgeRule.Proved"/>),
    /// so a staged nudge whose note is empty, or in words the app never writes, is shown not yet proven and pressed to be proved,
    /// as the commit gate refuses it.</summary>
    [Fact]
    public void A_nudge_whose_note_is_empty_or_in_words_the_app_never_writes_is_shown_and_pressed_as_not_yet_proven()
    {
        const string expected = "Nudged HcWbPlain 8 units (8 west); awaiting checks (choose Nudge to check this move)";
        foreach (var (what, note) in new[] { ("an empty note", ""), ("a note in words the app never writes", "moved 8 units from where the load order places it; looks fine") })
        {
            var s = new EditSession(new[] { DisableTests.Drawn(Plain, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f) });
            s.Stage(Plain, P(-8, 0, 0), note);
            var line = s.Line(s.Pending.Single(), "HcWbPlain");
            Assert.True(line == expected, $"{what}: the Edits line must read \"{expected}\"; it reads \"{line}\"");
            Assert.False(line.Contains(NudgeRule.Words(true), StringComparison.Ordinal) || line.Contains(NudgeRule.Words(false), StringComparison.Ordinal),
                $"{what}: the Edits line shows the proved words: {line}");
            var press = NudgeRule.Press(s, Plain);
            Assert.True(press is ("prove", null), $"{what}: a press of Nudge must prove it; it gives {press.Action} {press.Refusal}");
        }
    }

    // ---- save and restore ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_nudge_not_yet_proven_survives_a_session_save_and_restore_still_worded_unproven_and_can_be_proved()
    {
        var unproven = "moved 8 units (8 west) from where the load order places it; " + NudgeRule.QuickChosen;
        var rejected = "moved 8 units (8 west) from where the load order places it; " + NudgeRule.RejectedNote("it would block a walking route");
        foreach (var (what, note, action, words) in new[] { ("awaiting checks", unproven, "prove", "awaiting checks"), ("rejected", rejected, "next", "rejected") })
        {
            var data = new SessionData("plan", "baseline", null, null, null, new[] { new SavedEdit(Plain.ToString(), P(0, 0, 0), P(-8, 0, 0), false, note) }, Array.Empty<SavedWritten>());
            var path = Path.Combine(_w.Root, "fast-session-" + Guid.NewGuid().ToString("N") + ".json");
            SessionFile.Write(path, data);
            var fresh = new EditSession(new[] { DisableTests.Drawn(Plain, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f) });
            SessionFile.Restore(fresh, SessionFile.Read(path)!, (_, _) => null);
            var line = fresh.Line(fresh.Pending.Single(), "HcWbPlain");
            Assert.True(line.Contains(words, StringComparison.Ordinal), $"a {what} nudge restored from the session file reads: {line}");
            foreach (var word in Proven) Assert.False(line.Contains(word, StringComparison.OrdinalIgnoreCase), $"a {what} nudge restored says '{word}': {line}");
            Assert.Equal(action, NudgeRule.Press(fresh, Plain).Action);
            if (action == "prove") Assert.Contains("choose Nudge to check this move", line);
        }
    }

    // ---- commit ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_unchecked_or_rejected_move_explains_why_Write_patch_stopped()
    {
        PendingEdit E(string? note) => new(Plain, P(0, 0, 0), P(-8, 0, 0), Nudge: note);
        var running = NudgeRule.CommitRefusal(new[] { E("moved; " + NudgeRule.QuickChosen) }, _ => true);
        var notRun = NudgeRule.CommitRefusal(new[] { E("moved; " + NudgeRule.QuickChosen) }, _ => false);
        var rejected = NudgeRule.CommitRefusal(new[] { E("moved; " + NudgeRule.RejectedNote("it would block a walking route")) }, _ => false);
        foreach (var (what, r) in new[] { ("a running proof", running), ("no proof", notRun), ("a rejection", rejected) })
            Assert.True(r is not null && r.TrimEnd().EndsWith('.') && r.Contains("not written", StringComparison.Ordinal) && r.Contains(Plain.ToString(), StringComparison.Ordinal)
                        && System.Text.RegularExpressions.Regex.Matches(r, @"\.\s").Count == 0,
                $"a nudge with {what} was not refused at commit in one sentence: {r ?? "allowed"}");
        Assert.Contains("wait for the checks", running);
        Assert.Contains("choose Nudge to check", notRun);
        Assert.Contains("failed its checks", rejected);
        Assert.Null(NudgeRule.CommitRefusal(new[] { E(NudgeRule.ProvedNote("8 units", "", true)) }, _ => false));
        Assert.Null(NudgeRule.CommitRefusal(new[] { E(null) }, _ => false));
    }

    // ---- review F1, F2: one neighbourhood per scene, read in the background, dropped after a write ----------------------

    static NudgeScope Scope(params string[] keys)
    {
        var box = new TriangleSoup(new[] { new System.Numerics.Vector3(-5, -5, 0), new System.Numerics.Vector3(5, -5, 0), new System.Numerics.Vector3(0, 5, 0), new System.Numerics.Vector3(0, 0, 8) },
                                   new[] { 0, 1, 2, 0, 1, 3, 1, 2, 3, 2, 0, 3 });
        var entries = keys.Select((k, i) => new NudgeScope.Entry(k, 0, "000800:Skyrim.esm", 0, new Vec3(i * 50, 0, 0), new Vec3(0, 0, 0), 1f, "000900:Skyrim.esm", true)).ToList();
        return new NudgeScope(new[] { "Skyrim.esm" }, new[] { true }, new[] { box }, entries, Array.Empty<(string, string, Vec3)>(), keys, "fixture",
                              new[] { "000900:Skyrim.esm" });
    }

    static readonly string[] SceneKeys = { "000A01:Skyrim.esm", "000A02:Skyrim.esm", "000A03:Skyrim.esm", "000A04:Skyrim.esm" };

    [Fact]
    public async Task A_second_object_of_the_same_neighbourhood_starts_no_probe()
    {
        int reads = 0;
        var scopes = new NudgeScopes((seeds, ct) => { reads++; return Task.FromResult(Scope(SceneKeys)); });
        await scopes.Start(() => SceneKeys);
        var (a, waitedA) = await scopes.ForAsync(SceneKeys[0], SceneKeys, CancellationToken.None);
        var (c, waitedC) = await scopes.ForAsync(SceneKeys[2], SceneKeys, CancellationToken.None);
        Assert.True(reads == 1 && scopes.Reads == 1, $"two objects of one neighbourhood started {reads} read(s); the scene's one read serves both");
        Assert.True(waitedA is null && waitedC is null && ReferenceEquals(a, c), $"a held neighbourhood was not used as it is: {waitedA ?? waitedC}");
        await scopes.ForAsync("000B09:Skyrim.esm", new[] { "000B09:Skyrim.esm" }, CancellationToken.None);
        Assert.True(reads == 2, $"an object no held neighbourhood covers did not get a read of its own ({reads} read(s))");
    }

    [Fact]
    public async Task A_press_before_the_scene_s_read_ends_waits_for_it_and_says_so()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<NudgeScope>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scopes = new NudgeScopes((seeds, ct) => { started.TrySetResult(); return release.Task; });
        _ = scopes.Start(() => SceneKeys);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var press = scopes.ForAsync(SceneKeys[1], SceneKeys, CancellationToken.None);
        Assert.False(press.IsCompleted, "the press did not wait for the scene's read");
        release.SetResult(Scope(SceneKeys));
        var (got, waited) = await press.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(waited is not null && waited.Contains("still being read", StringComparison.Ordinal) && scopes.Reads == 1,
            $"the press did not say it waited for the scene's read, or started a read of its own: {waited} ({scopes.Reads} read(s))");
    }

    [Fact]
    public async Task A_write_drops_the_held_neighbourhood_and_reads_it_again()
    {
        int reads = 0;
        var scopes = new NudgeScopes((seeds, ct) => { Interlocked.Increment(ref reads); return Task.FromResult(Scope(SceneKeys)); });
        var s = new EditSession(new[] { DisableTests.Drawn(Plain, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f) });
        scopes.Attach(s);
        var before = await scopes.Start(() => SceneKeys);
        s.Stage(Plain, P(-8, 0, 0));
        s.MarkWritten("WbF2.esp");
        var (afterCommit, _) = await scopes.ForAsync(SceneKeys[0], SceneKeys, CancellationToken.None);
        Assert.True(scopes.Dropped is not null && scopes.Reads == 2 && !ReferenceEquals(before, afterCommit),
            $"a commit kept the held neighbourhood (dropped: {scopes.Dropped ?? "no"}; {scopes.Reads} read(s); the same one judged after it: {ReferenceEquals(before, afterCommit)})");
        s.ForgetWritten(Plain);
        var (afterRevert, _) = await scopes.ForAsync(SceneKeys[0], SceneKeys, CancellationToken.None);
        Assert.True(scopes.Reads == 3 && !ReferenceEquals(afterCommit, afterRevert), $"a revert of a written edit kept the held neighbourhood ({scopes.Reads} read(s))");
    }

    // ---- Codex review: a press waiting on a read that a write has since invalidated ----------------------------------------

    [Fact]
    public async Task A_press_waiting_on_a_read_a_write_invalidated_gets_the_read_after_the_write()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<NudgeScope>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<NudgeScope>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        using var scopes = new NudgeScopes((seeds, ct) =>
        {
            if (Interlocked.Increment(ref reads) == 1) { firstStarted.SetResult(); return first.Task; }
            secondStarted.TrySetResult();
            return second.Task;
        });
        _ = scopes.Start(() => SceneKeys);
        // A queued Task.Run is not a started reader: a drop can cancel it before the delegate is ever called.
        // Establish the old read by an event, so "first" cannot accidentally become the replacement read.
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var press = scopes.ForAsync(SceneKeys[0], SceneKeys, CancellationToken.None);
        var batch = scopes.ForAllAsync(SceneKeys, SceneKeys, CancellationToken.None);
        Assert.False(press.IsCompleted);
        Assert.False(batch.IsCompleted);
        scopes.Drop("a written edit changed what a patch holds");   // the write lands while both presses wait on the first read
        var before = Scope(SceneKeys); var after = Scope(SceneKeys);
        first.SetResult(before);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
        second.SetResult(after);
        var (got, _) = await press.WaitAsync(TimeSpan.FromSeconds(15));
        var (gotAll, _) = await batch.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(ReferenceEquals(got, after) && ReferenceEquals(gotAll, after),
            $"a press that waited on a read started before a write was given that read (one object: {(ReferenceEquals(got, before) ? "BEFORE WRITE" : "after")}, batch: {(ReferenceEquals(gotAll, before) ? "BEFORE WRITE" : "after")}); it must get the read after the write");
        Assert.True(scopes.Held == 1 && scopes.HeldFor(SceneKeys) is { } h && ReferenceEquals(h, after), "the read from before the write was held");
        Assert.Equal(2, reads);
    }
}
