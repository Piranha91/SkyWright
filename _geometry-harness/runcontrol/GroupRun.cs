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

    /// <summary>Peak working set per probe, in GB: the larger of the two measured scans of 2026-12-07 (Skyrim Sewers 4, serial
    /// and together, C:/hc-runs/2026-12-07-feedback-fixes/r6-measure/*/samples.jsonl and recordprobe's own log line), rounded
    /// up to the next half GB. A probe not listed (depprobe, driftprobe, scopeprobe, seamprobe, waterprobe: not caught by the
    /// sampler) needs the default.</summary>
    static readonly Dictionary<string, double> MeasuredGB = new(StringComparer.OrdinalIgnoreCase)
    {
        ["blockprobe"] = 1, ["contactprobe"] = 3, ["lightprobe"] = 5, ["navownprobe"] = 3, ["overlapprobe"] = 2.5, ["recordprobe"] = 1.5,
        ["stateprobe"] = 7, ["switchprobe"] = 2.5,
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

    /// <summary>Each group in turn, its checks settled together through <paramref name="settle"/> as memory allows.</summary>
    public static void Run(Executor ex, IReadOnlyList<List<PyDict>> groups, Action<PyDict> settle, Func<PyDict, double> need)
    {
        var gate = new SemaphoreSlim(1, 1);
        ex.Gate = gate;
        Exception? first = null;
        try
        {
            foreach (var group in groups)
            {
                if (first is not null) break;
                double free = FreeGB();
                if (double.IsNaN(free))
                {
                    Console.Out.WriteLine("   free memory could not be read, so the checks of this group run one at a time");
                    free = 0;
                }
                double budget = free - ReserveGB, inUse = 0;
                var waiting = group.Select(c => (Check: c, Need: need(c))).ToList();
                var running = new List<(Task Task, double Need)>();
                var said = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    for (int k = 0; first is null && k < waiting.Count;)
                    {
                        var (check, n) = waiting[k];
                        if (running.Count > 0 && inUse + n > budget) { k++; continue; }
                        waiting.RemoveAt(k);
                        inUse += n;
                        running.Add((Task.Run(() =>
                        {
                            gate.Wait();
                            try { settle(check); }
                            finally { gate.Release(); }
                        }), n));
                    }
                    var nowWaiting = first is null ? waiting : [];
                    Publish(ex, nowWaiting, free);
                    foreach (var (check, n) in nowWaiting)
                        if (said.Add(Ev.Str(check["checkId"])))
                            Console.Out.WriteLine($"   waiting for memory: {Ev.Str(check["checkId"])} needs about {n:0.#} GB beside the checks running; {free:0.#} GB were free when its group started");
                    if (running.Count == 0) break;
                    int done = Task.WaitAny(running.Select(r => r.Task).ToArray());
                    var (task, used) = running[done];
                    running.RemoveAt(done);
                    inUse -= used;
                    if (task.Exception is { } failed && first is null) first = failed.InnerExceptions.Count == 1 ? failed.InnerException! : failed;
                }
            }
        }
        finally
        {
            ex.Gate = null;
            Publish(ex, [], 0);
        }
        if (first is not null) ExceptionDispatchInfo.Capture(first).Throw();
    }

    // the checks waiting for memory, written whole each time it changes (the page reads it while the scan runs)
    static void Publish(Executor ex, IReadOnlyList<(PyDict Check, double Need)> waiting, double free)
    {
        string path = PyPath.Join(ex.Run, WaitingFile);
        if (waiting.Count == 0 && !File.Exists(path)) return;
        var doc = new PyDict
        {
            ["schema"] = 1L,
            ["checks"] = waiting.Select(w => (object?)new PyDict
            {
                ["checkId"] = Ev.Str(w.Check["checkId"]), ["needGB"] = Math.Round(w.Need, 1), ["freeGB"] = Math.Round(free, 1),
            }).ToList(),
        };
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, PyJson.Dumps(doc));
        File.Move(tmp, path, overwrite: true);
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
