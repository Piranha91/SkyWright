using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// The sentences and saved parts of the reason a door position gives a use that is not assessed. The door geometry is in AccessDoorPose.cs.

/// <summary>The words of a reason that says why the position of a door that starts open is not settled. The parts <see cref="Stands"/> and <see cref="Detail"/> choose them and are saved with the reason.</summary>
public static partial class AccessDoorPoseWords
{
    static readonly string[] WithDetail = [Script, Several, Scale, Open, Stored, Wherever];
    static readonly string[] All = [NoSize, Pair, Still, Script, Locked, Several, Ends, Scale, Parent, Activator, Open, Stored, Wherever];

    const string Opens = "{object} from {mod}, a door in {place}, starts open by its record";
    const string Unknown = " is not known, so whether {target} can be used is not known either.";

    /// <summary>Whether a reason only limits what stands before it to the position it was found in, or says that no position changes it.</summary>
    public static bool IsLimit(NotAssessedReason r) => r.Code == NotAssessedCode.NpcDoorPositionOpen && r.Parts.GetValueOrDefault(Stands) is Open or Stored or Wherever;

    /// <summary>Whether an outcome has such a limit as no scan saves it: as the reason itself, or more than one of them.</summary>
    internal static bool LimitMisplaced(AccessOutcome o) => o.Reason is { } r && IsLimit(r) || o.AlsoWithheldBy.Count(w => IsLimit(w.Reason)) > 1;

    /// <summary>The parts of such a limit: whether what is said holds wherever the doors stand, and each door, the one named first, with whether it was judged where its model stores it.</summary>
    internal static (string, string)[] Limit(bool wherever, IReadOnlyList<(FormKey Door, bool Stored)> doors) =>
        [(Stands, wherever ? Wherever : doors[0].Stored ? Stored : Open), (Detail, string.Join('|', doors.Select(d => (d.Stored ? "stored " : "open ") + d.Door)))];

