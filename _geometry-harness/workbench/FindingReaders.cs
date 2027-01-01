using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;

namespace Workbench;

/// <summary>One row of the Findings tab: what it says, where it opens the viewer if it names a
/// reference and a cell, and its role: <c>finding</c> (what the probe reports), <c>incomplete</c> (what it could not read
/// or search; the output is not whole) or <c>context</c> (said beside the findings, not one of them).</summary>
internal sealed record FindingRow(string CheckId, string Kind, string A, string B, string Summary, string? RefKey, string? Cell,
                                  string? WhyNot, string Role, string Identity, PhysicalState? Physical = null)
{
    internal bool Clickable => RefKey is not null && Cell is not null;
    /// <summary>A navmesh row (item 48): it names a navmesh and the plugin whose version is checked. The navmesh check
    /// records no cell, so the row's cell is found from that plugin's file when the row is opened.</summary>
    internal bool IsNavmeshRow => RefKey is { } k && A.Length > 0 && (RefRole == "navmesh" || FindingWords.NavmeshIn(k, Summary));
    /// <summary>Whether opening the row shows it in the 3D view: a row with its cell, or a navmesh row.</summary>
    internal bool Opens => Clickable || IsNavmeshRow;
    internal string? BaseType { get; init; }
    /// <summary>Where the row's two objects are, by <see cref="CellRule.PairKey"/>; the cell part of item 34's fold key.</summary>
    internal string? PairCells { get; init; }
    internal string? Arm { get; init; }
    internal string? Source { get; init; }
    internal bool? NewOnArm { get; init; }
    internal string EvidenceStrength { get; init; } = "unknown";
    /// <summary>The second object a conflict-file row names (its Alternative), and both objects' base EditorIDs from the
    /// bundle's names, when known: a row that holds two objects names both, as an Overlap row does (correction 12).</summary>
    internal string? OtherKey { get; init; }
    /// <summary>What <see cref="OtherKey"/> is, as the conflict names it: "field" or "file" is a key that only tells two rows
    /// of one record apart, never a second object.</summary>
    internal string? OtherRole { get; init; }
    /// <summary>The row's second object, or null when its key names none (<see cref="OtherRole"/>): what the row's parties
    /// and its line in the lists read.</summary>
    internal string? OtherObject => OtherRole is "field" or "file" ? null : OtherKey;
    /// <summary>The fields behind a lost-edit row (<see cref="LostEditWords"/>); empty for any other row.</summary>
    internal IReadOnlyList<LostEditField> Edits { get; init; } = [];
    /// <summary>For a navmesh row whose edge link names a triangle of the other navmesh: that triangle. Rows of one navmesh
    /// linking to one other navmesh differ only here, so the lists say it (item 46).</summary>
    internal int? OtherTriangle { get; init; }
    /// <summary>For a broken navmesh link: the triangle it starts from, null when the check did not record it.</summary>
    internal int? FromTriangle { get; init; }
    /// <summary>Another broken link of this scan, in either load order, has this row's identity and starts from another triangle.</summary>
    internal bool SharesIdentity { get; init; }
    /// <summary>Why the scan cannot say whether the load order without the mods has this row too; null when it can, or when it
    /// did not compare the two.</summary>
    internal string? NotComparedWhy { get; init; }
    internal string? RefBaseEditorId { get; init; }
    internal string? OtherBaseEditorId { get; init; }
    /// <summary>The row's record as its conflict names it: its role (navmesh, placed-ref) and its label (its cell, for a
    /// navmesh), when the row comes from a conflict file (correction 14).</summary>
    internal string? RefRole { get; init; }
    internal string? RefLabel { get; init; }
    /// <summary>The route a blocked-path row's object cuts, Skyrim-space points (route-cut's path line): drawn in the 3D
    /// view when the row opens (item 29). Null when the check recorded none.</summary>
    internal IReadOnlyList<System.Numerics.Vector3>? Route { get; init; }
    /// <summary>The stretch of <see cref="Route"/> where the check found the path closed (route-cut's <c>Closed</c>, C5): marked
    /// on the drawn path. Null when the row records none.</summary>
    internal IReadOnlyList<System.Numerics.Vector3>? RouteClosed { get; init; }
    /// <summary>Parties the row's check names besides its sides and objects (a blocked path's "placed by" plugins), for
    /// <see cref="ScanScope"/>; null when it names none.</summary>
    internal IReadOnlyList<string>? Parties { get; init; }
    /// <summary>A blocked path's second party (B1, B30): the plugin that wins the navmesh the tested path is on in the checked
    /// load order; null when the row does not record it.</summary>
    internal IReadOnlyList<string>? GroundParties { get; init; }
    /// <summary>The other plugins that edited that navmesh but do not win it (B30): said in the row's tooltip, never a party.</summary>
    internal IReadOnlyList<string>? GroundEditors { get; init; }
    /// <summary>The row's kind of issue has a second party the row does not record (B1: a blocked-path row from a scan made
    /// before the check wrote whose navmesh the path is on); <see cref="ScanScope"/> never takes such a row for the mod's own.</summary>
    internal bool SecondPartyUnknown { get; init; }
    /// <summary>Why the check could not judge this place, in plain words; null when it judged it (a blocked path row with no
    /// path to test is not an issue, items 61 (a) and 49).</summary>
    internal string? NotJudged { get; init; }
    /// <summary>A switch-on row's change, read off its sentence with the switch census's facts (item 44): its line in the
    /// lists says it (<see cref="SwitchWords"/>); null for any other row.</summary>
    internal SwitchChange? Switch { get; init; }
    internal string? ContactDescription { get; init; }
    internal IReadOnlyList<SwitchCondition> Conditions { get; init; } = [];
    internal string? StageSwitches { get; init; }
    /// <summary>Where the row stands against the checked mod (<see cref="ScanScope.Of(FindingRow)"/>), stamped as the bundle
    /// is read; a row made by hand stands as a conflict.</summary>
    internal RowScope Standing { get; init; } = RowScope.Conflict;
}

