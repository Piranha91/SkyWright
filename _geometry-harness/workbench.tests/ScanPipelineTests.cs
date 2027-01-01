using System.Text.Json;
using SkyWright.RunLog;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The Start page's channel read from a scan's own records: the order, each check's two runs, a level only from a
/// real counter, the two checks that share a probe told apart, a stopped scan, a failed check, and the page's short lines.
/// The records have the shape of the recorded 25-minute scan of JK's Skyrim (no-console-windows lane, runs/full1).</summary>
[Collection("Shell"), Trait("tier", "unit")]   // one test draws the channel, which is the window's (static)
public sealed class ScanPipelineTests : IDisposable
{
    readonly string _run = Path.Combine(Path.GetTempPath(), "hc-wb-pipe-" + Guid.NewGuid().ToString("N"), "run");
    readonly DateTimeOffset _t0 = new(2026, 12, 1, 9, 34, 54, TimeSpan.Zero);
    readonly List<RunRecord> _history = new();
    readonly Dictionary<string, object> _ledger = new();
    const string Mod = "JK's Skyrim";

    public ScanPipelineTests() => Directory.CreateDirectory(Path.Combine(_run, "runlog", "active"));
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_run)!, true); } catch { } }

    // the order a recorded scan settled its rows in (full1's history): the truth the drawing order must match
    static readonly string[] RecordedOrder =
    {
        "loadability.masters-and-order", "geometry.placement-contact", "geometry.navmesh-ownership", "geometry.object-overlap",
        "environment.land-seams", "environment.water-boundaries", "geometry.fixture-empty-space", "geometry.bos-overlay", "geometry.route-cut",
        "functional.quest-alias-split", "state.switch-census", "state.conditional-geometry", "records.contested-fields", "records.cell-attributes",
        "geometry.declared-dependencies", "environment.lighting",
    };

    // the checks a scan runs today: the recorded ones and the load door check, which was held back when that scan was recorded
    static readonly string[] ChecksRun = [.. RecordedOrder, "geometry.load-door"];

    static IReadOnlyList<PipePlanned> Plan(params string[] off) =>
        ScanPipeline.RegistryOrder(Launcher.Registry()).Where(c => Launcher.ProbeKinds.Contains(c.Kind) && !c.Held)
            .Select(c => new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe,
                c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : off.Contains(c.Id) ? "switched off" : null)).ToList();

    RunRecord Rec(string op, double start, double? end, RunOutcome outcome = RunOutcome.Ok, string? parent = null, RunStage? stage = null, bool dead = false)
    {
        var r = new RunRecord
        {
            // an open record's process is this test's own (alive) unless it is dead (a probe killed or crashed, its record
            // left open); a finished one names none
            RunId = $"{op}-{Guid.NewGuid():N}", Op = op, ParentRunId = parent, StartedUtc = _t0.AddSeconds(start), Pid = end is null && !dead ? Environment.ProcessId : 0,
            EndedUtc = end is { } e ? _t0.AddSeconds(e) : null, WallSeconds = end is { } e2 ? e2 - start : 0, Outcome = end is null ? RunOutcome.Unknown : outcome,
        };
        if (stage is not null) { r.Stages.Add(stage); r.Stage = stage.Id; }
        if (end is null) File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
        else _history.Add(r);
        return r;
    }

    /// <summary>A check's run on one setup: its record (parented, as evalrun-check writes it) and its probe's own record.</summary>
    void Check(string id, string arm, string exe, double start, double? end, RunOutcome outcome = RunOutcome.Ok, RunStage? stage = null)
    {
        Rec($"{id}__{arm}", start, end, outcome, parent: "evalrun-check-x");
        Rec(exe, start + 0.5, end, outcome, stage: stage);
    }

    // a completed row carries its receipt, as every completed row of a real ledger does (the run copy's 37 of 37); R35 reads
    // it, so a row given none here gets a plain one (a result, no coverage lines), and a test of a missing receipt says so
    void Row(string id, string arm, string status, string? detector = null, string? part = null, string? detail = null, string? receiptPath = null, bool noReceipt = false)
    {
        string key = $"{id}__{arm}" + (part is null ? "" : "__" + part);
        if (receiptPath is null && !noReceipt && status is "completed" or "reused")
        {
            receiptPath = $"receipts/{key}.json";
            Directory.CreateDirectory(Path.Combine(_run, "evaluation", "receipts"));
            File.WriteAllText(Path.Combine(_run, "evaluation", receiptPath), """{"result": {"execution": "completed"}}""");
        }
        _ledger[key] = new { checkId = id, armId = arm, part, status, detector, detail, receiptPath };
    }

    void Pipe(string stage, bool ended = false, double stageAt = 0)
    {
        var r = Rec("runcontrol-run", 0, ended ? 1500 : null);
        foreach (var s in new[] { "census", "prepare", "scope", "plan", "evaluate", "scenes", "bundle" })
        {
            r.Notes.Add($"stage {s} started {(s == stage ? _t0.AddSeconds(stageAt) : _t0):O}");
            if (s == stage) break;
        }
        if (!ended) File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
    }

    // plan.json as runcontrol writes it, the parts the channel reads: each check's arms and their plan status, the setups
    // (baseline: the profile without the selected mods; candidate-01: as it is) and the sweep's probes in its own order
    readonly Dictionary<string, (string Arm, string Status)[]> _planArms = new();
    string[]? _sweepProbes;
    bool _plan;
    // each check's required flag and prerequisites, written only when a test gives them (the plan's schedule reads them)
    readonly Dictionary<string, (bool Required, string[] Prerequisites)> _planOrder = new();

    void PlanJson(string[]? sweepProbes = null, params (string Id, string BaselineStatus, string CandidateStatus)[] checks)
    {
        _plan = true; _sweepProbes = sweepProbes;
        foreach (var (id, b, c) in checks) _planArms[id] = new[] { ("baseline", b), ("candidate-01", c) };
    }

    PipeModel Read(double now, bool ended = false, bool stopped = false, IReadOnlyDictionary<string, int>? found = null, params string[] off)
    {
        File.WriteAllLines(Path.Combine(_run, "runlog", "history.jsonl"), _history.Select(h => JsonSerializer.Serialize(h, RunContract.Json).ReplaceLineEndings("")));
        Directory.CreateDirectory(Path.Combine(_run, "evaluation"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "ledger.json"), JsonSerializer.Serialize(new { schemaVersion = 1, entries = _ledger }));
        if (_plan)
            File.WriteAllText(Path.Combine(_run, "evaluation", "plan.json"), JsonSerializer.Serialize(new
            {
                schemaVersion = 2,
                arms = new object[]
                {
                    new { armId = "baseline", kind = "baseline", provenance = new { arm = "without-selection", role = "the profile without the selected mods" } },
                    new { armId = "candidate-01", kind = "candidate", provenance = new { arm = "combined", role = "the profile as it is" } },
                },
                checks = _planArms.Select(kv =>
                {
                    var c = new Dictionary<string, object> { ["checkId"] = kv.Key, ["arms"] = kv.Value.Select(a => new { armId = a.Arm, status = a.Status }).ToArray() };
                    if (_planOrder.TryGetValue(kv.Key, out var o)) { c["required"] = o.Required; c["prerequisites"] = o.Prerequisites; }
                    return c;
                }).ToArray(),
                ordersweepProbes = _sweepProbes ?? new[] { "contactprobe", "navownprobe", "overlapprobe", "seamprobe", "waterprobe" },
            }));
        return ScanPipeline.Read(_run, Plan(off), _t0.AddSeconds(now), ended, stopped, found);
    }

    /// <summary>The sweep up to its fifth lane: four lanes finished (baseline, then each probe, its reverse and the comparison).</summary>
    void ThroughFourLanes()
    {
        Check("loadability.masters-and-order", "baseline", "scopeprobe", 105, 113, RunOutcome.Refused);
        Check("loadability.masters-and-order", "candidate-01", "scopeprobe", 114, 124);
        Row("loadability.masters-and-order", "baseline", "completed", "no-finding");
        Row("loadability.masters-and-order", "candidate-01", "completed", "no-finding");
        // the sweep's own plan record, as the recorded scan wrote it: 5 probes, then 15 probe-arms (run, reverse, comparison)
        var plan = Rec("ordersweep-plan", 124.5, null, parent: "evalrun-check-x", stage: new RunStage { Id = "baseline", Processed = 5, Total = 5, Unit = "probes" });
        plan.Stages.Add(new RunStage { Id = "candidates", Processed = 9, Total = 15, Unit = "probe-arms", Step = "measuring with the mod (1 of 3)", StepFor = "seamprobe" }); plan.Stage = "candidates";
        File.WriteAllText(Path.Combine(_run, "runlog", "active", plan.RunId + ".json"), JsonSerializer.Serialize(plan, RunContract.Json));
        double t = 125;
        foreach (var exe in new[] { "contactprobe", "navownprobe", "overlapprobe", "seamprobe", "waterprobe" }) { Rec(exe + "-baseline", t, t + 10, parent: "ordersweep-x"); t += 11; }
        foreach (var exe in new[] { "contactprobe", "navownprobe", "overlapprobe" })
        {
            Rec(exe + "-candidate-01", t, t + 10, parent: "ordersweep-x"); Rec(exe + "-candidate-01-reverse", t + 10, t + 20, parent: "ordersweep-x");
            Rec("diff-" + exe + "-candidate-01", t + 20, t + 21, parent: "ordersweep-x"); t += 22;
        }
    }

    // the recorded scan's ledger (full1), its checks in the order runcontrol wrote their rows, which is the order its
    // schedule reached them (checks the scan did not run included, at their place)
    static readonly string[] Full1Ledger =
    {
        "loadability.masters-and-order", "geometry.navmesh-ownership", "geometry.object-overlap", "geometry.placement-contact",
        "environment.water-boundaries", "environment.land-seams", "geometry.fixture-empty-space", "geometry.terrain-support", "geometry.bos-overlay",
        "geometry.route-cut", "functional.quest-alias-split", "functional.linked-dependencies", "functional.collective-route-connectivity",
        "state.switch-census", "state.conditional-geometry", "environment.generated-output-regeneration", "loadability.dangling-references",
        "loadability.missing-assets", "records.contested-fields", "records.cell-attributes", "records.registration-and-dialogue",
        "geometry.stranded-object", "geometry.load-door", "geometry.declared-dependencies", "environment.occlusion", "environment.lighting",
    };
    static readonly string[] Full1Sweep = { "contactprobe", "navownprobe", "overlapprobe", "seamprobe", "waterprobe" };

    // a copy of it permuted, as a scan under a different schedule would have written it
    static readonly string[] PermutedLedger =
    {
        "loadability.masters-and-order", "environment.lighting", "records.contested-fields", "geometry.placement-contact", "environment.land-seams",
        "geometry.object-overlap", "environment.water-boundaries", "geometry.navmesh-ownership", "geometry.route-cut", "geometry.fixture-empty-space",
        "geometry.bos-overlay", "functional.quest-alias-split", "state.switch-census", "state.conditional-geometry", "records.cell-attributes",
        "geometry.declared-dependencies",
    };
    static readonly string[] PermutedSweep = { "waterprobe", "seamprobe", "overlapprobe", "navownprobe", "contactprobe" };
    static readonly string[] PermutedDrawn =
    {
        "loadability.masters-and-order", "environment.lighting", "records.contested-fields", "environment.water-boundaries", "environment.land-seams",
        "geometry.object-overlap", "geometry.navmesh-ownership", "geometry.placement-contact", "geometry.route-cut", "geometry.fixture-empty-space",
        "geometry.bos-overlay", "functional.quest-alias-split", "state.switch-census", "state.conditional-geometry", "records.cell-attributes",
        "geometry.declared-dependencies",
    };

    [Fact]
    public void BeforeAScanTheChannelDrawsTheOrderTheScanRunsIn()
    {
        // item 36: top to bottom in the order the scan runs them (ScanSchedule over the registry's required checks and
        // prerequisites), the sweep's lanes drawn as one block at the place of its first
        var all = Launcher.Registry();
        var run = SkyWright.Engine.ScanSchedule.Groups(all.Select(c => new SkyWright.Engine.ScheduledCheck(c.Id, c.Required, c.Prerequisites ?? Array.Empty<string>())).ToList())
            .SelectMany(g => g).Select(i => all[i].Id).ToList();
        var reg = run.Select(id => all.Single(c => c.Id == id)).Where(c => Launcher.ProbeKinds.Contains(c.Kind) && !c.Held).ToList();
        var expect = reg.Select(c => c.Id).ToList();
        Assert.Equal("loadability.masters-and-order", expect[0]);                        // everything needs it
        Assert.True(expect.IndexOf("state.conditional-geometry") > expect.IndexOf("records.contested-fields"), "a check ready only after the switch census goes after the checks ready with it");
        var sweep = reg.Where(c => c.Kind == "ordersweep-probe").Select(c => c.Id).ToList();
        int at = expect.IndexOf(sweep[0]);
        expect.RemoveAll(sweep.Contains); expect.InsertRange(at, sweep);
        Assert.Equal(expect, Plan().Select(p => p.Id));
        Assert.Equal(expect, ScanPipeline.Ready(Plan()).Checks.Select(c => c.Id));
    }

    [Fact]
    public void AStepsTimeIsCountedFromItsOwnStartInTheRunsRecord()
    {
        // Piranha's item 14, correction 1: the step's clock is the step's own, not the page's; before the first step it is
        // the run's, and the idle page has none
        Pipe("scope", stageAt: 30);
        var m = Read(now: 77);
        Assert.Equal(("preparing", 2), (m.Phase, m.PrepPart));
        Assert.Equal(47, m.StepSeconds!.Value, 3);
        Assert.Null(ScanPipeline.Ready(Plan()).StepSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DuringAScanTheChannelKeepsTheRegistrysOrder(int which)
    {
        // correction 11: neither the order the scan writes its ledger in nor plan.json's sweep order reorders the channel
        var (ledger, sweep) = which == 0 ? (Full1Ledger, Full1Sweep) : (PermutedLedger, PermutedSweep);
        Pipe("evaluate");
        PlanJson(sweep);
        foreach (var id in ledger) Row(id, "baseline", "completed", "no-finding");
        var m = Read(1500);
        Assert.Equal(RegistryOrder(), m.Checks.Select(c => c.Id));
    }

    /// <summary>The channel's order before a scan: the one it keeps during and after one.</summary>
    List<string> RegistryOrder() => ScanPipeline.Ready(Plan()).Checks.Select(c => c.Id).ToList();

    [Fact]
    public void ChecksStartedButNotYetInTheLedgerKeepTheRegistrysOrder()
    {
        Pipe("evaluate");
        PlanJson();
        Row("loadability.masters-and-order", "baseline", "completed", "no-finding");
        Row("loadability.masters-and-order", "candidate-01", "completed", "no-finding");
        foreach (var id in new[] { "geometry.navmesh-ownership", "geometry.object-overlap", "geometry.placement-contact", "environment.water-boundaries", "environment.land-seams" })
            Row(id, "baseline", "completed", "no-finding");
        Check("functional.quest-alias-split", "baseline", "driftprobe", 900, 910);
        Check("geometry.fixture-empty-space", "baseline", "contactprobe", 950, null);
        var m = Read(960);
        Assert.Equal(RegistryOrder(), m.Checks.Select(c => c.Id));     // correction 11: started or not, a row keeps its place
    }

    [Fact]
    public void TheSweepsPassCountComesFromItsOwnRecords()
    {
        Pipe("evaluate");
        PlanJson();
        // a sweep without the reverse pass: its plan record counts 5 probes, then 10 probe-arms (a run and a comparison each)
        var plan = Rec("ordersweep-plan", 124, null, parent: "evalrun-check-x", stage: new RunStage { Id = "baseline", Processed = 5, Total = 5, Unit = "probes" });
        plan.Stages.Add(new RunStage { Id = "candidates", Processed = 2, Total = 10, Unit = "probe-arms", Step = "measuring with the mod (1 of 2)", StepFor = "navownprobe" }); plan.Stage = "candidates";
        File.WriteAllText(Path.Combine(_run, "runlog", "active", plan.RunId + ".json"), JsonSerializer.Serialize(plan, RunContract.Json));
        double t = 125;
        foreach (var exe in Full1Sweep) { Rec(exe + "-baseline", t, t + 10, parent: "ordersweep-x"); t += 11; }
        Rec("contactprobe-candidate-01", t, t + 10, parent: "ordersweep-x"); Rec("diff-contactprobe-candidate-01", t + 10, t + 11, parent: "ordersweep-x");
        Rec("navownprobe-candidate-01", t + 12, null, parent: "ordersweep-x");
        var m = Read(t + 20);
        Assert.Equal("done", m.Checks.Single(c => c.Id == "geometry.placement-contact").With.State);
        Assert.Equal("measuring with the mod (1 of 2)", m.Checks.Single(c => c.Id == "geometry.navmesh-ownership").With.Pass);
    }

    [Fact]
    public void ACheckMeasuredOnOneSetupFillsItsWholeTubeFromThatRunAndItsLevelAgreesWithItsWords()
    {
        Pipe("evaluate");
        // the recorded scan's plan: lighting is measured only with the selected mods; route cut's baseline does not apply
        PlanJson(null, ("environment.lighting", "not-applicable", "planned"), ("geometry.route-cut", "not-applicable", "planned"));
        Row("geometry.route-cut", "baseline", "not-applicable");
        Check("geometry.route-cut", "candidate-01", "blockprobe", 1500, null, stage: new RunStage { Id = "scan", Processed = 14, Total = 14, Unit = "plugins" });
        Row("geometry.route-cut", "candidate-01", "running");
        var route = Read(1510).Checks.Single(c => c.Id == "geometry.route-cut");
        Assert.Equal("na", route.Without.State);
        Assert.Equal((0.0, 1.0), ScanPipeline.Fill(route));            // no level, and the working stripes fill the tube

        _history.Clear();
        foreach (var f in Directory.GetFiles(Path.Combine(_run, "runlog", "active"))) File.Delete(f);
        _ledger.Clear();
        Pipe("evaluate");
        Row("geometry.route-cut", "baseline", "not-applicable"); Row("geometry.route-cut", "candidate-01", "completed", "finding");
        Check("environment.lighting", "candidate-01", "lightprobe", 1600, null, stage: new RunStage { Id = "cells", Processed = 298, Total = 360, Unit = "scenes" });
        Row("environment.lighting", "candidate-01", "running");
        var light = Read(1620).Checks.Single(c => c.Id == "environment.lighting");
        Assert.Equal("na", light.Without.State);
        var (level, working) = ScanPipeline.Fill(light);
        Assert.Equal(298.0 / 360, level, 6);
        Assert.Equal(83, (int)Math.Round(level * 100));
        Assert.Equal(0, working);
        Assert.Equal("298 of 360 scenes", light.With.Count);
    }

    [Fact]
    public void TheTopBarIsNotFullWhileTheResultsAreStillBeingCollected()
    {
        Pipe("bundle");
        foreach (var id in ChecksRun.Where(i => i != "geometry.bos-overlay"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        var collecting = Read(1400);
        Assert.Equal("collecting", collecting.Phase);
        Assert.Equal(16, collecting.Done);
        Assert.InRange(ScanPipeline.Bar(collecting), 0.9, 0.99);
        Assert.Equal(1, ScanPipeline.Bar(collecting with { Phase = "done", CollectState = "done" }));
        // correction 12: a one-check scan's percent moves with its check's fill, not only when it is done
        var one = collecting with { Phase = "checking", CollectState = "waiting", Planned = 1, Done = 0,
            Checks = new[] { new PipeCheck("geometry.object-overlap", "Overlapping objects", true, "running", new PipeRun("done", 10), new PipeRun("running", 5, 0.5), null) } };
        Assert.InRange(ScanPipeline.Bar(one), 0.4, 0.6);                  // getting ready (1) + 0.75 of the check's tube, of 3 shares
        Assert.Equal("reading the mods", Loading.Short("Reading the mods · 12 of 80 plugins"));
        Assert.Equal("loading cell 001D98:SkyrimSewers.esp", Loading.Short("Loading cell 001D98:SkyrimSewers.esp. | it takes a moment"));
    }

    /// <summary>Correction A4: the preparation's top line is one short line, its explanation behind the "?", and a second
    /// preparation of the same profile is not named again beside it; another load still is.</summary>
    [Fact]
    public void ThePreparationSaysOneShortLineOnce()
    {
        var first = WorldReadPrepare.Words("profile 'Test Drive'", 0, 81);
        Assert.Equal("Preparing 81 plugins · 0 done", first);
        Assert.Equal("Preparing 81 plugins · 0 done", Loading.Line(new[] { first, WorldReadPrepare.Words("profile 'Test Drive'", 12, 81) }));
        Assert.Equal("Preparing 81 plugins · 0 done   · also opening the profile 'Test Drive'",
                     Loading.Line(new[] { first, "Opening the profile 'Test Drive'", "Opening the profile 'Test Drive'" }));
        // B10: a finished scan beside a load is said as itself, never "also"
        Assert.Equal("Loading the scene: 1,385 of 2,450 references   · scan finished in 08:08",
                     Loading.Line(new[] { "Loading the scene: 1,385 of 2,450 references", "Scan finished in 08:08" }));
        Assert.Contains("so its cells open faster", WorldReadPrepare.Why("profile 'Test Drive'"));
        Assert.Contains("waits for it", WorldReadPrepare.Why("profile 'Test Drive'"));
    }

    [Fact]
    public void AScanStartedFromAdvancedDrawsTheChecksItLeftOutAsNotInThisScan()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var l = new Launcher();
        typeof(Launcher).GetProperty(nameof(Launcher.RunFolder), Any)!.SetValue(l, Path.GetDirectoryName(_run));
        l.RunChecks.AddRange(new[] { "loadability.masters-and-order", "geometry.route-cut" });
        l.SetSwitch("environment.lighting", false);
        var plan = l.Planned();
        Assert.Null(plan.Single(p => p.Id == "geometry.route-cut").Bypass);
        Assert.Equal("switched off", plan.Single(p => p.Id == "environment.lighting").Bypass);
        Assert.Equal("not in this scan", plan.Single(p => p.Id == "state.switch-census").Bypass);
    }

    /// <summary>Re-review should-fix 3: the parsed files of an earlier scan are not kept for the window's life; the cache
    /// holds only the run folder read last.</summary>
    [Fact]
    public void TheParseCacheKeepsOnlyTheRunFolderReadLast()
    {
        Check("loadability.masters-and-order", "baseline", "scopeprobe", 105, 113);
        Read(200);
        Assert.Contains(ScanPipeline.CachedPaths(), p => p.StartsWith(_run, StringComparison.OrdinalIgnoreCase));
        var other = Path.Combine(Path.GetTempPath(), "hc-wb-pipe-" + Guid.NewGuid().ToString("N"), "run");
        Directory.CreateDirectory(Path.Combine(other, "runlog", "active"));
        try
        {
            File.WriteAllText(Path.Combine(other, "runlog", "history.jsonl"), "");
            ScanPipeline.Read(other, Plan(), _t0.AddSeconds(10), ended: false, stopped: false);
            Assert.DoesNotContain(ScanPipeline.CachedPaths(), p => p.StartsWith(_run, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(ScanPipeline.CachedPaths(), p => p.StartsWith(other, StringComparison.OrdinalIgnoreCase));
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(other)!, true); } catch { } }
    }

    [Fact]
    public void ThePagesOwnSentencesAreOneSentenceInTheModdersWords()
    {
        var said = new[] { StartPage.FailedLine, StartPage.AgainNote, StartPage.ScanNote, StartPage.BlockedTip,
            StartPage.IncludeLine(Mod, Array.Empty<string>()), StartPage.IncludeLine(Mod, new[] { "ZZ Midden ESP Fix" }) };
        foreach (var s in said)
        {
            Assert.DoesNotContain("probe", s, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("workbench", s, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, s.Count(ch => ch == '.'));                  // one sentence
        }
        // Include some leads to the main button, which checks every ticked mod together (the owner's option A)
        Assert.Contains("then choose Check load order", StartPage.IncludeLine(Mod, Array.Empty<string>()));
    }

    /// <summary>The reader's cost per tick on a recorded scan's run folder (WB_MEASURE_RUN, its <c>run</c> folder): the
    /// first read, which parses every file, and the reads after it, which parse only what changed (nothing here). Written
    /// to WB_MEASURE_OUT; does nothing when WB_MEASURE_RUN is not set (a measurement, not a check).</summary>
    [Fact]
    public void TheReadersCostPerTickOnARecordedScan()
    {
        if (Environment.GetEnvironmentVariable("WB_MEASURE_RUN") is not { Length: > 0 } run || !Directory.Exists(run)) return;
        var plan = Plan();
        var at = DateTimeOffset.UtcNow;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var first = ScanPipeline.Read(run, plan, at, ended: false, stopped: false);
        double cold = sw.Elapsed.TotalMilliseconds;
        const int N = 60;
        sw.Restart();
        for (int i = 0; i < N; i++) ScanPipeline.Read(run, plan, at, ended: false, stopped: false);
        double warm = sw.Elapsed.TotalMilliseconds / N;
        var line = $"run {run}: first read {cold:F1} ms, then {warm:F2} ms per tick (mean of {N}); order {string.Join(", ", first.Checks.Select(c => c.Name))}";
        if (Environment.GetEnvironmentVariable("WB_MEASURE_OUT") is { Length: > 0 } outFile) File.AppendAllText(outFile, line + Environment.NewLine);
        Assert.Equal(17, first.Checks.Count);
    }

    [Fact]
    public void AOneOfOneStageIsAStepNotALevel()
    {
        Pipe("evaluate");
        Check("geometry.declared-dependencies", "candidate-01", "overlapprobe", 1500, null, stage: new RunStage { Id = "emit-artifact", Processed = 0, Total = 1, Unit = "artifacts" });
        var deps = Read(1510).Checks.Single(c => c.Id == "geometry.declared-dependencies");
        Assert.Equal("running", deps.With.State);
        Assert.Null(deps.With.Fraction);
        Assert.Null(deps.With.Count);
    }

    [Fact]
    public void ARetriedSweepShowsOnlyItsLastAttemptAndARecordWhoseProcessIsGoneDidNotFinish()
    {
        Pipe("evaluate");
        // the first attempt of the sweep stopped with contactprobe's baseline failed; the retry's baseline ran clean
        Rec("ordersweep-plan", 120, 130, RunOutcome.Error, parent: "evalrun-check-x");
        Rec("contactprobe-baseline", 121, 129, RunOutcome.Error, parent: "ordersweep-x");
        Rec("ordersweep-plan", 140, null, parent: "evalrun-check-y", stage: new RunStage { Id = "baseline", Processed = 1, Total = 5, Unit = "probes" });
        Rec("contactprobe-baseline", 141, 150, parent: "ordersweep-y");
        // a check whose record is open but whose process has gone (its pid now names another start)
        var gone = Rec("functional.quest-alias-split__baseline", 900, null, parent: "evalrun-check-z");
        gone.ProcessStartUtc = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        File.WriteAllText(Path.Combine(_run, "runlog", "active", gone.RunId + ".json"), JsonSerializer.Serialize(gone, RunContract.Json));
        var m = Read(950);
        Assert.Equal("done", m.Checks.Single(c => c.Id == "geometry.placement-contact").Without.State);
        var quest = m.Checks.Single(c => c.Id == "functional.quest-alias-split");
        Assert.Equal("failed", quest.State);
    }

    [Fact]
    public void AStoppedOrCrashedScansClockStandsStillFromTheMomentTheAppSawItEnd()
    {
        foreach (bool stop in new[] { true, false })
        {
            var dir = Path.Combine(Path.GetTempPath(), "hc-wb-clock-" + Guid.NewGuid().ToString("N"));
            var store = Path.Combine(dir, "run", "runlog");
            Directory.CreateDirectory(Path.Combine(store, "active"));
            try
            {
                // the pipeline's record as a killed runcontrol leaves it: open, never closed
                var pipe = new RunRecord { RunId = "runcontrol-run-x", Op = "runcontrol-run", StartedUtc = DateTimeOffset.UtcNow.AddSeconds(-140), Pid = 0 };
                pipe.Notes.Add("stage evaluate started");
                File.WriteAllText(Path.Combine(store, "active", pipe.RunId + ".json"), JsonSerializer.Serialize(pipe, RunContract.Json));
                var l = new Launcher();
                const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                typeof(Launcher).GetProperty(nameof(Launcher.RunFolder), Any)!.SetValue(l, dir);
                typeof(Launcher).GetProperty(nameof(Launcher.RunState), Any)!.SetValue(l, "running");
                l.RunChecks.Add("loadability.masters-and-order");
                var run = new TaskCompletionSource();
                typeof(Launcher).GetMethod("Track", Any)!.Invoke(l, new object[] { run.Task });
                if (stop) l.AbortRun();
                run.SetResult();                                                    // the program has exited
                var seen = DateTimeOffset.UtcNow;
                var soon = l.Pipeline(now: seen.AddMinutes(3));
                var later = l.Pipeline(now: seen.AddHours(1));
                Assert.Equal(stop ? "stopped" : "failed", soon.Phase);
                Assert.InRange(soon.Seconds, 139, 150);
                Assert.Equal(ScanPipeline.TopLine(soon), ScanPipeline.TopLine(later));
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
    }

    [Fact]
    public void ADoubleClickOrASecondMainButtonCallRightAfterTheStartDoesNotStopTheScan()
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        var start = DateTimeOffset.UtcNow;
        Launcher Going()
        {
            var l = new Launcher();
            typeof(Launcher).GetProperty(nameof(Launcher.RunTask), Any)!.SetValue(l, new TaskCompletionSource().Task);
            typeof(Launcher).GetProperty(nameof(Launcher.RunStartedUtc), Any)!.SetValue(l, start);
            return l;
        }
        // the state tool's run ["main"] sent twice: the second, 0.3 s after the start, is taken as part of the start
        var twice = Going();
        Assert.Equal("The scan has just started, so this did not stop it; press Abort again to stop it.", twice.Main(now: start.AddMilliseconds(300)));
        Assert.NotEqual("aborted", twice.RunState);
        Assert.Equal("Stopping the scan and every check it started.", twice.Main(now: start.AddSeconds(2)));
        // a click on the Stop the page has drawn stops it at once
        var seen = Going();
        seen.Main(seenStop: true, now: start.AddMilliseconds(300));
        Assert.Equal("aborted", seen.RunState);
        // the page's rule for clicks: a single click pressed after Stop was drawn
        var drawn = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        Assert.False(StartPage.StopClickCounts(null, drawn, 1));                       // Stop not drawn yet
        Assert.False(StartPage.StopClickCounts(drawn, drawn.AddMilliseconds(-50), 1));  // pressed before it was drawn (queued)
        Assert.False(StartPage.StopClickCounts(drawn, drawn.AddMilliseconds(150), 2));  // the second click of a double click
        Assert.True(StartPage.StopClickCounts(drawn, drawn.AddSeconds(3), 1));
    }

    [Fact]
    public void AfterAFinishedScanNoButtonOffersANewScanTheWindowWouldRefuse()
    {
        const string Blocked = "A re-check is running in the 3D view; start the scan when it has finished.";
        var clashes = StartPage.For(running: false, done: true, clashes: 4238, one: true, Blocked);
        Assert.Equal("Review 4,238 clashes", clashes.Main);
        Assert.True(clashes.MainEnabled);
        Assert.False(clashes.CheckAgain);
        Assert.Equal(StartPage.AgainNote, clashes.Note);
        var clean = StartPage.For(running: false, done: true, clashes: 0, one: true, Blocked);
        Assert.Equal("Check load order", clean.Main);
        Assert.False(clean.MainEnabled);
        Assert.Equal(StartPage.BlockedTip, clean.Tip);
        Assert.False(clean.CheckAgain);
        Assert.Equal(StartPage.AgainNote, clean.Note);
        // nothing in the window refuses: Check again shows and nothing is said
        var free = StartPage.For(running: false, done: true, clashes: 4238, one: true, null);
        Assert.True(free.CheckAgain);
        Assert.Null(free.Note);
        Assert.True(StartPage.For(running: false, done: true, clashes: 0, one: true, null).MainEnabled);
    }

    /// <summary>Round 3, point 9: a running tube keeps its clock whole; the words before it may shorten, a time to compare
    /// with after it goes to the tooltip.</summary>
    [Fact]
    public void A_running_tubes_clock_is_split_from_the_words_that_may_shorten()
    {
        Assert.Equal(("measuring with the mod (1 of 3)", "0:12"), ScanPipeline.SplitClock("measuring with the mod (1 of 3) · 0:12"));
        Assert.Equal(("without Skyrim Sewers 4", "1:05"), ScanPipeline.SplitClock("without Skyrim Sewers 4 · 1:05 · usually about 2:00"));
        Assert.Equal(("", "0:08"), ScanPipeline.SplitClock("0:08"));
        Assert.Equal(("skipped, held back", (string?)null), ScanPipeline.SplitClock("skipped, held back"));
        Assert.Equal(("reading what your mods change", "1:02:03"), ScanPipeline.SplitClock("reading what your mods change · 1:02:03"));
    }

    [Fact]
    public void InsideTheSweepALaneWithNoRealCounterIsWorkingWithoutALevel()
    {
        Pipe("evaluate");
        ThroughFourLanes();
        Rec("seamprobe-candidate-01", 300, null, parent: "ordersweep-x");
        Rec("seamprobe", 300.5, null, stage: new RunStage { Id = "scan", Processed = 13, Total = 14, Unit = "plugins" });
        // the sweep marks every row of its five checks running at once (seen in a real scan); the records say which runs
        foreach (var id in new[] { "geometry.placement-contact", "geometry.navmesh-ownership", "geometry.object-overlap", "environment.land-seams", "environment.water-boundaries" })
            foreach (var (arm, part) in new[] { ("baseline", "arm"), ("candidate-01", "arm"), ("candidate-01", "reverse"), ("candidate-01", "diff") }) Row(id, arm, "running", part: part);
        var m = Read(302);
        Assert.Equal("checking", m.Phase);
        Assert.Equal(4, m.Done);
        Assert.Equal(16, m.Planned);
        var seams = m.Checks.Single(c => c.Id == "environment.land-seams");
        Assert.Equal("running", seams.State);
        Assert.Equal("done", seams.Without.State);
        Assert.Equal("running", seams.With.State);
        Assert.Null(seams.With.Fraction);                         // a plugin read is not the probe's work: no level
        Assert.Equal("measuring with the mod (1 of 3)", seams.With.Pass);
        // correction 9: those words are runcontrol's (the plan record's step); a lane it has not named is said by its count
        var contact = m.Checks.Single(c => c.Id == "geometry.placement-contact");
        Assert.True(contact.With.Pass is null || contact.With.Pass.StartsWith("run ", StringComparison.Ordinal), contact.With.Pass);
        Assert.Equal("done", m.Checks.Single(c => c.Id == "loadability.masters-and-order").State);   // the ledger accepts scopeprobe's exit 1
        Assert.Equal("waiting", m.Checks.Single(c => c.Id == "environment.water-boundaries").With.State);
        Assert.Equal("bypass", m.Checks.Single(c => c.Id == "geometry.bos-overlay").State);
        Assert.Equal("Check 5 of 16 · Gaps in the landscape · 5:02 so far", ScanPipeline.TopLine(m));
        // a run in passes leaves the time to compare with to the tooltip; a single run says it on its line
        Assert.Equal("measuring with the mod (1 of 3) · 0:02", ScanPipeline.RunWords(Mod, true, seams.With, 22));
        Assert.Equal($"with {Mod} · 0:02 · usually about 0:22", ScanPipeline.RunWords(Mod, true, seams.With with { Pass = null }, 22));
        Assert.Equal("0:44 without the mod", ScanPipeline.TimeToCompare(null, 44));
        Assert.Equal("measuring with the mod (1 of 3) · 0:02", ScanPipeline.RunWords(Mod, true, seams.With, null));
    }

    [Fact]
    public void ACounterWithATotalFillsTheRunAndSaysItsCount()
    {
        Pipe("evaluate");
        Check("environment.lighting", "candidate-01", "lightprobe", 1600, null, stage: new RunStage { Id = "cells", Processed = 298, Total = 360, Unit = "scenes" });
        Row("environment.lighting", "candidate-01", "running");
        var light = Read(1620).Checks.Single(c => c.Id == "environment.lighting");
        Assert.Equal("running", light.State);
        Assert.Equal(298.0 / 360, light.With.Fraction!.Value, 6);
        Assert.Equal("298 of 360 scenes", light.With.Count);
        Assert.Equal($"with {Mod} · 298 of 360 scenes", ScanPipeline.RunWords(Mod, true, light.With, 60));
    }

    /// <summary>Item 35: checks of one group run together. Each reads its own probe's counter (lighting started just
    /// before route-cut, so the earliest live probe is not route-cut's), and a check that waits for memory says so, with
    /// runcontrol's figures in its tooltip; once the scan has ended the wait is not said.</summary>
    [Fact]
    public void ChecksRunningTogetherEachReadTheirOwnProbeAndAMemoryWaitIsSaid()
    {
        Pipe("evaluate");
        Check("environment.lighting", "candidate-01", "lightprobe", 1600, null, stage: new RunStage { Id = "cells", Processed = 10, Total = 100, Unit = "scenes" });
        Check("geometry.route-cut", "candidate-01", "blockprobe", 1600.2, null, stage: new RunStage { Id = "cells", Processed = 3, Total = 4, Unit = "cells" });
        Row("environment.lighting", "candidate-01", "running");
        Row("geometry.route-cut", "candidate-01", "running");
        // a comparison that does not say whose results it compares, started between lighting's start and its probe's: with
        // two checks' programs running it is no check's level (review of round 6, point 10)
        Rec("conflictdiff", 1600.1, null, stage: new RunStage { Id = "pairs", Processed = 7, Total = 9, Unit = "pairs" });
        Directory.CreateDirectory(Path.Combine(_run, "evaluation"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "waiting.json"),
            "{\"schema\": 1, \"checks\": [{\"checkId\": \"state.switch-census\", \"needGB\": 4.0, \"freeGB\": 9.5}]}");
        var m = Read(1620);
        Assert.Equal("3 of 4 cells", m.Checks.Single(c => c.Id == "geometry.route-cut").With.Count);
        Assert.Equal("10 of 100 scenes", m.Checks.Single(c => c.Id == "environment.lighting").With.Count);
        // the top line says how many are done and how many run, not one check's name (review of round 6, 35 point 7)
        Assert.Equal($"{m.Done} of {m.Planned} checks done · 2 running · {ScanPipeline.Clock(m.Seconds)} so far", ScanPipeline.TopLine(m));
        var census = m.Checks.Single(c => c.Id == "state.switch-census");
        Assert.Equal("waiting", census.State);
        Assert.True(census.WaitsForMemory);
        Assert.Equal("Waiting for memory: it needs about 4 GB beside the checks running and starts when that is free (9.5 GB free now).", census.Why);
        Assert.False(m.Checks.Single(c => c.Id == "records.cell-attributes").WaitsForMemory);
        Assert.False(Read(1620, ended: true).Checks.Single(c => c.Id == "state.switch-census").WaitsForMemory);
    }

    /// <summary>Review of round 6, 35 point 4: when runcontrol could not read free memory it writes no figure, and the
    /// tooltip says so instead of "0 GB free now".</summary>
    [Fact]
    public void AMemoryWaitWithFreeMemoryUnreadSaysSoAndNamesNoFigure()
    {
        var path = Path.Combine(_run, "waiting-unread.json");
        File.WriteAllText(path, "{\"schema\": 1, \"checks\": [{\"checkId\": \"a\", \"needGB\": 4.0, \"freeGB\": null}, {\"checkId\": \"b\", \"needGB\": 2.0, \"freeGB\": 9.5}]}");
        var w = ScanPipeline.MemoryWaits(path);
        Assert.Equal("Waiting for memory: it needs about 4 GB beside the checks running, and free memory could not be read just now, so it waits until it can be or the others end.", w["a"]);
        Assert.DoesNotContain("GB free now", w["a"]);
        Assert.EndsWith("(9.5 GB free now).", w["b"]);
    }

    /// <summary>Last corrections, 35 point 4: an open record whose process number now belongs to a process the app may not
    /// open (here a protected system process) is not alive, and asking does not throw out of the page's refresh.</summary>
    [Fact]
    public void ARecordWhoseProcessNumberTheAppMayNotOpenIsNotAlive()
    {
        var csrss = System.Diagnostics.Process.GetProcessesByName("csrss");
        Assert.NotEmpty(csrss);
        var r = new RunRecord { RunId = "reused", Op = "overlapprobe", StartedUtc = _t0, Pid = csrss[0].Id, ProcessStartUtc = _t0 };
        Assert.False(ProbeRuns.Alive(r));
    }

    /// <summary>The same for Stop: an open record whose process number now belongs to a process the app may not open is
    /// left alone, and stopping does not throw (the app's stop enforcer calls it every second on a timer).</summary>
    [Fact]
    public void StoppingAProbeWhoseProcessNumberTheAppMayNotOpenStopsNothingAndDoesNotThrow()
    {
        var csrss = System.Diagnostics.Process.GetProcessesByName("csrss");
        Assert.NotEmpty(csrss);
        var r = new RunRecord { RunId = "reused-" + Guid.NewGuid().ToString("N"), Op = "overlapprobe", StartedUtc = _t0, Pid = csrss[0].Id, ProcessStartUtc = _t0 };
        File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
        Assert.Empty(ProbeRuns.Abort(Path.Combine(_run, "runlog"), "overlapprobe"));
    }

    /// <summary>Review of round 6, 35 point 3: a probe killed or crashed leaves its record open. Only programs still alive
    /// count: route-cut's dead probe neither shows its frozen level nor keeps its comparison's level hidden.</summary>
    [Fact]
    public void AProbeLeftOpenByACrashNeitherShowsALevelNorHidesTheComparisons()
    {
        Pipe("evaluate");
        Rec("geometry.route-cut__candidate-01", 1600, null, parent: "evalrun-check-x");
        Rec("blockprobe", 1600.5, null, stage: new RunStage { Id = "cells", Processed = 3, Total = 4, Unit = "cells" }, dead: true);
        Check("environment.lighting", "candidate-01", "lightprobe", 1600.2, null, stage: new RunStage { Id = "cells", Processed = 10, Total = 100, Unit = "scenes" });
        Rec("conflictdiff", 1601, null, stage: new RunStage { Id = "pairs", Processed = 7, Total = 9, Unit = "pairs" });
        Row("environment.lighting", "candidate-01", "running");
        Row("geometry.route-cut", "candidate-01", "running");
        var m = Read(1620);
        Assert.Equal("7 of 9 pairs", m.Checks.Single(c => c.Id == "geometry.route-cut").With.Count);
        Assert.Equal("10 of 100 scenes", m.Checks.Single(c => c.Id == "environment.lighting").With.Count);
    }

    [Fact]
    public void TwoChecksThatShareAProbeAreToldApartByTheirOwnRecords()
    {
        Pipe("evaluate");
        Check("records.contested-fields", "baseline", "recordprobe", 1500, 1501);
        Row("records.contested-fields", "baseline", "completed", "no-finding");
        Check("records.contested-fields", "candidate-01", "recordprobe", 1502, null);
        var m = Read(1510);
        Assert.Equal("running", m.Checks.Single(c => c.Id == "records.contested-fields").State);
        Assert.Equal("done", m.Checks.Single(c => c.Id == "records.contested-fields").Without.State);
        var cell = m.Checks.Single(c => c.Id == "records.cell-attributes");
        Assert.Equal("waiting", cell.State);
        Assert.Equal("waiting", cell.Without.State);
    }

    [Fact]
    public void AStoppedScanSaysWhereItStoppedAndARunningCheckShowsStopped()
    {
        Pipe("evaluate", ended: false);
        ThroughFourLanes();
        Rec("seamprobe-candidate-01", 300, null, parent: "ordersweep-x");
        var m = Read(310, ended: true, stopped: true);
        Assert.Equal("stopped", m.Phase);
        Assert.Equal("stopped", m.Checks.Single(c => c.Id == "environment.land-seams").State);
        Assert.Equal("Stopped after 4 checks of 16 · 5:10", ScanPipeline.TopLine(m));
    }

    [Fact]
    public void AFailedCheckAndASetupWithNothingToMeasureAreSaid()
    {
        Pipe("evaluate");
        Check("functional.quest-alias-split", "baseline", "driftprobe", 900, 910, RunOutcome.Error);
        Row("functional.quest-alias-split", "baseline", "failed");
        Row("geometry.route-cut", "baseline", "not-applicable");
        Check("geometry.route-cut", "candidate-01", "blockprobe", 850, 899);
        Row("geometry.route-cut", "candidate-01", "completed", "finding");
        var m = Read(915);
        var quest = m.Checks.Single(c => c.Id == "functional.quest-alias-split");
        Assert.Equal("failed", quest.State);
        Assert.Equal("ended with an error", quest.Result);
        Assert.Equal("error", quest.End!.Kind);
        var route = m.Checks.Single(c => c.Id == "geometry.route-cut");
        Assert.Equal("na", route.Without.State);
        Assert.Equal("done", route.State);
        Assert.Equal("found something", route.Result);
    }

    /// <summary>B21: a check that read records but compared no field (his run's Cells check: 5 versions, 0 fields compared)
    /// says "nothing compared" on its tube and pill, never "nothing found"; an emit from before the count had its own key says
    /// it in its note, and is read the same; a check that compares no fields (no count) keeps "nothing found".</summary>
    [Fact]
    public void ACheckThatComparedNoFieldSaysNothingComparedNotNothingFound()
    {
        Pipe("evaluate", ended: true);
        Directory.CreateDirectory(Path.Combine(_run, "evaluation", "receipts"));
        var checks = new[] { ("records.cell-attributes", """{"Judged": 5, "Compared": 0}"""), ("geometry.route-cut", """{"Judged": 2}"""),
                             ("records.contested-fields", """{"Judged": 3, "Note": "rows 0; fields compared 0; a version is judged when"}""") };
        double t = 100;
        foreach (var (id, line) in checks)
        {
            foreach (var arm in new[] { "baseline", "candidate-01" })
            {
                Check(id, arm, "recordprobe", t, t + 5); t += 6;
                File.WriteAllText(Path.Combine(_run, "evaluation", "receipts", $"{id}__{arm}.json"), "{\"result\": {\"coverage\": [" + line + "]}}");
                Row(id, arm, "completed", "no-finding", receiptPath: $"receipts/{id}__{arm}.json");
            }
        }
        var m = Read(915, ended: true);
        PipeCheck C(string id) => m.Checks.Single(c => c.Id == id);
        Assert.Equal("done", C("records.cell-attributes").State);
        Assert.Equal(CheckCoverage.NothingCompared, C("records.cell-attributes").Result);
        Assert.Equal((CheckCoverage.NothingCompared, false), ScanPipeline.DoneWord(C("records.cell-attributes")));
        Assert.Equal((CheckCoverage.NothingCompared, false), ScanPipeline.DoneWord(C("records.cell-attributes") with { Found = 0 }));
        Assert.Equal("nothing found", C("geometry.route-cut").Result);
        Assert.Equal(CheckCoverage.NothingCompared, C("records.contested-fields").Result);
        Assert.Contains("compared nothing", StartPage.TallyLine(m, StartPage.WithClashes(m, null)));
    }

    /// <summary>R35: "nothing found" only on counts that were read. A receipt that is missing, is not JSON, holds no result,
    /// or a row with no receipt at all, gives "counts not read" on the tube, its sentence in the tooltip, and its own count in
    /// Details' tally; a plain receipt with a result keeps "nothing found".</summary>
    [Fact]
    public void ACheckWhoseReceiptCannotBeReadSaysSoNotNothingFound()
    {
        Pipe("evaluate", ended: true);
        string rc = Path.Combine(_run, "evaluation", "receipts");
        Directory.CreateDirectory(rc);
        double t = 100;
        foreach (var id in new[] { "records.cell-attributes", "geometry.route-cut", "records.contested-fields", "geometry.object-overlap", "geometry.navmesh-ownership" })
            foreach (var arm in new[] { "baseline", "candidate-01" })
            {
                Check(id, arm, "recordprobe", t, t + 5); t += 6;
                if (id == "records.cell-attributes" && arm == "candidate-01") Row(id, arm, "completed", "no-finding", receiptPath: "receipts/gone.json");
                else if (id == "geometry.route-cut" && arm == "candidate-01")
                { File.WriteAllText(Path.Combine(rc, "bad.json"), "{\"result\": {\"coverage\": [ "); Row(id, arm, "completed", "no-finding", receiptPath: "receipts/bad.json"); }
                else if (id == "records.contested-fields" && arm == "candidate-01")
                { File.WriteAllText(Path.Combine(rc, "empty.json"), "{\"validation\": {}}"); Row(id, arm, "completed", "no-finding", receiptPath: "receipts/empty.json"); }
                else if (id == "geometry.object-overlap" && arm == "candidate-01") Row(id, arm, "completed", "no-finding", noReceipt: true);
                else Row(id, arm, "completed", "no-finding");
            }
        var m = Read(915, ended: true);
        PipeCheck C(string id) => m.Checks.Single(c => c.Id == id);
        foreach (var (id, why) in new[]
                 {
                     ("records.cell-attributes", "Its counts could not be read: its receipt gone.json is missing, so whether it found anything is not known. Try \"Run only this check\"."),
                     ("records.contested-fields", "Its counts could not be read: its receipt empty.json holds no result, so whether it found anything is not known. Try \"Run only this check\"."),
                     ("geometry.object-overlap", "Its counts could not be read: the scan recorded no receipt for it, so whether it found anything is not known. Try \"Run only this check\"."),
                 })
        {
            Assert.Equal("done", C(id).State);
            Assert.Equal("counts not read", C(id).Result);
            Assert.Equal(("counts not read", false), ScanPipeline.DoneWord(C(id)));
            Assert.Equal(("counts not read", false), ScanPipeline.DoneWord(C(id) with { Found = 0 }));
            Assert.Equal(why, C(id).Why);
        }
        Assert.Equal("counts not read", C("geometry.route-cut").Result);
        Assert.StartsWith("Its counts could not be read: its receipt bad.json could not be read (", C("geometry.route-cut").Why);
        Assert.Equal("nothing found", C("geometry.navmesh-ownership").Result);   // its receipt read: a result, no coverage lines
        Assert.Null(StartPage.WithClashes(m, null));                             // not "no check found anything"
        // of the plan's 16, the 5 this ledger ran: 1 read and 4 not (the other 11 are said apart, as checks with no result)
        Assert.StartsWith("Of the 16 checks, 1 finished, 4 whose counts could not be read", StartPage.TallyLine(m, StartPage.WithClashes(m, null)));
    }

    /// <summary>Review of round 3, should-fix 1: a check runcontrol refused to start (ledger blocked(...), as lighting was in
    /// the lane's real two-mod scan) is not "did not finish": it could not run here, it counts as finished, and it carries
    /// the receipt's own sentence (runcontrol owns it) for its tooltip and Details.</summary>
    [Fact]
    public void ACheckRuncontrolRefusedToStartCouldNotRunHereAndSaysTheReceiptsSentence()
    {
        const string Why = "Without the selected mods the profile loads only what the selection itself needs, so nothing can clash with it; scan a profile with other mods.";
        Pipe("bundle", ended: true);
        foreach (var id in ChecksRun.Where(i => i is not "geometry.bos-overlay" and not "environment.lighting"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        PlanJson(null, ("environment.lighting", "not-planned", "planned"));
        _ledger["environment.lighting__candidate-01"] = new { checkId = "environment.lighting", armId = "candidate-01", part = (string?)null, status = "blocked(lighting-arrangements)",
            detector = (string?)null, receiptPath = "receipts/environment.lighting__candidate-01.json" };
        Directory.CreateDirectory(Path.Combine(_run, "evaluation", "receipts"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "receipts", "environment.lighting__candidate-01.json"),
            JsonSerializer.Serialize(new { checkId = "environment.lighting", result = new { execution = "blocked(lighting-arrangements)", note = Why } }));
        var m = Read(1500, ended: true);
        var light = m.Checks.Single(c => c.Id == "environment.lighting");
        Assert.Equal("blocked", light.State);
        Assert.Equal("could not run here", light.Result);
        Assert.Equal(Why, light.Why);
        Assert.Equal(m.Planned, m.Done);
        Assert.Equal("done", m.Phase);
        Assert.Equal("\"Orphaned or blocked lights\" could not run here: " + Why, StartPage.BlockedLine(light.Name, light.Why));
    }

    /// <summary>A ledger row runcontrol accounted without running the check (blocked(...)), with its receipt and the
    /// receipt's own note, as Executor.Account writes them.</summary>
    void BlockedRow(string id, string arm, string status, string note)
    {
        _ledger[$"{id}__{arm}"] = new { checkId = id, armId = arm, part = (string?)null, status, detector = (string?)null, receiptPath = $"receipts/{id}__{arm}.json" };
        Directory.CreateDirectory(Path.Combine(_run, "evaluation", "receipts"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "receipts", $"{id}__{arm}.json"),
            JsonSerializer.Serialize(new { checkId = id, result = new { execution = status, note } }));
    }

    /// <summary>Review of round 4, must-fix 1: runcontrol writes blocked(...) for failures too (a failed prerequisite, a
    /// missing program). Only a refusal by design (today lighting's) reads "could not run here"; a failure stays "did not
    /// finish" in the failure state, with none of runcontrol's note on the page, also when the other setup completed.</summary>
    [Fact]
    public void ABlockedCheckThatFailedStaysDidNotFinishAndOnlyARefusalCouldNotRunHere()
    {
        const string Pre = "the prerequisite loadability.masters-and-order is failed on this arm, which decides for this arm: the baseline's answer does not settle it";
        const string Tool = "no Release binary for 'blockprobe' under bin - build it, or stand one in with --probe-cmd";
        const string Light = "Without the selected mods the profile loads only what the selection itself needs, so nothing can clash with it.";
        Pipe("bundle", ended: true);
        foreach (var id in ChecksRun.Where(i => i is not "geometry.bos-overlay" and not "environment.lighting" and not "geometry.route-cut" and not "records.cell-attributes"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        // a failed prerequisite on the with-mods setup; the setup without them completed
        Row("records.cell-attributes", "baseline", "completed", "no-finding");
        BlockedRow("records.cell-attributes", "candidate-01", "blocked(prerequisite:loadability.masters-and-order)", Pre);
        // a missing program on both setups
        BlockedRow("geometry.route-cut", "baseline", "blocked(tool-missing)", Tool);
        BlockedRow("geometry.route-cut", "candidate-01", "blocked(tool-missing)", Tool);
        PlanJson(null, ("environment.lighting", "not-planned", "planned"));
        BlockedRow("environment.lighting", "candidate-01", "blocked(lighting-arrangements)", Light);
        var m = Read(1500, ended: true);
        foreach (var (id, word) in new[] { ("records.cell-attributes", "needed another check to pass"), ("geometry.route-cut", "found no program to run") })
        {
            var c = m.Checks.Single(x => x.Id == id);
            Assert.True(c.State == "failed", $"{id}: {c.State}");
            Assert.Equal(word, c.Result);
            Assert.Null(c.Why);
            Assert.DoesNotContain(Pre, c.End!.Sentence);
            Assert.DoesNotContain(Tool, c.End.Sentence);
        }
        var light = m.Checks.Single(c => c.Id == "environment.lighting");
        Assert.Equal("blocked", light.State);
        Assert.Equal("could not run here", light.Result);
        Assert.Equal(Light, light.Why);
        Assert.True(ScanPipeline.RefusedByDesign("blocked(lighting-arrangements)"));
        foreach (var s in new[] { "blocked(prerequisite:x.y)", "blocked(tool-missing)", "blocked(no-target)", "blocked(uncontained)", "blocked(payload-missing)", "blocked(candidate-changed)", "blocked(census-unreadable)", "completed" })
            Assert.False(ScanPipeline.RefusedByDesign(s), s);
    }

    /// <summary>The owner's rule (2026-12-01): no check reads "did not finish". In one ended scan: a program that ended with
    /// an error on one setup (its comparison then has nothing to compare: the error is said, the root), a failed prerequisite,
    /// a missing program, lighting's unreadable plugin header (a failure, not a refusal), and a check the scan never reached
    /// (review should-fix 4: counted, not left out). Each reads its own words on its tube, its own sentence in its tooltip
    /// and Details, and the finished line and top strip count them in the same words.</summary>
    [Fact]
    public void EveryWayACheckEndsWithoutAResultSaysWhatHappenedAndWhatToTry()
    {
        Pipe("bundle", ended: true);
        var ended = new[] { "geometry.placement-contact", "records.cell-attributes", "geometry.route-cut", "environment.lighting", "functional.quest-alias-split" };
        foreach (var id in ChecksRun.Where(i => i is not "geometry.bos-overlay" && !ended.Contains(i)))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        Row("geometry.placement-contact", "baseline", "rejected(exit-nonzero)", part: "arm");
        Row("geometry.placement-contact", "candidate-01", "blocked(no-baseline-measurement)", part: "arm");
        Row("records.cell-attributes", "baseline", "completed", "no-finding");
        BlockedRow("records.cell-attributes", "candidate-01", "blocked(prerequisite:loadability.masters-and-order)", "the prerequisite loadability.masters-and-order is failed on this arm");
        BlockedRow("geometry.route-cut", "baseline", "blocked(tool-missing)", "no Release binary for 'blockprobe' under bin");
        BlockedRow("geometry.route-cut", "candidate-01", "blocked(tool-missing)", "no Release binary for 'blockprobe' under bin");
        PlanJson(null, ("environment.lighting", "not-planned", "planned"));
        BlockedRow("environment.lighting", "candidate-01", "blocked(lighting-arrangements)", "The header of Odd.esp could not be read, so its masters are unknown; check that the file is a plugin and readable.");
        // functional.quest-alias-split: no row and no record, though the scan ended
        var m = Read(1500, ended: true);
        var expect = new Dictionary<string, (string Word, string Starts)>
        {
            ["geometry.placement-contact"] = ("ended with an error", "\"Floating objects\" ended with an error, so it has no result."),
            ["records.cell-attributes"] = ("needed another check to pass", "\"Reverted cell settings\" needs \"Missing masters and load order\" to "),
            ["geometry.route-cut"] = ("found no program to run", "\"Blocked NPC paths\" could not run because its program is missing from this SkyWright folder."),
            ["environment.lighting"] = ("could not read a plugin", "\"Orphaned or blocked lights\" could not read the header of Odd.esp"),
            ["functional.quest-alias-split"] = ("never started", "The scan ended before it started \"Quest markers and objects\""),
        };
        var vague = CheckEndsTests.Vague;
        foreach (var (id, (word, starts)) in expect)
        {
            var c = m.Checks.Single(x => x.Id == id);
            Assert.True(c.State == "failed", $"{id}: {c.State}");
            Assert.Equal(word, c.Result);
            Assert.Null(c.Why);
            Assert.StartsWith(starts, StartPage.EndedLine(c));
        }
        Assert.Equal(m.Planned, m.Done);
        var line = StartPage.FinishedLine(Mod, m with { Phase = "done" }, 0, 0);
        // the ends are counted in the channel's order, the order the scan runs them in (item 36; the same before, during and after, correction 11)
        Assert.Equal("No check found a clash between JK's Skyrim and your load order; 1 check ended with an error, 1 found no program to run, 1 never started, 1 needed another check to pass and 1 could not read a plugin.", line);
        ShellCollection.Ui.Value.Invoke(() =>
        {
            PipelineView.Show(m, Mod, _ => null);
            foreach (var (id, (word, starts)) in expect) Assert.Contains(starts, PipelineView.TipOf(id));
            var shown = string.Join(" | ", StartPageWordsTests.Words(PipelineView.Element));
            foreach (var (_, (word, _)) in expect) Assert.Contains(word, shown);
            Assert.True(vague.All(v => !shown.Contains(v, StringComparison.OrdinalIgnoreCase)), shown);
        });
        Assert.True(vague.All(v => !line.Contains(v, StringComparison.OrdinalIgnoreCase) && !ScanPipeline.TopLine(m with { Phase = "failed" }).Contains(v, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>R125: the over-cut objects (and every route obstacle a navcut box decides) showed only inside Details' one
    /// total for the population, with nothing to try. They are said by reason, in the modder's words, with what to try.</summary>
    [Fact]
    public void Details_says_the_route_obstacles_a_navcut_box_decides_by_reason_and_what_to_try()
    {
        var unj = Launcher.Unjudged(DispositionFixtures.Real("route-reasons"), new[] { "state.conditional-geometry" });
        var line = StartPage.UnjudgedLine(unj, null)!;
        Assert.Contains("2,286 objects near NPC paths it could not test for blocking them (1,197 not judged, 945 no navmesh under it, 117 partly under a navcut box, 27 near a navcut box where the result depends on how much ground is removed)", line);
        Assert.EndsWith(" SkyWright cannot tell whether a character gets past the 144 objects near navcut boxes. SkyWright removes whole navmesh triangles, so it may miss a path past a box. Check these routes in the game.", line);
    }

    /// <summary>Review of round 5, should-fix 1: Details' tally said "6 checks found something … 6 checks did not complete"
    /// under a finished line of 7 checks with clashes, counted from the disposition, and named runcontrol's populations
    /// ("quest aliases", "candidate refs", "LAND"). It is now counted from the channel's model, as the finished line is, and
    /// what checks could not judge is said in plain words, read from the real two-mod scan's disposition.</summary>
    [Fact]
    public void DetailsTallyAgreesWithTheFinishedLineAndSaysWhatChecksCouldNotJudgePlainly()
    {
        // the real scan's channel: 7 checks with clashes, 5 with nothing, 2 stopped, 1 refused here (lane 5, app5b-5)
        var states = Enumerable.Repeat("clash", 7).Concat(Enumerable.Repeat("nothing", 5)).Concat(new[] { "stopped", "stopped", "blocked" }).ToList();
        var checks = states.Select((s, i) => new PipeCheck("c" + i, "Check " + i, false, s is "clash" or "nothing" ? "done" : s, new PipeRun("done"), new PipeRun("done"), null,
            s == "clash" ? "found something" : s == "nothing" ? "nothing found" : s == "blocked" ? "could not run here" : null, s == "clash" ? 5 : s == "nothing" ? 0 : null)).ToList();
        var m = new PipeModel("done", 4, "done", checks, 15, 15, null, 644);
        Assert.Equal("7 checks found 35 clashes between JK's Skyrim and your load order; 1 check could not run here and 2 were stopped.", StartPage.FinishedLine(Mod, m, 7, 35));
        Assert.Equal("Of the 15 checks, 7 found clashes, 5 found nothing, 1 could not run here and 2 were stopped.", StartPage.TallyLine(m, 7));
        // what the real scan's checks could not judge, from its own disposition
        var real = new[] { "geometry.object-overlap", "environment.land-seams", "functional.quest-alias-split", "geometry.navmesh-ownership", "geometry.route-cut",
            "geometry.declared-dependencies", "state.conditional-geometry", "records.contested-fields", "records.cell-attributes", "loadability.masters-and-order" };
        var unj = Launcher.Unjudged(DispositionFixtures.Real("two-mod-lab-scan"), real);
        Assert.Contains(unj, u => u.Check == "functional.quest-alias-split");
        var line = StartPage.UnjudgedLine(unj, "C:\\w\\run\\evaluation\\STATUS.md")!;
        // review of round 6, should-fix 4: each name is true for everything it counts (the switched objects are 1,434, of
        // which 29 have no size: the rest are markers, traps, effect volumes and other kinds it does not measure), says what
        // could not be judged about them, and the page points only to the file that lists them (STATUS.md, not pipeline.log)
        Assert.StartsWith("What some checks could not judge, so those were not checked for clashes: ", line);
        Assert.Contains("Overlapping objects: 617 object models it could not read whole (a mesh missing or partly unreadable), 7,670 placed objects whose shape or placement it could not measure and 17 pairs of objects whose exact shapes it could not compare", line);
        Assert.Contains("Quest markers and objects: 9,492 quest roles it could not tie to one place", line);
        Assert.Contains("1,434 switched objects it does not measure for overlaps, such as markers, traps and effect volumes, or ones with no size", line);
        // review of round 7, should-fix 4: the two checks whose population runcontrol calls "rows" say what they could not judge
        Assert.Contains("Linked objects moved apart: 2,508 links between placed objects it could not judge, such as a link whose object is deleted or has no place or state it can read", line);
        Assert.Contains($"{ProbeNames.Of("geometry.route-cut")}: 2,656 objects near walking paths it could not check, each listed with its reason", line);
        Assert.DoesNotContain("it does not name", line);
        Assert.EndsWith(" C:\\w\\run\\evaluation\\STATUS.md lists each by the check's own reason.", line);
        Assert.DoesNotContain("log", line);
        foreach (var raw in new[] { "candidate refs", "LAND", "alias", "positional", "base records", "rows" })
            Assert.DoesNotContain(raw, line);
        Assert.True(StartPageWordsTests.Banned.All(b => !System.Text.RegularExpressions.Regex.IsMatch(line, $@"\b{b}", System.Text.RegularExpressions.RegexOptions.IgnoreCase)), line);
    }

    /// <summary>Review of round 5, should-fix 5: one setup refused by design and the other completed reads "could not run
    /// here" on its tube (state blocked), and its result, which the state tools report, says the same.</summary>
    [Fact]
    public void ARefusalBesideACompletedSetupHasTheSameResultAsItsTube()
    {
        const string Light = "Without the selected mods the profile loads only what the selection itself needs, so nothing can clash with it.";
        Pipe("bundle", ended: true);
        foreach (var id in ChecksRun.Where(i => i is not "geometry.bos-overlay" and not "environment.lighting"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        Row("environment.lighting", "baseline", "completed", "no-finding");
        BlockedRow("environment.lighting", "candidate-01", "blocked(lighting-arrangements)", Light);
        var light = Read(1500, ended: true).Checks.Single(c => c.Id == "environment.lighting");
        Assert.Equal("blocked", light.State);
        Assert.Equal("could not run here", light.Result);
    }

    /// <summary>Review of round 5, should-fix 8: the bend after a stopped tube stayed grey (app5b-5); a stopped check is over,
    /// as a finished, refused or failed one is, so the channel has passed it.</summary>
    [Fact]
    public void TheChannelHasPassedAStoppedCheck()
    {
        var ready = ScanPipeline.Ready(Plan());
        var m = ready with { Phase = "checking", PrepPart = 4, Checks = ready.Checks.Select(c => c.Id switch
        {
            "geometry.route-cut" => c with { State = "stopped" },
            "functional.quest-alias-split" => c with { State = "running" },
            _ => c,
        }).ToList() };
        Assert.True(PipelineView.Passed(m, "geometry.route-cut"));
        Assert.False(PipelineView.Passed(m, "functional.quest-alias-split"));
    }

    [Fact]
    public void AFinishedScanCarriesEachChecksClashesToReview()
    {
        Pipe("bundle", ended: true);
        foreach (var id in ChecksRun.Where(i => i != "geometry.bos-overlay"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", id == "geometry.route-cut" ? "finding" : "no-finding");
        var m = Read(1500, ended: true, found: new Dictionary<string, int> { ["geometry.route-cut"] = 4 });
        Assert.Equal("done", m.Phase);
        Assert.Equal(16, m.Done);
        Assert.Equal(4, m.Checks.Single(c => c.Id == "geometry.route-cut").Found);
        Assert.Equal("nothing found", m.Checks.Single(c => c.Id == "environment.lighting").Result);
        Assert.Equal("Scan finished in 25:00", ScanPipeline.TopLine(m));   // CORRECTED (B10): names the scan
    }

    [Fact]
    public void ASwitchedOffCheckIsBypassedAndNotCounted()
    {
        Pipe("plan");
        var m = Read(60, off: "functional.quest-alias-split");
        Assert.Equal("preparing", m.Phase);
        Assert.Equal(3, m.PrepPart);
        Assert.Equal(15, m.Planned);
        Assert.Equal("switched off", m.Checks.Single(c => c.Id == "functional.quest-alias-split").Bypass);
        Assert.Equal("Getting ready · planning the checks · 1:00 so far", ScanPipeline.TopLine(m));
    }

    // the recorded scan's scope line, cut after the parts the page reads
    const string ScopeLine = "JK's Skyrim edits 121 cells in Tamriel (DawnstarExteriorAttack, DawnstarExterior04, DawnstarExterior07 and 66 more) and 10 cells in WindhelmWorld (WindhelmMarketplaceExterior, WindhelmPitExterior, WindhelmOrigin and 2 more) and 9 cells in RiftenWorld (RiftenCitySoutheast, RiftenCitySouth, RiftenCityNortheast and 4 more) and 9 cells in MarkarthWorld (MarkarthOrigin, MarkarthKeep, MarkarthMines) and 12 cells in WhiterunWorld (WhiterunSkyforge, WhiterunWindDistrict03, WhiterunPlainsDistrict04 and 6 more) and 10 cells in SolitudeWorld (SolitudeRow02, SolitudeBluePalaceCourtyard, SolitudeCastleDourDistrict01 and 5 more) and 11 cells in DLC2SolstheimWorld (DLC2SkaalVillage03, DLC2SkaalVillage02, DLC2SkaalVillage01) and 12 interiors (XJKMorthalBlacksmithHouse, XJKRoriksteadRegnerHouse, XJKIvarsteadJauffresCorner and 9 more); 3 other enabled plugins touch those cells or the 2 cells around them: Ultimate Markarth Expanded.esp, Ultimate Markarth.esp, Unofficial Skyrim Special Edition Patch.esp. ZZ Midden ESP Fix (pool 2.10.2) (disabled in MO2) also edits these cells; tick it to test them together. Unofficial Skyrim Special Edition Patch (disabled in MO2) also edits these cells; tick it to test them together. Ultimate Markarth Expanded Patch Hub - JK's Skyrim (disabled in MO2) also edits these cells; tick it to test them together. 89 more disabled mods also edit them.";

    [Fact]
    public void TheScanSaysTwoShortLinesFromItsScopeLine()
    {
        var s = ScanPipeline.Scope(ScopeLine)!;
        Assert.Equal(194, s.Cells);
        Assert.Equal(3, s.Others);
        Assert.Equal(92, s.Disabled);
        Assert.Equal("Ultimate Markarth Expanded Patch Hub - JK's Skyrim", s.DisabledNamed[2]);
        var (first, second) = ScanPipeline.ScanLines(Mod, s);
        Assert.Equal("JK's Skyrim changes 194 cells. 3 enabled plugins touch the same cells.", first);
        Assert.Equal("92 disabled mods also edit those cells.", second);
        Assert.Null(ScanPipeline.ScanLines(Mod, s with { Disabled = 0 }).Second);
        Assert.Null(ScanPipeline.Scope("a line in other words"));
        Assert.Equal("4 checks found 27 clashes between JK's Skyrim and your load order.", ScanPipeline.DoneLine(Mod, 4, 27));
        Assert.Equal("No check found a clash between JK's Skyrim and your load order.", ScanPipeline.DoneLine(Mod, 0, 0));
    }

    /// <summary>Review of round 4, should-fix 1: a check the modder stopped ("Stop this check") leaves an open record whose
    /// process is gone, which alone reads as a crash. Given the checks the modder stopped, it reads "stopped", counts as
    /// over, and the finished line says it was stopped; a check that crashed still did not finish.</summary>
    [Fact]
    public void ACheckTheModderStoppedReadsStoppedNotDidNotFinish()
    {
        Pipe("evaluate");
        foreach (var id in ChecksRun.Where(i => i is not "geometry.bos-overlay" and not "geometry.route-cut" and not "records.cell-attributes"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", "no-finding");
        // both killed: an open record each whose process is gone (a pid that is not the record's process)
        foreach (var (id, exe) in new[] { ("geometry.route-cut", "blockprobe"), ("records.cell-attributes", "cellattrprobe") })
        {
            Row(id, "baseline", id == "geometry.route-cut" ? "not-applicable" : "completed", "no-finding");
            foreach (var op in new[] { $"{id}__candidate-01", exe })
            {
                var r = new RunRecord { RunId = $"{op}-{Guid.NewGuid():N}", Op = op, ParentRunId = op == exe ? null : "evalrun-check-x", StartedUtc = _t0.AddSeconds(900),
                    Pid = Environment.ProcessId, ProcessStartUtc = _t0.AddYears(-1), Outcome = RunOutcome.Unknown };
                File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
            }
        }
        File.WriteAllLines(Path.Combine(_run, "runlog", "history.jsonl"), _history.Select(h => JsonSerializer.Serialize(h, RunContract.Json).ReplaceLineEndings("")));
        Directory.CreateDirectory(Path.Combine(_run, "evaluation"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "ledger.json"), JsonSerializer.Serialize(new { schemaVersion = 1, entries = _ledger }));
        var m = ScanPipeline.Read(_run, Plan(), _t0.AddSeconds(960), ended: false, stopped: false, stoppedChecks: new[] { "geometry.route-cut" });
        var route = m.Checks.Single(c => c.Id == "geometry.route-cut");
        Assert.Equal("stopped", route.State);
        Assert.Equal("stopped", route.With.State);
        Assert.Equal("failed", m.Checks.Single(c => c.Id == "records.cell-attributes").State);
        Assert.Equal(m.Planned, m.Done);
        var finished = m with { Phase = "done" };
        Assert.Equal("No check found a clash between JK's Skyrim and your load order; 1 check closed unexpectedly and 1 was stopped.", StartPage.FinishedLine(Mod, finished, 0, 0));
    }

    /// <summary>An open record whose process is gone, written as a killed check leaves it.</summary>
    void Gone(string op, double start, string? parent)
    {
        var r = new RunRecord { RunId = $"{op}-{Guid.NewGuid():N}", Op = op, ParentRunId = parent, StartedUtc = _t0.AddSeconds(start),
            Pid = Environment.ProcessId, ProcessStartUtc = _t0.AddYears(-1), Outcome = RunOutcome.Unknown };
        File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
    }

    /// <summary>Review of round 6, must-fix 1: the ledger row's own detail reaches the page's sentence, so a check that judged
    /// nothing names what it could not judge, and is never read as a damaged file.</summary>
    [Fact]
    public void TheLedgerRowsDetailReachesTheSentence()
    {
        Pipe("evaluate", ended: true);
        Row("records.cell-attributes", "baseline", "completed", "no-finding");
        Row("records.cell-attributes", "candidate-01", "rejected(extraction-failed)", detail: "population 'candidate refs' judged 0 with 5896 unjudgeable: zero findings here is zero assessed subjects");
        var c = Read(1500, ended: true).Checks.Single(x => x.Id == "records.cell-attributes");
        Assert.Equal("failed", c.State);
        Assert.Equal("judged-nothing", c.End!.Kind);
        Assert.Contains("found 5,896 placed objects whose shape or placement it could not measure", c.End.Sentence);
    }

    [Fact]
    public void ARequiredGapFromExcludedVersionsKeepsItsOwnWordsOnTheSetupThatFailed()
    {
        Pipe("evaluate", ended: true);
        Row("records.cell-attributes", "baseline", "completed", "no-finding");
        Row("records.cell-attributes", "candidate-01", "rejected(all-versions-excluded)");
        var c = Read(1500, ended: true).Checks.Single(x => x.Id == "records.cell-attributes");
        Assert.Equal("failed", c.State);
        Assert.Equal("versions-excluded", c.End!.Kind);
        Assert.Contains("compared no fields", c.End.Sentence);
        Assert.DoesNotContain("again", c.End.Sentence);
    }

    /// <summary>Review of round 7, must-fix 2: the sentence names the load order the row it is read from is on. On an equal
    /// rank the row without the ticked mods is the one shown (ScanPipeline's pick), and then no advice to tick a mod is given.</summary>
    [Fact]
    public void ACheckThatJudgedNothingNamesTheLoadOrderOfItsRow()
    {
        Pipe("evaluate", ended: true);
        Row("records.cell-attributes", "baseline", "completed", "no-finding");
        Row("records.cell-attributes", "candidate-01", "rejected(extraction-failed)", detail: Round8EndsTests.Unjudged);
        var with = Read(1500, ended: true).Checks.Single(x => x.Id == "records.cell-attributes").End!.Sentence;
        Assert.StartsWith("On your load order with the ticked mods, \"Reverted cell settings\"", with);
        Assert.EndsWith("Tick a mod with more for this check to judge, or switch this check off.", with);
        Row("records.cell-attributes", "baseline", "rejected(extraction-failed)", detail: Round8EndsTests.Unjudged);
        var both = Read(1500, ended: true).Checks.Single(x => x.Id == "records.cell-attributes").End!.Sentence;
        Assert.StartsWith("On your load order without the ticked mods, \"Reverted cell settings\"", both);
        Assert.DoesNotContain("Tick a mod", both);
    }

    /// <summary>Review of round 7, must-fix 1: "Missing masters and load order" itself refusing the load order with the
    /// ticked mods says which load order, shows its own refusal line from the row, and never sends the modder to itself.</summary>
    [Fact]
    public void ALoadOrderRefusalNamesItsLoadOrderAndShowsTheRefusal()
    {
        Pipe("evaluate", ended: true);
        Row("loadability.masters-and-order", "baseline", "completed", "no-finding");
        Row("loadability.masters-and-order", "candidate-01", "rejected(illegal-configuration)", detail: Round8EndsTests.Detail(Round8EndsTests.MissingMaster));
        var c = Read(1500, ended: true).Checks.Single(x => x.Id == "loadability.masters-and-order");
        Assert.Equal("load-order", c.End!.Kind);
        Assert.StartsWith("\"Missing masters and load order\" found that the game would not load your load order with the ticked mods as written", c.End.Sentence);
        Assert.Contains($"Its own words: \"{Round8EndsTests.MissingMaster}\"", c.End.Sentence);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(c.End.Sentence, "Missing masters and load order"));
    }

    /// <summary>Review of round 6, should-fix 1: runcontrol runs each check's program in a job object that ends it with the
    /// scan (ChildRunner.cs, kill on job close), so a check whose process is gone once the scan has ended was ended with the
    /// scan, not a crash; while the scan still runs, a gone process is a crash.</summary>
    [Fact]
    public void ACheckCutOffBecauseTheScanEndedIsNotACrash()
    {
        Pipe("evaluate");
        Gone("records.cell-attributes__candidate-01", 900, "evalrun-check-x");
        Gone("cellattrprobe", 900.5, null);
        Assert.Equal(CheckEnds.Crashed, Read(960).Checks.Single(x => x.Id == "records.cell-attributes").End!.Kind);
        Assert.Equal(CheckEnds.ScanEnded, Read(960, ended: true).Checks.Single(x => x.Id == "records.cell-attributes").End!.Kind);
    }

    /// <summary>Review of round 6, should-fix 3: a check blocked because an earlier one has no passing result says how that
    /// one ended here: switched off, stopped by the modder, or ended without a result.</summary>
    [Fact]
    public void ThePrerequisiteSentenceFollowsTheEarlierChecksState()
    {
        Pipe("evaluate", ended: true);
        Row("records.cell-attributes", "baseline", "blocked(prerequisite:loadability.masters-and-order)", detail: "the prerequisite loadability.masters-and-order has no accepted receipt on this arm");
        Row("records.cell-attributes", "candidate-01", "blocked(prerequisite:loadability.masters-and-order)");
        var off = Read(1500, ended: true, off: "loadability.masters-and-order").Checks.Single(x => x.Id == "records.cell-attributes");
        Assert.Contains("\"Missing masters and load order\" is switched off", off.End!.Sentence);
        Row("loadability.masters-and-order", "baseline", "rejected(exit-nonzero)");
        Row("loadability.masters-and-order", "candidate-01", "rejected(exit-nonzero)");
        var failed = Read(1500, ended: true).Checks.Single(x => x.Id == "records.cell-attributes");
        Assert.Contains("\"Missing masters and load order\" has no passing result on this load order", failed.End!.Sentence);
    }

    /// <summary>Review of round 4, should-fix 2: the finished line never reads clean when checks did not run. When any check
    /// could not run here or did not finish, the same sentence says how many; a scan in which every check was refused or
    /// failed never says "No check found a clash".</summary>
    [Fact]
    public void TheFinishedLineSaysHowManyChecksCouldNotRunOrDidNotFinish()
    {
        PipeModel Scan(params string[] states)
        {
            var checks = states.Select((s, i) => (s, i, end: s == "failed" ? CheckEnds.For("failed", "Check " + i) : s == "crashed" ? CheckEnds.For(CheckEnds.Crashed, "Check " + i) : null))
                .Select(x => new PipeCheck("c" + x.i, "Check " + x.i, false, x.end is null ? x.s : "failed", new PipeRun(x.s == "done" ? "done" : "failed"), new PipeRun(x.s == "done" ? "done" : "failed"), null,
                    x.s == "done" ? "nothing found" : x.s == "blocked" ? "could not run here" : x.end!.Word, End: x.end)).ToList();
            return new PipeModel("done", 4, "done", checks, checks.Count, checks.Count, null, 900);
        }
        Assert.Equal("No check found a clash between JK's Skyrim and your load order.", StartPage.FinishedLine(Mod, Scan("done", "done"), 0, 0));
        Assert.Equal("No check found a clash between JK's Skyrim and your load order; 1 check could not run here and 2 ended with an error.",
            StartPage.FinishedLine(Mod, Scan("done", "blocked", "failed", "failed"), 0, 0));
        Assert.Equal("2 checks found 9 clashes between JK's Skyrim and your load order; 1 check ended with an error.",
            StartPage.FinishedLine(Mod, Scan("done", "done", "failed"), 2, 9));
        Assert.Equal("No check found anything between JK's Skyrim and your load order; 1 check could not run here.",
            StartPage.FinishedLine(Mod, Scan("done", "blocked"), 0, null));
        // each way of ending is counted in its own words
        Assert.Equal("No check found a clash between JK's Skyrim and your load order; 1 check ended with an error and 1 closed unexpectedly.",
            StartPage.FinishedLine(Mod, Scan("done", "failed", "crashed"), 0, 0));
        // every check refused or failed: nothing ran to the end, and the line does not say none found a clash
        var none = StartPage.FinishedLine(Mod, Scan("blocked", "failed", "failed"), 0, 0);
        Assert.Equal("None of the 3 checks has a result on JK's Skyrim: 1 could not run here and 2 ended with an error.", none);
        // one check run alone (the real app, app6alone: "None of the 1 checks finished", "Of the 1 checks")
        Assert.Equal("The one check on JK's Skyrim has no result: it ended with an error.", StartPage.FinishedLine(Mod, Scan("failed"), 0, 0));
        Assert.Equal("Of the 1 check, 1 ended with an error.", StartPage.TallyLine(Scan("failed"), 0));
        Assert.Equal("None of the 2 checks has a result on JK's Skyrim: 2 could not run here.", StartPage.FinishedLine(Mod, Scan("blocked", "blocked"), 0, null));
    }

    [Fact]
    public void SwitchingOffSwitchCensusSaysConditionalGeometryGoesWithItAndTheMainButtonLeavesThemOut()
    {
        var l = new Launcher();
        Assert.Contains("state.switch-census", l.SwitchedOn());
        var said = l.SetSwitch("state.switch-census", false);
        Assert.Equal("\"Objects that switch on and off\" is off, and \"Clashes after a switch\" with it: it needs the list of enable markers \"Objects that switch on and off\" makes.", said);
        Assert.DoesNotContain("state.switch-census", l.SwitchedOn());
        Assert.DoesNotContain("state.conditional-geometry", l.SwitchedOn());
        Assert.Equal("switched off", l.Planned().Single(p => p.Id == "state.conditional-geometry").Bypass);
        Assert.Equal("\"Clashes after a switch\" is on, and \"Objects that switch on and off\" with it: it makes the list of enable markers \"Clashes after a switch\" needs.", l.SetSwitch("state.conditional-geometry", true));
        Assert.Contains("state.switch-census", l.SwitchedOn());
        // held: off unless switched on (item 33); switching it off says so
        Assert.Equal($"\"{ScanPipeline.ShortName("loadability.dangling-references")}\" is off.", l.SetSwitch("loadability.dangling-references", false));
        Assert.Throws<InvalidOperationException>(() => l.SetSwitch("functional.linked-dependencies", true));   // not a check a scan runs
    }

    [Fact]
    public void WhileAScanRunsTheMainButtonStopsItAsAdvancedsAbortDoes()
    {
        var l = new Launcher();
        var never = new TaskCompletionSource();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, never.Task);
        Assert.Equal("Stopping the scan and every check it started.", l.Main());
        Assert.Equal("aborted", l.RunState);
        Assert.Throws<InvalidOperationException>(() => l.SetSwitch("geometry.route-cut", false));   // a running scan's switches stay
    }

    /// <summary>From the moment a scan is planned the channel draws its checks in the order the scan runs them, and that
    /// order does not change while it runs: the order with only plan.json equals the order once every row is settled, the
    /// rows written as runcontrol's Execute writes them (the plan's schedule, the sweep's checks together at the first's
    /// place). The required flags and prerequisites are a real plan's (scope-arg-list e2e, 2026-11-27), where "Reverted
    /// record changes" is not required and so runs after every required check, not third as the registry lists it.</summary>
    [Fact]
    public void A_planned_scan_keeps_one_order_from_start_to_end()
    {
        var notRequired = new HashSet<string> { "loadability.dangling-references", "loadability.missing-assets", "records.contested-fields",
            "records.cell-attributes", "geometry.stranded-object", "geometry.declared-dependencies", "environment.occlusion", "environment.lighting" };
        var planned = Plan();
        foreach (var c in planned)
        {
            _planArms[c.Id] = new[] { ("baseline", "planned"), ("candidate-01", "planned") };
            _planOrder[c.Id] = (!notRequired.Contains(c.Id), c.Id == "loadability.masters-and-order" ? Array.Empty<string>()
                : c.Id == "state.conditional-geometry" ? new[] { "state.switch-census" } : new[] { "loadability.masters-and-order" });
        }
        _plan = true;
        Pipe("plan");
        var atStart = Read(5).Checks.Select(c => c.Id).ToList();

        var schedule = SkyWright.Engine.ScanSchedule.Ids(planned.Select(c => new SkyWright.Engine.ScheduledCheck(c.Id, _planOrder[c.Id].Required, _planOrder[c.Id].Prerequisites)).ToList());
        // mid-scan: each check read once started with no row yet, once with only its baseline row, and once settled
        bool swept = false;
        double t = 10;
        foreach (var id in schedule)
        {
            var c = planned.Single(p => p.Id == id);
            if (c.Sweep && swept) continue;
            var unit = c.Sweep ? planned.Where(p => p.Sweep).ToList() : new List<PipePlanned> { c };
            if (!c.Sweep)
            {
                Rec($"{c.Id}__baseline", t, null, parent: "evalrun-check-x");
                Assert.Equal(atStart, Read(t + 1).Checks.Select(x => x.Id).ToList());
            }
            foreach (var settled in unit) Row(settled.Id, "baseline", "measured");
            Assert.Equal(atStart, Read(t + 2).Checks.Select(x => x.Id).ToList());
            foreach (var settled in unit) Row(settled.Id, "candidate-01", "measured");
            Assert.Equal(atStart, Read(t + 3).Checks.Select(x => x.Id).ToList());
            swept |= c.Sweep;
            t += 10;
        }
        var atEnd = Read(1500, ended: true).Checks.Select(c => c.Id).ToList();

        Assert.Equal(atEnd, atStart);
        // correction 11: the order is the registry's, as before the scan, not the plan's run order
        Assert.Equal(RegistryOrder(), atStart);
    }

    /// <summary>Item 43: a finished bar's tooltip says how long its check took, and each run's time when it ran twice.</summary>
    [Fact]
    public void AFinishedBarSaysHowLongItsCheckTook()
    {
        var both = new PipeCheck("geometry.object-overlap", "Overlap", true, "done", new PipeRun("done", 65), new PipeRun("done", 3735), null);
        Assert.Equal("Finished in 01:03:20 (without the mod 00:01:05, with it 01:02:15)", ScanPipeline.FinishedTip(both));
        var one = both with { Without = new PipeRun("na") };
        Assert.Equal("Finished in 01:02:15", ScanPipeline.FinishedTip(one));
        Assert.Null(ScanPipeline.FinishedTip(both with { State = "running" }));
    }
}
