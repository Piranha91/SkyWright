using ViewProbe;

namespace Workbench;

/// <summary>Item 60: the key's entries for the occlusion planes on screen. One per edge style the scene's planes show (the
/// edge tells what the checked mod did to the plane), one for the part of an edge hidden behind something when the planes
/// are drawn through, and one for the faint faces in the filled style. In the modder's words.</summary>
internal static class PlaneKey
{
    internal enum Swatch { ThinGrey, ThinWhite, ThickWhite, ThickDashedWhite, HiddenDashes, Faces, Note }

    internal sealed record Entry(Swatch Swatch, string Words, string Tip);

    /// <summary>The entries for <paramref name="origins"/> (how many planes of each the scene holds), in the key's order.
    /// <paramref name="anyChecked"/>: a mod is being checked (with none, every plane is left alone).</summary>
    /// <paramref name="maybeFromMaster"/> (V2-1, Codex Q8): of the planes left alone, how many may be from a master of the
    /// checked mod whose header could not be read.
    /// <paramref name="unbroken"/> (Codex Q30): how many plane edges the scene draws as one unbroken line, too short to cut
    /// into dashes where they stand; the key says so in a line of its own.
    /// <paramref name="headerFailed"/> (RI1d-1): why those masters are not all known (<see cref="SceneDirector.BuiltHeaderFailed"/>).
    internal static IReadOnlyList<Entry> Entries(IReadOnlyDictionary<PlaneOrigin, int> origins, bool through, bool filled, bool anyChecked,
                                                 int maybeFromMaster = 0, int unbroken = 0, bool? headerFailed = null)
    {
        static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
        int N(PlaneOrigin o) => origins.GetValueOrDefault(o);
        string Count(PlaneOrigin o) => N(o) == 1 ? "1 occlusion plane" : $"{N(o)} occlusion planes";
        var list = new List<Entry>();
        // V2-5: the edge words and their meaning are PlaneOrigins' (their one owner, the static caption's too)
        string Words(PlaneOrigin o) => $"{PlaneOrigins.EdgeWords(o)}: occlusion plane {PlaneOrigins.Meaning(o, anyChecked)}";
        if (N(PlaneOrigin.Added) > 0)
            list.Add(new(Swatch.ThickWhite, Words(PlaneOrigin.Added),
                $"{Count(PlaneOrigin.Added)} that a plugin of the checked mod defines"));
        if (N(PlaneOrigin.Moved) > 0)
            list.Add(new(Swatch.ThickDashedWhite, Words(PlaneOrigin.Moved),
                $"{Count(PlaneOrigin.Moved)} that a plugin of the checked mod changes (where it stands, its size or shape, or whether it is enabled). A later mod may have changed it again"));
        if (N(PlaneOrigin.Inherited) > 0)
            list.Add(new(Swatch.ThinWhite, Words(PlaneOrigin.Inherited),
                $"{Count(PlaneOrigin.Inherited)} that a master of the checked mod defines and the checked mod leaves as it is, standing in a cell where the checked mod places objects"));
        bool maybe = anyChecked && maybeFromMaster > 0;
        if (N(PlaneOrigin.Standing) > 0)
            list.Add(new(Swatch.ThinGrey, Words(PlaneOrigin.Standing) + (maybe ? $" ({maybeFromMaster} may be from a master)" : ""),
                anyChecked ? $"{Count(PlaneOrigin.Standing)} the checked mod has nothing to do with"
                             // RI1d-1: why the masters are not all known is the scope's own sentence (ScanScope.BlindSaying)
                             + (maybe ? ". " + Cap(ScanScope.BlindSaying(headerFailed,
                                           $"{maybeFromMaster} of these planes, standing in a cell the checked mod edits, may be from a master of it")) : "")
                             // no plane hover in the 3D view: the tip names none
                           : $"{Count(PlaneOrigin.Standing)}; open a scan's row to see what its checked mod did to each"));
        if (list.Count == 0) return list;
        if (unbroken > 0)
            list.Add(new(Swatch.Note, PlaneOrigins.UnbrokenWords(unbroken),
                "Each of these edges is so short, or so far out in the world, that its dashes would have no length, so it is drawn as one "
                + "line of its style's width instead; a moved plane's edge among them looks like an added one's"));
        if (through)
            list.Add(new(Swatch.HiddenDashes, $"{PlaneOrigins.HiddenWords}: part of a plane's edge hidden behind something",
                $"Draw through objects is on for the occlusion planes, so the part of an edge something stands in front of is drawn in {PlaneOrigins.HiddenWords}"));
        if (filled)
            list.Add(new(Swatch.Faces, "faint white: an occlusion plane's faces",
                "Filled faces is on: each plane's faces in faint white, as the records colour them (the game itself draws nothing for an occlusion plane)"));
        return list;
    }
}
