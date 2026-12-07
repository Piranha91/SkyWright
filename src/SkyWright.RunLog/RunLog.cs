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


namespace SkyWright.RunLog;

/// <summary>The clock a run measures itself with. Two readings, never conflated: <see cref="UtcNow"/>
/// correlates with logs and other machines; <see cref="MonotonicSeconds"/> measures duration and is
/// immune to a clock change. A test swaps in <see cref="FakeRunClock"/> so timing behaviour can be
/// proven in milliseconds instead of by sleeping for hours.</summary>
public interface IRunClock
{
    DateTimeOffset UtcNow { get; }
    double MonotonicSeconds { get; }
}

public sealed class SystemRunClock : IRunClock
{
    public static readonly SystemRunClock Instance = new();
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public double MonotonicSeconds => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
}

/// <summary>A clock a test drives by hand. Both readings advance together unless a test deliberately
/// desynchronises them (which is how the wall-clock-change case is proven).</summary>
public sealed class FakeRunClock : IRunClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public double MonotonicSeconds { get; set; }

    public void Advance(double seconds)
    {
        MonotonicSeconds += seconds;
        UtcNow = UtcNow.AddSeconds(seconds);
    }

    /// <summary>Move the wall clock without moving the monotonic clock — a user changing the system
    /// time, or a DST step. Durations must not notice.</summary>
    public void SkewWallClock(double seconds) => UtcNow = UtcNow.AddSeconds(seconds);
}

/// <summary>Options for one run. Everything is optional; the defaults are the honest answers.</summary>
public sealed class RunOptions
{
    public string? Mode { get; set; }
    public string? ParentRunId { get; set; }
    public string? SessionId { get; set; }
    public string? LogicalId { get; set; }
    public int Attempt { get; set; } = 1;
    public string? ToolVersion { get; set; }
    public int AlgoEpoch { get; set; } = 1;
    public StageSource StageSource { get; set; } = StageSource.SingleStage;
    /// <summary>Declared axes that change the work. A null VALUE means unknown and is stored as
    /// unknown — cache and machine state are never guessed.</summary>
    public Dictionary<string, object?> Resources { get; set; } = new();
    /// <summary>Publish a liveness heartbeat while the run is active. On for process-level runs, so
    /// a probe blocked inside a long call still says it is alive.</summary>
    public bool Heartbeat { get; set; }
    /// <summary>Ask the estimator for a preflight prediction at start. Off for a run whose features
    /// are not known until later; the run can call <see cref="Run.Predict"/> once they are. Made only when the store was chosen
    /// (a run-log folder, a data folder or a test override): a run started bare, into the per-user store, predicts nothing
    /// at start, since nothing shows that number and reading for it is the cost of every bare start.</summary>
    public bool PredictAtStart { get; set; } = true;
    /// <summary>Do not attach this run to the process's own run: it is recorded with no parent unless
    /// <see cref="ParentRunId"/> names one.</summary>
    public bool Detached { get; set; }
}

/// <summary>
/// The caller-facing API. One call opens a run; everything else is optional detail.
///
///     using var run = RunLog.BeginProcess("stateprobe", args);      // a whole process
///     using var job = RunLog.Begin("render", new RunOptions { … }); // one operation inside one
///
/// <b>ProcessExit is the authority for a process-level run's terminal state, not Dispose.</b>
/// Measured on this runtime 2026-09-06 (evidence in the Q31 run directory): a `using var` disposes
/// BEFORE a top-level `return N` takes effect, so Dispose reads Environment.ExitCode as 0 and would
/// record a refusal as a success. ProcessExit sees the real code. Dispose therefore only flushes
/// and marks that the body finished; the terminal record is written at process exit, and
/// UnhandledException covers the throw path ProcessExit does not reliably reach.
/// </summary>
public static class RunLog
{
    /// <summary>Swap for a <see cref="FakeRunClock"/> in tests. Process-wide by design: a probe has
    /// one clock, and a per-run clock would let two runs in one process disagree about now.</summary>
    public static IRunClock Clock { get; set; } = SystemRunClock.Instance;

