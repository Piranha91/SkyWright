using System.Security.Cryptography;
using System.Text;
using Xunit;
using SwRunLog = SkyWright.RunLog;

namespace SkyWright.Engine.Tests;

/// <summary>SkyWright's run store has its own place (decoupling stage 2a, series B): %LOCALAPPDATA%\SkyWright\runs, or
/// SKYWRIGHT_RUNLOG_DIR / SKYWRIGHT_DATA_DIR. houseCARL's store is never written: its old names are not read, an old name
/// set without its new one is refused in one sentence, and a folder that is houseCARL's own store is refused. The local
/// application data folder is a planted one here, so no test touches a real store.</summary>
[Collection(RunLogCollection.Name)]
public sealed class RunStoreLocationTests : IDisposable
{
    static readonly string[] Variables =
    {
        "SKYWRIGHT_RUNLOG_DIR", "SKYWRIGHT_DATA_DIR", "SKYWRIGHT_SESSION_ID",
        "HOUSECARL_RUNLOG_DIR", "HOUSECARL_DATA_DIR", "HOUSECARL_SESSION_ID",
    };

    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-runstore-place-" + Guid.NewGuid().ToString("N"));
    readonly Dictionary<string, string?> _saved = Variables.ToDictionary(v => v, Environment.GetEnvironmentVariable);
    readonly string? _override = SwRunLog.RunPaths.Override;
    readonly string? _local = SwRunLog.RunPaths.LocalAppDataOverride;
    readonly Action<string> _sink = SwRunLog.RunLog.DegradeSink;
    readonly List<string> _degraded = new();

    public RunStoreLocationTests()
    {
        foreach (var v in Variables) Environment.SetEnvironmentVariable(v, null);
        SwRunLog.RunPaths.Override = null;
        SwRunLog.RunPaths.LocalAppDataOverride = Path.Combine(_root, "LocalAppData");
        SwRunLog.RunLog.DegradeSink = m => { lock (_degraded) _degraded.Add(m); };
    }

    public void Dispose()
    {
        foreach (var (k, v) in _saved) Environment.SetEnvironmentVariable(k, v);
        SwRunLog.RunPaths.Override = _override;
        SwRunLog.RunPaths.LocalAppDataOverride = _local;
        SwRunLog.RunLog.DegradeSink = _sink;
        try { Directory.Delete(_root, recursive: true); } catch { /* a temp folder left behind is harmless */ }
    }

    string Local => Path.Combine(_root, "LocalAppData");
    string Legacy => Path.Combine(Local, "houseCARL", "runs");
    string Ours => Path.Combine(Local, "SkyWright", "runs");

