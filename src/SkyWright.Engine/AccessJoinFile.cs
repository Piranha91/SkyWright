using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkyWright.Engine;

/// <summary>What the join knows of one access program's receipt, as the bundle gives it (plan 2.9 "The join", 2.10): its
/// state, the receipt and program it came from, the result file's path, bytes' SHA-256 and text, the arm and the digest of
/// the inputs the receipt consumed. <see cref="Why"/> is the one sentence the bundle step states for a state other than ran.</summary>
public sealed record AccessCheckFile(AccessCheckKind Kind, AccessProgramState State, string Arm, string InputDigest)
{
    public string? Why { get; init; }

    /// <summary>This version of SkyWright has no such check, so it could not have been chosen for the run.</summary>
    public bool NotInThisVersion { get; init; }
    public string? ReceiptId { get; init; }
    public string? Program { get; init; }
    public string? ProgramSha256 { get; init; }
    public string? ResultPath { get; init; }
    public string? ResultSha256 { get; init; }
    public string? ResultText { get; init; }
}

/// <summary>One program's receipt as the saved join records it: the state the join used, what both results were compared on
/// (arm, inputs, previous state, movement setup, evidence version; empty where the result names no configuration), where it
/// came from, and why it is not in the view when it is not.</summary>
public sealed record AccessJoinReceipt(AccessCheckKind Kind, AccessProgramState State, string Arm, string InputDigest, string Baseline,
                                       string Setup, string EvidenceVersion, string? ReceiptId, string? Program, string? ProgramSha256,
                                       string? ResultPath, string? ResultSha256, string? Why);

/// <summary>The saved join (plan 2.10): the only file the app and the reports read for these checks, and never regrouped.
/// <see cref="CombinedWarnings"/> is the warning total of a verified join and null otherwise; <see cref="CountLabel"/> says
/// what <see cref="AccessJoinResult.Totals"/> counts in this view (a warning hosted by another check's row is counted by that
/// row and so is not in <see cref="CombinedWarnings"/>); <see cref="OtherChecksRows"/> says which rows of other
/// checks were offered to host the warnings.</summary>
public sealed record AccessJoinSaved(int SchemaVersion, string Kind, AccessJoinResult Join, IReadOnlyList<AccessJoinReceipt> Receipts,
                                     int? CombinedWarnings, string CountLabel, string OtherChecksRows)
{
    /// <summary>The other checks' rows, each with whether its break is new with the selected mods; empty where they were not compared.</summary>
    public IReadOnlyList<AccessComparedRow> ComparedRows { get; init; } = [];
}

/// <summary>A saved join read back, or the one sentence that refuses it.</summary>
public sealed record AccessJoinRead(AccessJoinSaved? Saved, string? Refusal);

/// <summary>A saved recheck of an earlier saved join (plan 2.10): the earlier file's SHA-256, the later receipts and every
/// earlier row's and warning's answer.</summary>
public sealed record AccessRecheckSaved(int SchemaVersion, string Kind, string EarlierSha256, IReadOnlyList<AccessJoinReceipt> Receipts,
                                        AccessRecheckResult Recheck);

/// <summary>A recheck made, or the one sentence that refuses it.</summary>
public sealed record AccessRecheckRead(AccessRecheckSaved? Saved, string? Refusal);

/// <summary>The saved form of the join and of a recheck: one JSON text per value, the same bytes for the same input in any
/// order of arrival (every list is ordered where it is built), read back exactly as written (no identity is re-derived and no
/// list re-sorted on reading), and refused in one sentence when it cannot be read as this version.</summary>
public static class AccessJoinFile
{
    /// <summary>The shape of both files; a file of any other is refused, never brought forward. Raised at the first change by which a file of the number before would change an answer
    /// or be credited with something it does not show, without being refused. A part whose absence is read as not recorded keeps the number, as the part of a head-room reason that says how its object
    /// was chosen does, and so does one whose absence is itself refused in words, as the navmesh states of a change do. 3: what an interaction's outcome rests on is written in full
    /// (the head room walked past, the names of its object and place, what was not traced and who it speaks for). 4: a recheck holds the record of each change that was proved only together with others; one without
    /// them could call such a warning cleared while one of the changes still stood. 5: the pace the results speak for and what an answer about a faction's object rests on are kept with the counts; a file without them
    /// would be called damaged though no count in it is wrong. 6: the interactions of objects only animals or monsters are sent to are kept apart; a file without them counts them among those not settled or clear.
    /// 8: a clear interaction names the users who start in its room and did not get there; a file without them counts it as clear for everyone it speaks for.
    /// 9: an interaction may turn on where a door that starts open stands, or on an invisible box; files of the numbers 5 to 8 were written by branches that each knew only one of these.
    /// 10: each start keeps its reason across door positions, with the number of doors when some combinations were not tried.
    /// Earlier results could lose a user's reason or count a route without checking the boxes in every position.
    /// 11: furniture keeps the record and model for each entry. Earlier results could use the wrong action or lose an omitted entry field.
    /// 12: entry reasons keep the animation. Earlier results could identify a bed from a lying-down marker alone.
    /// 13: reaching a furniture entry can be proved on continuous walking ground between the sampled points.
    /// 14: an NPC's movement takes account of the winning collision layers of individual mesh bodies.
    /// 15: the short way to a seat ends at the same stand as the measured approach.
    /// 16: unknown furniture flags keep only the affected uses open.</summary>
    public const int SchemaVersion = 16;
    public const string JoinKind = "ACCESS-JOIN";
    public const string RecheckKind = "ACCESS-RECHECK";
    public const string Verified = "warnings";
    public const string OneCheck = "findings in this check";
    public const string NoResultLabel = "no count: neither check left a result in this run";
    public const string EarlierNotJoined = "The earlier saved access findings file holds two results that were not joined, so its warnings are not compared with this run; name the access-join.json of a bundle whose two checks were joined, or that ran one check.";
    public const string EarlierContradicts = "The earlier scan's saved access findings are damaged or contradict themselves, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan.";
    public const string EarlierUnread = "SkyWright could not read the earlier scan's saved access findings, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan.",
                        EarlierApart = "The NPC and player checks of the earlier scan did not measure the same thing, so nothing was compared with that scan and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan.";

