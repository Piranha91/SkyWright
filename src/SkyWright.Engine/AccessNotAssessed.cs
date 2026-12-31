using System.Globalization;
using System.Text.RegularExpressions;

namespace SkyWright.Engine;

// NOT-ASSESSED REASONS of the NPC access check: a short list of what can keep the check from judging a use (rescue plan 2026-12-30). Each is a gap in the data or a part of the scan that did not run; a way that was judged and
// looks tight is no gap, and stands as NpcAccessState.PotentiallyProblematic. A reason's sentence is made from its code and its named values and is never parsed back. The player check's own list is PlayerNotAssessedCode.

/// <summary>Every reason a use can be left not assessed. Each has a template in <see cref="NotAssessedReason.Templates"/> and a place in <see cref="NotAssessedOrder.Fixed"/>; the contract tests fail on a code without them.</summary>
public enum NotAssessedCode
{
    /// <summary>The room's objects or navmesh could not be read.</summary>
    NpcRoomUnread,
    /// <summary>The room has no navmesh, so there is nothing to follow a walk on.</summary>
    NpcNoNavmesh,
    /// <summary>No door or placed NPC gives a place a walk could start from.</summary>
    NpcNoStart,
    /// <summary>Every place a walk could start from lies off the navmesh.</summary>
    NpcStartOffNavmesh,
    /// <summary>A link between two navmeshes on the way could not be read.</summary>
    NpcLinksUnread,
    /// <summary>Whether something on the way is there when the room loads could not be read.</summary>
    NpcPresenceUnread,
    /// <summary>The height of who uses the object could not be read.</summary>
    NpcHeightsUnread,
    /// <summary>Where a seat is entered from could not be read.</summary>
    NpcSeatEntryUnread,
    /// <summary>The collision of an object that could decide the way could not be read.</summary>
    NpcShapeUnread,
    /// <summary>The scan stopped at its budget before it judged the use.</summary>
    RunBudgetReached,
    /// <summary>The check failed on the room, with the cause it gave.</summary>
    ReasonNotNamed,
    /// <summary>The setup compared with could not be built, or the use could not be judged in it.</summary>
    BaselineNotMeasured,
    /// <summary>A change could not be undone in a copy of the load order.</summary>
    UndoNotPerformed,
    /// <summary>Undoing a change would leave objects whose switch is gone or hangs on itself.</summary>
    UndoLeavesObjects,
    /// <summary>The search for the change that closes a way ended before it had tried every combination it could.</summary>
    BlameSearchLimit,
    /// <summary>Internal: the state of a check that is not built yet, never shown to a modder (<see cref="NotAssessedReason.IsVisible"/>).</summary>
    NotImplemented,
}

/// <summary>One not-assessed reason: its code and the named values its template needs. <see cref="Sentence"/> is made here and nowhere else.</summary>
public sealed record NotAssessedReason
{
    public NotAssessedCode Code { get; }
    public IReadOnlyDictionary<string, string> Parts { get; }

    NotAssessedReason(NotAssessedCode code, IReadOnlyDictionary<string, string> parts) { Code = code; Parts = parts; }

    /// <summary>Make a reason. Each placeholder of the code's template must be given exactly, and nothing else.</summary>
    public static NotAssessedReason Of(NotAssessedCode code, params (string Name, string Value)[] parts)
    {
        if (!Templates.ContainsKey(code)) throw new ArgumentException($"the not-assessed reason {(int)code} does not exist");
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (n, v) in parts)
        {
            if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException($"the not-assessed reason {code} was given an empty {n}");
            if (!dict.TryAdd(n, v)) throw new ArgumentException($"the not-assessed reason {code} was given {n} twice");
            if (Numeric.Contains(n) && !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                throw new ArgumentException($"the not-assessed reason {code} needs a number for {n}, and was given '{v}'");
        }
        var want = Placeholders(code);
        return want.SetEquals(dict.Keys) ? new(code, dict) : throw new ArgumentException($"the not-assessed reason {code} needs {string.Join(", ", want.Order())}, and was given {string.Join(", ", dict.Keys)}");
    }

