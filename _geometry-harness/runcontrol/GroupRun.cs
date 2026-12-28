using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace RunControl;

/// <summary>Piranha's item 35: the checks that are ready together (<see cref="EvaluateRun.Grouped"/>) run together, each
/// still its own probe process with its own log, receipt, ledger row and timing. How many run at once is chosen from the
/// free memory measured when the group starts: a check is started while the memory the checks running need, its own
/// included, stays under what was free less a reserve; the rest wait, and say so (<see cref="WaitingFile"/>). One check
/// always runs, so a group never stops for memory. A check that fails or is stopped leaves the others running; an error
/// in runcontrol's own work stops further starts, lets the running ones end, and is raised once they have.</summary>
public static class GroupRun
{
    /// <summary>Memory left free beside the checks of a group, in GB.</summary>
    public const double ReserveGB = 4;

    /// <summary>What a check whose probe has no measured figure is taken to need, in GB.</summary>
    public const double DefaultNeedGB = 4;

    /// <summary>Peak working set per probe, in GB, rounded up to the next half GB. Most are the larger of the two measured scans
    /// of 2026-12-07 (Skyrim Sewers 4, serial and together, C:/hc-runs/2026-12-07-feedback-fixes/r6-measure/*/samples.jsonl and
    /// recordprobe's own log line). driftprobe (1.2 GB) and depprobe (1.7 GB) are the owner's machine-lock notes of 2026-11-27
    /// (read-only probe runs), which the sampler missed; switchprobe is the larger of those notes' 3.5 GB and the scans' 2.5.
    /// npcaccessprobe is the most any --check of 24 Falkreath rooms held (5,626 MB, 2026-12-23); a whole load order is not measured.
    /// A probe not listed (scopeprobe, seamprobe, waterprobe: not caught by the sampler) needs the default.</summary>
    static readonly Dictionary<string, double> MeasuredGB = new(StringComparer.OrdinalIgnoreCase)
    {
        ["blockprobe"] = 1, ["contactprobe"] = 3, ["depprobe"] = 2, ["driftprobe"] = 1.5, ["lightprobe"] = 5, ["navownprobe"] = 3, ["npcaccessprobe"] = 6,
        ["overlapprobe"] = 2.5, ["recordprobe"] = 1.5, ["stateprobe"] = 7, ["switchprobe"] = 3.5,
    };

    /// <summary>Test seam: free physical memory, in GB, measured when a group starts; NaN when it cannot be read (the group
    /// then runs one check at a time, and says so).</summary>
    public static Func<double> FreeGB { get; set; } = MeasureFreeGB;

    /// <summary>The file a waiting check is named in while it waits for memory (under the run's evaluation folder), read
    /// by the app's scan page; it lists none once nothing waits.</summary>
    public const string WaitingFile = "waiting.json";

    /// <summary>The memory a unit of checks needs: the largest of its probes' (the sweep runs its probes one at a time).</summary>
    public static double Need(IEnumerable<PyDict> checks)
    {
        double need = 0;
        foreach (var c in checks)
        {
            var adapter = PyValue.Dict(c["adapter"]);
            if (adapter.Get("exe") is not string exe || !PyValue.Truthy(exe) || !Ev.Eq(c.Get("status"), "planned")) continue;
            need = Math.Max(need, MeasuredGB.TryGetValue(exe, out double gb) ? gb : DefaultNeedGB);
        }
        return need;
    }

    /// <summary>How often a group with checks waiting looks at free memory again, in milliseconds.</summary>
    public static int LookAgainMs { get; set; } = 1000;

    /// <summary>The checks of one group still to end, and those waiting to run again on their own (<see cref="WaitAlone"/>).</summary>
    public sealed class Turns
    {
        internal readonly object Lock = new();
        internal int Unfinished, Solo;
        internal double SoloNeed;
        internal bool Stopping;

        /// <summary>Blocks a check whose probe failed while others ran beside it until it is the only check of its group left
        /// (others waiting the same way take turns); false when the run is stopping and it is not to run again. Its memory
        /// is not counted while it waits, so the checks still waiting can start.</summary>
        public bool WaitAlone()
        {
            double need = UnitNeed.Value;
            lock (Lock)
            {
                Solo++; SoloNeed += need;
                Monitor.PulseAll(Lock);
                while (!Stopping && Unfinished - Solo > 0) Monitor.Wait(Lock);
                Solo--; SoloNeed -= need;
                return !Stopping;
            }
        }

        internal void Ended() { lock (Lock) { Unfinished--; Monitor.PulseAll(Lock); } }
        internal void Stop() { lock (Lock) { Stopping = true; Monitor.PulseAll(Lock); } }
        internal (int Solo, double Need) Waiting() { lock (Lock) return (Solo, SoloNeed); }
    }

    /// <summary>The memory the check a worker settles needs (read by <see cref="Turns.WaitAlone"/>).</summary>
    static readonly AsyncLocal<double> UnitNeed = new();

