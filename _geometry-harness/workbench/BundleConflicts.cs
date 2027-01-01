using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using HarnessShared;

namespace Workbench;

/// <summary>Which cell a row opens in. A reference filed in a worldspace's persistent cell (the names enrichment marks it
/// <c>!persistent</c>) is drawn in the grid cell its position falls in, never in the persistent container, so a pair opens
/// in its other reference's cell when that one has a cell of its own (the rule of capture_acquire.physical_cell, in
/// _geometry-harness/capture_acquire.py: keep the two together); otherwise the
/// row has no cell to open, and says why.</summary>
internal static class CellRule
{
    internal const string PersistentWhy = "its reference is filed in its worldspace's persistent cell, which is not built as one cell";
    internal static bool Persistent(string? cell) => cell is not null && cell.EndsWith("!persistent", StringComparison.OrdinalIgnoreCase);
    internal static string? Drawable(string? cell, string? other) => !Persistent(cell) ? cell : other is not null && !Persistent(other) ? other : null;

    /// <summary>Where a pair of placed objects is, the same for the pair in either order (item 34's one clash, one row): the
    /// cells of the two that can be drawn, persistent cells left out, lower case and sorted; null when neither can be.</summary>
    internal static string? PairKey(string? cell, string? other)
    {
        var drawn = new[] { cell, other }.Where(c => c is { Length: > 0 } && !Persistent(c)).Select(c => c!.ToLowerInvariant()).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        return drawn.Count == 0 ? null : string.Join("+", drawn);
    }
}

