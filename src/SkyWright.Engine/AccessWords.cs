namespace SkyWright.Engine;

/// <summary>What a modder reads of one warning: what changed and what it blocks, the change alone, what clears it again with
/// every further condition, and the sentences beside it.</summary>
public sealed record AccessWarningWords(string Title, string Change, string Repair, IReadOnlyList<string> Notes);

/// <summary>What a modder reads of one interaction: the object, its room, who, what was measured, its whole repair condition (or
/// why no change was singled out) and the sentences beside it.</summary>
public sealed record AccessImpactWords(string Target, string Place, string Who, string Now, string Repair, IReadOnlyList<string> Notes);

/// <summary>A sentence about one use, by its key (<see cref="AccessIdentity.Use"/>).</summary>
public sealed record AccessNotLostWords(string Use, string Words);

/// <summary>An interaction that is clear for the NPCs of its room only. <paramref name="Open"/> and <paramref name="Blocked"/>: the named NPCs who start elsewhere and whose walk there could not be judged, or was measured and is blocked;
/// <paramref name="OpenBefore"/>: those of the blocked whose walk was open in the load order it was compared with. <paramref name="Words"/>: for whom it is clear, and what is known of each of these walks.</summary>
public sealed record AccessClearInRoom(AccessUse Use, string Cell, IReadOnlyList<string> Open, IReadOnlyList<string> Blocked, IReadOnlyList<string> OpenBefore, string Words)
{
    /// <summary>The object's name as the check saved it, for a scan whose own names lack the object; null: the check saved none.</summary>
    public string? TargetName { get; init; }

    /// <summary>That the records identify a person as a user whose way there was not judged, or, where the check started from no NPC for it, that whom they send there was not read in full; null for any other.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public AccessUsersKind? Users { get; init; }

    /// <summary>The users by the records who start in its room and did not get there (<see cref="AccessUseResult.UsersNotReaching"/>); null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? NotReaching { get; init; }

    /// <summary>Whether an NPC's walk there is not known: one named for it, a person the records send, or whoever that is.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsOpen => Open.Count > 0 || Users is not null || NotReaching is not null;

    /// <summary>The interaction as it stands, or null where it is a full clearance or none.</summary>
    internal static AccessClearInRoom? Of(AccessUseResult u, AccessWords words)
    {
        var said = AccessStanding.Said(u with { NamedElsewhere = [.. u.NamedElsewhere.Select(words.FromItsRoom)] }); if (said.Count == 0) return null;
        IReadOnlyList<string> Who(Func<AccessNamedElsewhere, bool> which) => [.. said.Select(s => s.About).OfType<AccessNamedElsewhere>().Where(which).Select(n => AccessIdentity.Key(n.Actor, "named NPC"))];
        return new(u.Use, u.Cell, Who(n => n.IsOpen), Who(n => n.IsBlocked), Who(n => n.WasOpenBefore), words.InRoomOnly(said)) { TargetName = u.TargetName, Users = u.Outcome.UsersNotJudged is null ? null : u.Users?.Kind ?? AccessUsersKind.NotRead, NotReaching = u.UsersNotReaching?.Select(p => p.Actor).ToList() };
    }
}

/// <summary>The sentences of a whole view: its warnings and interactions, the interactions still clear, and those not settled.</summary>
public sealed record AccessViewWords(string Warnings, string KeepAccess, string NotSettled)
{
    /// <summary>The pace the NPC results speak for (<see cref="AccessCheckResult.PaceClaim"/>); null: the check made no such claim, or is not in the view.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Pace { get; init; }

    /// <summary>How many interactions were left out because only animals or monsters are sent to their objects; null where none was.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? OnlyCreatures { get; init; }

    /// <summary>The limits of the whole result, each said once beside the counts.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<string> Claims => new[] { Pace }.OfType<string>();
}

/// <summary>Interactions that are not settled for one reason they share (the same door, object or room): the reason in two
/// parts, said once for all of them, and their use keys. <paramref name="Shared"/>: what they share, by name.</summary>
public sealed record AccessNotSettledGroup(AccessCheckKind Kind, NotAssessedCode Code, string Shared, AccessSentence Words, IReadOnlyList<string> Uses);

/// <summary>Interactions of objects only animals or monsters are sent to, by the same kinds of record: the sentence, said once for all of them, and their use keys.</summary>
public sealed record AccessCreaturesGroup(string Words, IReadOnlyList<string> Uses);

/// <summary>The only code that writes the modder's sentences about access warnings (plan 13.116 rulings 1 and 2, 13.117): the
/// app and the reports print these fields and compose nothing. A sentence says the step that was measured. A walk is blocked,
/// whatever the game may do with an NPC it stops: that an object can never be used is said nowhere. That the game itself
/// moved a waiting NPC on is said only as a note beside the blocked walk, with the depths tried and their attempts.</summary>
public sealed class AccessWords
{
    /// <summary>At most this many objects are named in one sentence; more are counted.</summary>
    const int NamedAtMost = 3;

    readonly AccessNames _names;
    readonly Dictionary<string, string> _nth = new(StringComparer.Ordinal);

    readonly AccessGameMove? _move;

