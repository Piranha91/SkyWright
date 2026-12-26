using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Workbench;

internal sealed record SwitchCondition(string Identity, string Kind, string Label, string? SurfaceIdentity = null);

/// <summary>What the switch census knows of one enable marker (state.switch-census's "switches" entry): whether it is on
/// when a game starts (null when the census could not settle it), whether what flips it is known, how, and what SkyWright
/// saw flip it (scripts, quest stages, dialogue), each as the census words it.</summary>
internal sealed record SwitchFacts(bool? OnAtStart, string Status, string? How, IReadOnlyList<string> SeenFlipping);

/// <summary>One row of the switch-on check, read off its sentence: the object that switches, whether it appears or goes
/// away, the switch (its editor ID and plugin), what it does to the row's other object, and what the census knows of the
/// switch.</summary>
internal sealed record SwitchChange(string Switch, string SwitchPlugin, bool Appears, string Effect, string? Depth,
                                    string? AsPlaced, bool TriggerKnown, SwitchFacts? Facts);

/// <summary>A row of the switch-on check (state.conditional-geometry) in a modder's words (item 44): one short line that
/// says which object switches, whether it appears or goes away, which switch does it and whether SkyWright knows what flips
/// the switch; behind the row's toggle, what it saw flip it. The one owner of these words; the facts are the probe's own
/// row (its sentence and its kind's trigger part) and the switch census of the same load order.</summary>
internal static class SwitchWords
{
    internal const string CheckId = "state.conditional-geometry";
    internal const string Unknown = "SkyWright could not tell what flips this.";

    // "Contact StateConditional under PlankwayDisabler (SurWR.esp): 259CA7:SurWR.esp [Static WRScafGuardTowerBase01Test]
    // leaves — Sunk: the host leaves with the flip — hung from the host as authored (0u gap); under the winner it sits 32.7u
    // inside something else in 01A270:Skyrim.esm (ext)" (conditional-geometry's own sentence)
    static readonly Regex Sentence = new(@"^(?<lane>\w+) StateConditional under (?<sw>.+?) \((?<swp>.+?)\): (?<key>.+?) \[\w+ [^\]]+\] (?<dir>arrives|leaves) — (?:(?<verdict>\w+): |(?=the placed model surfaces intersect ))(?<rest>.*)$",
                                         RegexOptions.CultureInvariant);
    // "If CWGarrisonEnableMarker (Skyrim.esm) flips in FortDunstad03 (int), the supporting object 071649:Skyrim.esm
    // [Static ImpRubblePileCeilingSmall01] disappears. 0F83C7:Skyrim.esm [MiscItem Kettle01] has no other measured contact
    // within 4u. ..." (conditional-geometry's sentence for an item that loses what held it)
    static readonly Regex LostSupport = new(@"^If (?<sw>.+?) \([^()]+\) flips in .+?, the (?:invisible collision box|supporting object|object) .+? \[[^\]]+\] disappears\. ",
                                            RegexOptions.CultureInvariant);
    static readonly Regex Inside = new(@"sits (?<n>[\d.]+) ?u inside", RegexOptions.CultureInvariant);
    static readonly Regex Deep = new(@"encloses the dependent (?<n>[\d.]+) ?u deep", RegexOptions.CultureInvariant);
    static readonly Regex Placed = new(@"— (?<how>hung from|was mounted against|rested on) the host as authored \((?<gap>[\d.]+) ?u gap", RegexOptions.CultureInvariant);

