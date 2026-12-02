using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using SwRunLog = SkyWright.RunLog;

namespace SkyWright.Engine.Tests;

/// <summary>The run log's move out of the pinned core (decoupling stage 2a, series A) changed nothing a reader can see:
/// the same calls write the same event and history bytes, and the pin's lines read to the same prediction. Until stage
/// 2d the pinned core was compiled in here as the oracle; now its bytes are the oracle: fixtures/runlog-oracle holds what
/// the pin's run log (external/houseCARL at 0ddd0592) wrote for these same calls, recorded once (its README says how).</summary>
[Collection(RunLogCollection.Name)]
public sealed class RunLogMoveTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-runlog-move-" + Guid.NewGuid().ToString("N"));
    readonly string? _override = SwRunLog.RunPaths.Override;
    readonly SwRunLog.IRunClock _clock = SwRunLog.RunLog.Clock;
    // a session id enters the record: a shell that sets one must not make the bytes differ
    static readonly string[] Sessions = { "HOUSECARL_SESSION_ID", "SKYWRIGHT_SESSION_ID" };
    readonly Dictionary<string, string?> _sessions = Sessions.ToDictionary(v => v, Environment.GetEnvironmentVariable);

    public RunLogMoveTests()
    {
        foreach (var v in Sessions) Environment.SetEnvironmentVariable(v, null);
    }

    public void Dispose()
    {
        foreach (var (k, v) in _sessions) Environment.SetEnvironmentVariable(k, v);
        SwRunLog.RunPaths.Override = _override;
        SwRunLog.RunLog.Clock = _clock;
        try { Directory.Delete(_root, recursive: true); } catch { /* a temp folder left behind is harmless */ }
    }

    /// <summary>One file of the pin's recorded bytes.</summary>
    static string Oracle(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "runlog-oracle", name);
        Assert.True(File.Exists(path), $"the pin's recorded run-log bytes are not at {path}; build SkyWright.Engine.Tests.");
        return Encoding.UTF8.GetString(File.ReadAllBytes(path));
    }

    /// <summary>The fields of a history line that name the host or the process (machine, cores, runtime, pid, process
    /// start, the entry program's version, and the compat key made from the host), masked as the recorder masked them, so
    /// the bytes compare on any machine. The compat key itself is checked on a fixed host below.</summary>
    static string HostMask(string s)
    {
        s = Regex.Replace(s, "\"host\":\\{[^}]*\\}", "\"host\":\"<host>\"");
        s = Regex.Replace(s, "\"pid\":[0-9]+", "\"pid\":\"<pid>\"");
        foreach (var k in new[] { "processStartUtc", "toolVersion", "compatKey" })
            s = Regex.Replace(s, "\"" + k + "\":\"[^\"]*\"", "\"" + k + "\":\"<" + k + ">\"");
        return s;
    }

    static Dictionary<string, object?> Resources() => new() { ["concurrency"] = 2, ["storage"] = "ssd", ["coldCache"] = false };

    string ScriptedRun(string store)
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
    public void The_same_calls_write_the_pins_event_and_history_bytes()
    {
        var store = Path.Combine(_root, "scripted");
        var id = ScriptedRun(store);

        var events = Bytes(Path.Combine(store, "events", id + ".jsonl"), id);
        Assert.True(events.Split('\n').Length > 10, "the scripted run writes its events");
        Assert.Equal(Oracle("scripted-run.events.jsonl"), events);
        var history = HostMask(Bytes(Path.Combine(store, "history.jsonl"), id));
        // Stage 3 changes only the opaque input salt; verify both old and new known answers before mapping it.
        var oldInput = "4362080196";
        var newInput = "7e7b68708e";
        Assert.Equal(newInput, SwRunLog.RunPaths.OpaqueId(@"C:\Some\Instance"));
        Assert.Contains(oldInput, Oracle("scripted-run.history.jsonl"));
        Assert.Contains(newInput, history);
        Assert.Equal(Oracle("scripted-run.history.jsonl").Replace(oldInput, newInput), history);
        Assert.Empty(Directory.GetFiles(Path.Combine(store, "active")));
    }

    [Fact]
    public void The_compat_key_is_the_pins_on_the_same_host()
    {
        var host = new SwRunLog.RunHost { Machine = "0123456789", Os = "windows", Cores = 16, Runtime = "9.0.0" };
        Assert.Equal(Oracle("compat-key.txt"), SwRunLog.RunContract.ComputeCompatKey("movecheck", "scan", 1, host, Resources()) + "\n");
    }

    static SwRunLog.RunRecord Record(int i, double secs) => new()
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
    public void The_store_and_estimator_read_the_pins_lines_to_the_pins_prediction()
    {
        var store = Path.Combine(_root, "written-by-pin");
        Directory.CreateDirectory(store);
        File.WriteAllBytes(Path.Combine(store, "history.jsonl"), Encoding.UTF8.GetBytes(Oracle("records.history.jsonl")));

        SwRunLog.RunPaths.Override = store;
        var rows = SwRunLog.RunStore.ReadHistory(out var skipped, out var failure);
        Assert.Null(failure); Assert.Equal(0, skipped); Assert.Equal(Seconds.Length, rows.Count);
        var target = Record(99, 0); target.Features["cells"].Value = 15;
        var prediction = JsonSerializer.Serialize(SwRunLog.Estimator.Predict(rows, target, Now), SwRunLog.RunContract.Json);
        Assert.Contains("\"basis\":\"", prediction);
        Assert.Equal(Oracle("records.prediction.json"), prediction);
    }

    /// <summary>The store writes the pin's lines byte for byte, so the pin's reader reads them as it reads its own (the
    /// previous test's prediction is the pin's over exactly these bytes).</summary>
    [Fact]
    public void The_store_writes_the_pins_history_lines()
    {
        var store = Path.Combine(_root, "written-by-new");
        SwRunLog.RunPaths.Override = store;
        for (int i = 0; i < Seconds.Length; i++) Assert.Null(SwRunLog.RunStore.WriteHistory(Record(i, Seconds[i])));
        Assert.Equal(Oracle("records.history.jsonl"), Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(store, "history.jsonl"))));
    }
}

/// <summary>The run log's statics (the store override, the clock) are process-wide, so its tests never run side by side.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RunLogCollection
{
    public const string Name = "run log statics";
}