    /// <summary>What the results say where the comparison asked for was refused (<paramref name="refusal"/>: the step's own sentence), so that it never looks as if none had been asked for. What the reader said of a file it could not read is about that file and not for a modder, and has a sentence of its own here; every other reason, one this version does not know among them, is shown as it was given.</summary>
    public static string NotCompared(string? refusal) => refusal switch { EarlierContradicts => EarlierContradicts, EarlierNotJoined => EarlierApart, OtherVersion => EarlierOtherVersion,
        { } said when !string.IsNullOrWhiteSpace(said) && !OfReading(said) => said, _ => EarlierUnread };

    // what Read and ReadFile say of a file they could not use, whole sentences only: their fixed ones, and the four that are made with a path or a number. Another version has its own sentence above
    static bool OfReading(string said) => said is CutShort or NotJson or NotThisKind or Damaged || MadeByReading.IsMatch(said);
    static readonly System.Text.RegularExpressions.Regex MadeByReading = new(@"^(?:The saved access findings file .+ could not be opened \(.+\); check that it exists and that no other program holds it\."
        + @"|Interaction \d+ of the \d+ not settled in the saved access findings file (?:is empty|does not say which object it is with|has no result|gives no reason), so nothing in the file is read; make the bundle again to write it\."
        + @"|The (?:NPC|player) check's counts of interactions not settled are missing from the saved access findings file, so nothing in the file is read; make the bundle again to write it\."
        + @"|The joined access file counts -?\d+ interactions not settled for the reason \w+ and lists at least \d+, so its counts are wrong; run the scan again\.)\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline);

    internal static string NpcVersionProblem(string? version) => string.IsNullOrWhiteSpace(version)
        ? "did not record which version of the NPC check it used" : "used a different version of the NPC check";

    /// <summary>Why the NPC result of a scan packaged by this version cannot be the basis for a comparison.</summary>
    public static string EarlierNpcVersion(string? version) =>
        $"The earlier scan {NpcVersionProblem(version)}, so scan that load order again before comparing its warnings.";

    internal const string NoneCompared = "No NPC warnings were compared or marked fixed.";
    /// <summary>What is said when the earlier scan's folder holds other results than the ones that were opened and chosen.</summary>
    public static string EarlierChanged(string folder) => $"The earlier scan in {folder} changed after you opened it. {NoneCompared} Open those results again, then start a new scan.";

    const string NoneCalledFixed = "so nothing was compared with that scan and none of its warnings is called fixed; ";
    public const string EarlierNoNpcCheck = "The NPC check did not finish in the earlier scan, " + NoneCalledFixed + "scan that earlier setup again with the check on, then compare with the new scan.",
                        EarlierNoLoadOrder = "The earlier scan did not record its load order, " + NoneCalledFixed + "scan that earlier setup again, then compare with the new scan.",
                        ThisNoLoadOrder = "This scan did not record its load order, " + NoneCalledFixed + "scan these mods again, then compare with the earlier scan.",
                        NeitherLoadOrder = "Neither scan recorded its load order, " + NoneCalledFixed + "scan the earlier setup and these mods again, then compare the two.";

    /// <summary>What is said when plugins of the earlier scan's load order are in this one no more: what their going means for its warnings is not guessed.</summary>
    public static string EarlierPluginsGone(IReadOnlyList<string> gone) =>
        $"The load orders differ: {string.Join(", ", gone)} {(gone.Count == 1 ? "was in the earlier scan and is" : "were in the earlier scan and are")} not in this one, {NoneCalledFixed}turn {(gone.Count == 1 ? "it" : "them")} back on and scan again.";

    /// <summary>What is said when two plugins both scans hold have changed places.</summary>
    public static string EarlierOrderChanged(string first, string second) =>
        $"The load order has changed: {first} loaded before {second} in the earlier scan and loads after it now, {NoneCalledFixed}put them back in that order and scan again, or scan the earlier setup again in the new order.";

    public const string RefusedLabel = "no combined count: the two checks' results were not joined, so each check's findings are listed under its own label";

    public const string CutShort = "The saved access findings file is cut short, so nothing in it is read; make the bundle again to write it whole.";
    public const string NotJson = "The saved access findings file is not JSON, so nothing in it is read; make the bundle again to write it.";
    public const string NotThisKind = "The file names no format version and kind of a saved access findings file, so nothing in it is read; name the access-join.json of a bundle.";
    public const string Damaged = "The saved access findings file has this format version but its contents do not fit it, so nothing in it is read; make the bundle again to write it.";
    /// <summary>All a modder reads of a scan whose joined file or recheck has another format.</summary>
    public const string OtherVersion = "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again.";
    /// <summary>The same of an earlier scan, said beside the findings of a scan that can be used.</summary>
    public const string EarlierOtherVersion = "The earlier scan was made by another version of SkyWright, and this version cannot use it, so nothing was compared with it and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan.";
    public static string CannotOpen(string path, string why) =>
        $"The saved access findings file {path} could not be opened ({why}); check that it exists and that no other program holds it.";

    /// <summary>What is said of access checks a scan did not run: they were off, or (<paramref name="applied"/> false) nothing in
    /// the scan was theirs to check. No number and no all-clear.</summary>
    public static string NotRun(bool npc, bool player, bool applied = true)
    {
        string who = npc && player ? "The NPC check and the player check" : player ? "The player check" : "The NPC check";
        string how = !applied ? "had nothing to check in this scan" : npc && player ? "were off for this scan" : "was off for this scan";
        return $"{who} {how}, so nothing is said here about {(npc && player ? "NPCs or the player" : player ? "the player" : "NPCs")} getting to chairs, beds and other objects.";
    }

    /// <summary>Where a bundle holds its saved access findings and its saved recheck, from the bundle's folder.</summary>
    public const string BundleFile = "enrichment/access-join/access-join.json", BundleRecheckFile = "enrichment/access-join/access-recheck.json";

    /// <summary>The saved access findings file of the bundle in <paramref name="bundle"/>, whether or not it is there.</summary>
    public static string PathIn(string bundle) => Path.GetFullPath(Path.Combine(bundle, BundleFile));

    /// <summary>The saved recheck file of the bundle in <paramref name="bundle"/>, whether or not it is there.</summary>
    public static string RecheckPathIn(string bundle) => Path.GetFullPath(Path.Combine(bundle, BundleRecheckFile));

    public static string Write(AccessJoinSaved saved) => AccessJson.Write(saved);

    public static AccessJoinRead Read(string text)
    {
        if (Shape(text, JoinKind) is { } refused) return new(null, refused);
        try
        {
            var saved = AccessJson.Read<AccessJoinSaved>(text); var join = JsonNode.Parse(text)!["join"];
            return saved.Receipts is null || !Whole(saved.Join) || !HoldsLists(join) ? new(null, Damaged)
                 : NotCountable(saved.Join) is { } why ? new(null, why)
                 : Counted(saved.Join, join!, out string? wrong) is var counted && wrong is not null ? new(null, wrong) : new(saved with { Join = counted }, null);
        }
        // OverflowException: counts too large to add up, which no scan wrote
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            return new(null, Damaged);
        }
    }