    /// <summary>A saved reason. One this version does not know, or whose values do not fit it, is no reason of this format: the file asks for a fresh scan.</summary>
    public static NotAssessedReason FromSaved(string code, IReadOnlyDictionary<string, string> parts)
    {
        try { if (Enum.TryParse<NotAssessedCode>(code, out var c) && c.ToString() == code) return Of(c, [.. parts.Select(p => (p.Key, p.Value))]); }
        catch (ArgumentException e) { throw new System.Text.Json.JsonException($"A saved reason cannot be read ({e.Message}); scan again."); }
        throw new System.Text.Json.JsonException($"The saved reason {code} is not one this version of SkyWright knows; scan again.");
    }

    /// <summary>What this scan established, with its numbers and names.</summary>
    public string Established => Fill(Templates[Code].Established);
    /// <summary>The one outcome still open and what it depends on.</summary>
    public string StillOpen => Fill(Templates[Code].StillOpen);
    public AccessSentence Words => new(Established, StillOpen);
    /// <summary>The sentence a modder reads: the two parts together.</summary>
    public string Sentence => Words.Text;

    /// <summary>A template's two wordings in square brackets: for one target and for several, "these 2 objects".</summary>
    static readonly Regex OneOrSeveral = new(@"\[([^|\]]+)\|([^\]]+)\]", RegexOptions.CultureInvariant);
    static readonly Regex Placeholder = new(@"\{([a-z]+)\}", RegexOptions.CultureInvariant);

    string Fill(string template)
    {
        bool several = Parts.TryGetValue("target", out var target) && target.StartsWith("these ", StringComparison.Ordinal);
        string said = Placeholder.Replace(OneOrSeveral.Replace(template, several ? "$2" : "$1"), m => Parts[m.Groups[1].Value]);
        if (several) said = said.Replace($". {target}", $". {char.ToUpperInvariant(target![0])}{target[1..]}", StringComparison.Ordinal);
        return several && said.StartsWith("these ", StringComparison.Ordinal) ? char.ToUpperInvariant(said[0]) + said[1..] : said;
    }

    public bool Equals(NotAssessedReason? other) => other is not null && other.Code == Code && other.Parts.Count == Parts.Count && Parts.All(p => other.Parts.TryGetValue(p.Key, out var v) && v == p.Value);
    public override int GetHashCode() => HashCode.Combine(Code, Sentence);
    public override string ToString() => $"{Code}: {Sentence}";

    /// <summary>The values a reason of the code is made from: those its sentence prints.</summary>
    public static HashSet<string> Placeholders(NotAssessedCode code) =>
        Placeholder.Matches(Templates[code].Established + " " + Templates[code].StillOpen).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>The values that are numbers.</summary>
    public static readonly IReadOnlySet<string> Numeric = new HashSet<string>(StringComparer.Ordinal) { "seconds", "tried", "changes" };

    /// <summary>Whether a modder may see the code.</summary>
    public static bool IsVisible(NotAssessedCode code) => code != NotAssessedCode.NotImplemented;

    const string Whether = "Whether an NPC gets to {target} depends on ";

