namespace SkyWright.Core;

/// <summary>The folders of one MO2 instance and its game that an output folder is judged against. <see cref="InstanceRoots"/>
/// are the folders that hold the instance's own files (the instance folder, and its base_directory when that is elsewhere).</summary>
public sealed record Mo2OutputLayout(IReadOnlyList<string> InstanceRoots, string Mods, string Profiles, string? ProfileDir,
                                     string Overwrite, string? Game, string? Data)
{
    /// <summary>The independently configured folders read through the one MO2 folder owner.</summary>
    public static Mo2OutputLayout Of(string instance, string profile, string game)
    {
        var inst = OutputFolderPolicy.Full(instance);
        var folders = Mo2Instance.Folders(inst);
        var g = OutputFolderPolicy.Full(game);
        return new Mo2OutputLayout(folders.InstanceRoots, folders.ModsDir, folders.ProfilesDir, Path.Combine(folders.ProfilesDir, profile),
                                   folders.OverwriteDir, g, Path.Combine(g, "Data"));
    }
}

/// <summary>Where SkyWright may put a new patch's own "SkyWright - name" folder: the instance's mods folder itself, or any
/// folder outside the instance and outside the game folder. The one owner of this rule: the server's out_path lane and the
/// workbench's Output Folder both call <see cref="Refusal"/>. Paths compare as resolved full paths, case-insensitively; a
/// junction is not followed.</summary>
public static class OutputFolderPolicy
{
    public static string Full(string p) => Path.GetFullPath(p.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool AtOrUnder(string path, string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        var d = Full(dir);
        return string.Equals(path, d, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reports and caches for a read-only check belong outside every input root,
    /// including MO2's separately configured base directory. Unlike patch output, the mods
    /// folder itself is not allowed. Linked ancestors are refused rather than guessed.</summary>
    public static string? ReadOnlyWorkRefusal(string output, Mo2OutputLayout layout)
    {
        try
        {
            string path = Full(output);
            if (File.Exists(path)) return "The report or cache destination is a file; choose a work folder.";
            foreach (var root in layout.InstanceRoots.Concat(new[] { layout.Mods, layout.Profiles, layout.Overwrite, layout.Game, layout.Data }).OfType<string>())
                if (AtOrUnder(path, root)) return "The report and cache must be outside the game and mod instance; choose a work folder.";
            for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                    return "The report or cache path passes through a linked folder; choose a direct work folder outside the game and mod instance.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return "The report or cache path could not be checked: " + ex.Message + "; choose another work folder."; }
    }

    /// <summary>Null when <paramref name="output"/> may take a patch's SkyWright folder, else one sentence saying why not.</summary>
    public static string? Refusal(string? output, Mo2OutputLayout l)
    {
        if (string.IsNullOrWhiteSpace(output) || !Path.IsPathFullyQualified(output.Trim().Trim('"')))
            return $"'{output}' is not a full path; choose the Output Folder by its full path.";
        string o;
        try { o = Full(output); }
        catch (Exception ex) { return $"'{output}' is not a usable path ({ex.Message}); choose another Output Folder."; }
        if (File.Exists(o)) return $"'{o}' is a file, not a folder; choose a folder as the Output Folder.";
        if (AtOrUnder(o, l.Data))
            return $"'{o}' is the game's Data folder or inside it; SkyWright never writes a patch into Data, so choose another Output Folder.";
        var mods = Full(l.Mods);
        if (string.Equals(o, mods, StringComparison.OrdinalIgnoreCase)) return null;
        if (AtOrUnder(o, mods))
        {
            var first = Path.GetRelativePath(mods, o).Split(Path.DirectorySeparatorChar)[0];
            return Directory.Exists(Path.Combine(mods, first))
                ? $"'{o}' is an existing mod folder or inside one; choose the mods folder itself, where each patch gets a new SkyWright folder, or a folder outside the instance."
                : $"'{o}' is a new folder inside the mods folder, where MO2 would list it as a mod with the patch a level down that never loads; choose the mods folder itself.";
        }
        if (AtOrUnder(o, l.ProfileDir))
            return $"'{o}' is the profile folder or inside it, which MO2 rewrites; choose another Output Folder.";
        if (AtOrUnder(o, l.Profiles))
            return $"'{o}' is MO2's profiles folder or inside it, which MO2 rewrites; choose another Output Folder.";
        if (AtOrUnder(o, l.Overwrite))
            return $"'{o}' is the instance's overwrite folder or inside it, which MO2 always loads; choose another Output Folder.";
        if (l.InstanceRoots.Any(r => AtOrUnder(o, r)))
            return $"'{o}' is inside the MO2 instance but is not its mods folder; choose the mods folder itself or a folder outside the instance.";
        if (AtOrUnder(o, l.Game))
            return $"'{o}' is inside the game folder, where SkyWright writes no patch; choose a folder outside the game folder.";
        return null;
    }
}
