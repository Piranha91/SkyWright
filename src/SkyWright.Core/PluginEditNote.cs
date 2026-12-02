using System.Globalization;
using System.Text.RegularExpressions;

namespace SkyWright.Core;

/// <summary>The note SkyWright leaves in a plugin it writes into in place (the owner's ruling, decisions rows 194 and 195):
/// one line at the end of the plugin's own header description (TES4 SNAM), "Edited by SkyWright 2026-12-02.", after the
/// author's text, which is kept whole; a later write replaces that line, never adds a second. The one owner of the line,
/// the room it may take and the sentence when there is none; the limit and where it was read: docs/architecture/write-path.md.</summary>
public static class PluginEditNote
{
    /// <summary>The most a description may take with the note in it, in the plugin's own encoding and with its terminating
    /// zero: 512 bytes, the size SkyWright keeps a description to (its choice, not a limit of the plugin format). No tool documents a limit (Mutagen refuses only past 65,535, xEdit defines none, the Creation Kit's
    /// is not published); of 711 plugins in the lab none carried a longer one, and one carried exactly this many.</summary>
    public const int MaxDescriptionBytes = 512;

    // [0-9], not \d: the line is always written in ASCII digits (Line), and \d would also take other scripts' digits
    static readonly Regex Earlier = new(@"^Edited by SkyWright [0-9]{4}-[0-9]{2}-[0-9]{2}\.$", RegexOptions.CultureInvariant);

    /// <summary>The line for a write on <paramref name="when"/>'s day, always the Gregorian date in ASCII digits whatever
    /// calendar the machine's culture uses (a Thai or Saudi Windows would otherwise write a Buddhist or Hijri year).</summary>
    public static string Line(DateTime when) => "Edited by SkyWright " + when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".";

    /// <summary><paramref name="description"/> with <paramref name="line"/> as its last line: an earlier note there is
    /// replaced, anything else is kept whole and the line goes on a line of its own after it. Null when the result, counted
    /// by <paramref name="byteCount"/> (the plugin's own encoding) plus its terminating zero, would pass
    /// <see cref="MaxDescriptionBytes"/>.</summary>
    public static string? With(string? description, string line, Func<string, int> byteCount)
    {
        string kept;
        if (string.IsNullOrEmpty(description)) kept = "";
        else
        {
            int cut = description.LastIndexOf('\n');
            kept = Earlier.IsMatch(description[(cut + 1)..]) ? description[..(cut + 1)]
                 : description.EndsWith('\n') ? description : description + "\r\n";
        }
        var result = kept + line;
        return byteCount(result) + 1 <= MaxDescriptionBytes ? result : null;
    }

    /// <summary>The most bytes a description may hold and still take the note after any later write: the size, less the
    /// terminating zero, the CRLF before the line and the line itself (its length is the same every day: ASCII, 4-digit year).
    /// A description no longer than this always takes it, whether or not it ends in a line break or an earlier note.</summary>
    public static int RoomForDescription { get; } = MaxDescriptionBytes - 1 - 2 - Line(new DateTime(2000, 1, 1)).Length;

    /// <summary>The sentence when the line does not fit: the description is left as it was and the write stands. True for
    /// every lane that writes in place, including a removal and a referencer a compaction repointed.</summary>
    /// <summary>Whether <paramref name="answer"/> (a write's result text) says <see cref="NoRoom"/> for <paramref name="plugin"/>,
    /// ignoring case: the writer names the file as it resolved it, the caller as it did, and Windows takes both as one file.</summary>
    public static bool SaysNoRoom(string answer, string plugin) => answer.Contains(NoRoom(plugin), StringComparison.OrdinalIgnoreCase);

    public static string NoRoom(string plugin) =>
        $"The note that SkyWright edited {plugin} was not added to its description, because with it the description would pass the {MaxDescriptionBytes} bytes SkyWright keeps a description to; the write is done, and to have the note after the next write, shorten the description in xEdit (File Header) to at most {RoomForDescription} bytes.";
}