    static string? EntryProblem(AccessJoinResult j) =>
        j.NotSettled.Concat(j.NotLost).Concat(j.OnlyCreatures).FirstOrDefault(AccessStanding.WrongEntry) is { } row
            ? $"The saved entry information for {row.TargetName ?? row.Use.Target} is inconsistent. Scan the same mods again." : null;

    /// <summary>What of the interactions not settled the file leaves out, so that they cannot be counted, in one sentence, or null.</summary>
    static string? NotCountable(AccessJoinResult j)
    {
        const string Then = ", so nothing in the file is read; make the bundle again to write it.";
        for (int i = 0; i < j.NotSettled.Count; i++)
            if (j.NotSettled[i] switch { null => "is empty", { Use: null } => "does not say which object it is with", { Outcome: null } => "has no result", { Outcome.Reason: null } => "gives no reason", { Outcome: { } o } when AccessDoorPoseWords.LimitMisplaced(o) => "does not say what was found with its doors where they stood", _ => null } is { } gap)
                return $"Interaction {i + 1} of the {j.NotSettled.Count} not settled in the saved access findings file {gap}{Then}";
        foreach (var (lines, check) in new[] { (j.NpcCoverage, "NPC"), (j.PlayerCoverage, "player") })
            if (lines is null || lines.Any(l => l?.NotAssessed is null)) return $"The {check} check's counts of interactions not settled are missing from the saved access findings file{Then}";
        return EntryProblem(j) ?? j.CheckViews.Select(NotCountable).FirstOrDefault(w => w is not null);
    }