    /// <summary>A legacy store as houseCARL leaves it: history, its lock, an event stream, a live snapshot, a session.</summary>
    void SeedLegacy()
    {
        void Put(string rel, string text) { var p = Path.Combine(Legacy, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        Put("history.jsonl", "{\"schemaVersion\":1,\"runId\":\"legacy-1\",\"op\":\"contactprobe\",\"compatKey\":\"k\",\"status\":\"Completed\",\"outcome\":\"Ok\",\"activeSeconds\":3}\n");
        Put("history.jsonl.lock", "");
        Put("events/legacy-1.jsonl", "{\"kind\":\"start\"}\n");
        Put("events/legacy-1.jsonl.lock", "");
        Put("active/legacy-2.json", "{\"runId\":\"legacy-2\"}");
        Put("sessions/s1.json", "{}");
    }

    /// <summary>Every file under the legacy store with its bytes' hash and its write time.</summary>
    string LegacyFingerprint()
    {
        if (!Directory.Exists(Legacy)) return "(absent)";
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFileSystemEntries(Legacy, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            sb.Append(Path.GetRelativePath(Legacy, f)).Append('|');
            if (File.Exists(f)) sb.Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).Append('|').Append(File.GetLastWriteTimeUtc(f).Ticks);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    static void OneRun(string op)
    {
        using var run = SwRunLog.RunLog.Begin(op, new SwRunLog.RunOptions { Detached = true });
        run.Stage("work", total: 2).Advance(2);
        run.Complete();
    }

    static int Lines(string f) => File.Exists(f) ? File.ReadLines(f).Count(l => l.Length > 0) : 0;

    [Fact]
    public void A_run_with_no_folder_named_goes_to_SkyWrights_own_store_and_never_touches_houseCARLs()
    {
        SeedLegacy();
        var before = LegacyFingerprint();
        Assert.Equal(Ours, SwRunLog.RunPaths.StoreDir);
        Assert.Null(SwRunLog.RunPaths.Refusal);
        OneRun("placecheck");
        Assert.Equal(1, Lines(Path.Combine(Ours, "history.jsonl")));
        Assert.False(Directory.Exists(Path.Combine(Ours, "sessions")), "the store makes no sessions folder (houseCARL's feature)");
        Assert.Equal(before, LegacyFingerprint());
        Assert.Empty(_degraded);
    }

    [Fact]
    public void HousecarlDataDir_no_longer_moves_the_store_and_its_runs_folder_stays_untouched()
    {
        SeedLegacy();
        var before = LegacyFingerprint();
        // houseCARL's old resolution put HOUSECARL_DATA_DIR\runs second: pointed at the legacy store's parent, it would write there
        Environment.SetEnvironmentVariable("HOUSECARL_DATA_DIR", Path.Combine(Local, "houseCARL"));
        Assert.Equal(Ours, SwRunLog.RunPaths.StoreDir);
        OneRun("datadircheck");
        Assert.Equal(1, Lines(Path.Combine(Ours, "history.jsonl")));
        Assert.Equal(before, LegacyFingerprint());
        // not silently: said once, with where the run went and what to set
        Assert.Equal(new[] { $"[SkyWright run log] HOUSECARL_DATA_DIR is set, but SkyWright's run log no longer follows it, so this run is recorded in {Ours}; set SKYWRIGHT_DATA_DIR or SKYWRIGHT_RUNLOG_DIR to choose the folder" }, _degraded);
        OneRun("datadircheck2");
        Assert.Single(_degraded);
    }

    [Theory]
    [InlineData("HOUSECARL_RUNLOG_DIR", "SKYWRIGHT_RUNLOG_DIR")]
    [InlineData("HOUSECARL_SESSION_ID", "SKYWRIGHT_SESSION_ID")]
    public void An_old_name_set_without_its_new_one_is_refused_in_one_sentence_and_nothing_is_written(string old, string now)
    {
        SeedLegacy();
        var before = LegacyFingerprint();
        Environment.SetEnvironmentVariable(old, old.EndsWith("_DIR") ? Legacy : "session-1");
        var refusal = SwRunLog.RunPaths.Refusal;
        Assert.Equal($"{old} is set but {now} is not: SkyWright's run log no longer reads the old name, so set {now} (or unset {old}) and run again", refusal);
        OneRun("oldnamecheck");
        Assert.Equal(before, LegacyFingerprint());
        Assert.False(Directory.Exists(Ours), "a refused store is not created either");
        Assert.Single(_degraded);
        Assert.Contains(refusal!, _degraded[0]);
        Assert.StartsWith("[SkyWright run log] ", _degraded[0]);

        var est = SwRunLog.Estimator.Predict(new SwRunLog.RunRecord { Op = "x", CompatKey = "k", StartedUtc = DateTimeOffset.UtcNow }, DateTimeOffset.UtcNow);
        Assert.False(est.HasNumber);

        // both names set: the new one wins and the old one is not read
        var mine = Path.Combine(_root, "mine");
        Environment.SetEnvironmentVariable(now, old.EndsWith("_DIR") ? mine : "session-2");
        Assert.Null(SwRunLog.RunPaths.Refusal);
        OneRun("bothnamescheck");
        Assert.Equal(before, LegacyFingerprint());
    }

    [Fact]
    public void An_old_name_never_turns_off_a_store_the_caller_chose()
    {
        var work = Path.Combine(_root, "work", "runlog");
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", work);
        Environment.SetEnvironmentVariable("HOUSECARL_SESSION_ID", "from-a-houseCARL-shell");
        Assert.Null(SwRunLog.RunPaths.Refusal);
        OneRun("chosencheck");
        var row = Assert.Single(SwRunLog.RunStore.ReadHistory(out _, out _));
        Assert.Null(row.SessionId);
        Assert.Contains("[SkyWright run log] HOUSECARL_SESSION_ID is set but SKYWRIGHT_SESSION_ID is not, so this run is recorded without a session id; set SKYWRIGHT_SESSION_ID to stamp one", _degraded);

        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", null);
        Environment.SetEnvironmentVariable("HOUSECARL_SESSION_ID", null);
        var data = Path.Combine(_root, "data");
        Environment.SetEnvironmentVariable("SKYWRIGHT_DATA_DIR", data);
        Environment.SetEnvironmentVariable("HOUSECARL_RUNLOG_DIR", Legacy);
        Assert.Null(SwRunLog.RunPaths.Refusal);
        OneRun("chosendatacheck");
        Assert.Equal(1, Lines(Path.Combine(data, "runs", "history.jsonl")));
    }

    [Fact]
    public void A_folder_that_is_houseCARLs_own_store_is_refused()
    {
        SeedLegacy();
        var before = LegacyFingerprint();
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Legacy + Path.DirectorySeparatorChar);
        Assert.Equal($"the run log folder {Legacy}{Path.DirectorySeparatorChar} is houseCARL's own store, which SkyWright never writes; choose another folder for SKYWRIGHT_RUNLOG_DIR",
                     SwRunLog.RunPaths.Refusal);
        OneRun("legacyfoldercheck");
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", null);
        Environment.SetEnvironmentVariable("SKYWRIGHT_DATA_DIR", Path.Combine(Local, "houseCARL"));
        Assert.NotNull(SwRunLog.RunPaths.Refusal);
        OneRun("legacydatacheck");
        Assert.Equal(before, LegacyFingerprint());
    }

    [Fact]
    public void The_new_names_place_the_store_and_stamp_the_session()
    {
        var data = Path.Combine(_root, "data");
        Environment.SetEnvironmentVariable("SKYWRIGHT_DATA_DIR", data);
        Assert.Equal(Path.Combine(data, "runs"), SwRunLog.RunPaths.StoreDir);
        var dir = Path.Combine(_root, "explicit");
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", dir);
        Environment.SetEnvironmentVariable("SKYWRIGHT_SESSION_ID", "session-9");
        Assert.Equal(dir, SwRunLog.RunPaths.StoreDir);
        OneRun("namecheck");
        var row = SwRunLog.RunStore.ReadHistory(out _, out _).Single();
        Assert.Equal("session-9", row.SessionId);
    }

    [Fact]
    public void A_new_store_starts_empty_and_the_estimator_says_it_is_learning()
    {
        var run = SwRunLog.RunLog.Begin("emptycheck", new SwRunLog.RunOptions { Detached = true });
        run.Predict();                    // a bare start predicts nothing by itself (series C); asked, the empty store says it is learning
        Assert.Equal("learning", run.Record.Prediction?.Basis);
        Assert.Null(run.Record.Prediction?.Seconds);
        run.Complete();
        Assert.True(File.Exists(SwRunLog.RunPaths.HistoryPath));
        Assert.False(Directory.Exists(Path.Combine(SwRunLog.RunPaths.StoreDir, "sessions")), "the store makes no sessions folder (houseCARL's feature)");
    }

    /// <summary>The same known answers scripts/test_runlog.py asserts for Python (section 11): one comparability key and one
    /// host id for the same job in both languages.</summary>
    [Fact]
    public void The_identity_hashes_match_the_Python_known_answers()
    {
        var h = new SwRunLog.RunHost { Machine = "0123456789", Os = "windows", Cores = 8 };
        Assert.Equal("74079f5a61e7", SwRunLog.RunContract.ComputeCompatKey("x", null, 1, h, new Dictionary<string, object?>()));
        Assert.Equal("4ebf8a988702", SwRunLog.RunContract.ComputeCompatKey("viewprobe", "scan", 1, h, new Dictionary<string, object?> { ["concurrency"] = 2, ["storage"] = "ssd" }));
        Assert.Equal("9ecd770381", SwRunLog.Hashes.Short("skywright-runlog/examplehost", 10));
        Assert.Equal("e600095354", SwRunLog.RunPaths.OpaqueId("C:/Some/Instance"));
    }
}
