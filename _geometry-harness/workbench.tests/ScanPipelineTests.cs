using System.Text.Json;
using SkyWright.RunLog;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The Start page's channel read from a scan's own records: the order, each check's two runs, a level only from a
/// real counter, the two checks that share a probe told apart, a stopped scan, a failed check, and the page's short lines.
/// The records have the shape of the recorded 25-minute scan of JK's Skyrim (no-console-windows lane, runs/full1).</summary>
[Trait("tier", "unit")]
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

    static IReadOnlyList<PipePlanned> Plan(params string[] off) =>
        ScanPipeline.Order(Launcher.Registry()).Where(c => Launcher.ProbeKinds.Contains(c.Kind) && !c.Held)
            .Select(c => new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe,
                c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : off.Contains(c.Id) ? "switched off" : null)).ToList();

    RunRecord Rec(string op, double start, double? end, RunOutcome outcome = RunOutcome.Ok, string? parent = null, RunStage? stage = null)
    {
        var r = new RunRecord
        {
            RunId = $"{op}-{Guid.NewGuid():N}", Op = op, ParentRunId = parent, StartedUtc = _t0.AddSeconds(start), Pid = end is null ? 4242 : 0,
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

    void Row(string id, string arm, string status, string? detector = null, string? part = null) =>
        _ledger[$"{id}__{arm}" + (part is null ? "" : "__" + part)] = new { checkId = id, armId = arm, part, status, detector };

    void Pipe(string stage, bool ended = false)
    {
        var r = Rec("runcontrol-run", 0, ended ? 1500 : null);
        foreach (var s in new[] { "census", "prepare", "scope", "plan", "evaluate", "scenes", "bundle" })
        {
            r.Notes.Add($"stage {s} started {_t0:O}");
            if (s == stage) break;
        }
        if (!ended) File.WriteAllText(Path.Combine(_run, "runlog", "active", r.RunId + ".json"), JsonSerializer.Serialize(r, RunContract.Json));
    }

    PipeModel Read(double now, bool ended = false, bool stopped = false, IReadOnlyDictionary<string, int>? found = null, params string[] off)
    {
        File.WriteAllLines(Path.Combine(_run, "runlog", "history.jsonl"), _history.Select(h => JsonSerializer.Serialize(h, RunContract.Json).ReplaceLineEndings("")));
        Directory.CreateDirectory(Path.Combine(_run, "evaluation"));
        File.WriteAllText(Path.Combine(_run, "evaluation", "ledger.json"), JsonSerializer.Serialize(new { schemaVersion = 1, entries = _ledger }));
        return ScanPipeline.Read(_run, Plan(off), _t0.AddSeconds(now), ended, stopped, found);
    }

    /// <summary>The sweep up to its fifth lane: four lanes finished (baseline, then each probe, its reverse and the comparison).</summary>
    void ThroughFourLanes()
    {
        Check("loadability.masters-and-order", "baseline", "scopeprobe", 105, 113, RunOutcome.Refused);
        Check("loadability.masters-and-order", "candidate-01", "scopeprobe", 114, 124);
        Row("loadability.masters-and-order", "baseline", "completed", "no-finding");
        Row("loadability.masters-and-order", "candidate-01", "completed", "no-finding");
        double t = 125;
        foreach (var exe in new[] { "contactprobe", "navownprobe", "overlapprobe", "seamprobe", "waterprobe" }) { Rec(exe + "-baseline", t, t + 10, parent: "ordersweep-x"); t += 11; }
        foreach (var exe in new[] { "contactprobe", "navownprobe", "overlapprobe" })
        {
            Rec(exe + "-candidate-01", t, t + 10, parent: "ordersweep-x"); Rec(exe + "-candidate-01-reverse", t + 10, t + 20, parent: "ordersweep-x");
            Rec("diff-" + exe + "-candidate-01", t + 20, t + 21, parent: "ordersweep-x"); t += 22;
        }
    }

    [Fact]
    public void TheDrawingOrderIsTheOrderARecordedScanRanItsChecksIn()
    {
        Assert.Equal(RecordedOrder, Plan().Select(p => p.Id).Where(RecordedOrder.Contains).ToArray());
        Assert.Equal(new[] { "Placement Contact", "Navmesh Ownership", "Object Overlap", "Land Seams", "Water Boundaries" }, Plan().Where(p => p.Sweep).Select(p => p.Name));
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
        Assert.Equal(15, m.Planned);
        var seams = m.Checks.Single(c => c.Name == "Land Seams");
        Assert.Equal("running", seams.State);
        Assert.Equal("done", seams.Without.State);
        Assert.Equal("running", seams.With.State);
        Assert.Null(seams.With.Fraction);                         // a plugin read is not the probe's work: no level
        Assert.Equal("pass 1 of 3", seams.With.Pass);
        Assert.Equal("done", m.Checks.Single(c => c.Name == "Masters and Order").State);   // the ledger accepts scopeprobe's exit 1
        Assert.Equal("waiting", m.Checks.Single(c => c.Name == "Water Boundaries").With.State);
        Assert.Equal("bypass", m.Checks.Single(c => c.Name == "BOS Overlay").State);
        Assert.Equal("Check 5 of 15 · Land Seams · 5:02 so far", ScanPipeline.TopLine(m));
        Assert.Equal($"with {Mod} · pass 1 of 3 · 0:02 · usually about 0:22", ScanPipeline.RunWords(Mod, true, seams.With, 22));
        Assert.Equal($"with {Mod} · pass 1 of 3 · 0:02", ScanPipeline.RunWords(Mod, true, seams.With, null));
    }

    [Fact]
    public void ACounterWithATotalFillsTheRunAndSaysItsCount()
    {
        Pipe("evaluate");
        Check("environment.lighting", "candidate-01", "lightprobe", 1600, null, stage: new RunStage { Id = "cells", Processed = 298, Total = 360, Unit = "scenes" });
        Row("environment.lighting", "candidate-01", "running");
        var light = Read(1620).Checks.Single(c => c.Name == "Lighting");
        Assert.Equal("running", light.State);
        Assert.Equal(298.0 / 360, light.With.Fraction!.Value, 6);
        Assert.Equal("298 of 360 scenes", light.With.Count);
        Assert.Equal($"with {Mod} · 298 of 360 scenes", ScanPipeline.RunWords(Mod, true, light.With, 60));
    }

    [Fact]
    public void TwoChecksThatShareAProbeAreToldApartByTheirOwnRecords()
    {
        Pipe("evaluate");
        Check("records.contested-fields", "baseline", "recordprobe", 1500, 1501);
        Row("records.contested-fields", "baseline", "completed", "no-finding");
        Check("records.contested-fields", "candidate-01", "recordprobe", 1502, null);
        var m = Read(1510);
        Assert.Equal("running", m.Checks.Single(c => c.Name == "Contested Fields").State);
        Assert.Equal("done", m.Checks.Single(c => c.Name == "Contested Fields").Without.State);
        var cell = m.Checks.Single(c => c.Name == "Cell Attributes");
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
        Assert.Equal("stopped", m.Checks.Single(c => c.Name == "Land Seams").State);
        Assert.Equal("Stopped after 4 checks of 15 · 5:10", ScanPipeline.TopLine(m));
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
        var quest = m.Checks.Single(c => c.Name == "Quest Alias Split");
        Assert.Equal("failed", quest.State);
        Assert.Equal("did not finish", quest.Result);
        var route = m.Checks.Single(c => c.Name == "Route Cut");
        Assert.Equal("na", route.Without.State);
        Assert.Equal("done", route.State);
        Assert.Equal("found something", route.Result);
    }

    [Fact]
    public void AFinishedScanCarriesEachChecksClashesToReview()
    {
        Pipe("bundle", ended: true);
        foreach (var id in RecordedOrder.Where(i => i != "geometry.bos-overlay"))
            foreach (var arm in new[] { "baseline", "candidate-01" }) Row(id, arm, "completed", id == "geometry.route-cut" ? "finding" : "no-finding");
        var m = Read(1500, ended: true, found: new Dictionary<string, int> { ["geometry.route-cut"] = 4 });
        Assert.Equal("done", m.Phase);
        Assert.Equal(15, m.Done);
        Assert.Equal(4, m.Checks.Single(c => c.Name == "Route Cut").Found);
        Assert.Equal("nothing found", m.Checks.Single(c => c.Name == "Lighting").Result);
        Assert.Equal("Finished in 25:00", ScanPipeline.TopLine(m));
    }

    [Fact]
    public void ASwitchedOffCheckIsBypassedAndNotCounted()
    {
        Pipe("plan");
        var m = Read(60, off: "functional.quest-alias-split");
        Assert.Equal("preparing", m.Phase);
        Assert.Equal(3, m.PrepPart);
        Assert.Equal(14, m.Planned);
        Assert.Equal("switched off", m.Checks.Single(c => c.Name == "Quest Alias Split").Bypass);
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

    [Fact]
    public void SwitchingOffSwitchCensusSaysConditionalGeometryGoesWithItAndTheMainButtonLeavesThemOut()
    {
        var l = new Launcher();
        Assert.Contains("state.switch-census", l.SwitchedOn());
        var said = l.SetSwitch("state.switch-census", false);
        Assert.Equal("Switch Census is off, and Conditional Geometry with it: it needs Switch Census's list of enable markers.", said);
        Assert.DoesNotContain("state.switch-census", l.SwitchedOn());
        Assert.DoesNotContain("state.conditional-geometry", l.SwitchedOn());
        Assert.Equal("switched off", l.Planned().Single(p => p.Id == "state.conditional-geometry").Bypass);
        Assert.Equal("Conditional Geometry is on, and Switch Census with it: Conditional Geometry needs its list of enable markers.", l.SetSwitch("state.conditional-geometry", true));
        Assert.Contains("state.switch-census", l.SwitchedOn());
        Assert.Throws<InvalidOperationException>(() => l.SetSwitch("loadability.dangling-references", false));   // held: not in a scan
    }

    [Fact]
    public void WhileAScanRunsTheMainButtonStopsItAsAdvancedsAbortDoes()
    {
        var l = new Launcher();
        var never = new TaskCompletionSource();
        typeof(Launcher).GetProperty(nameof(Launcher.RunTask), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(l, never.Task);
        Assert.Equal("aborted the whole run: every probe it started was stopped.", l.Main());
        Assert.Equal("aborted", l.RunState);
        Assert.Throws<InvalidOperationException>(() => l.SetSwitch("geometry.route-cut", false));   // a running scan's switches stay
    }
}
