using System.Security.Cryptography;
using System.Text;
using HarnessShared;

namespace Workbench;

/// <summary>The load order a check measured (its arm's candidate file) as a profile folder the patch writer can open
/// (correction 1 to items 21 and 25): a copy of the base profile's folder under the Work Folder, with its
/// <c>modlist.txt</c>, <c>loadorder.txt</c> and <c>plugins.txt</c> set to the candidate's mods and plugins, a mod MO2 has
/// switched off included. The writer then reads the order the scene was built on, so a patch that moves an object of
/// that mod gets its plugin as a master. Nothing is written into the instance.</summary>
/// <summary>A profile file that could not be read for a reason other than another program holding it (access denied, say).</summary>
internal sealed class ProfileReadException(string path, Exception inner) : Exception($"the profile file '{path}' could not be read: {inner.Message}", inner)
{
    internal string ProfilePath { get; } = path;
}

internal static class CandidateProfile
{
    /// <summary>Stage the candidate file <paramref name="orderFile"/> over <paramref name="baseProfileDir"/> under
    /// <paramref name="workDir"/>; returns the staged profile folder. The same candidate stages the same folder.</summary>
    internal static string Stage(string orderFile, string baseProfileDir, string workDir)
    {
        var cand = CandidateFile.Read(orderFile);
        if (!Directory.Exists(baseProfileDir))
            throw new InvalidOperationException($"the check's load order is built on profile '{cand.BaseProfile}', which has no folder at '{baseProfileDir}'; open that profile's instance.");
        var id = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(orderFile)))[..12].ToLowerInvariant();
        var dir = Path.Combine(workDir, "write-order", id, cand.BaseProfile);
        Directory.CreateDirectory(dir);
        // each profile file read as the load order reads it, so one MO2 holds is named (round 4, point 3); the copy written
        // under the Work Folder is a separate step, whose fault is the Work Folder's
        foreach (var f in Directory.EnumerateFiles(baseProfileDir))
        {
            var bytes = ReadProfile(f);
            File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(f)), bytes);
        }
        if (cand.Mods is { } mods)
            File.WriteAllLines(Path.Combine(dir, "modlist.txt"), new[] { "# staged by SkyWright from the check's load order" }.Concat(mods.Select(m => "+" + m)));
        // the base's implicit plugins (the game's masters, Creations): in its loadorder.txt, not in its plugins.txt
        var listed = ReadNames(Path.Combine(baseProfileDir, "plugins.txt"));
        var implicitOnes = ReadNames(Path.Combine(baseProfileDir, "loadorder.txt")).Where(p => !listed.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        File.WriteAllLines(Path.Combine(dir, "loadorder.txt"), cand.Plugins);
        File.WriteAllLines(Path.Combine(dir, "plugins.txt"), cand.Plugins.Where(p => !implicitOnes.Contains(p)).Select(p => "*" + p));
        return dir;
    }

    /// <summary>A profile file's bytes under the load order's own rule (a held file is its ProfileUnreadableException); any
    /// other fault reading it is a <see cref="ProfileReadException"/>, so it is never taken for a Work Folder fault (round 5,
    /// point 3).</summary>
    static byte[] ReadProfile(string path)
    {
        try { return SkyWright.Core.Mo2LoadOrder.ReadProfileFile(path); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && ex is not SkyWright.Core.ProfileUnreadableException)
        { throw new ProfileReadException(path, ex); }
    }

    static HashSet<string> ReadNames(string path) =>
        File.Exists(path)
            ? new StreamReader(new MemoryStream(ReadProfile(path))).ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.TrimStart('*')).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