    /// <summary>The join with its counts of reasons under the codes its uses are read with. An older reason can be read under another code, and which one depends on the values saved with it, so each such use moves its own count from the one to the
    /// other and nothing else changes: counts that did not fit the saved uses are as far off as they were (<see cref="TotalsDisagreement"/>). <paramref name="wrong"/>: the file counts fewer of a reason than it lists, so nothing was moved.</summary>
    static AccessJoinResult Counted(AccessJoinResult j, JsonNode saved, out string? wrong)
    {
        wrong = null; var counts = new Dictionary<NotAssessedCode, int>(j.Totals.NotAssessed); var from = new Dictionary<NotAssessedCode, int>(); var moved = new HashSet<AccessCheckKind>(); var uses = saved["notSettled"]!.AsArray();
        for (int i = 0; i < j.NotSettled.Count; i++)
        {
            if (j.NotSettled[i].Outcome is not { Kind: AccessOutcomeKind.NotAssessed, Reason: { } read } || (string?)uses[i]?["outcome"]?["reason"]?["code"] is not { } code) continue;
            var was = NotAssessedReason.CountedAs(code); if (was == read.Code) continue;
            moved.Add(j.NotSettled[i].Use.Kind); from[was] = from.GetValueOrDefault(was) + 1; counts[was] = checked(counts.GetValueOrDefault(was) - 1); counts[read.Code] = checked(counts.GetValueOrDefault(read.Code) + 1);
        }
        foreach (var (code, n) in from)
            if (counts[code] < 0) { wrong = $"The joined access file counts {j.Totals.NotAssessed.GetValueOrDefault(code)} interactions not settled for the reason {code} and lists at least {n}, so its counts are wrong; run the scan again."; return j; }
            else if (counts[code] == 0) counts.Remove(code);
        var views = new List<AccessJoinResult>();
        for (int i = 0; i < j.CheckViews.Count; i++) { views.Add(Counted(j.CheckViews[i], saved["checkViews"]![i]!, out wrong)); if (wrong is not null) return j; }
        // the line a check's own result kept, where it speaks for just these uses (AccessCheckResult.Counted): recounted from them, as the check's result is when it is read
        IReadOnlyList<AccessCoverage> Line(IReadOnlyList<AccessCoverage> lines, AccessCheckKind kind)
        {
            var now = j.NotSettled.Where(u => u.Use.Kind == kind && u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count());
            return from.Count == 0 || lines is not [var line] || !moved.Contains(kind) || line.NotAssessed.Values.Sum() != now.Values.Sum() ? lines : [line with { NotAssessed = now }];
        }
        return j with { CheckViews = views, NpcCoverage = Line(j.NpcCoverage, AccessCheckKind.NpcAccess), PlayerCoverage = Line(j.PlayerCoverage, AccessCheckKind.PlayerAccess), Totals = from.Count == 0 ? j.Totals : j.Totals with { NotAssessed = new SortedDictionary<NotAssessedCode, int>(counts) } };
    }

    // a list the text leaves out would read as empty, which is not what an earlier run found
    static readonly string[] Lists = ["warnings", "totals", "notLost", "refusals", "rows", "notSettled", "npcCoverage", "playerCoverage", "checkViews", "checks", "keepsAccess", "notSettledGroups", "notLostWords", "onlyCreatures", "onlyCreaturesGroups"];
    static bool HoldsLists(JsonNode? join) =>
        join is JsonObject o && Lists.All(o.ContainsKey) && o["checkViews"] is JsonArray views && views.All(HoldsLists);

    // every list and total a reader counts from is there
    static bool Whole(AccessJoinResult? j) =>
        j is { View: not null, Warnings: not null, Totals.NotAssessed: not null, NotLost: not null, Refusals: not null, Rows: not null, NotSettled: not null, CheckViews: not null,
                  Checks: not null, KeepsAccess: not null, NotSettledGroups: not null, NotLostWords: not null, OnlyCreatures: not null, OnlyCreaturesGroups: not null }
        && j.ClearInRoom?.All(c => c is { Use: not null, Cell: not null, Open: not null, Blocked: not null, OpenBefore: not null, Words: not null }) != false
        && j.CheckViews.All(Whole);

