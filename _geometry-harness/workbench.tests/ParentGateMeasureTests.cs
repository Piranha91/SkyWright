using System.Diagnostics;
using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Measurements on the lab's own load orders, read only, of the core dry runs the parent gate and the count add for
/// every modder (re-review question 9): one staged move of a reference in a cell, then the count's dry run (no choice: one
/// dry run), the gate with a choice (two dry runs), each timed cold and warm. Runs only when WB_GATE_MEASURE names
/// "PROFILE|CELL" pairs (";" between them) and WB_GATE_MEASURE_OUT the file the numbers go to; otherwise it does nothing.
/// Nothing is written: every call is a dry run, into a scratch Output Folder.</summary>
[Trait("tier", "real-data")]
public sealed class ParentGateMeasureTests
{
    [Fact]
    public async Task TheCoreDryRunsTheGateAndTheCountAddOnTheLab()
    {
        var spec = Environment.GetEnvironmentVariable("WB_GATE_MEASURE");
        var outFile = Environment.GetEnvironmentVariable("WB_GATE_MEASURE_OUT");
        if (string.IsNullOrEmpty(spec) || string.IsNullOrEmpty(outFile)) return;
        string lab = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE_INSTANCE") ?? @"X:\Skyrim Conflict Lab";
        string data = Environment.GetEnvironmentVariable("WB_PARENT_MEASURE_DATA") ?? @"C:\Games\Steam\steamapps\common\Skyrim Special Edition\Data";
        string scratch = Path.Combine(Path.GetTempPath(), "sw-gate-measure-" + Guid.NewGuid().ToString("N")[..8]);
        var lines = new List<string>();
        static string S(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + " s";
        foreach (var one in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = one.Split('|');
            var cellKey = FormKey.Factory(parts[1]);
            var output = Path.Combine(scratch, parts[0], "out"); Directory.CreateDirectory(output);
            var target = new WriteTarget(lab, parts[0], data, output);
            var paths = target.LoadOrder().OrderedPaths;
            // the first placed object in the cell's winning copy, moved 8 units east, and a choice the core accepts for the cell
            PendingEdit move; ParentTake take;
            using (var resolver = LoadOrderResolver.Build(paths))
            {
                var view = resolver.Capture();
                using var session = resolver.OpenSession();
                var cell = (ICellGetter)view.FetchRecord(session, view.TouchingPlugins(cellKey)![^1], cellKey);
                var placed = cell.Temporary.Concat(cell.Persistent).OfType<IPlacedObjectGetter>().First(p => p.Placement is not null);
                var pos = placed.Placement!.Position; var rot = placed.Placement.Rotation;
                var before = new RefPlacementEdit.Pose(new Vec3(pos.X, pos.Y, pos.Z), new Vec3(rot.X, rot.Y, rot.Z), placed.Scale ?? 1f);
                move = new PendingEdit(placed.FormKey, before, before with { Position = new Vec3(pos.X + 8, pos.Y, pos.Z) });
                var plan = ParentDelta.Plan(resolver, cellKey, Path.Combine(output, "(new patch)", "Measure.esp"), Array.Empty<ParentTake>(), out var no)
                           ?? throw new InvalidOperationException(no);
                var row = plan.Rows.First(r => r.Result is not null && r.Why is not "conflict" and not "undecided");
                take = new ParentTake(cellKey, row.Element, row.Result!);
            }
            var clock = Stopwatch.StartNew();
            await using var w = PatchWriter.OpenInProcess(target, Path.Combine(scratch, parts[0], "hc"), TestCorpus.Path, _ => { });
            var open = clock.Elapsed;
            Dictionary<string, object?> Args(SentChoices s) => w.ApplyArgs(new[] { move }, "Measure", dryRun: true, into: null, outPath: null, s);
            var bare = new List<TimeSpan>(); ParentAnswer? answer = null;
            for (int i = 0; i < 3; i++) { clock.Restart(); answer = await ParentGate.AskAsync(w, Args(SentChoices.None(target))); bare.Add(clock.Elapsed); }
            ParentChoices.Offer(target, cellKey, new[] { take });
            var chosen = new List<TimeSpan>(); ParentGateResult? gate = null;
            try
            {
                for (int i = 0; i < 3; i++) { clock.Restart(); gate = await ParentGate.CheckAsync(w, Args); chosen.Add(clock.Elapsed); }
            }
            finally { ParentChoices.Offer(target, cellKey, Array.Empty<ParentTake>()); }
            lines.Add($"{parts[0]} cell {cellKey}: {paths.Count} plugins; moved {move.Ref}; the core names {answer!.Carried.Count} parent record(s) carried, {answer.OpenCount} open"
                      + $"{(answer.Refusal is { } r ? $" (refusal: {r})" : "")}; writer opened in {S(open)}; "
                      + $"one dry run (the count after each staged edit; the gate before Write patch or Dry run with no choice): {string.Join(", ", bare.Select(S))}; "
                      + $"the gate with a choice ({take.Property} from {take.Plugin}; two dry runs): {string.Join(", ", chosen.Select(S))}"
                      + $"{(gate!.Refusal is { } g ? $" (refused: {g})" : "")}.");
            Assert.Empty(Directory.GetFiles(output, "*.esp", SearchOption.AllDirectories));   // read only: nothing written
        }
        File.WriteAllLines(outFile, lines);
        try { Directory.Delete(scratch, true); } catch { /* scratch */ }
    }
}