    // the two words exactly; a plugin's name in any case, as in every other saved key
    static readonly System.Text.RegularExpressions.Regex Stood = new(@"^(open|stored) ((?i:[0-9A-F]{6}:[^:|]+\.es[pml]))$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The doors of a saved list and how each stood, or null for a list no scan writes: the one reader of what <see cref="Limit"/> writes.</summary>
    static IReadOnlyList<(string Door, bool Stored)>? Doors(string? list)
    {
        var each = (list ?? "").Split('|').Select(x => Stood.Match(x)).ToList();
        if (!each.All(m => m.Success)) return null;
        var doors = each.Select(m => (m.Groups[2].Value, m.Groups[1].Value == "stored")).ToList();
        return doors.Select(d => d.Item1).Distinct(StringComparer.OrdinalIgnoreCase).Count() == doors.Count ? doors : null;
    }

    /// <summary>The door positions the reasons of a use that is not assessed were found in, where that is all they hold for; null for any other use.</summary>
    public static NotAssessedReason? FoundIn(AccessOutcome o) =>
        o.Kind == AccessOutcomeKind.NotAssessed ? o.AlsoWithheldBy.Select(w => w.Reason).FirstOrDefault(r => IsLimit(r) && r.Parts[Stands] != Wherever) : null;

    /// <summary>Why a use is not assessed, with the door positions it was found in (<see cref="FoundIn"/>); null for any other use.</summary>
    public static string? WhyNot(AccessOutcome o) => o is { Kind: AccessOutcomeKind.NotAssessed, Reason: { } why } ? why.Sentence + (FoundIn(o) is { } limit ? " " + limit.Sentence : "") : null;

    /// <summary>What is wrong with these parts, or null.</summary>
    internal static string? Damage(NotAssessedCode code, IReadOnlyDictionary<string, string> parts)
    {
        if (code != NotAssessedCode.NpcDoorPositionOpen) return null;
        parts.TryGetValue(Detail, out var d);
        if (!parts.TryGetValue(Stands, out var why)) return d is null ? null : $"{Detail} is '{d}' with no {Stands}";
        if (!All.Contains(why)) return $"{Stands} is '{why}'";
        if (d is not null != WithDetail.Contains(why)) return $"{Detail} is '{d}' with {why}";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return why is Open or Stored or Wherever && !(Doors(d) is { } doors && (why == Wherever || doors[0].Stored == (why == Stored)))
               || why == Several && !(int.TryParse(d, System.Globalization.NumberStyles.None, inv, out int n) && n > 1 && n.ToString(inv) == d)
               || why == Scale && !(float.TryParse(d, System.Globalization.NumberStyles.Float, inv, out float s) && IsScaled(s) && Number(s) == d) || d is not null && string.IsNullOrWhiteSpace(d) ? $"{Detail} is '{d}' with {why}" : null;
    }

    internal static (string Why, string? Detail)? Take(NotAssessedCode code, IDictionary<string, string> parts)
    {
        if (code != NotAssessedCode.NpcDoorPositionOpen) return null;
        if (Damage(code, new Dictionary<string, string>(parts)) is { } bad) throw new ArgumentException($"the not-assessed reason {code} was given what no check writes: {bad}");
        return parts.Remove(Stands, out var why) ? (why, parts.Remove(Detail, out var d) ? d : null) : null;
    }

    /// <summary>In which position the check had each door, the named one first: "the open position at the start of the closing animation for {object} and 2 other doors, and the position stored in the model for 1 other".</summary>
    static string Used(IReadOnlyList<(string Door, bool Stored)> doors)
    {
        static string At(bool stored) => stored ? "the position stored in the model" : "the open position at the start of the closing animation";
        bool first = doors[0].Stored; var other = doors.Where(d => d.Stored != first).ToList();
        return At(first) + " for {object}" + And(doors.Count - 1 - other.Count) + (other.Count == 0 ? "" : $", and {At(!first)} for {(other.Count == 1 ? "1 other" : $"{other.Count} others")}");
    }
    static string Others(int n) => n == 1 ? "1 other door" : $"{n} other doors";
    static string And(int n) => n == 0 ? "" : " and " + Others(n);

    internal static (string Established, string StillOpen) Words(string why, string? detail)
    {
        const string both = " The check of {target} comes out differently for the positions the door may stand in.";
        var doors = why is Open or Stored or Wherever ? Doors(detail)! : []; string stand = doors.Count == 1 ? "The door" : "They";
        return why switch
        {
            Ends => (Opens + ". Its model's Open animation ends in another position than its Close animation begins in, and the check of {target} comes out differently for the two.", "In which of the two the door stands after a load" + Unknown),
            Scale => (Opens + $" and is placed at scale {detail}." + both, "Whether a door at that scale stands open after a load, as one at scale 1 does," + Unknown),
            Parent => (Opens + ", and another object switches it on and off." + both, "Whether such a door stands open after a load" + Unknown),
            Activator => (Opens + ", and another object opens and closes it." + both, "Whether it is open when an NPC comes to it" + Unknown),
            Script => (Opens + $" and has a script on it ({detail}).", "Whether the script moves the door" + Unknown),
            Locked => (Opens + " and has a lock.", "Whether a door with a lock stands open after a load" + Unknown),
            NoSize => (Opens + ", but the scale in its record is not a number above zero.", "Where the door stands after a load" + Unknown),
            Pair => (Opens + ", but its model does not have the one Open and one Close animation that give a door's open position.", "Where the door stands after a load" + Unknown),
            Still => (Opens + ", but in its model the solid parts are not attached to the parts that move.", "Whether the door's collision opens with it" + Unknown),
            Open or Stored => ("The check used " + Used(doors) + ".", stand + " may stand differently after loading, which could change the route."),
            Wherever => ("This holds wherever {object}" + And(doors.Count - 1) + (doors.Count == 1 ? " stands" : " stand") + " after loading.", "The way there was not checked in every position."),
            Several => (Opens + $". It is one of {detail} doors whose position after a load is not settled, counted in the rooms read for this use, not only on the way. The check did not find a way to {{target}} that is clear in every combination of them.", "How these doors stand together" + Unknown),
            _ => (Opens + ", but its open position could not be read from its model.", "Where the door stands after a load" + Unknown),
        };
    }
}