    /// <summary>The two parts of every code's sentence. <c>why</c> is one clause without its full stop.</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, (string Established, string StillOpen)> Templates = new AccessOnceTable<NotAssessedCode, (string, string)>
    {
        [NotAssessedCode.NpcRoomUnread] = ("The room of {target} could not be read: {why}.", Whether + "what stands in that room."),
        [NotAssessedCode.NpcNoNavmesh] = ("The room of {target} has no navmesh to follow a walk on: {why}.", Whether + "how the game moves NPCs there without one."),
        [NotAssessedCode.NpcNoStart] = ("No place was found from which an NPC would set out for {target}: {why}.", Whether + "where NPCs come from in the game."),
        [NotAssessedCode.NpcStartOffNavmesh] = ("Every place an NPC would set out from for {target} lies off the navmesh: {why}.", Whether + "where the game puts an NPC that starts off the navmesh."),
        [NotAssessedCode.NpcLinksUnread] = ("A link between two navmeshes on the way to {target} could not be read: {why}.", Whether + "where that link leads."),
        [NotAssessedCode.NpcPresenceUnread] = ("Whether an object that decides the way to {target} is there when the room loads could not be read: {why}.", Whether + "whether that object is there."),
        [NotAssessedCode.NpcHeightsUnread] = ("The height of the NPCs who use {target} could not be read: {why}.", Whether + "how tall they are."),
        [NotAssessedCode.NpcSeatEntryUnread] = ("Where NPCs enter {target} could not be read: {why}.", "Whether an NPC gets into {target} depends on the side it is entered from."),
        [NotAssessedCode.NpcShapeUnread] = ("The collision of an object on the way to {target} could not be read: {why}.", Whether + "that object's shape."),
        [NotAssessedCode.RunBudgetReached] = (
            "The scan stopped at its budget of {seconds} seconds in {place} before it finished measuring the way to {target}.",
            "Whether {target} can be reached depends on the measurement the scan did not finish."),
        [NotAssessedCode.ReasonNotNamed] = (
            "The way to {target} in {place} was not judged, because the check failed there: {why}.",
            "Whether an NPC gets to {target} is still open; the next scan checks it again."),
        [NotAssessedCode.BaselineNotMeasured] = (
            "{setup} could not be used to judge the way to {target}, because {why}.",
            "Whether {target} [was|were] within reach before depends on that load order."),
        [NotAssessedCode.UndoNotPerformed] = (
            "{unit} changes the way to {target}, and undoing it in a copy of this load order failed: {why}.",
            "Whether undoing {unit} would bring {target} back depends on that change."),
        [NotAssessedCode.UndoLeavesObjects] = (
            "For {target}, not tried: undoing {unit} ({mod}) would {left}.",
            "Whether that would bring {target} back depends on what the game does with an object whose switch is gone or hangs on itself, which this scan does not know."),
        [NotAssessedCode.BlameSearchLimit] = (
            "In {place}, {tried} combinations of the {changes} changes on the way to {target} were undone and measured, and none of them brought {target} back.",
            "Which change keeps {target} out of reach depends on combinations of those changes that were not tried."),
        [NotAssessedCode.NotImplemented] = (
            "This version of SkyWright does not contain the access step {part}.",
            "Whether uses are lost there depends on that step."),
    };
}

/// <summary>The order in which several reasons of one use are said.</summary>
public static class NotAssessedOrder
{
    public static readonly IReadOnlyList<NotAssessedCode> Fixed = Enum.GetValues<NotAssessedCode>();

    /// <summary>Whether a reason names a specific object, place, record or actor (rather than only a general calibration row).</summary>
    public static bool NamesSpecific(NotAssessedReason r) =>
        r.Parts.ContainsKey("object") || r.Parts.ContainsKey("place") || r.Parts.ContainsKey("unit") || r.Parts.ContainsKey("actor");

    /// <summary>The reasons in order. Every step is validated for the actor first; then the reports are ordered by the actor's
    /// own step order, specific before general, then the fixed order. A reason at two steps is kept at both, with its step,
    /// so the first failing step does not depend on the order the reports came in; only the same reason at the same step is
    /// one report. The first is the outcome's reason, the rest its <see cref="AccessOutcome.AlsoWithheldBy"/>.</summary>
    public static IReadOnlyList<AccessWithheld> Sort(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var all = withheld.ToList();
        var steps = AccessSteps.Of(c).ToList();
        foreach (var w in all)
        {
            if (!steps.Contains(w.Step)) throw new ArgumentException($"the step {w.Step} is not a step of a {c} use");
            if (w.Reason is null) throw new ArgumentException($"a report at the step {w.Step} names no reason");
        }
        // two walks may name the same thing: it is one report
        for (int i = 0; i < all.Count; i++)
            for (int j = all.Count - 1; j > i; j--)
                if (all[i].Step == all[j].Step && all[i].Reason.Equals(all[j].Reason)) all.RemoveAt(j);
        return all.OrderBy(w => steps.IndexOf(w.Step))
                  .ThenBy(w => NamesSpecific(w.Reason) ? 0 : 1)
                  .ThenBy(w => Rank(w.Reason.Code))
                  .ThenBy(w => w.Reason.Sentence, StringComparer.Ordinal)
                  .Select(w => new AccessWithheld(w.Step, w.Reason))
                  .Distinct()
                  .ToList();
    }

    /// <summary>The not-assessed outcome several reasons make: the first report's step and reason, the others with their own
    /// steps.</summary>
    public static AccessOutcome Outcome(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var sorted = Sort(c, withheld);
        if (sorted.Count == 0) throw new ArgumentException("a not-assessed outcome needs at least one reason");
        return new AccessOutcome(AccessOutcomeKind.NotAssessed, sorted[0].Step, sorted[0].Reason) { AlsoWithheldBy = sorted.Skip(1).ToList() };
    }

