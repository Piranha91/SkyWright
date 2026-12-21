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
    NpcSeatUseUnmeasured,
    EntryBandUnmeasured,
    LastStretchUnmeasured,
    NavcutUnresolved,
    ClosedDoorOnNpcRoute,
    ReservationUnmeasured,
    PlayerStepUnmeasured,
    PlayerBodyUnmeasured,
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
        [NotAssessedCode.NpcSeatUseUnmeasured] = "Whether NPCs sit on {target} at all has not been measured for this kind of seat.",
        [NotAssessedCode.EntryBandUnmeasured] = "Whether an NPC uses a seat this far from its walking ground has not been measured.",
        [NotAssessedCode.LastStretchUnmeasured] = "Whether {object} in front of {target} stops someone sitting down has not been measured.",
        [NotAssessedCode.NavcutUnresolved] = "Whether the navcut box {object} turns NPCs away or only blocks them with its body has not been measured.",
        [NotAssessedCode.ClosedDoorOnNpcRoute] = "Whether NPCs open the closed door {object} on their way to {target} has not been measured.",
        [NotAssessedCode.ReservationUnmeasured] = "Whether {target}, claimed by {actor} who can no longer reach it, stays closed to the player has not been measured.",
        [NotAssessedCode.PlayerStepUnmeasured] = "Whether the player can step up the {height}-unit ledge by {object} has not been measured.",
        [NotAssessedCode.PlayerBodyUnmeasured] = "Whether the player fits through the {width}-unit gap by {object} has not been measured.",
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
        [NotAssessedCode.OutdoorTarget] = "Objects outdoors are not assessed by this check, except the outside approach of load doors.",
        [NotAssessedCode.NotImplemented] = "This part of the access check is not built in this version of SkyWright.",
    };
}
