namespace SkyWright.Engine;

// Directed record pairing and separate arrival admission. The former provisional nearest-navmesh
// distance rule is refuted by recorded nonmonotonic outcomes. Support, collision, fall damage and
// character continuation remain separate held claims; a static reading cannot establish game behavior.

public enum DoorState { Reported, NotJudged, NoRow }

/// <summary>What the rule says about one door for one claim: a row reported, a row not judged (with its reason), or no row
/// (with the reason it is counted under). <paramref name="Failed"/> names the side a reported arrival fails on: across,
/// above or below.</summary>
public sealed record DoorVerdict(DoorState State, string Reason, string? Failed = null);

/// <summary>A's place against the area's navmesh in one view: <c>measured</c> (the exact closest pair: its horizontal part
/// <paramref name="Across"/> and A's height over the pair's navmesh point <paramref name="Up"/>), <c>beyond</c> (no live
/// triangle within <paramref name="AtLeast"/> units, the distance the search guarantees), or <c>refused</c> (with the reason).</summary>
public sealed record ArrivalReading(string Status, double? Across, double? Up, double? AtLeast, string? Reason)
{
    public static ArrivalReading Measured(double across, double up) => new("measured", across, up, null, null);
    public static ArrivalReading Beyond(double atLeast) => new("beyond", null, null, atLeast, null);
    public static ArrivalReading Refused(string why) => new("refused", null, null, null, why);
}

/// <summary>Everything the characters claim reads about one door once measured.</summary>
public sealed record ArrivalFacts(ArrivalReading Winning, ArrivalReading Own, bool SameRecords, bool ShippedTogether, bool AuthorHad, bool FarGone = false);

/// <summary>Everything the pairing claim reads: whether the far door leads back in each view, what it does in the winning view
/// ("leads to X", "leads nowhere", "was removed"), and the cuts.</summary>
public sealed record PairFacts(bool OwnLeadsBack, bool WinLeadsBack, string WinState, bool ShippedTogether, bool AuthorHad);

/// <summary>Admission is separate for each claim. Static facts do not silently admit a behavioral clause.</summary>
public sealed record DoorClause(string Id, string Status, string Quantity, string Domain, string Reason);

public static class LoadDoorRule
{
    /// <summary>False: navigation distance does not predict continuation after a transition.</summary>
    public const bool CharacterClauseSet = false;
    /// <summary>Clause (i), the player falls, is stuck or is inside an object, is built (the body and ground unit).</summary>
    public const bool PlayerClauseBuilt = false;
    public const string Identity = "load-door/2-held-arrival";
    public const string CharacterHeld = "distance from the navmesh does not establish whether characters can walk on after using this door; arrival and movement remain untested";
    public const string FallHeld = "fall damage after using this door has not been established; protected test falls do not show that a landing is safe";
    public static IReadOnlyList<DoorClause> Clauses { get; } = Array.AsReadOnly(new[]
    {
        new DoorClause("pair", "record-only", "directed return link", "own and combined records", "intentional one-way and master relationships remain exempt; this does not judge arrival safety"),
        new DoorClause("player-support", "held", "physical supporting surfaces", "interior candidates only", "recorded vertical offsets were measured against navmesh; their relationship to physical floors is unverified"),
        new DoorClause("player-collision", "held", "depth inside an actual collision surface", "interior candidates only", "wall-face depth is not nearest-triangle distance or a clearance test; exterior snapping refutes transfer"),
        new DoorClause("fall", "held", "damage after transition", "no admitted domain", FallHeld),
        new DoorClause("characters", "held", "actual landing and continuation to an identified route", "no admitted domain", CharacterHeld),
    });
    /// <summary>Outdoors the search covers the arrival's exterior cell and this many cells round it on each side.</summary>
    public const int ExteriorRing = 1;
    /// <summary>The exterior cell size (u).</summary>
    public const double CellSize = 4096;

    // ---- reasons ----
    public const string NamesNoDoor = "its teleport names no far door";
    public const string SwitchedOff = "switched off for good (its enable parent is the player, opposite)";
    public const string FarNotPlaced = "leads to a door this load order does not place: the dangling-references check's";
    public const string SameRecords = "the far side's records are the ones its own plugin was made with";
    public const string ShippedTogether = "the door and the far side are the game's own files, which Bethesda ships to load together";
    public const string AuthorHadIt = "the plugin that changed the far side has the door's plugin among its masters";
    public const string Usable = "characters can walk on from where it puts them";
    public const string UnusableAlone = "characters could not walk on from there with its own plugin's records either";
    public const string RefusedNoForm = "a distance could not be measured, and the one measured does not meet the form";
    public const string ClauseDropped = "the game showed characters walk on off the navmesh, so this part of the check is dropped";
    public const string LeadsBack = "the far door leads back to it";
    public const string OneWayAlone = "the far door did not lead back with its own plugin's records either";
    public const string WorldUnread = "the far door's worldspace could not be read";
    // how the other mod of a characters row was chosen (the sidecar says which)
    public const string BNearest = "holds the nearest navmesh with the load order";
    public const string BOwnFloor = "removed or replaced the navmesh its own view stands on";
    public const string BLatest = "the latest plugin that changed the far side";
    public const string FarRemoved = "the far door is gone with the load order: the pairing claim's row says so";
    public const string PlayerNotBuilt = "not built yet: whether the player falls, is stuck or stands inside an object where the door puts them needs the floor and the objects there, which this check does not read yet";

    /// <summary>True when a door's enable parent is the player with the opposite state (the standard "off for good" idiom).</summary>
    public static bool OffForGood(string? enableParent, bool opposite) =>
        opposite && string.Equals(enableParent, "000014:Skyrim.esm", StringComparison.OrdinalIgnoreCase);

    /// <summary>Navigation distance is descriptive. Recorded nonmonotonic outcomes refute a distance cutoff;
    /// landing, collision and continuation evidence is not yet admitted, even for an unchanged view.</summary>
    public static DoorVerdict DecideCharacters(ArrivalFacts f) => new(DoorState.NotJudged, CharacterHeld);

    /// <summary>Record exclusions control which held arrivals belong in an inter-mod clash list.
    /// They do not establish whether the unchanged or excluded arrival is safe.</summary>
    public static bool ArrivalConflictCandidate(ArrivalFacts f) => !f.SameRecords && !f.ShippedTogether && !f.AuthorHad;

    /// <summary>Pairing: the far door no longer leads back.</summary>
    public static DoorVerdict DecidePair(PairFacts f)
    {
        if (f.WinLeadsBack) return new(DoorState.NoRow, LeadsBack);
        if (!f.OwnLeadsBack) return new(DoorState.NoRow, OneWayAlone);
        if (f.ShippedTogether) return new(DoorState.NoRow, ShippedTogether);
        if (f.AuthorHad) return new(DoorState.NoRow, AuthorHadIt);
        return new(DoorState.Reported, $"the far door {f.WinState}");
    }

    /// <summary>A not-judged reason without its numbers and names (the part before the first ':' or ' ('), for counting.</summary>
    public static string ReasonKey(string reason)
    {
        int cut = reason.Length;
        foreach (var sep in new[] { ":", " (" }) { int i = reason.IndexOf(sep, StringComparison.Ordinal); if (i > 0 && i < cut) cut = i; }
        return reason[..cut];
    }
}