    /// <summary>Set false to make every Begin return a no-op run. For a caller that must not touch
    /// the store at all; the API shape is unchanged so nothing needs an `if` around it.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Where a degradation notice goes — stderr by default, which is the independent
    /// status channel on every transport SkyWright uses (stdout is protocol or result data).</summary>
    public static Action<string> DegradeSink { get; set; } = msg => Console.Error.WriteLine(msg);

    static readonly HashSet<string> _said = new();

    /// <summary>Say a notice about the store once per process, on the degradation sink, without marking any run degraded.</summary>
    internal static void SayOnce(string sentence)
    {
        lock (_said) if (!_said.Add(sentence)) return;
        try { DegradeSink("[SkyWright run log] " + sentence); } catch { /* the sink itself failing must not matter */ }
    }

    /// <summary>Tests: say every notice again.</summary>
    internal static void ResetNotices() { lock (_said) _said.Clear(); }

    /// <summary>The run this process is, when it opened one. Lets a library helper attach a child
    /// without every call site threading the parent through.</summary>
    public static Run? Current { get; private set; }

    /// <summary>Open a run for the WHOLE process: installs the exit and unhandled-exception hooks,
    /// records the command shape, and turns the heartbeat on.</summary>
    public static Run BeginProcess(string op, string[]? args = null, RunOptions? options = null)
    {
        options ??= new RunOptions();
        options.Heartbeat = true;
        var run = Begin(op, options);
        run.RecordArgumentShape(args);
        run.InstallProcessHooks();
        Current = run;
        return run;
    }

    /// <summary>Open a run for one operation.</summary>
    public static Run Begin(string op, RunOptions? options = null)
    {
        options ??= new RunOptions();
        if (!Enabled) return Run.Disabled(op, options, Clock);
        return new Run(op, options, Clock);
    }
}

/// <summary>One attempt. Thread-safe: a heartbeat timer and the worker both touch it.</summary>
public sealed class Run : IDisposable
{
    readonly object _gate = new();
    readonly IRunClock _clock;
    readonly bool _disabled;
    readonly double _startMonotonic;
    long _seq;
    double _lastPersistedProgress = double.NegativeInfinity;
    double _pauseStartedMonotonic = double.NaN;
    double _stageStartedMonotonic;
    Timer? _heartbeat;
    bool _bodyFinished;
    bool _hooksInstalled;
    string[]? _redactedArgs;

    public RunRecord Record { get; }
    public string RunId => Record.RunId;

    internal Run(string op, RunOptions o, IRunClock clock, bool disabled = false)
    {
        _clock = clock;
        _disabled = disabled;
        _startMonotonic = clock.MonotonicSeconds;
        _stageStartedMonotonic = _startMonotonic;

        var now = clock.UtcNow;
        Record = new RunRecord
        {
            RunId = RunPaths.NewRunId(op, now),
            Op = op,
            Mode = o.Mode,
            ParentRunId = o.ParentRunId ?? (o.Detached ? null : RunLog.Current?.RunId),
            SessionId = o.SessionId ?? RunPaths.SessionId,
            LogicalId = o.LogicalId,
            Attempt = o.Attempt,
            ToolVersion = o.ToolVersion ?? DefaultToolVersion(),
            AlgoEpoch = o.AlgoEpoch,
            StageSource = o.StageSource,
            Resources = o.Resources,
            Host = RunPaths.Host,
            Status = RunStatus.Running,
            StartedUtc = now,
            Pid = Environment.ProcessId,
            ProcessStartUtc = ProcessStart(),
            LastLivenessUtc = now,
        };
        Record.CompatKey = RunContract.ComputeCompatKey(op, o.Mode, o.AlgoEpoch, Record.Host, o.Resources);

        if (_disabled) return;

        var storeFail = RunPaths.EnsureStore();
        if (storeFail is not null) Degrade(storeFail);
        else foreach (var notice in RunPaths.Notices) RunLog.SayOnce(notice);

        Emit("start", status: RunStatus.Running);
        Persist();
        if (o.PredictAtStart && RunPaths.IsSelectedStore) Predict();   // a bare start (the per-user store) makes no automatic prediction
        if (o.Heartbeat) StartHeartbeat();
    }

