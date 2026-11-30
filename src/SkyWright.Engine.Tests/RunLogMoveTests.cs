using System.Text;
using System.Text.Json;
using Xunit;
using HcProgress = HousecarlCore.Progress;
using SwRunLog = SkyWright.RunLog;

namespace SkyWright.Engine.Tests;

/// <summary>The run log's move out of the pinned core (decoupling stage 2a, series A) changed nothing a reader can see:
/// the same calls write the same event and history bytes, and each side's store and estimator read the other's lines.
/// The pinned copy is compiled in until the cutover, so it is the oracle here.</summary>
[Collection(RunLogCollection.Name)]
public sealed class RunLogMoveTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-runlog-move-" + Guid.NewGuid().ToString("N"));
    readonly string? _oldOverride = HcProgress.RunPaths.Override;
    readonly string? _newOverride = SwRunLog.RunPaths.Override;
    readonly HcProgress.IRunClock _oldClock = HcProgress.RunLog.Clock;
    readonly SwRunLog.IRunClock _newClock = SwRunLog.RunLog.Clock;
    // each copy stamps a session id from its own variable: a shell that sets one must not make the bytes differ
    static readonly string[] Sessions = { "HOUSECARL_SESSION_ID", "SKYWRIGHT_SESSION_ID" };
    readonly Dictionary<string, string?> _sessions = Sessions.ToDictionary(v => v, Environment.GetEnvironmentVariable);

    public RunLogMoveTests()
    {
        foreach (var v in Sessions) Environment.SetEnvironmentVariable(v, null);
    }

    public void Dispose()
    {
        foreach (var (k, v) in _sessions) Environment.SetEnvironmentVariable(k, v);
        HcProgress.RunPaths.Override = _oldOverride; SwRunLog.RunPaths.Override = _newOverride;
        HcProgress.RunLog.Clock = _oldClock; SwRunLog.RunLog.Clock = _newClock;
        try { Directory.Delete(_root, recursive: true); } catch { /* a temp folder left behind is harmless */ }
    }

    static Dictionary<string, object?> Resources() => new() { ["concurrency"] = 2, ["storage"] = "ssd", ["coldCache"] = false };

    string OldRun(string store)
    {
        HcProgress.RunPaths.Override = store;
        var clock = new HcProgress.FakeRunClock();
        HcProgress.RunLog.Clock = clock;
        var run = HcProgress.RunLog.Begin("movecheck", new HcProgress.RunOptions { Mode = "scan", Resources = Resources(), Detached = true });
        run.Feature("cells", 12, "cells").Input("instance", @"C:\Some\Instance");
        run.Stage("read", "Reading", total: 4, unit: "plugins", weight: 2);
        clock.Advance(1.5); run.Progress(2); clock.Advance(1.5); run.Advance(2);
        run.Note("a note\nacross lines");
        run.Pause("consent"); clock.Advance(3); run.Resume();
        run.Stage("write", total: null);
        clock.Advance(0.25); run.Tally(ok: 3, skipped: 1).Artifact("out/a.json");
        run.Complete();
        return run.RunId;
    }

    string NewRun(string store)
    {
        SwRunLog.RunPaths.Override = store;
        var clock = new SwRunLog.FakeRunClock();
        SwRunLog.RunLog.Clock = clock;
        var run = SwRunLog.RunLog.Begin("movecheck", new SwRunLog.RunOptions { Mode = "scan", Resources = Resources(), Detached = true });
        run.Feature("cells", 12, "cells").Input("instance", @"C:\Some\Instance");
        run.Stage("read", "Reading", total: 4, unit: "plugins", weight: 2);
        clock.Advance(1.5); run.Progress(2); clock.Advance(1.5); run.Advance(2);
        run.Note("a note\nacross lines");
        run.Pause("consent"); clock.Advance(3); run.Resume();
        run.Stage("write", total: null);
        clock.Advance(0.25); run.Tally(ok: 3, skipped: 1).Artifact("out/a.json");
        run.Complete();
        return run.RunId;
    }

    static string Bytes(string path, string runId) => Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace(runId, "<run>");

    [Fact]
    public void The_same_calls_write_the_same_event_and_history_bytes()
    {
        string a = Path.Combine(_root, "old"), b = Path.Combine(_root, "new");
        var oldId = OldRun(a);
        var newId = NewRun(b);

        var oldEvents = Bytes(Path.Combine(a, "events", oldId + ".jsonl"), oldId);
        var newEvents = Bytes(Path.Combine(b, "events", newId + ".jsonl"), newId);
        Assert.True(oldEvents.Split('\n').Length > 10, "the scripted run writes its events");
        Assert.Equal(oldEvents, newEvents);
        Assert.Equal(Bytes(Path.Combine(a, "history.jsonl"), oldId), Bytes(Path.Combine(b, "history.jsonl"), newId));
        Assert.Empty(Directory.GetFiles(Path.Combine(b, "active")));
    }

    static HcProgress.RunRecord OldRecord(int i, double secs) => new()
    {
        RunId = $"movecheck-{i:D4}", Op = "movecheck", Mode = "scan", CompatKey = "k1",
        Status = HcProgress.RunStatus.Completed, Outcome = HcProgress.RunOutcome.Ok,
        StartedUtc = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(i),
        ActiveSeconds = secs, WallSeconds = secs,
        Features = new() { ["cells"] = new HcProgress.RunFeature { Value = 10 + i, Unit = "cells" } },
    };

    static SwRunLog.RunRecord NewRecord(int i, double secs) => new()
    {
        RunId = $"movecheck-{i:D4}", Op = "movecheck", Mode = "scan", CompatKey = "k1",
        Status = SwRunLog.RunStatus.Completed, Outcome = SwRunLog.RunOutcome.Ok,
        StartedUtc = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(i),
        ActiveSeconds = secs, WallSeconds = secs,
        Features = new() { ["cells"] = new SwRunLog.RunFeature { Value = 10 + i, Unit = "cells" } },
    };

    static readonly double[] Seconds = { 10, 12, 11, 14, 13, 30, 12.5 };
    static readonly DateTimeOffset Now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_new_store_and_estimator_read_the_old_lines()
    {
        var store = Path.Combine(_root, "written-by-old");
        HcProgress.RunPaths.Override = store;
        for (int i = 0; i < Seconds.Length; i++) Assert.Null(HcProgress.RunStore.WriteHistory(OldRecord(i, Seconds[i])));
        var oldTarget = OldRecord(99, 0); oldTarget.Features["cells"].Value = 15;
        var oldRows = HcProgress.RunStore.ReadHistory(out _, out _);
        var expected = JsonSerializer.Serialize(HcProgress.Estimator.Predict(oldRows, oldTarget, Now), HcProgress.RunContract.Json);

        SwRunLog.RunPaths.Override = store;
        var rows = SwRunLog.RunStore.ReadHistory(out var skipped, out var failure);
        Assert.Null(failure); Assert.Equal(0, skipped); Assert.Equal(Seconds.Length, rows.Count);
        var target = NewRecord(99, 0); target.Features["cells"].Value = 15;
        Assert.Equal(expected, JsonSerializer.Serialize(SwRunLog.Estimator.Predict(rows, target, Now), SwRunLog.RunContract.Json));
        Assert.Contains("\"basis\":\"", expected);
    }

    [Fact]
    public void The_old_store_and_estimator_read_the_new_lines()
    {
        var store = Path.Combine(_root, "written-by-new");
        SwRunLog.RunPaths.Override = store;
        for (int i = 0; i < Seconds.Length; i++) Assert.Null(SwRunLog.RunStore.WriteHistory(NewRecord(i, Seconds[i])));
        var target = NewRecord(99, 0); target.Features["cells"].Value = 15;
        var expected = JsonSerializer.Serialize(SwRunLog.Estimator.Predict(SwRunLog.RunStore.ReadHistory(out _, out _), target, Now), SwRunLog.RunContract.Json);

        HcProgress.RunPaths.Override = store;
        var rows = HcProgress.RunStore.ReadHistory(out var skipped, out var failure);
        Assert.Null(failure); Assert.Equal(0, skipped); Assert.Equal(Seconds.Length, rows.Count);
        var oldTarget = OldRecord(99, 0); oldTarget.Features["cells"].Value = 15;
        Assert.Equal(expected, JsonSerializer.Serialize(HcProgress.Estimator.Predict(rows, oldTarget, Now), HcProgress.RunContract.Json));
    }
}

/// <summary>The run log's statics (the store override, the clock) are process-wide, so its tests never run side by side.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RunLogCollection
{
    public const string Name = "run log statics";
}
