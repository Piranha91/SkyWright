using System.Globalization;
using SkyWright.Engine;

namespace Workbench;

/// <summary>The scan whose NPC warnings the next one can be compared with: the results open in this window. Whether the comparison can be chosen now, and the one line beside its box: which scan it is, or why it cannot. The app only names that
/// scan's results folder and the digest its manifest had when it was opened; the scan itself holds the folder to that digest, works out which plugins were added or changed since, and says what it did not compare.</summary>
internal sealed record EarlierNpcScan(EarlierScan? Scan, string Line)
{
    internal bool Can => Scan is not null;

    internal const string Label = "Compare NPC warnings with this scan";
    internal const string NoneOpen = "Open the results of an earlier scan to compare its NPC warnings with the next one.";
    internal const string NoNpcResults = "The scan that is open has no NPC results to compare. Scan with the NPC check on, then fix the mod and scan again.";
    internal const string OtherVersion = "The scan that is open was made by another version of SkyWright, so its NPC warnings cannot be compared. Scan the same mods again.";
    internal const string OpenAgain = "Open these results again to compare their NPC warnings with the next scan.";
    internal static string CheckOff => $"\"{ScanPipeline.ShortName(AccessKinds.NpcCheckId)}\" is off, so the next scan has no NPC warnings to compare. Switch it on first.";

    /// <param name="open">The results open in this window; null: none.</param>
    /// <param name="npcOn">Whether the next scan runs the NPC check.</param>
    /// <param name="zone">The time zone its time is said in; null: this computer's.</param>
    internal static EarlierNpcScan Of(BundleConflicts? open, bool npcOn, TimeZoneInfo? zone = null)
    {
        if (open is null) return new(null, NoneOpen);
        if (open.Access is not { Source: not null } view || view.NotInView.Any(x => x.Kind == AccessCheckKind.NpcAccess))
            return new(null, open.Access is { } a && a.Reason == AccessJoinFile.OtherVersion ? OtherVersion : NoNpcResults);
        if (!npcOn) return new(null, CheckOff);
        if (open.Manifest is not { } manifest) return new(null, OpenAgain);
        string mods = open.Targets.Count == 0 ? "its mods were not recorded" : string.Join(", ", open.Targets);
        return new(new(open.Dir, manifest), $"{(open.CreatedUtc is { } at ? $"Scan of {TimeZoneInfo.ConvertTime(at, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}" : "Scan (its date was not recorded)")}: {mods}. The next scan finds the plugins added or changed since then.");
    }
}

/// <summary>One finished scan as it was when it was opened: its results folder and the digest of the manifest that was verified there. Other results put in that folder later are another scan.</summary>
internal sealed record EarlierScan(string Dir, string Manifest);