    internal static Run Disabled(string op, RunOptions o, IRunClock clock) => new(op, o, clock, disabled: true);

    // ------------------------------------------------------------------ features --

    /// <summary>Declare a workload feature. <paramref name="at"/> records WHEN it became knowable,
    /// which is what keeps a preflight estimate from being trained on counts that only exist after
    /// the job is over.</summary>
    public Run Feature(string name, double value, string unit = "items", FeatureAt at = FeatureAt.Preflight)
    {
        lock (_gate) Record.Features[name] = new RunFeature { Value = value, Unit = unit, At = at };
        return this;
    }

    /// <summary>Declare an input path as an OPAQUE id — history can tell one load order from
    /// another without the store carrying anyone's drive layout.</summary>
    public Run Input(string key, string? path)
    {
        lock (_gate) Record.Resources[key] = RunPaths.OpaqueId(path);
        return this;
    }

    /// <summary>Declare a resource axis. A null value is stored as unknown, not dropped.</summary>
    public Run Resource(string key, object? value)
    {
        lock (_gate) Record.Resources[key] = value;
        return this;
    }

    // -------------------------------------------------------------------- stages --

    /// <summary>Enter a stage. <paramref name="total"/> null is an explicitly UNKNOWN total.
    /// <paramref name="weight"/> is this stage's share of the work — stages are not assumed equal.</summary>
    public Run Stage(string id, string? title = null, long? total = null, string unit = "items",
                     double weight = 1.0, int? stageCount = null)
    {
        lock (_gate)
        {
            CloseStage();
            var s = new RunStage
            {
                Id = id, Title = title, Index = Record.Stages.Count, Count = stageCount,
                Weight = weight <= 0 ? 1.0 : weight, Total = total, Unit = unit,
                StartedUtc = _clock.UtcNow,
            };
            Record.Stages.Add(s);
            Record.Stage = id;
            _stageStartedMonotonic = _clock.MonotonicSeconds;
            Record.LastProgressUtc = _clock.UtcNow;
        }
        Emit("stage", stage: id, total: total, message: title);
        Persist();                                   // lifecycle and stage events are never throttled
        return this;
    }

    void CloseStage()
    {
        if (Record.Stages.Count == 0) return;
        var s = Record.Stages[^1];
        s.WallSeconds = _clock.MonotonicSeconds - _stageStartedMonotonic;
    }

    /// <summary>Revise the current stage's total, with a stated reason. Discovering more work is
    /// allowed; silently exceeding 100 % or freezing at 99 % is not.</summary>
    public Run ReviseTotal(long? total, string reason)
    {
        lock (_gate)
        {
            if (Record.Stages.Count == 0) Stage("work", total: total);
            var s = Record.Stages[^1];
            s.Total = total;
            s.Revision = reason;
        }
        Emit("progress", stage: Record.Stage, total: total, message: "revised: " + reason);
        Persist();
        return this;
    }

    // ------------------------------------------------------------------ progress --

    /// <summary>Advance measured processing by <paramref name="delta"/> units. Persistence is
    /// throttled (contract §6); the in-memory counters are exact regardless.</summary>
    public Run Advance(long delta = 1) => Progress(null, delta);

    /// <summary>Set measured processing to <paramref name="processed"/> units.</summary>
    public Run Progress(long processed) => Progress(processed, null);

