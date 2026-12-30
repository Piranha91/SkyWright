using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHAT AN ACTOR IS TO THE ACCESS SCENE: its body kind, its sex, the units of its height and the playable adults' default heights.
// The scene, the populations and the load-order reader use these; no check's rules are here.

/// <summary>An NPC's body kind, as its race and record give it.</summary>
public enum AccessNpcBodyKind { Adult, Child, Creature }

/// <summary>An NPC's sex, as its record gives it. Men and women of one race load different skeleton files.</summary>
public enum AccessNpcSex { Male, Female }

/// <summary>The size of a standing actor in game units.</summary>
public static class AccessActorUnits
{
    /// <summary>An actor's standing height is this many units times its race's height, its own height setting and its placed scale.</summary>
    public const float Standing = 128;
}

/// <summary>A default height of a playable adult race: the race, its sex, and the plugin whose version of the race wins.</summary>
public sealed record AccessDefaultHeight(FormKey Race, string RaceName, AccessNpcSex Sex, float Height, string Plugin)
{
    public override string ToString() => FormattableString.Invariant($"{Race} {RaceName} {Sex} {Height:R} {Plugin}");
}

/// <summary>The least and the greatest default height of a setup's playable adults, by its winning races. Where the setup has no such race, or one of those heights is no height, <paramref name="Unread"/> says so as a clause and neither end is known.
/// A use is judged for the taller of the greatest and the tallest NPC the records tie to it.</summary>
public sealed record AccessPlayableHeights(AccessDefaultHeight? Least, AccessDefaultHeight? Greatest, string? Unread)
{
    /// <summary>The one selection of them, from each race's winning version.</summary>
    public static AccessPlayableHeights Of(IEnumerable<(FormKey Race, string? EditorId, string Plugin, bool Playable, bool Child, bool Deleted, float Male, float Female)> races)
    {
        var all = races.Where(r => r is { Playable: true, Child: false, Deleted: false }).OrderBy(r => r.Race.ToString(), StringComparer.Ordinal)
            .SelectMany(r => new[] { (AccessNpcSex.Male, r.Male), (AccessNpcSex.Female, r.Female) }.Select(x => new AccessDefaultHeight(r.Race, r.EditorId ?? r.Race.ToString(), x.Item1, x.Item2, r.Plugin))).ToList();
        if (all.Count == 0) return new(null, null, "the load order has no playable adult race");
        if (all.FirstOrDefault(x => !(x.Height > 0 && float.IsFinite(x.Height))) is { } bad) return new(null, null, $"the default height of the playable race {bad.RaceName} from {bad.Plugin} could not be read");
        return new(all.MinBy(x => x.Height), all.MaxBy(x => x.Height), null);
    }

    /// <summary>All of it as one line, for the key of a saved room.</summary>
    public string Key => Unread is { } u ? $"not read: {u}" : $"least {Least}; greatest {Greatest}";
}