    /// <summary>The row's change, or null when its sentence is of no shape this reads (the row then keeps its sentence).
    /// <paramref name="kind"/> is the row's kind ("STATE-CONTACT@marker@Unknown"); <paramref name="census"/> the switch
    /// census's facts by the marker's FormKey, when the scan has them.</summary>
    internal static SwitchChange? Of(string kind, string summary, Func<string, SwitchFacts?>? census)
    {
        var m = Sentence.Match(summary);
        if (!m.Success) return null;
        var parts = kind.Split('@');
        string? marker = parts.Length >= 3 ? parts[1] : null;
        bool known = parts.Length >= 3 && parts[^1] == "Triggered";
        bool appears = m.Groups["dir"].Value == "arrives";
        string rest = m.Groups["rest"].Value, effect;
        string? depth = null;
        if (m.Groups["lane"].Value == "Overlap") effect = "crosses";
        else if (m.Groups["lane"].Value == "Route") effect = m.Groups["verdict"].Value == "LikelyBlocked" ? "likely-blocks" : "blocks";
        else if (!appears) { effect = "left"; depth = Inside.Match(rest) is { Success: true } i ? i.Groups["n"].Value : null; }
        else if (Deep.Match(rest) is { Success: true } d) { effect = "encloses"; depth = d.Groups["n"].Value; }
        else { effect = "inside"; depth = Inside.Match(rest) is { Success: true } i2 ? i2.Groups["n"].Value : null; }
        string? asPlaced = Placed.Match(rest) is { Success: true } p ? $"{p.Groups["how"].Value.Replace("was mounted against", "mounted against")}|{p.Groups["gap"].Value}" : null;
        var facts = marker is null ? null : census?.Invoke(marker);
        if (facts is null && (marker?.StartsWith("stage:") == true || marker?.StartsWith("calls:") == true))
            facts = census?.Invoke("label:" + m.Groups["sw"].Value);
        return new SwitchChange(m.Groups["sw"].Value, m.Groups["swp"].Value, appears, effect, depth, asPlaced, known || facts?.Status == "Triggered", facts);
    }

    // Show a condition that was actually measured. Departures need both objects before the change.
    // A joint change is usable only with its own arm's list of switches.
    internal static string? DrawState(FindingRow row)
    {
        if (row.Switch?.Appears != true) return null;
        foreach (var condition in row.Conditions)
            if (condition.Kind.Split('@') is [_, var trigger, _] && !trigger.StartsWith("stage:", StringComparison.OrdinalIgnoreCase)
                && !trigger.StartsWith("calls:", StringComparison.OrdinalIgnoreCase))
                return trigger;
        return row.StageSwitches;
    }

    // The selected issue uses the normal two-object scene and proof path. It remains a single issue in the list.
    internal static RankedRow? Selection(RankedFinding? issue)
    {
        if (issue?.Row is not { CheckId: CheckId, Conditions.Count: > 0, RefKey: { } a, OtherKey: { } b } f) return null;
        var pair = new ConflictRow(f.Identity, f.CheckId, f.Kind, f.A, f.B, f.Summary, a, b, f.Physical,
            f.Cell, f.BaseType, f.RefBaseEditorId, null, f.OtherBaseEditorId, f.EvidenceStrength, f.NewOnArm)
            { SwitchFinding = f, PairCells = f.PairCells, Standing = f.Standing };
        return new RankedRow(issue.Rank, pair, issue.InvolvesTarget, 0, "measured", 0, f.EvidenceStrength,
            0, issue.NewLabel, issue.Severity, FindingWords.KindTitle(f.Kind));
    }

