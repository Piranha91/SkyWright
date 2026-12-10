using ViewProbe;

namespace Workbench;

/// <summary>Item 60: the key's entries for the occlusion planes on screen. One per edge style the scene's planes show (the
/// edge tells what the checked mod did to the plane), one for the part of an edge hidden behind something when the planes
/// are drawn through, and one for the faint faces in the filled style. In the modder's words.</summary>
internal static class PlaneKey
{
    internal enum Swatch { ThinGrey, ThinWhite, ThickWhite, ThickDashedWhite, HiddenDashes, Faces }

    internal sealed record Entry(Swatch Swatch, string Words, string Tip);

    /// <summary>The entries for <paramref name="origins"/> (how many planes of each the scene holds), in the key's order.
    /// <paramref name="anyChecked"/>: a mod is being checked (with none, every plane is left alone).</summary>
    /// <paramref name="maybeFromMaster"/> (V2-1, Codex Q8): of the planes left alone, how many may be from a master of the
    /// checked mod whose header could not be read.
    internal static IReadOnlyList<Entry> Entries(IReadOnlyDictionary<PlaneOrigin, int> origins, bool through, bool filled, bool anyChecked,
                                                 int maybeFromMaster = 0)
    {
        int N(PlaneOrigin o) => origins.GetValueOrDefault(o);
        string Count(PlaneOrigin o) => N(o) == 1 ? "1 occlusion plane" : $"{N(o)} occlusion planes";
        var list = new List<Entry>();
        if (N(PlaneOrigin.Added) > 0)
            list.Add(new(Swatch.ThickWhite, $"{PlaneOrigins.EdgeWords(PlaneOrigin.Added)}: occlusion plane the checked mod adds",
                $"{Count(PlaneOrigin.Added)} that a plugin of the checked mod defines"));
        if (N(PlaneOrigin.Moved) > 0)
            list.Add(new(Swatch.ThickDashedWhite, $"{PlaneOrigins.EdgeWords(PlaneOrigin.Moved)}: occlusion plane the checked mod moves",
                $"{Count(PlaneOrigin.Moved)} that a plugin of the checked mod changes (where it stands, its size or shape, or whether it is enabled), and its version wins"));
        if (N(PlaneOrigin.Inherited) > 0)
            list.Add(new(Swatch.ThinWhite, $"{PlaneOrigins.EdgeWords(PlaneOrigin.Inherited)}: occlusion plane from a master, in a cell the checked mod edits",
                $"{Count(PlaneOrigin.Inherited)} that a master of the checked mod defines and the checked mod leaves as it is, standing in a cell where the checked mod places objects"));
        bool maybe = anyChecked && maybeFromMaster > 0;
        if (N(PlaneOrigin.Standing) > 0)
            list.Add(new(Swatch.ThinGrey, $"{PlaneOrigins.EdgeWords(PlaneOrigin.Standing)}: " + (anyChecked ? "occlusion plane the checked mod leaves alone" : "occlusion plane (no mod is being checked)")
                                          + (maybe ? $" ({maybeFromMaster} may be from a master)" : ""),
                anyChecked ? $"{Count(PlaneOrigin.Standing)} the checked mod has nothing to do with"
                             + (maybe ? $". Not all of the checked mod's masters could be read, so {maybeFromMaster} of them, standing in a cell the checked mod edits, "
                                        + "may be from a master of it; hover one to see which plugin defines it" : "")
                           : $"{Count(PlaneOrigin.Standing)}; open a scan's row to see what its checked mod did to each"));
        if (list.Count == 0) return list;
        if (through)
            list.Add(new(Swatch.HiddenDashes, "thin short dashes: part of a plane's edge hidden behind something",
                "Draw through objects is on for the occlusion planes, so the part of an edge something stands in front of is drawn in thin short dashes"));
        if (filled)
            list.Add(new(Swatch.Faces, "faint white: an occlusion plane's faces",
                "Filled faces is on: each plane's faces in faint white, as the records colour them (the game itself draws nothing for an occlusion plane)"));
        return list;
    }
}
