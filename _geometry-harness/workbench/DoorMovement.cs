using HarnessShared;

namespace Workbench;

/// <summary>Explain the motion measurements without adding box neighbours to the clash list.</summary>
internal static class DoorMovement
{
    internal static List<string> Lines(ConflictFile current, ConflictFile? baseline, ScanScope scope, bool compared, string setup)
    {
        var lines = new List<string>();
        if (baseline != null) Cache("Without the selected mods", baseline.MotionCache);
        Cache(setup, current.MotionCache);
        if (current.DoorReach is not { } doors) return lines;
        lines.Add($"Movement bounds measured for {doors.Bounded} of {doors.Checked} doors without a fixed shape.");
        if (!compared || baseline?.DoorReach?.Crossings is not { } before || doors.Crossings is null
            || baseline.DoorReach.Policy != doors.Policy || baseline.Configuration is not { } old || current.Configuration is not { } now
            || old.Population != now.Population || old.State != now.State || old.SchemaVersion != now.SchemaVersion)
        {
            lines.Add("New door crossings not assessed. This comparison needs accepted door measurements for the same population, state and sampling policy.");
            return lines;
        }

        // Absence from a bounded search cannot prove absence in the world. Require a selected
        // plugin that was absent in the baseline to have added one of the two references.
        var oldPlugins = old.Plugins.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = before.Select(Pair).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Added(string key, string owner) => scope.Ticked(owner) && !oldPlugins.Contains(owner)
            && ScanScope.PluginOf(key).Equals(owner, StringComparison.OrdinalIgnoreCase);
        var witnessed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attributed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in doors.Crossings)
        {
            var pair = Pair(hit);
            if (existing.Contains(pair)) continue;
            // Attribution decides which pairs to inspect. A failed lookup cannot erase a witness.
            witnessed.Add(pair);
            if (scope.ProviderOf(hit.DoorPlugin) is not { } a
                || scope.ProviderOf(hit.OtherPlugin) is not { } b || a.Equals(b, StringComparison.OrdinalIgnoreCase)
                || !(Added(hit.Door, hit.DoorPlugin) || Added(hit.Other, hit.OtherPlugin))
                || !attributed.Add(pair)) continue;
            lines.Add($"Inspect {hit.Door} ({a}) and {hit.Other} ({b}) in {hit.Cell}. "
                + $"Their surfaces cross in a sampled door pose at {hit.Time:0.###} s. Passage in game is unknown.");
        }
        int unresolved = witnessed.Count - attributed.Count;
        if (unresolved > 0)
        {
            string more = attributed.Count > 0 ? " other" : "";
            string crossings = unresolved == 1 ? "door crossing" : "door crossings";
            lines.Add($"{unresolved}{more} {crossings} seen. SkyWright could not confirm that a selected mod added one object and a different mod supplied the other.");
        }
        if (doors.Incomplete > 0 || doors.Bounded < doors.Checked)
        {
            if (doors.Bounded < doors.Checked)
                lines.Add($"Movement not assessed for {doors.Checked - doors.Bounded} doors without a certified finite bound.");
            if (doors.Incomplete > 0)
                lines.Add($"Crossings not assessed for {doors.Incomplete} {(doors.Incomplete == 1 ? "pair" : "pairs")} with incomplete poses or surface queries.");
        }
        if (witnessed.Count > 0) return lines;
        if (doors.PairsSampled == 0)
            lines.Add("No eligible fixed props from independent plugins met a door bound. No door poses were compared.");
        else if (doors.Incomplete < doors.PairsSampled)
        {
            int complete = doors.PairsSampled - doors.Incomplete;
            lines.Add($"No new crossing established in the sampled poses for {complete} door and prop {(complete == 1 ? "pair" : "pairs")}.");
        }
        return lines;

        static string Pair(DoorCrossing hit) => hit.Door + "|" + hit.Other;
        void Cache(string name, MotionCacheReport? cache)
        {
            if (cache == null) return;
            lines.Add(name + (cache.Enabled
                ? $" • Motion cache at scan time • {cache.Hits} reused, {cache.Misses} missed, {cache.Writes} saved, {cache.Errors} errors"
                    + (cache.BusyWrites == 0 ? "" : $", {cache.BusyWrites} skipped while busy")
                : " • Motion cache off for this scan."));
        }
    }
}
