namespace SkyWright.Core;

/// <summary>The SkyWright ownership marker written into a generated mod folder's <c>meta.ini</c>. The old houseCARL marker is ambiguous and does not establish SkyWright ownership.</summary>
public static class HousecarlOwnerMeta
{
    /// <summary>The custom <c>meta.ini</c> section header paired with <c>generated=true</c>; an editedInPlace audit stamp alone grants no ownership.</summary>
    public const string Section = "[SkyWright]";

    /// <summary>The prefix of every mod folder SkyWright makes ("SkyWright - &lt;name&gt;"): the human-visible signal, while the
    /// mark above is the structural one, so a folder that only carries this prefix is not owned (a navmesh repair's folder
    /// has the prefix and no mark). The one spelling; the tier-2 recorder's copy is checked against it by a test.</summary>
    public const string FolderPrefix = "SkyWright - ";

    /// <summary>The mod-folder name for a patch or repair named <paramref name="stem"/>.</summary>
    public static string FolderName(string stem) => FolderPrefix + stem;

    /// <summary>Does this mod folder carry the marker? Fail-safe on ABSENCE; a meta.ini that exists and cannot be READ throws rather than reading as not-owned.</summary>
    public static bool MarksOwned(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var meta = Path.Combine(folder, "meta.ini");
        if (!File.Exists(meta)) return false;
        bool inMarker = false;
        foreach (var raw in File.ReadLines(meta))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
                inMarker = line.Equals(Section, StringComparison.OrdinalIgnoreCase);
            else if (inMarker && line.Replace(" ", "").Equals("generated=true", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
