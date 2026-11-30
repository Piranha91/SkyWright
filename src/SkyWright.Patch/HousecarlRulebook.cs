namespace SkyWright.Patch;

/// <summary>The rulebook (corpus.json) as this process's core code reads it. The core keeps ONE rulebook per process in a
/// static (<see cref="CorpusRulebook.CorpusPath"/>), and its default is a path relative to the working folder, so every
/// program that runs the core's record code sets it here first: the one owner of that setting. Where the rulebook is
/// comes from the caller (a program's build layout, <c>WB_CORPUS</c>, or a test's own corpus).</summary>
public static class HousecarlRulebook
{
    static readonly object Gate = new();
    static string? _path;

    /// <summary>Make <paramref name="corpusPath"/> the rulebook houseCARL's code reads in this process. A second, different
    /// one is refused: houseCARL caches what it read from the first.</summary>
    public static void Use(string corpusPath)
    {
        var full = Path.GetFullPath(corpusPath);
        lock (Gate)
        {
            if (_path is not null && !string.Equals(_path, full, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"houseCARL's rulebook in this program is '{_path}', and a read or write asked for '{full}'; start the program again to use another rulebook.");
            CorpusRulebook.CorpusPath = _path = full;
        }
    }
}
