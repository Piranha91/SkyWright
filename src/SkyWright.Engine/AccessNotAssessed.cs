using System.Text.RegularExpressions;

namespace SkyWright.Engine;

// NOT-ASSESSED REASONS of the access checks (plan 2.7): a fixed list of codes, each with one sentence template in the
// modder's words that names the thing. The code is for counting only; the sentence is what a modder reads. A sentence is
// written from its code and named parts and is never parsed back: readers keep the code and the parts as fields.

/// <summary>Every reason a use can be left not assessed. Adding a reason means adding its template to
/// <see cref="NotAssessedReason.Templates"/>; the contract tests fail on a code without one.</summary>
public enum NotAssessedCode
{
    ShapeUnread,
    ShapeUnboundedInCell,
    SearchLimit,
    NpcGapUnmeasured,
    RemovedLinkOnly,
    NpcWallUnmeasured,
    NpcNarrowingUnmeasured,
    NpcNarrowWalkingGroundUnmeasured,
    NpcSeatUseUnmeasured,
    EntryBandUnmeasured,
    LastStretchUnmeasured,
    NavcutUnresolved,
    ClosedDoorOnNpcRoute,
    ReservationUnmeasured,
    PlayerStepUnmeasured,
    PlayerBodyUnmeasured,
    PlayerGapWalkUnmeasured,
    SlopeUnmeasured,
    JumpLimitsUnmeasured,
    DropUnmeasured,
    PickLengthUnmeasured,
    PickLineStopUnmeasured,
    SmallerOpeningsUnresolved,
    LayerUnmeasured,
    LandingUnmeasured,
    SetupNotIdentified,
    ClimbingModNotCalibrated,
    NoProvenRoot,
    EntranceUnresolved,
    DoorFollowDepth,
    OriginNotFollowed,
    NavmeshBorderMismatch,
    UndoNotPerformed,
    BaselineNotMeasured,
    OutdoorTarget,
    EntrySideSenseUnmeasured,
    NotImplemented,
}

/// <summary>One not-assessed reason: its code and the named parts its template needs. <see cref="Sentence"/> is the only
/// place the words are made.</summary>
public sealed record NotAssessedReason
{
    public NotAssessedCode Code { get; }
    public IReadOnlyDictionary<string, string> Parts { get; }

    NotAssessedReason(NotAssessedCode code, IReadOnlyDictionary<string, string> parts) { Code = code; Parts = parts; }