    // Keep every original row identity. The probe description includes the cause, direction and depth.
    internal static List<FindingRow> GroupContacts(List<FindingRow> rows)
    {
        // A confirmed visible crossing and matching enclosure describe one repair. Keep both proofs.
        var surfaceRows = rows.Where(r => r.CheckId == CheckId && r.Kind.StartsWith("STATE-OVERLAP@")
            && r.Physical == HarnessShared.PhysicalState.Holds && r.Switch?.Effect == "crosses")
            .ToLookup(r => (r.Identity, r.NewOnArm, r.Standing, r.Arm, r.Source));
        var linked = new Dictionary<FindingRow, FindingRow>();
        foreach (var c in rows.Where(r => r.CheckId == CheckId && r.Kind.StartsWith("STATE-CONTACT@")
            && r.RefKey != null && r.OtherKey != null && r.Physical == HarnessShared.PhysicalState.Holds
            && r.Switch?.Effect is "encloses" or "inside"))
        {
            var id = HarnessShared.ConflictIo.RowIdentity(c.Kind.Replace("STATE-CONTACT@", "STATE-OVERLAP@"), c.RefKey!, c.OtherKey, c.A);
            var matches = surfaceRows[(id, c.NewOnArm, c.Standing, c.Arm, c.Source)];
            if (matches.Count() == 1 && matches.First().Switch?.Switch == c.Switch?.Switch)
                linked[c] = matches.First();
        }
        var folded = linked.Values.ToHashSet();
        var result = new List<FindingRow>(rows.Count);
        var groups = new Dictionary<(string?, string?, string, string, string, string, bool?, string?, string?, RowScope), int>();
        var lostFirst = new Dictionary<int, SwitchCondition>();
        static string Label(string state, string switchName) => state.Split(':') switch
        {
            ["stage", var quest, var stage] => $"{quest} stage {stage}",
            ["calls", var quest, var stage] => $"{quest} stage {stage} (only the changes the script requests)",
            _ => $"{switchName} ({state})"
        };
        foreach (var row in rows)
        {
            if (folded.Contains(row)) continue;
            var parts = row.Kind.Split('@');
            string description = row.ContactDescription ?? row.Summary;
            if (row.CheckId != CheckId || row.Physical != HarnessShared.PhysicalState.Holds ||
                row.RefKey is null || row.OtherKey is null || parts.Length != 3 || parts[0] is not ("STATE-CONTACT" or "STATE-OVERLAP") ||
                parts[1].Length == 0 || (row.Switch ?? Of(row.Kind, description, null)) is not { } change)
            {
                // An item that loses what held it keeps the probe's own sentence. The same sentence for the same two
                // objects under several conditions is one repair: one row, every condition kept. A row alone is untouched.
                if (row.CheckId == CheckId && row.Physical == HarnessShared.PhysicalState.Holds && row.RefKey is not null
                    && row.OtherKey is not null && parts is ["STATE-CONTACT", { Length: > 0 }, _]
                    && LostSupport.Match(description) is { Success: true } lost)
                {
                    var lostKey = (row.RefKey, row.OtherKey, row.A, row.B, description, parts[2], row.NewOnArm, row.Arm, row.Source, row.Standing);
                    var one = new SwitchCondition(row.Identity, row.Kind, Label(parts[1], lost.Groups["sw"].Value));
                    if (groups.TryGetValue(lostKey, out int at))
                    {
                        var held = result[at];
                        IReadOnlyList<SwitchCondition> all = held.Conditions.Count == 0 ? [lostFirst[at], one] : [.. held.Conditions, one];
                        result[at] = held with { Conditions = all, Summary = description + " Simulated switch changes include "
                            + string.Join(", ", all.Select(x => x.Label)) + "." };
                        continue;
                    }
                    groups.Add(lostKey, result.Count);
                    lostFirst[result.Count] = one;
                }
                result.Add(row);
                continue;
            }
            var key = (row.RefKey, row.OtherKey, row.A, row.B, description, parts[2], row.NewOnArm, row.Arm, row.Source, row.Standing);
            string label = Label(parts[1], change.Switch);
            var condition = new SwitchCondition(row.Identity, row.Kind, label, linked.GetValueOrDefault(row)?.Identity);
            if (!groups.TryGetValue(key, out int position))
            {
                groups.Add(key, result.Count);
                var one = row with { Switch = change, Conditions = [condition] };
                result.Add(one with { Summary = Detail(one, change) });
                continue;
            }
            var first = result[position];
            var updated = first with { Conditions = [.. first.Conditions, condition] };
            result[position] = updated with { Summary = Detail(updated, updated.Switch!) };
        }
        return result;
    }

