using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkyWright.Engine;

/// <summary>Which SkyWright wrote a bundle's joined access file, against the one that reads it: the same build, another one, or not recorded.</summary>
public enum AccessWriter { Same, Another, Unknown }

/// <summary>Whether a bundle's saved join holds what the checks' results in that bundle give. The saved text is compared as it stands, before any of it is read as a type, because reading an older file moves its reasons and counts to
/// this version's. What it says of the interactions is the same for every writer; only the sentences may be worded otherwise by another version, and those are not judged but made again.</summary>
public static class AccessJoinCheck
{
    public const string ByAnother = "The saved findings were written by another version of SkyWright. Their data matches the scan's results, and the sentences here are this version's.",
                        ByUnknown = "The saved findings do not record which version of SkyWright wrote them. Their data matches the scan's results, and the sentences here are this version's.";

    public const string AnswersByAnother = "The saved answers to the earlier scan were written by another version of SkyWright. Their data matches the scan's results, and the sentences here are this version's.",
                        AnswersByUnknown = "The saved answers to the earlier scan do not record which version of SkyWright wrote them. Their data matches the scan's results, and the sentences here are this version's.",
                        NoEarlierFile = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format, counts and states of the saved answers.",
                        NoEarlierFileOrLinks = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format and states of the answers. The answers do not say which warning each belongs to, so SkyWright could not verify the counts for each warning.";

    /// <summary>What was not checked of a recheck whose earlier file is not there: without the warnings of its answers (saved before they were kept), the counts of a warning neither.</summary>
    public static string NotChecked(AccessRecheckResult r) => r.Warnings.Count > 0 && r.Members.All(m => m.FindingId is null) ? NoEarlierFileOrLinks : NoEarlierFile;

    /// <summary>What is said in place of findings, or of the answers to an earlier scan, that no check of the results speaks for: what went wrong, and what to try. A file that is not the one that was checked can be made again by another scan; a check too old to say
    /// what it found would leave that out of another scan as well.</summary>
    public const string FindingsNotVerified = "SkyWright could not verify the saved access findings file, so it hid the NPC and player access findings. Scanning the same mods again may help.",
                        AnswersNotMatched = "SkyWright could not match the saved answers to the earlier scan's warnings to the files it verified, so it hid them. Scanning again with that earlier scan selected may help.",
                        FindingsNotRecorded = "The check of these results did not record which version of SkyWright wrote the saved access findings file or which file it confirmed, so SkyWright hid the NPC and player access findings. Open this scan with the latest SkyWright and its matching tools.",
                        AnswersNotRecorded = "The check of these results did not record whether the saved answers to the earlier scan's warnings agree with this scan, so SkyWright hid those answers. Open this scan with the latest SkyWright and its matching tools.";

    public static string? AnswersNotice(AccessWriter writer) => writer switch { AccessWriter.Another => AnswersByAnother, AccessWriter.Unknown => AnswersByUnknown, _ => null };

    public static string? Notice(AccessWriter writer) => writer switch { AccessWriter.Another => ByAnother, AccessWriter.Unknown => ByUnknown, _ => null };

    // the properties that hold sentences, by their path without the places in a list; "view" stands for the join and for each view of a refused one. Everything not here is data
    static readonly HashSet<string> Sentences = new(StringComparer.Ordinal)
    {
        "countLabel", "otherChecksRows", "receipts.why", "comparedRows.why", "comparedRows.title",
        "view.view", "view.refusals", "view.withoutNumber", "view.words", "view.notLostWords.words", "view.clearInRoom.words", "view.currentWarnings.words",
        "view.warnings.words", "view.warnings.hostTitle", "view.warnings.notCompared.why", "view.warnings.notCompared.title", "view.warnings.seeAlso.sentence", "view.warnings.impacts.words", "view.warnings.impacts.notTried",
        "view.rows.words", "view.rows.unusable",
        "recheck.refusal", "recheck.unansweredSaid", "recheck.rows.useWhy", "recheck.rows.causeWhy", "recheck.rows.units.why", "recheck.members.words", "recheck.members.reference", "recheck.warnings.words", "recheck.current.words",
    };

    // told apart below: a version may divide the interactions otherwise and count an older reason under its own code
    static readonly HashSet<string> OnTheirOwn = new(StringComparer.Ordinal) { "view.notSettledGroups", "view.totals.notAssessed", "view.npcCoverage", "view.playerCoverage" };

