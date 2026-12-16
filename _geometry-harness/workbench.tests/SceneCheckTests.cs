using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;
using Pose = ViewProbe.RefPlacementEdit.Pose;

namespace WorkbenchTests;

/// <summary>Start with the probes' before and after files and the patch read-back. Exercise
/// the same comparison, attribution, per-move verdict and final presentation as a trial.</summary>
[Trait("tier", "integration")]
public sealed class SceneCheckTests : IDisposable
{
    const string Sack = "001FBB:JKs Skyrim.esp", Crate = "000848:Ultimate Markarth.esp",
        Cup = "001FC7:JKs Skyrim.esp", Box = "001FB9:JKs Skyrim.esp", Post = "001FA9:JKs Skyrim.esp";
    static readonly Pose Home = new(default, default, 1), Space = new(new(40, 0, 0), default, 1);
    readonly string dir = Directory.CreateTempSubdirectory("sw-scene-").FullName;
    string Before => Path.Combine(dir, "unpatched.json");
    string After => Path.Combine(dir, "patched.json");
    public void Dispose() => Directory.Delete(dir, true);

    static Conflict Pair(string a, string b, string kind = "OVERLAP") =>
        new(kind, "a", "b", "", [new(a, "placed-ref", null, PhysicalState.Holds)], [new(b, "placed-ref", null)]);
    static string Id(string key) => ConflictIo.RowIdentity("OVERLAP", key, Crate, "a");
    static PendingEdit Move(string key) => new(FormKey.Factory(key), Home, Space);
    static PendingEdit Disable(string key) => new(FormKey.Factory(key), Space, Space, Disable: true);

    SceneEdits Plan(params PendingEdit[] edits)
    {
        var records = edits.Select(e => new DeltaRef(e.Ref.ToString(), e.Disable ? PatchChange.Disabled : PatchChange.Moved,
            e.After.Position, default, e.Before.Position, default, "base", [])).ToArray();
        var delta = new PatchDelta("Trial.esp", "sha", records, [], []);
        Assert.True(RecheckDelta.Against(delta, edits.Select(Recheck.Asked).ToArray()).Exact);
        return SceneEdits.From(delta, edits.Where(e => !e.Disable).Select(e => e.Ref.ToString()).ToList(),
            NudgeProofLayout.Disabled(edits), null);
    }

    static RouteArmResult Held => new("held", "No path blocked.", []);
    RecheckResult Check(SceneEdits plan, Conflict? collision = null, Conflict? lostSupport = null,
        bool missingContact = false, bool unmeasured = false, Action<Dictionary<string, RouteArmResult>>? change = null)
    {
        string[] initial = plan.Moves.Count == 0 ? [Sack] : plan.Moves.ToArray();
        var old = Pair(Cup, Post, "CONTACT");
        ConflictIo.Write(Before, new("overlapprobe", "", "", initial.Select(k => Pair(k, Crate)).ToArray()));
        ConflictIo.Write(After, new("overlapprobe", "", "", collision is null ? [] : [collision],
            Predicates: initial.Select(k => new Predicate("OVERLAP", "a", "b", k, Crate,
                unmeasured ? PhysicalState.Unmeasured : PhysicalState.Gone, "")).ToArray()));
        var primary = DifferentialRows.Credit(ConflictIo.Read(Before), ConflictIo.Read(After));
        var r = new RecheckResult(RecheckRule.Of(primary, Id(Sack)), RecheckRule.NewRows(primary), "DIFFERENTIAL", [], "", 1);
        int contacts = 0, routes = 0;
        void All(IReadOnlyList<string> keys) => Assert.Equal(plan.Moves.Concat(plan.Disables), keys);
        var result = plan.Check(r, primary, false, keys =>
        {
            contacts++;
            All(keys);
            if (missingContact) return null;
            string u = Path.Combine(dir, "contact-unpatched.json"), p = Path.Combine(dir, "contact-patched.json");
            ConflictIo.Write(u, new("contactprobe", "", "", [old]));
            ConflictIo.Write(p, new("contactprobe", "", "", lostSupport is null ? [old] : [old, lostSupport]));
            return DifferentialRows.Credit(ConflictIo.Read(u), ConflictIo.Read(p));
        }, keys =>
        {
            routes++;
            All(keys);
            var each = keys.ToDictionary(k => k, _ => Held, StringComparer.OrdinalIgnoreCase);
            change?.Invoke(each);
            return each;
        }, default);
        Assert.Equal((1, 1), (contacts, routes));
        return result;
    }