    static int Rank(NotAssessedCode code)
    {
        for (int i = 0; i < Fixed.Count; i++) if (Fixed[i] == code) return i;
        throw new ArgumentException($"the not-assessed code {code} has no place in the fixed order");
    }
}

/// <summary>One reason a verdict is withheld, at the step where it stops it.</summary>
public sealed record AccessWithheld(AccessStep Step, NotAssessedReason Reason)
{
    public override string ToString() => $"{Step}: {Reason}";
}

/// <summary>A sentence a modder reads about a result that is not settled (plan 11.1): what this scan established, with its
/// numbers and names, then the one outcome still open and what it depends on. Both parts are required.</summary>
public sealed record AccessSentence(string Established, string StillOpen)
{
    public string Text => Established + " " + StillOpen;
    public override string ToString() => Text;
}

/// <summary>The wording rule of plan 11.1 and 11.2 for every sentence a modder can see in the access contracts, stated once:
/// both parts present and ending in a full stop, none of the bare phrases that say only that something was not settled, and
/// no instruction to the modder to scan or run anything.</summary>
public static class AccessWording
{
    /// <summary>Phrases that fail alone (plan 11.1); a visible sentence never contains them.</summary>
    public static readonly IReadOnlyList<string> BarePhrases = ["not assessed", "has not been measured", "not tested", "unknown", "cannot tell"];

    static readonly Regex Instruction = new(
        @"\b(re-?scan\w*|re-?run\w*|scan (again|both|this cell|it|each)|run (again|it|skywright)|please|try (again|to|scanning|running))\b|(^|[.;:]\s+|,\s*then\s+)(scan|run|check|open|load|review|try)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The first fault of a visible sentence, or null.</summary>
    public static string? Problem(AccessSentence s)
    {
        if (string.IsNullOrWhiteSpace(s.Established)) return "the sentence says nothing about what was established";
        if (string.IsNullOrWhiteSpace(s.StillOpen)) return "the sentence says nothing about what is still open";
        foreach (var part in new[] { s.Established, s.StillOpen })
        {
            if (!part.TrimEnd().EndsWith('.')) return $"the part \"{part}\" does not end with a full stop";
            if (BarePhrases.FirstOrDefault(p => part.Contains(p, StringComparison.OrdinalIgnoreCase)) is { } bare) return $"the part \"{part}\" says \"{bare}\"";
            if (Instruction.Match(part) is { Success: true } m) return $"the part \"{part}\" tells the modder to act (\"{m.Value.Trim()}\")";
        }
        return null;
    }
}

/// <summary>How open one side of a seat is, measured round the seat's own shape.</summary>
public enum SeatSideOpening { Open, Narrowed, Closed }

/// <summary>The enclosure part of the seat decision of plan 11.6 and 11.7, as the lab measured it: the entry flags do not
/// decide it, the four physical sides do. It needs an observation of each of the four sides (front, back, left, right), the
/// sides the seat's markers do not allow included, and refuses anything else. Every side closed is a loss (the lab's
/// enclosure). A side physically open only removes the claim of total enclosure (<see cref="Verdict.NotEnclosed"/>): it proves
/// no way to that side, no prompt for the player and no sit, so it never earns a step, an accessible verdict or a use that
/// works again; those come from the remaining steps passing in their own right. A narrowed side and none open is
/// <see cref="Verdict.InBetween"/> (<see cref="NotAssessedCode.LastStretchUnmeasured"/>).</summary>
public static class AccessSeatSides
{
    public enum Verdict { NotEnclosed, Lost, InBetween }

    /// <summary>The four physical sides of a seat, by the word a sentence uses for each.</summary>
    public static readonly IReadOnlyList<string> Sides = ["front", "back", "left", "right"];

    public static Verdict Of(IReadOnlyDictionary<string, SeatSideOpening> sides)
    {
        ArgumentNullException.ThrowIfNull(sides);
        if (sides.Keys.FirstOrDefault(k => !Sides.Contains(k)) is { } odd)
            throw new ArgumentException($"A seat has no side called \"{odd}\"; its sides are front, back, left and right.");
        var missing = Sides.Where(k => !sides.ContainsKey(k)).ToList();
        if (missing.Count > 0)
            throw new ArgumentException($"An enclosure is declared only from an observation of all four sides of a seat, and its {Join(missing)} {(missing.Count == 1 ? "was" : "were")} not observed.");
        if (sides.Values.Any(v => !Enum.IsDefined(v))) throw new ArgumentException("A seat side has an opening that does not exist.");
        return sides.Values.Any(v => v == SeatSideOpening.Open) ? Verdict.NotEnclosed
             : sides.Values.All(v => v == SeatSideOpening.Closed) ? Verdict.Lost : Verdict.InBetween;
    }

