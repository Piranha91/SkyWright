using System.Diagnostics;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>How often an ordinary load order makes the modder choose (the coordinator's ask after the Tamriel capture):
/// every worldspace and every cell two or more plugins hold, planned as a fresh parent of a new last-loading patch, read
/// only. Runs only when SW_RULE_MEASURE names a lab profile and SW_RULE_MEASURE_OUT the file the table goes to.</summary>
[Trait("tier", "real-data")]
public sealed class ParentRuleLabMeasureTests
{
    [Fact]
    public void HowOftenTheParentRuleLeavesAChoiceOnALabOrder()
    {
        var profile = Environment.GetEnvironmentVariable("SW_RULE_MEASURE");
        var outFile = Environment.GetEnvironmentVariable("SW_RULE_MEASURE_OUT");
        if (string.IsNullOrEmpty(profile) || string.IsNullOrEmpty(outFile)) return;
        int budgetS = int.TryParse(Environment.GetEnvironmentVariable("SW_RULE_MEASURE_SECONDS"), out var b) ? b : 600;
        string lab = Environment.GetEnvironmentVariable("SW_RULE_MEASURE_INSTANCE") ?? @"X:\Skyrim Conflict Lab";
        string data = Environment.GetEnvironmentVariable("SW_RULE_MEASURE_DATA") ?? @"C:\Games\Steam\steamapps\common\Skyrim Special Edition\Data";
        var target = new WriteTarget(lab, profile, data, Path.Combine(Path.GetTempPath(), "sw-rule-measure-out"));
        var paths = Mo2LoadOrder.Build(target.ProfileDir, target.ModsDir, target.DataDir).OrderedPaths;
        using var resolver = LoadOrderResolver.Build(paths);
        var index = resolver.Capture();
        var patch = Path.Combine(target.PatchRoot, "(new patch)", "Measure.esp");
        var keys = new List<(FormKey Key, string Kind)>();
        var seen = new HashSet<FormKey>();
        var editorIds = new Dictionary<FormKey, string>();
        var waterRows = new List<string>();
        var exterior = new HashSet<FormKey>();
        foreach (var path in paths)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            foreach (var w in mod.Worldspaces) if (seen.Add(w.FormKey)) keys.Add((w.FormKey, "worldspace"));
            foreach (var c in mod.EnumerateMajorRecords<ICellGetter>())
            {
                if (seen.Add(c.FormKey)) keys.Add((c.FormKey, "cell"));
                if (c.EditorID is { Length: > 0 } ed) editorIds.TryAdd(c.FormKey, ed);
                if ((c.Flags & Cell.Flag.IsInteriorCell) == 0) exterior.Add(c.FormKey);
            }
        }
        var held = keys.Where(k => (index.TouchingPlugins(k.Key)?.Count ?? 0) >= 2).ToList();
        var clock = Stopwatch.StartNew();
        int clean = 0, open = 0, refused = 0, planned = 0;
        var byElement = new Dictionary<string, (int Count, Dictionary<string, int> Sets)>(StringComparer.Ordinal);
        var refusals = new Dictionary<string, int>(StringComparer.Ordinal);
        var openByKind = new Dictionary<string, int>(StringComparer.Ordinal);
        int heldBack = 0;
        var heldBackSets = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (key, kind) in held)
        {
            if (clock.Elapsed.TotalSeconds > budgetS) break;
            planned++;
            ParentPlan? plan;
            string? refusal;
            try { plan = ParentDelta.Plan(resolver, key, patch, null, out refusal); }
            catch (Exception ex) { plan = null; refusal = "threw " + ex.GetType().Name; }
            if (plan is null)
            {
                refused++;
                var why = System.Text.RegularExpressions.Regex.Replace(refusal ?? "", "[0-9A-F]{6}:[^ ,;']+|'[^']*'", "X");
                refusals[why] = refusals.GetValueOrDefault(why) + 1;
                continue;
            }
            // held-back rows (an exterior cell's water height kept at today's level) never block a write: counted beside
            foreach (var row in plan.Rows.Where(r => r.Why == "held back"))
            {
                heldBack++;
                string set = string.Join(", ", row.HeldBack?.Plugins ?? row.NotTaken);
                heldBackSets[set] = heldBackSets.GetValueOrDefault(set) + 1;
            }
            // every exterior water-height row a plugin's change did not reach, held back or replaced on purpose: listed whole
            foreach (var row in plan.Rows.Where(r => exterior.Contains(key) && r.Element == "WaterHeight" && r.NotTaken.Count > 0 && r.Why != "taken"))
                waterRows.Add($"  {(editorIds.TryGetValue(key, out var ed) ? ed : "")} {FormIdToken.Of(key)}: {row.Why}; result {row.Result}; "
                    + string.Join("; ", row.Values.Select(v => $"{v.Key} {v.Value.Text}")) + $"; not taken {string.Join(", ", row.NotTaken)}"
                    + $"; held back {(row.HeldBack is null ? "none" : string.Join(", ", row.HeldBack.Plugins))}; "
                    + string.Join("; ", row.NotTaken.Select(p => $"{p} replaced by a later plugin that masters it: "
                        + (plan.Providers.SkipWhile(x => !string.Equals(x, p, StringComparison.OrdinalIgnoreCase)).Skip(1)
                               .Where(x => plan.MadeFromOf.TryGetValue(x, out var on) && on.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList() is { Count: > 0 } by
                           ? string.Join(", ", by) : "no"))));
            if (plan.Settled) { clean++; continue; }
            open++;
            openByKind[kind] = openByKind.GetValueOrDefault(kind) + 1;
            foreach (var row in plan.Rows.Where(r => r.Why is "conflict" or "undecided"))
            {
                string label = (row.Group == row.Label ? row.Label : $"{row.Label} ({row.Group})") + (row.Why == "undecided" ? " [undecided]" : "");
                (int Count, Dictionary<string, int> Sets) e = byElement.TryGetValue(label, out var x) ? x : (0, new Dictionary<string, int>(StringComparer.Ordinal));
                string set = string.Join(", ", row.ChangedBy);
                e.Sets[set] = e.Sets.GetValueOrDefault(set) + 1;
                byElement[label] = (e.Count + 1, e.Sets);
            }
        }
        var lines = new List<string>
        {
            $"profile {profile}: {paths.Count} plugins; {keys.Count} worldspaces and cells; {held.Count} held by two or more plugins; "
            + $"planned {planned} in {clock.Elapsed.TotalSeconds:0} s (budget {budgetS} s){(planned < held.Count ? " (budget reached: a prefix in load-order discovery order)" : "")}",
            $"clean (settled) {clean}; open (a conflict or an undecided change) {open} [{string.Join(", ", openByKind.Select(k => $"{k.Key} {k.Value}"))}]; refused before planning {refused}",
            "open rows by element (row label), most first, with the commonest plugin sets that changed it:",
        };
        foreach (var (label, (count, sets)) in byElement.OrderByDescending(kv => kv.Value.Count))
            lines.Add($"  {count,6}  {label}: " + string.Join(" | ", sets.OrderByDescending(s => s.Value).Take(3).Select(s => $"{s.Value}x [{s.Key}]")));
        lines.Add($"held-back rows (an exterior cell's water height kept at the level the game shows today; not a choice, never blocks a write) {heldBack}"
                  + (heldBack == 0 ? "" : ", by the plugins whose change was not carried: " + string.Join(" | ", heldBackSets.OrderByDescending(s => s.Value).Take(5).Select(s => $"{s.Value}x [{s.Key}]"))));
        lines.Add($"water-height rows whose change the patch does not carry (held back, or replaced on purpose by a later plugin that knew it) {waterRows.Count}:");
        lines.AddRange(waterRows);
        lines.Add("refusals before planning (record names masked):");
        foreach (var (why, n) in refusals.OrderByDescending(kv => kv.Value).Take(10)) lines.Add($"  {n,6}  {why}");
        File.WriteAllLines(outFile, lines);
    }
}
