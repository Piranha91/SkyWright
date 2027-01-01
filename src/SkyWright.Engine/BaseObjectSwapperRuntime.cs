namespace SkyWright.Engine;

/// <summary>Whether Base Object Swapper itself is installed: <see cref="Absent"/> only when every folder of the setup could
/// be looked in and none holds it; <see cref="Unknown"/> when it was not found and a folder could not be looked in.</summary>
public enum BosRuntimeState { Present, Absent, Unknown }

/// <summary>The SKSE plugin that applies *_SWAP.ini files. Without it the game reads none of them, so their swaps never
/// happen. Finding the file says it is installed, not that SKSE loaded it.</summary>
public sealed record BosRuntime(BosRuntimeState State, string? Path, string? Provider, IReadOnlyList<string> Unread)
{
    public const string FileName = "po3_BaseObjectSwapper.dll";
    public const string RelativePath = @"SKSE\Plugins\" + FileName;

    /// <summary>Look for the plugin in the loose roots in their precedence order (overwrite, enabled mods, Data); SKSE
    /// plugins are never read from an archive.</summary>
    public static BosRuntime Check(IReadOnlyList<(string Name, string Dir)> looseRoots)
    {
        var unread = new List<string>();
        foreach (var (name, dir) in looseRoots)
        {
            var path = System.IO.Path.Combine(dir, RelativePath);
            try
            {
                // GetAttributes, not File.Exists: Exists answers "no" for a folder it may not look in
                if ((File.GetAttributes(path) & FileAttributes.Directory) == 0) return new(BosRuntimeState.Present, path, name, unread);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread.Add(name); }
        }
        return new(unread.Count > 0 ? BosRuntimeState.Unknown : BosRuntimeState.Absent, null, null, unread);
    }
}

/// <summary>The swap files a setup holds and whether the game applies them. Every check of the current load order reads
/// <see cref="Applied"/>; only bosprobe's diagnostics read <see cref="Found"/> when the plugin is missing.</summary>
public sealed record BosSetup(IReadOnlyList<BosIniFile> Found, BosRuntime Runtime, IReadOnlyList<string> UnreadFolders)
{
    public static BosSetup Read(IReadOnlyList<(string Name, string Dir)> looseRoots)
    {
        var unread = new List<string>();
        return new(BosDiscovery.Discover(looseRoots, unread), BosRuntime.Check(looseRoots), unread);
    }

    /// <summary>Whether every folder could be looked in, so the same files mean the same setup.</summary>
    public bool Certain => UnreadFolders.Count == 0 && (Found.Count == 0 || Runtime.State != BosRuntimeState.Unknown);

    public bool Skipped => Found.Count > 0 && Runtime.State == BosRuntimeState.Absent;

    /// <summary>The files whose swaps the game applies: none when the plugin is confirmed missing.</summary>
    public IReadOnlyList<BosIniFile> Applied => Skipped ? Array.Empty<BosIniFile>() : Found;

    /// <summary>What to tell the modder: the plugin is missing or could not be looked for, or a mod folder could not be
    /// searched for swap files; null when neither.</summary>
    public string? Warning => string.Join(" ", new[] { RuntimeWarning, FolderWarning }.OfType<string>()) is { Length: > 0 } said ? said : null;

    string? FolderWarning => UnreadFolders.Count == 0 ? null
        : $"SkyWright could not look for swap files in {UnreadFolders.Count} mod folder(s) ({string.Join(", ", UnreadFolders)}), so any swaps there are left out; check that you can open them, then scan again.";

    string? RuntimeWarning => Found.Count == 0 ? null : Runtime.State switch
    {
        BosRuntimeState.Absent => $"Base Object Swapper is not installed ({BosRuntime.FileName} is in no enabled mod, Overwrite or the game's Data folder), "
            + $"so the game ignores your {Found.Count} swap file(s) and SkyWright applied none of them; install or enable Base Object Swapper and scan again if you want these swaps.",
        BosRuntimeState.Unknown => $"SkyWright could not look for Base Object Swapper in {string.Join(", ", Runtime.Unread)}, so it applied your {Found.Count} swap file(s) as if it is installed; "
            + "check that you can open those folders, then scan again.",
        _ => null,
    };
}