    /// <summary>Make a reason. Each placeholder of the code's template must be given exactly, and nothing else.</summary>
    public static NotAssessedReason Of(NotAssessedCode code, params (string Name, string Value)[] parts)
    {
        var dict = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (n, v) in parts)
        {
            if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException($"the not-assessed reason {code} was given an empty {n}");
            if (!dict.TryAdd(n, v)) throw new ArgumentException($"the not-assessed reason {code} was given {n} twice");
        }
        var want = Placeholders(code);
        if (!want.SetEquals(dict.Keys))
            throw new ArgumentException($"the not-assessed reason {code} needs {string.Join(", ", want.Order())}, and was given {string.Join(", ", dict.Keys)}");
        return new NotAssessedReason(code, dict);
    }

    /// <summary>The sentence a modder reads.</summary>
    public string Sentence => Placeholder.Replace(Templates[Code], m => Parts[m.Groups[1].Value]);

    public bool Equals(NotAssessedReason? other) => other is not null && other.Code == Code && other.Parts.Count == Parts.Count
                                                    && Parts.All(p => other.Parts.TryGetValue(p.Key, out var v) && v == p.Value);
    public override int GetHashCode() => HashCode.Combine(Code, Sentence);
    public override string ToString() => $"{Code}: {Sentence}";

    static readonly Regex Placeholder = new(@"\{([a-z]+)\}", RegexOptions.CultureInvariant);

    public static HashSet<string> Placeholders(NotAssessedCode code) =>
        Placeholder.Matches(Templates[code]).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>The template of every code. Placeholders: {object} a placed object's name, {target} the target's name,
    /// {place} a room or area, {mod} a mod or plugin, {height}, {width}, {distance} in units, {limit} a search limit in
    /// words, {layer} a collision layer's name, {actor} an NPC's name, {unit} a record a modder can change, {why} a clause.</summary>
    public static readonly IReadOnlyDictionary<NotAssessedCode, string> Templates = new Dictionary<NotAssessedCode, string>
    {
        [NotAssessedCode.ShapeUnread] = "The shape of {object} could not be read, and the only way to {target} passes it.",
        [NotAssessedCode.ShapeUnboundedInCell] = "The shape of {object} could not be read and its size is unknown, so no loss in {place} is assessed.",
        [NotAssessedCode.SearchLimit] = "The search stopped after {limit}; scan this cell alone to finish it.",
        [NotAssessedCode.NpcGapUnmeasured] = "Whether NPCs cross a gap in their walking ground on an intact floor has not been measured.",
        [NotAssessedCode.RemovedLinkOnly] = "Only a stored link between two pieces of walking ground that still touch was removed, and a removed link alone did not stop a walker in the game.",
        [NotAssessedCode.NpcWallUnmeasured] = "Whether NPCs find a way round {object} standing on their walking ground has not been measured.",
        [NotAssessedCode.NpcNarrowingUnmeasured] = "Whether NPCs get past {object} through the {width}-unit gap beside it has not been measured.",
        [NotAssessedCode.NpcNarrowWalkingGroundUnmeasured] = "Whether NPCs follow a strip of walking ground only {width} units wide on an intact floor has not been measured.",
        [NotAssessedCode.NpcSeatUseUnmeasured] = "Whether NPCs sit on {target} at all has not been measured for this kind of seat.",
        [NotAssessedCode.EntryBandUnmeasured] = "Whether an NPC uses a seat this far from its walking ground has not been measured.",
        [NotAssessedCode.LastStretchUnmeasured] = "Whether {object} in front of {target} stops someone sitting down has not been measured.",
        [NotAssessedCode.NavcutUnresolved] = "Whether the navcut box {object} turns NPCs away or only blocks them with its body has not been measured.",
        [NotAssessedCode.ClosedDoorOnNpcRoute] = "Whether NPCs open the closed door {object} on their way to {target} has not been measured.",
        [NotAssessedCode.ReservationUnmeasured] = "Whether {target}, claimed by {actor} who can no longer reach it, stays closed to the player has not been measured.",
        [NotAssessedCode.PlayerStepUnmeasured] = "Whether the player can step up the {height}-unit ledge by {object} has not been measured.",
        [NotAssessedCode.PlayerBodyUnmeasured] = "Whether the player fits through the {width}-unit gap by {object} has not been measured.",
        [NotAssessedCode.PlayerGapWalkUnmeasured] = "Whether the player can walk across the {width}-unit gap in the floor of {place} has not been measured, and the space above it leaves no room to jump.",
        [NotAssessedCode.SlopeUnmeasured] = "Whether the player can walk up the slope of {object} has not been measured.",
        [NotAssessedCode.JumpLimitsUnmeasured] = "Whether the player can jump from {place} towards {target} has not been measured.",
        [NotAssessedCode.DropUnmeasured] = "Whether the player can drop {height} units by {object} without harm has not been measured.",
        [NotAssessedCode.PickLengthUnmeasured] = "Whether the player can use {target} from {distance} units away has not been measured.",
        [NotAssessedCode.PickLineStopUnmeasured] = "Whether {object} stops the player aiming at {target} has not been measured.",
        [NotAssessedCode.SmallerOpeningsUnresolved] = "Every straight line from where the player can stand to {target} passes openings narrower than {width} units, which this check does not resolve.",
        [NotAssessedCode.LayerUnmeasured] = "What {object} on the collision layer {layer} stops has not been measured.",
        [NotAssessedCode.LandingUnmeasured] = "Where the load door {object} puts the player has not been measured, because more than one floor lies near its arrival point.",
        [NotAssessedCode.SetupNotIdentified] = "Which jump mod this load order uses could not be identified, so ways in that need a jump are not assessed.",
        [NotAssessedCode.ClimbingModNotCalibrated] = "Player routes by climbing or vaulting are not assessed with {mod}.",
        [NotAssessedCode.NoProvenRoot] = "No way into {place} could be proved from outside, so whether the player gets there is not assessed.",
        [NotAssessedCode.EntranceUnresolved] = "Where the door {object} leads could not be worked out.",
        [NotAssessedCode.DoorFollowDepth] = "The way into {place} passes more than {limit}, the most this check follows.",
        [NotAssessedCode.OriginNotFollowed] = "Where {actor} starts could not be followed to {target}.",
        [NotAssessedCode.NavmeshBorderMismatch] = "The walking ground of {mod} does not meet the walking ground beside it, so the way across that border is not assessed.",
        [NotAssessedCode.UndoNotPerformed] = "Could not test undoing {unit}: {why}.",
        [NotAssessedCode.BaselineNotMeasured] = "The setup with {mod} on its own could not be measured: {why}.",
        [NotAssessedCode.EntrySideSenseUnmeasured] = "Which side of {target} each of its entry flags names has not been measured.",
        [NotAssessedCode.OutdoorTarget] = "Objects outdoors are not assessed by this check, except the outside approach of load doors.",
        [NotAssessedCode.NotImplemented] = "This part of the access check is not built in this version of SkyWright.",
    };
}

