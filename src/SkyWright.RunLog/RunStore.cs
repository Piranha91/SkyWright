// Self-contained header: these files are LINKED into probes whose projects do not all
// enable ImplicitUsings or nullable, so the file carries its own context instead of
// inheriting one from whichever project happens to compile it.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Text.Json;
using System.Text;


namespace SkyWright.RunLog;

/// <summary>
/// The durable half of the contract: the event stream, the live snapshot, the history corpus, and
/// the jobs that keep them honest and bounded — repair after a crash, compaction, event retention,
/// and visible degradation when the store cannot be written.
///
/// Concurrency model:
///   * events/&lt;runId&gt;.jsonl and active/&lt;runId&gt;.json have exactly ONE writer, ever. Concurrent
///     runs never contend for them, and they take no lock.
///   * history.jsonl is the only shared file. It is appended one line at a time with a single
///     write, under the cross-process lock history.jsonl.lock, which Python takes too. An append that
///     cannot take the lock within its wait is NOT made: it would race a compaction's replace.
///   * Compaction reads, rewrites and replaces history.jsonl under that same lock, so no append can
///     land between its read and its replace. One compactor at a time (history.compact.lock, taken
///     without waiting). Readers open the file with delete sharing, so a replace does not fail on them.
///
/// The bound (decoupling stage 2a; numbers in the constants below, each with a test that failed first):
///   * a history line is at most <see cref="RunContract.MaxHistoryLineBytes"/>: a larger record is slimmed
///     (never the fields the estimator reads), and refused only if it is still too large;
///   * after an append that leaves the file past <see cref="HighWaterBytes"/>, the file is compacted to,
///     per comparable key, the newest <see cref="KeepCompletedPerKey"/> completed Ok/Partial runs and the
///     newest <see cref="KeepOthersPerKey"/> others; if that is still past <see cref="LowWaterBytes"/>,
///     whole keys go, the one whose newest run is oldest first. No archive files, no aggregates;
///   * at most once a day per store (a stamp file), the finishing process repairs abandoned live
///     snapshots and prunes event streams of finished runs: older than <see cref="EventMaxAge"/>, then
///     the oldest past <see cref="EventMaxFiles"/> files or <see cref="EventMaxBytes"/> bytes. A live
///     run's events and snapshot are never pruned.
/// The Python writer (scripts/runlog.py) appends under the same lock and leaves compaction and
/// retention to this one owner.
///
/// Degradation model: NOTHING here throws into the caller's work. Every failure returns its reason,
/// which the caller reports on stderr (the independent status channel) and stamps on the snapshot
/// as <see cref="RunRecord.RunlogDegraded"/>. A timing log is never worth corrupting a result
/// stream, masking a primary error, or interrupting a patch write.
/// </summary>
public static class RunStore
{
    // ------------------------------------------------------------------- the bound --

    /// <summary>Compaction starts when an append leaves the history past this many bytes.</summary>
    public const long DefaultHighWaterBytes = 16L * 1024 * 1024;
    /// <summary>...and leaves it at most this many bytes, dropping whole stale keys if per-key retention is not enough.</summary>
    public const long DefaultLowWaterBytes = 8L * 1024 * 1024;
    /// <summary>Completed Ok/Partial runs kept per comparable key: the estimator's ladder tops out at 5 samples, and 20
    /// gives it a spread and a held-out check.</summary>
    public const int DefaultKeepCompletedPerKey = 20;
    /// <summary>Other runs (failed, refused, cancelled, interrupted) kept per comparable key, for troubleshooting.</summary>
    public const int DefaultKeepOthersPerKey = 5;

    internal static long HighWaterBytes = DefaultHighWaterBytes;
    internal static long LowWaterBytes = DefaultLowWaterBytes;
    internal static int KeepCompletedPerKey = DefaultKeepCompletedPerKey;
    internal static int KeepOthersPerKey = DefaultKeepOthersPerKey;

