namespace SkyWright.Core;

/// <summary>The SkyWright ownership marker written into a generated mod folder's <c>meta.ini</c>. The old houseCARL marker is ambiguous and does not establish SkyWright ownership.</summary>
public static class HousecarlOwnerMeta
{
    /// <summary>The custom <c>meta.ini</c> section header paired with <c>generated=true</c>; an editedInPlace audit stamp alone grants no ownership.</summary>
    public const string Section = "[SkyWright]";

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
