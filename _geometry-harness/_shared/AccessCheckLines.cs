using System.Globalization;
using System.Text.Json;
using SkyWright.Engine;

namespace HarnessShared;

// WHAT THE NPC CHECK SAYS WHILE IT RUNS (plan 13.71 (1)): the check's heartbeat and per-use progress as timestamped lines, each
// written and flushed at once, so a run stopped from outside still shows its last step; and the check's search counters
// (AccessCheckResult.SearchWork) as machine-readable lines, one JSON object each, at the end of a finished run and of a run
// stopped at its budget (what was done so far). The check owns the counters; this only prints them.
public sealed class AccessCheckLines
{
    readonly TextWriter _w;
    readonly Func<DateTime> _now;
    readonly object _gate = new();
    static readonly JsonSerializerOptions Compact = new(AccessJson.Options) { WriteIndented = false };

    public AccessCheckLines(TextWriter writer, Func<DateTime>? now = null) { _w = writer; _now = now ?? (() => DateTime.Now); }

    /// <summary>The check's options with the heartbeat and progress written here.</summary>
    public NpcAccessOptions Options(TimeSpan heartbeatInterval, TimeSpan? budget, bool roomTable = true, bool inputShares = false, bool everyRoomOutdoors = false, Action<string>? point = null) =>
        new() { Heartbeat = Heartbeat, Progress = Progress, HeartbeatInterval = heartbeatInterval, Budget = budget, Table = roomTable, InputShares = inputShares,
                NarrowByDoors = !everyRoomOutdoors, Point = point };

    public void Heartbeat(AccessCheckHeartbeat h) =>
        Line(string.Create(CultureInfo.InvariantCulture,
            $"heartbeat step={h.Step} setup={h.Setup} room={h.Cell} use={h.Use} samples={h.SamplesExpanded} moves={h.MovesTested} rooms={h.RoomsRead} s={h.Seconds:0.0}"));

    public void Progress(AccessCheckProgress p) =>
        Line($"progress {p.UsesDone}/{p.UsesTotal} room={p.Cell} use={p.Use} {(p.Judged ? "judged" : "begun")}"
             + (p.Cost is { } c ? string.Create(CultureInfo.InvariantCulture, $" s={c.Seconds:0.00} naming={c.NamingSeconds:0.00} asked={c.ReachesAsked} walked={c.ReachesWalked} samples={c.Samples} moves={c.Moves} grounds={c.GroundsBuilt}")
                 + (c.Ways is { Sought: > 0 } w ? string.Create(CultureInfo.InvariantCulture, $" ways sought={w.Sought} places={w.Places} pulled={w.Pulled} kept={w.Kept} lines={w.LinesMade}/{w.Lines} pieces={w.PiecesMade}/{w.Pieces} faces={w.FacesNear} readings={w.NearReadings}+{w.BareReadings}+{w.RoundReadings}") : "") : ""));

    /// <summary>The counters, one line per reach row and per room read beyond those asked, then the evidence seconds;
    /// <paramref name="state"/> says whether the run finished or stopped at its budget.</summary>
    public void Counters(AccessSearchWork work, string state)
    {
        Line($"counters {state}: {work.Reaches.Count} reach rows, {work.RoomsReadBeyond.Count} rooms read beyond those asked");
        foreach (var r in work.Reaches) Line("counter reach " + JsonSerializer.Serialize(r, Compact));
        foreach (var r in work.Tables) Line("counter room-table " + JsonSerializer.Serialize(r, Compact));
        foreach (var r in work.Rooms) Line("counter room-cost " + JsonSerializer.Serialize(r, Compact));
        foreach (var r in work.Shares) Line("counter input-share " + JsonSerializer.Serialize(r, Compact));
        if (work.RoomsReadAgain > 0) Line($"counter rooms-read-again {work.RoomsReadAgain}");
        foreach (var r in work.RoomsReadBeyond) Line("counter room-read-beyond " + JsonSerializer.Serialize(r, Compact));
        Line(string.Create(CultureInfo.InvariantCulture, $"counter evidence-seconds {work.EvidenceSeconds:0.###}"));
    }

    public void Line(string text)
    {
        lock (_gate)
        {
            _w.WriteLine($"{_now().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {text}");
            _w.Flush();
        }
    }
}
