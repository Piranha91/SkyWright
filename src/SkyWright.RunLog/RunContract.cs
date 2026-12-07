// Self-contained header: these files are LINKED into probes whose projects do not all
// enable ImplicitUsings or nullable, so the file carries its own context instead of
// inheriting one from whichever project happens to compile it.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json.Serialization;
using System.Text.Json;


namespace SkyWright.RunLog;

// ======================================================================================
//  The run lifecycle / timing contract, schemaVersion 1.
//
//  This file and its siblings in Progress/ are DEPENDENCY-FREE on purpose — BCL only, no
//  Mutagen, no Nifly. Some programs (geometry probes in another repository, for
//  one) do not reference housecarl-core, and dragging Mutagen into them
//  to get a timer would be a poor trade; instead they <Compile Include> these same files.
//  One source, three consumers, no second implementation to drift.
//
//  The prose contract is standards/HOUSECARL_RUN_EVENTS.md. Where this file and that file
//  disagree, the .md is the specification and this is the bug.
// ======================================================================================

/// <summary>The process's fate. Distinct from <see cref="RunOutcome"/>, which is the RESULT's fate:
/// a process can complete cleanly and still have refused to do the work.</summary>
public enum RunStatus
{
    Preparing,
    Queued,
    Running,
    Waiting,
    Cancelling,
    Completed,
    Failed,
    Cancelled,
    /// <summary>Never reached a terminal state — the process died, or was killed. Written by the
    /// crash/exit path and by the store's repair step. NEVER counted as a completed sample.</summary>
    Interrupted,
}

/// <summary>The result's fate. A refusal is first-class: it is neither a success nor a crash, and
/// collapsing it into either is how "12/12 processed" turns into a false "12/12 passed".</summary>
public enum RunOutcome { Unknown, Ok, Refused, Error, Partial }

/// <summary>How this operation knows its own progress. Declared per entry point in
/// standards/housecarl-run-coverage.json and checked by the run-coverage guard.</summary>
public enum StageSource
{
    /// <summary>Not instrumented. Allowed only with a manifest exemption and a reason.</summary>
    Unknown,
    /// <summary>One indivisible short step; lifecycle only, by design.</summary>
    SingleStage,
    /// <summary>Real processed/total counters from inside the work.</summary>
    Counted,
    /// <summary>An external process whose internals we cannot see. Reports its own stage and
    /// elapsed time and says plainly that internal progress is unavailable.</summary>
    ExternalOpaque,
}

/// <summary>When a workload feature became knowable. The estimator may use ONLY
/// <see cref="Preflight"/> features to make a preflight prediction — that is what stops it being
/// trained on counts that exist only after the job is over.</summary>
public enum FeatureAt { Preflight, Discovered, Final }

/// <summary>One workload feature: a size with a unit and a provenance.</summary>
public sealed class RunFeature
{
    public double Value { get; set; }
    public string Unit { get; set; } = "items";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FeatureAt At { get; set; } = FeatureAt.Preflight;
}

/// <summary>Processed work and result tallies. <see cref="Total"/> null means UNKNOWN — never 0,
/// never invented, and never derived from elapsed time.</summary>
public sealed class RunCounts
{
    public long Processed { get; set; }
    public long? Total { get; set; }
    public long Ok { get; set; }
    public long Skipped { get; set; }
    public long Inconclusive { get; set; }
    public long Failed { get; set; }
    public long Retries { get; set; }

    /// <summary>Weight-aware fraction of MEASURED PROCESSING, or null when the total is unknown.
    /// Never a success rate and never a compatibility verdict.</summary>
    public double? Fraction => Total is > 0 ? Math.Clamp((double)Processed / Total.Value, 0, 1) : null;

    public RunCounts Clone() => (RunCounts)MemberwiseClone();
}

/// <summary>A named phase with its own counters and its own share of the work.</summary>
public sealed class RunStage
{
    public string Id { get; set; } = "";
    public string? Title { get; set; }
    public int Index { get; set; }
    public int? Count { get; set; }
    /// <summary>Relative share of the run's work. Stages are NOT assumed equal: a run's percentage
    /// is weight-aware, so "stage 4 of 7" never implies 57 %.</summary>
    public double Weight { get; set; } = 1.0;
    public long Processed { get; set; }
    public long? Total { get; set; }
    public string Unit { get; set; } = "items";
    public string? Revision { get; set; }
    /// <summary>What the stage is doing now, in the program's own words (a sweep's "measuring with the mod (1 of 3)"),
    /// and whose work it is (<see cref="StepFor"/>, the probe), so a reader names the run without restating the program's
    /// order. Null when the program does not say.</summary>
    public string? Step { get; set; }
    public string? StepFor { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public double WallSeconds { get; set; }
}

/// <summary>An estimate and everything needed to judge how much to trust it.</summary>
public sealed class RunEstimate
{
    /// <summary>Null means NO NUMBER — the honest answer while learning, or when the estimator
    /// declines. Nullable rather than NaN on purpose: System.Text.Json refuses to write NaN, which
    /// once took a whole history line down silently, and null reads back as "no number" in Python
    /// and PowerShell without either of them needing a special case.</summary>
    public double? Seconds { get; set; }
    public double? LowSeconds { get; set; }
    public double? HighSeconds { get; set; }
    /// <summary>learning | reference | provisional | median | fitted | manual | declined</summary>
    public string Basis { get; set; } = "learning";
    public int Samples { get; set; }
    public bool Extrapolated { get; set; }
    public DateTimeOffset MadeUtc { get; set; }
    /// <summary>Plain-language caveats: weak comparability, an unknown cache state, a mode
    /// mismatch. Shown to the user with the number, never dropped to make it look tidier.</summary>
    public List<string> Limitations { get; set; } = new();
    /// <summary>Why the estimate changed, when it was revised.</summary>
    public string? Revision { get; set; }

