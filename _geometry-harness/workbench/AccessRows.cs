using System.Text.Json;
using SkyWright.Engine;

namespace Workbench;

/// <summary>What the banner above the NPC and player access warnings stands on: a verified join of both checks; a view of one
/// check only (the other was skipped, stopped, stale, absent or failed); a view with neither check in it; a refused join; a
/// scan whose joined result is missing; one whose joined result could not be read. Only the first two carry a count (plan
/// 13.117 item 7: none of the others reads as zero).</summary>
internal enum AccessBanner { Joined, OneCheckOnly, NoCheck, Refused, Missing, Unreadable, Off }

/// <summary>What the access count counts: warnings of a verified join, or findings of one check only. No count at all is
/// <see cref="None"/> (refused, missing, unreadable): never shown as a zero.</summary>
internal enum AccessCountKind { Warnings, FindingsInThisCheck, None }

/// <summary>One row of the joined result that belongs to a warning, as the result gives it: its identity verbatim (what a
/// decision is stored under), its interaction, the outcome's step and conditions.</summary>
internal sealed record AccessMemberRow(string Identity, string UseKey, AccessCheckKind Kind, AccessOutcome Outcome)
{
    internal IReadOnlyList<AccessCondition> Conditions => Outcome.Conditions;

    /// <summary>The broken or blocked places its warning names, by the engine's keys; empty when the result names none, or one
    /// without the triangle it starts from, which is then no proof that a later one is the same.</summary>
    public IReadOnlyList<string> Breaks { get; init; } = [];

    /// <summary>The digest of the plugins and files its check read, from the joined file's receipt; null when it gives none.</summary>
    public string? Inputs { get; init; }
}

/// <summary>One lost interaction listed under a warning, as fields and the engine's own sentences (<see cref="Words"/>, plan
/// 13.116 ruling 1 and 13.117). The fields say the step that stopped (<paramref name="StoppedAt"/>), never that a whole action
/// was lost. <paramref name="Actor"/>: the named actor's FormKey, or null when the interaction is for a class
/// (<see cref="AccessActors.NpcsInRoom"/>) or the player. <paramref name="AlsoNeeds"/>: the other changes its repair also
/// needs, as the result gives them; <paramref name="AlsoNeedsWarnings"/>: the warnings those are, by finding id, as the result
/// gives them. <paramref name="Cell"/>: the room it opens in, null when the result names none.
/// <paramref name="Members"/>: the identities of its rows under this warning.</summary>
internal sealed record AccessImpactRow(string UseKey, AccessUse Use, ActorClass Who, string? Actor, string Action, string Target,
                                       AccessOutcomeKind Outcome, AccessStep StoppedAt, IReadOnlyList<RepairUnit> AlsoNeeds,
                                       IReadOnlyList<string> AlsoNeedsWarnings, int ListedUnder, IReadOnlyList<AccessOutcome> BySetup,
                                       string? Cell, IReadOnlyList<string> Members)
{
    /// <summary>The other warnings that hold part of the same repairs, needed or not, so the two can be shown linked.</summary>
    public IReadOnlyList<string> RepairedWith { get; init; } = [];

    /// <summary>Every proved repair of the interaction, each a whole condition.</summary>
    public IReadOnlyList<IReadOnlyList<RepairUnit>> Repairs { get; init; } = [];

    /// <summary>What a modder reads of it, as the joined file gives it; the app composes none.</summary>
    public AccessImpactWords? Words { get; init; }
}

/// <summary>A repair that brings back only some of a warning's interactions: listed under it, never a row.</summary>
internal sealed record AccessPartialRow(IReadOnlyList<RepairUnit> Changes, IReadOnlyList<string> UseKeys);

