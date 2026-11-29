using System.Diagnostics;
using System.Text.Json;

/// <summary>Run-local acquisition costs. Nested scopes report exclusive time so a delegated tool or
/// own-view initialization is not also charged to classification. This probe calls its tools synchronously.</summary>
sealed class RecordCosts
{
    readonly bool enabled = Environment.GetEnvironmentVariable("WB_RECORD_COSTS") != "0";
    readonly Dictionary<string, (long Ticks, long Calls)> phases = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> counters = new(StringComparer.Ordinal);
    Scope? current;

    internal IDisposable Phase(string name) => enabled ? new Scope(this, name) : Empty.Instance;
    internal T Measure<T>(string name, Func<T> work) { using var phase = Phase(name); return work(); }
    internal void Count(string name, long count = 1)
    { if (enabled) counters[name] = counters.GetValueOrDefault(name) + count; }

    internal void Write(string emit, string check, string fingerprint, double elapsed)
    {
        if (!enabled) return;
        var times = phases.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
            new { phase = p.Key, seconds = p.Value.Ticks / (double)Stopwatch.Frequency, calls = p.Value.Calls }).ToArray();
        File.WriteAllText(emit + ".costs.json", JsonSerializer.Serialize(new
        {
            schema = "recordprobe-costs/1", check, configurationFingerprint = fingerprint, elapsedSeconds = elapsed,
            timing = "exclusive nested scopes; unassigned includes setup, cleanup, logging and instrumentation overhead",
            phases = times, unassignedSeconds = Math.Max(0, elapsed - times.Sum(p => p.seconds)), counters
        }, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var p in times) Console.WriteLine(FormattableString.Invariant($"recordprobe cost: {p.phase}: {p.seconds:0.000} s, {p.calls} call(s)"));
    }

    sealed class Scope : IDisposable
    {
        readonly RecordCosts owner;
        readonly string name;
        readonly Scope? parent;
        readonly long start = Stopwatch.GetTimestamp();
        long children;
        bool disposed;
        internal Scope(RecordCosts owner, string name) { this.owner = owner; this.name = name; parent = owner.current; owner.current = this; }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            long total = Stopwatch.GetTimestamp() - start;
            var old = owner.phases.GetValueOrDefault(name);
            owner.phases[name] = (old.Ticks + total - children, old.Calls + 1);
            if (parent is not null) parent.children += total;
            owner.current = parent;
        }
    }
    sealed class Empty : IDisposable { internal static readonly Empty Instance = new(); public void Dispose() { } }
}