    /// <summary>The row's short line: the object, whether it appears or goes away, the switch, what then happens to the
    /// other object, and whether what flips the switch is known. Objects carry their IDs when <paramref name="withIds"/>.</summary>
    internal static string Line(FindingRow r, SwitchChange c, bool withIds)
    {
        string who = r.RefKey is { } k ? FindingWords.Object(k, r.RefBaseEditorId, withIds) : "an object";
        string other = r.OtherKey is { } o ? FindingWords.Object(o, r.OtherBaseEditorId, withIds) : "another object";
        string start = c.Facts?.OnAtStart switch { true => ", on when a game starts,", false => ", off when a game starts,", _ => "" };
        string sw = $"{c.Switch} ({c.SwitchPlugin}){start}";
        string u = c.Depth is { } d ? $"{d} u " : "";
        string what = c.Effect switch
        {
            "left" => $"{who} goes away when {sw} flips; {other} then sits {u}inside what is there instead.",
            "encloses" => $"{who} appears when {sw} flips and closes over {other}{(c.Depth is { } d2 ? $", {d2} u deep" : "")}.",
            "crosses" => $"{who} appears when {sw} flips. Its visible surface intersects {other}.",
            "inside" => $"{who} appears when {sw} flips and sits {u}inside {other}.",
            "blocks" => $"{who} appears when {sw} flips and blocks a path NPCs walk.",
            _ => $"{who} appears when {sw} flips and likely blocks a path NPCs walk.",
        };
        return $"{what} {(c.TriggerKnown ? Known(c.Facts?.How) : Unknown)}"
            + (r.Conditions.Count > 1 ? $" {r.Conditions.Count} conditions." : "");
    }

    /// <summary>What the row's toggle shows under it: the line with the objects' IDs, how the other object stood as its mod
    /// placed it, and what SkyWright saw flip the switch, or that it saw nothing.</summary>
    internal static string Detail(FindingRow r, SwitchChange c)
    {
        var s = Line(r, c, true);
        if (r.Conditions.Any(x => x.SurfaceIdentity != null))
            s += " The visible model surfaces also intersect.";
        if (c.AsPlaced is { } ap && r.OtherKey is { } o)
        {
            var bits = ap.Split('|');
            s += $" As its mod placed it, {FindingWords.Object(o, r.OtherBaseEditorId)} {bits[0]} {FindingWords.Object(r.RefKey ?? "", r.RefBaseEditorId)} with a {bits[1]} u gap.";
        }
        bool joint = r.Conditions.Any(x => x.Kind.Contains("@stage:", StringComparison.Ordinal));
        if (joint)
        {
            string Direction(SwitchCondition condition)
            {
                if (condition.Kind.Split('@') is not [_, var state, _] || !state.StartsWith("stage:", StringComparison.Ordinal))
                    return condition.Label;
                var calls = (c.Facts?.SeenFlipping ?? []).Where(line =>
                    line.StartsWith($"quest {condition.Label} (", StringComparison.OrdinalIgnoreCase)).ToList();
                var actions = calls.Select(line => Regex.Match(line, @"\.(Enable|Disable)(?:NoWait)?\(", RegexOptions.IgnoreCase))
                    .Select(m => m.Success ? m.Groups[1].Value.ToLowerInvariant() : "").Distinct().ToList();
                return condition.Label + (actions switch
                {
                    ["enable"] => " requests on",
                    ["disable"] => " requests off",
                    _ => " (the switch direction could not be established)"
                });
            }
            s += " Simulated switch changes include " + string.Join(", ", r.Conditions.Select(Direction))
                + ". A stage can leave a switch as it was. The full simulation reverses every listed switch, even when the script asks for its starting state.";
        }
        else if (r.Conditions.Count > 1) s += " Simulated switch changes include " + string.Join(", ", r.Conditions.Select(x => x.Label)) + ".";
        if (c.Facts is { SeenFlipping.Count: > 0 } f)
            s += (joint ? " The scripts and stage list name " : " Seen flipping it: ") + string.Join(joint ? ", " : "; ", f.SeenFlipping) + ".";
        else if (!c.TriggerKnown)
            s += " No script, quest stage or dialogue SkyWright read flips it; the console, an SKSE plugin or a script SkyWright cannot follow may.";
        return s;
    }