    /// <summary>An estimate with no number: the honest answer at zero samples, or when the
    /// estimator declines to extrapolate.</summary>
    public static RunEstimate None(string basis, string why, DateTimeOffset now) => new()
    {
        Seconds = null, LowSeconds = null, HighSeconds = null,
        Basis = basis, Samples = 0, MadeUtc = now, Limitations = { why },
    };

    [JsonIgnore]
    public bool HasNumber => Seconds is { } s && double.IsFinite(s) && s >= 0;
}

/// <summary>Prediction accuracy, computed once the run has finished. Never overwrites
/// <see cref="RunRecord.Prediction"/>; the preflight number is kept for audit.</summary>
public sealed class PredictionError
{
    public double AbsoluteSeconds { get; set; }
    /// <summary>Null when the prediction was zero — a relative error against zero has no meaning,
    /// and NaN is a value the JSON writer refuses.</summary>
    public double? Relative { get; set; }
    public bool WithinRange { get; set; }
}

/// <summary>The machine/runtime class a run happened on. <see cref="Machine"/> is a LOCAL OPAQUE
/// id (a salted hash of the machine name), never the hostname itself.</summary>
public sealed class RunHost
{
    public string Machine { get; set; } = "";
    public string Os { get; set; } = "";
    public int Cores { get; set; }
    public string? Runtime { get; set; }
}

/// <summary>One attempt of one operation. This is both the live snapshot (active/&lt;runId&gt;.json)
/// and the durable history line (history.jsonl).</summary>
public sealed class RunRecord
{
    public int SchemaVersion { get; set; } = RunContract.SchemaVersion;
    public string RunId { get; set; } = "";
    public string? ParentRunId { get; set; }
    public string? SessionId { get; set; }
    public string? LogicalId { get; set; }
    public int Attempt { get; set; } = 1;