    /// <summary>Event streams of finished runs are kept this long...</summary>
    internal static TimeSpan EventMaxAge = TimeSpan.FromDays(14);
    /// <summary>...and no more than this many files or bytes, the oldest going first.</summary>
    internal static int EventMaxFiles = 2_000;
    internal static long EventMaxBytes = 64L * 1024 * 1024;
    /// <summary>Repair and event retention run at most once per this interval per store.</summary>
    internal static TimeSpan MaintenanceInterval = TimeSpan.FromHours(24);
    /// <summary>How long maintenance may spend in a finishing process before it stops for this time.</summary>
    internal static TimeSpan MaintenanceBudget = TimeSpan.FromSeconds(1);
    /// <summary>How long an append or a compaction waits for the shared history lock.</summary>
    internal static TimeSpan LockWait = TimeSpan.FromSeconds(10);

    /// <summary>Test seams: a compaction's staged file just before it replaces the history, and counters.</summary>
    internal static Action<string>? BeforeCompactionReplaceForTest;
    internal static int Compactions;
    internal static int HistoryReads;

    static int _compactionReported;
    static int _foreignReported;

    /// <summary>Tests: say the next storage failure again.</summary>
    internal static void ResetReports() { _compactionReported = 0; _maintenanceReported = 0; _foreignReported = 0; }

    /// <summary>A storage failure outside any one run's record (a compaction, the daily maintenance), said once per process.</summary>
    static void ReportOnce(ref int flag, string sentence)
    {
        if (Interlocked.Exchange(ref flag, 1) != 0) return;
        try { RunLog.DegradeSink("[SkyWright run log] " + sentence); } catch { /* the sink itself failing must not matter */ }
    }

    // ------------------------------------------------------------------ appending --

    /// <summary>Serialise appends to a file several PROCESSES share.
    ///
    /// A .NET append is already atomic (FILE_APPEND_DATA), so this is not for our own sake — it is
    /// for the Python adapter's. Windows gives Python no atomic append: the CRT emulates O_APPEND as
    /// seek-then-write, and a measured 16-way race dropped two lines with no error raised anywhere.
    /// Python therefore writes under this lock, and we take it too so an atomic .NET append cannot
    /// land between Python's seek and its write and be overwritten. Compaction holds it across its read
    /// and replace. Returns null when it could not be taken within <paramref name="wait"/>.</summary>
    static FileStream? SharedLock(string path, TimeSpan wait) => ExclusiveFile(path + ".lock", wait);