    public static AccessJoinRead ReadFile(string path)
    {
        try { return Read(File.ReadAllText(path)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(null, CannotOpen(path, "it does not exist")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(null, CannotOpen(path, "another program holds it or reading it is not allowed")); }
    }

    public static string WriteRecheck(AccessRecheckSaved saved) => AccessJson.Write(saved);

    /// <summary>Whether the text is a recheck of another format, which is no damage.</summary>
    public static bool RecheckOfOtherVersion(string text) => Shape(text, RecheckKind) == OtherVersion;

    /// <summary>A saved recheck read back, or null when the text is not one of this version.</summary>
    public static AccessRecheckSaved? ReadRecheck(string text)
    {
        if (Shape(text, RecheckKind) is not null) return null;
        try { return AccessJson.Read<AccessRecheckSaved>(text) is { Recheck: not null } r ? r : null; }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException) { return null; }
    }

    /// <summary>Why the text is not a whole JSON object of this kind and version, in one sentence, or null.</summary>
    static string? Shape(string text, string kind)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') end--;
        if (end == 0) return CutShort;
        // a scan that does not treat the end of the text as the end of the document: a document stopped part way is cut short
        var reader = new Utf8JsonReader(bytes.AsSpan(0, end), isFinalBlock: false, default);
        try { while (reader.Read()) { } }
        catch (JsonException) { return NotJson; }
        if (reader.CurrentDepth > 0 || reader.BytesConsumed < end) return CutShort;
        try
        {
            // only a whole number is a format: anything else there names none, and says nothing of who made the file
            if (JsonNode.Parse(text) is not JsonObject o || o["kind"] is not JsonValue k || !k.TryGetValue<string>(out var got) || got != kind
                || o["schemaVersion"] is not JsonValue v || !v.TryGetValue<long>(out var n)) return NotThisKind;
            return n == SchemaVersion ? null : OtherVersion;
        }
        catch (JsonException) { return NotJson; }
        catch (ArgumentException) { return Damaged; }   // a property written twice, found when the first one is looked up
    }

    /// <summary>The validator's rule on a saved join (brief S3b turn 2 item 4): its totals equal what its warnings, rows and
    /// uses not lost give (recomputed by the join's own rule), its rows are those its warnings rest on, and a combined count stands only on a verified join. Null when
    /// they agree, else one sentence naming the first total that differs. <paramref name="names"/>: what the scan read, for an interaction the sentence is about; null: its reference alone tells which.</summary>
    public static string? TotalsDisagreement(AccessJoinSaved saved, AccessNames? names = null)
    {
        // a list that is there and empty of anything a reader can use (null) is no form a scan writes
        try { return Compared(saved, names ?? AccessNames.None); }
        catch (Exception e) when (AccessJoinCheck.DoesNotFit(e)) { return "The joined file lacks something that its totals or its warnings rest on."; }
    }