    Run Progress(long? processed, long? delta)
    {
        bool persist;
        lock (_gate)
        {
            if (Record.Stages.Count == 0) Stage("work");
            var s = Record.Stages[^1];
            if (processed is { } p) s.Processed = p; else s.Processed += delta ?? 1;
            Record.Counts.Processed = Record.Stages.Sum(x => x.Processed);
            Record.LastProgressUtc = _clock.UtcNow;         // REAL work advanced
            Record.LastLivenessUtc = Record.LastProgressUtc;
            var now = _clock.MonotonicSeconds;
            persist = now - _lastPersistedProgress >= RunContract.ProgressThrottle.TotalSeconds;
            if (persist) _lastPersistedProgress = now;
        }
        if (persist)
        {
            var s = Record.Stages[^1];
            Emit("progress", stage: s.Id, processed: s.Processed, total: s.Total);
            ReviseRemaining();
            Persist();
        }
        return this;
    }

    /// <summary>Result tallies. Kept apart from <see cref="Progress(long)"/> on purpose: processed
    /// work and successful work are different questions, and "12/12 processed; 3 inconclusive" must
    /// stay distinguishable from twelve passes.</summary>
    public Run Tally(long ok = 0, long skipped = 0, long inconclusive = 0, long failed = 0, long retries = 0)
    {
        lock (_gate)
        {
            Record.Counts.Ok += ok;
            Record.Counts.Skipped += skipped;
            Record.Counts.Inconclusive += inconclusive;
            Record.Counts.Failed += failed;
            Record.Counts.Retries += retries;
        }
        return this;
    }

    public Run Artifact(string path)
    {
        lock (_gate) if (!Record.Artifacts.Contains(path)) Record.Artifacts.Add(path);
        return this;
    }

    /// <summary>Name the unit of work the current stage starts now (<see cref="RunStage.Step"/>), for
    /// <paramref name="forWhom"/>; it stays until the next step or stage.</summary>
    public Run Step(string? forWhom, string words)
    {
        lock (_gate)
        {
            if (Record.IsTerminal) return this;
            if (Record.Stages.Count == 0) Stage("work");
            var s = Record.Stages[^1];
            s.Step = words; s.StepFor = forWhom;
        }
        Persist();
        return this;
    }

    public Run Note(string text)
    {
        lock (_gate) Record.Notes.Add(text);
        Emit("note", message: text);
        return this;
    }

    // ------------------------------------------------------------ pause / resume --

    /// <summary>An explicit pause — a consent gate, a user prompt, a deliberate settle. Counted as
    /// wait, never as active. Total wall time still includes it, so a pause never disappears from
    /// what the user experienced.</summary>
    public Run Pause(string reason)
    {
        lock (_gate)
        {
            if (!double.IsNaN(_pauseStartedMonotonic)) return this;
            _pauseStartedMonotonic = _clock.MonotonicSeconds;
            Record.Status = RunStatus.Waiting;
        }
        Emit("pause", message: reason, status: RunStatus.Waiting);
        Persist();
        return this;
    }

    public Run Resume()
    {
        lock (_gate)
        {
            if (double.IsNaN(_pauseStartedMonotonic)) return this;
            Record.WaitSeconds += _clock.MonotonicSeconds - _pauseStartedMonotonic;
            _pauseStartedMonotonic = double.NaN;
            Record.Status = RunStatus.Running;
        }
        Emit("resume", status: RunStatus.Running);
        Persist();
        return this;
    }

    /// <summary>Time spent queued before work began. Recorded once, by a runner that queues.</summary>
    public Run Queued(double seconds)
    {
        lock (_gate) Record.QueuedSeconds = Math.Max(0, seconds);
        return this;
    }

    // ------------------------------------------------------------------ liveness --

    /// <summary>Say the run is alive. <b>Never</b> touches processed work and <b>never</b> refreshes
    /// LastProgressUtc — that separation is the whole value of the pair: a run can be alive and
    /// doing nothing, and the reader has to be able to see it.</summary>
    public Run Liveness(string? note = null)
    {
        lock (_gate)
        {
            // A timer callback can have observed non-terminal state before waiting for this gate.
            // Recheck here so it cannot mutate, emit, or recreate active state after Finish.
            if (Record.IsTerminal) return this;
            Record.LastLivenessUtc = _clock.UtcNow;
            Emit("liveness", message: note);
            Persist();
        }
        return this;
    }

