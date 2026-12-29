using System.Text.RegularExpressions;

namespace SkyWright.Engine;

/// <summary>The words of a reason that is about the place an object is used at and not about a place an NPC starts from. The check asks the same questions of both and gives the same codes; which of the two it asked of is a
/// recorded part (<see cref="NotAssessedReason.AtUsePart"/>), written by the call that asks it of a use point and by no other. Neither the code nor the step of the outcome tells the two apart.</summary>
public static partial class AccessUsePointWords
{
    /// <summary>The value of the part where the walk was shown to reach the navmesh the object is used from, and it is the room for the body there that is open.</summary>
    public const string Reached = "the use, its navmesh reached";

    const string OffOpen = "Whether an NPC uses [it|them] from there depends on how far from its navmesh the game lets an NPC go to use [it|them].";

    static readonly IReadOnlyDictionary<NotAssessedCode, Func<IReadOnlyDictionary<string, string>, (string Established, string StillOpen)>> Own =
        new Dictionary<NotAssessedCode, Func<IReadOnlyDictionary<string, string>, (string, string)>>
        {
            [NotAssessedCode.NpcStartObstructed] = p => (
                "{object} from {mod} overlaps the space checked for an NPC at {target}, in {start}" + (p[NotAssessedReason.AtUsePart] == Reached ? "; the walk reaches the navmesh there." : "."),
                "Whether an NPC can use {target} there depends on how the game brings an NPC past {object}."),
            // one approach is what was looked at: that this object alone shuts the place off is not known
            [NotAssessedCode.NpcStartShutOff] = _ => (
                "The check found no clear way between where {target} [is|are] used and the walking ground near it, in {start}. {object} from {mod} gets in the way on one approach.",
                "Whether an NPC gets to {target} depends on how the game brings an NPC to a place with no clear way onto its navmesh."),
            [NotAssessedCode.NpcStartOffWalkingGround] = p => (
                p.ContainsKey("above") ? "The navmesh nearest to where {target} [is|are] used, in {start}, lies {distance} units above that spot, in {above}, and as far below it, in {below}."
                : p.ContainsKey("distance") ? "The navmesh nearest to where {target} [is|are] used, in {start}, is {distance} units {side} that spot, in {mod}."
                : p.ContainsKey("searched") ? "There is no navmesh {searched} above or below the spot where {target} [is|are] used, in {start}."
                : "There is no navmesh near the height of the spot where {target} [is|are] used, in {start}.", OffOpen),
            [NotAssessedCode.NpcStartBetweenFloors] = _ => (
                "The spot where {target} [is|are] used, in {start}, is halfway between two floors of navmesh that lie {apart} units apart.",
                "Whether an NPC gets to {target} depends on which of the two floors the game sends it to."),
            [NotAssessedCode.NpcStartOnNarrowNavmesh] = _ => (
                "The navmesh where {target} [is|are] used, in {start}, is only {across} units across, and nothing stands over it.",
                "Whether an NPC gets to {target} there depends on how the game moves an NPC on navmesh that narrow."),
            [NotAssessedCode.NpcStartNoPlace] = _ => (
                "There is navmesh where {target} [is|are] used, in {start}, and nothing stands over it, but {why}.",
                "Whether an NPC gets to {target} there depends on how the game moves an NPC onto that navmesh from the navmesh beside it."),
        };

    /// <summary>Whether <paramref name="why"/> was asked of the place an object is used at.</summary>
    public static bool IsUsePoint(NotAssessedReason? why) => why is not null && Has(why.Code) && why.Parts.ContainsKey(NotAssessedReason.AtUsePart);

    static bool Has(NotAssessedCode code) => Own.ContainsKey(code) || NotAssessedReason.HeadRoomCodes.Contains(code);

    /// <summary>What is wrong with the part of a saved reason: a value the check does not write, or the part on a reason it does not write it on; null where it is right or not there (a start has none).
    /// Two calls write it: that of a use point, on the reasons that have words here, with either value; and that of an object in the way right where the use is entered, on <see cref="NotAssessedCode.NpcWallUnmeasured"/>, with
    /// <see cref="NotAssessedReason.AtUse"/> alone. The step is not asked: the value follows the step the use point's own walk stopped at, and the outcome that holds the reason may give another.</summary>
    internal static string? Damage(NotAssessedCode code, IReadOnlyDictionary<string, string> parts) =>
        !parts.TryGetValue(NotAssessedReason.AtUsePart, out var at) || at == NotAssessedReason.AtUse && (Has(code) || code == NotAssessedCode.NpcWallUnmeasured) || at == Reached && Has(code) ? null : $"'{at}' on {code}";

    /// <summary>Takes the part out of <paramref name="parts"/>; null where the reason is about no use point.</summary>
    internal static string? Take(NotAssessedCode code, IDictionary<string, string> parts)
    {
        if (!Has(code) || !parts.Remove(NotAssessedReason.AtUsePart, out var at)) return null;
        return at is NotAssessedReason.AtUse or Reached ? at : throw new ArgumentException($"the not-assessed reason {code} is about no place this check knows: '{at}'");
    }

    /// <summary>The words for the use point; <paramref name="own"/> are the words the same values have at a start or on a way.</summary>
    internal static (string Established, string StillOpen) Words(NotAssessedCode code, (string Established, string StillOpen) own, IReadOnlyDictionary<string, string> parts, string at)
    {
        if (Own.TryGetValue(code, out var words)) return words(new Dictionary<string, string>(parts, StringComparer.Ordinal) { [NotAssessedReason.AtUsePart] = at });
        var said = OnTheWay().Replace(own.Established, "above the navmesh where {target} [is|are] used", 1);
        return said != own.Established ? (said, own.StillOpen) : throw new ArgumentException($"the not-assessed reason {code} lies on a way or at a start, and is not about where an object is used");
    }

    [GeneratedRegex(@"above the navmesh on (\{actor\}'s|the) way to \{target\}", RegexOptions.CultureInvariant)]
    private static partial Regex OnTheWay();
}
