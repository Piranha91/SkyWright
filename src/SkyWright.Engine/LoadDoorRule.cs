namespace SkyWright.Engine;

// A LOAD DOOR BROKEN BY THE OTHER MOD (the geometry.load-door check; Gate A 2026-11-27 and its review's rulings). This class
// owns every threshold, the population's reasons, the cuts and every reason sentence; doorprobe walks the order, measures and
// asks. A door D leads to a far door P and puts whoever goes through it at its arrival point A, beside P.
//   the views     the WINNING view (the whole order) and D's OWN view (the plugin whose version of D wins and its master
//                 closure): the far door, its teleport and the arrival area's navmesh as each resolves them;
//   the area      indoors the far door's cell; outdoors the arrival's exterior cell and its eight neighbours (ruling 10), so a
//                 search that finds nothing says "more than N units", N the distance the search guarantees;
//   the same      "the same records" (ruling 11): the area's navmeshes (each from the same plugin in both views) and the far
//                 door's version; the references whose bounds reach the standing column join when the body clause is built;
//   two claims    (ruling 5) (i) THE PLAYER falls, is stuck or is inside an object at A: read from the floor and the objects
//                 at A, NOT BUILT YET (the body and ground unit); every door is counted not judged under PlayerNotBuilt.
//                 (ii) CHARACTERS who use the door cannot walk on from A: A is off the winning navmesh (across, above or
//                 below by more than the limits) and on its own view's;
//   pairing       the far door led back to D with D's own plugin's records and does not with the load order;
//   the cuts      no row when the records are the same, when the door's plugin and every plugin that makes the views differ
//                 are the game's own files (shipped together), or when every such plugin has the door's plugin among its
//                 masters (that author had the door in the editor); broken with its own plugin's records too: no row, counted;
//   thresholds    NAMED PLACEHOLDERS until the game sets them (ruling 13): the in-game readings replace the Provisional
//                 numbers in one commit that names the readings file.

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

public static class LoadDoorRule
{
    // ---- thresholds: named placeholders until the game sets them (Gate A review ruling 13) ----
    /// <summary>How far across from the navmesh (u) an arrival may stand and characters still walk on. Not yet set in game.</summary>
    public const double ProvisionalAcross = 32;
    /// <summary>How far above the navmesh (u) an arrival may stand. Not yet set in game.</summary>
    public const double ProvisionalAbove = 32;
    /// <summary>How far below the navmesh (u) an arrival may stand. Not yet set in game.</summary>
    public const double ProvisionalBelow = 32;
    /// <summary>The band (u) on either side of a limit in which a door is not judged. Not yet set in game.</summary>
    public const double ProvisionalBand = 8;
    /// <summary>Clause (ii), characters walking on, is part of the rule. False if the game shows characters cope off the
    /// navmesh: the clause is then dropped and recorded as refuted (ruling 5), never stretched.</summary>
    public const bool CharacterClauseSet = true;
    /// <summary>Clause (i), the player falls, is stuck or is inside an object, is built (the body and ground unit).</summary>
    public const bool PlayerClauseBuilt = false;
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

    /// <summary>A reading's distance past the nearest limit (positive: beyond it), its side; null when refused. A reading
    /// with nothing found within its guaranteed distance is at least that far across.</summary>
    public static (double? Margin, string? Side) Margin(ArrivalReading r)
    {
        if (r.Status == "measured")
        {
            var m = new[] { (r.Across!.Value - ProvisionalAcross, "across"), (r.Up!.Value - ProvisionalAbove, "above"), (-ProvisionalBelow - r.Up!.Value, "below") }.MaxBy(x => x.Item1);
            return (m.Item1, m.Item2);
        }
        if (r.Status == "beyond") return (r.AtLeast!.Value - ProvisionalAcross, "across");
        return (null, null);
    }

    static string Words(ArrivalReading r) => r.Status switch
    {
        "measured" => $"{r.Across:0.0} u across and {r.Up:+0.0;-0.0;0.0} u up",
        "beyond" => $"more than {r.AtLeast:0} u across",
        _ => r.Reason ?? "not measured",
    };

    /// <summary>Clause (ii): characters who use the door cannot walk on from where it puts them.</summary>
    public static DoorVerdict DecideCharacters(ArrivalFacts f)
    {
        if (!CharacterClauseSet) return new(DoorState.NoRow, ClauseDropped);
        // the far door is gone with the load order: one row for one door, the pairing claim's (review R3)
        if (f.FarGone) return new(DoorState.NoRow, FarRemoved);
        if (f.SameRecords) return new(DoorState.NoRow, SameRecords);
        if (f.ShippedTogether) return new(DoorState.NoRow, ShippedTogether);
        if (f.AuthorHad) return new(DoorState.NoRow, AuthorHadIt);
        var (ew, side) = Margin(f.Winning); var (eo, _) = Margin(f.Own);
        double T = ProvisionalBand;
        if (ew is null || eo is null)
        {
            string why = ew is null ? $"with the load order's navmesh, {f.Winning.Reason}" : $"with its own plugin's navmesh, {f.Own.Reason}";
            bool form = (ew is null || ew > 0) && (eo is null || eo <= 0);
            return form ? new(DoorState.NotJudged, $"where characters arrive could not be measured: {why}") : new(DoorState.NoRow, RefusedNoForm);
        }
        if (!(ew > 0)) return new(DoorState.NoRow, Usable);
        if (!(eo <= 0)) return new(DoorState.NoRow, UnusableAlone);
        if (ew <= T || -eo <= T)
            return new(DoorState.NotJudged, $"within {T:0} u of where characters stop walking on ({Words(f.Winning)} with the load order, {Words(f.Own)} with its own plugin's records): closer than the limit can be told");
        return new(DoorState.Reported, $"{Words(f.Winning)} from the navmesh with the load order, {Words(f.Own)} with its own plugin's", side);
    }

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
