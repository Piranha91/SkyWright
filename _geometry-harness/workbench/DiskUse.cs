using System.Globalization;
using System.Text.RegularExpressions;

namespace Workbench;

/// <summary>How much the Work Folder and the Output Folder hold, said in the launcher where a modder sees it. SkyWright
/// removes neither: scans, trial patches, nudges and patches are the modder's to keep or delete. Read only: nothing here
/// writes, moves or deletes a file (PreloadRunTests, DiskUseTests).</summary>
internal static class DiskUse
{
    internal sealed record Reading(long Bytes, int Scans, int TrialAsks, int Nudges);

    static readonly Regex ScanFolder = new(@"^\d{8}T\d{6}Z$", RegexOptions.CultureInvariant);

    /// <summary>The bytes under <paramref name="folder"/>, and in a Work Folder its scans (one folder per scan, named by its
    /// UTC start), trial asks (under <c>trials</c>) and nudges; null when the folder is not there.</summary>
    internal static Reading? Measure(string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return null;
        long bytes = 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var seen = new HashSet<(uint, ulong)>();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", opts))
        {
            if (SkyWright.Core.FileIdentity.Read(f.FullName) is { index: not 0 } id && !seen.Add((id.volume, id.index))) continue;
            bytes += ScanStorage.StoredBytes(f);
        }
        var top = new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true }).Select(d => d.Name).ToList();
        var trials = Path.Combine(folder, "trials");
        int asks = Directory.Exists(trials) ? Directory.GetDirectories(trials).Length : 0;
        return new Reading(bytes, top.Count(ScanFolder.IsMatch), asks, top.Count(n => n.StartsWith("nudge-", StringComparison.Ordinal)));
    }

    internal static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB",
    };

    /// <summary>The launcher's line: what each folder holds, and that SkyWright removes neither.</summary>
    internal static string Sentence(string? work, Reading? w, string? output, Reading? o)
    {
        static string Count(int n, string singular, string plural) => $"{n:N0} {(n == 1 ? singular : plural)}";

        var lines = new List<string>();
        if (work is not null && w is not null)
        {
            var counts = new List<string> { Count(w.Scans, "scan", "scans") };
            if (w.TrialAsks > 0) counts.Add(Count(w.TrialAsks, "trial run", "trial runs"));
            if (w.Nudges > 0) counts.Add(Count(w.Nudges, "nudge", "nudges"));
            lines.Add($"Work folder uses {Size(w.Bytes)} ({string.Join(", ", counts)}).");
        }
        if (output is not null && o is not null) lines.Add($"Output folder uses {Size(o.Bytes)}.");
        if (lines.Count > 0) lines.Add("Files are kept until you remove them.");
        return string.Join(" ", lines);
    }
}