    /// <summary>What of the saved join is not what the results give, in one sentence without its last stop, or null. <paramref name="remade"/>: the join of the same results by this version.
    /// <paramref name="results"/>: each check's own result file, as it stands in the bundle.</summary>
    public static string? Disagreement(string saved, AccessJoinSaved remade, IReadOnlyDictionary<AccessCheckKind, string?> results, AccessNames names, AccessWriter writer)
    {
        try { return Compared(saved, remade, results, names, writer); }
        catch (Exception e) when (DoesNotFit(e)) { return "the joined file or a check's own result does not have the form this version reads"; }
    }

    internal static bool DoesNotFit(Exception e) => e is JsonException or InvalidOperationException or NullReferenceException or ArgumentException or FormatException or OverflowException or NotSupportedException or KeyNotFoundException;

    static string? Compared(string saved, AccessJoinSaved remade, IReadOnlyDictionary<AccessCheckKind, string?> results, AccessNames names, AccessWriter writer)
    {
        if (JsonNode.Parse(saved) is not JsonObject got) return "the joined file is not one whole object";
        var want = JsonNode.Parse(AccessJoinFile.Write(remade))!; var sources = new Dictionary<string, JsonObject>(AccessIdentity.Same); var lines = new Dictionary<string, JsonNode?>();
        foreach (var (kind, text) in results.OrderBy(p => p.Key))
            if (text is not null && remade.Receipts.Any(r => r.Kind == kind && r.State == AccessProgramState.Failed) && Contradiction(text) is { } wrong) return $"the {Name(kind)}'s own result {wrong}";
        foreach (var r in remade.Receipts.Where(r => r.State == AccessProgramState.Ran))
        {
            if (results.GetValueOrDefault(r.Kind) is not { } text || JsonNode.Parse(text) is not JsonObject own) return $"the {Name(r.Kind)}'s own result is not there to compare the joined file with";
            foreach (var use in own["uses"]!.AsArray()) sources.TryAdd(Key(use!["use"]), use.AsObject());
            string line = r.Kind == AccessCheckKind.NpcAccess ? "npcCoverage" : "playerCoverage"; lines[line] = own["coverage"];
            if (Miscounted(own["coverage"], own["uses"]!.AsArray()) is { } wrong) return $"the {Name(r.Kind)}'s own result {wrong}";
        }
        // a version that did not keep the interactions clear inside their room apart says nothing of them; what is shown is this version's, which has them
        if (writer != AccessWriter.Same)
            foreach (var (g, w) in Views(got["join"]!).Zip(Views(want["join"]!)))
                if (!g.AsObject().ContainsKey(InRoomList)) w.AsObject().Remove(InRoomList);
        if (Differs(got, want, "", "the joined file", null, sources) is { } d) return d;
        foreach (var (g, w) in Views(got["join"]!).Zip(Views(want["join"]!)))
        {
            var open = g["notSettled"]!.AsArray(); var counted = Codes(open);
            if (!Equal(g["totals"]!["notAssessed"], counted)) return $"the joined file counts the interactions not settled as {Said(g["totals"]!["notAssessed"])} and lists {Said(counted)}";
            foreach (var line in new[] { "npcCoverage", "playerCoverage" })
                if (!JsonNode.DeepEquals(g[line], w[line]) && !(w[line]!.AsArray().Count > 0 && JsonNode.DeepEquals(g[line], lines.GetValueOrDefault(line))))
                    return $"the joined file's counts of the {(line == "npcCoverage" ? "NPC" : "player")} check are not those of the check's own result";
            if (Groups(g["notSettledGroups"], open, names) is { } grouped) return grouped;
        }
        return writer == AccessWriter.Same && !JsonNode.DeepEquals(got, want) ? OtherSentence : null;
    }

    const string InRoomList = "clearInRoom";

    /// <summary>Said where a joined file does not say which clear interactions are clear inside their room only.</summary>
    public const string InRoomNotRecorded = "These results do not record whether another NPC's walk is open or blocked beside the interactions they call clear, so SkyWright hid the NPC and player access findings. Scan the same mods again.";

    /// <summary>Whether a view with the NPC check in it lacks that list, which is never read as none.</summary>
    public static bool LacksInRoom(AccessJoinResult j) => j.ClearInRoom is null && j.Checks.Contains(AccessCheckKind.NpcAccess) || j.CheckViews.Any(LacksInRoom);

    const string OtherSentence = "a sentence in it is not the one this version writes for the same results";