    static string Join(IReadOnlyList<string> words) => words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " and " + words[^1];
}

/// <summary>The other sentences a modder reads about access results, each in the two parts of plan 11.1 (what this scan
/// established, then what is open or what the lab saw), made only here.</summary>
public static class AccessSentences
{
    /// <summary>Why it is not known whether an invisible box stops an NPC, said after a sentence that has named the box.</summary>
    public static string BoxUnknown(AccessUnsettledBox b) => b.Why switch
    {
        AccessBoxUnknown.BaseNotFound => "Its base object is in no plugin of this load order, and n",
        AccessBoxUnknown.BaseDeleted => "The record of its base object is deleted, and n",
        AccessBoxUnknown.BaseHasModel => "Its base object has a model as well, and n",
        AccessBoxUnknown.BaseModelUnread => "The model its base object names could not be read, and n",
        AccessBoxUnknown.Shape => b.Word == "sphere" ? "N" : "Only the box round this shape is known here, and n",
        AccessBoxUnknown.LayerUnread => $"No plugin of this load order explains its collision layer (number {b.LayerIndex?.ToString(CultureInfo.InvariantCulture)}), and n",
        AccessBoxUnknown.Scale => $"It is placed at {b.Scale.ToString("0.##", CultureInfo.InvariantCulture)} times its size, and n",
        _ => $"It is {(b.Layer is { } l ? $"on the collision layer {l}" : "on no collision layer")}, and n",
    } + "othing measured shows whether it stops NPCs or carries them";

    /// <summary>The pace an NPC access result speaks for, said once per result (plan 13.111 ruling 4).</summary>
    public const string NpcPace = "These results are for NPCs at a walk; nothing is said here for an NPC that runs.";
    /// <summary>Whom head room was asked for where a faction owns the object, said once per result.</summary>
    public const string FactionMembers = "For an object a faction owns, head room was checked against the faction members the plugins name, including any NPC a quest can add; a script or a distribution file (such as SPID's) can add others, which SkyWright does not read.";

    /// <summary>Beside a loss measured for the room's own NPCs: whose members the use could not be judged for, and what keeps them from being known.</summary>
    public static string OwnersNotAllKnown(string target, string faction, string gap) => $"{target} belongs to {faction}, and {gap}.";

    /// <summary>Beside a result for an object the player owns: the player is no NPC, and nothing is measured for the player here. <paramref name="headRoom"/>: the result says what room was measured over a way.</summary>
    public static AccessSentence PlayerOwns(string target, bool headRoom) => new($"The player owns {target}.",
        headRoom ? "This check judges NPCs only; head room was checked for the tallest playable adult of default height." : "This check judges NPCs only.");

    /// <summary>What is said beside an outcome for something this check starts from no NPC for: whom the records send there, as far as they were read. No way was measured for a person among them, whatever the outcome is.</summary>
    public static string WhomTheRecordsSend(AccessObjectUsers? users, string target)
    {
        if (users is { Kind: AccessUsersKind.NotNamed }) return NoNpcTied(target).Text;
        if (users is { Kind: AccessUsersKind.People, People: var people })
            return people.Select(p => p.Actor).Distinct(StringComparer.Ordinal).Count() is var n && n <= 1
                ? $"The records identify a person as a user of {target}, and no way to it was checked for that person."
                : $"The records identify {n.ToString(System.Globalization.CultureInfo.InvariantCulture)} people as users of {target}, and no way to it was checked for any of them.";
        return $"Whether a person comes to {target} is not known: " + (users is { NotRead: { Count: > 0 } gaps } ? $"for it, or a marker that leads to it, {string.Join("; ", gaps.Select(Gap))}." : "whom the records send there was not read.");
        static string Gap(AccessUsersGap g) => g switch
        {
            AccessUsersGap.NamedOtherwise => "another record names it in a way that was not followed to an NPC, such as a quest, a condition or a script",
            AccessUsersGap.LinkNotTargeted => "an actor is linked to it, and none of that actor's packages goes to that link",
            AccessUsersGap.LinkFromObject => "another object is linked to it, and what that link is for was not read",
            AccessUsersGap.HolderNotKnown => "a package leads to it, and which actors have that package is not known",
            AccessUsersGap.KindNotRead => "someone who owns it or is sent there could not be told to be a person, an animal or a monster",
            AccessUsersGap.FactionOwner => "a faction owns it, and which of its members come there is not said",
            _ => "it has an owner of its own",
        };
    }