/// <summary>One reader per json-output probe (D4, "Expand into rows"), each unpacking its result into one row per entry,
/// on the entry shapes the probes write. A cell given as an editor ID (route-cut names most cells that way) is resolved through
/// <c>cellOfRef</c> (the names enrichment's cell for the row's reference); otherwise the row says it cannot open.</summary>
internal static class FindingReaders
{
    static bool IsKey(string? s) => s is not null && FormKey.TryFactory(s, out _);

    /// <summary>A route-cut row's path line: its "Route" points [x, y, z], or null when it has fewer than two.</summary>
    internal static IReadOnlyList<System.Numerics.Vector3>? RoutePoints(JsonElement e, string field = "Route")
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(field, out var r) || r.ValueKind != JsonValueKind.Array) return null;
        var pts = new List<System.Numerics.Vector3>();
        foreach (var p in r.EnumerateArray())
            if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() == 3)
                pts.Add(new System.Numerics.Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle()));
        return pts.Count >= 2 ? pts : null;
    }

    /// <summary>The plugins an entry's field names: a JSON array of names, or the text of a list ("['A.esp', 'B.esm']", as
    /// route-cut writes "By"); null when it names none.</summary>
    internal static IReadOnlyList<string>? Plugins(JsonElement e, string k)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return null;
        var names = v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                  : v.ValueKind == JsonValueKind.String ? System.Text.RegularExpressions.Regex.Matches(v.GetString()!, @"[^'"",\[\]\s]+\.(?:esp|esm|esl)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Select(m => m.Value).ToList()
                  : new List<string>();
        return names.Count > 0 ? names : null;
    }

    /// <summary>Why route-cut could not judge a place, in plain words, or null when it judged it: no path across the
    /// object's place to test ("NoLine"), or no walkable ground reaching past it ("Unjudgeable").</summary>
    internal static string? RouteNotJudged(string verdict) => verdict switch
    {
        "NoLine" => "the object stands on walkable ground, but no walking path crosses its place, so there was nothing to test it against",
        "Unjudgeable" => "no walkable ground reaches past the object, so there was no path to test",
        _ => null,
    };

    static string? S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static IEnumerable<JsonElement> List(JsonElement root, string k) =>
        root.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();

    static string Text(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText();

    internal static IReadOnlyList<FindingRow> Read(string checkId, string path) => Read(checkId, path, null);

    internal static IReadOnlyList<FindingRow> Read(string checkId, string path, Func<string, string?>? cellOfRef)
    {
        using var doc = SkyWright.Core.ScanJson.Open(path);
        var r = doc.RootElement;
        var rows = new List<FindingRow>();
        string Id(string part) => checkId + "|" + part;

        FindingRow Placed(string kind, string? refKey, string? cell, string summary, string role, string part)
        {
            string? why = null;
            if (refKey is null || !IsKey(refKey)) { why = "this row names no placed reference"; refKey = null; }
            if (!IsKey(cell))
            {
                var resolved = refKey is null ? null : cellOfRef?.Invoke(refKey);
                if (IsKey(resolved)) cell = resolved;
                else
                {
                    why ??= cell is { Length: > 0 }
                        ? $"The scan could not identify the cell named '{cell}'."
                        : "The scan did not record a cell for this object.";
                    cell = null;
                }
            }
            return new FindingRow(checkId, kind, "", "", summary, refKey, cell, cell is null || refKey is null ? why : null, role, Id(part));
        }

        FindingRow Note(string kind, string summary, string role, string why, string part) =>
            new(checkId, kind, "", "", summary, null, null, why, role, Id(part));

        void Unreadable(string key, string why)
        {
            int i = 0;
            foreach (var u in List(r, key)) rows.Add(Note(key, $"{FindingWords.KindTitle(key)}: {Text(u)}", "incomplete", why, $"{key}:{i++}"));
        }

        void Incomplete()
        {
            if (r.TryGetProperty("complete", out var c) && c.ValueKind == JsonValueKind.False)
                rows.Add(Note("incomplete", "The check ended early. Unchecked locations may still have conflicts.", "incomplete", "a statement about the whole output, not a place", "complete"));
        }

        switch (checkId)
        {
            case "geometry.declared-dependencies":
                foreach (var e in List(r, "rows"))
                    rows.Add(Placed(S(e, "verdict") ?? "dependency", S(e, "dependent"), S(e, "cellKey") ?? S(e, "cell"),
                        $"{S(e, "kind")}: {S(e, "dependent")} on host {S(e, "host")} ({S(e, "verdict")}): {S(e, "why")}", "finding", $"{S(e, "host")}|{S(e, "dependent")}|{S(e, "kind")}"));
                foreach (var e in List(r, "withheldRows"))
                    rows.Add(Placed("withheld", S(e, "dependent"), S(e, "cellKey") ?? S(e, "cell"),
                        $"withheld: {S(e, "kind")}: {S(e, "dependent")} on host {S(e, "host")}: {S(e, "why")}", "context", $"withheld|{S(e, "host")}|{S(e, "dependent")}|{S(e, "kind")}"));
                Unreadable("unreadable", "The unreadable record has no known location.");
                break;
            case "geometry.bos-overlay":
                foreach (var e in List(r, "rows"))
                    rows.Add(Placed(S(e, "status") ?? "swap", S(e, "formKey"), S(e, "cell"),
                        $"{S(e, "formKey")}: {S(e, "status")} (record base {S(e, "recordBase")}, effective {S(e, "effectiveBase")})", "finding", S(e, "formKey") ?? ""));
                Unreadable("unreadable", "The unreadable record has no known location.");
                break;
            case "geometry.route-cut":
                foreach (var e in List(r, "Rows"))
                {
                    var v = S(e, "Verdict") ?? "";
                    var role = v is "Blocked" or "LikelyBlocked" or "Clipped" ? "finding" : v == "Unjudgeable" ? "incomplete" : v == "NoThroughRoute" ? "counted, not a clash" : "context";
                    // the cell's FormKey when the check wrote it (its editor ID is for reading), and the path line it measured
                    // the row's sentence in plain words: what blocks, the room beside it, how sure (item 46); a row the
                    // check could not judge says why in plain words; the rule's own sentence stays in the rows file
                    var notTested = S(e, "NotTested") ?? RouteNotJudged(v);   // a reason of the row's own first (B13)
                    var said = v == "NoThroughRoute" ? RouteWords.NoThroughRoute(S(e, "Why")) : RouteWords.Of(e) ?? notTested ?? S(e, "Why");
                    // a measured line with no ground under it is not drawn, and the row's sentence says so (B16)
                    var placed = Placed(v, S(e, "FormKey"), S(e, "CellKey") ?? S(e, "Cell"), $"{S(e, "FormKey")} ({S(e, "Mesh")}): {said}" + (S(e, "RouteNote") is { } rn ? " " + rn : ""), role, S(e, "FormKey") ?? "")
                                 with
                                 {
                                     Parties = Plugins(e, "By"), NotJudged = notTested, RefBaseEditorId = S(e, "BaseEditorId"),
                                     // the plugins of the navmesh the path is on: the path's second party (B1); a row that does not
                                     // record it (a scan made before the check wrote it) has a second party it does not name
                                     GroundParties = Plugins(e, "GroundBy"),
                                     GroundEditors = Plugins(e, "GroundEditors"),
                                     SecondPartyUnknown = !(e.TryGetProperty("GroundBy", out var gb) && gb.ValueKind == JsonValueKind.Array && gb.GetArrayLength() > 0),
                                 };
                    rows.Add(RoutePoints(e) is { } route ? placed with { Route = route, RouteClosed = RoutePoints(e, "Closed") } : placed);
                }
                break;
            case "state.switch-census":
                foreach (var e in List(r, "switches"))
                    rows.Add(Placed("switch", S(e, "key"), S(e, "cellKey") ?? S(e, "cell"), $"{S(e, "edid")} ({S(e, "key")}) in {S(e, "cell")}, owned by {S(e, "owner")}", "finding", S(e, "key") ?? ""));
                {
                    int i = 0;
                    foreach (var e in List(r, "jointFlips"))
                        rows.Add(Note("joint flip", $"{FindingWords.QuestStage(S(e, "stage"))} flips {string.Join(", ", List(e, "switches").Select(Text))}", "context",
                                      "This quest stage can affect objects in multiple places.", $"flip:{i++}"));
                }
                Unreadable("unreadable", "The unreadable record has no known location.");
                break;
            case "loadability.masters-and-order":
                Unreadable("walkFailures", "The check could not identify a record.");
                {
                    int i = 0;
                    foreach (var e in List(r, "unreadableRecords"))
                        rows.Add(Note("unreadable record", $"unreadable: {S(e, "FormKey")}: {S(e, "why")}", "incomplete", "The check could not identify the record’s cell.", $"unreadable:{i++}"));
                }
                Unreadable("limits", "This limit applies to the whole check.");
                {
                    int i = 0;
                    foreach (var e in List(r, "unmeasured"))
                        rows.Add(Note("unmeasured", $"unmeasured {S(e, "extent")}: {S(e, "why")}", "context", "This describes part of the load order the check skipped.", $"unmeasured:{i++}"));
                }
                Incomplete();
                break;
            case "geometry.fixture-empty-space":
                foreach (var e in List(r, "Rows"))
                    rows.Add(Placed("empty space", S(e, "FormKey"), S(e, "Cell"), $"empty space at {S(e, "FormKey")}", "finding", S(e, "FormKey") ?? ""));
                break;
            default:
                throw new InvalidOperationException($"no Findings reader reads {checkId}'s json output; its rows cannot be shown.");
        }
        return rows;
    }
}