/// <summary>One warning row of the "In the world" list: one finding of the joined result, keyed by its finding id.
/// <paramref name="Changes"/>: each change once (for alternatives, every alternative's changes, each named once).
/// <paramref name="Members"/>: every row of the result that belongs to this warning (by its finding id), in identity order.</summary>
internal sealed record AccessWarningRow(string FindingId, FindingShape Shape, IReadOnlyList<RepairUnit> Changes,
                                        IReadOnlyList<AccessImpactRow> Impacts, IReadOnlyList<AccessPartialRow> PartialRepairs,
                                        IReadOnlyList<string> RefersTo, string? HostedBy, IReadOnlyList<string> Hosts,
                                        IReadOnlyList<AccessConnection> LostConnections, IReadOnlyList<AccessMemberRow> Members)
{
    /// <summary>For a warning with a choice of repairs: each alternative, as the result gives it; empty for one change.</summary>
    public IReadOnlyList<IReadOnlyList<RepairUnit>> Alternatives { get; init; } = [];

    /// <summary>Other checks' rows that name the same broken connection and do not host this warning.</summary>
    public IReadOnlyList<string> SameConnectionRows { get; init; } = [];

    /// <summary>The title of the other check's warning this one is counted under, as the joined file names it; null for a
    /// warning counted here, or when the other row was saved without a title.</summary>
    public string? HostTitle { get; init; }

    /// <summary>Other checks' warnings about the same navmesh that could not be compared with this one, each with why: whether
    /// they are the same problem is open, so this warning is counted on its own.</summary>
    public IReadOnlyList<AccessNotCompared> NotCompared { get; init; } = [];

    /// <summary>What a modder reads of the warning, as the joined file gives it; the app composes none.</summary>
    public AccessWarningWords? Words { get; init; }
}

/// <summary>An interaction that is not lost: inside one mod, already out of reach without another mod, state changed, an
/// option lost with the interaction kept. Listed, never a warning.</summary>
internal sealed record AccessNotLostRow(string UseKey, AccessUse Use, string Cell, AccessOutcomeKind Kind, string? Mod, string? OtherMod)
{
    /// <summary>The joined file's sentence for it, with its object's id where another reads the same.</summary>
    public string? Words { get; init; }
}

/// <summary>A lost interaction whose cause was not isolated (its row names no finding): listed with its row, never a warning,
/// never hidden.</summary>
internal sealed record AccessUnattributedRow(string Identity, string UseKey, AccessUse Use, AccessOutcome Outcome)
{
    /// <summary>The room it opens in.</summary>
    public string? Cell { get; init; }

    /// <summary>The joined file's sentences for it, with why no change was singled out.</summary>
    public AccessImpactWords? Words { get; init; }
}

/// <summary>A check whose results are not in the view, how its program stood, and why, in the sentence the saved file gives.</summary>
internal sealed record AccessAbsentCheck(AccessCheckKind Kind, AccessProgramState State, string? Why);