    AccessWords(AccessNames names, IEnumerable<RepairUnit> units, AccessGameMove? move)
    {
        (_names, _move) = (names, move);
        // two changes that read the same (two navmesh edits of one mod) are told apart by a number
        foreach (var same in units.DistinctBy(u => u.Identity).GroupBy(Plain, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            var sorted = same.OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();
            for (int i = 0; i < sorted.Count; i++) _nth[sorted[i].Identity] = $" ({i + 1} of {sorted.Count})";
        }
    }

    /// <summary>The words over the changes a view names. <paramref name="move"/>: what the lab saw of the game's own move, from the
    /// NPC check's result.</summary>
    public static AccessWords Of(AccessNames names, IReadOnlyList<AccessFinding> findings, AccessGameMove? move = null) => new(names,
        findings.SelectMany(f => f.Units.Concat(f.Impacts.SelectMany(i => i.Repairs).SelectMany(r => r)).Concat(f.PartialRepairs.SelectMany(p => p.Units)).Concat((f.LikelyRepairs ?? []).SelectMany(l => l.Units))), move);

    // ---- the changes ---------------------------------------------------------------------------------------------------

    string Plain(RepairUnit u) => u.Undo switch
    {
        UndoKind.NavmeshBackToBaseline => $"{Its(_names.Mod(u.Plugin))} navmesh edit",
        UndoKind.NavmeshRemoved => $"the navmesh added by {_names.Mod(u.Plugin)}",
        UndoKind.ReferenceRemoved => _names.NamedByPlugin(u.FormKey, u.Plugin) ? _names.Object(u.FormKey) : $"{_names.Object(u.FormKey)} added by {_names.Mod(u.Plugin)}",
        UndoKind.ReferencePutBack when u.Door is { } door => $"{Its(_names.Mod(u.Plugin))} " + (door is AccessDoorChange.StartsOpen or AccessDoorChange.StartsClosed ? $"change that makes {_names.Object(u.FormKey)} start " : $"move of {_names.Object(u.FormKey)} and its change that makes the door start ")
            + (door is AccessDoorChange.StartsOpen or AccessDoorChange.MovedAndStartsOpen ? "open" : "closed"),
        UndoKind.ReferencePutBack => $"{_names.Object(u.FormKey)} moved by {_names.Mod(u.Plugin)}",
        UndoKind.ReferenceRestored => $"{Its(_names.Mod(u.Plugin))} removal of {_names.Object(u.FormKey)}",
        UndoKind.EnableParentRestored => $"{Its(_names.Mod(u.Plugin))} change to when {_names.Object(u.FormKey)} is switched on",
        UndoKind.BaseRecordBackToBaseline => $"{Its(_names.Mod(u.Plugin))} change to {_names.Object(u.FormKey)}",
        UndoKind.MeshFileFromPreviousArm => $"{Its(_names.Mod(u.Plugin))} replacement of {RepairUnit.MeshPath(u.FormKey)}",
        _ => throw new ArgumentOutOfRangeException(nameof(u), u.Undo, "an undo that does not exist"),
    };

    /// <summary>A change as a noun: "WoodenCrate added by Boxes.esp".</summary>
    public string Change(RepairUnit u) => Plain(u) + _nth.GetValueOrDefault(u.Identity, "");

    /// <summary>What the scan undid, as something a modder can do: "remove WoodenCrate added by Boxes.esp".</summary>
    string Undo(RepairUnit u) => u.Undo switch
    {
        UndoKind.NavmeshRemoved or UndoKind.ReferenceRemoved => $"remove {Change(u)}",
        UndoKind.ReferencePutBack when u.Door is null => $"put back {Change(u)}",
        _ => $"undo {Change(u)}",
    };

    static string And(IReadOnlyList<string> x) => x.Count == 1 ? x[0] : string.Join(", ", x.Take(x.Count - 1)) + " and " + x[^1];
    static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>A whole repair condition from every proved repair: the changes in all of them, then the choice that remains.
    /// Empty when one repair needs nothing.</summary>
    string Condition(IReadOnlyList<IReadOnlyList<RepairUnit>> repairs)
    {
        if (repairs.Count == 0 || repairs.Any(r => r.Count == 0)) return "";
        var shared = repairs.Skip(1).Aggregate(repairs[0].Select(u => u.Identity).ToHashSet(StringComparer.Ordinal),
                                               (s, r) => { s.IntersectWith(r.Select(u => u.Identity)); return s; });
        string common = shared.Count == 0 ? "" : And(repairs[0].Where(u => shared.Contains(u.Identity)).OrderBy(u => u.Identity, StringComparer.Ordinal).Select(Undo).ToList());
        var rest = repairs.Select(r => r.Where(u => !shared.Contains(u.Identity)).OrderBy(u => u.Identity, StringComparer.Ordinal).ToList())
                          .DistinctBy(r => string.Join("\n", r.Select(u => u.Identity))).OrderBy(r => string.Join("\n", r.Select(u => u.Identity)), StringComparer.Ordinal).ToList();
        if (rest.Any(r => r.Count == 0)) return common;
        var ways = rest.Select(r => (r.Count == 1 ? "" : r.Count == 2 ? "both " : "all of these: ") + And(r.Select(Undo).ToList())).ToList();
        string choice = ways.Count == 2 ? $"either {ways[0]} or {ways[1]}" : "do one of these: " + string.Join("; ", ways.Select((w, i) => $"({i + 1}) {w}"));
        return common.Length == 0 ? choice : $"{common}, and also {choice}";
    }

    // ---- one interaction -------------------------------------------------------------------------------------------------

    string At(AccessUse use, string? cell) => _names.Object(use.Target) + (cell is null ? "" : $" in {_names.Place(cell)}");
    internal string Who(AccessUse use) => use.ActorOrClass switch
    {
        AccessActors.Player => "the player",
        AccessActors.NpcsInRoom => "NPCs",
        var actor => _names.Actor(actor),
    };
    /// <summary>What a modder finds each interaction by, by its use key: the object's reference where another object of these interactions reads the same in the same room or this one has no name in the game, and
    /// the NPC's reference, the action or the package where that is what tells two interactions with one object apart. An interaction whose sentence is enough is not in it.</summary>
    public IReadOnlyDictionary<string, string> Handles(IEnumerable<AccessRow> rows)
    {
        var all = new Dictionary<string, string>(AccessIdentity.Same);
        foreach (var there in rows.DistinctBy(r => AccessIdentity.Use(r.Use), AccessIdentity.Same).GroupBy(r => At(r.Use, r.Cell), StringComparer.Ordinal).Select(g => g.Select(r => r.Use).ToList()))
            foreach (var u in there)
            {
                // the sentence says who it is where the names of two differ (SaysWho); two NPCs of one name are told apart here
                var one = there.Where(o => string.Equals(o.Target, u.Target, StringComparison.OrdinalIgnoreCase)).ToList();
                var said = Apart(u, one).Prepend(one.Count < there.Count || !_names.HasName(u.Target) ? AccessNames.Reference(u.Target) : null);
                if (said.OfType<string>().ToList() is { Count: > 0 } parts) all[AccessIdentity.Use(u)] = string.Join(", ", parts);
            }
        return all;
    }

    /// <summary>What tells <paramref name="u"/> from the others of <paramref name="one"/>, the interactions with its object, where who it is by name is not enough: the NPC's reference, the action, the package. Empty: the name is enough.</summary>
    internal IReadOnlyList<string> Apart(AccessUse u, IReadOnlyList<AccessUse> one)
    {
        static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var named = one.Where(o => Who(o) == Who(u)).ToList(); var his = named.Where(o => Same(o.ActorOrClass, u.ActorOrClass)).ToList(); var doing = his.Where(o => Same(o.Action, u.Action)).ToList();
        var parts = new List<string?>();
        if (his.Count < named.Count) parts.Add($"NPC {AccessNames.Reference(u.ActorOrClass)}");
        if (doing.Count < his.Count) parts.Add($"action {u.Action}");
        if (doing.Count > 1) parts.Add(u.OriginOrPackage is { } p ? AccessNames.Package(p) : "no package");
        return [.. parts.OfType<string>()];
    }

    /// <summary>The use keys whose sentence says who uses the object, because others of these interactions are somebody else's with an object that reads the same.</summary>
    public IReadOnlySet<string> SaysWho(IEnumerable<AccessRow> rows) => rows.GroupBy(r => At(r.Use, r.Cell), StringComparer.Ordinal)
        .Where(g => g.Select(r => Who(r.Use)).Distinct(StringComparer.Ordinal).Skip(1).Any()).SelectMany(g => g.Select(r => AccessIdentity.Use(r.Use))).ToHashSet(AccessIdentity.Same);

    /// <summary>Interactions named in the middle of a sentence, each name once with how many it stands for.</summary>
    public string Listed(IEnumerable<AccessRow> rows) => string.Join(", ", rows.Select(r => $"{At(r.Use, r.Cell)} for {Who(r.Use)}").GroupBy(x => x, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ({g.Count()} interactions)"));
    static string Its(string who) => who.EndsWith('s') ? who + "'" : who + "'s";

    /// <summary>What was measured for a use out of reach: the step it stops at and nothing beyond it.</summary>
    public string Now(AccessUse use, string? cell, AccessStep step)
    {
        string at = At(use, cell), who = Who(use);
        return step switch
        {
            AccessStep.WalkingGroundAtUsePoint => who.StartsWith("an NPC", StringComparison.Ordinal) ? $"The walk of {who} to {at} is blocked." : $"{Cap(Its(who))} walk to {at} is blocked.",
            AccessStep.BodyRoomAtEntry => $"There is no room left for {who} to stand where they step up to {at}.",
            AccessStep.SweepIntoSeat => $"There is no room left for {who} to move into {at} from where they step up to it.",
            AccessStep.StanceReached => $"There is nowhere left to stand within the player's reach of {at}.",
            AccessStep.AimLine => $"{Cap(at)} is covered from every position checked for the player.",
            AccessStep.Start => $"The place where {who} would start toward {at} is blocked.",
            _ => $"The approach of {who} to {at} is blocked.",
        };
    }

    /// <summary>The sentence of a use measured whole again.</summary>
    string Again(AccessUse use, string? cell) => use.Kind == AccessCheckKind.PlayerAccess
        ? $"The player can reach {At(use, cell)} again." : $"{Cap(Who(use))} can walk to {At(use, cell)} again.";

    static bool Solid(RepairUnit u) => u.Undo is UndoKind.ReferenceRemoved or UndoKind.ReferencePutBack or UndoKind.EnableParentRestored
                                                 or UndoKind.BaseRecordBackToBaseline or UndoKind.MeshFileFromPreviousArm;

    /// <summary>What the game was seen to do with an NPC at a seat a solid object covers (plan 13.44 (5), 13.140), or null: said only
    /// where solid objects alone block the way and the navmesh is whole. The one chair tested is named, because no other was.</summary>
    string? SeenInGame(AccessUse use, AccessStep step, IReadOnlyList<IReadOnlyList<RepairUnit>> repairs, float? depth) =>
        use.Kind != AccessCheckKind.NpcAccess || repairs.Count == 0 || !repairs.All(r => r.All(Solid)) ? null
        : step is AccessStep.BodyRoomAtEntry or AccessStep.SweepIntoSeat
            ? "At the one chair tested in SkyWright's test game, an NPC sat down through a box standing in front of it; whether one does so here depends on the game."
        : step == AccessStep.WalkingGroundAtUsePoint && _move is { Depths.Count: > 0 } move ? GameMove(move, depth)
        : null;

    /// <summary>What the lab saw of the game's own move of an NPC it had held up: each depth tried with its attempts, the length of
    /// the step, and whether the depth here is one of them. No depth that was not tried is answered from the others.</summary>
    static string GameMove(AccessGameMove move, float? depth)
    {
        static string U(float v) => MathF.Round(v).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        string? Tried(string lead, string how, Func<AccessGameMoveDepth, bool> which) =>
            move.Depths.Where(which).OrderBy(d => d.Depth).Select(d => $"{U(d.Depth)} units deep{how} ({d.MovedPast} of {N(d.Attempts, "attempt")})").ToList() is { Count: > 0 } x ? lead + And(x) : null;
        var past = new[] { Tried("past objects ", "", d => d.MovedPast == d.Attempts), Tried("past objects ", " in some attempts", d => d.MovedPast > 0 && d.MovedPast < d.Attempts) }.OfType<string>().ToList();
        string? stayed = Tried("past objects ", "", d => d.MovedPast == 0);
        string text = "In SkyWright's test game, after an NPC had waited at the object, the game itself "
                    + (past.Count == 0 ? $"did not move it {stayed}" : $"moved it {And(past)}{(stayed is null ? "" : $" and not {stayed}")}");
        if (past.Count > 0 && move.Step is { } s) text += U(s.Low) == U(s.High) ? $", in one step of {U(s.Low)} units" : $", in one step of {U(s.Low)} to {U(s.High)} units";
        string here = depth is not { } d ? "How deep this object is along the walk was not worked out, so whether it is as deep as one of those is still open."
            : $"This object is {U(d)} units deep, " + (move.Depths.Any(t => U(t.Depth) == U(d)) ? "one of the depths tried." : "and this depth was not tried.");
        return $"{text}. {here} A walk that needs that step is a blocked walk.";
    }

    IReadOnlyList<string> Notes(AccessUse use, string? cell, AccessOutcome o, IReadOnlyList<AccessOutcome> bySetup, IReadOnlyList<IReadOnlyList<RepairUnit>> repairs, int listedUnder, float? depth, IReadOnlyList<string>? beside)
    {
        var notes = new List<string>();
        if (SeenInGame(use, o.Step, repairs, depth) is { } seen) notes.Add(seen);
        if (o.Kind == AccessOutcomeKind.ClosedByEachAlone && o.Words(At(use, cell)) is { } each) notes.Add(each);
        foreach (var s in bySetup.Where(s => s.Kind == AccessOutcomeKind.Accessible))
            foreach (var c in s.Conditions.Where(c => c.Kind == AccessConditionKind.MovementSetup))
                notes.Add(s.Move == AccessMove.Jump ? $"With {c.Label ?? c.Subject} the player gets there by a jump." : $"With {c.Label ?? c.Subject} the approach is clear.");
        if ((o.TiedToNobody ?? o.UsersNotJudged) is { Length: > 0 } whose) notes.Add(_names.Plain(whose));
        foreach (var b in beside ?? []) notes.Add(_names.Plain(b));
        if (listedUnder > 1) notes.Add($"Listed under {listedUnder} changes and counted once.");
        return notes.Distinct(StringComparer.Ordinal).ToList();
    }

    public AccessImpactWords Impact(AccessImpact i) => new(_names.Object(i.Use.Target), i.Cell is null ? "" : _names.Place(i.Cell), Cap(Who(i.Use)),
        Now(i.Use, i.Cell, i.Outcome.Step), Clear("The approach", Condition(i.Repairs)), Notes(i.Use, i.Cell, i.Outcome, i.BySetup, i.Repairs, i.ListedUnder, i.ObstacleDepth, i.SeenBeside));

    static string Clear(string what, string condition) => condition.Length == 0 ? "" : $"{what} is clear again once you {condition}.";

    /// <summary>A measured loss with no proved repair (13.117 (7): never hidden): the reason no change was singled out stands in
    /// the place of the repair.</summary>
    public AccessImpactWords Unattributed(AccessUseResult u)
    {
        var likely = u.Repairs.Where(r => r.Strength == RepairStrength.Likely && r.Unknown is not null).OrderBy(r => string.Join("\n", r.Units.Select(x => x.Identity)), StringComparer.Ordinal).FirstOrDefault();
        string why = likely is not null ? $"The approach may be clear again once you {Condition([likely.Units])}. {_names.Plain(likely.Unknown!)}"
            : u.Search?.LeftUntried is { } left ? _names.Plain(left) + (u.Search.StoppedAt is { } at ? " " + _names.Plain(at) : "")
            : u.Search?.StoppedAt is { } stopped ? _names.Plain(stopped)
            : u.Search?.NotIsolatedAmong is { } n ? $"The scan stopped at its limit before it could tell which of {n} changes on the way blocks it."
            : u.Search?.UntestedUndos.FirstOrDefault() is { } untested ? _names.Plain(untested)
            : "Which change blocks it is still open, because undoing changes one by one and together gave no set that was measured to clear it.";
        return new(_names.Object(u.Use.Target), _names.Place(u.Cell), Cap(Who(u.Use)), Now(u.Use, u.Cell, u.Outcome.Step), why,
                   Notes(u.Use, u.Cell, u.Outcome, u.BySetup, [], 1, u.ObstacleDepth, u.Notes));
    }

    /// <summary>A use that changed and is no warning, or null for an outcome that is one.</summary>
    public string? NotLost(AccessUseResult u)
    {
        string at = At(u.Use, u.Cell);
        return u.Outcome.Kind switch
        {
            AccessOutcomeKind.StateChanged => $"{_names.Mod(u.Outcome.Mod!)} switches {at} off or changes what switches it on, so this is not a blocked approach.",
            AccessOutcomeKind.PreservedWithLostOption => $"One way to use {at} is blocked and another is still clear.",
            _ => u.Outcome.Words(at) is { } w ? string.Join(" ", ((string[])[w + " It is not counted as a warning."]).Concat(((u.Outcome.Kind == AccessOutcomeKind.OutOfReachWithItsMastersAlone ? u.Notes : null) ?? []).Select(_names.Plain))) : null,
        };
    }

    /// <summary>A way that is blocked or risky now and is no loss: what is in the way, how it was before these mods, and what was measured with changes undone. Nothing of it says that a mod did it unless undoing that mod's change was measured.</summary>
    public string Current(AccessUseResult u)
    {
        var now = u.Now!; string at = At(u.Use, u.Cell);
        string first = now.State == NpcAccessState.Blocked ? $"The way to {at} is blocked." : $"The way to {at} may be a problem.";
        string before = u.Before?.State switch
        {
            NpcAccessState.Accessible => "Before these mods it was clear. It is not confirmed as blocked, so it is not counted as a loss.",
            NpcAccessState.PotentiallyProblematic => now.State == NpcAccessState.Blocked ? "Before these mods it was already doubtful, so it is not counted as a loss." : "It was already like this before these mods.",
            NpcAccessState.Blocked => now.State == NpcAccessState.Blocked ? "It was already blocked before these mods." : "Before these mods it was blocked.",
            NpcAccessState.NotAssessed => $"How it was before these mods could not be judged: {_names.Plain(u.Before.Words)}",
            _ => _names.Plain(u.Outcome.Note ?? ""),
        };
        string undone = string.Join(" ", (u.UndoneNow ?? []).Select(x => $"With {string.Join(" and ", x.Units.Select(c => Named(c, x.Units)))} undone it was measured {(x.State == NpcAccessState.Accessible ? "clear" : "better, though not clear")}."));
        return string.Join(" ", new[] { first, Cap(_names.Plain(now.Words)), before, undone }.Where(x => x.Length > 0));
    }

    /// <summary>How many ways are blocked or risky now and are no loss; null: none. It stands beside the count of losses and is no part of it.</summary>
    public static string? CurrentCount(int n) => n == 0 ? null
        : $"{N(n, "NPC interaction")} {(n == 1 ? "is" : "are")} blocked or may be a problem in this load order, and {(n == 1 ? "is" : "are")} listed as {(n == 1 ? "a warning" : "warnings")} without being counted as lost to these mods.";

    /// <summary>What a later scan says of such a warning. Only a way judged clear for the same interaction and user clears it.</summary>
    public AccessCurrentRecheck CurrentAgain(AccessCurrentWarning was, AccessUseResult? later, string? refused)
    {
        string key = AccessIdentity.Use(was.Result.Use), at = At(was.Result.Use, was.Result.Cell); var now = later?.Now;
        if (refused is not null) return new(key, false, null, refused);
        if (later is null) return new(key, false, null, $"The way to {at} was not judged again: {char.ToLowerInvariant(AccessRecheck.UseMissing[0])}{AccessRecheck.UseMissing[1..]}");
        if (later.Outcome.Kind is AccessOutcomeKind.StateChanged or AccessOutcomeKind.OnlyCreatures) return new(key, false, null, NotLost(later) ?? $"No person uses {at} any more, so the way there was not judged again.");
        if (now is null || now.Problem() is not null) return new(key, false, null, $"The way to {at} was not judged again" + (later.Outcome.Reason is { } why ? $": {_names.Plain(why.Sentence)}" : ", because the later result does not say how it stands."));
        return now.State switch
        {
            NpcAccessState.Accessible => new(key, true, now.State, $"The way to {at} is clear now."),
            NpcAccessState.NotAssessed => new(key, false, now.State, $"Whether the way to {at} is clear now could not be judged. {Cap(_names.Plain(now.Words))}"),
            _ => new(key, false, now.State, $"The way to {at} {(now.State == NpcAccessState.Blocked ? "is still blocked" : "may still be a problem")}. {Cap(_names.Plain(now.Words))}"),
        };
    }

    // ---- one warning -----------------------------------------------------------------------------------------------------

    static string N(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";

    /// <summary>The NPC interactions a warning blocks: the load doors first, by name when there is one, then how many more.</summary>
    string NpcUses(IReadOnlyList<AccessImpact> npc)
    {
        var doors = npc.Where(i => AccessActions.IsLoadDoor(i.Use)).ToList();
        if (doors.Count == 0) return N(npc.Count, "NPC interaction");
        var each = doors.Select(i => i.Use.Target).Distinct(AccessIdentity.SameSlot).ToList();
        string name = _names.Object(each[0]);
        const string unnamed = "an object";
        string said = each.Count > 1 ? N(each.Count, "load door") : name.StartsWith(unnamed, StringComparison.Ordinal) ? "a load door" + name[unnamed.Length..] : $"the load door {name}";
        if (doors.Count > each.Count) said += $" ({doors.Count} interactions)";
        int more = npc.Count - doors.Count;
        return more == 0 ? said : $"{said} and {N(more, "more NPC interaction")}";
    }

    string Blocked(IReadOnlyList<AccessImpact> impacts, bool several)
    {
        string verb = several ? "block" : "blocks";
        var npc = impacts.Where(i => i.Use.Kind == AccessCheckKind.NpcAccess).ToList();
        int player = impacts.Count - npc.Count;
        string? a = npc.Count == 0 ? null : (npc.All(i => i.Outcome.Step == AccessStep.WalkingGroundAtUsePoint) ? $"{verb} the walk to " : npc.Any(i => AccessActions.IsLoadDoor(i.Use)) ? $"{verb} the way to " : verb + " ") + NpcUses(npc);
        string? b = player == 0 ? null : $"{verb} {N(player, "player interaction")}";
        return a is null ? b! : b is null ? a : $"{a} and {b}";
    }

    /// <summary>The uses by name (the same name said once with its count), or how many of them there are.</summary>
    string Whom(IReadOnlyList<AccessUse> uses)
    {
        if (uses.Count > NamedAtMost) return $"{uses.Count} of these interactions";
        return And(uses.Select(u => _names.Object(u.Target)).GroupBy(x => x, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                       .Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ({g.Count()} interactions)").ToList());
    }

    public AccessWarningWords Warning(AccessFinding f, IReadOnlyList<AccessFinding> all)
    {
        if (f.Shape == FindingShape.LikelyOnly) return OnlyLikely(f);
        bool joint = f.Alternatives.Count > 0, several = f.Units.Count > 1 && joint;
        string change = And(f.Units.Select(Change).ToList());
        string title = Cap(change) + (several ? " together " : " ") + Blocked(f.Impacts, several) + ".";

        // the warning's own condition, then for each group of interactions what their repairs hold besides it
        IReadOnlyList<IReadOnlyList<RepairUnit>> own = joint ? f.Alternatives : [f.Units];
        string Further(AccessImpact i)
        {
            var more = new List<IReadOnlyList<RepairUnit>>();
            foreach (var r in i.Repairs)
                foreach (var o in own.Where(o => o.All(x => r.Any(u => u.Identity == x.Identity))))
                    more.Add(r.Where(u => o.All(x => x.Identity != u.Identity)).ToList());
            return Condition(more);
        }
        var groups = f.Impacts.GroupBy(Further, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        string mine = Condition(own);
        string repair = groups.Count == 1 && groups[0].Key.Length > 0 ? Clear("The approach", $"{mine}, and also {groups[0].Key}")
            : string.Join(" ", new[] { Clear("The approach", mine) }.Concat(groups.Where(g => g.Key.Length > 0).Select(g => $"For {Whom(g.Select(i => i.Use).ToList())}, also {g.Key}.")));

        var notes = new List<string>();
        if (f.Shape == FindingShape.RecordLevelCausesNotSeparated)
            notes.Add("These interactions are listed under the whole edit, because no single broken connection was shown to be shared by all of them; whether separate parts of the edit block them is still open.");
        int apart = f.Units is [{ Kind: RepairUnitKind.NavmeshRecord } edit] ? all.Count(o => o.FindingId != f.FindingId && o.Units.Count == 1 && o.Units[0].Identity == edit.Identity) : 0;
        if (apart > 0) notes.Add($"The same edit also breaks the way at {(apart == 1 ? "another place, which is" : $"{apart} other places, each")} listed as a warning of its own.");
        var byKey = f.Impacts.DistinctBy(i => AccessIdentity.Use(i.Use)).ToDictionary(i => AccessIdentity.Use(i.Use), i => i.Use, AccessIdentity.Same);
        foreach (var p in f.PartialRepairs)
        {
            var uses = p.Uses.Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
            if (uses.Count > 0) notes.Add($"To clear the approach to {Whom(uses)} alone, it is enough to {Condition([p.Units])}.");
        }
        notes.AddRange(LikelyNotes(f));
        foreach (var s in f.SeeAlso ?? []) notes.Add(_names.Plain(s.Sentence));
        foreach (var o in f.RefersTo.Select(id => all.FirstOrDefault(x => x.FindingId == id)).OfType<AccessFinding>())
            notes.Add($"Some of these interactions are also listed under {And(o.Units.Select(Change).ToList())}.");
        foreach (var same in f.NotCompared.GroupBy(o => o.Why, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            notes.Add($"Whether this is the same problem as {(same.Count() > 1 ? $"{same.Count()} other checks' warnings" : same.First().Title is { Length: > 0 } t ? $"another check's warning ({t.TrimEnd('.')})" : "another check's warning")} about this navmesh is still open, because {same.Key}.");
        if (f.HostedBy is not null)
            notes.Add(f.HostTitle is { Length: > 0 } hostTitle
                ? $"Counted under another check's warning about the same broken connection: {hostTitle.TrimEnd('.')}."
                : "Counted under another check's warning about the same broken connection.");
        return new(title, Cap(change), repair, notes);
    }

    /// <summary>What is only likely to open the way of a warning's interactions, each with why it is not confirmed.</summary>
    IEnumerable<string> LikelyNotes(AccessFinding f)
    {
        var uses = f.Impacts.DistinctBy(i => AccessIdentity.Use(i.Use)).ToDictionary(i => AccessIdentity.Use(i.Use), i => i.Use, AccessIdentity.Same);
        foreach (var l in f.LikelyRepairs ?? [])
            if (l.Uses.Where(uses.ContainsKey).Select(k => uses[k]).ToList() is { Count: > 0 } of)
                yield return $"The approach to {Whom(of)} may be clear again once you {Condition([l.Units])}; this is not confirmed: {_names.Plain(l.Why)}";
    }

    /// <summary>A warning of lost interactions for which changes are only likely to be the cause: none is named as blocking them.</summary>
    AccessWarningWords OnlyLikely(AccessFinding f)
    {
        var uses = f.Impacts.Select(i => i.Use).ToList();
        string title = $"The approach to {Whom(uses)} is blocked; what blocks it is likely but not confirmed.";
        var notes = f.Impacts.SelectMany(i => i.NotUndone ?? []).Select(_names.Plain).Distinct(StringComparer.Ordinal).ToList();
        return new(title, "A likely change", string.Join(" ", LikelyNotes(f)), notes);
    }

    // ---- the view ----------------------------------------------------------------------------------------------------------

    /// <summary>The count sentence of a whole or filtered view (plan 13.129 ruling 3: the two checks' lines and the total are
    /// reconciled by the warnings they share; a check not in the view gets no number).</summary>
    public static string Counts(AccessCounts c)
    {
        if (c is { Npc: null, Player: null }) return $"No warnings are counted here: {c.NoNumber}.";
        string text = $"{N(c.Warnings, "warning")} {(c.Warnings == 1 ? "lists" : "list")} {N(c.Interactions, "interaction")}";
        if (c.Warnings + c.HostedElsewhere == 0) text = "No warning lists an interaction";
        if (c.HostedElsewhere > 0) text = c.Warnings == 0 ? $"{N(c.HostedElsewhere, "warning")} counted under other checks {(c.HostedElsewhere == 1 ? "lists" : "list")} {N(c.Interactions, "interaction")}" : $"{N(c.Warnings, "warning")} and {c.HostedElsewhere} counted under other checks list {N(c.Interactions, "interaction")}";
        string At(int npc) => c.NpcLoadDoors is not > 0 ? "" : c.NpcLoadDoors == npc ? $" ({(npc == 1 ? "at a load door" : "all at load doors")})"
            : $" ({c.NpcLoadDoors} at {(c.NpcLoadDoors == 1 ? "a load door" : "load doors")} and {npc - c.NpcLoadDoors} at {(npc - c.NpcLoadDoors == 1 ? "another object" : "other objects")})";
        text += c switch
        {
            { Npc: not null, Player: not null, Interactions: 0 } => ".",
            { Npc: { } n, Player: { } p } => $": {n} by NPCs{At(n)} and {p} by the player.",
            { Npc: { } n } => $" by NPCs{At(n)}; {c.NoNumber}.",
            _ => $" by the player; {c.NoNumber}.",
        };
        if (c is { WithNpc: { } wn, WithPlayer: { } wp, WithBoth: > 0 })
            text += $" {wn} of the warnings {(wn == 1 ? "lists" : "list")} NPC interactions and {wp} {(wp == 1 ? "lists" : "list")} player interactions; {c.WithBoth} {(c.WithBoth == 1 ? "is" : "are")} in both numbers.";
        if (c.ListedUnderSeveral > 0) text += $" {N(c.ListedUnderSeveral, "interaction")} {(c.ListedUnderSeveral == 1 ? "is" : "are")} listed under more than one warning and counted once.";
        if (c.NotAttributed > 0) text += $" {c.NotAttributed} more {(c.NotAttributed == 1 ? "is" : "are")} blocked with no single change found for {(c.NotAttributed == 1 ? "it" : "them")}.";
        if (c.OutsideFilter > 0) text += $" {c.OutsideFilter} more of these warnings' interactions {(c.OutsideFilter == 1 ? "lies" : "lie")} outside this filter.";
        return text;
    }

    public static AccessViewWords View(AccessJoinResult j)
    {
        var parts = new List<string>();
        // an interaction with a limit is counted apart, once, as AccessStanding counts it: with the open walks, else with the users not judged or not shown to get there, else with the blocked walks
        var openWalk = (j.ClearInRoom ?? []).Where(c => c.Open.Count > 0).ToList(); var blockedWalk = (j.ClearInRoom ?? []).Where(c => c.Open.Count == 0 && c.Blocked.Count > 0 && c.Users is null && c.NotReaching is null).ToList();
        var users = (j.ClearInRoom ?? []).Except(openWalk).Except(blockedWalk).ToList(); int inRoom = openWalk.Count + blockedWalk.Count + users.Count;
        if (j.Totals.NpcAccessible is { } npc && (npc > inRoom || inRoom == 0)) parts.Add(N(npc - inRoom, "NPC interaction"));
        if (j.Totals.PlayerAccessible is { } player) parts.Add(N(player, "player interaction"));
        int open = j.NotSettled.Count;
        // the groups are those of each interaction's first reason
        bool further = j.NotSettled.Any(u => AccessReasons.Of(u.Outcome).Count > 1);
        return new(AccessCounting.Of(j) is { } c ? Counts(c) : "",
                   KeepAccess(),
                   open == 0 ? "" : $"{N(open, j.Checks is [var only] ? only == AccessCheckKind.NpcAccess ? "NPC interaction" : "player interaction" : "interaction")} could not be settled, for {N(j.NotSettledGroups.Count, further ? "main reason" : "reason")} listed with {(open == 1 ? "it" : "them")}.{(further ? " Any further reason is listed with its object." : "")}")
        {
            OnlyCreatures = j.OnlyCreatures.Count is > 0 and var theirs ? $"{N(theirs, "interaction")} {(theirs == 1 ? "is" : "are")} in none of these numbers: the records identify only animals or monsters as {(theirs == 1 ? "its users" : "their users")}." : null,
        };

        // with no full clearance to open the line, what became of a check without a number stands in a sentence of its own
        string KeepAccess()
        {
            string clear = parts.Count == 0 ? "" : $"The approach was measured clear for {And(parts)}{string.Concat(j.WithoutNumber.Select(w => "; " + w))}.";
            bool other = j.Totals.NpcAccessible > inRoom;
            string first = InRoomOnly(openWalk, true, other), second = InRoomOnly(blockedWalk, false, other || first.Length > 0);
            return string.Join(" ", new[] { clear, first, second, UsersNotJudged(users, other || first.Length + second.Length > 0) }.Concat(parts.Count == 0 && inRoom > 0 ? j.WithoutNumber.Select(w => Cap(w) + ".") : []).Where(x => x.Length > 0));
        }
    }

    // ---- clear inside its room ---------------------------------------------------------------------------------------------

    const string TheNamedWalk = "the walk of an NPC who owns the object or is named for it";

    /// <summary>How many are clear inside their room only, for one of the two reasons; empty for none.</summary>
    static string InRoomOnly(IReadOnlyList<AccessClearInRoom> its, bool open, bool other)
    {
        int n = its.Count, blocked = its.Count(c => c.Blocked.Count > 0), before = its.Count(c => c.OpenBefore.Count > 0);
        if (n == 0) return "";
        const string compared = "open in the load order it was compared with";
        string For(int some) => n == 1 ? "" : some == n ? "for all of them " : $"for {some} of them ";
        string also = open ? blocked == 0 ? "" : $" ({For(blocked)}the walk of another such NPC is blocked{(before == 0 ? "" : before == blocked ? $" and was {compared}" : $", and for {before} of those it was {compared}")})"
                           : before == 0 ? "" : $" ({For(before)}that walk was {compared})";
        return $"{n} {(other ? "other " : "")}NPC interaction{(n == 1 ? " was" : "s were")} measured clear inside {(n == 1 ? "its" : "their")} room, while {TheNamedWalk} {(open ? "could not be judged" : "is blocked")}{also}; "
            + $"{(n == 1 ? "it" : "each")} is listed with that NPC{(open ? " and the reason" : "")}.";
    }

    const string NotChecked = "a person the records identify as a user was not checked or whom they send there was not read in full", NotShown = "no way was confirmed for a user who starts in the room";

    /// <summary>How many are clear for some who start in the room or come in by a door, while whom the records send there was not judged, or did not get there; empty for none.</summary>
    static string UsersNotJudged(IReadOnlyList<AccessClearInRoom> its, bool other) => its.Count is not (> 0 and var n) ? "" :
        $"{n} {(other ? "other " : "")}NPC interaction{(n == 1 ? " was" : "s were")} measured clear from the starts in {(n == 1 ? "its" : "their")} room, while {string.Join(", or ", new[] { its.Any(c => c.Users is not null) ? NotChecked : "", its.Any(c => c.NotReaching is not null) ? NotShown : "" }.Where(x => x.Length > 0))}; {(n == 1 ? "it" : "each")} is listed with that limit.";

    internal AccessNamedElsewhere FromItsRoom(AccessNamedElsewhere walk) => _names.FromItsRoom(walk);

    /// <summary>For whom an interaction is clear and what is known of each named NPC's walk, as a modder reads it.</summary>
    internal string InRoomOnly(IReadOnlyList<(string Text, AccessNamedElsewhere? About)> said) => string.Join(" ", said.Select(s => s.About is { } npc ? _names.PlainAbout(s.Text, npc) : _names.Plain(s.Text)));

    /// <summary>What stands behind an answer that the way is open again, or was measured open (<paramref name="state"/>): the answer is that of the room's NPCs, so a named NPC's walk that is open or blocked in the later scan is said with it. Empty where there is none.</summary>
    internal string AlsoInRoomOnly(AccessUseResult? now, AccessMemberState state) =>
        now is not null && state is (AccessMemberState.ClearAgain or AccessMemberState.NotMeasured) && AccessClearInRoom.Of(now, this) is { } only ? " " + only.Words : "";

    /// <summary>The limit of a warning's interactions that are clear again: of its <paramref name="all"/>, those of <paramref name="now"/> are clear inside their room only, each for what its later result says beside it.</summary>
    internal static string AgainInRoomOnly(IReadOnlyList<AccessUseResult> now, int all)
    {
        int n = now.Count; if (n == 0) return "";
        var why = new[] { now.Any(u => u.NamedElsewhere.Any(w => w.IsSaid)) ? $"{TheNamedWalk} could not be judged or is blocked" : "", now.Any(u => u.Outcome.UsersNotJudged is not null) ? NotChecked : "", now.Any(u => u.UsersNotReaching is not null) ? NotShown : "" };
        return $" {(all == 1 ? "It is" : $"{n} of them {(n == 1 ? "is" : "are")}")} clear inside {(n == 1 ? "its" : "their")} room only: {string.Join(", or ", why.Where(w => w.Length > 0))}, as said with {(n == 1 ? "the interaction" : "each")}.";
    }

    // ---- not settled -------------------------------------------------------------------------------------------------------

    static readonly string[] Sharing = ["object", "unit", "place", "file", "layer", "mod", "mods", "start", "part"];

    /// <summary>What the uses of a group share, as a modder reads it: the first of a reason's values that names something; empty when none does.</summary>
    internal static string SharedBy(IReadOnlyDictionary<string, string> parts, AccessNames names) => names.Plain(Sharing.Select(parts.GetValueOrDefault).FirstOrDefault(s => s is not null) ?? "");

    /// <summary>A reason of <paramref name="u"/> as a modder reads it.</summary>
    internal static AccessSentence Said(NotAssessedReason why, AccessUseResult u, AccessNames names)
    {
        var said = InTheirRoom(why, [u], names);
        return Said(said.Words, said, names);
    }

    /// <summary>The reason to say of all of <paramref name="uses"/>: their own room by its name (<see cref="AccessNames.InRoom"/>), where all were saved in one room and under one id. Where the reason speaks of the room of only some of them, the saved id stays.</summary>
    static NotAssessedReason InTheirRoom(NotAssessedReason why, IReadOnlyList<AccessUseResult> uses, AccessNames names) =>
        uses.All(u => u.PlaceName == uses[0].PlaceName && AccessIdentity.SameSlot.Equals(u.Cell.Trim(), uses[0].Cell.Trim())) ? names.InRoom(why, uses[0].PlaceName, uses[0].Cell) : why;

    static AccessSentence Said(AccessSentence words, NotAssessedReason why, AccessNames names) => new(names.Plain(words.Established, why), names.Plain(words.StillOpen, why));

    /// <summary>The uses not settled, grouped by what they share (13.116 ruling 3): the same reason with every value the same
    /// but the target and the NPC. A group's sentence names its one object, or counts them (<see cref="AccessIdentity.PerObject"/>); the group lists every use.</summary>
    public static IReadOnlyList<AccessNotSettledGroup> NotSettled(IReadOnlyList<AccessUseResult> uses, AccessNames names)
    {
        static string Rest(NotAssessedReason r) => AccessCanonical.Of("reason", r.Parts.Where(p => p.Key is not ("target" or "actor")).OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => new[] { p.Key, p.Value }));
        return uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => (u.Use.Kind, u.Outcome.Reason!.Code, Others: Rest(u.Outcome.Reason!)))
            .Select(g =>
            {
                var members = g.OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
                var first = members[0].Outcome.Reason!;
                int objects = AccessIdentity.PerObject(members, m => m.Use).Count;
                var room = InTheirRoom(first, members, names);
                var words = NotAssessedReason.Of(room.Code, room.Parts.Select(p => (p.Key, p.Key switch
                {
                    "target" => objects == 1 ? p.Value : $"these {objects} objects",
                    "actor" => members.All(m => m.Outcome.Reason!.Parts[p.Key] == p.Value) ? p.Value : "each NPC here",
                    _ => p.Value,
                })).ToArray()).Words;
                return new AccessNotSettledGroup(g.Key.Kind, g.Key.Code, SharedBy(first.Parts, names), Said(words, room, names),
                                                 members.Select(m => AccessIdentity.Use(m.Use)).ToList());
            })
            .OrderByDescending(g => g.Uses.Count).ThenBy(g => g.Uses[0], StringComparer.Ordinal).ToList();
    }

    /// <summary>The interactions of objects only animals or monsters are sent to, grouped by the kinds of record that send them there. The sentence says who the records name and by what; that no person ever uses the object is not known, and is not said.</summary>
    public static IReadOnlyList<AccessCreaturesGroup> OnlyCreatures(IReadOnlyList<AccessUseResult> uses, AccessNames names) =>
        [.. uses.Where(u => u.Users is not null).GroupBy(u => string.Join(" ", Sent(u).Select(w => $"{w.Tie} {w.Way}")), StringComparer.Ordinal)
            .Select(g =>
            {
                var members = g.OrderBy(u => AccessIdentity.Use(u.Use), StringComparer.Ordinal).ToList();
                int objects = AccessIdentity.PerObject(members, m => m.Use).Count; bool one = objects == 1;
                string which = one ? names.Object(members[0].Use.Target, members[0].TargetName) : $"these {objects} objects";
                return new AccessCreaturesGroup($"The records identify only animals or monsters as the users of {which}: {string.Join("; ", Sent(members[0]).Select(w => SentBy(w.Tie, w.Way, one ? "it" : "the object")))}. No person's way to {(one ? "it" : "them")} was checked.",
                                                members.Select(m => AccessIdentity.Use(m.Use)).ToList());
            })
            .OrderByDescending(g => g.Uses.Count).ThenBy(g => g.Uses[0], StringComparer.Ordinal)];

    static IEnumerable<(AccessUserTie Tie, AccessUserWay Way)> Sent(AccessUseResult u) => u.Users!.Creatures.Select(c => (c.Tie, c.Way)).Distinct().Order();

    /// <summary>How one kind of record ties an animal or monster to an object: by itself, by a link on the actor, or along a path of markers, on which a package need not use the actor's own link.</summary>
    internal static string SentBy(AccessUserTie tie, AccessUserWay way, string it)
    {
        if (tie == AccessUserTie.Owner) return $"one of these animals or monsters owns {it}";
        string package = tie switch { AccessUserTie.Package => "a package of their own", AccessUserTie.AliasPackage => "a package a quest gives them", _ => "a package of their default package list" };
        return way switch
        {
            AccessUserWay.Object => $"{package} targets {it}",
            AccessUserWay.Link => $"they are linked to {it}, and {package} targets that linked reference",
            _ => $"{package} sends them along a path of linked markers that includes {it}",
        };
    }

    // ---- a recheck -----------------------------------------------------------------------------------------------------------

    /// <summary>One earlier interaction at a recheck. The four ways not to come back are four sentences (13.117 (9)); an earlier
    /// change that no longer blocks is said apart from what still does, and both reasons stand where they differ. <paramref name="sayWho"/>: the object alone does not tell whose interaction it is. <paramref name="open"/>: the later scan's own reason, where it gives one.</summary>
    public string Member(AccessRow row, RowStatus status, AccessMemberState state, AccessOutcome? now, string? notUsed, bool otherPackage = false, bool sayWho = false, NotAssessedReason? open = null)
    {
        string Sentence(string s) => this.Sentence(s, open, row.Use.ActorOrClass);
        string place = At(row.Use, row.Cell), at = sayWho ? $"{Who(row.Use)} at {place}" : place, before = Now(row.Use, row.Cell, row.Outcome.Step);
        // a use lost with only likely repairs has one sentence for each outcome of its own, and no change is said to have blocked it
        if (status.Likely is not null && state != AccessMemberState.NoLongerPresent && status.CauseWhy is { Length: > 0 } itsOwn) return $"{Cap(at)}: {Sentence(itsOwn)}";
        // what is not known of the earlier change, beside what is known of the interaction
        string cause = status.CauseWhy is { Length: > 0 } why ? " " + Sentence(why) : "";
        switch (state)
        {
            case AccessMemberState.ClearAgain: return Again(row.Use, row.Cell) + cause;
            case AccessMemberState.StillBlocked:
                string today = now is null ? status.UseWhy is { Length: > 0 } w ? Sentence(w) : before : Now(row.Use, row.Cell, now.Step);
                return status.Cause == CauseStatus.Cleared ? $"The earlier change no longer blocks {at}, but another one does: {today}{cause}"
                     : today == before ? $"Still blocked: {before}{cause}" : $"Still blocked, now at another step: {today} Before: {before}{cause}";
            case AccessMemberState.NoLongerPresent: return $"{Cap(place)} is {(sayWho ? $"no longer there for {Who(row.Use)} to use" : "no longer there to use")} in the same way: {Sentence(status.UseWhy!)}{(row.LikelyOnly is null ? "" : " " + AccessRecheck.NeverConfirmed)}";
            case AccessMemberState.MissingFromLaterScan: return $"{NoResult(at)}{(otherPackage ? " " + AccessRecheck.OtherPackage : "")}";
            default:
                string cleared = status.Cause == CauseStatus.Cleared ? "The earlier change no longer blocks the way there. " : "";
                return $"The later scan did not settle whether {(row.Use.Kind == AccessCheckKind.PlayerAccess ? "the player can reach" : Who(row.Use) + " can walk to")} {place}. {cleared}{Sentence(status.UseWhy ?? notUsed ?? "The later result gives no reason, so whether the approach is clear is still open.")}{cause}";
        }
    }

    string Sentence(string s, NotAssessedReason? why = null, string? actor = null) { s = _names.Plain(s.Trim(), why, actor); return Cap(s.EndsWith('.') ? s : s + "."); }

    /// <summary>One earlier warning at a recheck: what is known of its change, what became of its interactions, and the first of those not clear again with their reasons. The change is said to block still only the
    /// interactions it was proved to block again; one with neither that proof nor a measured clearance it may still block, and an interaction whose object is gone shows nothing of it either way.</summary>
    /// <param name="blocking">The changes proved to block again.</param>
    /// <param name="notClear">The interactions that are not clear again, each once, with its answer and whether that says whose it is.</param>
    /// <param name="uses">Each interaction of the warning, once: what became of it, and what is known of the warning's change for it (null: the change was never proved for it).</param>
    public string Rechecked(AccessFinding f, bool cleared, IReadOnlyList<RepairUnit> blocking, IReadOnlyList<(UseStatus State, CauseStatus? Change)> uses, IReadOnlyList<(AccessRow Row, AccessMemberRecheck Answer, bool SayWho)> notClear)
    {
        var still = blocking.Count > 0 && blocking.Count < f.Units.Count ? blocking : f.Units;
        string change = still == f.Units && f.Words is { } w ? w.Change : Cap(And(still.Select(Change).ToList())), blocks = still.Count > 1 ? "block" : "blocks";
        int blocked = uses.Count(u => u.Change == CauseStatus.StillBlocks), open = uses.Count(u => u.Change == CauseStatus.NotMeasured && u.State != UseStatus.NoLongerPresent);
        string These(int n, string all) => uses.Count == 1 ? "this interaction" : n == uses.Count ? all : $"{n} of these {uses.Count} interactions";
        bool gone = uses.Count > 0 && uses.All(u => u.Change == CauseStatus.Cleared && u.State != UseStatus.NoLongerPresent);   // measured gone from every way, whatever else stands there now
        string lead = cleared || gone ? $"{change} no longer {blocks} {These(uses.Count, "any of these interactions")}."
                    : blocked > 0 ? $"{change} still {blocks} {These(blocked, "all of these interactions")}{(open > 0 ? $" and may still block {open} more" : "")}."
                    : open > 0 ? $"{change} may still block {These(open, "these interactions")}."
                    : $"{change} {(still.Count > 1 ? "are" : "is")} not shown to block {These(uses.Count, "any of these interactions")} now.";
        // interactions that read the same are one answer with their number, and only then is it counted how many answers are given here
        var said = notClear.GroupBy(x => (x.Answer.State, x.Answer.Words)).Select(g => g.ToList()).ToList();
        int more = said.Skip(NamedAtMost).Sum(g => g.Count);
        return lead + Became(uses) + string.Concat(said.Take(NamedAtMost).Select(g => " " + Answer(g)))
             + (more == 0 ? "" : more == 1 ? " The reason for 1 more interaction is listed with it." : $" The reasons for {more} more interactions are listed with them.");
    }

    /// <summary>One earlier warning at a recheck where changes that were proved only together are not all shown gone: nothing is said of all its changes at once, and each interaction has its own sentences.</summary>
    internal string RecheckedTogether(AccessFinding f, IReadOnlyList<(UseStatus State, CauseStatus? Change)> uses, IReadOnlyList<(AccessRecheck.Joint? Joint, AccessMemberRecheck Answer, bool SayWho)> answers)
    {
        var said = answers.Select(x => x.Joint is { } j ? Together(f, j, x.Answer, x.SayWho) : x.Answer.State == AccessMemberState.ClearAgain ? "" : x.Answer.Words).Where(x => x.Length > 0).ToList();
        int more = said.Distinct(StringComparer.Ordinal).Skip(NamedAtMost).Count();
        return ((uses.Count == 1 ? "" : Became(uses)) + string.Concat(said.Distinct(StringComparer.Ordinal).Take(NamedAtMost).Select(x => " " + x))).TrimStart()
             + (more == 0 ? "" : more == 1 ? " The reason for 1 more interaction is listed with it." : $" The reasons for {more} more interactions are listed with them.");
    }

    /// <summary>What a later scan shows of changes proved only together, for one interaction. A change is said to be there only where its record says so, and never to block for that.</summary>
    string Together(AccessFinding f, AccessRecheck.Joint j, AccessMemberRecheck answer, bool sayWho)
    {
        var all = f.Units.Concat(j.Now.Proved.Concat(j.Now.Likely).SelectMany(r => r.Units)).DistinctBy(u => u.Identity).ToList();
        string who = Who(j.Row.Use), place = At(j.Row.Use, j.Row.Cell), at = sayWho ? $"{place} for {who}" : place;
        string Named(RepairUnit u) => this.Named(u, all);
        string Opens(IEnumerable<AccessRepair> repairs) => Cap(string.Join(", or ", repairs.OrderBy(r => AccessCauses.RepairKey(r.Units), StringComparer.Ordinal).Select(r => Undoing(r.Units, Named))));
        static bool Same(AccessRepair r, IReadOnlyList<RepairUnit> set) => AccessCauses.RepairKey(r.Units) == AccessCauses.RepairKey(set);
        switch (j.State)
        {
            case AccessTogetherState.StillBlocked:
                var again = j.Now.Proved.Where(r => j.Sets.Any(s => Same(r, s))).ToList();
                return $"The way to {at} is still blocked. {Opens(again)} opens it." + string.Concat(j.Now.Likely.Where(l => again.Any(r => AccessCauses.Inside(l.Units, r.Units))).OrderBy(l => AccessCauses.RepairKey(l.Units), StringComparer.Ordinal).Select(Alone));
            case AccessTogetherState.AnotherRepair:
                var left = j.Units.Where(u => !j.Now.Proved.Any(r => r.Units.Any(x => x.Identity == u.Identity)));
                return $"The way to {at} is still blocked. {Opens(j.Now.Proved)} opens it now, which is not the repair the earlier scan proved.{Stand(left)}";
            case AccessTogetherState.OpenAgain: return $"{Cap(who)} can reach {place} again.{Stand(j.Units.Where(u => j.Records(u).State == AccessUnitState.There))}";
            case AccessTogetherState.OneWayOnly: return $"One way to {at} is blocked and another is still clear.{Stand(j.Units)}";
        }
        if (j.Status.Use != UseStatus.NotMeasured || !j.InLater) return $"{answer.Words}{(j.InLater ? Stand(j.Units) : "")}";
        // what still stands is said last, with what that leaves open
        var there = j.Units.Where(u => j.Records(u) is { State: AccessUnitState.There, ChangedBy: null }).ToList(); string open = $"whether {(j.Row.Use.Kind == AccessCheckKind.PlayerAccess ? "the player can now reach" : who + " can now walk to")} {place} was not settled. {Sentence(j.Status.UseWhy ?? "The later result gives no reason.")}";
        return (Stand(j.Units.Except(there)) + " " + (there.Count == 0 ? Cap(open) : $"{Stand(there).Trim().TrimEnd('.')}, and {open}")).TrimStart();

        string Alone(AccessRepair l) => this.Alone(l, all);
        string Stand(IEnumerable<RepairUnit> units) => Now([.. units.Select(u => (Named(u), j.Records(u)))]);
    }

    /// <summary>The line of one change of a warning whose changes were proved only together: what became of that change by its own record, and what it was proved to block with. Null: the row is not one of those changes.</summary>
    internal string? MemberTogether(AccessFinding f, AccessRecheck.Joint j, AccessRow row, bool sayWho)
    {
        if (j.Units.FirstOrDefault(u => AccessIdentity.SameSlot.Equals(u.Cause, row.Cause)) is not { } its) return null;
        var all = f.Units.Concat(j.Now.Proved.Concat(j.Now.Likely).SelectMany(r => r.Units)).DistinctBy(u => u.Identity).ToList();
        string at = At(row.Use, row.Cell) + (sayWho ? $" for {Who(row.Use)}" : "");
        string Name(RepairUnit u) => Named(u, all);
        var mine = j.Sets.Where(s => s.Count > 1 && s.Any(u => u.Identity == its.Identity)).ToList(); if (mine.Count == 0) return null;
        // this scan's proof is said only where it proved that very set again
        var again = j.State != AccessTogetherState.StillBlocked ? [] : mine.Where(s => j.Now.Proved.Any(r => AccessCauses.RepairKey(r.Units) == AccessCauses.RepairKey(s))).ToList();
        string became = Now([(Name(its), j.Records(its))]).TrimStart();
        if (again.Count > 0)
            return $"{became} This scan proved that it blocks the way to {at} together with {string.Join(", or with ", again.Select(s => And([.. s.Where(u => u.Identity != its.Identity).OrderBy(u => u.Identity, StringComparer.Ordinal).Select(Name)])))}."
                 + string.Concat(j.Now.Likely.Where(l => l.Units.Count == 1 && l.Units[0].Identity == its.Identity).Select(l => Alone(l, all)));
        bool aloneOpen = row.Likely is not null || (f.LikelyRepairs ?? []).Any(l => l.Units.Count == 1 && l.Units[0].Identity == its.Identity && l.Uses.Contains(AccessIdentity.Use(row.Use), AccessIdentity.Same));
        return $"{became} The earlier scan confirmed that {string.Join(", or ", mine.Select(s => Undoing(s, Name)))} opened the way to {at}."
             + (aloneOpen ? $" It did not establish whether {Undoing([its], Name)} alone would do so." : "")
             + (j.Status.Use == UseStatus.StillOutOfReach && j.State != AccessTogetherState.OneWayOnly ? " This scan still finds the way blocked." : "");
    }

    /// <summary>What a later scan could not settle of undoing only some of the changes it proved together.</summary>
    string Alone(AccessRepair l, IReadOnlyList<RepairUnit> all)
    {
        string Named(RepairUnit u) => this.Named(u, all);
        return $" Whether {Undoing(l.Units, Named)} alone opens it is not settled: {Sentence(l.Unknown!.Sentence, l.Unknown)}";
    }

    /// <summary>What a later scan shows of these changes, each sentence after a space: what the records say of the objects (<see cref="Standing"/>), and each navmesh edit that is put back, with no more than was compared.</summary>
    string Now(IReadOnlyList<(string Name, AccessUnitNow Now)> units) => Standing([.. units.Where(x => x.Now.State != AccessUnitState.PutBack)])
        + string.Concat(units.Where(x => x.Now.State == AccessUnitState.PutBack).Select(x => $" {Cap(x.Name)} is put back: {char.ToLowerInvariant(AccessNavmeshProof.PutBack[0])}{AccessNavmeshProof.PutBack[1..]}"));

    /// <summary>What the records say of these changes, each sentence after a space: gone, switched off, not known, and there.</summary>
    string Standing(IReadOnlyList<(string Name, AccessUnitNow Now)> units)
    {
        static string Are(int n) => n == 1 ? "is" : "are";
        string Say(IEnumerable<(string Name, AccessUnitNow Now)> of, string what) => of.Select(x => x.Name).ToList() is { Count: > 0 } n ? $" {Cap(And(n))} {Are(n.Count)} {what}." : "";
        IEnumerable<(string Name, AccessUnitNow Now)> In(AccessUnitState s) => units.Where(x => x.Now.State == s);
        var unasked = In(AccessUnitState.NotKnown).Where(x => x.Now.Why is null).Select(x => x.Name).ToList();
        return Say(In(AccessUnitState.Deleted), "no longer there") + Say(In(AccessUnitState.SwitchedOff), "switched off when the room loads")
             + string.Concat(In(AccessUnitState.NotKnown).Select(x => x.Now.Why).OfType<string>().Where(w => w != AccessRecheck.TwoThings).Distinct(StringComparer.Ordinal).Select(w => " " + Sentence(w)))
             + string.Concat(In(AccessUnitState.NotKnown).Where(x => x.Now.Why == AccessRecheck.TwoThings).Select(x => $" Whether {x.Name} is still there could not be established, because {x.Now.Why}."))
             + (unasked.Count == 0 ? "" : $" Whether {And(unasked)} {Are(unasked.Count)} still there was not looked up.")
             + string.Concat(In(AccessUnitState.There).Where(x => x.Now.ChangedBy is not null).GroupBy(x => _names.Mod(x.Now.ChangedBy!), StringComparer.OrdinalIgnoreCase).Select(g => Say(g, $"still in the load order, changed by {g.Key}")))
             + Say(In(AccessUnitState.There).Where(x => x.Now.ChangedBy is null), "still there");
    }

    /// <summary>Beside a warning said to block no longer: which of its changes no interaction speaks of is switched off and not deleted.</summary>
    internal string SwitchedOff(AccessFinding f, IEnumerable<RepairUnit> units) => Standing([.. units.DistinctBy(u => u.Identity).Select(u => (Named(u, f.Units), new AccessUnitNow(u.Identity, AccessUnitState.SwitchedOff)))]);

    /// <summary>A change as a noun, with its reference where the object has no name in the game or another of these has the same.</summary>
    string Named(RepairUnit u, IReadOnlyList<RepairUnit> beside) =>
        u.Kind == RepairUnitKind.PlacedReference && AccessNames.Reference(u.FormKey) is { } id
        && (!_names.HasName(u.FormKey) || beside.Any(x => x.Identity != u.Identity && x.Kind == u.Kind && _names.Object(x.FormKey) == _names.Object(u.FormKey))) ? u.Undo == UndoKind.ReferenceRemoved ? _names.WithReference(Plain(u), id, u.Plugin) : $"{Plain(u)} ({id})" : Change(u);

    /// <summary>"removing A and B together", with the word for what each change was.</summary>
    static string Undoing(IReadOnlyList<RepairUnit> units, Func<RepairUnit, string> name) =>
        And([.. units.OrderBy(u => u.Identity, StringComparer.Ordinal).GroupBy(u => u.Undo switch { UndoKind.NavmeshRemoved or UndoKind.ReferenceRemoved => "removing", UndoKind.ReferencePutBack when u.Door is null => "putting back", _ => "undoing" })
            .Select(g => $"{g.Key} {And([.. g.Select(name)])}")]) + (units.Count > 1 ? " together" : "");

    /// <summary>The answer of interactions that read the same, said once: one alone in its own sentence, several with how many there are of what.</summary>
    string Answer(IReadOnlyList<(AccessRow Row, AccessMemberRecheck Answer, bool SayWho)> same)
    {
        var (row, answer, sayWho) = same[0];
        if (same.Count == 1) return answer.Words;
        string all = Several(same.Select(x => x.Row).ToList(), sayWho);
        return answer.State == AccessMemberState.MissingFromLaterScan && answer.Words == NoResult(sayWho ? $"{Who(row.Use)} at {At(row.Use, row.Cell)}" : At(row.Use, row.Cell))
            ? $"The later scan has no result for {all}. Whether the approaches are clear is still open." : $"{answer.Words} This is so for {all}.";
    }

    static string NoResult(string at) => $"The later scan holds no result for {at}, which does not show that its approach was cleared.";

    /// <summary>Interactions that read the same, by number: so many objects only where each is with an object of its own, so many NPCs where they are different ones at one object, and interactions otherwise.</summary>
    string Several(IReadOnlyList<AccessRow> rows, bool sayWho)
    {
        static string Many(int n, string one, string name) => name.StartsWith("an " + one, StringComparison.Ordinal) ? $"{n} {one}s{name[("an " + one).Length..]}" : $"{n} {one}s named {name}";
        var use = rows[0].Use; string who = Who(use), at = At(use, rows[0].Cell);
        int objects = AccessIdentity.PerObject(rows, r => r.Use).Count, npcs = rows.Select(r => r.Use.ActorOrClass.Trim()).Distinct(AccessIdentity.SameSlot).Count();
        if (objects > 1) at = Many(objects, "object", at);
        return objects == rows.Count ? sayWho ? $"{who} at {at}" : at : objects == 1 && npcs == rows.Count ? $"{Many(npcs, "NPC", who)} at {at}" : $"{rows.Count} interactions {(sayWho ? $"of {who} " : "")}with {at}";
    }

    /// <summary>What became of a warning's interactions, each counted once; one still blocked is told apart by whether the warning's change was proved to do it. One alone that is not clear again has its own sentence.</summary>
    static string Became(IReadOnlyList<(UseStatus State, CauseStatus? Change)> uses)
    {
        const string open = "settled";
        // a use is clear again while its change is not cleared only where another way to use it is open
        static string Of((UseStatus State, CauseStatus? Change) u) => u.State switch
        {
            UseStatus.WorksAgain => u.Change is null or CauseStatus.Cleared ? "clear again" : "clear again by another way",
            UseStatus.StillOutOfReach => u.Change switch { CauseStatus.StillBlocks => "still blocked", CauseStatus.Cleared => "still blocked by something else", _ => "still blocked without proof that the earlier change does it" },
            UseStatus.NoLongerPresent => "no longer there to use in the same way",
            _ => open,
        };
        int n = uses.Count;
        if (n == 1) return uses[0].State == UseStatus.WorksAgain ? $" It is {Of(uses[0])}." : "";
        var said = uses.OrderBy(u => u.State switch { UseStatus.WorksAgain => 0, UseStatus.StillOutOfReach => 1, UseStatus.NoLongerPresent => 3, _ => 2 }).ThenBy(u => u.Change is not CauseStatus.StillBlocks)
                       .GroupBy(Of, StringComparer.Ordinal).Select(g => (Words: g.Key, Count: g.Count())).ToList();
        if (said.Count > 1) return $" Of {n} interactions, {And(said.Select(x => $"{x.Count} {(x.Count == 1 ? "is" : "are")} {(x.Words == open ? "not " : "")}{x.Words}").ToList())}.";
        if (said is not [var one]) return "";
        return one.Words == open ? n == 2 ? " Neither interaction is settled." : $" None of the {n} interactions is settled." : $" {(n == 2 ? "Both" : $"All {n}")} interactions are {one.Words}.";
    }
}