    void StartHeartbeat()
    {
        if (_disabled) return;
        var period = RunContract.LivenessInterval;
        _heartbeat = new Timer(_ =>
        {
            try { if (!Record.IsTerminal) Liveness(); } catch { /* a heartbeat must never take the run down */ }
        }, null, period, period);
    }

    // ------------------------------------------------------------------ estimates --

    /// <summary>Ask the estimator for a preflight prediction from the features declared so far.
    /// Written once — <see cref="RunRecord.Prediction"/> is never overwritten, so the preflight
    /// number survives for audit no matter how the run turns out.</summary>
    public Run Predict()
    {
        if (_disabled) return this;
        try
        {
            var est = Estimator.Predict(Record, _clock.UtcNow);
            lock (_gate)
            {
                Record.Prediction ??= est;
                Record.Remaining = est;
            }
            Emit("estimate", message: est.Basis, estimate: est);
            Persist();
        }
        catch (Exception ex) { Degrade($"estimator: {ex.GetType().Name}: {ex.Message}"); }
        return this;
    }

    void ReviseRemaining()
    {
        try
        {
            var est = Estimator.Remaining(Record, ElapsedActive(), _clock.UtcNow);
            lock (_gate) Record.Remaining = est;
        }
        catch (Exception) { /* an estimate is never worth failing real work over */ }
    }

    // ------------------------------------------------------------------ terminal --

    public void Complete(RunOutcome outcome = RunOutcome.Ok, int exitCode = 0, string? error = null)
        => Finish(outcome == RunOutcome.Error ? RunStatus.Failed : RunStatus.Completed, outcome, exitCode, error);

    public void Refuse(string reason, int exitCode = 2)
        => Finish(RunStatus.Completed, RunOutcome.Refused, exitCode, reason);

    public void Fail(string error, int exitCode = 1)
        => Finish(RunStatus.Failed, RunOutcome.Error, exitCode, error);

    public void Cancel(string? reason = null)
        => Finish(RunStatus.Cancelled, RunOutcome.Unknown, null, reason);

    /// <summary>The caller's deadline stopped this attempt's process tree: cancelled, never completed.
    /// <paramref name="launchedExitCode"/> is the launched process's own code when it had exited by itself.</summary>
    public void StopAtDeadline(string reason, int? launchedExitCode = null, bool? treeStopped = null)
    {
        lock (_gate)
        {
            Record.StoppedBy = "deadline";
            Record.TreeStopped = treeStopped;
            Record.LaunchedExitCode = launchedExitCode;
        }
        Finish(RunStatus.Cancelled, RunOutcome.Unknown, null, "deadline-exceeded: " + reason);
    }

    /// <summary>The launched process could not be contained, so it was ended before it ran.</summary>
    public void StopUncontained(string reason, bool? treeStopped = null)
    {
        lock (_gate)
        {
            Record.StoppedBy = "containment";
            Record.TreeStopped = treeStopped;
            Record.LaunchedExitCode = null;
        }
        Finish(RunStatus.Cancelled, RunOutcome.Unknown, null, "containment-failed: " + reason);
    }