    /// <summary>What of the saved recheck is not what the earlier joined file and the results in the bundle give, in one sentence without its last stop, or null. <paramref name="remade"/>: the recheck of the same files by this version.</summary>
    public static string? Disagreement(string saved, AccessRecheckSaved remade, AccessWriter writer)
    {
        try
        {
            var got = JsonNode.Parse(saved); var want = JsonNode.Parse(AccessJoinFile.WriteRecheck(remade));
            return Differs(got, want, "", "the recheck", null, null) ?? (writer == AccessWriter.Same && !JsonNode.DeepEquals(got, want) ? OtherSentence : null);
        }
        catch (Exception e) when (DoesNotFit(e)) { return "the recheck does not have the form this version reads"; }
    }

    /// <summary>What of a recheck whose earlier file is not there does not fit together, in one sentence without its last stop, or null: every earlier row has one answer of its own state, every answer's warning is there, and a warning counts the uses of its own answers.</summary>
    public static string? OwnDisagreement(AccessRecheckResult r)
    {
        if (r.Rows is null || r.Members is null || r.Warnings is null) return "the recheck lacks its rows, its answers or its warnings";
        if ((r.Refusal is null) != (r.NotCompared is null)) return "the recheck does not say both why a check was not compared and which one";
        if (r.Warnings.Any(w => w?.FindingId is null)) return "the recheck has a warning that is empty or has no identity";
        if (r.Members.Any(m => m?.Identity is null) || !r.Members.Select(m => m.Identity).Order(StringComparer.Ordinal).SequenceEqual(r.Rows.Keys.Order(StringComparer.Ordinal))) return "the recheck does not answer each earlier interaction once";
        static UseStatus Use(AccessMemberState s) => s switch { AccessMemberState.ClearAgain => UseStatus.WorksAgain, AccessMemberState.StillBlocked => UseStatus.StillOutOfReach, AccessMemberState.NoLongerPresent => UseStatus.NoLongerPresent, _ => UseStatus.NotMeasured };
        if (r.Members.FirstOrDefault(m => r.Rows[m.Identity]?.Use != Use(m.State)) is { } other) return $"the recheck gives two states for the interaction {other.Identity}";
        // without the earlier file: a navmesh called put back has two states that agree, of the navmesh its row or its record names
        bool Badly(string identity, RowStatus s) => AccessRecheck.SaysPutBack(s) && (s.Cause != CauseStatus.Cleared || s.Navmesh is not { Earlier: { Digest.Length: > 0 } was, Later: { } now } || was != now || !identity.EndsWith("|" + was.Navmesh, StringComparison.OrdinalIgnoreCase))
            || s.Units?.Any(u => u is { State: AccessUnitState.PutBack } && !AccessNavmeshProof.Agrees(u.Unit, u.Navmesh)) == true;
        if (r.Rows.FirstOrDefault(x => x.Value is not null && Badly(x.Key, x.Value)).Key is { } badly) return $"the recheck calls a navmesh put back for the interaction {badly}, and its evidence does not show that";
        if (r.Warnings.GroupBy(w => w.FindingId, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice) return $"the recheck lists the warning {twice.Key} {twice.Count()} times";
        if (r.Warnings.FirstOrDefault(w => w.UsesWorkAgain < 0 || w.UsesStillOut < 0 || w.UsesNotMeasured < 0 || w.UsesGone < 0) is { } less) return $"the recheck counts fewer than no interactions for the warning {less.FindingId}";
        // before the answers' warnings are asked for: a clearance is not taken at its word for lack of them
        foreach (var w in r.Warnings.Where(w => w.Cleared))
            if (Unproved(r, w) is { } one) return $"the recheck calls the warning {w.FindingId} cleared, and its answers do not show that for {one}";
        if (r.Members.All(m => m.FindingId is null)) return null;   // saved before the answers kept their warning, or none was in one
        if (r.Members.FirstOrDefault(m => m.FindingId is not null && r.Warnings.All(w => w.FindingId != m.FindingId)) is { } lost) return $"the recheck puts the interaction {lost.Identity} under the warning {lost.FindingId}, which it does not list";
        static int Rank(UseStatus s) => s switch { UseStatus.StillOutOfReach => 0, UseStatus.NotMeasured => 1, UseStatus.NoLongerPresent => 2, _ => 3 };
        foreach (var w in r.Warnings)
        {
            // a use blocked by two changes is two members and one use, in the worst of their states; one with likely repairs only is one member however many they are
            var once = r.Members.Where(m => m.FindingId == w.FindingId).GroupBy(m => AccessIdentity.UseOf(m.Identity) ?? m.Identity, AccessIdentity.Same).Select(g => g.Select(m => Use(m.State)).OrderBy(Rank).First()).ToList();
            int N(UseStatus state) => once.Count(s => s == state);
            if (w.UsesWorkAgain != N(UseStatus.WorksAgain) || w.UsesStillOut != N(UseStatus.StillOutOfReach) || w.UsesNotMeasured != N(UseStatus.NotMeasured) || w.UsesGone != N(UseStatus.NoLongerPresent))
                return $"the recheck counts for the warning {w.FindingId} {w.UsesWorkAgain} interactions that work again, {w.UsesStillOut} still out of reach, {w.UsesNotMeasured} not measured and {w.UsesGone} no longer there, and lists {N(UseStatus.WorksAgain)}, {N(UseStatus.StillOutOfReach)}, {N(UseStatus.NotMeasured)} and {N(UseStatus.NoLongerPresent)}";
        }
        return null;
    }

    /// <summary>A use for which the changes of a warning called cleared were proved only together and are not shown gone or its way open by the saved answers, or null. An answer that names no warning may be any one's.</summary>
    static string? Unproved(AccessRecheckResult r, WarningRecheck w)
    {
        var rows = r.Members.Where(m => m.FindingId is null || m.FindingId == w.FindingId).Select(m => (m.Identity, Status: r.Rows[m.Identity], In: m.FindingId is null ? r.Warnings : [w])).ToList();
        bool Of(string identity, string use) => AccessIdentity.Same.Equals(AccessIdentity.UseOf(identity) ?? identity, use);
        if (rows.FirstOrDefault(x => x.Status.Units is not null && !x.In.Any(i => i.Together?.Any(t => Of(x.Identity, t.Use)) == true)).Identity is { } without) return without;
        return w.Together?.FirstOrDefault(t => rows.Where(x => Of(x.Identity, t.Use)).Select(x => (x.Identity, x.Status)).ToList() is var own && !(own.Count > 0 && t.State switch
        {
            AccessTogetherState.OpenAgain => own.All(x => x.Status is { Cause: CauseStatus.Cleared, Use: UseStatus.WorksAgain }),
            AccessTogetherState.AllGone => t.Changes.Count > 0 && t.Changes.All(c => AccessRecheck.Gone(c, own)),
            _ => false,
        }))?.Use;
    }

    // got against want, in order; the first difference
    static string? Differs(JsonNode? g, JsonNode? w, string path, string where, JsonObject? source, IReadOnlyDictionary<string, JsonObject>? sources)
    {
        bool said = Sentences.Contains(path);
        if (OnTheirOwn.Contains(path)) return g is JsonObject || g is JsonArray ? null : $"{where} is missing or is not a list";
        if (Kind(g) != Kind(w)) return said && path != "recheck.refusal" && (g is null || w is null || Kind(g) is JsonValueKind.String && Kind(w) is JsonValueKind.String) ? null : $"{where} is not of the kind this version writes";
        switch (g)
        {
            case JsonObject o:
                var t = w!.AsObject();
                if (o.FirstOrDefault(p => !t.ContainsKey(p.Key)) is { Key: { } more }) return $"{where} has the property {more}, which the results do not give";
                if (t.FirstOrDefault(p => !o.ContainsKey(p.Key)) is { Key: { } less }) return $"{where} lacks the property {less}";
                if (said) return null;
                if (o.ContainsKey("code") && o["parts"] is JsonObject) return Reason(o, t, where, source, sources);
                if (sources is not null && o["use"] is JsonObject use) source = sources.GetValueOrDefault(Key(use));
                foreach (var (name, value) in t)
                    if (Differs(o[name], value, name == "join" || path == "view" && name == "checkViews" ? "view" : path == "" ? name : path == "recheck" && name == "rows" ? "recheck.row" : path == "recheck.row" ? "recheck.rows" : $"{path}.{name}", $"{where}, {name}", source, sources) is { } d) return d;
                return null;
            case JsonArray a:
                var b = w!.AsArray(); if (said) return a.Count == 0 == (b.Count == 0) ? null : $"{where} is {(a.Count == 0 ? "empty and the results give one" : "there and the results give none")}"; if (a.Count != b.Count) return $"{where} lists {a.Count} and the results give {b.Count}";
                for (int i = 0; i < a.Count; i++) if (Differs(a[i], b[i], path, $"{where} {i + 1}", source, sources) is { } d) return d;
                return null;
            default: return said || JsonNode.DeepEquals(g, w) ? null : $"{where} is {g?.ToJsonString() ?? "empty"} and the results give {w?.ToJsonString() ?? "nothing"}";
        }
    }

    // a reason as this version reads it, and as the check itself saved it: an older one is written either way, and nothing is hidden by reading one as the other
    static string? Reason(JsonObject g, JsonObject w, string where, JsonObject? source, IReadOnlyDictionary<string, JsonObject>? sources)
    {
        if (Same(g, w)) return null;
        var read = JsonNode.Parse(AccessJson.Write(AccessJson.Read<NotAssessedReason>(g.ToJsonString())))!.AsObject();
        return Same(read, w) && (source is null ? sources?.Values ?? [] : [source]).Any(s => Reasons(s).Any(r => Same(r, g))) ? null : $"{where} gives another reason than the check's own result";
    }

    static bool Same(JsonObject a, JsonObject b) => JsonNode.DeepEquals(a["code"], b["code"]) && JsonNode.DeepEquals(a["parts"], b["parts"]);
    static JsonValueKind Kind(JsonNode? n) => n?.GetValueKind() is { } k ? k is JsonValueKind.False ? JsonValueKind.True : k : JsonValueKind.Null;
    static string Name(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? "NPC check" : "player check";
    static string Key(JsonNode? use) => AccessIdentity.Use(AccessJson.Read<AccessUse>(use!.ToJsonString()));
    static IEnumerable<JsonNode> Views(JsonNode join) => join["checkViews"]!.AsArray().Select(v => v!).Prepend(join);

    /// <summary>Every reason saved anywhere in <paramref name="n"/>.</summary>
    static IEnumerable<JsonObject> Reasons(JsonNode? n) => n switch
    {
        JsonObject o when o.ContainsKey("code") && o["parts"] is JsonObject => [o],
        JsonObject o => o.SelectMany(p => Reasons(p.Value)), JsonArray a => a.SelectMany(Reasons), _ => [],
    };

    /// <summary>How many of these interactions each reason left open, by the code as it is saved.</summary>
    static JsonObject Codes(JsonArray uses)
    {
        var n = new JsonObject();
        foreach (var g in uses.Select(u => (string?)u?["outcome"]?["reason"]?["code"]).OfType<string>().GroupBy(c => c, StringComparer.Ordinal)) n[g.Key] = g.Count();
        return n;
    }

    static bool Equal(JsonNode? a, JsonNode? b) => a is JsonObject && JsonNode.DeepEquals(a, b);
    static string Said(JsonNode? counts) => counts is JsonObject o && o.Count > 0 ? string.Join(", ", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value?.ToJsonString()}")) : "none";

    /// <summary>A check's one line of counts against the interactions beside it, where it adds up to all of them: the reasons and how many each left open are theirs. One counted as settled that was not is a wrong count as well. Null: they agree, or the line speaks for others too.</summary>
    static string? Miscounted(JsonNode? coverage, JsonArray uses)
    {
        if (coverage is not JsonArray { Count: 1 } a || a[0] is not JsonObject line) return null;
        static long Sum(JsonNode? n) => n is JsonObject o ? o.Sum(p => (long)p.Value!) : 0;
        var codes = Codes(uses);
        return (long)line["judged"]! + Sum(line["notAssessed"]) + Sum(line["setAside"]) != uses.Count || Equal(line["notAssessed"], codes) ? null
             : $"counts the interactions not settled as {Said(line["notAssessed"])} and lists {Said(codes)}";
    }

    static string? Contradiction(string text)
    {
        try { return AccessStanding.Contradiction(AccessJson.Read<AccessCheckResult>(text)); }
        catch (Exception e) when (DoesNotFit(e)) { return null; }   // one that cannot be read is said so by the join
    }

    /// <summary>Every interaction not settled is in exactly one group of its own check, code and shared object, however another version divided them.</summary>
    static string? Groups(JsonNode? groups, JsonArray open, AccessNames names)
    {
        var left = open.ToDictionary(u => Key(u!["use"]), u => u!, AccessIdentity.Same);
        foreach (var g in groups!.AsArray())
        {
            if (g is not JsonObject || g["uses"] is not JsonArray { Count: > 0 } uses) return "the joined file has a group of interactions not settled that lists none";
            foreach (var use in uses)
            {
                if (use is null || !left.Remove((string)use!, out var u)) return $"the joined file lists the interaction {(string?)use} in two groups of those not settled, or it is not one of them";
                var reason = u["outcome"]!["reason"]!; string kind = (string)u["use"]!["kind"]!;
                if ((string?)g["kind"] != kind || (string?)g["code"] != (string?)reason["code"] || (string?)g["shared"] != AccessWords.SharedBy(reason["parts"]!.AsObject().ToDictionary(p => p.Key, p => (string)p.Value!), names))
                    return $"the joined file lists the interaction {(string)use!} in a group with another reason than its own";
            }
        }
        return left.Count == 0 ? null : $"the joined file lists the interaction {left.Keys.Order(StringComparer.Ordinal).First()} in no group of those not settled";
    }
}