    public string Op { get; set; } = "";
    public string? Mode { get; set; }
    public string ToolVersion { get; set; } = "0.0.0-dev";
    public int AlgoEpoch { get; set; } = 1;
    public string CompatKey { get; set; } = "";
    public RunHost Host { get; set; } = new();
    /// <summary>Declared axes that change the work. A value of null means UNKNOWN and is recorded
    /// as unknown — cache state and machine state are never guessed.</summary>
    public Dictionary<string, object?> Resources { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RunStatus Status { get; set; } = RunStatus.Preparing;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RunOutcome Outcome { get; set; } = RunOutcome.Unknown;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StageSource StageSource { get; set; } = StageSource.SingleStage;
    public int? ExitCode { get; set; }
    public string? Error { get; set; }
    /// <summary>What stopped a cancelled attempt from outside its own work: "deadline", "containment"
    /// or "exception". Null (and omitted) for an attempt nothing stopped.</summary>
    public string? StoppedBy { get; set; }
    /// <summary>Whether the stopped process tree was confirmed gone.</summary>
    public bool? TreeStopped { get; set; }
    /// <summary>The launched process's own exit code when it had exited before its tree was stopped.</summary>
    public int? LaunchedExitCode { get; set; }

    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public double WallSeconds { get; set; }
    public double QueuedSeconds { get; set; }
    public double WaitSeconds { get; set; }
    /// <summary>Wall minus queued minus explicit waits. Ordinary compute, I/O and external work all
    /// count as active; only a declared pause is subtracted.</summary>
    public double ActiveSeconds { get; set; }

    public RunCounts Counts { get; set; } = new();
    public Dictionary<string, RunFeature> Features { get; set; } = new();
    public List<RunStage> Stages { get; set; } = new();
    public string? Stage { get; set; }
    public List<string> Artifacts { get; set; } = new();
    public List<string> Notes { get; set; } = new();

    /// <summary>The writing process, so the repair step can tell "still running" from "died".
    /// The start time is part of the identity: a pid alone is reused by the OS, and reading a
    /// recycled pid as "still alive" would leave a dead run looking healthy forever.</summary>
    public int Pid { get; set; }
    public DateTimeOffset? ProcessStartUtc { get; set; }

    public DateTimeOffset? LastProgressUtc { get; set; }
    public DateTimeOffset? LastLivenessUtc { get; set; }
    /// <summary>Consecutive finished attempts of this logical job whose <c>Counts.Ok</c> stayed 0.
    /// The tick surfaces it so a block producing nothing is stopped deliberately rather than
    /// left to run — Piranha's standing review rule, made mechanical.</summary>
    public int ZeroWorkStreak { get; set; }

    /// <summary>The PREFLIGHT estimate. Written once, at start, and never overwritten.</summary>
    public RunEstimate? Prediction { get; set; }
    /// <summary>The current revised remaining-time estimate. Rewritten as evidence arrives.</summary>
    public RunEstimate? Remaining { get; set; }
    public PredictionError? PredictionError { get; set; }

    /// <summary>Set when the history store could not be written. The result stream is unaffected;
    /// this is how a degraded store stays visible instead of silently dropping history.</summary>
    public bool RunlogDegraded { get; set; }
    public string? DegradedReason { get; set; }

    /// <summary>True once a terminal state has been recorded.</summary>
    [JsonIgnore]
    public bool IsTerminal => Status is RunStatus.Completed or RunStatus.Failed
                                       or RunStatus.Cancelled or RunStatus.Interrupted;

    /// <summary>Weight-aware measured-processing fraction across stages, or the run-level count
    /// fraction when there are no stages. Null when any live stage's total is unknown — an unknown
    /// total produces no percentage rather than a comfortable-looking one.</summary>
    [JsonIgnore]
    public double? Fraction
    {
        get
        {
            if (Stages.Count == 0) return Counts.Fraction;
            double totalWeight = 0, done = 0;
            foreach (var s in Stages)
            {
                var w = s.Weight <= 0 ? 1.0 : s.Weight;
                totalWeight += w;
                if (s.Total is > 0) done += w * Math.Clamp((double)s.Processed / s.Total.Value, 0, 1);
                else if (s.Index < Stages.Count - 1) done += w;      // a finished earlier stage counts whole
                else return null;                                    // the live stage's total is unknown
            }
            return totalWeight > 0 ? Math.Clamp(done / totalWeight, 0, 1) : null;
        }
    }
}

/// <summary>One line of the event stream.</summary>
public sealed class RunEvent
{
    public int SchemaVersion { get; set; } = RunContract.SchemaVersion;
    public string RunId { get; set; } = "";
    public long Seq { get; set; }
    public DateTimeOffset T { get; set; }
    /// <summary>start | stage | progress | liveness | note | pause | resume | estimate | end</summary>
    public string Kind { get; set; } = "note";
    public string? Stage { get; set; }
    public long? Processed { get; set; }
    public long? Total { get; set; }
    public string? Message { get; set; }
    public double? WallSeconds { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RunStatus? Status { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RunOutcome? Outcome { get; set; }
    public RunEstimate? Estimate { get; set; }
}

/// <summary>Version, shared JSON options, and the one place the comparability key is computed.</summary>
public static class RunContract
{
    public const int SchemaVersion = 1;

    /// <summary>Default throttle for intermediate progress persistence (contract §6).</summary>
    public static readonly TimeSpan ProgressThrottle = TimeSpan.FromSeconds(1);
    /// <summary>Maximum gap between liveness publications during an active long run (contract §6).</summary>
    public static readonly TimeSpan LivenessInterval = TimeSpan.FromSeconds(30);
    /// <summary>A history line is at most this long: a larger record is slimmed (RunStore.Slim) and refused only if it
    /// still does not fit, so a partial line can never split an append. 16 KiB: the shared store's p99 line was 9.7 KB
    /// (2026-11-30), and 0.4 % of lines were longer, nearly all a viewprobe's repeated arguments.</summary>
    public const int MaxHistoryLineBytes = 16 * 1024;
    /// <summary>An event line longer than this is refused (events are one writer's own file, and never kept long).</summary>
    public const int MaxEventLineBytes = 64 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions JsonIndented = new(Json) { WriteIndented = true };

    /// <summary>The comparability key: runs are pooled for estimation ONLY when this matches.
    /// Composed from the operation, its mode, the algorithm epoch, the machine class, concurrency
    /// and storage. Cold-vs-warm cache is deliberately NOT in the key — a cold run is the same job
    /// done once, so the estimator conditions on it as a feature instead of splitting the corpus.</summary>
    public static string ComputeCompatKey(string op, string? mode, int algoEpoch, RunHost host,
                                          IReadOnlyDictionary<string, object?>? resources)
    {
        object? Res(string k) => resources is not null && resources.TryGetValue(k, out var v) ? v : null;
        var raw = string.Join('|',
            op, mode ?? "", algoEpoch.ToString(), host.Machine, host.Os, host.Cores.ToString(),
            Res("concurrency")?.ToString() ?? "", Res("storage")?.ToString() ?? "");
        return Hashes.Short(raw, 12);
    }
}

/// <summary>Small hashing helpers. Local so Progress/ stays BCL-only and linkable.</summary>
internal static class Hashes
{
    public static string Short(string input, int hexChars)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..Math.Min(hexChars, 64)].ToLowerInvariant();
    }
}
