using System.Text.RegularExpressions;

namespace HarnessShared;

/// <summary>How a row of the navmesh check (<see cref="CheckId"/>) reads in a modder's words: the title of its section and its own
/// line. The app's lists and the saved joined access file both print these, so a warning reads the same in each.</summary>
public static class NavmeshRowWords
{
    public const string CheckId = "geometry.navmesh-ownership";

    /// <summary>The section title of a kind of navmesh row; a kind with no words of its own reads as its letters do.</summary>
    public static string KindTitle(string kind) => kind switch
    {
        "CLOBBERED" => "Navmesh changed by two mods",
        "EDGE-IDX" => "Navmesh edges linked to a triangle that is not there",
        "EDGE-NAV" => "Navmesh edges linked to a navmesh that is not there",
        "EDGE-NOMATCH" => "Navmesh edges linked where they do not line up",
        "EDGE-ONEWAY" => "Navmesh edges linked one way only",
        "NAV-GROUND" => "Ground moved under a navmesh by another mod",
        "DELETED" => "Navmesh deleted by a mod",
        "EMPTIED" => "Navmesh left with no walkable ground",
        _ => Plain(kind),
    };

    /// <summary>A kind with no words of its own: its letters as plain words ("LIGHT-GONE" reads "Light gone").</summary>
    static string Plain(string k)
    {
        var s = Regex.Replace(k.Replace('-', ' ').Replace('_', ' '), "(?<=[a-z])(?=[A-Z])", " ").Trim().ToLowerInvariant();
        return s.Length == 0 ? "Other" : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>A row's two mods: both when they differ, else the one it names.</summary>
    public static string Mods(string a, string b) =>
        a.Length > 0 && b.Length > 0 && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ? $"{a} / {b}" : a.Length > 0 ? a : b;

    /// <summary>A navmesh row's own line: the navmesh, the cell its label or sentence names, the link it is about and its mods.</summary>
    public static string Line(string navmesh, string? label, string summary, string? linkedTo, int? triangle, string mods)
    {
        var place = CellName(label) ?? CellNameIn(navmesh, summary);
        var mesh = $"navmesh {navmesh}" + (place is null ? "" : $" in {place}")
                   + (linkedTo is { } ok && triangle is { } ot ? $", its link to triangle {ot} of navmesh {ok}" : "");
        return mods.Length > 0 ? $"{mesh}  ·  {mods}" : mesh;
    }

    static readonly Regex CellWords = new(@"^(?<c>\S+) \((?:ext|int)\)");

    /// <summary>The cell's EditorID a navmesh's label starts with ("WhiterunPLainsDistrict03 (ext)  1086 tris"), or null
    /// when the label names it only by FormKey.</summary>
    static string? CellName(string? label) =>
        label is not null && CellWords.Match(label) is { Success: true } m && !m.Groups["c"].Value.Contains(':') ? m.Groups["c"].Value : null;

    /// <summary>The cell's EditorID a row's sentence gives after its navmesh ("navmesh KEY in CELL (ext)"), or null.</summary>
    static string? CellNameIn(string key, string summary)
    {
        int i = summary.IndexOf(key, StringComparison.Ordinal);
        var after = i < 0 ? "" : summary[(i + key.Length)..];
        return after.StartsWith(" in ", StringComparison.Ordinal) ? CellName(after[4..]) : null;
    }
}
