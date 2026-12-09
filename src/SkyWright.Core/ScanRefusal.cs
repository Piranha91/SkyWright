namespace SkyWright.Core;

/// <summary>R103: how runcontrol says it refused, and how the app reads it back. A refusal is one sentence on its own
/// line, after "REFUSED: " (and the stage's name, when a stage refused), and the program then ends with
/// <see cref="Exit"/>. This is the line's one owner: runcontrol writes every refusal through <see cref="Line"/>, and the
/// Start tab reads the sentence back through <see cref="SentenceOf"/> and shows it alone, because a refusal is the
/// scan's answer, not a crash.</summary>
public static class ScanRefusal
{
    /// <summary>The exit code of a program that refused or failed: the Start tab shows it in the crash frame, with the log.</summary>
    public const int Exit = 2;

    /// <summary>B-1: the exit code of a scan that refused the modder's own choices (their ticks, profile, folders, disk):
    /// the scan's answer, which the Start tab shows as its sentence alone. This exit, not the line's text, is the mark.</summary>
    public const int Choice = 4;

    const string Mark = "REFUSED: ";

    /// <summary>The refusal line: "REFUSED: sentence", or "stage: REFUSED: sentence" when a stage refused.</summary>
    public static string Line(string sentence, string? stage = null) => (stage is null ? "" : stage + ": ") + Mark + sentence;

    /// <summary>The sentence of a refusal line written by <see cref="Line"/>; null for any other line.</summary>
    public static string? SentenceOf(string line)
    {
        int at = line.IndexOf(Mark, StringComparison.Ordinal);
        if (at < 0) return null;
        var head = line[..at];
        // nothing before the mark, or one stage name and ": " (a stage is one word: letters, digits, '-', '.', '_')
        if (head.Length > 0 && !(head.EndsWith(": ", StringComparison.Ordinal) && head.Length > 2
                                 && head[..^2].All(c => char.IsLetterOrDigit(c) || c is '-' or '.' or '_')))
            return null;
        var said = line[(at + Mark.Length)..].Trim();
        return said.Length == 0 ? null : said;
    }
}
