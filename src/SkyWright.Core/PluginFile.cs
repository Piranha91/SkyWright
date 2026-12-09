namespace SkyWright.Core;

/// <summary>The ONE home for the Skyrim plugin filename extensions, matched case-INSENSITIVELY, and for which files of a
/// mod folder are its plugins.</summary>
public static class PluginFile
{
    public static readonly string[] Extensions = { ".esp", ".esm", ".esl" };

    /// <summary>Whether a file name or path ends in a plugin extension, whatever the case.</summary>
    public static bool IsPlugin(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The plugins of a mod: the names of the files directly in its folder that end in a plugin extension, in name
    /// order; none when the folder is not there. A folder that cannot be read throws what the read throws, so each caller
    /// says its own sentence.</summary>
    public static IReadOnlyList<string> NamesIn(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).Select(Path.GetFileName).OfType<string>().Where(IsPlugin)
                       .Order(StringComparer.OrdinalIgnoreCase).ToList()
            : Array.Empty<string>();
}