    static string? Compared(AccessJoinSaved saved, AccessNames names)
    {
        // a refused join's views of one check each hold their own totals
        foreach (var v in saved.Join.CheckViews)
            if (Compared(saved with { Join = v, CombinedWarnings = null }, names) is { } inView) return inView;
        var j = saved.Join;
        if (EntryProblem(j) is { } wrong) return wrong;
        var want = AccessJoin.Totals(j.Warnings, j.Rows, [.. j.NotLost, .. j.NotSettled, .. j.OnlyCreatures], j.KeepsAccess, j.Checks);
        var got = j.Totals;
        string? Diff(string what, object? a, object? b) => Equals(a, b) ? null : $"The joined file counts {a ?? "no number of"} {what} and its rows give {b ?? "none"}.";
        string Counts(IReadOnlyDictionary<NotAssessedCode, int> d) => string.Join(", ", d.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}"));
        // an interaction as a modder finds it: its object, its room where the file says one, and the object's reference
        string It(AccessUse use, string? cell, string? saved = null) => names.WithReference(names.Object(use.Target, saved) + (cell is null ? "" : $" in {names.Place(cell)}"), AccessNames.Reference(use.Target));
        string Wrong(string it, string what) => $"The saved result lists {it} {what}. It was changed or is damaged; scan the same mods again.";
        string? Twice<T>(IEnumerable<T> items, Func<T, string> id, Func<T, string> it, string what) =>
            items.GroupBy(id, AccessIdentity.Same).FirstOrDefault(g => g.Count() > 1) is { } g ? Wrong(it(g.First()), $"{what} {g.Count()} times") : null;
        const string RoomOnly = "as clear inside its room only";
        string? InRoom()
        {
            var its = (j.ClearInRoom ?? []).Select(c => (Key: AccessIdentity.Use(c.Use), It: It(c.Use, c.Cell, c.TargetName), Named: c.Open.Concat(c.Blocked).ToList(), Before: c.OpenBefore, c.Users, c.NotReaching)).ToList(); var keeps = j.KeepsAccess.ToHashSet(AccessIdentity.Same);
            return Twice(its, x => x.Key, x => x.It, RoomOnly)
                ?? its.Where(x => !keeps.Contains(x.Key)).Select(x => Only(x.It, "not among the interactions measured clear")).FirstOrDefault()
                ?? its.Where(x => x.Named.Count == 0 && x.Users is null && x.NotReaching is null).Select(x => Only(x.It, "names no NPC whose walk is open or blocked")).FirstOrDefault()
                ?? its.Where(x => x.Users is not (null or AccessUsersKind.People or AccessUsersKind.NotRead)).Select(x => Only(x.It, "does not say what of its users was not judged")).FirstOrDefault()
                ?? its.Where(x => x.NotReaching is { } them && (them.Count == 0 || !them.All(a => a is not null && AccessIdentity.IsKey(a)) || them.Distinct(AccessIdentity.SameSlot).Count() < them.Count)).Select(x => Only(x.It, "does not say which of its users did not get there")).FirstOrDefault()
                ?? its.Where(x => !x.Named.Concat(x.Before).All(AccessIdentity.IsKey)).Select(x => Only(x.It, "does not say whose walk is open or blocked")).FirstOrDefault()
                // each named NPC's walk has one answer: open or blocked
                ?? its.Select(x => x.Named.GroupBy(n => n, AccessIdentity.SameSlot).FirstOrDefault(g => g.Count() > 1) is { } g ? Only(x.It, $"lists the walk of {names.Actor(g.Last())} more than once") : null).FirstOrDefault(s => s is not null)
                ?? (j.ClearInRoom ?? []).Where(c => c.OpenBefore.Except(c.Blocked, AccessIdentity.SameSlot).Any()).Select(c => Only(It(c.Use, c.Cell, c.TargetName), "calls a walk open before that it does not list as blocked")).FirstOrDefault();
            string Only(string it, string what) => Wrong(it, $"{RoomOnly}, but {what}");
        }
        // an interaction has one result: it is measured clear, not settled, out of reach without being a warning, blocked, or for animals and monsters only
        string? Apart()
        {
            var seen = new Dictionary<string, string>(AccessIdentity.Same);
            foreach (var (what, keys) in new (string, IEnumerable<string>)[]
            {
                ("among the interactions measured clear", j.KeepsAccess), ("as not settled", j.NotSettled.Select(u => AccessIdentity.Use(u.Use))), ("as out of reach without a warning", j.NotLost.Select(u => AccessIdentity.Use(u.Use))),
                ("as blocked", j.Rows.Select(r => AccessIdentity.Use(r.Use)).Distinct(AccessIdentity.Same)), ("as used by animals or monsters only", j.OnlyCreatures.Select(u => AccessIdentity.Use(u.Use))),
            })
                foreach (string key in keys)
                    if (!seen.TryAdd(key, what) && seen[key] != what) return Wrong(AccessIdentity.ParseUse(key) is { } use ? It(use, null) : "an interaction it does not name", $"both {seen[key]} and {what}");
            var grouped = j.OnlyCreaturesGroups.SelectMany(g => g.Uses).ToList();
            return grouped.Count == j.OnlyCreatures.Count && grouped.ToHashSet(AccessIdentity.Same).SetEquals(j.OnlyCreatures.Select(u => AccessIdentity.Use(u.Use))) ? null
                : "The saved result's sentences about the objects used by animals or monsters only do not cover those objects. It was changed or is damaged; scan the same mods again.";
        }
        return Twice(j.Rows, r => r.Identity, r => It(r.Use, r.Cell), "as blocked by one change")
            ?? Twice(j.KeepsAccess, k => k, k => AccessIdentity.ParseUse(k) is { } use ? It(use, null) : "an interaction it does not name", "among the interactions measured clear")
            ?? Twice(j.OnlyCreatures, u => AccessIdentity.Use(u.Use), u => It(u.Use, u.Cell, u.TargetName), "among the interactions of animals and monsters")
            ?? j.OnlyCreatures.Where(u => u is not { Outcome.Kind: AccessOutcomeKind.OnlyCreatures, Users: { Kind: AccessUsersKind.CreaturesOnly, Creatures.Count: > 0 } } || !u.Users.Creatures.All(c => c is not null && AccessIdentity.IsKey(c.Actor) && Enum.IsDefined(c.Tie) && Enum.IsDefined(c.Way))).Select(u => Wrong(It(u.Use, u.Cell, u.TargetName), "as used by animals or monsters only, but does not say which")).FirstOrDefault()
            ?? j.OnlyCreatures.Where(u => u is not { SpeaksFor: null, SpeaksForNotRead: null, SpeaksForPossible: null }).Select(u => Wrong(It(u.Use, u.Cell, u.TargetName), "as used by animals or monsters only and counts people for it, although no way was checked for a person")).FirstOrDefault()
            ?? ((IEnumerable<AccessUseResult>)[.. j.NotLost, .. j.NotSettled]).Where(AccessStanding.WronglyNobodys).Select(u => Wrong(It(u.Use, u.Cell, u.TargetName), "as tied to nobody, and also whom the records send to it")).FirstOrDefault()
            ?? Apart()
            ?? InRoom()
            ?? AccessCauses.RowsDisagreement(j.Warnings, j.Rows)
            ?? Diff("warnings", got.Warnings, want.Warnings)
            ?? Diff("lost uses", got.LostUses, want.LostUses)
            ?? Diff("NPC impacts", got.NpcImpacts, want.NpcImpacts)
            ?? Diff("NPC walks to a load door", got.NpcLoadDoors, want.NpcLoadDoors)
            ?? Diff("player impacts", got.PlayerImpacts, want.PlayerImpacts)
            ?? Diff("uses listed under several changes", got.ListedUnderSeveral, want.ListedUnderSeveral)
            ?? Diff("uses blocked inside one mod", got.InsideOneMod, want.InsideOneMod)
            ?? Diff("uses not assessed by reason", $"[{Counts(got.NotAssessed)}]", $"[{Counts(want.NotAssessed)}]")
            ?? Diff("warnings hosted by another check's row", got.HostedElsewhere, want.HostedElsewhere)
            ?? Diff("NPC uses that keep access", got.NpcAccessible, want.NpcAccessible)
            ?? Diff("NPC uses that are for animals or monsters only", got.NpcOnlyCreatures, want.NpcOnlyCreatures)
            ?? Diff("player uses that keep access", got.PlayerAccessible, want.PlayerAccessible)
            ?? (saved.CombinedWarnings != (j.Verified ? got.Warnings - got.HostedElsewhere : null)
                ? $"The joined file gives a combined warning count of {saved.CombinedWarnings?.ToString() ?? "none"} on a view that is {(j.Verified ? "" : "not ")}a verified join."
                : null);
    }
}