/// <summary>The joined access result as the "In the world" list shows it. <paramref name="Reason"/>: the engine's view or
/// refusal sentence, or the reader's sentence for a missing or unreadable result. <paramref name="Warnings"/>: the warnings
/// listed on their own; <paramref name="HostedUnder"/>: the warnings shown under another check's row, by that row's identity.</summary>
internal sealed record AccessView(AccessBanner Banner, AccessCountKind CountKind, string Reason, IReadOnlyList<string> Refusals,
                                  IReadOnlyList<AccessWarningRow> Warnings,
                                  IReadOnlyDictionary<string, IReadOnlyList<AccessWarningRow>> HostedUnder,
                                  IReadOnlyList<AccessNotLostRow> NotLost, IReadOnlyList<AccessWarningRow> InsideOneMod,
                                  IReadOnlyList<AccessUnattributedRow> NotAttributed)
{
    /// <summary>For a refused join: each check's own findings, in a view of that check only (plan 13.117 item 7); no combined
    /// list and no combined count.</summary>
    public IReadOnlyList<AccessView> CheckViews { get; init; } = [];

    /// <summary>The checks whose results are not in the view, each with why.</summary>
    public IReadOnlyList<AccessAbsentCheck> NotInView { get; init; } = [];

    /// <summary>The result the rows came from, which the engine counts (<see cref="AccessTally"/>), as it was read; null for a
    /// missing or unreadable result.</summary>
    internal AccessJoinResult? Source { get; init; }

    /// <summary>The names the scan read, for a sentence said again of part of what it was said of (<see cref="AccessTally.NotSettled"/>).</summary>
    internal AccessNames Names { get; init; } = AccessNames.None;

    /// <summary>The view's own sentences (its count, the interactions measured clear, those not settled); null where the joined
    /// file gives none (a refused join, whose <see cref="CheckViews"/> have theirs).</summary>
    public AccessViewWords? Words { get; init; }

    /// <summary>The recheck of an earlier scan's warnings saved beside this result, as the engine answered it: every earlier
    /// warning and interaction with its state and sentence; null when the scan was no recheck.</summary>
    public AccessRecheckResult? Recheck { get; init; }

    /// <summary>Whose sentences these are, where another version of SkyWright wrote the saved findings; null when this one did.</summary>
    public string? Notice { get; init; }

    /// <summary>The same of the answers to an earlier scan, or why they are not shown.</summary>
    public string? AnswersSaid { get; init; }

    /// <summary>The interactions not settled, grouped by the one reason each group shares, as the joined file groups them.</summary>
    public IReadOnlyList<AccessNotSettledGroup> NotSettled { get; init; } = [];

    /// <summary>Every warning of the view, listed or hosted, in finding id order.</summary>
    internal IEnumerable<AccessWarningRow> All => Warnings.Concat(HostedUnder.Values.SelectMany(v => v)).OrderBy(w => w.FindingId, StringComparer.Ordinal);
}

/// <summary>Reads the bundle's saved joined file (through the engine's <see cref="AccessJoinFile"/>, which owns its format
/// versions and its refusals) and an <see cref="AccessJoinResult"/> into warning rows (plan 2.9, 2.11; 13.116 rulings 1 and 6; 13.117). One row
/// per warning, keyed by its finding id, never one per interaction or per row; the grouping is the engine's (AccessCauses) and
/// is never redone here. No sentence is composed: every sentence is the one <see cref="AccessWords"/> wrote into the file. The
/// rows come out in one order whatever order the result lists its findings, impacts and rows in.</summary>
internal static class AccessRows
{
    internal const string NpcCheckId = AccessKinds.NpcCheckId, PlayerCheckId = AccessKinds.PlayerCheckId;

    internal static bool IsAccessCheck(string? checkId) =>
        string.Equals(checkId, NpcCheckId, StringComparison.OrdinalIgnoreCase) || string.Equals(checkId, PlayerCheckId, StringComparison.OrdinalIgnoreCase);

    internal static string CheckOf(AccessCheckKind k) => AccessKinds.CheckId(k);

    static readonly IReadOnlyDictionary<string, IReadOnlyList<AccessWarningRow>> NoHosts = new Dictionary<string, IReadOnlyList<AccessWarningRow>>();

    /// <summary>A scan whose joined result is not there: no warning, no count, the reader's reason.</summary>
    internal static AccessView Missing(string why) => new(AccessBanner.Missing, AccessCountKind.None, why, [], [], NoHosts, [], [], []);

    /// <summary>A scan these checks were off for: nothing was looked for, so nothing is missing and nothing is claimed.</summary>
    internal static AccessView Off(IReadOnlyCollection<AccessCheckKind> kinds, bool applied = true)
    {
        bool npc = kinds.Contains(AccessCheckKind.NpcAccess), player = kinds.Contains(AccessCheckKind.PlayerAccess);
        return new(AccessBanner.Off, AccessCountKind.None, AccessJoinFile.NotRun(npc, player, applied),
                   [], [], NoHosts, [], [], []);
    }