    /// <summary>Each group in turn, its checks settled together through <paramref name="settle"/> as memory allows: a check
    /// starts beside others only while the group's budget (free memory at its start, less the reserve) and the memory
    /// free now, less the reserve, both cover it.</summary>
    public static void Run(Executor ex, IReadOnlyList<List<PyDict>> groups, Action<PyDict> settle, Func<PyDict, double> need)
    {
        var gate = new SemaphoreSlim(1, 1);
        var turns = new Turns();
        ex.Gate = gate;
        ex.Turns = turns;
        Exception? first = null;
        var saidOnce = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var group in groups)
            {
                if (first is not null) break;
                double free = FreeGB();
                bool unread = double.IsNaN(free);
                if (unread)
                {
                    Console.Out.WriteLine("   free memory could not be read, so the checks of this group run one at a time");
                    free = 0;
                }
                double budget = free - ReserveGB;
                var waiting = group.Select(c => (Check: c, Need: need(c))).ToList();
                var running = new List<(Task Task, double Need)>();
                var said = new HashSet<string>(StringComparer.Ordinal);
                lock (turns.Lock) { turns.Unfinished = waiting.Count; turns.Stopping = false; }
                while (true)
                {
                    // NaN while free memory cannot be read: a check then waits, and no figure is said or written for it
                    double now = unread ? double.NaN : free;
                    for (int k = 0; first is null && k < waiting.Count;)
                    {
                        var (check, n) = waiting[k];
                        var (solo, soloNeed) = turns.Waiting();
                        if (running.Count - solo > 0)
                        {
                            // beside others: under the group's budget, and the memory free now covers it as well
                            now = unread ? double.NaN : FreeGB();
                            if (running.Sum(r => r.Need) - soloNeed + n > budget || double.IsNaN(now) || now - ReserveGB < n) { k++; continue; }
                        }
                        waiting.RemoveAt(k);
                        running.Add((Task.Run(() =>
                        {
                            UnitNeed.Value = n;
                            gate.Wait();
                            try { settle(check); }
                            finally { gate.Release(); turns.Ended(); }
                        }), n));
                    }
                    var nowWaiting = first is null ? waiting : [];
                    Publish(ex, nowWaiting, now, saidOnce);
                    foreach (var (check, n) in nowWaiting)
                        if (said.Add(Ev.Str(check["checkId"])))
                            Console.Out.WriteLine($"   waiting for memory: {Ev.Str(check["checkId"])} needs about {n:0.#} GB beside the checks running; "
                                                  + (double.IsNaN(now) ? "free memory could not be read" : $"{now:0.#} GB are free"));
                    if (running.Count == 0) break;
                    // a check ending, or a while to look at free memory again while checks wait (it changes outside the scan)
                    int done = Task.WaitAny(running.Select(r => r.Task).ToArray(), nowWaiting.Count > 0 ? LookAgainMs : Timeout.Infinite);
                    if (done < 0) continue;
                    var (task, _) = running[done];
                    running.RemoveAt(done);
                    if (task.Exception is not { } failed) continue;
                    var error = failed.InnerExceptions.Count == 1 ? failed.InnerException! : failed;
                    if (first is null) { first = error; turns.Stop(); }
                    // each further error is said when it happens; the first is the one the run stops with
                    else Console.Out.WriteLine($"   a further error while checks ran together: {error.Message}");
                }
            }
        }
        finally
        {
            ex.Gate = null;
            ex.Turns = null;
            Publish(ex, [], 0, saidOnce);
        }
        if (first is not null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    // said: what this run has said once already
    // the checks waiting for memory, written whole each time it changes (the page reads it while the scan runs)
    static void Publish(Executor ex, IReadOnlyList<(PyDict Check, double Need)> waiting, double free, HashSet<string> said)
    {
        string path = PyPath.Join(ex.Run, WaitingFile);
        if (waiting.Count == 0 && !File.Exists(path)) return;
        var doc = new PyDict
        {
            ["schema"] = 1L,
            ["checks"] = waiting.Select(w => (object?)new PyDict
            {
                // null when free memory could not be read: no stale figure
                ["checkId"] = Ev.Str(w.Check["checkId"]), ["needGB"] = Math.Round(w.Need, 1), ["freeGB"] = double.IsNaN(free) ? null : Math.Round(free, 1),
            }).ToList(),
        };
        string tmp = path + ".tmp";
        for (int left = 5; ; left--)
        {
            try
            {
                File.WriteAllText(tmp, PyJson.Dumps(doc));
                File.Move(tmp, path, overwrite: true);
                return;
            }
            // another program (the scan page, a virus scanner, an editor) has the file open: a status file never ends the scan
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (left > 1) { Thread.Sleep(50); continue; }
                if (said.Add(WaitingFile))
                    Console.Out.WriteLine($"   {WaitingFile} could not be updated because another program has it open, so the scan page may show an older wait; the scan goes on");
                return;
            }
        }
    }

    static double MeasureFreeGB()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? status.AvailPhys / 1073741824.0 : double.NaN;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