    static FileStream? ExclusiveFile(string lockPath, TimeSpan wait)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                      FileShare.None, 1, FileOptions.None);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (DateTime.UtcNow >= deadline) return null;
            Thread.Sleep(5);
        }
    }

    /// <summary>Append one JSONL line to a single-writer file (an event stream). Returns the failure reason, or null on success.</summary>
    public static string? AppendLine(string path, string line) => AppendLine(path, line, shared: false);

    /// <summary>As above; <paramref name="shared"/> takes the cross-process lock first, for a file
    /// several processes and languages append to, and does not append at all without it.</summary>
    public static string? AppendLine(string path, string line, bool shared)
    {
        var bytes = Encoding.UTF8.GetBytes(line.Replace("\r", "").Replace("\n", " ") + "\n");
        var cap = shared ? RunContract.MaxHistoryLineBytes : RunContract.MaxEventLineBytes;
        if (bytes.Length > cap)
            return $"a line of {bytes.Length} bytes for {Path.GetFileName(path)} is over the {cap}-byte limit, so it was not written";

        Exception? last = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var guard = shared ? SharedLock(path, LockWait) : null;
                if (shared && guard is null)
                    return $"the history lock {path}.lock was held by another process for over {LockWait.TotalSeconds:0.#} s";
                if (shared) RecoverStaged(path);
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write,
                                              FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.None);
                fs.Write(bytes, 0, bytes.Length);      // ONE write — never split across calls
                fs.Flush(flushToDisk: false);
                return null;
            }
            catch (IOException ex) { last = ex; Thread.Sleep(8 * (1 << attempt)); }
            catch (UnauthorizedAccessException ex) { last = ex; Thread.Sleep(8 * (1 << attempt)); }
            catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
        }
        return last is null ? "unknown append failure" : $"{last.GetType().Name}: {last.Message}";
    }

    /// <summary>Serialize, guarded. A value System.Text.Json refuses (NaN was the one that caught us)
    /// must come back as a REASON, never as a throw past the store into the caller's work.</summary>
    static string? TrySerialize<T>(T value, JsonSerializerOptions options, out string json)
    {
        try { json = JsonSerializer.Serialize(value, options); return null; }
        catch (Exception ex) { json = ""; return $"could not serialize: {ex.GetType().Name}: {ex.Message}"; }
    }

    /// <summary>Append one event to a run's stream.</summary>
    public static string? WriteEvent(RunEvent e)
    {
        if (RunPaths.Refusal is { } refused) return refused;
        var fail = TrySerialize(e, RunContract.Json, out var json);
        return fail ?? AppendLine(RunPaths.EventsPath(e.RunId), json);
    }

    /// <summary>Replace a run's live snapshot crash-atomically. A torn snapshot would make the
    /// status query lie, which is the one thing a status query may never do.</summary>
    public static string? WriteSnapshot(RunRecord r)
    {
        if (RunPaths.Refusal is { } refused) return refused;
        var fail = TrySerialize(r, RunContract.JsonIndented, out var json);
        if (fail is not null) return fail;
        try
        {
            Directory.CreateDirectory(RunPaths.ActiveDir);
            AtomicFile.WriteAllBytes(RunPaths.ActivePath(r.RunId), Encoding.UTF8.GetBytes(json));
            return null;
        }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }

    /// <summary>Retire a finished run: append it to history, drop its live snapshot, then keep the store bounded.</summary>
    public static string? WriteHistory(RunRecord r) => WriteHistory(r, maintain: true);

    static string? WriteHistory(RunRecord r, bool maintain)
    {
        if (RunPaths.Refusal is { } refused) return refused;
        static bool TooLong(string s) => Encoding.UTF8.GetByteCount(s) + 1 > RunContract.MaxHistoryLineBytes;
        var fail = TrySerialize(r, RunContract.Json, out var line);
        // Too big for one history line — keep the run's IDENTITY and everything the estimator reads,
        // and cut the bulky detail rather than losing the observation; then cut harder.
        if (fail is null && TooLong(line)) fail = TrySerialize(Slim(r), RunContract.Json, out line);
        if (fail is null && TooLong(line)) fail = TrySerialize(Slimmest(r), RunContract.Json, out line);
        if (fail is null && TooLong(line))
            fail = $"this run's record is {Encoding.UTF8.GetByteCount(line) + 1} bytes even with its detail cut, over the {RunContract.MaxHistoryLineBytes}-byte history line limit, so it is kept only as {RunPaths.ActivePath(r.RunId)}";
        else if (fail is null && AppendLine(RunPaths.HistoryPath, line, shared: true) is { } appendFail)
            fail = $"{appendFail}, so this run's record is kept as {RunPaths.ActivePath(r.RunId)} and the store's daily upkeep adds it to the history later";
        if (fail is not null)
        {
            // Never lose the run: its terminal record stays in active/, where the repair step finds it.
            WriteSnapshot(r);
            return fail;
        }
        try { File.Delete(RunPaths.ActivePath(r.RunId)); } catch { /* a stale snapshot is repaired later */ }
        if (maintain && RunPaths.IsBoundedStore)                           // a Work Folder's store is that work's whole record
        {
            CompactIfDue();
            MaintainIfDue(DateTimeOffset.UtcNow);
        }
        return null;
    }

    /// <summary>The record cut to fit one history line: stages to the first and last 20, notes to 10 of at most 300
    /// characters (one says it was cut), artifacts to 20, estimate limitations to 5. The identity, timing, counts,
    /// features and resources (whose argument shape is already capped when it is recorded) are kept whole.</summary>
    internal static RunRecord Slim(RunRecord r)
    {
        var slim = JsonSerializer.Deserialize<RunRecord>(JsonSerializer.Serialize(r, RunContract.Json), RunContract.Json)!;
        if (slim.Stages.Count > 40) slim.Stages = slim.Stages.Take(20).Concat(slim.Stages.Skip(slim.Stages.Count - 20)).ToList();
        var notes = slim.Notes.Take(9).Select(n => n.Length > 300 ? n[..299] + "…" : n).ToList();
        notes.Add($"(detail cut: the full record exceeded the {RunContract.MaxHistoryLineBytes}-byte history line cap)");
        slim.Notes = notes;
        if (slim.Artifacts.Count > 20) slim.Artifacts = slim.Artifacts.GetRange(0, 20);
        foreach (var est in new[] { slim.Prediction, slim.Remaining })
            if (est is not null && est.Limitations.Count > 5) est.Limitations = est.Limitations.GetRange(0, 5);
        return slim;
    }

    /// <summary>The record cut harder, when <see cref="Slim"/> is not enough: no stages, artifacts or argument shape, one
    /// note saying so, the error cut to 300 characters. What the estimator reads (key, status, outcome, timing, features,
    /// the cold-cache flag) is still kept whole.</summary>
    internal static RunRecord Slimmest(RunRecord r)
    {
        var slim = Slim(r);
        slim.Stages = new();
        slim.Artifacts = new();
        slim.Notes = new() { $"(detail cut: the full record exceeded the {RunContract.MaxHistoryLineBytes}-byte history line cap, so stages, notes and artifacts were dropped)" };
        if (slim.Error is { Length: > 300 } e) slim.Error = e[..299] + "…";
        slim.Resources.Remove("args");
        foreach (var est in new[] { slim.Prediction, slim.Remaining })
            if (est is not null) est.Limitations = new();
        return slim;
    }

    // ------------------------------------------------------------------- reading --

    /// <summary>Every finished attempt in history, oldest first. Unparseable lines are skipped and
    /// counted in <paramref name="skipped"/> rather than throwing — a corrupt tail must not take
    /// the whole corpus down with it.</summary>
    public static List<RunRecord> ReadHistory(out int skipped, out string? failure) => ReadHistory(null, out skipped, out failure);

    /// <summary>As above, only the lines of one comparable key: a line is parsed only when it names that key, so an
    /// estimate reads the store's bytes once and allocates only its own rows.</summary>
    public static List<RunRecord> ReadHistory(string? compatKey, out int skipped, out string? failure)
    {
        skipped = 0; failure = RunPaths.Refusal;
        var rows = new List<RunRecord>();
        if (failure is not null) return rows;
        Interlocked.Increment(ref HistoryReads);
        var path = RunPaths.HistoryPath;
        if (!File.Exists(path)) return rows;
        // the key's quoted value, however the writer spaced its JSON (Python writes "compatKey": "…"); the parsed key decides
        var needle = compatKey is null ? null : "\"" + compatKey + "\"";
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                if (needle is not null && !line.Contains(needle, StringComparison.Ordinal)) continue;
                try
                {
                    var r = JsonSerializer.Deserialize<RunRecord>(line, RunContract.Json);
                    if (r is null || r.SchemaVersion != RunContract.SchemaVersion) { skipped++; continue; }
                    if (compatKey is not null && r.CompatKey != compatKey) continue;
                    rows.Add(r);
                }
                catch (JsonException) { skipped++; }
            }
        }
        catch (Exception ex) { failure = $"{ex.GetType().Name}: {ex.Message}"; }
        return rows;
    }

    /// <summary>The live snapshots, newest first.</summary>
    public static List<RunRecord> ReadActive(out string? failure)
    {
        failure = RunPaths.Refusal;
        var rows = new List<RunRecord>();
        if (failure is not null) return rows;
        try
        {
            if (!Directory.Exists(RunPaths.ActiveDir)) return rows;
            foreach (var f in Directory.EnumerateFiles(RunPaths.ActiveDir, "*.json"))
            {
                try
                {
                    var r = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(f), RunContract.Json);
                    if (r is not null) rows.Add(r);
                }
                catch (Exception) { /* a half-written snapshot is not fatal to the listing */ }
            }
        }
        catch (Exception ex) { failure = $"{ex.GetType().Name}: {ex.Message}"; }
        rows.Sort((a, b) => b.StartedUtc.CompareTo(a.StartedUtc));
        return rows;
    }

    // -------------------------------------------------------------------- repair --

    /// <summary>Convert every live snapshot whose writer is gone into an <c>interrupted</c> history
    /// line. An unfinished attempt is NEVER allowed to look like a fast success — it is retained
    /// for diagnosis and excluded from completion training.</summary>
    public static int RepairAbandoned(DateTimeOffset now) => RepairAbandoned(now, null);

    /// <summary>As above, stopping once <paramref name="budget"/> has run out (the rest is repaired next time).</summary>
    static int RepairAbandoned(DateTimeOffset now, Stopwatch? budget)
    {
        var repaired = 0;
        List<RunRecord> active;
        try { active = ReadActive(out _); } catch { return 0; }
        foreach (var r in active)
        {
            if (budget is not null && budget.Elapsed > MaintenanceBudget) break;
            if (!RunPaths.IsRunId(r.RunId)) continue;                        // not ours: no path is built from it
            if (r.IsTerminal) { WriteHistory(r, maintain: false); repaired++; continue; }
            if (IsAlive(r)) continue;
            r.Status = RunStatus.Interrupted;
            r.Outcome = RunOutcome.Unknown;
            r.EndedUtc = now;
            // The wall time of an interrupted run is unknown past its last sign of life: the process
            // may have died at any point after it. Take the last thing we actually saw, never "now",
            // which would silently inflate every crashed run's duration.
            var lastSeen = r.LastLivenessUtc ?? r.LastProgressUtc ?? r.StartedUtc;
            r.WallSeconds = Math.Max(r.WallSeconds, (lastSeen - r.StartedUtc).TotalSeconds);
            r.ActiveSeconds = Math.Max(0, r.WallSeconds - r.QueuedSeconds - r.WaitSeconds);
            r.Notes.Add("recovered by the store's repair step: the writing process was gone and the run had no terminal record");
            WriteHistory(r, maintain: false);
            repaired++;
        }
        return repaired;
    }

    internal static bool IsAlive(RunRecord r)
    {
        if (r.Pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            if (p.HasExited) return false;
            // A pid alone is reused by the OS, so the start time is part of the identity. The Python
            // writer records no start time: such a run counts as alive while its pid exists and it
            // gave a sign of life within a day, so the daily repair never retires a live Python run's
            // progress (its own terminal line would follow as a second line for the same run).
            if (r.ProcessStartUtc is null)
                return DateTimeOffset.UtcNow - (r.LastLivenessUtc ?? r.LastProgressUtc ?? r.StartedUtc) < TimeSpan.FromDays(1);
            var started = new DateTimeOffset(p.StartTime.ToUniversalTime(), TimeSpan.Zero);
            return Math.Abs((started - r.ProcessStartUtc.Value).TotalSeconds) < 2.0;
        }
        catch (ArgumentException) { return false; }        // no such process
        catch (InvalidOperationException) { return false; }
        catch (Exception) { return true; }                  // cannot tell (access denied) — leave it alone
    }

    // ---------------------------------------------------------------- compaction --

    /// <summary>Compact the history when it has passed the high-water mark; one stat otherwise. Returns the failure
    /// sentence, or null when there was nothing to do or it worked. A failure is also said once on stderr.</summary>
    public static string? CompactIfDue()
    {
        try
        {
            var info = new FileInfo(RunPaths.HistoryPath);
            if (!info.Exists || info.Length <= HighWaterBytes) return null;
        }
        catch { return null; }
        return Compact();
    }

    /// <summary>One field set per history line, enough to choose what is kept.</summary>
    readonly record struct Row(int Index, string Line, int Bytes, string Key, bool Sample, DateTimeOffset Started, bool Record = true);

    /// <summary>Rewrite the history to the bound, under the history lock from read to replace. Returns the failure
    /// sentence, or null (also when another process is compacting the same store right now).</summary>
    public static string? Compact()
    {
        if (RunPaths.Refusal is { } refused) return refused;
        var path = RunPaths.HistoryPath;
        var staged = path + ".new";
        using var one = ExclusiveFile(Path.Combine(RunPaths.StoreDir, "history.compact.lock"), TimeSpan.Zero);
        if (one is null) return null;                                     // another process is compacting this store
        using var guard = SharedLock(path, LockWait);
        if (guard is null)
            return Said($"the history at {path} was not compacted because its lock could not be taken within {LockWait.TotalSeconds:0.#} s; it is tried again after a later run");
        try
        {
            RecoverStaged(path);                                          // a compaction killed before its replace
            var rows = new List<Row>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                var i = 0;
                while (sr.ReadLine() is { } line)
                {
                    if (line.Length == 0) continue;
                    rows.Add(ParseRow(i, line));
                    i++;
                }
            }
            var kept = Choose(rows, LowWaterBytes);
            var foreign = kept.Count(r => !r.Record);
            if (foreign > 0)
                ReportOnce(ref _foreignReported, $"{foreign} line(s) of the history at {path} are not run records; they are kept as they are (remove them by hand if they are not wanted)");
            using (var outp = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                foreach (var r in kept)
                {
                    var bytes = Encoding.UTF8.GetBytes(r.Line + "\n");
                    outp.Write(bytes, 0, bytes.Length);
                }
                outp.Flush(flushToDisk: true);
            }
            BeforeCompactionReplaceForTest?.Invoke(staged);
            AtomicFile.Commit(staged, path);
            Interlocked.Increment(ref Compactions);
            return null;
        }
        catch (Exception ex)
        {
            return Said(Settle(path, staged, $"{ex.GetType().Name}: {ex.Message}"));
        }
    }

    /// <summary>After a failed compaction, never lose the only copy. A replace can fail half-way (Windows' ReplaceFile
    /// error 1176: the history is gone and the compacted copy is still under its staged name): then the staged copy is
    /// moved into place. With both files present the history is kept and the staged copy removed. Returns the sentence.</summary>
    static string Settle(string path, string staged, string why)
    {
        try
        {
            if (!File.Exists(path) && File.Exists(staged))
            {
                File.Move(staged, path);
                return $"the history at {path} was compacted, but replacing it failed half-way ({why}), so the compacted copy was moved into place";
            }
            if (File.Exists(staged)) File.Delete(staged);
            return $"the history at {path} could not be compacted ({why}); it is as it was, and compaction is tried again after a later run (if this repeats, close any program that has the file open)";
        }
        catch (Exception ex)
        {
            return $"the history at {path} could not be compacted ({why}), and its staged copy {staged} could not be settled ({ex.GetType().Name}: {ex.Message}); the next run that writes the history settles it";
        }
    }

    /// <summary>Settle a staged copy a compaction left behind (killed between its write and its replace, or a replace
    /// that failed half-way), under the history lock: with no history it becomes the history; with both, every line of the
    /// staged copy the history lacks is added to it, and the staged copy is removed. Nothing is lost either way.</summary>
    static void RecoverStaged(string path)
    {
        var staged = path + ".new";
        if (!File.Exists(staged)) return;
        if (!File.Exists(path)) { File.Move(staged, path); return; }
        var have = new HashSet<string>(File.ReadLines(path), StringComparer.Ordinal);
        var missing = File.ReadLines(staged).Where(l => l.Length > 0 && !have.Contains(l)).ToList();
        if (missing.Count > 0)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var endsWithNewline = true;
            if (fs.Length > 0) { fs.Seek(-1, SeekOrigin.End); endsWithNewline = fs.ReadByte() == '\n'; }
            fs.Seek(0, SeekOrigin.End);
            var text = (endsWithNewline ? "" : "\n") + string.Concat(missing.Select(l => l + "\n"));
            var bytes = Encoding.UTF8.GetBytes(text);
            fs.Write(bytes, 0, bytes.Length);
        }
        File.Delete(staged);
    }

    static string Said(string sentence)
    {
        ReportOnce(ref _compactionReported, sentence);
        return sentence;
    }

    static Row ParseRow(int index, string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return NotARecord(index, line);
            string S(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var started = e.TryGetProperty("startedUtc", out var t) && t.ValueKind == JsonValueKind.String && t.TryGetDateTimeOffset(out var dto) ? dto : DateTimeOffset.MinValue;
            var aggregate = e.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.Array
                            && n.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "aggregate");
            var sample = S("status") == nameof(RunStatus.Completed) && S("outcome") is nameof(RunOutcome.Ok) or nameof(RunOutcome.Partial) && !aggregate;
            return new Row(index, line, Encoding.UTF8.GetByteCount(line) + 1, S("compatKey"), sample, started);
        }
        catch (Exception) { return NotARecord(index, line); }
    }

    /// <summary>A line that is not a run record (not JSON, not an object, cut short): kept as it is, never fatal to a
    /// compaction; the first to go if the store must shrink further.</summary>
    static Row NotARecord(int index, string line) =>
        new(index, line, Encoding.UTF8.GetByteCount(line) + 1, "\u0000not-a-record", false, DateTimeOffset.MinValue, Record: false);

    /// <summary>The retention rule, in file order: per key the newest completed samples and the newest others; then,
    /// while the result is past <paramref name="lowWater"/> bytes, whole keys go, the one whose newest run is oldest first.</summary>
    static List<Row> Choose(List<Row> rows, long lowWater)
    {
        var keep = new List<Row>();
        var byKey = new List<(DateTimeOffset Newest, List<Row> Rows)>();
        foreach (var g in rows.GroupBy(r => r.Key))
        {
            var newestFirst = g.OrderByDescending(r => r.Started).ThenByDescending(r => r.Index).ToList();
            var chosen = !g.First().Record ? newestFirst
                       : newestFirst.Where(r => r.Sample).Take(KeepCompletedPerKey)
                         .Concat(newestFirst.Where(r => !r.Sample).Take(KeepOthersPerKey)).ToList();
            byKey.Add((newestFirst[0].Started, chosen));
        }
        long total = byKey.Sum(k => k.Rows.Sum(r => (long)r.Bytes));
        foreach (var (_, keyRows) in byKey.OrderBy(k => k.Newest))
        {
            if (total <= lowWater) { keep.AddRange(keyRows); continue; }
            total -= keyRows.Sum(r => (long)r.Bytes);
        }
        keep.Sort((a, b) => a.Index.CompareTo(b.Index));
        return keep;
    }

    // ----------------------------------------------------------------- maintenance --

    static int _maintenanceReported;

    /// <summary>At most once per <see cref="MaintenanceInterval"/> per store: repair abandoned snapshots and prune the
    /// event streams of finished runs. Best effort within <see cref="MaintenanceBudget"/>; never throws.</summary>
    internal static void MaintainIfDue(DateTimeOffset now)
    {
        try
        {
            // one process at a time: the one that takes the upkeep lock, without waiting, checks and claims the stamp
            using var one = ExclusiveFile(Path.Combine(RunPaths.StoreDir, "maintenance.lock"), TimeSpan.Zero);
            if (one is null) return;
            var stamp = Path.Combine(RunPaths.StoreDir, "maintenance.stamp");
            if (File.Exists(stamp))
            {
                var age = now.UtcDateTime - File.GetLastWriteTimeUtc(stamp);
                // a stamp from the future (the clock was moved back) does not hold the upkeep off
                if (age < MaintenanceInterval && age > TimeSpan.FromHours(-1)) return;
            }
            File.WriteAllText(stamp, now.ToString("O"));
            File.SetLastWriteTimeUtc(stamp, now.UtcDateTime);
            Maintain(now);
        }
        catch (Exception ex)
        {
            ReportOnce(ref _maintenanceReported, $"the run store's daily upkeep (repairing crashed runs, pruning old event files) failed ({ex.GetType().Name}: {ex.Message}); it is tried again tomorrow");
        }
    }

    /// <summary>Repair abandoned runs, then prune event streams: never a live run's (its snapshot is in active/);
    /// finished runs' older than <see cref="EventMaxAge"/>, then the oldest past the file and byte caps.</summary>
    internal static void Maintain(DateTimeOffset now)
    {
        var sw = Stopwatch.StartNew();
        RepairAbandoned(now, sw);
        // a live snapshot's staged copy left by a crash mid-write (AtomicFile's sibling temp)
        if (Directory.Exists(RunPaths.ActiveDir))
            foreach (var f in new DirectoryInfo(RunPaths.ActiveDir).EnumerateFiles()
                         .Where(f => f.Name.EndsWith(".json.skywright-tmp", StringComparison.OrdinalIgnoreCase)
                                  || f.Name.EndsWith(".json.houseCARL-tmp", StringComparison.OrdinalIgnoreCase)))
                if (!f.Attributes.HasFlag(FileAttributes.ReparsePoint) && f.LastWriteTimeUtc < now.UtcDateTime.AddDays(-1))
                    try { f.Delete(); } catch { /* in use: left for next time */ }
        var eventsDir = new DirectoryInfo(RunPaths.EventsDir);
        // never through a junction or link: pruning stays inside the store
        if (!eventsDir.Exists || eventsDir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        var live = Directory.Exists(RunPaths.ActiveDir)
            ? new HashSet<string>(Directory.EnumerateFiles(RunPaths.ActiveDir, "*.json").Select(Path.GetFileNameWithoutExtension)!, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // only the files the run log itself names (<run id>.jsonl, an older writer's <run id>.jsonl.lock), never a link
        var finished = eventsDir.EnumerateFiles()
            .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && RunIdOf(f.Name) is { } id && !live.Contains(id)).ToList();
        // per-event lock files an older Python writer left: nothing takes them any more
        foreach (var f in finished.Where(f => f.Name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)))
            try { f.Delete(); } catch { /* in use: left for next time */ }
        var files = finished.Where(f => !f.Name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.LastWriteTimeUtc).ToList();
        var cutoff = now.UtcDateTime - EventMaxAge;
        var count = files.Count;
        var bytes = files.Sum(f => f.Length);
        foreach (var f in files)
        {
            if (sw.Elapsed > MaintenanceBudget) return;
            if (!(f.LastWriteTimeUtc < cutoff || count > EventMaxFiles || bytes > EventMaxBytes)) continue;
            try { var len = f.Length; f.Delete(); count--; bytes -= len; } catch { /* in use: left for next time */ }
        }
    }

    /// <summary>The run an events file belongs to: "&lt;runId&gt;.jsonl", or a leftover "&lt;runId&gt;.jsonl.lock".</summary>
    static string? RunIdOf(string name)
    {
        if (name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        if (!name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return null;
        var id = name[..^6];
        return RunPaths.IsRunId(id) ? id : null;
    }

    /// <summary>Linear-interpolated percentile of an already-ascending list.</summary>
    public static double Percentile(List<double> sortedAscending, double q)
    {
        if (sortedAscending.Count == 0) return double.NaN;
        if (sortedAscending.Count == 1) return sortedAscending[0];
        var pos = q * (sortedAscending.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * (pos - lo);
    }

    /// <summary>True for a folded aggregate line (an older store's compaction wrote them) — provenance, never a training sample.</summary>
    public static bool IsAggregate(RunRecord r) => r.Notes.Contains("aggregate");
}