    /// <summary>The access checks' receipts in a bundle, each with the status the scan recorded: what decides whether a joined
    /// file that is not there was never to be made or is lost.</summary>
    static List<(AccessCheckKind Kind, string Status, string Detail, string? Receipt)> Recorded(string dir)
    {
        var found = new List<(AccessCheckKind, string, string, string?)>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "receipts"), "*.json").Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(f).Split("__")[0];
            if (!IsAccessCheck(id)) continue;
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            string status = d.RootElement.TryGetProperty("result", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.Object
                            && r.TryGetProperty("execution", out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString()! : "";
            string detail = d.RootElement.TryGetProperty("validation", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object
                            && v.TryGetProperty("rejections", out var why) && why.ValueKind == System.Text.Json.JsonValueKind.Array && why.GetArrayLength() > 0
                            && why[0].ValueKind == System.Text.Json.JsonValueKind.Object && why[0].TryGetProperty("detail", out var said) && said.ValueKind == System.Text.Json.JsonValueKind.String ? said.GetString()! : "";
            string? receipt = d.RootElement.TryGetProperty("receiptId", out var own) && own.ValueKind == System.Text.Json.JsonValueKind.String ? own.GetString() : null;
            found.Add((string.Equals(id, NpcCheckId, StringComparison.OrdinalIgnoreCase) ? AccessCheckKind.NpcAccess : AccessCheckKind.PlayerAccess, status, detail, receipt));
        }
        return found;
    }

    static AccessView WithoutJoin(string dir, string path)
    {
        var recorded = Recorded(dir);
        var on = recorded.Where(x => !CheckAsked.Off(x.Status)).Select(x => x.Kind).Distinct().ToList();
        if (recorded.Count > 0 && on.Count == 0) return Off(recorded.Select(x => x.Kind).ToHashSet());
        if (recorded.Where(x => !CheckAsked.Off(x.Status)).All(x => x.Status == "not-applicable")) return Off(on, applied: false);
        string who = on.Count > 1 ? "The NPC check and the player check were" : on is [AccessCheckKind.PlayerAccess] ? "The player check was" : "The NPC check was";
        return Missing($"{who} part of this scan, but the file that holds {(on.Count > 1 ? "their" : "its")} warnings, {path}, does not exist, so none can be shown; scan the same mods again to make it.");
    }

    /// <summary>A joined result that could not be read: no warning, no count, the reader's reason.</summary>
    internal static AccessView Unreadable(string why) => new(AccessBanner.Unreadable, AccessCountKind.None, why, [], [], NoHosts, [], [], []);

    /// <summary>The joined file as it was read. One of another format version, a damaged one or one whose totals are not what its own rows give lists nothing and counts nothing: the engine's one sentence says why.
    /// <paramref name="dir"/>: the bundle it is in, whose receipts say how a check without a result ended.</summary>
    static AccessView Read(AccessJoinRead read, string? dir, AccessNames names) => read.Saved is not { } saved ? Unreadable(read.Refusal!)
        : AccessJoinFile.TotalsDisagreement(saved, names) is { } wrong ? Unreadable(wrong) : AccessJoinCheck.LacksInRoom(saved.Join) ? Unreadable(AccessJoinCheck.InRoomNotRecorded) : Of(dir is null ? saved : Ended(dir, saved));

    /// <summary><paramref name="saved"/> with a check it calls stopped said as the check's own receipt records it: earlier versions
    /// called a check that never started stopped. The receipt is the one the joined file was made from, or it says nothing here.</summary>
    static AccessJoinSaved Ended(string dir, AccessJoinSaved saved)
    {
        if (saved.Receipts.All(r => r.State != AccessProgramState.Stopped)) return saved;
        foreach (var (kind, status, detail, receipt) in Recorded(dir))
        {
            if (status is "" or "completed" or "reused" || saved.Receipts.FirstOrDefault(r => r.Kind == kind) is not { State: AccessProgramState.Stopped } was
                || was.ReceiptId is null || was.ReceiptId != receipt) continue;
            var (state, why) = HarnessShared.AccessEnds.Of(kind, status, detail);
            if (state is AccessProgramState.NotStarted or AccessProgramState.Skipped) saved = AccessJoin.WithEnd(saved, kind, state, why);
        }
        return saved;
    }

    /// <summary>A bundle's access view, as the verdict on the bundle (<paramref name="said"/>: what verify.json holds of the access checks) allows: the joined file itself only where the verdict names this very file and
    /// says that this version wrote it; what the verdict gives in its place where another version did, under its notice; else no finding and one sentence that says why. The recheck beside it likewise, apart from the findings.</summary>
    internal static AccessView ReadBundle(string dir, JsonElement? said)
    {
        var names = HarnessShared.AccessNamesFile.In(dir);
        AccessView Named(AccessView v) => v with { Names = names, CheckViews = v.CheckViews.Select(c => c with { Names = names }).ToList() };
        string path = AccessJoinFile.PathIn(dir), recheck = AccessJoinFile.RecheckPathIn(dir);
        if (!NamesJoin(said) && !File.Exists(path)) return Named(WithoutJoin(dir, path));

        JsonElement? files = Part(said, "files"), results = Part(said, "results"), join = Part(files, "join"), display = Part(results, "display");
        string? writer = Text(said, "writer"), notice = Text(results, "notice");
        bool own = writer == "same" && notice is null && display is null, other = writer is "another" or "unknown" && notice is not null && display is not null;
        if (join is null || !own && !other) return Unreadable(AccessJoinCheck.FindingsNotRecorded);
        if (Confirmed(dir, join, path) is not { } text) return Unreadable(AccessJoinCheck.FindingsNotVerified);
        AccessView view;
        if (own) view = Read(AccessJoinFile.Read(text), dir, names);
        else if (AccessJoinFile.Read(display!.Value.GetRawText()) is { Saved: not null } given) view = Read(given, null, names) with { Notice = notice };
        else return Unreadable(AccessJoinCheck.FindingsNotRecorded);
        view = Named(view);
        // nothing of these results can be used: the one sentence says so, and a comparison made from them has no other
        if (view.Banner == AccessBanner.Unreadable) return view;

        // there only when the scan was given an earlier joined file to answer
        JsonElement? answers = Part(said, "recheck"), checkedFile = Part(files, "recheck");
        if (Text(answers, "notChecked") is { } notChecked) return view with { AnswersSaid = notChecked };
        if (checkedFile is null) return File.Exists(recheck) ? view with { AnswersSaid = AccessJoinCheck.AnswersNotMatched } : view;
        if (Confirmed(dir, checkedFile, recheck) is not { } answered) return view with { AnswersSaid = AccessJoinCheck.AnswersNotMatched };
        if (own)
            return AccessJoinFile.ReadRecheck(answered) is { } saved ? view with { Recheck = saved.Recheck }
                 : throw new InvalidOperationException($"the bundle's answer to an earlier scan's access warnings ({AccessJoinFile.BundleRecheckFile}) is not readable by this SkyWright; make the bundle again to write it.");
        return Text(answers, "notice") is { } whose && Part(answers, "display") is { } shown && AccessJoinFile.ReadRecheck(shown.GetRawText()) is { } made
             ? view with { Recheck = made.Recheck, AnswersSaid = whose } : view with { AnswersSaid = AccessJoinCheck.AnswersNotRecorded };
    }

    /// <summary>Whether the verdict names a joined file that it checked.</summary>
    /// <summary>Which scan the verdict was given of, from the manifest it read: its digest and when the scan was made; null for what the verdict does not say.</summary>
    internal static (string? Manifest, DateTimeOffset? Made) Opened(JsonElement? said)
    {
        var manifest = Part(Part(said, "files"), "manifest");
        return (Text(manifest, "sha256"), DateTimeOffset.TryParse(Text(manifest, "createdUtc"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null);
    }

    internal static bool NamesJoin(JsonElement? said) => Part(Part(said, "files"), "join") is not null;

    static JsonElement? Part(JsonElement? of, string name) => of is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Object ? p : null;
    static string? Text(JsonElement? of, string name) => of is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { Length: > 0 } s ? s : null;

    /// <summary>The text of <paramref name="path"/> where it is the file the verdict names, byte for byte; null when it is another, a changed one or not there.</summary>
    static string? Confirmed(string dir, JsonElement? named, string path)
    {
        if (Text(named, "path") is not { } rel || Text(named, "sha256") is not { } sha || !string.Equals(Path.GetFullPath(Path.Combine(dir, rel)), path, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (!string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), sha, StringComparison.OrdinalIgnoreCase)) return null;
            using var read = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8);
            return read.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A saved join: its result, and the checks not in it with why, from the file's own receipts. A check the file
    /// holds no receipt of is not in the view either, and the view's own sentence says so.</summary>
    internal static AccessView Of(AccessJoinSaved saved)
    {
        var view = Whole(saved);
        // a file saved by a scan both checks were off for: a check this version did not have was not switched off by anyone
        if (view.Banner != AccessBanner.NoCheck || view.NotInView.Any(x => x.State != AccessProgramState.Skipped)) return view;
        var off = view.NotInView.Where(x => x.Why?.Contains("is not part of this version", StringComparison.Ordinal) != true).Select(x => x.Kind).ToHashSet();
        return off.Count == 0 ? view : Off(off) with { NotInView = view.NotInView };
    }

    static AccessView Whole(AccessJoinSaved saved) =>
        Of(saved.Join, saved.Receipts.Where(x => x.State == AccessProgramState.Ran && !string.IsNullOrEmpty(x.InputDigest))
                            .GroupBy(x => x.Kind).ToDictionary(g => g.Key, g => g.First().InputDigest)) with
    {
        NotInView = saved.Receipts.Where(x => x.State != AccessProgramState.Ran).Select(x => new AccessAbsentCheck(x.Kind, x.State, x.Why))
            .Concat(new[] { AccessCheckKind.NpcAccess, AccessCheckKind.PlayerAccess }.Where(k => saved.Receipts.All(x => x.Kind != k))
                    .Select(k => new AccessAbsentCheck(k, AccessProgramState.Absent, null))).ToList(),
    };

    /// <summary><paramref name="inputs"/>: the digest of what each check read, where the result came with its receipts.</summary>
    internal static AccessView Of(AccessJoinResult r, IReadOnlyDictionary<AccessCheckKind, string>? inputs = null)
    {
        // a refused join: no joined warning is listed or counted; each check's own findings stand in a view of that check
        if (r.Refusals.Count > 0)
            return new(AccessBanner.Refused, AccessCountKind.None, r.View, r.Refusals, [], NoHosts, [], [], []) { CheckViews = r.CheckViews.Select(v => Of(v, inputs)).ToList() };
        // neither check left a result: nothing was measured, so nothing is counted
        if (r.Checks.Count == 0)
            return new(AccessBanner.NoCheck, AccessCountKind.None, r.View, [], [], NoHosts, [], [], []);

        var byFinding = r.Rows.Where(x => x.FindingId is not null).GroupBy(x => x.FindingId!, StringComparer.Ordinal)
                              .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Identity, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var rows = r.Warnings.GroupBy(f => f.FindingId, StringComparer.Ordinal).Select(g => g.First())
                    .OrderBy(f => f.FindingId, StringComparer.Ordinal)
                    .Select(f => (Finding: f, Row: Warning(f, byFinding.GetValueOrDefault(f.FindingId) ?? [], inputs))).ToList();

        var listed = rows.Where(x => x.Finding.InsideOneMod is null && x.Finding.HostedBy is null).Select(x => x.Row).ToList();
        var hosted = rows.Where(x => x.Finding.InsideOneMod is null && x.Finding.HostedBy is not null)
                         .GroupBy(x => x.Finding.HostedBy!, StringComparer.Ordinal)
                         .ToDictionary(g => g.Key, g => (IReadOnlyList<AccessWarningRow>)g.Select(x => x.Row).ToList(), StringComparer.Ordinal);
        var inside = rows.Where(x => x.Finding.InsideOneMod is not null).Select(x => x.Row).ToList();

        // the sentence alone: the line that shows it adds the reference, with the names of the results that are open
        var said = r.NotLostWords.GroupBy(x => x.Use, AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First().Words, AccessIdentity.Same);
        var notLost = r.NotLost.Select(u => new AccessNotLostRow(AccessIdentity.Use(u.Use), u.Use, u.Cell, u.Outcome.Kind, u.Outcome.Mod, u.Outcome.OtherMod)
                                            { Words = said.GetValueOrDefault(AccessIdentity.Use(u.Use)) })
                               .OrderBy(n => n.UseKey, StringComparer.Ordinal).ToList();
        var known = r.Warnings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
        var unattributed = r.Rows.Where(x => x.FindingId is null || !known.Contains(x.FindingId))
                                 .Select(x => new AccessUnattributedRow(x.Identity, AccessIdentity.Use(x.Use), x.Use, x.Outcome) { Cell = x.Cell, Words = x.Words })
                                 .OrderBy(x => x.Identity, StringComparer.Ordinal).ToList();

        return new AccessView(r.Verified ? AccessBanner.Joined : AccessBanner.OneCheckOnly, r.Verified ? AccessCountKind.Warnings : AccessCountKind.FindingsInThisCheck,
                              r.View, [], listed, hosted, notLost, inside, unattributed)
        { Words = r.Words, NotSettled = r.NotSettledGroups, Source = r };
    }

    static AccessWarningRow Warning(AccessFinding f, IReadOnlyList<AccessRow> rows, IReadOnlyDictionary<AccessCheckKind, string>? inputs)
    {
        bool named = f.LostConnections.All(c => c.Problem() is null && !(c.Kind == AccessConnectionKind.NavmeshLink && c.Transition.From == AccessConnections.TriangleNotNamed));
        IReadOnlyList<string> breaks = named ? f.LostConnections.Select(c => c.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() : [];
        var members = rows.Select(x => new AccessMemberRow(x.Identity, AccessIdentity.Use(x.Use), x.Use.Kind, x.Outcome)
                                         { Breaks = breaks, Inputs = inputs?.GetValueOrDefault(x.Use.Kind) }).ToList();
        var impacts = f.Impacts.GroupBy(i => AccessIdentity.Use(i.Use), StringComparer.Ordinal)
                               .Select(g => Impact(g.Key, g.First(), members))
                               .OrderBy(i => i.UseKey, StringComparer.Ordinal).ToList();
        return new AccessWarningRow(f.FindingId, f.Shape, Once(f.Units), impacts,
            f.PartialRepairs.Select(p => new AccessPartialRow(Once(p.Units), p.Uses.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList())).ToList(),
            f.RefersTo.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), f.HostedBy,
            f.Hosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), f.LostConnections, members)
        { Alternatives = f.Alternatives, SameConnectionRows = f.SameConnectionRows, HostTitle = f.HostTitle, NotCompared = f.NotCompared, Words = f.Words };
    }

    static AccessImpactRow Impact(string useKey, AccessImpact i, IReadOnlyList<AccessMemberRow> members) =>
        new(useKey, i.Use, i.Use.Class, AccessActors.IsToken(i.Use.ActorOrClass) ? null : i.Use.ActorOrClass, i.Use.Action, i.Use.Target,
            i.Outcome.Kind, i.Outcome.Step, Once(i.AlsoNeeds), i.AlsoNeedsFindings, i.ListedUnder, i.BySetup, i.Cell,
            members.Where(m => m.UseKey == useKey).Select(m => m.Identity).ToList())
        { RepairedWith = i.RepairedWith, Repairs = i.Repairs, Words = i.Words };

    /// <summary>Each change once, by its identity, in identity order.</summary>
    static IReadOnlyList<RepairUnit> Once(IEnumerable<RepairUnit> units) =>
        units.GroupBy(u => u.Identity, StringComparer.Ordinal).Select(g => g.First()).OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();
}