/// <summary>The cells the session can load (the worklist): the Conflicts tab's cells first, its top row's first, then
/// every cell a clickable Findings row names.</summary>
internal static class SessionCells
{
    internal static IReadOnlyList<string> From(IEnumerable<string?> conflictCells, IEnumerable<string?> findingCells)
    {
        var cells = new List<string>();
        foreach (var c in conflictCells.Concat(findingCells))
            if (c is { Length: > 0 } && !cells.Contains(c, StringComparer.OrdinalIgnoreCase)) cells.Add(c);
        return cells;
    }
}

/// <summary>A ranked Findings row.</summary>
internal sealed record RankedFinding(int Rank, FindingRow Row, bool InvolvesTarget, string NewLabel, int Severity);

/// <summary>A Findings row's line on the Findings list, for every check: its own sentence first, so the part a narrow list
/// shows says what the row is (record checks review finding U2-F1), then whether it is new, its role and its check. In a
/// manual run's bundle opened on its review arm, "new on this arm" reads "new with the selected mods", which is what that arm is.</summary>
internal static class FindingWords
{
    /// <summary>A Findings row as the Other issues list shows it: its sentence, then what a modder needs to know about it:
    /// whether it is new with the selected mods or was there before (or could not be compared), a role other than a plain
    /// finding (such as incomplete), and whether it opens in the 3D view. The check is named by the list's check lines.</summary>
    internal static string Line(RankedFinding f, bool manual)
    {
        string isNew = f.Row.NewOnArm switch
        {
            true => manual ? "new with the selected mods" : "new with the mods checked",
            false => "was there before",
            null when f.Row.NotComparedWhy is { } unknown => unknown,
            null => manual ? "not compared with the load order without the selected mods" : "not compared with the load order without the mods checked",
        };
        var parts = new List<string> { isNew };
        if (f.Row.Role is { Length: > 0 } role && role != "finding") parts.Add(role);
        parts.Add(f.Row.Opens ? "opens in the 3D view" : "does not open in the 3D view");
        // B30: the navmesh's other editors, which do not decide the ground (its winner is the row's party)
        if (f.Row.GroundEditors is { Count: > 0 } ge)
            parts.Add($"the navmesh is also edited by {string.Join(", ", ge)}" + (f.Row.GroundParties is { Count: > 0 } gw ? $", but {string.Join(", ", gw)} wins it" : ""));
        // the row's number is on the row itself; its detail does not repeat it (correction 14)
        return $"{f.Row.Summary}   ({string.Join("; ", parts)})";
    }

