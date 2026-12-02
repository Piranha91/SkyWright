using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;
using SwRunLog = SkyWright.RunLog;

namespace SkyWright.Engine.Tests;

/// <summary>The run store's bound (decoupling stage 2a, series C): the line cap, mode only from a verb, per-key retention,
/// the byte bound and its trigger, one lock from read to replace, a reader that takes only its key's lines, event
/// retention, repair of crashed runs, and no automatic prediction at a bare start. Each rule failed first with its fault
/// seeded (stage-2a RESULT). Every case works in its own temp store; the thresholds are scaled down where a case needs it.</summary>
[Collection(RunLogCollection.Name)]
public sealed class RunStoreBoundTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-runstore-bound-" + Guid.NewGuid().ToString("N"));
    readonly string _store;
    readonly string? _override = SwRunLog.RunPaths.Override;
    readonly string? _local = SwRunLog.RunPaths.LocalAppDataOverride;
    readonly Action<string> _sink = SwRunLog.RunLog.DegradeSink;
    readonly List<string> _said = new();
    static readonly string[] Variables = { "SKYWRIGHT_RUNLOG_DIR", "SKYWRIGHT_DATA_DIR", "SKYWRIGHT_SESSION_ID", "HOUSECARL_RUNLOG_DIR", "HOUSECARL_SESSION_ID" };
    readonly Dictionary<string, string?> _env = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);

    public RunStoreBoundTests()
    {
        foreach (var v in Variables) Environment.SetEnvironmentVariable(v, null);
        _store = Path.Combine(_root, "store");
        SwRunLog.RunPaths.Override = _store;
        SwRunLog.RunPaths.LocalAppDataOverride = Path.Combine(_root, "LocalAppData");
        SwRunLog.RunLog.DegradeSink = m => { lock (_said) _said.Add(m); };
        Reset();
    }

    static void Reset()
    {
        SwRunLog.RunStore.HighWaterBytes = SwRunLog.RunStore.DefaultHighWaterBytes;
        SwRunLog.RunStore.LowWaterBytes = SwRunLog.RunStore.DefaultLowWaterBytes;
        SwRunLog.RunStore.KeepCompletedPerKey = SwRunLog.RunStore.DefaultKeepCompletedPerKey;
        SwRunLog.RunStore.KeepOthersPerKey = SwRunLog.RunStore.DefaultKeepOthersPerKey;
        SwRunLog.RunStore.EventMaxAge = TimeSpan.FromDays(14);
        SwRunLog.RunStore.EventMaxFiles = 2_000;
        SwRunLog.RunStore.EventMaxBytes = 64L * 1024 * 1024;
        SwRunLog.RunStore.MaintenanceInterval = TimeSpan.FromHours(24);
        SwRunLog.RunStore.MaintenanceBudget = TimeSpan.FromSeconds(1);
        SwRunLog.RunStore.LockWait = TimeSpan.FromSeconds(10);
        SwRunLog.RunStore.BeforeCompactionReplaceForTest = null;
        SwRunLog.RunStore.ResetReports();
    }

    public void Dispose()
    {
        Reset();
        foreach (var (k, v) in _env) Environment.SetEnvironmentVariable(k, v);
        SwRunLog.RunPaths.Override = _override;
        SwRunLog.RunPaths.LocalAppDataOverride = _local;
        SwRunLog.RunLog.DegradeSink = _sink;
        try { Directory.Delete(_root, recursive: true); } catch { /* a temp folder left behind is harmless */ }
    }

    string History => Path.Combine(_store, "history.jsonl");
    static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    static SwRunLog.RunRecord Rec(string key, int i, bool ok = true, double secs = 10, string? pad = null) => new()
    {
        RunId = $"{key}-{i:D6}", Op = "boundcheck", CompatKey = key,
        Status = ok ? SwRunLog.RunStatus.Completed : SwRunLog.RunStatus.Failed,
        Outcome = ok ? SwRunLog.RunOutcome.Ok : SwRunLog.RunOutcome.Error,
        StartedUtc = T0.AddMinutes(i), ActiveSeconds = secs, WallSeconds = secs,
        Notes = pad is null ? new() : new() { pad },
    };

    static string Line(SwRunLog.RunRecord r) => JsonSerializer.Serialize(r, SwRunLog.RunContract.Json);

    void Seed(IEnumerable<SwRunLog.RunRecord> rows)
    {
        Directory.CreateDirectory(_store);
        File.WriteAllText(History, string.Concat(rows.Select(r => Line(r) + "\n")));
    }

    List<JsonElement> Rows() => File.ReadAllLines(History).Where(l => l.Length > 0).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

    // ---------------------------------------------------------------- R1, R2

    [Fact]
    public void R1_a_first_argument_that_is_a_path_is_no_mode_and_never_reaches_the_store()
    {
        string Key(params string[] args)
        {
            var run = SwRunLog.RunLog.Begin("viewprobe", new SwRunLog.RunOptions { Detached = true, PredictAtStart = false });
            run.RecordArgumentShape(args);
            run.Complete();
            Assert.Null(run.Record.Mode);
            Assert.DoesNotContain("Temp", (string)run.Record.Resources["args"]!);
            return run.Record.CompatKey;
        }
        Assert.Equal(Key(@"C:\Users\x\AppData\Local\Temp\a1.json", "--out", "o"), Key(@"C:\Users\x\AppData\Local\Temp\b2.json", "--out", "o"));
        var verb = SwRunLog.RunLog.Begin("runcontrol", new SwRunLog.RunOptions { Detached = true, PredictAtStart = false });
        verb.RecordArgumentShape(new[] { "verify-bundle", "--bundle", "D:/b" });
        verb.Complete();
        Assert.Equal("verify-bundle", verb.Record.Mode);
        Assert.Equal("verify-bundle --bundle <v>", verb.Record.Resources["args"]);
    }

    [Fact]
    public void R2_a_viewprobe_shaped_record_fits_one_16_KiB_history_line_and_keeps_what_the_estimator_reads()
    {
        var run = SwRunLog.RunLog.Begin("viewprobe", new SwRunLog.RunOptions { Detached = true, PredictAtStart = false, Resources = new() { ["concurrency"] = 1, ["coldCache"] = true } });
        run.RecordArgumentShape(Enumerable.Range(0, 300).SelectMany(i => new[] { "--pick", $"{i:X6}:Skyrim.esm" }).ToArray());
        run.Feature("refs", 1234, "refs").Feature("cells", 9, "cells");
        for (int s = 0; s < 74; s++) run.Stage($"stage-{s:D2}-rendering-a-view", $"Rendering view {s} of the station's refs", total: 100).Progress(100);
        for (int n = 0; n < 30; n++) run.Note(new string('n', 900));
        for (int a = 0; a < 60; a++) run.Artifact($"out/view-{a:D3}.png");
        run.Complete();
        var line = File.ReadAllLines(History).Single();
        Assert.True(Encoding.UTF8.GetByteCount(line) + 1 <= 16 * 1024, $"the history line is {Encoding.UTF8.GetByteCount(line) + 1} bytes");
        var r = JsonSerializer.Deserialize<SwRunLog.RunRecord>(line, SwRunLog.RunContract.Json)!;
        Assert.Equal(run.Record.CompatKey, r.CompatKey);
        Assert.Equal(SwRunLog.RunStatus.Completed, r.Status);
        Assert.Equal(SwRunLog.RunOutcome.Ok, r.Outcome);
        Assert.Equal(run.Record.ActiveSeconds, r.ActiveSeconds);
        Assert.Equal(1234.0, r.Features["refs"].Value);
        Assert.Equal(9.0, r.Features["cells"].Value);
        Assert.Equal(true, ((JsonElement)r.Resources["coldCache"]!).GetBoolean());
        Assert.Equal(40, r.Stages.Count);
        Assert.Contains("(+536 more)", ((JsonElement)r.Resources["args"]!).GetString());
        Assert.Empty(_said);
    }

    // ---------------------------------------------------------------- R3, R4, R5

    [Fact]
    public void R3_compaction_keeps_the_newest_20_completed_and_5_other_runs_per_key_and_the_same_estimate()
    {
        var rows = new List<SwRunLog.RunRecord>();
        int i = 0;
        foreach (var key in new[] { "ka", "kb", "kc" })
            for (int n = 0; n < 110; n++) rows.Add(Rec(key, i++, ok: n % 11 != 10, secs: 5 + (n * 7919 % 13)));
        Seed(rows);
        var target = Rec("kb", 99_999);
        var newest20 = rows.Where(r => r.CompatKey == "kb" && r.Status == SwRunLog.RunStatus.Completed).OrderByDescending(r => r.StartedUtc).Take(20).ToList();
        var expected = JsonSerializer.Serialize(SwRunLog.Estimator.Predict(newest20, target, T0.AddDays(10)), SwRunLog.RunContract.Json);

        Assert.Null(SwRunLog.RunStore.Compact());
        var kept = Rows();
        foreach (var key in new[] { "ka", "kb", "kc" })
        {
            var mine = kept.Where(e => e.GetProperty("compatKey").GetString() == key).ToList();
            Assert.Equal(20, mine.Count(e => e.GetProperty("status").GetString() == "Completed"));
            Assert.Equal(5, mine.Count(e => e.GetProperty("status").GetString() == "Failed"));
        }
        var after = SwRunLog.RunStore.ReadHistory("kb", out _, out _);
        Assert.Equal(expected, JsonSerializer.Serialize(SwRunLog.Estimator.Predict(after, target, T0.AddDays(10)), SwRunLog.RunContract.Json));
        Assert.Equal(new[] { "history.jsonl", "history.jsonl.lock", "history.compact.lock" }.OrderBy(x => x),
                     Directory.GetFiles(_store).Select(Path.GetFileName).OrderBy(x => x));
    }

    [Fact]
    public void R4_R5_a_store_past_16_MiB_is_compacted_by_the_next_append_to_at_most_8_MiB_of_the_freshest_keys()
    {
        var pad = new string('p', 700);
        var rows = Enumerable.Range(0, 20_000).Select(i => Rec($"key{i:D5}", i, pad: pad)).ToList();
        Seed(rows);
        Assert.True(new FileInfo(History).Length > SwRunLog.RunStore.DefaultHighWaterBytes);
        var before = SwRunLog.RunStore.Compactions;
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("key-new", 30_000)));
        Assert.Equal(before + 1, SwRunLog.RunStore.Compactions);
        var size = new FileInfo(History).Length;
        Assert.True(size <= SwRunLog.RunStore.DefaultLowWaterBytes, $"the history is {size} bytes after compaction");
        var keys = Rows().Select(e => e.GetProperty("compatKey").GetString()!).ToList();
        Assert.Contains("key-new", keys);
        Assert.Contains("key19999", keys);
        Assert.DoesNotContain("key00000", keys);
        var oldestKept = keys.Where(k => k != "key-new").Select(k => int.Parse(k[3..])).Min();
        Assert.Equal(keys.Count - 1, 20_000 - oldestKept);                    // a contiguous block of the newest keys
    }

    [Fact]
    public void R5_appends_below_the_high_water_mark_never_rewrite_and_the_crossing_append_compacts_once()
    {
        SwRunLog.RunStore.HighWaterBytes = 64 * 1024;
        SwRunLog.RunStore.LowWaterBytes = 32 * 1024;
        var before = SwRunLog.RunStore.Compactions;
        int i = 0;
        while (new FileInfo(History) is var f && (!f.Exists || f.Length + 1500 <= SwRunLog.RunStore.HighWaterBytes))
            Assert.Null(SwRunLog.RunStore.WriteHistory(Rec($"k{i % 50}", i++, pad: new string('x', 400))));
        Assert.Equal(before, SwRunLog.RunStore.Compactions);
        for (int n = 0; n < 200 && SwRunLog.RunStore.Compactions == before; n++)
            Assert.Null(SwRunLog.RunStore.WriteHistory(Rec($"k{i % 50}", i++, pad: new string('x', 400))));
        Assert.Equal(before + 1, SwRunLog.RunStore.Compactions);
        Assert.True(new FileInfo(History).Length <= SwRunLog.RunStore.LowWaterBytes);
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k0", i++)));
        Assert.Equal(before + 1, SwRunLog.RunStore.Compactions);
    }

    [Fact]
    public void A_run_log_folder_a_caller_named_keeps_every_run_and_the_user_store_stays_bounded()
    {
        SwRunLog.RunStore.HighWaterBytes = 64 * 1024;
        SwRunLog.RunStore.LowWaterBytes = 32 * 1024;
        SwRunLog.RunPaths.Override = null;
        var work = Path.Combine(_root, "work", "run", "runlog");                   // as the app and runcontrol name it
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", work);
        var before = SwRunLog.RunStore.Compactions;
        for (int i = 0; i < 200; i++) Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", i, pad: new string('x', 400))));
        Assert.Equal(before, SwRunLog.RunStore.Compactions);
        Assert.Equal(200, File.ReadAllLines(Path.Combine(work, "history.jsonl")).Length);
        Assert.False(File.Exists(Path.Combine(work, "maintenance.stamp")), "no daily upkeep in a scan's own store");

        // the same variable naming the per-user store: that store is bounded whoever names it
        var user = Path.Combine(_root, "LocalAppData", "SkyWright", "runs");
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", user);
        for (int i = 0; i < 200; i++) Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", i, pad: new string('x', 400))));
        Assert.True(SwRunLog.RunStore.Compactions > before);
        Assert.True(new FileInfo(Path.Combine(user, "history.jsonl")).Length <= SwRunLog.RunStore.HighWaterBytes);
    }

    // ---------------------------------------------------------------- one lock, interrupted and blocked replaces

    [Fact]
    public void An_append_that_cannot_take_the_lock_is_not_made_and_the_run_is_kept_for_the_repair()
    {
        Seed(new[] { Rec("k", 0) });
        var bytes = File.ReadAllBytes(History);
        SwRunLog.RunStore.LockWait = TimeSpan.FromMilliseconds(300);
        var run = SwRunLog.RunLog.Begin("lockcheck", new SwRunLog.RunOptions { Detached = true, PredictAtStart = false });
        var snapshot = Path.Combine(_store, "active", run.RunId + ".json");
        using (new FileStream(History + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            run.Complete();
        Assert.Equal(bytes, File.ReadAllBytes(History));
        Assert.True(File.Exists(snapshot), "the finished run's record is kept in active/");
        Assert.Equal(SwRunLog.RunStatus.Completed, JsonSerializer.Deserialize<SwRunLog.RunRecord>(File.ReadAllText(snapshot), SwRunLog.RunContract.Json)!.Status);
        var said = Assert.Single(_said);
        Assert.Equal($"[SkyWright run log] lockcheck ({run.RunId}): the history lock {History}.lock was held by another process for over 0.3 s, so this run's record is kept as {snapshot} and the store's daily upkeep adds it to the history later (the operation itself is unaffected).", said);
        Assert.Contains($"the history lock {History}.lock was held by another process for over 0.3 s, so this run's record is kept as {snapshot} and the store's daily upkeep adds it to the history later", said);

        SwRunLog.RunStore.Maintain(DateTimeOffset.UtcNow);                       // the daily repair
        Assert.False(File.Exists(snapshot));
        Assert.Equal(1, Rows().Count(e => e.GetProperty("runId").GetString() == run.RunId));
    }

    [Fact]
    public void A_record_too_large_even_slimmed_is_cut_harder_and_still_reaches_the_history()
    {
        var run = SwRunLog.RunLog.Begin("bigcheck", new SwRunLog.RunOptions { Detached = true, PredictAtStart = false });
        run.Feature("cells", 7, "cells");
        run.Fail(new string('e', 20_000));
        var row = Assert.Single(Rows());
        Assert.Equal(run.RunId, row.GetProperty("runId").GetString());
        Assert.True(row.GetProperty("error").GetString()!.Length <= 300);
        Assert.Equal(7, row.GetProperty("features").GetProperty("cells").GetProperty("value").GetDouble());
        Assert.Empty(Directory.GetFiles(Path.Combine(_store, "active")));
        Assert.Empty(_said);
    }

    [Fact]
    public void An_interrupted_compaction_leaves_the_history_whole_and_the_next_one_completes()
    {
        SwRunLog.RunStore.KeepCompletedPerKey = 2;
        Seed(Enumerable.Range(0, 30).Select(i => Rec("k", i)));
        var bytes = File.ReadAllBytes(History);
        SwRunLog.RunStore.BeforeCompactionReplaceForTest = _ => throw new IOException("power cut");
        var fail = SwRunLog.RunStore.Compact();
        Assert.Equal($"the history at {History} could not be compacted (IOException: power cut); it is as it was, and compaction is tried again after a later run (if this repeats, close any program that has the file open)", fail);
        Assert.Equal(bytes, File.ReadAllBytes(History));
        Assert.False(File.Exists(History + ".new"));
        Assert.Single(_said);

        SwRunLog.RunStore.BeforeCompactionReplaceForTest = null;
        File.WriteAllText(History + ".new", Line(Rec("k", 5)) + "\n");          // a compaction killed before its replace left it
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 30)));
        Assert.Null(SwRunLog.RunStore.Compact());
        Assert.Equal(new[] { "k-000029", "k-000030" }, Rows().Select(e => e.GetProperty("runId").GetString()));
        Assert.False(File.Exists(History + ".new"));
    }

    [Fact]
    public void A_replace_that_fails_half_way_moves_the_compacted_copy_into_place()
    {
        SwRunLog.RunStore.KeepCompletedPerKey = 2;
        Seed(Enumerable.Range(0, 30).Select(i => Rec("k", i)));
        // what ReplaceFile's error 1176 leaves: the history gone, the compacted copy still under its staged name
        SwRunLog.RunStore.BeforeCompactionReplaceForTest = _ => { File.Delete(History); throw new IOException("Unable to move the replacement file to the file to be replaced"); };
        var fail = SwRunLog.RunStore.Compact();
        Assert.StartsWith($"the history at {History} was compacted, but replacing it failed half-way (IOException: ", fail);
        Assert.Equal(new[] { "k-000028", "k-000029" }, Rows().Select(e => e.GetProperty("runId").GetString()));
        Assert.False(File.Exists(History + ".new"));
    }

    [Fact]
    public void Lines_that_are_not_run_records_are_kept_counted_and_never_stop_a_compaction()
    {
        SwRunLog.RunStore.KeepCompletedPerKey = 2;
        var foreign = new[] { "not json at all {", "[1,2,3]", "null" };
        var text = string.Concat(Enumerable.Range(0, 10).Select(i => Line(Rec("k", i)) + "\n"))
                 + string.Concat(foreign.Select(f => f + "\n"))
                 + string.Concat(Enumerable.Range(10, 10).Select(i => Line(Rec("k", i)) + "\n"))
                 + "{\"runId\":\"k-cut-sh";                                           // a last line cut short, no newline
        Directory.CreateDirectory(_store);
        File.WriteAllText(History, text);
        Assert.Null(SwRunLog.RunStore.Compact());
        var lines = File.ReadAllText(History);
        Assert.EndsWith("\n", lines);
        Assert.Equal(foreign.Append("{\"runId\":\"k-cut-sh").Concat(new[] { Line(Rec("k", 18)), Line(Rec("k", 19)) }).OrderBy(x => x, StringComparer.Ordinal),
                     lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x, StringComparer.Ordinal));
        var said = Assert.Single(_said);
        Assert.Contains($"4 line(s) of the history at {History} are not run records; they are kept as they are", said);
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 20)));                  // and the next append lands on its own line
        Assert.Contains(Line(Rec("k", 20)), File.ReadAllLines(History));
    }

    [Fact]
    public void A_staged_copy_left_without_a_history_becomes_the_history_before_the_next_line()
    {
        Directory.CreateDirectory(_store);
        File.WriteAllText(History + ".new", string.Concat(Enumerable.Range(0, 3).Select(i => Line(Rec("k", i)) + "\n")));
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 3)));
        Assert.Equal(new[] { "k-000000", "k-000001", "k-000002", "k-000003" }, Rows().Select(e => e.GetProperty("runId").GetString()));
        Assert.False(File.Exists(History + ".new"));
    }

    [Fact]
    public void A_staged_copy_beside_a_history_loses_no_line_of_either()
    {
        Seed(Enumerable.Range(0, 5).Select(i => Rec("k", i)));                     // the history as compaction read it
        File.WriteAllText(History + ".new", string.Concat(new[] { 3, 4 }.Select(i => Line(Rec("k", i)) + "\n")));
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 5)));
        Assert.Equal(Enumerable.Range(0, 6).Select(i => $"k-{i:D6}"), Rows().Select(e => e.GetProperty("runId").GetString()));
        Assert.False(File.Exists(History + ".new"));

        Seed(new[] { Rec("fresh", 9) });                                            // a writer made a fresh history meanwhile
        File.WriteAllText(History + ".new", string.Concat(Enumerable.Range(0, 3).Select(i => Line(Rec("k", i)) + "\n")));
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 10)));
        Assert.Equal(new[] { "fresh-000009", "k-000000", "k-000001", "k-000002", "k-000010" }, Rows().Select(e => e.GetProperty("runId").GetString()));
        Assert.False(File.Exists(History + ".new"));
    }

    [Fact]
    public void A_replace_with_a_reader_open_succeeds_with_delete_sharing_and_fails_cleanly_without_it()
    {
        SwRunLog.RunStore.KeepCompletedPerKey = 5;
        Seed(Enumerable.Range(0, 20).Select(i => Rec("k", i)));
        using (new FileStream(History, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            Assert.Null(SwRunLog.RunStore.Compact());
        Assert.Equal(5, Rows().Count);

        Seed(Enumerable.Range(0, 20).Select(i => Rec("k", i)));
        var bytes = File.ReadAllBytes(History);
        string? fail;
        using (new FileStream(History, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))     // as Python's open() reads
            fail = SwRunLog.RunStore.Compact();
        Assert.NotNull(fail);
        Assert.StartsWith($"the history at {History} could not be compacted (", fail);
        Assert.Equal(bytes, File.ReadAllBytes(History));
        Assert.False(File.Exists(History + ".new"));
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("k", 20)));
        Assert.Equal(21, Rows().Select(e => e.GetProperty("runId").GetString()).Distinct().Count());
        Assert.Null(SwRunLog.RunStore.Compact());
        Assert.Equal(Enumerable.Range(16, 5).Select(i => $"k-{i:D6}"), Rows().Select(e => e.GetProperty("runId").GetString()));
    }

    // ---------------------------------------------------------------- the reader

    [Fact]
    public void A_keyed_read_takes_only_that_keys_lines()
    {
        var noisy = Rec("other", 1); noisy.Notes.Add("\"compatKey\":\"mine\"");
        Seed(new[] { Rec("mine", 0), noisy, Rec("other", 2), Rec("mine", 3) });
        var before = SwRunLog.RunStore.HistoryReads;
        var rows = SwRunLog.RunStore.ReadHistory("mine", out var skipped, out var failure);
        Assert.Null(failure); Assert.Equal(0, skipped);
        Assert.Equal(new[] { "mine-000000", "mine-000003" }, rows.Select(r => r.RunId));
        Assert.Equal(before + 1, SwRunLog.RunStore.HistoryReads);
    }

    [Fact]
    public void A_keyed_read_finds_Python_written_lines_and_Python_reads_CSharp_lines()
    {
        Directory.CreateDirectory(_store);
        Assert.Null(SwRunLog.RunStore.WriteHistory(Rec("cskey", 1)));
        var scripts = Path.Combine(TestCheckout.Root, "scripts");
        var code = "import sys\nsys.path.insert(0, sys.argv[1])\nimport runlog\n"
                 + "with runlog.Run('pykeyed', mode='m') as r:\n    pass\n"
                 + "print(r.record['compatKey'])\n"
                 + "print(sum(1 for x in runlog.read_history() if x.get('runId') == 'cskey-000001'))\n";
        var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-c", code, scripts }) psi.ArgumentList.Add(a);
        psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = _store;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("python did not start; put Python 3.12 on PATH and run again");
        var outp = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        p.WaitForExit();
        Assert.True(p.ExitCode == 0 && outp.Length == 2, p.StandardError.ReadToEnd());
        Assert.Contains("\"compatKey\": \"", File.ReadAllText(History));              // Python's own spacing
        var rows = SwRunLog.RunStore.ReadHistory(outp[0], out _, out var failure);
        Assert.Null(failure);
        Assert.Equal("pykeyed", Assert.Single(rows).Op);
        Assert.Equal("1", outp[1]);
    }

    // ---------------------------------------------------------------- events, active, cadence

    [Fact]
    public void Maintenance_prunes_finished_runs_events_by_age_and_cap_and_never_a_live_runs()
    {
        var events = Path.Combine(_store, "events"); var active = Path.Combine(_store, "active");
        Directory.CreateDirectory(events); Directory.CreateDirectory(active);
        var now = DateTimeOffset.UtcNow;
        void Ev(string id, double daysOld, int bytes = 100)
        {
            var p = Path.Combine(events, id + ".jsonl");
            File.WriteAllText(p, new string('e', bytes));
            File.SetLastWriteTimeUtc(p, now.UtcDateTime.AddDays(-daysOld));
        }
        Ev("old-finished-20261101T000000000-0123abcd", 20); Ev("old-live-20261101T000000000-0123abcd", 30); Ev("new-1-20261101T000000000-0123abcd", 1); Ev("new-2-20261101T000000000-0123abcd", 2); Ev("new-3-20261101T000000000-0123abcd", 3); Ev("new-4-20261101T000000000-0123abcd", 4);
        File.WriteAllText(Path.Combine(events, "new-1-20261101T000000000-0123abcd.jsonl.lock"), "");
        // a live run: its snapshot names this process, with its start time
        var me = Process.GetCurrentProcess();
        var live = new SwRunLog.RunRecord { RunId = "old-live-20261101T000000000-0123abcd", Op = "x", Status = SwRunLog.RunStatus.Running, Pid = me.Id,
                                            ProcessStartUtc = new DateTimeOffset(me.StartTime.ToUniversalTime(), TimeSpan.Zero), StartedUtc = now.AddDays(-30) };
        File.WriteAllText(Path.Combine(active, "old-live-20261101T000000000-0123abcd.json"), JsonSerializer.Serialize(live, SwRunLog.RunContract.JsonIndented));
        SwRunLog.RunStore.EventMaxFiles = 2;

        SwRunLog.RunStore.MaintainIfDue(now);
        var left = Directory.GetFiles(events).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "new-1-20261101T000000000-0123abcd.jsonl", "new-2-20261101T000000000-0123abcd.jsonl", "old-live-20261101T000000000-0123abcd.jsonl" }, left);
        Assert.True(File.Exists(Path.Combine(active, "old-live-20261101T000000000-0123abcd.json")), "a live run's snapshot is never repaired away");

        Ev("old-finished-2-20261101T000000000-0123abcd", 20);
        SwRunLog.RunStore.MaintainIfDue(now.AddHours(1));                        // within a day: not again
        Assert.True(File.Exists(Path.Combine(events, "old-finished-2-20261101T000000000-0123abcd.jsonl")));

        SwRunLog.RunStore.EventMaxFiles = 100;
        SwRunLog.RunStore.EventMaxBytes = 150;
        File.SetLastWriteTimeUtc(Path.Combine(_store, "maintenance.stamp"), now.UtcDateTime.AddDays(-2));
        Ev("old-finished-2-20261101T000000000-0123abcd", 1.5);
        SwRunLog.RunStore.MaintainIfDue(now);
        Assert.Equal(new[] { "new-1-20261101T000000000-0123abcd.jsonl", "old-live-20261101T000000000-0123abcd.jsonl" }, Directory.GetFiles(events).Select(Path.GetFileName).OrderBy(x => x));
    }

    [Fact]
    public void Maintenance_prunes_only_the_run_logs_own_files_and_builds_no_path_from_a_bad_run_id()
    {
        var events = Path.Combine(_store, "events"); var active = Path.Combine(_store, "active");
        Directory.CreateDirectory(events); Directory.CreateDirectory(active); Directory.CreateDirectory(Path.Combine(events, "sub"));
        var old = DateTime.UtcNow.AddDays(-30);
        string Put(string rel) { var f = Path.Combine(events, rel); File.WriteAllText(f, "x"); File.SetLastWriteTimeUtc(f, old); return f; }
        var ours = Put("probe-20261101T000000000-0123abcd.jsonl");
        var foreign = new[] { Put("notes.txt"), Put("foreign.jsonl"), Put("sub/probe-20261101T000000000-0123abcd.jsonl") };
        // a snapshot whose run id would lead out of the store
        var victim = Path.Combine(_root, "victim.json");
        File.WriteAllText(victim, "keep me");
        var evil = new SwRunLog.RunRecord { RunId = @"..\..\victim", Op = "x", Status = SwRunLog.RunStatus.Completed, StartedUtc = T0 };
        File.WriteAllText(Path.Combine(active, "evil.json"), JsonSerializer.Serialize(evil, SwRunLog.RunContract.JsonIndented));
        SwRunLog.RunStore.Maintain(DateTimeOffset.UtcNow);
        Assert.False(File.Exists(ours));
        Assert.All(foreign, f => Assert.True(File.Exists(f), f));
        Assert.Equal("keep me", File.ReadAllText(victim));
        Assert.False(File.Exists(History), "no history line is written for a snapshot whose run id is not one the run log makes");
    }

    [Fact]
    public void The_daily_upkeep_runs_one_at_a_time_survives_a_clock_moved_back_and_clears_crashed_snapshot_writes()
    {
        var active = Path.Combine(_store, "active");
        Directory.CreateDirectory(active);
        var dead = new SwRunLog.RunRecord { RunId = "dead-20261101T000000000-0123abcd", Op = "x", CompatKey = "k", Status = SwRunLog.RunStatus.Running, Pid = 0, StartedUtc = T0 };
        var snap = Path.Combine(active, dead.RunId + ".json");
        File.WriteAllText(snap, JsonSerializer.Serialize(dead, SwRunLog.RunContract.JsonIndented));
        var tmp = Path.Combine(active, "x-20261101T000000000-0123abcd.json.skywright-tmp");
        File.WriteAllText(tmp, "{"); File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddDays(-2));
        var legacyTmp = tmp.Replace(".skywright-tmp", ".houseCARL-tmp");
        File.WriteAllText(legacyTmp, "{"); File.SetLastWriteTimeUtc(legacyTmp, DateTime.UtcNow.AddDays(-2));
        var recentTmp = Path.Combine(active, "recent.json.houseCARL-tmp");
        File.WriteAllText(recentTmp, "recent");
        var now = DateTimeOffset.UtcNow;

        using (new FileStream(Path.Combine(_store, "maintenance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            SwRunLog.RunStore.MaintainIfDue(now);                                 // another process is doing it
        Assert.True(File.Exists(snap));
        Assert.False(File.Exists(Path.Combine(_store, "maintenance.stamp")));

        File.WriteAllText(Path.Combine(_store, "maintenance.stamp"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(_store, "maintenance.stamp"), now.UtcDateTime.AddDays(3));   // the clock went back
        SwRunLog.RunStore.MaintainIfDue(now);
        Assert.False(File.Exists(snap));
        Assert.False(File.Exists(tmp));
        Assert.False(File.Exists(legacyTmp));
        Assert.Equal("recent", File.ReadAllText(recentTmp));
        Assert.Single(Rows());
    }

    [Fact]
    public void Maintenance_never_prunes_through_an_events_folder_that_leads_elsewhere()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside); Directory.CreateDirectory(_store);
        var theirs = Path.Combine(outside, "probe-20261101T000000000-0123abcd.jsonl");
        File.WriteAllText(theirs, "x"); File.SetLastWriteTimeUtc(theirs, DateTime.UtcNow.AddDays(-30));
        var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(_store, "events")}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true })!;
        mk.WaitForExit();
        Assert.True(mk.ExitCode == 0 && Directory.Exists(Path.Combine(_store, "events")), "the test could not make a junction");
        SwRunLog.RunStore.Maintain(DateTimeOffset.UtcNow);
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public void Repair_turns_a_dead_runs_snapshot_into_one_interrupted_line_and_leaves_a_live_one()
    {
        var active = Path.Combine(_store, "active");
        Directory.CreateDirectory(active);
        var dead = new SwRunLog.RunRecord { RunId = "dead-1-20261101T000000000-0123abcd", Op = "x", CompatKey = "k", Status = SwRunLog.RunStatus.Running, Pid = 0, StartedUtc = T0, LastLivenessUtc = T0.AddSeconds(42) };
        var me = Process.GetCurrentProcess();
        var live = new SwRunLog.RunRecord { RunId = "live-1-20261101T000000000-0123abcd", Op = "x", CompatKey = "k", Status = SwRunLog.RunStatus.Running, Pid = me.Id,
                                            ProcessStartUtc = new DateTimeOffset(me.StartTime.ToUniversalTime(), TimeSpan.Zero), StartedUtc = T0 };
        // the Python writer records no process start time: alive while its pid exists and it showed life within a day
        var now = DateTimeOffset.UtcNow;
        var pyLive = new SwRunLog.RunRecord { RunId = "py-live-20261101T000000000-0123abcd", Op = "x", CompatKey = "k", Status = SwRunLog.RunStatus.Running, Pid = me.Id, StartedUtc = now.AddHours(-3), LastLivenessUtc = now.AddMinutes(-5) };
        var pyStale = new SwRunLog.RunRecord { RunId = "py-stale-20261101T000000000-0123abcd", Op = "x", CompatKey = "k", Status = SwRunLog.RunStatus.Running, Pid = me.Id, StartedUtc = now.AddDays(-3), LastLivenessUtc = now.AddDays(-2) };
        foreach (var r in new[] { dead, live, pyLive, pyStale })
            File.WriteAllText(Path.Combine(active, r.RunId + ".json"), JsonSerializer.Serialize(r, SwRunLog.RunContract.JsonIndented));
        SwRunLog.RunStore.MaintainIfDue(now);
        var rows = Rows();
        Assert.Equal(new[] { "dead-1-20261101T000000000-0123abcd", "py-stale-20261101T000000000-0123abcd" }, rows.Select(e => e.GetProperty("runId").GetString()).OrderBy(x => x));
        var row = rows.Single(e => e.GetProperty("runId").GetString() == "dead-1-20261101T000000000-0123abcd");
        Assert.All(rows, e => Assert.Equal("Interrupted", e.GetProperty("status").GetString()));
        Assert.Equal(42, row.GetProperty("wallSeconds").GetDouble());
        Assert.False(File.Exists(Path.Combine(active, "dead-1-20261101T000000000-0123abcd.json")));
        Assert.False(File.Exists(Path.Combine(active, "py-stale-20261101T000000000-0123abcd.json")));
        Assert.True(File.Exists(Path.Combine(active, "live-1-20261101T000000000-0123abcd.json")));
        Assert.True(File.Exists(Path.Combine(active, "py-live-20261101T000000000-0123abcd.json")));
    }

    // ---------------------------------------------------------------- a bare start

    [Fact]
    public void A_bare_start_reads_no_history_and_predicts_nothing_and_a_chosen_store_still_estimates()
    {
        SwRunLog.RunPaths.Override = null;
        var ours = Path.Combine(_root, "LocalAppData", "SkyWright", "runs");
        var key = SwRunLog.RunContract.ComputeCompatKey("barecheck", null, 1, SwRunLog.RunPaths.Host, new Dictionary<string, object?>());
        var seed = string.Concat(Enumerable.Range(0, 6).Select(i => Line(Rec(key, i, secs: 30 + i)) + "\n"));
        Directory.CreateDirectory(ours); File.WriteAllText(Path.Combine(ours, "history.jsonl"), seed);

        var reads = SwRunLog.RunStore.HistoryReads;
        var bare = SwRunLog.RunLog.Begin("barecheck", new SwRunLog.RunOptions { Detached = true });
        Assert.Equal(reads, SwRunLog.RunStore.HistoryReads);
        Assert.Null(bare.Record.Prediction);
        bare.Stage("work", total: 3).Advance();
        var snapshot = Path.Combine(ours, "active", bare.RunId + ".json");
        Assert.True(File.Exists(snapshot), "the app's progress and Abort read the live snapshot");
        var shown = JsonSerializer.Deserialize<SwRunLog.RunRecord>(File.ReadAllText(snapshot), SwRunLog.RunContract.Json)!;
        Assert.Equal(Environment.ProcessId, shown.Pid);
        Assert.NotNull(shown.ProcessStartUtc);
        Assert.Equal("work", shown.Stage);
        bare.Complete();
        Assert.DoesNotContain("\"kind\":\"estimate\"", File.ReadAllText(Path.Combine(ours, "events", bare.RunId + ".jsonl")));
        Assert.True(bare.Predict().Record.Prediction?.HasNumber, "the explicit prediction call still reads the store");

        var chosen = Path.Combine(_root, "work", "runlog");
        Directory.CreateDirectory(chosen); File.WriteAllText(Path.Combine(chosen, "history.jsonl"), seed);
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", chosen);
        var run = SwRunLog.RunLog.Begin("barecheck", new SwRunLog.RunOptions { Detached = true });
        Assert.True(run.Record.Prediction?.HasNumber, $"a run in a chosen store estimates ({run.Record.Prediction?.Basis})");
        run.Complete();
    }

    // ---------------------------------------------------------------- C# and Python together

    [Fact]
    public void Simultaneous_CSharp_and_Python_writers_lose_tear_and_repeat_nothing_across_compactions()
    {
        SwRunLog.RunStore.HighWaterBytes = 48 * 1024;
        SwRunLog.RunStore.LowWaterBytes = 1L << 40;                              // compact often, evict nothing
        SwRunLog.RunStore.KeepCompletedPerKey = int.MaxValue;
        SwRunLog.RunStore.KeepOthersPerKey = int.MaxValue;
        Directory.CreateDirectory(_store);
        const int Writers = 8, Each = 100;
        var scripts = Path.Combine(TestCheckout.Root, "scripts");
        var code = "import sys\nsys.path.insert(0, sys.argv[1])\nimport runlog\n"
                 + "for i in range(int(sys.argv[3])):\n"
                 + "    with runlog.Run('py' + sys.argv[2], mode='m', stage_source='counted') as r:\n"
                 + "        pass\n"
                 + "    print(r.run_id, flush=True)\n";
        var pys = Enumerable.Range(0, Writers).Select(w =>
        {
            var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-c", code, scripts, w.ToString(), Each.ToString() }) psi.ArgumentList.Add(a);
            psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = _store;
            return Process.Start(psi) ?? throw new InvalidOperationException("python did not start; put Python 3.12 on PATH and run again");
        }).ToList();
        var pyOut = pys.Select(p => p.StandardOutput.ReadToEndAsync()).ToList();
        var pyErr = pys.Select(p => p.StandardError.ReadToEndAsync()).ToList();
        var before = SwRunLog.RunStore.Compactions;
        var csIds = new System.Collections.Concurrent.ConcurrentBag<string>();
        var fails = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, Writers, new ParallelOptions { MaxDegreeOfParallelism = Writers }, w =>
        {
            for (int i = 0; i < Each; i++)
            {
                var r = Rec($"cs{w}", w * 1000 + i, pad: new string('c', 200)); r.RunId = $"cs{w}-{i:D4}";
                if (SwRunLog.RunStore.WriteHistory(r) is { } f) fails.Add(f); else csIds.Add(r.RunId);
            }
        });
        foreach (var p in pys) p.WaitForExit();
        var pyIds = pyOut.SelectMany(t => t.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        Assert.True(pys.All(p => p.ExitCode == 0), string.Join(" | ", pyErr.Select(t => t.Result)));
        Assert.Empty(fails);
        Assert.Equal(Writers * Each, pyIds.Count);
        Assert.DoesNotContain(pyErr, t => t.Result.Contains("[SkyWright run log]"));
        Assert.True(SwRunLog.RunStore.Compactions - before >= 5, $"only {SwRunLog.RunStore.Compactions - before} compactions ran");
        var ids = Rows().Select(e => e.GetProperty("runId").GetString()!).ToList();             // every line parses: none torn
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(csIds.Concat(pyIds).OrderBy(x => x, StringComparer.Ordinal), ids.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Empty(Directory.GetFiles(Path.Combine(_store, "events"), "*.lock"));
    }

    [Fact]
    public void The_store_stays_bounded_over_many_compaction_cycles_of_large_lines_and_many_keys()
    {
        SwRunLog.RunStore.HighWaterBytes = 256 * 1024;
        SwRunLog.RunStore.LowWaterBytes = 128 * 1024;
        var big = new string('L', 12 * 1024);
        long maxSeen = 0;
        for (int i = 0; i < 1500; i++)
        {
            Assert.Null(SwRunLog.RunStore.WriteHistory(Rec($"hk{i}", i, pad: big)));
            maxSeen = Math.Max(maxSeen, new FileInfo(History).Length);
        }
        Assert.True(SwRunLog.RunStore.Compactions > 10);
        Assert.True(maxSeen <= SwRunLog.RunStore.HighWaterBytes + 16 * 1024, $"the history reached {maxSeen} bytes");
        var files = Directory.GetFiles(_store).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "history.compact.lock", "history.jsonl", "history.jsonl.lock", "maintenance.lock", "maintenance.stamp" }, files);
        var total = Directory.GetFiles(_store, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        Assert.True(total <= SwRunLog.RunStore.HighWaterBytes + 16 * 1024, $"the store holds {total} bytes");
    }

    /// <summary>Not a benchmark: one labelled timing of a compaction of a realistic 16 MiB history (2,000 keys of 1 to
    /// 60 runs, lines of about 1.3 KB), written to the file SKYWRIGHT_RUNLOG_TIMING names. Skipped without it.</summary>
    [Fact]
    public void Time_one_16_MiB_compaction()
    {
        var outFile = Environment.GetEnvironmentVariable("SKYWRIGHT_RUNLOG_TIMING");
        if (string.IsNullOrWhiteSpace(outFile)) return;
        var rng = new Random(7);
        var rows = new List<SwRunLog.RunRecord>();
        int i = 0;
        long bytes = 0;
        while (bytes < SwRunLog.RunStore.DefaultHighWaterBytes + 64 * 1024)
        {
            var key = $"key{rng.Next(2000):D4}";
            var r = Rec(key, i++, ok: rng.Next(10) != 0, secs: rng.Next(1, 600), pad: new string('t', 900 + rng.Next(400)));
            rows.Add(r);
            bytes += Encoding.UTF8.GetByteCount(Line(r)) + 1;
        }
        Seed(rows);
        var size = new FileInfo(History).Length;
        GC.Collect();
        var mem0 = Process.GetCurrentProcess().PeakWorkingSet64;
        var alloc0 = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        Assert.Null(SwRunLog.RunStore.Compact());
        sw.Stop();
        var alloc = GC.GetTotalAllocatedBytes(true) - alloc0;
        File.AppendAllText(outFile, $"compaction of {size} bytes, {rows.Count} lines, 2,000 keys: {sw.Elapsed.TotalMilliseconds:0} ms, "
                                  + $"{alloc / 1048576.0:0} MiB allocated, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:0} MiB (was {mem0 / 1048576.0:0}); "
                                  + $"after: {new FileInfo(History).Length} bytes, {File.ReadLines(History).Count()} lines\n");
    }
}

/// <summary>The checkout this test build sits in, from the layout marker beside the build.</summary>
static class TestCheckout
{
    public static string Root
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "scripts", "runlog.py"))) return d.FullName;
            throw new InvalidOperationException("the checkout's scripts/runlog.py was not found above the test build; run the tests from a SkyWright build folder");
        }
    }
}