/// <summary>One row of the Conflicts tab: one row identity of a placed-object check's emit, as conflictdiff keys it
/// (<see cref="ConflictIo.RowIdentity"/>: one per Necessary record), with what the bundle says about its two references.</summary>
internal sealed record ConflictRow(
    string Identity, string CheckId, string Kind, string A, string B, string Summary,
    string RefKey, string? OtherKey, PhysicalState? Physical,
    string? Cell, string? RefBaseType, string? RefBaseEditorId, string? OtherBaseType, string? OtherBaseEditorId,
    string EvidenceStrength, bool? NewOnArm, MeshCause? Mesh = null)
{
    /// <summary>Where the two objects are, by <see cref="CellRule.PairKey"/>; the cell part of item 34's fold key.</summary>
    internal string? PairCells { get; init; }
    /// <summary>An overlap row's measured depth in game units; null on other checks' rows and where it was not measured.</summary>
    internal float? Depth { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal IReadOnlyList<PlacementEvidence> History { get; init; } = [];
    /// <summary>A lighting row's own facts (class, verdict, scene, where the view opens); null on every other check's row.</summary>
    internal LightDetail? Light { get; init; }
    internal FindingRow? SwitchFinding { get; init; }
    /// <summary>On a floating object that a quest objective points at: the quest check's own sentence (<see cref="QuestObjectRows.Join"/>).</summary>
    internal string? QuestNote { get; init; }
    internal OcclusionWitness? Occlusion { get; init; }
    internal IReadOnlyList<OcclusionWitness> ObserverViews { get; init; } = [];
    /// <summary>Where the row stands against the checked mod (<see cref="ScanScope.Of(ConflictRow)"/>), stamped as the bundle
    /// is read; a row made by hand stands as a conflict.</summary>
    internal RowScope Standing { get; init; } = RowScope.Conflict;
    /// <summary>W1d: when the scan cannot say whether the load order without the mods has this row too
    /// (<see cref="NewOnArm"/> null on an arm compared with it), why, in a modder's words; null otherwise.</summary>
    internal string? NotComparedWhy { get; init; }
    /// <summary>For a row a mod folder's mesh alone creates (<see cref="Mesh"/> set): what happens, in a modder's words.</summary>
    internal string? MeshSentence => Mesh is not { } m ? null
        : Kind == "CONTACT"
            ? $"The mesh {m.Folder} provides ({string.Join(", ", m.Swapped.Select(s => s.Model).Distinct())}) leaves this object resting on nothing; "
              + $"without {m.Folder} the next mesh in priority order is used and it rests where {m.PlacedBy[0]} placed it."
            : $"The mesh {m.Folder} provides for this object ({string.Join(", ", m.Swapped.Select(s => s.Model).Distinct())}) makes it pass through "
              + $"an object {A} places; without {m.Folder} the next mesh in priority order is used and they do not touch.";
}

/// <summary>A verified evaluation bundle, read for the Conflicts tab (DESIGN.md section 3). The bundle is verified by
/// the run engine's own verb (<c>verify-bundle DIR --out FILE</c>, see <see cref="RunEngine"/>) and every file a receipt names is read
/// from the path that verb resolved and checked (<c>receiptOutputs</c> in its verdict), never from a guessed root.
/// Anything the app cannot read that way is refused in one sentence.</summary>
/// <summary>A ticked check's state on the arm: ran (with its rows), rejected, blocked, not-applicable, and why. In a manual
/// run's bundle <paramref name="Rows"/> counts the rows reported (new on the arm, or not compared) and
/// <paramref name="Before"/> the rows the setup without the selected mods has too, which are not reported.</summary>
internal sealed record CheckStatus(string CheckId, string State, int? Rows, string? Why, int? Before = null)
{
    /// <summary>Lines the check adds to its status (the lighting check: each held class's count and what it waits on, the over-limit count).</summary>
    internal IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();
    /// <summary>The receipt's own execution status (the scan's reason, as the ledger writes it); "" when it states none.</summary>
    internal string Execution { get; init; } = "";
    /// <summary>For an access check that ran: its line in the joined file's own words (<see cref="AccessTally.LineWords"/>),
    /// printed in place of a count of rows, which it has none of.</summary>
    internal string? Said { get; init; }
    /// <summary>What a check that ran needs the modder to do before its result can be relied on (the swap check: Base Object
    /// Swapper is missing); its line says it whole, in the colour for something to act on.</summary>
    internal string? Warning { get; init; }
    /// <summary>Of <see cref="Rows"/>, the rows that are the checked mod's own issues (listed only under "Everything"; 0 in
    /// the default choice). <see cref="Rows"/> less these are its conflicts with the load order.</summary>
    internal int Own { get; init; }
    /// <summary>R64: how many of <see cref="Own"/>'s rows are among <see cref="Rows"/> (the rest are counted, not listed).</summary>
    internal int OwnShown { get; init; }
    /// <summary>Places the check could not judge (never rows, items 61 (a) and 49), and why, for the one "Not tested" line.</summary>
    internal int NotTested { get; init; }
    internal string? NotTestedWhy { get; init; }
    /// <summary>Rows that cannot be sorted (B1, <see cref="RowScope.Unsorted"/>): listed among <see cref="Rows"/> under
    /// "Everything" (<see cref="UnsortedListed"/>); in the default choice not listed, and said in one line.</summary>
    internal int Unsorted { get; init; }
    internal bool UnsortedListed { get; init; }
    /// <summary>B21: it judged records but compared no field (<see cref="CheckCoverage"/>): it says "nothing compared", never "nothing found".</summary>
    internal bool ComparedNothing { get; init; }
    /// <summary>Explanation of a rejected record check, bound by verify-bundle to its receipt and output.</summary>
    internal string? ExclusionReason { get; init; }
    /// <summary>R32: why it compared nothing, from its own coverage counts (<see cref="CheckCoverage.NothingComparedReason(JsonElement)"/>).</summary>
    internal string? ComparedNothingWhy { get; init; }
    /// <summary>O4b-2: its search stopped before it had searched everywhere (the search for wrongly hidden objects, whose
    /// result says so): with no row it says "nothing found so far, search not finished", never "nothing found".</summary>
    internal bool Unfinished { get; init; }
    /// <summary>O6-4: its search had nowhere to look (the search for wrongly hidden objects, whose result says so): with
    /// no row it says "nowhere to look", never "nothing found" and never "search not finished".</summary>
    internal bool Nowhere { get; init; }
}

/// <summary>A check's rows in words: in a manual run, how many are new with the selected mods and how many were there before.</summary>
internal static class CheckStatusWords
{
    internal static string SurfaceLine(IReadOnlyList<CoverageLine>? coverage)
    {
        var changes = coverage?.FirstOrDefault(c => c.Population == "state-overlap changed obstructing references");
        var pairs = coverage?.FirstOrDefault(c => c.Population == "state-overlap placed surface pairs");
        if (changes == null || pairs == null) return "This scan saved no surface measurements for switch changes.";
        var parts = new List<string> { $"Placed surfaces measured for {changes.Judged:N0} changes across switch conditions. {pairs.Judged:N0} pairs checked." };
        if (coverage?.FirstOrDefault(c => c.Population == "joint switch requests")?.Note is { Length: > 0 } stageNote)
            parts.Add(stageNote);
        if (changes.UnjudgeableTotal > 0)
        {
            // The counts inside a saved reason describe shapes in one mesh. Count the
            // affected changes once, including those with both pose and geometry gaps.
            static string Cause(string reason)
            {
                bool pose = reason.Contains("unsupported live pose", StringComparison.Ordinal);
                bool partial = reason.Contains("unreadable vertices", StringComparison.Ordinal)
                    || reason.Contains("incomplete triangles", StringComparison.Ordinal)
                    || reason.Contains("decode no vertices", StringComparison.Ordinal);
                return (pose, partial) switch
                {
                    (true, true) => "the position in game is uncertain and the model has incomplete geometry",
                    (true, false) => "the position in game is uncertain",
                    (false, true) => "the model has incomplete geometry",
                    _ => reason.TrimEnd('.')
                };
            }
            parts.Add(changes.UnjudgeableTotal == 1 ? "SkyWright could not check 1 more change."
                : $"SkyWright could not check {changes.UnjudgeableTotal:N0} more changes.");
            foreach (var group in changes.Unjudgeable!.Where(pair => pair.Value > 0).GroupBy(pair => Cause(pair.Key)))
                parts.Add($"For {group.Sum(pair => pair.Value):N0}, {group.Key}.");
        }
        if (changes.SetAside?.GetValueOrDefault("OnlyEditorMarkers") is > 0 and var skipped)
            parts.Add($"{skipped:N0} changes involved only editor markers.");
        if (pairs.UnjudgeableTotal > 0)
        {
            // Each saved reason in a modder's words. A reason this does not know is shown as saved and never called a
            // geometry fault: a pair too large for the scan's limits or behind an unread switch has whole models.
            static string PairCause(string reason) => reason switch
            {
                "self_intersecting_or_self_touching_mesh" => "involved a model that touches or cuts through itself",
                "inconsistent_surface_orientation" => "involved faces pointing in inconsistent directions",
                "the enable chain could not be resolved" => "depended on a switch SkyWright could not follow",
                "the pair lacks two eligible placed models" => "lacked a usable model for one of the two objects",
                _ when reason.Contains("budget", StringComparison.Ordinal) || reason.Contains("time", StringComparison.OrdinalIgnoreCase)
                    => "were too large to compare within this scan's limits",
                _ when reason.Contains("empty_mesh", StringComparison.Ordinal) || reason.Contains("null_mesh", StringComparison.Ordinal)
                    => "had a model with no surface to compare",
                _ when reason.Contains("unreadable vertices", StringComparison.Ordinal) || reason.Contains("incomplete triangles", StringComparison.Ordinal)
                    || reason.Contains("decode no vertices", StringComparison.Ordinal) => "had incomplete geometry",
                _ => $"could not be compared ({reason.TrimEnd('.')})"
            };
            var reasons = pairs.Unjudgeable!.Where(g => g.Value > 0).GroupBy(g => PairCause(g.Key))
                .Select(g => $"{g.Sum(x => x.Value):N0} {g.Key}");
            parts.Add($"SkyWright could not check {pairs.UnjudgeableTotal:N0} more pairs. {string.Join(". ", reasons)}.");
        }
        if (pairs.Note is { Length: > 0 } note) parts.Add(note);
        return string.Join(" ", parts);
    }

    internal static List<string> ContactLines(CoverageLine? contacts)
    {
        if (contacts?.Unjudgeable is not { } gaps || !gaps.TryGetValue("Unmeasured", out long count) || count < 0)
            return ["Contact coverage was not recorded."];
        string note = contacts.Note?.Trim() ?? "";
        // Older saved results named the internal primitive type or implied a broken installation.
        const string shape = "a nearby invisible marker has a shape SkyWright cannot measure";
        note = note.Replace("a nearby PortalBox is outside the level box check", shape, StringComparison.Ordinal)
                   .Replace("a nearby Sphere is outside the level box check", shape, StringComparison.Ordinal)
                   .Replace(shape + " or " + shape, shape, StringComparison.Ordinal)
                   .Replace("this collision layer lacks a measurement", "this kind of invisible box has no recorded measurement", StringComparison.Ordinal)
                   .Replace("box collision data was missing", "this scan received no measurements of which invisible boxes can support items", StringComparison.Ordinal);
        // The v10 note repeats the count's caveat and names an internal JSON field.
        if (note.StartsWith("Some support changes could not be assessed because a nearby collision primitive might still support the item.", StringComparison.Ordinal))
            note = "A nearby collision shape might still support the item.";
        if (count == 0) return note.Length > 0 ? [note] : contacts.Judged == 0 ? ["No contacts to assess."] : [];
        string message = count == 1 ? "1 contact could not be assessed." : $"{count:N0} contacts could not be assessed.";
        return [note.Length > 0 ? message + " " + note : message];
    }

    internal static string Rows(CheckStatus c) => c.Said ?? Punctuate(c, (c.Before is { } b
        ? $"{c.Rows} new with the selected mods; {b} already there without them (not listed)"
        : $"{c.Rows} row(s)") + (c.OwnShown > 0 ? $", {c.OwnShown} of them in the mod itself" : "") + (c.Own > c.OwnShown ? $"; {c.Own - c.OwnShown} {(c.OwnShown > 0 ? "more " : "")}in the mod itself (not listed)" : "") + (c.UnsortedListed && c.Unsorted > 0 ? $", {c.Unsorted} of them not sorted" : "")
        + string.Concat(c.Lines.Select(l => "; " + l)) + (c.ComparedNothing ? "; " + (c.ComparedNothingWhy ?? CheckCoverage.NothingComparedWhy) : ""));

    static string Punctuate(CheckStatus c, string line) => c.CheckId == SwitchWords.CheckId
        ? line.Replace(".; ", ". ", StringComparison.Ordinal).Replace("; ", ". ", StringComparison.Ordinal) : line;

    /// <summary>A check that ran, as its line on the Other issues list says it: how many are new, or found; the counts
    /// behind it (<see cref="Rows"/>) are in the line's tooltip (feedback item 27).</summary>
    internal static string Short(CheckStatus c, int held = 0)
    {
        if (c.Said is { } said) return said;
        return Punctuate(c, Counts(c, held));
    }

    static string Counts(CheckStatus c, int held) =>
        c.CheckId == SwitchWords.CheckId && c.Rows == 0 && c.Lines.Count > 0 && held == 0 && c.Own == 0 && c.Unsorted == 0
            ? (c.Before is null ? "0 findings. " : "0 new findings. ") + string.Join(" ", c.Lines) :
        c.Rows == 0 && c.Lines.Any(l => l.StartsWith("coverage ", StringComparison.Ordinal)) ? string.Join(" · ", c.Lines) :
        Word(Math.Max(0, (c.Rows ?? 0) - c.OwnShown - (c.UnsortedListed ? c.Unsorted : 0)), c.Own, c.Unsorted, held,
             c.Before is not null, c.ComparedNothing, unfinished: c.Unfinished, nowhere: c.Nowhere) + string.Concat(c.Lines.Select(l => "; " + l));

    /// <summary>O4b-2: a search that stopped before it had searched everywhere never reads as a whole answer. With no row
    /// of any kind it says <see cref="NothingSoFar"/>; where no count is known (a scan whose results are not open) only
    /// <see cref="SearchNotFinished"/>. Neither names Continue: the word is said wherever the check is listed, also where
    /// Continue is not offered; the check's own lines and the line under the buttons say what Continue does.</summary>
    internal const string SearchNotFinished = "search not finished", NothingSoFar = "nothing found so far, " + SearchNotFinished;

    /// <summary>O6-4: a search that had nowhere to look (the ticked mods place nothing outdoors) is ended, not unfinished:
    /// searching again finds the same, so it is never said to be unfinished and Continue is not offered for it. With no
    /// row it says this wherever the check is listed; the check's own line says why
    /// (<see cref="OcclusionRows.SearchLeft"/>).</summary>
    internal const string NowhereToLook = "nowhere to look";

    /// <summary>R64: the one word for a finished check, on its tube (<see cref="ScanPipeline.DoneWord"/>), its Other issues
    /// line (<see cref="Short"/>) and in the tally: every row it holds, of any standing, said by what it is: clashes to
    /// review (new, in a manual run), rows in the mod itself, rows that could not be sorted, rows held in a row on In the
    /// world. Only a check with no row at all says it found nothing, compared nothing, or could not read its counts; and one
    /// whose search is <paramref name="unfinished"/> says nothing was found so far, never that nothing was found; one whose
    /// search had <paramref name="nowhere"/> to look says that.</summary>
    internal static string Word(int found, int own, int unsorted, int held, bool before, bool comparedNothing, bool countsUnread = false, bool unfinished = false, bool nowhere = false)
    {
        static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        var parts = new List<string>();
        if (found > 0) parts.Add($"{N(found)} {(before ? "new" : "to review")}");
        if (own > 0) parts.Add($"{N(own)} {OwnWords}");
        if (unsorted > 0) parts.Add($"{N(unsorted)} {UnsortedWords}");
        if (held > 0) parts.Add($"{N(held)} {HeldWords}");
        if (parts.Count > 0) return string.Join(", ", parts);
        return Class(found, own, unsorted, held, comparedNothing, countsUnread, unfinished, nowhere) switch
        {
            CheckClass.Unread => CheckCoverage.CountsUnread,
            CheckClass.Nowhere => NowhereToLook,
            CheckClass.Unfinished => NothingSoFar,
            CheckClass.ComparedNothing => CheckCoverage.NothingCompared,
            _ => before ? "nothing new" : "nothing found",
        };
    }

    /// <summary>V3-1: what a finished check found, the one rule the tube and the Other issues line (<see cref="Word"/>), the
    /// tally and the finished line (<see cref="StartPage.TallyLine"/>, <see cref="StartPage.WithClashes"/>) all sort it by:
    /// clashes to review; no clash but rows of another kind (the mod's own, not sortable, or held in another check's row);
    /// nothing; nothing compared; counts that could not be read; or (O4b-2) no row so far from a search that is not
    /// finished, which is never counted as nothing; or (O6-4) no row from a search that had nowhere to look, which is
    /// counted neither as nothing nor as not finished.</summary>
    internal enum CheckClass { Clashes, OtherRows, Nothing, ComparedNothing, Unread, Unfinished, Nowhere }

    internal static CheckClass Class(int found, int own, int unsorted, int held, bool comparedNothing, bool countsUnread, bool unfinished = false, bool nowhere = false) =>
        found > 0 ? CheckClass.Clashes : own > 0 || unsorted > 0 || held > 0 ? CheckClass.OtherRows
        : countsUnread ? CheckClass.Unread : comparedNothing ? CheckClass.ComparedNothing : nowhere ? CheckClass.Nowhere
        : unfinished ? CheckClass.Unfinished : CheckClass.Nothing;

    const string OwnWords = "in the mod itself", UnsortedWords = "could not be sorted", HeldWords = "held in a row on In the world";

    /// <summary>V3-1: the tally's words for checks of <see cref="CheckClass.OtherRows"/>, naming only the kinds of row they
    /// hold, in <see cref="Word"/>'s words: "found no clash to review, only rows in the mod itself or that could not be sorted".</summary>
    internal static string OtherRowsWords(bool own, bool unsorted, bool held)
    {
        var kinds = new List<string>();
        if (own) kinds.Add(OwnWords);
        if (unsorted) kinds.Add("that " + UnsortedWords);
        if (held) kinds.Add(HeldWords);
        return "found no clash to review, only rows " + (kinds.Count <= 1 ? string.Concat(kinds) : string.Join(", ", kinds.Take(kinds.Count - 1)) + " or " + kinds[^1]);
    }
}

internal sealed class BundleConflicts
{
    /// <summary>Each row's own sentence by its identity (DifferentialRows' keying): two rows on one record, such as two
    /// fields of one record a mod's change lost, each keep theirs. The first row of an identity gives it.</summary>
    /// <summary>The triangle of the other navmesh a row's edge link names (its first alternative's), by row id: what tells
    /// apart the rows of one navmesh whose links lead to the same other navmesh (item 46's duplicate rows).</summary>
    internal static Dictionary<string, int> LinkTriangleById(ConflictFile file)
    {
        var by = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in file.Conflicts)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            if (c.Alternative is not { Count: > 0 } alt2 || alt2[0].Triangle is not { } part) continue;
            foreach (var r in c.Necessary) by.TryAdd(ConflictIo.RowIdentity(c.Kind, r.FormKey, other, c.A, part), part);
        }
        return by;
    }

    internal static Dictionary<string, string> SummariesById(ConflictFile file)
    {
        var by = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in file.Conflicts)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            int? part = c.Alternative is { Count: > 0 } alt2 ? alt2[0].Triangle : null;
            foreach (var r in c.Necessary) by.TryAdd(ConflictIo.RowIdentity(c.Kind, r.FormKey, other, c.A, part), c.Summary);
        }
        return by;
    }

    /// <summary>R69: a check's receipt as JSON, or one plain sentence (the openers show <see cref="InvalidOperationException"/>s)
    /// when it is not JSON or cannot be read, never an exception the opener does not catch.</summary>
    internal static JsonDocument ReceiptJson(string path)
    {
        try { return JsonDocument.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var file = Path.GetFileName(path);
            throw new InvalidOperationException($"the scan's record of {file.Split("__")[0]} ({file}) is not readable ({ex.Message.TrimEnd('.')}); scan again to rewrite it.", ex);
        }
    }

    /// <summary>A receipt the AI-side evaluation imported (its adapter kind is mcp-import), or false when it cannot be read.</summary>
    static bool ImportedReceipt(string path)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(path));
            return d.RootElement.TryGetProperty("adapter", out var a) && a.ValueKind == JsonValueKind.Object
                   && a.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "mcp-import";
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>W1d: why a lighting or occlusion row's presence without the mods is not known.</summary>
    internal const string NeverCompared = "its check does not compare your load order with and without the mods";
    internal static readonly string[] PlacedChecks = { "geometry.object-overlap", "geometry.placement-contact", "geometry.fixture-empty-space", "geometry.load-door", LightRows.CheckId, OcclusionRows.CheckId };

    internal required string Dir { get; init; }
    internal required string PlanId { get; init; }
    internal required string Arm { get; init; }
    internal required IReadOnlyList<string> Targets { get; init; }
    /// <summary>The checked mod's scope the rows were stamped with; null on a bundle made by hand.</summary>
    internal ScanScope? Scope { get; init; }
    /// <summary>When these results were made, and the digest of their manifest, as the verdict they were opened with says: other results put in the same folder later are not these. Null: not recorded.</summary>
    internal DateTimeOffset? CreatedUtc { get; init; }
    internal string? Manifest { get; init; }
    internal required string VerifyPath { get; init; }
    internal required string VerifySummary { get; init; }
    internal required IReadOnlyList<ConflictRow> Rows { get; init; }
    internal IReadOnlyList<PlacementEvidence> PlacementHistory { get; init; } = [];
    internal IReadOnlyList<PhysicalCoverage> Coverage { get; init; } = [];
    /// <summary>The Findings tab's rows: every other check's accepted receipt outputs on the arm.</summary>
    internal IReadOnlyList<FindingRow> Findings { get; init; } = Array.Empty<FindingRow>();
    /// <summary>The NPC and player access checks' joined result, read from the bundle's one joined file and never from the
    /// checks' own results; null when the scan planned neither check.</summary>
    internal AccessView? Access { get; init; }
    /// <summary>Each ticked check on the arm: ran with its row count, or why it did not (rejected, blocked, not applicable).</summary>
    internal IReadOnlyList<CheckStatus> Checks { get; init; } = Array.Empty<CheckStatus>();
    internal bool OcclusionPending { get; init; }
    /// <summary>What these rows report (items 61 (a) and 49): <see cref="In"/> sets it; a bundle as read lists every row it reads.</summary>
    internal ReportMode? Mode { get; init; }
    /// <summary>The bundle as read, every row stamped, when this one is <see cref="In"/> a choice; null on the bundle as read.</summary>
    internal BundleConflicts? Whole { get; init; }
    /// <summary>B4: false when the scan did not record its choice (a scan made before the choice existed), so the results are
    /// listed in today's choice and say so; true when the scan's folder records it, or the modder chose it here.</summary>
    internal bool ModeRecorded { get; init; } = true;

    /// <summary>The bundle as the choice of what a scan reports lists it (items 61 (a) and 49), from the rows as read, so the
    /// results can switch choice without a new scan: rows listed in <paramref name="mode"/> by <see cref="ScanScope.Listed"/>;
    /// rows the check could not judge never listed, counted on their check's status; each check that ran counting its listed
    /// rows and, among them, the mod's own.</summary>
    internal BundleConflicts In(ReportMode mode, bool recorded = true)
    {
        var whole = Whole ?? this;
        var rows = whole.Rows.Where(r => ScanScope.Listed(r.Standing, mode)).ToList();
        var findings = whole.Findings.Where(f => ScanScope.Listed(f.Standing, mode)).ToList();
        static bool Counted(FindingRow f) => f.Role != "counted, not a clash";
        var checks = whole.Checks.Select(c =>
        {
            // the access checks' warnings come from the joined file, not from rows a choice sorts
            if (AccessRows.IsAccessCheck(c.CheckId)) return c;
            var untested = whole.Findings.Where(f => f.CheckId == c.CheckId && f.Standing == RowScope.NotTested).Select(ScanScope.NotTestedWhy)
                .Concat(whole.Rows.Where(r => r.CheckId == c.CheckId && r.Standing == RowScope.NotTested).Select(ScanScope.NotTestedWhy)).ToList();
            var why = untested.Count == 0 ? null : string.Join("; ", untested.GroupBy(w => w).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()}: {g.Key}"));
            if (c.State != "ran" || c.Rows is null) return c with { NotTested = untested.Count, NotTestedWhy = why };
            int listed = rows.Count(r => r.CheckId == c.CheckId) + findings.Count(f => f.CheckId == c.CheckId && Counted(f));
            // R64: the mod's own rows counted in every choice; OwnShown of them are among the rows the choice lists
            int ownShown = rows.Count(r => r.CheckId == c.CheckId && r.Standing == RowScope.Own) + findings.Count(f => f.CheckId == c.CheckId && Counted(f) && f.Standing == RowScope.Own);
            int own = whole.Rows.Count(r => r.CheckId == c.CheckId && r.Standing == RowScope.Own) + whole.Findings.Count(f => f.CheckId == c.CheckId && Counted(f) && f.Standing == RowScope.Own);
            int unsorted = whole.Rows.Count(r => r.CheckId == c.CheckId && r.Standing == RowScope.Unsorted)
                         + whole.Findings.Count(f => f.CheckId == c.CheckId && Counted(f) && f.Standing == RowScope.Unsorted);
            return c with { Rows = listed, Own = own, NotTested = untested.Count, NotTestedWhy = why, Unsorted = unsorted, UnsortedListed = mode == ReportMode.Everything, OwnShown = ownShown };
        }).ToList();
        return new BundleConflicts
        {
            Dir = whole.Dir, PlanId = whole.PlanId, Arm = whole.Arm, Targets = whole.Targets, Scope = whole.Scope, CreatedUtc = whole.CreatedUtc, Manifest = whole.Manifest, VerifyPath = whole.VerifyPath,
            VerifySummary = whole.VerifySummary, Rows = rows, Findings = findings, Access = whole.Access, Checks = checks, OcclusionPending = whole.OcclusionPending,
            PairResults = whole.PairResults, Manual = whole.Manual, RowsBefore = whole.RowsBefore, FindingsBefore = whole.FindingsBefore, PlacedBefore = whole.PlacedBefore,
            PlacementHistory = whole.PlacementHistory, Coverage = whole.Coverage,
            NotAgain = whole.NotAgain, Notes = whole.Notes, EmitsRead = whole.EmitsRead, Mode = mode, Whole = whole, ModeRecorded = recorded,
        };
    }
    internal IReadOnlyList<RecheckPairReuse.Receipt> PairResults { get; init; } = Array.Empty<RecheckPairReuse.Receipt>();
    /// <summary>A manual run's bundle opened on its review arm: rows the setup without the selected mods has too are
    /// conflicts of the rest of the load order, not of the selection, so they are counted and not reported.</summary>
    internal bool Manual { get; init; }
    /// <summary>Rows left out because the setup without the selected mods has them too (manual runs only).</summary>
    internal int RowsBefore { get; init; }
    /// <summary>W1c: those placed-object rows themselves, stamped with their standing, never listed among the mod's rows nor
    /// counted; the Conflicts tab's box lists the judged ones that name no checked plugin (<see cref="Shell.Others"/>).</summary>
    internal IReadOnlyList<ConflictRow> PlacedBefore { get; init; } = Array.Empty<ConflictRow>();
    internal int FindingsBefore { get; init; }

    /// <summary>The arm's candidate order file the bundle carries (its plugins and mod folders). Without it nothing of the bundle
    /// can be checked again: an <see cref="InvalidOperationException"/> says in one sentence what is missing and what to try.</summary>
    internal static string CandidateFile(string bundleDir, string arm)
    {
        using var plan = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(bundleDir, "plan.json")));
        static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var arms = plan.RootElement.ValueKind == JsonValueKind.Object && plan.RootElement.TryGetProperty("arms", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().ToList() : [];
        if (arms.Where(a => Text(a, "armId") == arm).Select(a => Text(a, "candidateFile")).FirstOrDefault() is not { Length: > 0 } name)
            throw new InvalidOperationException($"These results do not name the load order file they were made from (their plan.json has none for '{arm}'), so a clash in them cannot be checked again after a fix; what the scan found stands, and its NPC warnings can still be compared with a new scan; scan again to make complete results.");
        var cand = Path.Combine(bundleDir, "candidates", name);
        if (!File.Exists(cand)) throw new InvalidOperationException($"The load order file these results were made from ({Path.GetFileName(cand)}) is not in their candidates folder, so a clash in them cannot be checked again after a fix; what the scan found stands, and its NPC warnings can still be compared with a new scan; put the file back there or scan again.");
        return cand;
    }

    /// <summary>Why nothing in these results can be checked again (<see cref="CandidateFile"/>); null when it can.</summary>
    internal string? NotAgain { get; init; }
    static string? WhyNotAgain(string bundleDir, string arm)
    {
        try { CandidateFile(bundleDir, arm); return null; }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    /// <summary>The arm a bundle opens on: the plan's review arm (manual mode), else baseline.</summary>
    internal static string DefaultArm(string dir)
    {
        using var p = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "plan.json")));
        return p.RootElement.TryGetProperty("reviewArm", out var r) && r.ValueKind == JsonValueKind.String && r.GetString() is { Length: > 0 } a ? a : "baseline";
    }
    internal required IReadOnlyList<string> Notes { get; init; }
    /// <summary>Every emit file read, bundle-relative, with the receipt that named it.</summary>
    internal required IReadOnlyList<(string Receipt, string Path)> EmitsRead { get; init; }

    static string Sha(string path) { using var fs = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant(); }

    /// <summary>Verify <paramref name="dir"/> with the controller and write its verdict to <paramref name="verifyOut"/>
    /// (deleted first, so a verdict from an earlier run is never read as this one's).</summary>
    internal static string Verify(string dir, string verifyOut, RunEngine engine)
    {
        if (File.Exists(verifyOut)) File.Delete(verifyOut);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(verifyOut))!);
        var psi = engine.Verify(dir, verifyOut);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{engine.CannotStart}, so the bundle was not verified.");
        var outTask = p.StandardOutput.ReadToEndAsync(); var errTask = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        var said = (outTask.Result + errTask.Result).Trim();
        if (!File.Exists(verifyOut))
            throw new InvalidOperationException($"{engine.Controller} verify-bundle wrote no verdict for '{dir}' (exit {p.ExitCode}): {Last(said)}");
        return Last(said);
    }

    static string Last(string s) => s.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("verify:")) ?? s.Split('\n').Last().Trim();

    /// <summary>Open a bundle: verify it, then read the arm's placed-object rows. Throws a one-sentence refusal.</summary>
    internal static BundleConflicts Open(string dir, string arm, string verifyOut, RunEngine engine)
    {
        dir = Path.GetFullPath(dir);
        var said = Verify(dir, verifyOut, engine);
        return Read(dir, arm, verifyOut, said);
    }

    /// <summary>Read the bundle against an existing verdict (what <see cref="Open"/> does after verifying).</summary>
    internal static BundleConflicts Read(string dir, string arm, string verifyPath, string verifySummary)
    {
        using var vdoc = JsonDocument.Parse(File.ReadAllText(verifyPath));
        var v = vdoc.RootElement;
        var b = v.GetProperty("bundle");
        if (!b.GetProperty("structurallyValid").GetBoolean() || !b.GetProperty("complete").GetBoolean())
        {
            // a scan of another format is not damaged: the verifier's sentence is all there is to say, without a folder, a file or a tool
            if (b.GetProperty("defects").EnumerateArray().FirstOrDefault(d => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "access-join-version") is { ValueKind: JsonValueKind.Object } other)
                throw new InvalidOperationException(other.GetProperty("detail").GetString());
            string why = b.GetProperty("defects").EnumerateArray().Select(d => (d.GetProperty("path").ValueKind == JsonValueKind.String ? d.GetProperty("path").GetString() + ": " : "") + d.GetProperty("detail").GetString()).FirstOrDefault()
                         ?? (b.GetProperty("mismatched").GetArrayLength() > 0 ? $"{b.GetProperty("mismatched").GetArrayLength()} file(s) do not hash to what the manifest recorded, the first {b.GetProperty("mismatched")[0].GetProperty("path").GetString()}"
                         : b.GetProperty("missing").GetArrayLength() > 0 ? $"{b.GetProperty("missing").GetArrayLength()} file(s) the manifest lists are missing, the first {b.GetProperty("missing")[0].GetString()}" : "it is not structurally valid");
            throw new InvalidOperationException($"the bundle at '{dir}' does not verify ({why}); open a bundle that runcontrol verify-bundle passes.");
        }
        var guarantee = v.GetProperty("toolIdentity").GetProperty("guarantee").GetString();
        if (guarantee != "verified")
            throw new InvalidOperationException($"the bundle at '{dir}' has tool identity '{guarantee}', not 'verified', so which build produced its rows cannot be checked; open a bundle made under the identity contract.");
        if (!v.TryGetProperty("receiptOutputs", out var ro))
            throw new InvalidOperationException("this runcontrol's verify-bundle lists no receiptOutputs, so the receipts' files cannot be resolved; use the runcontrol of this checkout.");

        // receipt key -> (recorded path -> resolved entry)
        var resolved = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        foreach (var e in ro.EnumerateArray())
        {
            var k = e.GetProperty("receipt").GetString()!;
            if (!resolved.TryGetValue(k, out var m)) resolved[k] = m = new(StringComparer.Ordinal);
            m[e.GetProperty("recordedPath").GetString()!] = e.Clone();
        }

        using var pdoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "plan.json")));
        var plan = pdoc.RootElement;
        var planId = plan.GetProperty("planId").GetString()!;
        if (!plan.GetProperty("arms").EnumerateArray().Any(a => a.GetProperty("armId").GetString() == arm))
            throw new InvalidOperationException($"the bundle's plan has no arm '{arm}'; name one of {string.Join(", ", plan.GetProperty("arms").EnumerateArray().Select(a => a.GetProperty("armId").GetString()))}.");
        var targets = plan.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToList();
        // a row a selected mod folder's mesh creates names the folder: the population's folders are targets too
        if (plan.TryGetProperty("population", out var popBlock) && popBlock.ValueKind == JsonValueKind.Object
            && popBlock.TryGetProperty("mods", out var popMods) && popMods.ValueKind == JsonValueKind.Array)
            targets.AddRange(popMods.EnumerateArray().Select(m => m.GetString()!).Where(m => !targets.Contains(m, StringComparer.OrdinalIgnoreCase)));
        // a manual run's plan names its review arm (the profile with the selected mods); opened on that arm, the bundle
        // reports only what the selection brings
        bool manual = plan.TryGetProperty("reviewArm", out var revArm) && revArm.ValueKind == JsonValueKind.String && revArm.GetString() == arm;
        var strength = new Dictionary<string, string>();
        foreach (var c in plan.GetProperty("checks").EnumerateArray())
            if (c.TryGetProperty("evidence", out var ev) && ev.TryGetProperty("strength", out var st) && st.ValueKind == JsonValueKind.String)
                strength[c.GetProperty("checkId").GetString()!] = st.GetString()!;

        var names = Names.Load(Path.Combine(dir, "enrichment", "names", "names.json"));
        var baselineArm = plan.GetProperty("arms").EnumerateArray().Where(a => a.TryGetProperty("kind", out var k) && k.GetString() == "baseline")
                              .Select(a => a.GetProperty("armId").GetString()!).FirstOrDefault() ?? "baseline";
        var verifiedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // a receipt's outputs, read only through verify-bundle's resolution and re-hashed before reading (the rule below)
        List<(string Recorded, string Full)> Outputs(string receiptKey, string suffix = ".json")
        {
            var list = new List<(string, string)>();
            var rp = Path.Combine(dir, "receipts", receiptKey + ".json");
            if (!File.Exists(rp)) return list;
            using var rd = JsonDocument.Parse(File.ReadAllText(rp));
            if (!(rd.RootElement.TryGetProperty("validation", out var vv) && vv.TryGetProperty("accepted", out var ac) && ac.GetBoolean())) return list;
            foreach (var o in rd.RootElement.GetProperty("outputs").EnumerateArray())
            {
                var recorded = o.GetProperty("path").GetString()!;
                if (!recorded.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    && !(suffix == ".json" && SkyWright.Core.ScanJson.IsJson(recorded))) continue;
                if (!resolved.TryGetValue(receiptKey, out var byPath) || !byPath.TryGetValue(recorded, out var entry))
                    throw new InvalidOperationException($"receipt {receiptKey} names output '{recorded}', which verify-bundle did not resolve; the bundle cannot say which file that is.");
                var rel = entry.GetProperty("path").GetString()!;
                var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!entry.GetProperty("present").GetBoolean() || !entry.GetProperty("matches").GetBoolean() || entry.GetProperty("sha256").GetString() is not { } want || Sha(full) != want)
                    throw new InvalidOperationException($"receipt {receiptKey}'s output '{rel}' is missing or does not hash to the receipt; re-verify the bundle.");
                list.Add((rel, full));
                verifiedHashes[full] = want;
            }
            return list;
        }
        string? ReceiptKey(string check, string a) => new[] { $"{check}__{a}__arm", $"{check}__{a}" }.FirstOrDefault(k => File.Exists(Path.Combine(dir, "receipts", k + ".json")));
        string? BaselineEmit(string check) => ReceiptKey(check, baselineArm) is { } k ? Outputs(k).Select(x => x.Full).FirstOrDefault() : null;
        string? ArmEmit(string k) => Outputs(k).Select(x => x.Full).FirstOrDefault();
        var pairResults = new List<RecheckPairReuse.Receipt>();
        if (plan.TryGetProperty("toolIdentity", out var pti) && pti.TryGetProperty("programs", out var programs)
            && programs.TryGetProperty("probe:overlapprobe", out var package) && package.TryGetProperty("digest", out var pd)
            && pd.ValueKind == JsonValueKind.String && pd.GetString() is { Length: > 0 } digest)
        {
            foreach (var side in new[] { baselineArm, arm }.Distinct(StringComparer.Ordinal))
                if (ReceiptKey("geometry.object-overlap", side) is { } key)
                    foreach (var (_, full) in Outputs(key, SkyWright.Engine.PairResultCache.FileSuffix))
                        pairResults.Add(new(digest, full, verifiedHashes[full], new FileInfo(full).Length));
        }
        var history = new List<PlacementEvidence>();
        var byRef = new Dictionary<(string Order, string Key), List<PlacementEvidence>>();
        var orders = new Dictionary<string, string?>();
        var coverage = new List<PhysicalCoverage>();
        var notes = new List<string>();
        if (names is null) notes.Add("the bundle carries no names enrichment, so no base type is known and every row's severity reads 'unread'");
        var rows = new List<ConflictRow>();
        var seen = new HashSet<string>();
        var checkLines = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? swapWarning = null;
        bool motionCompared = false;
        var lightCounted = new List<FindingRow>();
        var read = new List<(string, string)>();
        bool occlusionPending = false, occlusionNowhere = false;
        ConfigurationIdentity? config = null;   // the load order the checks read, with each plugin's masters (for the scope)

        foreach (var check in PlacedChecks)
        {
            // The arm's measurement receipt of this check: <check>__<arm>__arm.json, or <check>__<arm>.json for a check
            // with no parts (empty space). Diff and reverse receipts are not rows.
            var keys = new[] { $"{check}__{arm}__arm", $"{check}__{arm}" }.Where(k => File.Exists(Path.Combine(dir, "receipts", k + ".json"))).ToList();
            if (keys.Count == 0) { coverage.Add(new(check, "unknown", "no receipt")); continue; }
            var key = keys[0];
            using var rdoc = ReceiptJson(Path.Combine(dir, "receipts", key + ".json"));
            var rec = rdoc.RootElement;
            coverage.Add(PhysicalCoverage.Read(check, rec));
            if (!(rec.TryGetProperty("validation", out var val) && val.TryGetProperty("accepted", out var acc) && acc.GetBoolean()))
            { continue; }
            if (check == OcclusionRows.CheckId)
            {
                var (relative, full) = Outputs(key).FirstOrDefault();
                if (full is null) throw new InvalidOperationException("The occlusion receipt has no result; restore the complete bundle.");
                var (possible, lines, pending, nowhere) = OcclusionRows.ReadSearch(full, strength.GetValueOrDefault(check, "unknown"));
                foreach (var row in possible) if (seen.Add(row.Identity)) rows.Add(arm == baselineArm ? row : row with { NotComparedWhy = NeverCompared });
                checkLines[check] = lines; occlusionPending = pending; occlusionNowhere = nowhere; read.Add((key, relative));
                continue;
            }
            if (check == LightRows.CheckId)
            {
                // the lighting check's rows are its probe's json (the first output; the rest are the order files it read), and which
                // classes are clashes is the bundle's registry's data. Every row needs both sides, so none is "there before".
                var (lrel, lfull) = Outputs(key).FirstOrDefault();
                if (lfull is null) { notes.Add($"{key} has no json output, so it gives no lighting rows"); continue; }
                read.Add((key, lrel));
                var (lrows, llines, lcounted) = LightRows.ReadAll(lfull, LightRows.Classes(Path.Combine(dir, "registry", "check-registry.json")), strength.GetValueOrDefault(check, "unknown"));
                foreach (var lr in lrows) if (seen.Add(lr.Identity)) rows.Add(arm == baselineArm ? lr : lr with { NotComparedWhy = NeverCompared });
                checkLines[check] = llines;
                // the lights counted and not listed (a light that reaches nothing, under the registry's "count"): on the Findings tab to tidy
                lightCounted.AddRange(lcounted.Select(c => new FindingRow(check, c.Kind, c.A, c.B, c.Summary, c.RefKey, c.Cell,
                    c.Cell is null ? "the scan did not record which cell this light stands in" : null, "counted, not a clash", c.Identity) { EvidenceStrength = c.EvidenceStrength, Arm = arm, Source = lrel }));
                continue;
            }
            // W1d: where each row was found (both load orders, only with the mods, or not established), apart from its credit
            var compared = arm == baselineArm ? null : Compare(dir, check, arm, notes, () => BaselineEmit(check), () => ArmEmit(key));
            foreach (var o in rec.GetProperty("outputs").EnumerateArray())
            {
                var recorded = o.GetProperty("path").GetString()!;
                if (!recorded.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;   // the run's log, not an emit
                if (!resolved.TryGetValue(key, out var byPath) || !byPath.TryGetValue(recorded, out var entry))
                    throw new InvalidOperationException($"receipt {key} names output '{recorded}', which verify-bundle did not resolve; the bundle cannot say which file that is.");
                var rel = entry.GetProperty("path").GetString()!;
                var full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!entry.GetProperty("present").GetBoolean() || !entry.GetProperty("matches").GetBoolean())
                    throw new InvalidOperationException($"receipt {key}'s output '{rel}' is missing or does not hash to the receipt; re-verify the bundle.");
                var want = entry.GetProperty("sha256").GetString();
                if (want is null || Sha(full) != want)
                    throw new InvalidOperationException($"'{rel}' changed after verify-bundle checked it; reopen the bundle.");
                read.Add((key, rel));
                var file = ConflictIo.Read(full);
                config ??= file.Configuration;
                if (check == "geometry.object-overlap" && (file.DoorReach != null || file.MotionCache != null)
                    && !checkLines.ContainsKey(check))
                {
                    var baseline = manual && arm != baselineArm && BaselineEmit(check) is { } path ? ConflictIo.Read(path) : null;
                    motionCompared = manual && compared?.Before != null;
                    checkLines[check] = DoorMovement.Lines(file, baseline, ScopeOf(plan, targets, file.Configuration),
                        motionCompared, manual ? "With the selected mods" : arm);
                }
                coverage[^1] = coverage[^1].WithSubjects(file);
                var order = PlacementEvidence.Order(file.Configuration);
                if (!orders.TryAdd(check, order) && orders[check] != order) orders[check] = null;
                foreach (var row in PlacedRowsOf(file, check, names, strength.GetValueOrDefault(check, "unknown"), compared))
                    if (seen.Add(row.Identity)) rows.Add(row);
            }
        }
        // a receipt of a check this SkyWright's registry does not list (an AI-side evaluation's row, in a bundle made before
        // those rows left the registry, or by the integration module) is not read: the bundle opens and one note says so
        var listed = Launcher.Registry().Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        // a receipt the AI-side evaluation imported (adapter kind mcp-import) of an id this SkyWright now runs itself (the
        // record checks, 2026-11-27) is that evaluation's too: not read as the app's check
        var imported = Directory.EnumerateFiles(Path.Combine(dir, "receipts"), "*.json").Where(ImportedReceipt)
            .Select(f => Path.GetFileNameWithoutExtension(f).Split("__")[0]).ToHashSet(StringComparer.Ordinal);
        listed.ExceptWith(imported);
        var unlisted = Directory.EnumerateFiles(Path.Combine(dir, "receipts"), "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f).Split("__")[0]).Where(id => !listed.Contains(id) && !AccessRows.IsAccessCheck(id)).ToList();
        if (unlisted.Count > 0)
            notes.Add($"{unlisted.Count} receipt(s) are of checks this SkyWright does not list ({string.Join(", ", unlisted.Distinct().OrderBy(x => x, StringComparer.Ordinal))}): an AI-side evaluation's rows, not shown here.");
        // the NPC and player access checks: one joined file for both, whichever of them ran
        var accessFile = SkyWright.Engine.AccessJoinFile.PathIn(dir);
        System.Text.Json.JsonElement? accessSaid = v.TryGetProperty("accessChecks", out var ac) ? ac : null;
        var opened = AccessRows.Opened(accessSaid);
        bool accessPlanned = File.Exists(accessFile) || AccessRows.NamesJoin(accessSaid)
            || Directory.EnumerateFiles(Path.Combine(dir, "receipts"), "*.json").Any(f => AccessRows.IsAccessCheck(Path.GetFileNameWithoutExtension(f).Split("__")[0]));
        var access = accessPlanned ? AccessRows.ReadBundle(dir, accessSaid) : null;
        var contacts = new Dictionary<string, CoverageLine?>(StringComparer.OrdinalIgnoreCase);
        var surfaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        CoverageLine? questPairs = null;
        var findings = new List<FindingRow>(lightCounted);
        foreach (var c in plan.GetProperty("checks").EnumerateArray())
        {
            var check = c.GetProperty("checkId").GetString()!;
            if (PlacedChecks.Contains(check) || !listed.Contains(check) || AccessRows.IsAccessCheck(check)) continue;
            var key = ReceiptKey(check, arm);
            if (key is null) continue;
            bool conflictFile;
            using (var rd = ReceiptJson(Path.Combine(dir, "receipts", key + ".json")))
                conflictFile = rd.RootElement.TryGetProperty("adapter", out var ad) && ad.TryGetProperty("output", out var ot) && ot.GetString() == "conflict-file";
            var outs = Outputs(key);
            if (outs.Count == 0) { notes.Add($"{key} is not accepted or has no json output, so it gives no Findings rows"); continue; }
            var baseKey = arm == baselineArm ? null : ReceiptKey(check, baselineArm);
            string? baseFile = baseKey is null ? null : Outputs(baseKey).FirstOrDefault() is { Full: { } b0 } ? b0 : null;
            var ev = strength.GetValueOrDefault(check, "unknown");
            foreach (var (rel, full) in outs)
            {
                read.Add((key, rel));
                IEnumerable<FindingRow> got;
                HashSet<string>? before = null;
                List<DifferentialRows.Row>? rowsWithout = null;
                if (conflictFile)
                {
                    var file = ConflictIo.Read(full);
                    if (check == SwitchWords.CheckId)
                    {
                        contacts[full] = file.Coverage?.FirstOrDefault(line => line.Population == "contact pairs");
                        surfaces[full] = CheckStatusWords.SurfaceLine(file.Coverage);
                    }
                    foreach (var said in (file.Coverage ?? []).Where(l => l.Population is SkyWright.Engine.RecordClashRule.OwnMissingFiles or SkyWright.Engine.RecordClashRule.ArchivesLooked && l.Note is { Length: > 0 }))
                    {
                        if (!checkLines.TryGetValue(check, out var shown)) checkLines[check] = shown = [];
                        if (!shown.Contains(said.Note!)) shown.Add(said.Note!);
                    }
                    if (check == QuestObjectRows.CheckId)
                        questPairs = file.Coverage?.FirstOrDefault(line => line.Population == QuestObjectRows.PairsPopulation);
                    config ??= file.Configuration;
                    if (baseFile is { } bf) rowsWithout = DifferentialRows.Of(PlacementEvidence.Project(ConflictIo.Read(bf)));
                    // a switch-on row says whether its switch is on when a game starts and what flips it: the census of the same arm
                    var censusFile = check == SwitchWords.CheckId && ReceiptKey("state.switch-census", arm) is { } ck ? ArmEmit(ck) : null;
                    var census = censusFile is null ? null : SwitchWords.Census(censusFile);
                    var order = PlacementEvidence.Order(file.Configuration);
                    var plugins = file.Configuration?.Plugins.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    got = FindingRowsOf(file, check, names, census is null ? null : k => census.GetValueOrDefault(k), (c, r, field) =>
                    {
                        var item = new PlacementEvidence(check, rel, r.FormKey, field, c.A, c.B, r.Values, r.Paths ?? c.Paths);
                        history.Add(item);
                        if (order is null || r.Values is null || plugins?.Contains(c.A) != true || !plugins.Contains(c.B)) return;
                        var id = (order, r.FormKey.ToLowerInvariant());
                        if (!byRef.TryGetValue(id, out var list)) byRef[id] = list = [];
                        list.Add(item);
                    });
                    if (censusFile != null && got.Any(f => f.Kind.Contains("@stage:", StringComparison.Ordinal) || f.Kind.Contains("@calls:", StringComparison.Ordinal)))
                    {
                        var map = HarnessShared.SwitchMap.Read(censusFile);
                        got = got.Select(f =>
                        {
                            if (f.Kind.Split('@') is not [_, var stage, _]) return f;
                            var flips = stage.StartsWith("stage:", StringComparison.Ordinal) ? map.StageFlips(stage[6..])
                                : stage.StartsWith("calls:", StringComparison.Ordinal) ? map.Requested.GetValueOrDefault(stage[6..]) : null;
                            return flips is { Count: > 0 } ? f with { StageSwitches = string.Join(",", flips) } : f;
                        }).ToList();
                    }
                }
                else
                {
                    got = FindingReaders.Read(check, full, fk => names?.Ref(fk)?.Cell)
                        .Select(g => names?.Ref(g.RefKey ?? "") is { } rn2 ? g with { BaseType = rn2.BaseType, RefBaseEditorId = g.RefBaseEditorId ?? rn2.BaseEditorId } : g).ToList();
                    if (check == SwapSummary.CheckId)
                    {
                        using var saved = SkyWright.Core.ScanJson.Open(full);
                        checkLines[check] = SwapSummary.Lines(saved.RootElement);
                        swapWarning = SwapSummary.Warning(saved.RootElement);
                    }
                    if (baseFile is { } bj)
                        before = FindingReaders.Read(check, bj).Select(x => x.Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                if (conflictFile) got = Found(got.ToList(), rowsWithout);
                foreach (var f in got)
                    findings.Add(f with { Arm = arm, Source = rel, EvidenceStrength = ev, NewOnArm = conflictFile ? f.NewOnArm : before is null ? null : !before.Contains(f.Identity) });
            }
        }
        // Only group after comparison. A pre-existing contact and a new one have different owners.
        findings = LostEditWords.Group(SwitchWords.GroupContacts(findings));
        (rows, findings, int questJoined) = QuestObjectRows.Join(rows, findings);
        IEnumerable<PlacementEvidence> Linked(ConflictRow row)
        {
            if (!orders.TryGetValue(row.CheckId, out var order) || order is null) yield break;
            foreach (var key in new[] { row.RefKey, row.OtherKey }.Distinct(StringComparer.OrdinalIgnoreCase))
                if (key is not null && byRef.TryGetValue((order, key.ToLowerInvariant()), out var list))
                    foreach (var item in list)
                        if (item.Winner.Equals(row.A, StringComparison.OrdinalIgnoreCase)
                            || (row.Mesh is null && item.Winner.Equals(row.B, StringComparison.OrdinalIgnoreCase))) yield return item;
        }
        if (history.Count > 0) rows = rows.Select(r => r with { History = Linked(r).ToList() }).ToList();
        foreach (var group in coverage.Where(c => c.Status != "measured").GroupBy(c => (c.Status, c.Why)))
            notes.Add($"{arm} · {group.Count()} physical checks {group.Key.Status} ({string.Join(", ", group.Select(c => c.Check))}). {group.Key.Why}");
        var checks = new List<CheckStatus>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "receipts"), $"*__{arm}*.json").OrderBy(x => x, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (name != name.Split("__")[0] + "__" + arm && name != name.Split("__")[0] + "__" + arm + "__arm") continue;   // not a diff or reverse receipt
            using var rd = ReceiptJson(f);
            var r = rd.RootElement;
            var check = name.Split("__")[0];
            if (!listed.Contains(check) && !AccessRows.IsAccessCheck(check)) continue;   // said once in the notes
            var exec = r.TryGetProperty("result", out var res) && res.TryGetProperty("execution", out var ex) && ex.ValueKind == JsonValueKind.String ? ex.GetString()! : "";
            if (SkyWright.Engine.CheckAsked.Off(exec) || checks.Any(c => c.CheckId == check)) continue;   // not ticked, or already listed
            bool accepted = r.TryGetProperty("validation", out var val) && val.TryGetProperty("accepted", out var acc) && acc.ValueKind == JsonValueKind.True;
            string why = string.Join("; ", (r.TryGetProperty("validation", out var v2) && v2.TryGetProperty("rejections", out var rj) && rj.ValueKind == JsonValueKind.Array
                ? rj.EnumerateArray().Select(x => $"{x.GetProperty("cause").GetString()}: {(x.TryGetProperty("detail", out var d) ? d.GetString() : "")}") : Enumerable.Empty<string>()));
            if (why.Length == 0 && res.ValueKind == JsonValueKind.Object)
                why = new[] { "why", "reason", "sentence", "note" }.Select(k => res.TryGetProperty(k, out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null).FirstOrDefault(x => x is { Length: > 0 }) ?? exec;
            string state = accepted && exec == "completed" ? "ran" : exec.StartsWith("rejected") || (!accepted && exec == "completed") ? "rejected"
                         : exec.StartsWith("blocked") ? "blocked" : exec.Length == 0 ? "no result" : exec;
            int before = manual ? rows.Count(x => x.CheckId == check && x.NewOnArm == false) + findings.Count(x => x.CheckId == check && x.NewOnArm == false) : 0;
            int count = rows.Count(x => x.CheckId == check) + findings.Count(x => x.CheckId == check && x.Role != "counted, not a clash") - before;
            // "new with the selected mods" only when every row of the check was compared with the setup without them
            bool compared = !rows.Any(x => x.CheckId == check && x.NewOnArm is null) && !findings.Any(x => x.CheckId == check && x.NewOnArm is null && x.Role != "counted, not a clash");
            string? nothingWhy = state == "ran" && res.ValueKind == JsonValueKind.Object && res.TryGetProperty("coverage", out var cov) ? CheckCoverage.NothingComparedReason(cov) : null;
            var physical = coverage.FirstOrDefault(x => x.Check == check);
            if (state == "ran" && physical is { Status: "incomplete" or "unknown" or "out of scope" })
            {
                if (!checkLines.TryGetValue(check, out var details)) checkLines[check] = details = [];
                details.Add($"coverage {physical.Status}");
            }
            // Contact gaps describe the selected setup. They change neither the rows nor their comparison.
            bool showBefore = state == "ran" && manual && compared && (!checkLines.ContainsKey(check) || check == "geometry.object-overlap" && motionCompared);
            var lines = state == "ran" ? checkLines.GetValueOrDefault(check) ?? [] : new List<string>();
            if (state == "ran" && check == SwitchWords.CheckId)
            {
                // The current adapter emits one file. Keep separate counts for any
                // additional outputs, whose contact populations may overlap.
                if (contacts.Count <= 1) lines.AddRange(CheckStatusWords.ContactLines(contacts.Values.FirstOrDefault()));
                else foreach (var (path, contactLine) in contacts)
                    foreach (string detail in CheckStatusWords.ContactLines(contactLine))
                        lines.Add($"{Path.GetFileName(path)} — {detail}");
                // The same rule for the surface measurements: each output's own sentence, named when there are several.
                if (surfaces.Count <= 1) lines.AddRange(surfaces.Values);
                else foreach (var (path, surfaceLine) in surfaces)
                    lines.Add($"{Path.GetFileName(path)} — {surfaceLine}");
            }
            if (state == "ran" && check == QuestObjectRows.CheckId) lines.AddRange(QuestObjectRows.Lines(questPairs, questJoined));
            if (AccessRows.IsAccessCheck(check))
            {
                // its count and its words are the joined file's (Access), never a number of rows
                var kind = check == AccessRows.NpcCheckId ? SkyWright.Engine.AccessCheckKind.NpcAccess : SkyWright.Engine.AccessCheckKind.PlayerAccess;
                checks.Add(new CheckStatus(check, state, null, state == "ran" ? null : why) { Execution = exec, Said = state == "ran" && access is not null ? AccessTally.LineWords(access, kind) : null });
                continue;
            }
            checks.Add(new CheckStatus(check, state, state == "ran" ? count : null, state == "ran" ? null : why, showBefore ? before : null)
                       { Lines = lines, Execution = exec, Warning = state == "ran" && check == SwapSummary.CheckId ? swapWarning : null,
                         ExclusionReason = state == "rejected" && v.TryGetProperty("recordExclusions", out var reasons)
                             && reasons.TryGetProperty(name, out var reason) ? reason.GetProperty("detail").GetString() : null,
                         ComparedNothing = nothingWhy is not null, ComparedNothingWhy = nothingWhy,
                         Unfinished = state == "ran" && check == OcclusionRows.CheckId && occlusionPending,
                         Nowhere = state == "ran" && check == OcclusionRows.CheckId && occlusionNowhere });
        }
        // a reference filed in its worldspace's persistent cell has no cell of its own to build; a Findings row names one
        // reference, so it says so instead of handing the viewer a cell it cannot open
        findings = findings.Select(f => CellRule.Persistent(f.Cell) ? f with { Cell = null, WhyNot = CellRule.PersistentWhy } : f).ToList();
        // a manual run compares the profile with the selected mods against the profile without them: a row both have is the
        // rest of the load order's own conflict (A vs B, the selection not involved), so it is counted and left out
        int findingsBefore = 0;
        if (manual)
        {
            findingsBefore = findings.Count(x => x.NewOnArm == false);
            findings = findings.Where(x => x.NewOnArm != false).ToList();
        }
        // where each row stands against the checked mod (items 61 (a) and 49): the scope's one owner, on the checked plugins
        // and their masters as the configuration the checks read records them
        var scope = ScopeOf(plan, targets, config);
        var (listedRows, placedBefore) = Placed(rows, manual, scope);
        rows = listedRows;
        int rowsBefore = placedBefore.Count;
        if (rowsBefore + findingsBefore > 0)
            notes.Add($"{rowsBefore + findingsBefore} row(s) the profile without the selected mods has too are the rest of the load order's own conflicts, so they are counted and not listed");
        findings = findings.Select(x => x with { Standing = scope.Of(x) }).ToList();
        if (scope.BlindNote is { } blindNote) notes.Add(blindNote);   // Codex Q30: its one owner says why the masters are not known
        return new BundleConflicts
        {
            Scope = scope, PlacementHistory = history, Coverage = coverage,
            NotAgain = WhyNotAgain(dir, arm), Manual = manual, RowsBefore = rowsBefore, FindingsBefore = findingsBefore,
            PlacedBefore = placedBefore,
            Dir = dir, PlanId = planId, Arm = arm, Targets = targets, CreatedUtc = opened.Made, Manifest = opened.Manifest, VerifyPath = verifyPath, VerifySummary = verifySummary,
            Rows = rows, Notes = notes, EmitsRead = read, Findings = findings, Access = access, Checks = checks, OcclusionPending = occlusionPending, PairResults = pairResults,
        };
    }

    /// <summary>W1d: a bundle's placed-object rows stamped with where they stand (<see cref="ScanScope.Of(ConflictRow)"/>) and,
    /// on a manual run, split by where they were found: a row found in both load orders (<see cref="ConflictRow.NewOnArm"/>
    /// false, read from the baseline emit by <see cref="Compared"/>) is the rest of the load order's own, kept apart and never
    /// listed among the mod's rows nor counted; every other row is read on.</summary>
    internal static (List<ConflictRow> Rows, List<ConflictRow> Before) Placed(IEnumerable<ConflictRow> rows, bool manual, ScanScope scope)
    {
        var stamped = rows.Select(x => x with { Standing = scope.Of(x) }).ToList();
        return manual ? (stamped.Where(x => x.NewOnArm != false).ToList(), stamped.Where(x => x.NewOnArm == false).ToList()) : (stamped, new List<ConflictRow>());
    }

    /// <summary>The checked mod's scope: its plugins (the plan's targets, and its mod folders, which have no masters) and every
    /// master of theirs, from the configuration the checks read (each plugin's header masters), else the plan's own record of
    /// the targets' masters; a plugin in neither is unread, and the scope says it is blind. The trusted set also holds the
    /// folder each trusted plugin was read from (B6).</summary>
    internal static ScanScope ScopeOf(JsonElement plan, IReadOnlyList<string> targets, ConfigurationIdentity? config)
    {
        var heads = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in plan.GetProperty("targets").EnumerateArray())
            if (t.TryGetProperty("footprint", out var fp) && fp.ValueKind == JsonValueKind.Object && fp.TryGetProperty("masters", out var ms) && ms.ValueKind == JsonValueKind.Array)
                heads[t.GetProperty("name").GetString()!] = ms.EnumerateArray().Select(m => m.GetString()!).ToList();
        // RP2-1: the masters on the way down as the scan's footprint recorded them (scopeprobe's masterHeaders), each with its
        // own masters or marked unread; whatever checks were ticked, every scan writes the plan's targets. A plan written
        // before it carries none, and reads as before.
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool readsRecorded = false;
        foreach (var t in plan.GetProperty("targets").EnumerateArray())
            if (t.TryGetProperty("footprint", out var fp) && fp.ValueKind == JsonValueKind.Object
                && fp.TryGetProperty("masterHeaders", out var mh) && mh.ValueKind == JsonValueKind.Array)
            {
                readsRecorded = true;
                foreach (var e in mh.EnumerateArray())
                {
                    if (!e.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name) continue;
                    if (e.TryGetProperty("read", out var r) && r.ValueKind == JsonValueKind.False) failed.Add(name);
                    else if (r.ValueKind == JsonValueKind.True && e.TryGetProperty("masters", out var em) && em.ValueKind == JsonValueKind.Array)
                        heads.TryAdd(name, em.EnumerateArray().Select(m => m.GetString()!).ToList());
                }
            }
        // Codex Q29-A: only a list known to be the header's own (ConfigPlugin.MastersKnown, its one owner); a header that did
        // not read is not "no masters", and never replaces the plan's own record
        foreach (var p in config?.Plugins ?? Array.Empty<ConfigPlugin>()) if (p.MastersKnown) heads[p.Name] = p.Masters;
        static bool Plugin(string n) => SkyWright.Core.PluginFile.IsPlugin(n);   // R94: the one owner
        // the folder each plugin was read from, so a mesh from a trusted master's own folder is trusted too (B6); the
        // overwrite layer holds anything, so it is never trusted
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in config?.Plugins ?? Array.Empty<ConfigPlugin>())
            if (p.Provider is { Length: > 0 } pr && !pr.Equals("overwrite", StringComparison.OrdinalIgnoreCase)) folders[p.Name] = pr;
        // Codex Q30: the plugins the scan recorded as unread (MastersRead false), apart from an older record that does not say
        foreach (var p in config?.Plugins ?? Array.Empty<ConfigPlugin>())
        {
            if (p.MastersRead == false) failed.Add(p.Name);
            readsRecorded |= p.MastersRead is not null;
        }
        return new ScanScope(targets, p => heads.TryGetValue(p, out var m) ? m : Plugin(p) ? null : Array.Empty<string>(),
                             p => folders.TryGetValue(p, out var f) ? f : null, failed.Contains, readsRecorded);
    }

    /// <summary>W1d (Codex Q19, rule 1): where a placed-object check's rows were found, read from the scan's own record and
    /// kept apart from whether the check judged them (their physical measure, <see cref="ScanScope.NotTested(ConflictRow)"/>)
    /// and from the differential's credit. The two load orders were compared for the check when its differential receipt was
    /// accepted (conflictdiff's gates passed) and both arms' emits are verified: then each row is in both (its identity is
    /// among the baseline emit's, <see cref="DifferentialRows.Of"/>) or only with the mods. Otherwise only the rows the
    /// differential names as new (<c>orderEvaluation.created.newExamples</c>, at most a few) are known to be only with the
    /// mods; every other row is not established, and <see cref="Why"/> says why in a modder's words.</summary>
    internal sealed record Compared(IReadOnlySet<string>? Before, IReadOnlySet<string> Named, string? Why)
    {
        /// <summary>true: found only with the mods; false: found in both load orders; null: not established.</summary>
        internal bool? OnlyWith(string id) => Before is not null ? !Before.Contains(id) : Named.Contains(id) ? true : null;
    }

    internal static Compared Compare(string dir, string check, string arm, List<string> notes, Func<string?> baseEmit, Func<string?> armEmit)
    {
        var none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var p = Path.Combine(dir, "receipts", $"{check}__{arm}__diff.json");
        if (!File.Exists(p))
        {
            notes.Add($"no {check} differential on arm '{arm}': 'new on this arm' is not known for its rows");
            return new(null, none, "the scan did not compare them with your load order without the mods");
        }
        using var d = JsonDocument.Parse(File.ReadAllText(p));
        if (!(d.RootElement.TryGetProperty("validation", out var v) && v.TryGetProperty("accepted", out var a) && a.ValueKind == JsonValueKind.True))
        {
            notes.Add($"{check}'s differential on '{arm}' was not accepted, so 'new on this arm' is not known for its rows");
            return new(null, none, "the scan's comparison with your load order without the mods was not accepted");
        }
        var named = d.RootElement.TryGetProperty("orderEvaluation", out var oe) && oe.TryGetProperty("created", out var cr)
                    && cr.TryGetProperty("newExamples", out var ex) && ex.ValueKind == JsonValueKind.Array
            ? ex.EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase) : none;
        if (baseEmit() is { } be && armEmit() is { } _)
            return new(DifferentialRows.Of(ConflictIo.Read(be)).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase), named, null);
        notes.Add($"{check} on '{arm}': the load order without the mods has no verified result, so 'new on this arm' is marked only for the {named.Count} rows the differential names");
        return new(null, named, "your load order without the mods has no verified result for this check");
    }

    /// <summary>Why a broken link that fits one of the load order without the mods is neither new nor known to be that one.</summary>
    internal const string LinkNotCompared = "the check did not record which triangle this link or the one without the mods starts from, so whether it is new is not known; scan again to compare them";

    /// <summary>A conflict file's rows, each with whether the load order without the mods (<paramref name="without"/>; null: no
    /// result of it) has the same problem (<see cref="DifferentialRows.Row.IsAmong"/>).</summary>
    static List<FindingRow> Found(IReadOnlyList<FindingRow> rows, IReadOnlyList<DifferentialRows.Row>? without)
    {
        var old = (without ?? []).ToLookup(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var from = rows.Where(f => IsLink(f)).Select(f => (Id: f.Identity.ToLowerInvariant(), f.FromTriangle))
                       .Concat((without ?? []).Where(x => x.Link).Select(x => (Id: x.Id.ToLowerInvariant(), x.FromTriangle))).Distinct()
                       .GroupBy(x => x.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return rows.Select(f =>
        {
            var fit = old[f.Identity].ToList();
            bool? there = new DifferentialRows.Row(f.Identity, f.Kind, f.A, f.B, f.RefKey ?? "", f.OtherKey, f.Physical, null) { Link = IsLink(f), FromTriangle = f.FromTriangle }.IsAmong(fit);
            return f with
            {
                NewOnArm = without is null ? null : !there, NotComparedWhy = without is not null && there is null ? LinkNotCompared : null,
                SharesIdentity = IsLink(f) && from.Contains(f.Identity.ToLowerInvariant()),
            };
        }).ToList();
        static bool IsLink(FindingRow f) => f.Kind.StartsWith("EDGE-", StringComparison.Ordinal);
    }

    /// <summary>The bundle's names enrichment: per reference its winning cell and base, per base its type and EditorID.</summary>
    /// <summary>The Findings rows of a check whose emit is a conflict file (the bundle's findings path): one per differential
    /// row, its cell from the names read.</summary>
    internal static List<FindingRow> FindingRowsOf(ConflictFile file, string check, Names? names, Func<string, SwitchFacts?>? census = null,
        Action<Conflict, ConflictRecord, string>? retain = null)
    {
        file = PlacementEvidence.Project(file, retain);
        var linkTri = LinkTriangleById(file);
        // the conflict and record each row was made from, in the rows' own order
        var made = file.Conflicts.SelectMany(c => c.Necessary.Select(r => (Conflict: c, Record: r)));
        return DifferentialRows.Of(file).Zip(made).GroupBy(x => (x.First.Id, x.First.FromTriangle)).Select(g => g.First()).Select(row =>
        {
            var (x, (conflict, record)) = row;
            var rn = names?.Ref(x.FormKey);
            string? why = rn is null ? "the names read did not reach this reference, so its cell is not known" : rn.Value.Cell is null ? "the bundle records no cell for this reference" : null;
            var summary = conflict.Summary ?? x.Kind;
            return new FindingRow(check, x.Kind, x.A ?? "", x.B ?? "", summary, x.FormKey, rn?.Cell, why, "finding", x.Id, x.Physical)
            {
                BaseType = rn?.BaseType, RefBaseEditorId = rn?.BaseEditorId,
                RefRole = record.Role, RefLabel = record.Label, FromTriangle = x.FromTriangle,
                OtherRole = conflict.Alternative?.FirstOrDefault(a => a.FormKey == x.Other)?.Role,
                Edits = LostEditWords.FieldOf(check, conflict, record, x.Id) is { } edit ? [edit] : [],
                OtherKey = x.Other, OtherBaseEditorId = x.Other is { } o ? names?.Ref(o)?.BaseEditorId : null,
                OtherTriangle = linkTri.TryGetValue(x.Id, out var lt) ? lt : null,
                PairCells = CellRule.PairKey(rn?.Cell, x.Other is { } o2 ? names?.Ref(o2)?.Cell : null),
            };
        }).Select(f => f.CheckId == SwitchWords.CheckId && SwitchWords.Of(f.Kind, f.Summary, census) is { } sc
            ? f with { Switch = sc, ContactDescription = f.Summary, Summary = SwitchWords.Detail(f, sc) } : f).ToList();
    }

    /// <summary>The conflict rows of a placed-object check's conflict file: one per necessary record, its other object the
    /// first alternative, its cell the drawable one of the two.</summary>
    internal static IEnumerable<ConflictRow> PlacedRowsOf(ConflictFile file, string check, Names? names, string strength, Compared? compared)
    {
        foreach (var c in file.Conflicts)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            int? part = c.Alternative is { Count: > 0 } alt2 ? alt2[0].Triangle : null;
            foreach (var r in c.Necessary)
            {
                var id = ConflictIo.RowIdentity(c.Kind, r.FormKey, other, c.A, part);
                var rn = names?.Ref(r.FormKey); var on = other is null ? null : names?.Ref(other);
                yield return new ConflictRow(id, check, c.Kind, c.A, c.B, c.Summary, r.FormKey, other, r.Physical,
                    CellRule.Drawable(rn?.Cell, on?.Cell), rn?.BaseType, rn?.BaseEditorId, on?.BaseType, on?.BaseEditorId,
                    strength, compared?.OnlyWith(id), c.Mesh)
                    { Depth = r.Depth, PairCells = CellRule.PairKey(rn?.Cell, on?.Cell), NotComparedWhy = compared?.OnlyWith(id) is null ? compared?.Why : null };
            }
        }
    }

    internal sealed class Names
    {
        // FormKey text, case-insensitively: the enrichment keeps each FormKey in the case its source spelled the plugin.
        readonly Dictionary<string, JsonElement> _refs, _bases;
        Names(JsonDocument doc)
        {
            _refs = doc.RootElement.GetProperty("refs").EnumerateObject().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                       .ToDictionary(g => g.Key, g => g.First().Value.Clone(), StringComparer.OrdinalIgnoreCase);
            _bases = doc.RootElement.GetProperty("bases").EnumerateObject().GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Value.Clone(), StringComparer.OrdinalIgnoreCase);
        }
        internal static Names? Load(string path) => File.Exists(path) ? new Names(JsonDocument.Parse(File.ReadAllText(path))) : null;

        internal (string? Cell, string? BaseType, string? BaseEditorId)? Ref(string formKey)
        {
            if (!_refs.TryGetValue(formKey, out var r)) return null;
            string? cell = null;
            // The cell the WINNING provider puts it in: carriedBy is in load order, so its last entry wins.
            if (r.TryGetProperty("carriedBy", out var cb2) && cb2.GetArrayLength() > 0 && r.TryGetProperty("cells", out var cells2)
                && cells2.TryGetProperty(cb2[cb2.GetArrayLength() - 1].GetString()!, out var cc) && cc.ValueKind == JsonValueKind.String)
                cell = cc.GetString();
            string? type = null, ed = null;
            if (r.TryGetProperty("base", out var bk) && bk.ValueKind == JsonValueKind.String && _bases.TryGetValue(bk.GetString()!, out var b))
            {
                type = b.TryGetProperty("type", out var t) ? t.GetString() : null;
                ed = b.TryGetProperty("editorId", out var e) ? e.GetString() : null;
            }
            return (cell, type, ed);
        }
    }
}
