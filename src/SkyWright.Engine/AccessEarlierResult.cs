using System.Text.Json;

namespace SkyWright.Engine;

/// <summary>The result of an earlier NPC check, read to be compared with a later one. It is an extra: a file that cannot be used is told of in one sentence and never ends or changes the later check.</summary>
public static class AccessEarlierResult
{
    const string Lead = "Nothing was compared with the earlier scan: ";

    /// <summary>Whether a run that writes into <paramref name="output"/> would write over the earlier result, or beside it in its own folder: the two are compared as the paths they lead to, through junctions
    /// and other links, whatever their letters' case.</summary>
    public static bool LiesIn(string file, string output) => (Led(file) + Path.DirectorySeparatorChar).StartsWith(Led(output).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static string Led(string path)
    {
        string full = Path.GetFullPath(path), at = Path.GetPathRoot(full)!;
        foreach (string part in full[at.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            FileSystemInfo one = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
            if (one.Exists && one.ResolveLinkTarget(returnFinalTarget: true) is { } to) at = to.FullName;
        }
        return at;
    }

    /// <summary>The result, or why nothing can be compared with it. Exactly one of the two is null.</summary>
    public static (AccessCheckResult? Result, string? Why) Read(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return (null, Lead + "its result file is no longer there."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, Lead + "its result file could not be opened."); }
        return Of(text);
    }

    /// <summary>The same for a file whose text has been read already.</summary>
    public static (AccessCheckResult? Result, string? Why) Of(string text)
    {
        AccessCheckResult? r;
        try { r = AccessJson.Read<AccessCheckResult>(text); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException or ArgumentException or FormatException or NullReferenceException)
        {
            // reasons this version does not know are another version's, which is no damage
            return (null, AccessJoinStep.OtherNpcVersion(text) is (true, var version) ? AccessJoinFile.EarlierNpcVersion(version) : Lead + "its result file is damaged or in another format.");
        }
        if (r is not { Uses: not null, Coverage: not null, BaseAnswers: not null } || r.Coverage.Any(c => c?.NotAssessed is null)) return (null, Lead + "its result file is damaged or in another format.");
        if (r.Kind != AccessCheckKind.NpcAccess) return (null, Lead + "its result file is not one of the NPC check.");
        if (r.ComparisonContradicted) return (null, Lead + "its result file contradicts itself: it says that nothing was compared and holds answers all the same.");
        if (!r.Implemented) return (null, Lead + "that scan did not carry out the NPC check.");
        if (r.NeedsNewNpcScan()) return (null, AccessJoinFile.EarlierNpcVersion(r.Configuration?.ModelVersion));
        if (r.Configuration?.Setup is null) return (null, Lead + "its result file is missing the movement setup.");
        // what the comparison reads of it is read here once, so a part that is missing shows before anything is answered from it
        try
        {
            if (AccessStanding.Contradiction(r) is { } wrong) return (null, Lead + $"its result file {wrong}.");
            _ = AccessCauses.Findings([r]);
            var proof = new AccessRepairCheck(r);
            foreach (var u in r.Uses) _ = (proof.Of(u), AccessIdentity.Use(u.Use), u.Outcome.Kind);
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException) { return (null, Lead + "a part of its saved result is missing or damaged."); }
        return (r, null);
    }
}