    void Finish(RunStatus status, RunOutcome outcome, int? exitCode, string? error)
    {
        if (_disabled) return;
        lock (_gate)
        {
            if (Record.IsTerminal) return;               // first terminal wins; a later one is a no-op
            Resume();                                     // an open pause is closed, not silently lost
            CloseStage();
            Record.Status = status;
            Record.Outcome = outcome;
            Record.ExitCode = exitCode;
            if (error is not null) Record.Error = Flatten(error);
            Record.EndedUtc = _clock.UtcNow;
            Record.WallSeconds = _clock.MonotonicSeconds - _startMonotonic;
            Record.ActiveSeconds = Math.Max(0, Record.WallSeconds - Record.QueuedSeconds - Record.WaitSeconds);
            Record.Remaining = null;                      // finished: there is no remaining time to claim
            if (Record.Prediction is { } p && p.HasNumber && status == RunStatus.Completed)
                Record.PredictionError = new PredictionError
                {
                    AbsoluteSeconds = Math.Abs(Record.ActiveSeconds - p.Seconds!.Value),
                    Relative = p.Seconds > 0 ? Math.Abs(Record.ActiveSeconds - p.Seconds!.Value) / p.Seconds!.Value : null,
                    WithinRange = Record.ActiveSeconds >= (p.LowSeconds ?? p.Seconds!.Value)
                               && Record.ActiveSeconds <= (p.HighSeconds ?? p.Seconds!.Value),
                };
        }
        try { _heartbeat?.Dispose(); } catch { /* ignore */ }
        _heartbeat = null;
        Emit("end", status: status, outcome: outcome, message: error);
        var fail = RunStore.WriteHistory(Record);
        if (fail is not null) Degrade(fail);
    }

    /// <summary>Elapsed ACTIVE time so far — wall minus queue minus any open or closed pause.</summary>
    public double ElapsedActive()
    {
        lock (_gate)
        {
            var wall = _clock.MonotonicSeconds - _startMonotonic;
            var wait = Record.WaitSeconds + (double.IsNaN(_pauseStartedMonotonic) ? 0 : _clock.MonotonicSeconds - _pauseStartedMonotonic);
            return Math.Max(0, wall - Record.QueuedSeconds - wait);
        }
    }

    public double ElapsedWall() => _clock.MonotonicSeconds - _startMonotonic;

    // -------------------------------------------------------------------- children --

    /// <summary>A child run of this one — a sweep's probe, a build's dotnet step. The parent link is
    /// what lets the session view take the critical path instead of summing overlapping children.</summary>
    public Run Child(string op, RunOptions? options = null)
    {
        options ??= new RunOptions();
        options.ParentRunId = RunId;
        options.SessionId ??= Record.SessionId;
        return RunLog.Begin(op, options);
    }

    // -------------------------------------------------------------------- plumbing --

    internal void RecordArgumentShape(string[]? args)
    {
        if (args is null) return;
        _redactedArgs = Redact(args);
        lock (_gate)
        {
            Record.Resources["argc"] = args.Length;
            Record.Resources["args"] = string.Join(' ', _redactedArgs.Length <= MaxArgTokens
                ? _redactedArgs
                : _redactedArgs.Take(MaxArgTokens).Append($"(+{_redactedArgs.Length - MaxArgTokens} more)"));
            if (Record.Mode is null && args.Length > 0 && IsVerb(args[0])) Record.Mode = args[0];
        }
        lock (_gate)
            Record.CompatKey = RunContract.ComputeCompatKey(Record.Op, Record.Mode, Record.AlgoEpoch, Record.Host, Record.Resources);
    }