    /// <summary>"What flips it is known: a quest stage." from the census's kind ("quest stage", "ref event OnActivate",
    /// "quest+ref event OnLoad", ...), each part once.</summary>
    static string Known(string? how)
    {
        if (how is not { Length: > 0 }) return "SkyWright knows what flips this.";
        var words = how.Split('+').Select(h => h.Trim() switch
        {
            "quest" => "a quest's script",
            "quest stage" => "a quest stage",
            "dialogue" => "dialogue",
            "scene" => "a scene",
            "activator" => "an activator",
            "npc" => "a character's script",
            var x when x.StartsWith("ref event", StringComparison.Ordinal) => "a script on an object",
            var x => x,
        }).Distinct().ToList();
        return $"What flips this is known: {string.Join(" or ", words)}.";
    }

    /// <summary>The switch census's facts by marker FormKey, from its output file; empty when the file says none.</summary>
    internal static Dictionary<string, SwitchFacts> Census(string path)
    {
        using var doc = SkyWright.Core.ScanJson.Open(path);
        var r = doc.RootElement;
        var res = new Dictionary<string, SwitchFacts>(StringComparer.OrdinalIgnoreCase);
        // a quest stage the census saw flip several switches together names them by editor ID
        var joint = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("jointFlips", out var jf) && jf.ValueKind == JsonValueKind.Array)
            foreach (var e in jf.EnumerateArray())
                if (Str(e, "stage") is { } stage && e.TryGetProperty("switches", out var ss) && ss.ValueKind == JsonValueKind.Array)
                    foreach (var s in ss.EnumerateArray())
                        if (s.ValueKind == JsonValueKind.String)
                        {
                            if (!joint.TryGetValue(s.GetString()!, out var l)) joint[s.GetString()!] = l = new();
                            l.Add(FindingWords.QuestStage(stage) + ", with other switches");
                        }
        if (!r.TryGetProperty("switches", out var sw) || sw.ValueKind != JsonValueKind.Array) return res;
        var unique = sw.EnumerateArray().Select(e => Str(e, "edid")).OfType<string>()
            .GroupBy(s => s, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in sw.EnumerateArray())
        {
            if (Str(e, "key") is not { } key) continue;
            bool? on = e.TryGetProperty("baselineResolved", out var br) && br.ValueKind == JsonValueKind.True
                       && e.TryGetProperty("baselineEnabled", out var be) && be.ValueKind is JsonValueKind.True or JsonValueKind.False ? be.GetBoolean() : null;
            string status = "Unknown"; string? how = null; var seen = new List<string>();
            if (e.TryGetProperty("trigger", out var t) && t.ValueKind == JsonValueKind.Object)
            {
                status = Str(t, "status") ?? status; how = Str(t, "kind");
                if (t.TryGetProperty("by", out var by) && by.ValueKind == JsonValueKind.Array)
                    seen.AddRange(by.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.String).Select(b => Balanced(b.GetString()!)));
            }
            if (Str(e, "edid") is { } ed && joint.TryGetValue(ed, out var js)) seen.AddRange(js);
            res[key] = new SwitchFacts(on, status, how, seen.Distinct().ToList());
            if (Str(e, "edid") is { } label && unique.Contains(label) && joint.ContainsKey(label)) res["label:" + label] = res[key];
        }
        return res;
    }

    // the census leaves a call's bracket open ("quest Q (script.Fn: x.EnableNoWait()"): closed, so the sentence reads whole
    static string Balanced(string s) => s + new string(')', Math.Max(0, s.Count(ch => ch == '(') - s.Count(ch => ch == ')')));

    static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
