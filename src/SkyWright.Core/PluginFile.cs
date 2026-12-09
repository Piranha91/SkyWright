namespace SkyWright.Core;

/// <summary>The ONE home for the Skyrim plugin filename extensions, matched case-INSENSITIVELY, and for which files of a
/// mod folder are its plugins.</summary>
public static class PluginFile
{
    public static readonly string[] Extensions = { ".esp", ".esm", ".esl" };

    /// <summary>Whether a file name or path ends in a plugin extension, whatever the case.</summary>
    public static bool IsPlugin(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The plugins of a folder (a mod's, the game's Data, MO2's overwrite): the names of the files directly in it
    /// that end in a plugin extension, in name order; none when the folder is not there. A folder that is there but cannot
    /// be read raises <see cref="PluginFolderUnreadableException"/>, whose message is the one sentence every side says
    /// (R94: never taken for a folder with no plugins).</summary>
    public static IReadOnlyList<string> NamesIn(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>().Where(IsPlugin)
                            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new PluginFolderUnreadableException(folder, ex);
        }
    }
}

/// <summary>R94: a folder whose plugins are looked for cannot be read; the message is the one sentence for it.</summary>
public sealed class PluginFolderUnreadableException(string folder, Exception inner)
    : IOException($"the folder {folder} cannot be read ({inner.Message.TrimEnd('.')}); check that Windows lets you open it, then try again.", inner)
{
    public string Folder { get; } = folder;
}