    /// <summary>Beside a clear way: the users by the records who start in the object's own room and did not get there, one sentence for each way they fell short. A starting point that a levelled list may fill is no certain NPC; that no way was found is no
    /// claim that one is blocked, and a way that only the pass which resolves every unknown in favour of access found is said as that. A starting point is named by its reference.</summary>
    public static IEnumerable<string> UsersNotReaching(IReadOnlyList<AccessUserNotReaching> them, string target) =>
        them.GroupBy(p => (Listed: p.Fill == AccessStartFill.LevelledList, How: p.Gap switch
            {
                AccessStartGap.NoPlace => $"no usable starting point was found there, so no way to {target} was measured from it",
                AccessStartGap.NoPlaceForSure => $"the check found a usable starting point there only when it treated uncertain places as open, so no way to {target} was confirmed from it",
                AccessStartGap.NoWayFound => $"no way to {target} was found from there",
                AccessStartGap.NotAtTheObject => $"the way found from there ends near {target}, with the last step not confirmed",
                AccessStartGap.InOneDoorPosition => $"the check found a way to {target} from there with the doors in one position, but could not confirm one for every position the doors might be in after loading",
                AccessStartGap.HangsOnDoor => $"the check could not confirm a way to {target} from there for every position the doors might be in after loading",
                _ => $"the check found a way to {target} from there only when it treated uncertain passages as open",
            })).Select(g =>
        {
            int n = g.Count(); var names = g.Select(p => p.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(); string many = n.ToString(System.Globalization.CultureInfo.InvariantCulture); bool named = names.Count == n && n <= 3;
            string where = string.Join(" and ", g.Select(p => AccessNames.Reference(p.Actor) ?? p.Actor).Order(StringComparer.Ordinal));
            string who = g.Key.Listed ? $"The records send whoever a levelled list may place at {where} in this room to {target}, and"
                : n == 1 ? $"The records identify {names[0]} as a user of {target}. {names[0]} starts in this room, and"
                : $"The records identify {(named ? $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}" : $"{many} NPCs who start in this room")} as users of {target}. {(named ? "They start in this room, and" : "For each of them,")}";
            return $"{who} {g.Key.How}.";
        });

    /// <summary>What is said beside an outcome for something whose users were read and are none.</summary>
    public static AccessSentence NoNpcTied(string target) => new(
        $"No NPC is tied to {target} in the records read.",
        $"Whether any NPC comes to {target} is not known, because no record of this load order says who does.");

    /// <summary>What the lab saw at its one front-only chair with a box in front (layout F, games useF1 and useF2b), stated
    /// once for every sentence that cites it: the lab's own box, not a fixture's.</summary>
    public const string LabFrontBox =
        "at the one chair tested in the lab, which allows entry from the front only, with a 100 by 34 unit box in front of it " +
        "the player was offered no use from in front, aimed from the west side and sat down, and the NPC began its entry about 104 units in front " +
        "and moved through the box as it sat down";

    /// <summary>What the lab saw at the same chair shape allowing both side entries, with the same box (layout S, games useS1
    /// and useS2b).</summary>
    public const string LabSideEntries =
        "with both side entries allowed and the same box, the player sat down from the west and the NPC came in from the east";

    /// <summary>What the lab saw with the chair enclosed on every side.</summary>
    public const string LabEnclosure =
        "inside a 370 by 370 unit box enclosing it the player was offered no use on four approaches and the NPC had not sat down after 30 seconds";

    /// <summary>What a result covers whose only starts are doors NPCs come in by.</summary>
    public static AccessSentence CoversFromDoors(string doors, string target) => new(
        $"This covers the walk to {target} from where NPCs come in through {doors}, and no more.",
        "Whether a certain NPC comes in there depends on that NPC's own way to the door.");