    /// <summary>A row as the lists name it: only what takes part (the object, by its base's EditorID or its model's name
    /// when the row's sentence gives one, and the two mods); the sentence is behind the row's toggle (item 28). The lists
    /// put the row's number within its section in front (correction 13).</summary>
    internal static string Participants(FindingRow r) => Participants(r, false);

    /// <summary>The lines of one section: each row as <paramref name="line"/> names it, short; rows that would read the same
    /// as another name their objects with their IDs too (withIds), so no row duplicates another in what it shows (item 46).</summary>
    internal static IReadOnlyList<string> Lines<T>(IReadOnlyList<T> rows, Func<T, bool, string> line)
    {
        var plain = rows.Select(r => line(r, false)).ToList();
        var twice = plain.GroupBy(s => s, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return rows.Select((r, i) => twice.Contains(plain[i]) ? line(r, true) : plain[i]).ToList();
    }

    /// <summary><see cref="Participants(FindingRow)"/>, its objects named with their IDs when <paramref name="withIds"/>.</summary>
    internal static string Participants(FindingRow r, bool withIds)
    {
        string mods = HarnessShared.NavmeshRowWords.Mods(r.A, r.B);
        // a navmesh is named as one in every section, with its cell's name where the row gives it (correction 14); the
        // navmesh its edges link to is not a second object
        if (r.RefKey is { } nk && (r.RefRole == "navmesh" || NavmeshIn(nk, r.Summary)))
            return HarnessShared.NavmeshRowWords.Line(nk, r.RefLabel, r.Summary, r.OtherKey, r.OtherTriangle, mods);
        // a switch-on row says what switches, how and by which switch (item 44)
        if (r.Switch is { } sw) return SwitchWords.Line(r, sw, withIds);
        // a row that holds both objects names them as a clash row does; its mods are in its sentence
        if (r.RefKey is { } a && r.OtherObject is { } b)
            return $"{Object(a, r.RefBaseEditorId ?? EditorIdIn(a, r.Summary), withIds)}  ·  {Object(b, r.OtherBaseEditorId ?? EditorIdIn(b, r.Summary), withIds)}";
        // one object: by its base's EditorID as an Overlap row names it, else what its sentence calls it (item 46)
        string? who = r.RefKey is { } k ? r.RefBaseEditorId is { Length: > 0 } ed ? Object(k, ed, withIds) : Named(k, r.Summary) : null;
        if (r.Edits.Count > 0) return $"{who ?? r.RefKey}  ·  {LostEditWords.Lead(r.A, r.B, r.Edits, r.CheckId == SkyWright.Engine.LostEditRule.CellsCheck)}";
        return who is null ? (mods.Length > 0 ? mods : Untied(r)) : mods.Length > 0 ? $"{who}  ·  {mods}" : who;
    }

    /// <summary>A row that names no placed object and no mods (a record the check could not read, a statement about its
    /// scope): its kind and a short identifier, the first FormKey its sentence names or else its place in the check's own
    /// list; never its whole sentence, which is behind the row's toggle (correction 5).</summary>
    static string Untied(FindingRow r)
    {
        // a joint flip names its quest and stage, never its place in the probe's list (correction 8)
        if (r.Kind == "joint flip" && System.Text.RegularExpressions.Regex.Match(r.Summary, @"^quest (.+), stage (\d+) flips") is { Success: true } js)
            return $"Switched together by quest {js.Groups[1].Value}, stage {js.Groups[2].Value}";
        string title = KindTitle(r.Kind);
        var key = System.Text.RegularExpressions.Regex.Match(r.Summary, @"\b[0-9A-Fa-f]{6}:[^\s:;,()\[\]]+\.(?:esm|esp|esl)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (key.Success) return $"{title} {key.Value}";
        // the reader's part key ends ":N" for the Nth entry of a list (FindingReaders' Note rows), counted from 0
        var at = System.Text.RegularExpressions.Regex.Match(r.Identity, @":(\d+)$");
        return at.Success && int.TryParse(at.Groups[1].Value, out var n) ? $"{title} {n + 1}" : title;
    }

    /// <summary>switchprobe's joint-flip key ("QuestEditorID:stage") in words: "quest SwQ, stage 10".</summary>
    internal static string QuestStage(string? key)
    {
        int c = key?.LastIndexOf(':') ?? -1;
        return c > 0 && int.TryParse(key![(c + 1)..], out var n) ? $"quest {key[..c]}, stage {n}" : $"quest stage {key}";
    }

    /// <summary>An object as the lists name it: its base's EditorID and the plugin of its FormKey (its whole FormKey when
    /// <paramref name="withId"/>), else its FormKey (the one spelling clash rows and finding rows share).</summary>
    internal static string Object(string key, string? editorId, bool withId = false) =>
        editorId is { Length: > 0 } ? $"{editorId} ({(withId ? key : key[(key.IndexOf(':') + 1)..])})" : key;

    internal static bool NavmeshIn(string key, string summary)
    {
        int i = summary.IndexOf(key, StringComparison.Ordinal);
        return i >= 0 && summary[..i].EndsWith("navmesh ", StringComparison.Ordinal);
    }

    /// <summary>The EditorID a row's sentence gives right after <paramref name="key"/> ("[Static EditorID]"), or null.</summary>
    static string? EditorIdIn(string key, string summary)
    {
        int i = summary.IndexOf(key, StringComparison.Ordinal);
        return i >= 0 && System.Text.RegularExpressions.Regex.Match(summary[(i + key.Length)..], @"^ \[\w+ ([^\]]+)\]") is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// <summary>A reference by what its row's own sentence calls it: "[Static EditorID]" or "(path\model.nif)" right after
    /// its FormKey, or a navmesh; else its FormKey alone.</summary>
    static string Named(string key, string summary)
    {
        int i = summary.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return key;
        if (summary[..i].EndsWith("navmesh ", StringComparison.Ordinal)) return "navmesh " + key;
        var after = summary[(i + key.Length)..];
        if (System.Text.RegularExpressions.Regex.Match(after, @"^ \[\w+ ([^\]]+)\]") is { Success: true } m) return $"{m.Groups[1].Value} ({key})";
        if (System.Text.RegularExpressions.Regex.Match(after, @"^ \((?:[^)]*[\\/])?([^\\/)]+)\.nif\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } n)
            return $"{n.Groups[1].Value} ({key})";
        return key;
    }

    /// <summary>A row's kind of issue as the lists head its section, in a modder's words (item 28).</summary>
    internal static string KindTitle(string kind) => kind.Split('@')[0] switch
    {
        // a switch's rows head their section with the check's own name, on both tabs (item 44: one owner, true for on and off)
        "STATE-CONTACT" or "STATE-ROUTE" or "STATE-OVERLAP" => ProbeNames.Of("state.conditional-geometry"),
        "Blocked" => "Path blocked",
        "LikelyBlocked" => "Path likely blocked",
        // route-cut's NoLine (DetectorModel.RouteCut): on walkable ground, but not on a corridor whose path line the rule
        // can test (open ground, a dead end, a junction, an island), so whether it blocks NPCs was not tested (correction 7)
        "NoLine" => "Where NPCs walk, blocking not tested",
        "Unjudgeable" => "Could not be judged",
        "NoThroughRoute" => "No through route here",
        "OVERLAP" => "Overlap",
        "CONTACT" => "Floating",
        "SPLIT" => "Quest's characters or objects moved apart",
        QuestObjectRows.LeftKind => "Object of a quest objective left behind",
        "QUEST-TARGET-DELETED" => "Quest's object deleted",
        "DOOR-PAIR" => "Door no longer leads back",
        "DOOR-ARRIVAL-POINT" => "Arrival point left behind by a moved door",
        // the rows that name no place (FindingReaders' notes), whose own codes are internal words
        "unreadable" or "walkFailures" => "Could not be read",
        "unreadable record" => "Record could not be read",
        "unmeasured" => "Not measured",
        "limits" => "Limits of the check",
        "incomplete" => "Part left unchecked",
        "joint flip" => "Switched together by a quest stage",
        // the navmesh check's kinds, and any kind with no words of its own
        var k => HarnessShared.NavmeshRowWords.KindTitle(k),
    };
}

/// <summary>'s Findings ranking, first difference wins: 1 names a target; 2 new on the review arm before
/// not new before not compared; 3 the check's evidence grade; 4 physical half holds before unmeasured before anything
/// else (conflict rows); 5 severity by the reference's base type; 6 checkId, then identity.</summary>
internal static class FindingRanking
{
    static readonly string[] Grades = { "record-fact", "calibrated-inference", "engine-observation", "supplied-media" };

    internal static IReadOnlyList<RankedFinding> Rank(IEnumerable<FindingRow> rows, SeverityTable? sev)
    {
        return rows.Select(r =>
        {
            bool target = ScanScope.Mods(r.Standing);   // W1f (WC-2): the row's stamped standing, the counts' one answer
            int ng = r.NewOnArm switch { true => 0, false => 1, null => 2 };
            int eg = Array.IndexOf(Grades, r.EvidenceStrength); if (eg < 0) eg = Grades.Length;
            int pg = r.Physical switch { PhysicalState.Holds => 0, PhysicalState.Unmeasured or null => 1, _ => 2 };
            int w = sev?.Of(r.Kind, r.BaseType).Weight ?? 0;
            return (r, target, ng, eg, pg, w);
        })
        .OrderByDescending(x => x.target).ThenBy(x => x.ng).ThenBy(x => x.eg).ThenBy(x => x.pg).ThenByDescending(x => x.w)
        .ThenBy(x => x.r.CheckId, StringComparer.Ordinal).ThenBy(x => x.r.Identity, StringComparer.Ordinal)
        .Select((x, i) => new RankedFinding(i + 1, x.r, x.target, x.ng switch { 0 => "new on this arm", 1 => "not new", _ => "not compared" }, x.w))
        .ToList();
    }
}

/// <summary>New on the review arm (L2). The created rows are the differential's own credit of the arm's emit against the
/// baseline's (<see cref="DifferentialRows"/>, conflictdiff's rule: on the arm, not on the baseline, holding), every one of
/// them, not the receipt's capped examples. How many of those are a new defect, attributed or unmeasured needs the reverse
/// measurement, which ordersweep owns: those counts are read from its diff receipt, never recomputed here.</summary>
internal static class ReviewCredit
{
    internal sealed record Tally(int Created, int NewDefect, int Unmeasured, IReadOnlySet<string> CreatedIds);

    internal static IReadOnlySet<string> CreatedIds(ConflictFile baseFile, ConflictFile reviewFile)
    {
        var c = DifferentialRows.Credit(baseFile, reviewFile);
        return c.Outcome.Where(kv => kv.Value == CreditOutcome.Created).Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static Tally Counts(string diffReceipt, string baseEmit, string reviewEmit)
    {
        var ids = CreatedIds(ConflictIo.Read(baseEmit), ConflictIo.Read(reviewEmit));
        using var d = JsonDocument.Parse(File.ReadAllText(diffReceipt));
        var cr = d.RootElement.GetProperty("orderEvaluation").GetProperty("created");
        return new Tally(ids.Count, cr.GetProperty("newDefect").GetInt32(), cr.GetProperty("unmeasured").GetInt32(), ids);
    }
}
