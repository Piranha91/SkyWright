using SkyWright.Core;
using SkyWright.Patch;

namespace HarnessShared;

/// <summary>The rulebook (corpus.json) a program that reads records needs, checked at its start. Where it is comes from the
/// build layout (<see cref="CheckoutLayout"/>, <c>Piece.Corpus</c>, <c>WB_CORPUS</c>); the patch layer's
/// <see cref="HousecarlRulebook.Use"/> makes it this process's one rulebook.</summary>
public static class RulebookCheck
{
    /// <summary>For a program that reads records through houseCARL: its rulebook (WB_CORPUS, else its build's), set and
    /// loaded now, so a missing or unreadable one is known before any work. Null when it loaded; else one sentence for
    /// the user, starting with <paramref name="program"/>, saying what is lost (<paramref name="lost"/>) and what to try.</summary>
    public static string? Require(string program, string lost)
    {
        string path, source;
        try { (path, source) = CheckoutLayout.ResolveWithSource(CheckoutLayout.Piece.Corpus, "rulebook corpus.json"); }
        catch (InvalidOperationException ex) { return $"{program}: {ex.Message}"; }
        path = Path.GetFullPath(path);
        source = source == "build" ? "the one this SkyWright build carries" : $"named by {source}";
        if (!File.Exists(path))
            return $"{program}: houseCARL's rulebook {path} is missing ({source}), so {lost}; run scripts\\build.ps1 to make it, or set WB_CORPUS to a corpus.json.";
        HousecarlRulebook.Use(path);
        if (ModeledFieldIndex.Unavailable is null) return null;
        // houseCARL's own reason, read again only on this failure path (the index keeps its sentence, not the cause alone)
        string why;
        try { CorpusRulebook.LoadCorpus(path); why = "houseCARL could not build its field index from it"; }
        catch (Exception ex) { why = string.Join(" ", ex.Message.Split('\n', '\r').Select(s => s.Trim()).Where(s => s.Length > 0)).TrimEnd('.'); }
        return $"{program}: houseCARL's rulebook {path} ({source}) could not be read ({why}), so {lost}; run scripts\\build.ps1 -Rulebook to make it again, or set WB_CORPUS to a readable corpus.json.";
    }
}