    /// <summary>A start that reaches the target with an unsettled door in one of its positions and is not proved in all of them: neither counted nor denied.</summary>
    public static AccessSentence StartsPastDoor(string starts, string target, string door, string mod, int others) => new(
        $"The check proved a way to {target} from {starts} with {door} from {mod}{(others == 0 ? "" : others == 1 ? " and 1 other door" : $" and {others} other doors")} in one position, but not in every position.",
        $"Where {(others == 0 ? "the door stands" : "these doors stand")} after a load is not settled, so that way is not counted.");

    /// <summary>Beside a clear way with a start no way was confirmed from, where the doors were judged as first taken and all in every position at once: that is not every combination, and no door is known to matter.</summary>
    public static string DoorsNotInEveryCombination(int doors, string target) => doors == 1
        ? $"The check read 1 door whose position after loading is not settled. It tested it in one position, and in a layout with every position occupied at once. Another position might allow a route to {target} from the starting points not shown to reach it."
        : $"The check read {doors} doors whose position after loading is not settled. It tested them in one position each, and in a layout with every position occupied at once. Other combinations might allow a route to {target} from the starting points not shown to reach it.";

    /// <summary>For a loss whose repairs are not the same in every position of an unsettled door: a repair that one position alone gave is not listed.</summary>
    public static AccessSentence RepairPastDoor(string door, string mod, int others) => new(
        $"Which changes would open the way depends on {door} from {mod}{(others == 0 ? "" : others == 1 ? " and 1 other door" : $" and {others} other doors")}: a change found to open it with {(others == 0 ? "the door" : "them")} in one position was not found to open it in every position.",
        $"Where {(others == 0 ? "the door stands" : "these doors stand")} after a load is not settled, so that change is not listed as a repair.");

    public static string ListHoldsNoNpc(string list, string target) => AccessPossibleNpcs.HoldsNoNpc(list, target);

    /// <summary>What a result for the NPCs in a room leaves out: an NPC a record ties to the target who starts elsewhere. Where the same action on the target has a row for that NPC, the row is named, with why it is
    /// not assessed where it is not; else whose walk was not followed, or that no placement of the NPC was read. <paramref name="room"/>: for the one NPC that owns the target, whether the head room asked for takes that NPC's height into
    /// account; null where the NPC asks for no room here, so that the result says nothing about that NPC at all. <paramref name="atLoad"/>: what the records say of the NPC when the room loads; only one they show there starts there, and of any other the line says where the plugins place it.
    /// <paramref name="outdoors"/>: the plugins place the NPC outdoors, for which no answer about the room's load is read.</summary>
    public static AccessSentence DoesNotCover(string name, string target, string? startsIn, bool owner, string? namedBy, IReadOnlyList<(string? Package, AccessOutcome Outcome)> own, AccessNamedElsewhere? walked = null, bool? room = null, AccessAtLoad? atLoad = null, bool outdoors = false)
    {
        string tie = owner && namedBy is not null ? $"owns {target} and is named for it by {namedBy}" : owner ? $"owns {target}" : $"is named for {target}{(namedBy is null ? "" : $" by {namedBy}")}";
        string starts = $"{name} {tie}{(startsIn is null ? $"; no placement of {name} was read." : $" and {(outdoors ? "is placed outdoors" : $"{(atLoad == AccessAtLoad.On ? "starts" : "is placed")} in {startsIn}")}.")}";
        // every row of that NPC is reported: one through each package, and one of them may be assessed where another is not, or was not measured because the mods change when the target is there
        string One(AccessOutcome o) => o is { Kind: AccessOutcomeKind.NotAssessed, Reason: not null } ? $"is not assessed there: {o.Reason.Sentence}"
            : o.Kind == AccessOutcomeKind.StateChanged ? AccessStanding.TargetChanged(name, target) : "is assessed there.";
        return own.Count == 1 ? new(starts, $"{name} has a row of its own; it {One(own[0].Outcome)}")
            : own.Count > 1 ? new(starts, $"{name} has {own.Count} rows of its own. {string.Join(" ", own.Select(r => $"Through {r.Package ?? "no package"} it {One(r.Outcome)}"))}")
            : walked?.Outcome is { } o ? new(starts, (namedBy is null ? $"No package or quest alias read in this scan sends {name} there for this action. " : "")
                + (walked.HasAWay ? $"The way from there is clear for {name}; that {name} takes it is not said." : o == AccessOutcomeKind.StateChanged ? $"The way from there {AccessStanding.TargetChanged(name, target)}" : o == AccessOutcomeKind.NotAssessed ? $"The way from there is not assessed: {walked.WhyNot}" : $"The way from there was measured and is blocked for {name}."))
            : new(starts, (startsIn is null ? $"This result says nothing about {(room is null ? "" : "a walk of ")}{name}" : $"The walk of {name} from there was not followed, so this result says nothing about {(room is null ? name : "that walk")}")
                + (room == true ? $"; the head room it asks for takes the height of {name} into account." : "."));
    }