    /// <summary>Argument SHAPE, not values: flags survive, the value after a flag becomes a
    /// placeholder. The store records what kind of call this was without carrying a person's
    /// drive layout, plugin names or credentials.</summary>
    internal static string[] Redact(string[] args)
    {
        var outp = new string[args.Length];
        var expectValue = false;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith('-')) { outp[i] = a; expectValue = true; continue; }
            outp[i] = expectValue || i > 0 || !IsVerb(a) ? "<v>" : a;   // a leading verb is kept; every value, and a leading path, is not
            expectValue = false;
        }
        return outp;
    }

    /// <summary>The argument shape keeps this many tokens and says how many more there were.</summary>
    internal const int MaxArgTokens = 64;

    /// <summary>A first argument is a mode only when it is a verb (lower-case letters, digits and hyphens, at most 32):
    /// a path or a value there would make every run its own comparable key and carry the path into the store.</summary>
    internal static bool IsVerb(string a)
    {
        if (a.Length is 0 or > 32 || a[0] is < 'a' or > 'z') return false;
        foreach (var c in a) if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
        return true;
    }

    internal void InstallProcessHooks()
    {
        if (_disabled || _hooksInstalled) return;
        _hooksInstalled = true;

        // ProcessExit is the AUTHORITY (see the class comment): it is the only place that can read
        // the exit code a top-level `return N` produced.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                if (Record.IsTerminal) return;
                var code = Environment.ExitCode;
                if (code == 0) Complete(RunOutcome.Ok, 0);
                else if (!_bodyFinished) Finish(RunStatus.Interrupted, RunOutcome.Unknown, code, "process exited without finishing its body");
                else Refuse($"exit code {code}", code);     // the body ran to its end and chose a non-zero code
            }
            catch { /* shutdown path — never throw */ }
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                var ex = e.ExceptionObject as Exception;
                Fail($"{ex?.GetType().Name ?? "unhandled"}: {ex?.Message ?? "unhandled exception"}", 1);
            }
            catch { /* ignore */ }
        };
    }

    void Emit(string kind, string? stage = null, long? processed = null, long? total = null,
              string? message = null, RunStatus? status = null, RunOutcome? outcome = null,
              RunEstimate? estimate = null)
    {
        if (_disabled) return;
        var e = new RunEvent
        {
            RunId = RunId, Seq = Interlocked.Increment(ref _seq) - 1, T = _clock.UtcNow, Kind = kind,
            Stage = stage ?? Record.Stage, Processed = processed, Total = total,
            Message = message is null ? null : Flatten(message),
            WallSeconds = Math.Round(ElapsedWall(), 3),
            Status = status, Outcome = outcome, Estimate = estimate,
        };
        var fail = RunStore.WriteEvent(e);
        if (fail is not null) Degrade(fail);
    }

    void Persist()
    {
        if (_disabled) return;
        lock (_gate)
        {
            // Snapshot serialization and its atomic write are one per-run critical section.
            // Finish takes this same gate before establishing terminal state, so it waits for an
            // in-flight persist; a callback arriving afterward cannot recreate active state.
            if (Record.IsTerminal) return;
            Record.WallSeconds = ElapsedWall();
            Record.ActiveSeconds = ElapsedActive();
            var fail = RunStore.WriteSnapshot(Record);
            if (fail is not null) Degrade(fail);
        }
    }

    /// <summary>A store failure is REPORTED and carried on the record, never thrown into the
    /// caller's work and never silently swallowed. Reported once per run: a broken store must be
    /// visible, and it must not turn into a second failure mode of its own by flooding stderr.</summary>
    void Degrade(string reason)
    {
        lock (_gate)
        {
            if (Record.RunlogDegraded) return;
            Record.RunlogDegraded = true;
            Record.DegradedReason = reason;
        }
        try { RunLog.DegradeSink($"[SkyWright run log] {Record.Op} ({RunId}): {reason} (the operation itself is unaffected)."); }
        catch { /* the sink itself failing must not matter */ }
    }

    static string Flatten(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Trim();

    static string DefaultToolVersion()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetEntryAssembly() ?? System.Reflection.Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                is [System.Reflection.AssemblyInformationalVersionAttribute a, ..] ? a.InformationalVersion : null;
            if (string.IsNullOrWhiteSpace(info)) return "0.0.0-dev";
            var plus = info!.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        catch { return "0.0.0-dev"; }
    }

    static DateTimeOffset? ProcessStart()
    {
        try { return new DateTimeOffset(Process.GetCurrentProcess().StartTime.ToUniversalTime(), TimeSpan.Zero); }
        catch { return null; }
    }

    /// <summary>Flushes and marks that the body finished. Deliberately NOT the terminal write for a
    /// process-level run — see the class comment; Dispose cannot see the exit code yet.</summary>
    public void Dispose()
    {
        _bodyFinished = true;
        if (_disabled) return;
        if (_hooksInstalled && !Record.IsTerminal) { Persist(); return; }
        if (!Record.IsTerminal) Complete();
        try { _heartbeat?.Dispose(); } catch { /* ignore */ }
        _heartbeat = null;
    }
}