    TrialRecheck Trial(RecheckResult r) => TrialRecheck.ForMove(r,
        DifferentialRows.Credit(ConflictIo.Read(Before), ConflictIo.Read(After)), Before, After, Sack, [Id(Sack)], "trial");

    NudgeProved Prove(RecheckResult r)
    {
        var t = Trial(r);
        return NudgeLane.Outcome(FormKey.Factory(Sack), Space, "40 units", NudgeProofRule.Verdict(t), t,
            "Sack", "Crate", k => k == Crate ? "Crate" : k == Cup ? "Cup" : k);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAll_binds_the_three_pairs_to_one_mixed_patch_and_refuses_incomplete_evidence(bool withMesh)
    {
        using var w = new MeshReadWorld();
        if (!withMesh) File.Delete(Path.Combine(w.Instance, "mods", "MrMaster", "meshes", "Clutter", "TestCrate01.nif"));
        var game = Path.GetDirectoryName(w.DataDir)!;
        Directory.CreateDirectory(Path.Combine(w.Instance, "overwrite"));
        File.WriteAllText(Path.Combine(w.Instance, "ModOrganizer.ini"),
            $"[General]\r\ngameName=Skyrim Special Edition\r\ngamePath=@ByteArray({game.Replace("\\", "\\\\")})\r\nselected_profile=@ByteArray(Default)\r\n");
        var output = Directory.CreateDirectory(Path.Combine(dir, "output")).FullName;
        await using var writer = PatchWriter.OpenInProcess(new WriteTarget(w.Instance, "Default", w.DataDir, output),
            Path.Combine(dir, "data"), TestCorpus.Path, _ => { });
        var a = MeshReadWorld.CrateRef;
        var b = MeshReadWorld.MarkerCrateRef;
        PendingEdit[] edits = [new(a, Home, Space), new(b, Space, Space, Disable: true)];
        await writer.CommitAsync(edits, "WbScene", dryRun: false);
        var patch = Assert.Single(Directory.GetFiles(output, "*.esp", SearchOption.AllDirectories));
        var bundle = Path.Combine(dir, "bundle");
        var receipts = Directory.CreateDirectory(Path.Combine(bundle, "receipts")).FullName;
        var candidates = Directory.CreateDirectory(Path.Combine(bundle, "candidates")).FullName;
        File.WriteAllText(Path.Combine(bundle, "plan.json"), """{"planId":"p","reviewArm":"candidate-01","arms":[{"armId":"candidate-01","kind":"candidate","candidateFile":"candidate-01.json"}]}""");
        File.WriteAllText(Path.Combine(candidates, "candidate-01.json"), JsonSerializer.Serialize(new
        {
            SchemaVersion = 1, Name = "profile", BaseProfile = "Default", Mods = new[] { "MrMaster" },
            Plugins = new[] { MeshReadWorld.Master.FileName.String }, Changes = Array.Empty<string>()
        }));
        foreach (var (check, exe) in new[] { ("object-overlap", "overlapprobe"), ("placement-contact", "contactprobe"), ("route-cut", "blockprobe") })
            File.WriteAllText(Path.Combine(receipts, $"geometry.{check}__candidate-01__arm.json"),
                JsonSerializer.Serialize(new { adapter = new { kind = "ordersweep-probe", exe,
                    args = new[] { "--order", "{order}", "--emit", "{emit}", "--base", "{base}" }, populationFlag = "--population", commonFlags = true } }));
        var row = new ConflictRow(ConflictIo.RowIdentity("OVERLAP", a.ToString(), b.ToString(), "a"), "geometry.object-overlap",
            "OVERLAP", "a", "b", "", a.ToString(), b.ToString(), null, MeshReadWorld.Cell.ToString(), null, null, null, null, "measured", null);
        var log = new List<string>();
        RecheckResult Run() => Recheck.RunAll(bundle, "candidate-01", row, Path.GetFileName(patch), Path.GetDirectoryName(patch)!,
            w.Instance, "Default", game, dir, RunEngine.OfBuiltIn(TestBuild.Runcontrol), TestBuild.Program("conflictdiff"),
            [], TestBuild.Layout.Root, log.Add, disabled: NudgeProofLayout.Disabled(edits), moved: [a.ToString()],
            asked: edits.Select(Recheck.Asked).ToArray());
        if (!withMesh)
        {
            var ex = Assert.Throws<InvalidOperationException>(Run);
            Assert.Contains("not confirmed", ex.Message);
            Assert.Contains("Object support", ex.Message);
            Assert.False(File.Exists(Path.Combine(dir, "proof-receipt.json")));
            return;
        }
        var result = Run();
        Assert.Equal(PatchClass.Mixed, result.Delta!.Class);
        Assert.Equal(RecheckDelta.Sha256Of(patch), result.Delta.Sha256);
        Assert.Equal(4, result.Coverage!.Measured);
        Assert.Equal(2, result.RouteEach!.Count);
        using var receipt = JsonDocument.Parse(File.ReadAllText(result.Receipt!));
        Assert.Equal(2, receipt.RootElement.GetProperty("routeArms").GetArrayLength());
        foreach (var probe in new[] { "overlapprobe", "contactprobe", "blockprobe" })
            Assert.Equal(2, log.Count(s => s.StartsWith(probe + " ") && s.Contains(": exit 0,")));
        Assert.NotEqual("resolved", result.Row.Word);
        Assert.DoesNotContain(NudgeProofRule.Verdict(TrialRecheck.ForMove(result, DifferentialRows.Credit(
            ConflictIo.Read(Before), ConflictIo.Read(After)), Before, After, a.ToString(), [row.Identity], "")).Word,
            new[] { "clear", "resolved here, but" });
    }

    [Fact]
    public void Move_and_disable_alone_keep_their_own_results()
    {
        var move = Check(Plan(Move(Sack)));
        Assert.Null(move.Disabled);
        Assert.True(Prove(move).Confirmed);
        var off = Check(Plan(Disable(Crate)));
        Assert.Null(off.Nudged);
        Assert.Equal(Crate, off.Disabled);
        Assert.Equal("resolved", off.Row.Word);
        Assert.Empty(off.ContactNew!);
        Assert.False(Prove(off).Confirmed);
        var unsupported = Check(Plan(Disable(Crate)), lostSupport: Pair(Cup, Crate, "CONTACT"));
        Assert.Contains("without support", Recheck.Banner(unsupported));
    }

    [Fact]
    public async Task One_trial_puts_the_sack_in_the_crates_old_place_and_checks_both()
    {
        var staged = new List<PendingEdit> { Disable(Crate) };
        int writes = 0;
        SceneEdits? plan = null;
        var lane = new TrialLane(dir, (edits, patch, path) =>
        {
            writes++;
            plan = Plan(edits.ToArray());
            Assert.Equal(2, edits.Count);
            Assert.Equal(plan.Places.Single(p => p.Key == Crate).Home, plan.Places.Single(p => p.Key == Sack).At);
            return Task.FromResult(patch);
        }, (_, _, _, _, _) => Task.FromResult(Trial(Check(plan!, change: d =>
        {
            d[Crate] = new("held", "already blocked", [Post]) { Unjudged = [Box] };
        }))), p => (p, ""), _ => []);
        var trial = await lane.ProveAsync(Move(Sack), 1, true, default, staged);
        Assert.Equal(1, writes);
        Assert.Equal("clear", NudgeProofRule.Verdict(trial).Word);
        Assert.Empty(trial.Result.Scene!.Findings);
        Assert.Contains(Post, trial.Result.Route!.Remains);
        Assert.Contains(Box, trial.Result.Route.Unjudged);
        var feedback = NudgeGhosts.Feedback.From(Prove(trial.Result));
        Assert.Equal("Clears the overlap. A path stays blocked.", feedback.Headline);
        Assert.Contains(Post, feedback.Detail);
        Assert.Contains(Box, feedback.Detail);
        Assert.Contains("Crate disabled", feedback.Detail);
        Assert.Single(staged);
        Assert.True(staged[0].Disable);
    }

    [Fact]
    public void A_cup_loses_support_when_the_crate_is_disabled_without_rejecting_the_sack()
    {
        var r = Check(Plan(Move(Sack), Disable(Crate)), lostSupport: Pair(Cup, Crate, "CONTACT"));
        var problem = Assert.Single(r.Scene!.Findings);
        Assert.Equal(Cup, problem.Subject);
        Assert.Equal(Crate, Assert.Single(problem.Owners));
        Assert.Empty(Trial(r).ContactNew!);
        var proof = Prove(r);
        Assert.False(proof.Confirmed);
        Assert.False(NudgeRule.Rejected(proof.Note));
        Assert.True(NudgeRule.Unproven(proof.Note));
        var feedback = NudgeGhosts.Feedback.From(proof);
        Assert.Equal("Check the other edits", feedback.Headline);
        Assert.Contains("Disabling Crate leaves Cup without support", feedback.Detail);
    }

    [Fact]
    public void A_new_collision_or_path_cut_rejects_the_move_and_a_cut_elsewhere_stops_the_scene()
    {
        var plan = Plan(Move(Sack), Disable(Crate));
        Assert.Equal("new conflict", Prove(Check(plan, Pair(Post, Sack))).Word);
        var cut = new RouteArmResult("cut", "A path is blocked.", []);
        Assert.Equal("route cut", Prove(Check(plan, change: d => d[Sack] = cut)).Word);
        Assert.Equal("other edit", Prove(Check(plan, change: d => d[Crate] = cut)).Word);
    }

    [Fact]
    public void The_two_route_windows_share_a_new_blockage_and_missing_evidence_is_not_a_pass()
    {
        var plan = Plan(Move(Sack), Disable(Crate));
        var all = new HashSet<string>([Sack, Crate], StringComparer.OrdinalIgnoreCase);
        RouteRun Read(string neighbour, string window)
        {
            File.WriteAllText(Before + ".routes", JsonSerializer.Serialize(new
            {
                Judged = new[] { Sack, Crate, Post }.Select(k => new
                {
                    FormKey = k, Verdict = k == Post ? neighbour : "NotMeasured", NearOf = new[] { k == Post ? window : k }
                })
            }));
            return RouteCutProof.Read(Before + ".routes");
        }
        var before = Read("None", Crate);
        RecheckResult With(RouteRun after) => Check(plan, change: d =>
        {
            foreach (var key in all) d[key] = RouteCutProof.JudgeOf(before, after, key, all);
        });
        var shared = With(Read("Blocked", Sack));
        Assert.All(shared.RouteEach!.Values, r => Assert.Equal("cut", r.Word));
        Assert.Equal("route cut", Prove(shared).Word);
        Assert.Equal("other edit", Prove(With(Read("Blocked", Crate))).Word);
        Assert.False(Prove(With(Read("Unknown", Crate))).Confirmed);
        Assert.False(Prove(With(Read("Unjudgeable", Crate))).Confirmed);
    }

    [Fact]
    public void A_support_row_reuses_its_check_and_cannot_stand_in_for_a_moves_overlap()
    {
        var plan = Plan(Move(Sack), Disable(Crate));
        var result = Check(plan);
        var rows = DifferentialRows.Credit(ConflictIo.Read(Before), ConflictIo.Read(After));
        var supportOnly = plan.Check(result, rows, true, _ => throw new Exception("Ran the support check twice."),
            _ => result.RouteEach!, default);
        Assert.False(Prove(supportOnly).Confirmed);
        Assert.Contains("open an overlap", Recheck.NudgeOutcome(supportOnly));
    }

    [Fact]
    public async Task The_batch_proof_keeps_both_owners_and_cannot_lose_a_disables_finding()
    {
        var plan = Plan(Move(Sack), Disable(Crate), Move(Box), Disable(Post));
        var both = Check(plan, Pair(Sack, Box));
        Assert.Equal(new[] { Sack, Box }, Assert.Single(both.Scene!.Findings).Owners);
        Task<NudgeBatchProved> Batch(RecheckResult r)
        {
            var lane = new NudgeBatchLane((_, _) => throw new Exception(), (_, _) => throw new Exception(),
                (_, _) => Task.FromResult(new NudgeBatchProofRun(r, Before, After,
                    r.RouteEach!.ToDictionary(kv => FormKey.Factory(kv.Key), kv => kv.Value), "trial")),
                (_, _) => throw new Exception()) { RowIdsOf = k => [Id(k.ToString())] };
            return lane.ProveStagedAsync("cell", "cell#1", [Move(Sack), Move(Box)], default);
        }
        var bad = await Batch(both);
        Assert.False(bad.Confirmed);
        Assert.All(bad.Notes.Values, n => Assert.True(NudgeRule.Rejected(n)));
        var elsewhere = await Batch(Check(plan, lostSupport: Pair(Cup, Crate, "CONTACT")));
        Assert.False(elsewhere.Confirmed);
        Assert.Contains(Cup, elsewhere.Detail);
        Assert.Contains(Crate, elsewhere.Detail);
        Assert.DoesNotContain("Drop rejected moves", elsewhere.Banner);
        Assert.All(elsewhere.Notes.Values, n => Assert.True(NudgeRule.Unproven(n) && !NudgeRule.Rejected(n)));
        var combined = await Batch(Check(plan, Pair(Sack, Cup), Pair(Cup, Crate, "CONTACT")));
        Assert.False(combined.Confirmed);
        Assert.True(NudgeRule.Rejected(combined.Notes[FormKey.Factory(Sack)]));
        Assert.True(NudgeRule.Unproven(combined.Notes[FormKey.Factory(Box)]));
        Assert.Contains(Crate, combined.Detail);
        var incomplete = await Batch(Check(plan, change: d => d.Remove(Box)));
        Assert.False(incomplete.Confirmed);
        Assert.DoesNotContain("Drop rejected moves", incomplete.Banner);
        Assert.All(incomplete.Notes.Values, n => Assert.True(NudgeRule.Unproven(n)));
        Assert.True((await Batch(Check(plan))).Confirmed);
    }

    [Fact]
    public void Missing_checks_or_unattributed_rows_never_confirm_a_clear_overlap()
    {
        var plan = Plan(Move(Sack), Disable(Crate));
        var good = Check(plan);
        Assert.True(Prove(good).Confirmed);
        foreach (var r in new[] { Check(plan, missingContact: true), Check(plan, unmeasured: true),
                 Check(plan, change: d => d.Remove(Crate)), Check(plan, change: d => d.Remove(Sack)),
                 Check(plan, change: d => d[Sack] = new("not run", "absent", [])),
                 Check(plan, change: d => d[Crate] = new("not confirmed", "lost coverage", [])),
                 Check(plan, Pair(Box, Post)), good with { Verdict = "DIFFERENTIAL-UNJUDGED" } })
        {
            Assert.False(Prove(r).Confirmed);
            Assert.NotEqual("resolved", Recheck.NudgeOutcome(r));
        }
    }

    [Fact]
    public async Task Cancelling_the_private_write_and_undoing_the_disable_cannot_publish_the_trial()
    {
        using var stop = new CancellationTokenSource();
        var session = new EditSession(new[] { DisableTests.Drawn(FormKey.Factory(Crate), default, default, 1) });
        session.StageDisable(FormKey.Factory(Crate));
        var snapshot = session.Net().ToArray();
        var lane = new TrialLane(dir, (edits, patch, _) =>
        {
            session.Undo();
            stop.Cancel();
            return Task.FromResult(patch);
        }, (_, _, _, _, _) => throw new Exception("A cancelled trial began its probes."), p => (p, ""), _ => []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lane.ProveAsync(Move(Sack), 1, true, stop.Token, snapshot));
        Assert.False(NudgeProofLayout.Same(snapshot, session.Net()));
        Assert.Empty(session.Pending);
    }
}
