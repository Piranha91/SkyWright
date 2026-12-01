using System.Diagnostics;
using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Measurements on the lab's own load orders, read only, for the record view's cost (review S4, S6): the load-order
/// index the view plans with (time, memory), one plan of a parent record, and the plans the view makes to learn which values
/// a click would be refused for. Runs only when WB_PARENT_MEASURE names "PROFILE|FORMKEY" pairs (";" between them) and
/// WB_PARENT_MEASURE_OUT the file the numbers go to; otherwise it does nothing.</summary>
[Trait("tier", "real-data")]
public sealed class ParentPlanMeasureTests
{
    [Fact]
    public void ThePlansOfOneRecordOnTheLab()
    {
        var spec = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE");
        var outFile = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE_OUT");
        if (string.IsNullOrEmpty(spec) || string.IsNullOrEmpty(outFile)) return;
        string lab = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE_INSTANCE") ?? @"X:\Skyrim Conflict Lab";
        string data = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE_DATA") ?? @"C:\Games\Steam\steamapps\common\Skyrim Special Edition\Data";
        var lines = new List<string>();
        static string S(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";
        static long Mb(long b) => b / (1024 * 1024);
        foreach (var one in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = one.Split('|');
            var record = FormKey.Factory(parts[1]);
            var target = new WriteTarget(lab, parts[0], data, Path.Combine(Path.GetTempPath(), "sw-measure-out"));
            GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers();
            var proc = Process.GetCurrentProcess();
            proc.Refresh(); long privBefore = proc.PrivateMemorySize64, managedBefore = GC.GetTotalMemory(true);
            var clock = Stopwatch.StartNew();
            using var view = new ProfileView(target);
            using var held = view.Read();
            var resolver = held.Resolver;
            var index = clock.Elapsed;
            proc.Refresh(); long privAfter = proc.PrivateMemorySize64, managedAfter = GC.GetTotalMemory(true);
            int plugins = view.PathsNow().Count;
            clock.Restart();
            var state = new RecordConflictState(new CoreParentRecordSource(resolver, record, Path.Combine(target.PatchRoot, "(new patch)", "Workbench.esp")));
            var first = clock.Elapsed;
            // what asking ahead would cost (the view does not: it asks on a click): each open or cannot-write row's values
            clock.Restart();
            int plans = 0;
            foreach (var r in state.Rows.Where(r => r.CannotWrite is not null || r.Conflict || r.Undecided))
                foreach (var c in r.Cells.Where(c => c.Value is not null && !string.Equals(c.Plugin, r.Patch.Plugin, StringComparison.OrdinalIgnoreCase)))
                { state.WouldFail(r.Property, c.Plugin); plans++; }
            var took = clock.Elapsed;
            // one more plan, as a click asks: the defining plugin's value on the first row that is not open (not asked above)
            var row = state.Rows.First(r => !r.Conflict && !r.Undecided && r.CannotWrite is null);
            clock.Restart();
            state.WouldFail(row.Property, state.Plugins[0]);
            var click = clock.Elapsed;
            lines.Add($"{parts[0]} {record}: {plugins} plugins in the load order; index built in {S(index)}, private memory +{Mb(privAfter - privBefore)} MB "
                      + $"(managed +{Mb(managedAfter - managedBefore)} MB); first plan {S(first)} ({state.Plugins.Count} plugins hold the record, {state.Rows.Count} rows, "
                      + $"{state.Rows.Count(r => r.Differs)} changed, {state.OpenValues} open{string.Concat(state.Rows.Where(r => r.Conflict || r.Undecided).Select(r => $" [{r.Property}: {r.Why}]"))});asking ahead which values of the open rows can be taken: {plans} plans in {S(took)}; "
                      + $"one click's plan {S(click)}; if every row were open: {state.Rows.Count * Math.Max(0, state.Plugins.Count - 1)} plans, about "
                      + $"{S(click * (state.Rows.Count * Math.Max(0, state.Plugins.Count - 1)))}.");
        }
        File.WriteAllLines(outFile, lines);
    }
}