/// <summary>The join as the bundle step runs it (plan 2.9 "The join"): reads each program's result, joins through
/// <see cref="AccessJoin"/> (which groups through <see cref="AccessCauses"/>), and rechecks an earlier saved join through
/// <see cref="AccessRecheck"/>. Nothing here groups, counts or answers a row on its own.</summary>
public static class AccessJoinStep
{
    public const string NoOtherRows = "No other check's warnings were compared with these, so none here is counted under another check's warning.";

    public static string OtherRowsCompared(int n) =>
        $"{n} {(n == 1 ? "warning" : "warnings")} of the navmesh check {(n == 1 ? "was" : "were")} compared with these; a warning here is counted under one of them only when both name the same broken connection and the same navmesh edit repairs it.";

    static string Name(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? "NPC check" : "player check";

    /// <summary>The receipt the join reads and the summary the file keeps. A program that ran but left no file is absent; a
    /// file that is not an access result is failed. An incompatible NPC result keeps its origin and any version it
    /// named, never its rows or counts. A recheck also needs to tell why its earlier warnings have no answer.</summary>
    static (AccessReceipt Receipt, AccessJoinReceipt Summary, AccessSentence? Refusal) Receipt(AccessCheckFile f)
    {
        var state = f.State;
        AccessSentence? refusal = null;
        string? incompatible = null;
        string? why = f.Why;
        AccessCheckResult? result = null;
        if (state == AccessProgramState.Ran)
        {
            if (f.ResultText is null)
            {
                state = AccessProgramState.Absent;
                why ??= $"The {Name(f.Kind)} left no result file, so its uses are not in this view.";
            }
            else
            {
                try
                {
                    var read = AccessJson.Read<AccessCheckResult>(f.ResultText);
                    // A current scan must have everything needed to identify its measurements, even when it
                    // found no repair. The join writes this identity and the recheck reads it to check repairs.
                    if (read is { Kind: AccessCheckKind.NpcAccess, Configuration: { } cfgRead } && !read.NeedsNewNpcScan())
                        _ = cfgRead.Canonical();
                    result = read;
                }
                catch (Exception e) when (AccessJoinCheck.DoesNotFit(e)) { }
                if (result is not { Implemented: true, Uses: not null, Coverage: not null, BaseAnswers: not null })
                    why = $"The {Name(f.Kind)}'s result file {f.ResultPath} could not be read as an access result, so its uses are not in this view.";
                else if (result.Kind != f.Kind)
                    why = $"The {Name(f.Kind)}'s result file {f.ResultPath} holds the {Name(result.Kind)}'s result, so the {Name(f.Kind)}'s uses are not in this view.";
                else if (result.NeedsNewNpcScan())
                {
                    incompatible = result.Configuration?.ModelVersion;
                    string problem = AccessJoinFile.NpcVersionProblem(incompatible);
                    why = $"This scan {problem}, so scan the same mods again.";
                    refusal = result.Configuration is null
                        ? new("The later NPC result does not name the configuration it ran on.", AccessConfigurationIdentity.SideBySideOpen)
                        : new($"The later scan {problem}.", "A change in the check could explain a difference in the warnings.");
                    state = AccessProgramState.Incompatible;
                }
                else if (AccessStanding.Contradiction(result) is { } wrong)
                    why = $"The {Name(f.Kind)}'s result file {f.ResultPath} {wrong}. It was changed or is damaged, so its uses are not in this view; scan the same mods again.";
                if (why is not null)
                {
                    if (state == AccessProgramState.Ran) state = AccessProgramState.Failed;
                    result = null;
                }
            }
        }
        var cfg = result?.Configuration;
        string baseline = cfg?.Arms is { } arms ? AccessPreviousState.OfArm(arms.PreviousArm).Key : "";
        string setup = cfg is null ? "" : cfg.Setup.Setup?.Name ?? "a setup that was not identified";
        string version = cfg?.ModelVersion ?? incompatible ?? "";
        var receipt = new AccessReceipt(f.Kind, state, result, f.Arm, f.InputDigest, baseline, setup, version) { Arms = cfg?.Arms, NotInThisVersion = f.NotInThisVersion };
        var summary = new AccessJoinReceipt(f.Kind, state, f.Arm, f.InputDigest, baseline, setup, version, f.ReceiptId, f.Program, f.ProgramSha256,
                                            f.ResultPath, f.ResultSha256, state == AccessProgramState.Ran ? null : why);
        return (receipt, summary, refusal);
    }

    /// <summary>The saved join of the two results and the other checks' rows. <paramref name="noOtherRows"/>: one sentence saying why
    /// there are none, when there are none.</summary>
    public static AccessJoinSaved Make(AccessCheckFile npc, AccessCheckFile player, IReadOnlyList<OtherCheckRow> otherRows, AccessNames? names = null, string? noOtherRows = null)
    {
        var (n, ns, _) = Receipt(npc);
        var (p, ps, _) = Receipt(player);
        var join = AccessJoin.Join(n, p, otherRows, names);
        return new AccessJoinSaved(AccessJoinFile.SchemaVersion, AccessJoinFile.JoinKind, join, [ns, ps],
                                   join.Verified ? join.Totals.Warnings - join.Totals.HostedElsewhere : null, join.Verified ? AccessJoinFile.Verified : join.CheckViews.Count > 0 ? AccessJoinFile.RefusedLabel
                                   : n.State != AccessProgramState.Ran && p.State != AccessProgramState.Ran ? AccessJoinFile.NoResultLabel : AccessJoinFile.OneCheck,
                                   otherRows.Count == 0 ? noOtherRows ?? NoOtherRows : OtherRowsCompared(otherRows.Select(r => r.Identity).Distinct(StringComparer.Ordinal).Count()))
        { ComparedRows = AccessRowComparison.Saved(otherRows) };
    }

    /// <summary>A recheck of an earlier saved join against the checks' later results (plan 2.10): every earlier row and warning
    /// answered by <see cref="AccessRecheck.Of"/>, which takes the checks' own answers to earlier rows and never reads a repair
    /// from an absent row; a check that did not run cleanly answers nothing. Refused in one sentence when the earlier file
    /// cannot be read or contradicts itself.</summary>
    public static AccessRecheckRead Recheck(string earlierText, AccessCheckFile npc, AccessCheckFile player, string? earlierSha256 = null, AccessNames? names = null,
                                            IReadOnlyList<string>? fixPlugins = null)
    {
        var earlier = AccessJoinFile.Read(earlierText);
        if (earlier.Saved is null) return new(null, earlier.Refusal);
        var before = earlier.Saved.Join;
        if (before.Checks.Count == 0 && earlier.Saved.Receipts.FirstOrDefault(r => r is { Kind: AccessCheckKind.NpcAccess }) is { State: AccessProgramState.Incompatible } old)
            return new(null, AccessJoinFile.EarlierNpcVersion(old.EvidenceVersion));
        var (n, ns, versionRefusal) = Receipt(npc);
        var (p, ps, _) = Receipt(player);
        if (before.CheckViews.Count > 0) return new(null, AccessJoinFile.EarlierNotJoined);
        // an answer rests on the rows of its warning, so a row that is gone or stands under none would be a repair nobody measured
        if (AccessJoinFile.TotalsDisagreement(earlier.Saved) is not null) return new(null, AccessJoinFile.EarlierContradicts);
        // before any answer: a check that compared nothing answered nothing
        foreach (var now in new[] { n.Result, p.Result })
        {
            if (now is { ComparisonContradicted: true }) return new(null, AccessCheckResult.ComparisonContradictsItself);
            if (now?.NothingCompared is { } nothing) return new(null, nothing);
        }
        // a result that names no configuration identity is not compared as if it were the same one (AccessRecheck.Refusal)
        AccessSentence? unnamed = versionRefusal;
        AccessCheckResult? Named(AccessReceipt now, AccessConfigurationIdentity? then)
        {
            if (now.State != AccessProgramState.Ran || now.Result is not { } result) return null;
            if (then is not null && result.Configuration is not null || !before.Rows.Any(x => x.Use.Kind == now.Kind)) return result;
            unnamed ??= new($"The {(then is null ? "earlier" : "later")} {(now.Kind == AccessCheckKind.NpcAccess ? "NPC" : "player")} result does not name the configuration it ran on.",
                            AccessConfigurationIdentity.SideBySideOpen);
            return null;
        }
        AccessRecheckResult r; var (npcNow, playerNow) = (Named(n, before.NpcConfiguration), Named(p, before.PlayerConfiguration));
        // whatever else the earlier file lacks costs the comparison, never the scan that asked for it
        try { r = AccessRecheck.Of(before, npcNow, playerNow, names, fixPlugins); }
        catch (Exception e) when (AccessJoinCheck.DoesNotFit(e)) { return new(null, AccessJoinFile.EarlierContradicts); }
        if (r.Refusal is null && unnamed is not null) r = r with { Refusal = unnamed, NotCompared = AccessRecheck.Unused(npcNow, playerNow) };
        string sha = earlierSha256 ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(earlierText)));
        return new(new AccessRecheckSaved(AccessJoinFile.SchemaVersion, AccessJoinFile.RecheckKind, sha, [ns, ps], r), null);
    }
}
