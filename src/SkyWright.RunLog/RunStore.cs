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
/// the three jobs that keep them honest — repair after a crash, bounded compaction, and visible
/// degradation when the store cannot be written.
///
/// Concurrency model (contract §7):
///   * events/&lt;runId&gt;.jsonl and active/&lt;runId&gt;.json have exactly ONE writer, ever. Concurrent
///     runs never contend for them.
///   * history.jsonl is the only shared file. It is appended one line at a time with a single
///     write under 64 KiB, opened FileShare.ReadWrite so a reader is never locked out, and a
///     sharing violation is retried with bounded backoff. A line that would exceed the cap is
///     REFUSED and replaced by a truncation note, so a partial line can never split an append.
///
/// Degradation model: NOTHING here throws into the caller's work. Every failure returns its reason,
/// which the caller reports on stderr (the independent status channel) and stamps on the snapshot
/// as <see cref="RunRecord.RunlogDegraded"/>. A timing log is never worth corrupting a result
/// stream, masking a primary error, or interrupting a patch write.
/// </summary>
public static class RunStore
{
    /// <summary>History lines before compaction folds the oldest generation into aggregates.</summary>
    public const int CompactAtLines = 50_000;

    // ------------------------------------------------------------------ appending --

    /// <summary>Serialise appends to a file several PROCESSES share.
    ///
    /// A .NET append is already atomic (FILE_APPEND_DATA), so this is not for our own sake — it is
    /// for the Python adapter's. Windows gives Python no atomic append: the CRT emulates O_APPEND as
    /// seek-then-write, and a measured 16-way race dropped two lines with no error raised anywhere.
    /// Python therefore writes under this lock, and we take it too so an atomic .NET append cannot
    /// land between Python's seek and its write and be overwritten. One open/close per FINISHED run
    /// on one shared file; per-run event streams have a single writer and skip it entirely.</summary>
    static IDisposable? SharedLock(string path)
    {
        var lockPath = path + ".lock";
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                      FileShare.None, 1, FileOptions.None);
            }
            catch (IOException) { Thread.Sleep(5); }
            catch (UnauthorizedAccessException) { Thread.Sleep(5); }
        }
        return null;   // could not take it: the append below still runs, and is still atomic on its own
    }

    /// <summary>Append one JSONL line. Returns the failure reason, or null on success.</summary>
    public static string? AppendLine(string path, string line) => AppendLine(path, line, shared: false);

    /// <summary>As above; <paramref name="shared"/> takes the cross-process lock first, for a file
    /// several processes and languages append to.</summary>
    public static string? AppendLine(string path, string line, bool shared)
    {
        var bytes = Encoding.UTF8.GetBytes(line.Replace("\r", "").Replace("\n", " ") + "\n");
        if (bytes.Length > RunContract.MaxHistoryLineBytes)
            return $"line refused: {bytes.Length} bytes exceeds the {RunContract.MaxHistoryLineBytes}-byte cap";

        Exception? last = null;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var guard = shared ? SharedLock(path) : null;
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write,
                                              FileShare.ReadWrite, bufferSize: 0, FileOptions.None);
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

    /// <summary>Retire a finished run: append it to history and drop its live snapshot.</summary>
    public static string? WriteHistory(RunRecord r)
    {
        if (RunPaths.Refusal is { } refused) return refused;
        var fail = TrySerialize(r, RunContract.Json, out var line);
        if (fail is null) fail = AppendLine(RunPaths.HistoryPath, line, shared: true);
        if (fail is not null && fail.StartsWith("line refused", StringComparison.Ordinal))
        {
            // Too big to append atomically — keep the run's IDENTITY and TIMING (the parts the
            // estimator needs) and drop the bulky detail rather than losing the observation.
            var slim = Slim(r);
            fail = TrySerialize(slim, RunContract.Json, out var slimLine)
                   ?? AppendLine(RunPaths.HistoryPath, slimLine, shared: true);
        }
        try { File.Delete(RunPaths.ActivePath(r.RunId)); } catch { /* a stale snapshot is repaired later */ }
        return fail;
    }

    static RunRecord Slim(RunRecord r)
    {
        var slim = JsonSerializer.Deserialize<RunRecord>(JsonSerializer.Serialize(r, RunContract.Json), RunContract.Json)!;
        slim.Stages = slim.Stages.Count > 40 ? slim.Stages.GetRange(0, 40) : slim.Stages;
        slim.Notes = new List<string> { $"(detail truncated: the full record exceeded the {RunContract.MaxHistoryLineBytes}-byte line cap)" };
        slim.Artifacts = slim.Artifacts.Count > 20 ? slim.Artifacts.GetRange(0, 20) : slim.Artifacts;
        return slim;
    }

    // ------------------------------------------------------------------- reading --

    /// <summary>Every finished attempt in history, oldest first. Unparseable lines are skipped and
    /// counted in <paramref name="skipped"/> rather than throwing — a corrupt tail must not take
    /// the whole corpus down with it.</summary>
    public static List<RunRecord> ReadHistory(out int skipped, out string? failure)
    {
        skipped = 0; failure = RunPaths.Refusal;
        var rows = new List<RunRecord>();
        if (failure is not null) return rows;
        var path = RunPaths.HistoryPath;
        if (!File.Exists(path)) return rows;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (sr.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                try
                {
                    var r = JsonSerializer.Deserialize<RunRecord>(line, RunContract.Json);
                    if (r is null || r.SchemaVersion != RunContract.SchemaVersion) { skipped++; continue; }
                    rows.Add(r);
                }
                catch (JsonException) { skipped++; }
            }
        }
        catch (Exception ex) { failure = $"{ex.GetType().Name}: {ex.Message}"; }
        return rows;
    }

    /// <summary>The live snapshots, newest first. Runs whose process is gone are repaired first, so
    /// a caller never sees a dead run reported as running.</summary>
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
    /// line. Called before any status/history read. An unfinished attempt is NEVER allowed to look
    /// like a fast success — it is retained for diagnosis and excluded from completion training.</summary>
    public static int RepairAbandoned(DateTimeOffset now)
    {
        var repaired = 0;
        List<RunRecord> active;
        try { active = ReadActive(out _); } catch { return 0; }
        foreach (var r in active)
        {
            if (r.IsTerminal) { WriteHistory(r); repaired++; continue; }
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
            WriteHistory(r);
            repaired++;
        }
        return repaired;
    }

    static bool IsAlive(RunRecord r)
    {
        if (r.Pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(r.Pid);
            if (p.HasExited) return false;
            // A pid alone is reused by the OS. Without the start time the check is a coin flip, so
            // an unknown start time reads as NOT alive: repairing a live run is recoverable (its
            // own terminal write lands later), believing a dead one is alive never is.
            if (r.ProcessStartUtc is null) return false;
            var started = new DateTimeOffset(p.StartTime.ToUniversalTime(), TimeSpan.Zero);
            return Math.Abs((started - r.ProcessStartUtc.Value).TotalSeconds) < 2.0;
        }
        catch (ArgumentException) { return false; }        // no such process
        catch (InvalidOperationException) { return false; }
        catch (Exception) { return true; }                  // cannot tell (access denied) — leave it alone
    }

    // ---------------------------------------------------------------- compaction --

    /// <summary>Fold the oldest generation of history into per-compatKey aggregates when the file
    /// grows past <see cref="CompactAtLines"/>. Useful aggregates and provenance survive; raw
    /// detail moves to history.&lt;n&gt;.jsonl. Returns the number of lines folded, or 0.</summary>
    public static int Compact(DateTimeOffset now, int? keepLines = null)
    {
        var rows = ReadHistory(out _, out var failure);
        if (failure is not null) return 0;
        var keep = keepLines ?? CompactAtLines / 2;
        if (rows.Count < CompactAtLines) return 0;

        var fold = rows.GetRange(0, rows.Count - keep);
        var tail = rows.GetRange(rows.Count - keep, keep);

        var gen = 1;
        while (File.Exists(Path.Combine(RunPaths.StoreDir, $"history.{gen}.jsonl"))) gen++;
        var archive = Path.Combine(RunPaths.StoreDir, $"history.{gen}.jsonl");
        foreach (var r in fold) AppendLine(archive, JsonSerializer.Serialize(r, RunContract.Json));

        var aggregates = new List<RunRecord>();
        foreach (var g in fold.GroupBy(r => (r.CompatKey, r.Op, r.Mode)))
        {
            var done = g.Where(r => r.Status == RunStatus.Completed).Select(r => r.ActiveSeconds).OrderBy(x => x).ToList();
            var agg = new RunRecord
            {
                RunId = $"aggregate-{g.Key.CompatKey}-gen{gen}",
                Op = g.Key.Op, Mode = g.Key.Mode, CompatKey = g.Key.CompatKey,
                Status = RunStatus.Completed, Outcome = RunOutcome.Unknown,
                StartedUtc = g.Min(r => r.StartedUtc), EndedUtc = g.Max(r => r.EndedUtc ?? r.StartedUtc),
                ToolVersion = g.Last().ToolVersion, AlgoEpoch = g.Last().AlgoEpoch, Host = g.Last().Host,
                Counts = new RunCounts { Processed = g.Sum(r => r.Counts.Processed), Ok = done.Count },
            };
            agg.Notes.Add($"aggregate of {g.Count()} runs folded at compaction generation {gen} on {now:yyyy-MM-dd}: "
                        + (done.Count == 0 ? "no completed samples"
                           : $"activeSeconds min {done[0]:N1} / median {Percentile(done, 0.5):N1} / p90 {Percentile(done, 0.9):N1} / max {done[^1]:N1}"));
            agg.Notes.Add("aggregate");     // the marker readers filter on — an aggregate is provenance, not a training sample
            aggregates.Add(agg);
        }

        var rebuilt = new StringBuilder();
        foreach (var a in aggregates) rebuilt.Append(JsonSerializer.Serialize(a, RunContract.Json)).Append('\n');
        foreach (var r in tail) rebuilt.Append(JsonSerializer.Serialize(r, RunContract.Json)).Append('\n');
        try
        {
            AtomicFile.WriteAllBytes(RunPaths.HistoryPath, Encoding.UTF8.GetBytes(rebuilt.ToString()));
        }
        catch (Exception) { return 0; }
        return fold.Count;
    }

    /// <summary>Linear-interpolated percentile of an already-ascending list. Public because the
    /// CLI's coverage report needs the same median the estimator uses — one definition, not two.</summary>
    public static double Percentile(List<double> sortedAscending, double q)
    {
        if (sortedAscending.Count == 0) return double.NaN;
        if (sortedAscending.Count == 1) return sortedAscending[0];
        var pos = q * (sortedAscending.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * (pos - lo);
    }

    /// <summary>True for a folded aggregate line — provenance, never a training sample.</summary>
    public static bool IsAggregate(RunRecord r) => r.Notes.Contains("aggregate");
}