    /// <summary>The note of plan 11.7 on a use whose remaining steps pass in their own right: an object stands in front of the
    /// seat and a side is physically open. It names the open space and claims nothing else: no way to that side, no prompt and
    /// no sit. A use whose only support is this open space is not accessible; it carries
    /// <see cref="NotAssessedCode.SeatOpenSideUnmeasured"/> instead.</summary>
    public static AccessSentence SeatFrontBlockedSideOpen(string obj, string target, string side) => new(
        $"{obj} stands in front of {target}; the space on its {side} is still open.",
        $"That open space shows only that the seat is not enclosed, not which side a sitter uses: {LabFrontBox}; {LabSideEntries}.");

    /// <summary>The same note where only the bounds of an object whose model could not be read lie across the front: they say where it may be, and
    /// nothing of an object standing there.</summary>
    public static AccessSentence SeatFrontUnreadSideOpen(string obj, string target, string side) => new(
        $"The model of {obj} could not be read; its bounds lie across the front of {target}. The space on its {side} is still open.",
        $"That open space shows only that the seat is not enclosed, not which side a sitter uses: {LabFrontBox}; {LabSideEntries}.");

    /// <summary>Plan 11.6 as measured: every side of the seat physically enclosed, whatever its entry flags say. A loss, with
    /// the one layout the lab measured.</summary>
    public static AccessSentence SeatEverySideClosed(string target, string closedBy) => new(
        $"{target} is enclosed on every side by {closedBy}.",
        "At the one chair tested in the lab, enclosed by a 370 by 370 unit box, four approaches gave the player no prompt and the NPC had not sat down after 30 seconds.");

    /// <summary>Plan 10R.6: a proved "needed" for a plugin change in a world where a mesh file that differs between the two
    /// load orders could not be put back to the previous arm's file. The unit is needed among plugin changes only; what is open
    /// is whether it would still be needed with the earlier file. Refuses a mesh file as the needed unit and anything but mesh
    /// files as the ones kept.</summary>
    public static AccessSentence NeededAmongPluginChanges(RepairUnit unit, IReadOnlyList<RepairUnit> meshesKept)
    {
        if (unit.Kind == RepairUnitKind.MeshFile) throw new ArgumentException("needed among plugin changes is said of a plugin change, not of a mesh file");
        if (meshesKept.Count == 0) throw new ArgumentException("needed among plugin changes needs the mesh files that could not be put back");
        if (meshesKept.Any(m => m.Kind != RepairUnitKind.MeshFile)) throw new ArgumentException("only mesh files are kept in a needed-among-plugin-changes world");
        string name = unit.Label ?? throw new ArgumentException("needed among plugin changes names the plugin change by its label");
        bool one = meshesKept.Count == 1;
        var labels = meshesKept.Select(m => m.Label).ToList();
        string files = one ? labels[0] : string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1];
        return new(
            $"{name} is needed among plugin changes: with every other plugin change undone and this one kept, the use stays out of reach.",
            $"{files} {(one ? "differs" : "differ")} between the two load orders and could not be put back to the earlier {(one ? "file" : "files")}, " +
            $"so whether {name} is still needed with the earlier {(one ? "file" : "files")} depends on {(one ? "that file's" : "those files'")} shape.");
    }

    /// <summary>Plan 2.10: an older saved result of another kind, reopened beside the access checks.</summary>
    public static readonly AccessSentence OlderDistanceOnly = new(
        "This result was saved by a check that measured distances between objects only.",
        "Whether those objects keep a player or an NPC from a use depends on the access checks, which this saved result does not hold.");
}