/// <summary>THE ORDER OF NOT-ASSESSED REASONS when several withhold one verdict, stated once (Codex's S0 review item 4, the S0
/// gate's item 5). The outcome's reason is the one at the earliest step where the verdict stops (in the class's step order);
/// at the same step, a reason that names a specific object, place, record or actor comes before a general calibration row;
/// then <see cref="Fixed"/> decides: reasons about what could not be read or followed first, then the calibration rows, in
/// the order a use's steps meet them. Every other reason goes into <see cref="AccessOutcome.AlsoWithheldBy"/> in the same
/// order. Equal reasons are kept once.</summary>
public static class NotAssessedOrder
{
    public static readonly IReadOnlyList<NotAssessedCode> Fixed =
    [
        NotAssessedCode.ShapeUnboundedInCell, NotAssessedCode.ShapeUnread, NotAssessedCode.EntranceUnresolved, NotAssessedCode.NavmeshBorderMismatch,
        NotAssessedCode.BaselineNotMeasured, NotAssessedCode.UndoNotPerformed, NotAssessedCode.SearchLimit, NotAssessedCode.DoorFollowDepth,
        NotAssessedCode.OriginNotFollowed, NotAssessedCode.NoProvenRoot, NotAssessedCode.LandingUnmeasured, NotAssessedCode.SetupNotIdentified,
        NotAssessedCode.ClimbingModNotCalibrated, NotAssessedCode.OutdoorTarget, NotAssessedCode.LayerUnmeasured,
        NotAssessedCode.NpcGapUnmeasured, NotAssessedCode.RemovedLinkOnly, NotAssessedCode.NpcWallUnmeasured, NotAssessedCode.NpcNarrowingUnmeasured,
        NotAssessedCode.NpcNarrowWalkingGroundUnmeasured, NotAssessedCode.NavcutUnresolved, NotAssessedCode.ClosedDoorOnNpcRoute, NotAssessedCode.EntryBandUnmeasured, NotAssessedCode.EntrySideSenseUnmeasured,
        NotAssessedCode.LastStretchUnmeasured, NotAssessedCode.NpcSeatUseUnmeasured, NotAssessedCode.PlayerStepUnmeasured, NotAssessedCode.PlayerBodyUnmeasured,
        NotAssessedCode.PlayerGapWalkUnmeasured, NotAssessedCode.SlopeUnmeasured, NotAssessedCode.JumpLimitsUnmeasured, NotAssessedCode.DropUnmeasured, NotAssessedCode.PickLengthUnmeasured,
        NotAssessedCode.PickLineStopUnmeasured, NotAssessedCode.SmallerOpeningsUnresolved, NotAssessedCode.ReservationUnmeasured, NotAssessedCode.NotImplemented,
    ];

    /// <summary>Whether a reason names a specific object, place, record or actor (rather than only a general calibration row).</summary>
    public static bool NamesSpecific(NotAssessedReason r) =>
        r.Parts.ContainsKey("object") || r.Parts.ContainsKey("place") || r.Parts.ContainsKey("unit") || r.Parts.ContainsKey("actor");

    /// <summary>The reasons in the fixed order: the first is the outcome's reason, its step the outcome's step, the rest its
    /// <see cref="AccessOutcome.AlsoWithheldBy"/>.</summary>
    public static IReadOnlyList<(AccessStep Step, NotAssessedReason Reason)> Sort(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var list = new List<(AccessStep Step, NotAssessedReason Reason)>();
        foreach (var w in withheld) if (!list.Any(x => x.Reason.Equals(w.Reason))) list.Add(w);
        var steps = AccessSteps.Of(c).ToList();
        return list.OrderBy(w => steps.IndexOf(w.Step) is var i && i >= 0 ? i : throw new ArgumentException($"the step {w.Step} is not a step of a {c} use"))
                   .ThenBy(w => NamesSpecific(w.Reason) ? 0 : 1)
                   .ThenBy(w => Rank(w.Reason.Code))
                   .ThenBy(w => w.Reason.Sentence, StringComparer.Ordinal)
                   .ToList();
    }

    /// <summary>The not-assessed outcome several reasons make, in the fixed order.</summary>
    public static AccessOutcome Outcome(ActorClass c, IEnumerable<(AccessStep Step, NotAssessedReason Reason)> withheld)
    {
        var sorted = Sort(c, withheld);
        if (sorted.Count == 0) throw new ArgumentException("a not-assessed outcome needs at least one reason");
        return new AccessOutcome(AccessOutcomeKind.NotAssessed, sorted[0].Step, sorted[0].Reason) { AlsoWithheldBy = sorted.Skip(1).Select(w => w.Reason).ToList() };
    }

    static int Rank(NotAssessedCode code)
    {
        for (int i = 0; i < Fixed.Count; i++) if (Fixed[i] == code) return i;
        throw new ArgumentException($"the not-assessed code {code} has no place in the fixed order");
    }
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
