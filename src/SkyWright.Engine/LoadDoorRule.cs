namespace SkyWright.Engine;

// Two record comparisons of a load door, each between two mods: whether the door it leads to still leads back, and whether its
// arrival point still fits where that door stands. Neither says where the game finally stands the player: a distance to
// walkable ground was tried and recorded outcomes refuted it, so no such claim is made here.

public enum DoorState { Reported, NotJudged, NoRow }

/// <summary>What the rule says about one door for one comparison: a row reported, a row not judged (with its reason), or no row
/// (with the reason it is counted under).</summary>
public sealed record DoorVerdict(DoorState State, string Reason);

/// <summary>Everything the return-link comparison reads: whether the far door leads back in each view, what it does in the load
/// order ("leads to X", "leads nowhere", "was removed"), and the cuts.</summary>
public sealed record PairFacts(bool OwnLeadsBack, bool WinLeadsBack, string WinState, bool ShippedTogether, bool AuthorHad);

/// <summary>Everything the arrival comparison reads. <paramref name="Moved"/>: how far (3D, u) the far door now stands from where
/// it stood for the plugin that set the arrival point; <paramref name="Before"/> and <paramref name="Now"/>: the arrival point's
/// distance to the far door then and now.</summary>
public sealed record ArrivalFacts(bool FarRemoved, bool SameArea, double Moved, double Before, double Now, bool TwoMods, bool AuthorHad);

/// <summary>One plugin's version of one fact of a record, in load order. <paramref name="Read"/> is false when the version could
/// not be read.</summary>
public sealed record DoorVersion<T>(int Plugin, T Value, bool Read = true);

public static class LoadDoorRule
{
    public const string Identity = "load-door/3-links-and-arrivals";
    /// <summary>A far door moved by no more than this (u, 3D) still fits its arrival point. It only leaves out small nudges.</summary>
    public const double ArrivalNudge = 64;

    // ---- reasons ----
    public const string NamesNoDoor = "its teleport names no far door";
    public const string SwitchedOff = "switched off for good (its enable parent is the player, opposite)";
    public const string FarNotPlaced = "leads to a door this load order does not place: the dangling-references check's";
    public const string ShippedTogether = "the door and the far side are the game's own files, which Bethesda ships to load together";
    public const string AuthorHadIt = "the plugin that changed the far side has the door's plugin among its masters";
    public const string LeadsBack = "the far door leads back to it";
    public const string OneWayAlone = "the far door did not lead back with its own plugin's records either";
    public const string VersionUnread = "an earlier version of one of the two doors could not be read, so which mod changed it is not known";
    public const string FarRemoved = "the far door is gone with the load order: the return link's row says so";
    public const string FarAbsentThen = "the far door was not there for the plugin that set the arrival point, so there is no earlier place to compare with";
    public const string OtherArea = "the far door was moved to another area, so its distance from the arrival point could not be measured";
    public const string ArrivalFits = "the far door stands where it did when the arrival point was set";
    public const string OneMod = "one mod, or the game's own files, set both the arrival point and where the far door stands";
    public const string ArrivalAuthorHad = "one of the two plugins has the other among its masters, so its author had both";

    /// <summary>True when a door's enable parent is the player with the opposite state (the standard "off for good" idiom).</summary>
    public static bool OffForGood(string? enableParent, bool opposite) =>
        opposite && string.Equals(enableParent, "000014:Skyrim.esm", StringComparison.OrdinalIgnoreCase);

    /// <summary>The plugin that set the value the last version carries, or null when a version needed to tell could not be read.
    /// A plugin that overrides a record repeats every field it leaves alone, so the winner of a record is often not the plugin
    /// that set a given field. The walk goes back over versions that repeat the one before them, and over a version that repeats
    /// what its own masters gave it past somebody else's change (a patch that restores one of its masters).
    /// <paramref name="settled"/>: plugins whose value the door's own mod had already moved past. Going back to one of those is
    /// the later plugin's own doing, so the walk stops at the plugin that did it.</summary>
    public static int? Author<T>(IReadOnlyList<DoorVersion<T>> versions, Func<int, int, bool> hasMaster, Func<int, bool> settled)
    {
        ArgumentOutOfRangeException.ThrowIfZero(versions.Count);
        var same = EqualityComparer<T>.Default;
        return At(versions.Count - 1);

        int? At(int at)
        {
            if (!versions[at].Read) return null;
            for (; at > 0; at--)
            {
                if (!versions[at - 1].Read) return null;
                if (!same.Equals(versions[at - 1].Value, versions[at].Value)) break;
            }
            int plugin = versions[at].Plugin;
            for (int k = at - 1; k >= 0; k--)
            {
                if (!hasMaster(plugin, versions[k].Plugin)) continue;
                if (!versions[k].Read) return null;
                if (!same.Equals(versions[k].Value, versions[at].Value)) break;
                if (At(k) is not { } from) return null;
                return settled(from) ? plugin : from;
            }
            return plugin;
        }
    }

    /// <summary>The return link: the far door no longer leads back.</summary>
    public static DoorVerdict DecidePair(PairFacts f)
    {
        if (f.WinLeadsBack) return new(DoorState.NoRow, LeadsBack);
        if (!f.OwnLeadsBack) return new(DoorState.NoRow, OneWayAlone);
        if (f.ShippedTogether) return new(DoorState.NoRow, ShippedTogether);
        if (f.AuthorHad) return new(DoorState.NoRow, AuthorHadIt);
        return new(DoorState.Reported, $"the far door {f.WinState}");
    }

    /// <summary>The arrival point: one mod set it for where the far door stood, and another mod stands that door elsewhere.
    /// Which of the two loads later does not matter: either way the two records do not fit each other.</summary>
    public static DoorVerdict DecideArrival(ArrivalFacts f)
    {
        if (f.FarRemoved) return new(DoorState.NoRow, FarRemoved);
        if (!f.TwoMods) return new(DoorState.NoRow, OneMod);
        if (f.AuthorHad) return new(DoorState.NoRow, ArrivalAuthorHad);
        if (!f.SameArea) return new(DoorState.NotJudged, OtherArea);
        if (f.Moved <= ArrivalNudge) return new(DoorState.NoRow, ArrivalFits);
        return new(DoorState.Reported, FormattableString.Invariant($"{BeforeLead}{f.Before:0.0} u from the far door and is now {f.Now:0.0} u from it"));
    }

    const string BeforeLead = "the arrival point was ";

    /// <summary>The distance a reported arrival had before the far door was moved, read back from its reason; null for any other
    /// text. A recheck compares today's distance with it.</summary>
    public static double? DistanceBefore(string? reason) =>
        reason is not null && reason.StartsWith(BeforeLead, StringComparison.Ordinal)
        && double.TryParse(reason[BeforeLead.Length..].Split(' ')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
}
