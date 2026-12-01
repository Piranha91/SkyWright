using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PageText;

/// <summary>Markup cleanup and lossless passage indexing only: no interpretation of an author's words.</summary>
public static class PageWords
{
    const RegexOptions IC = RegexOptions.IgnoreCase;
    public sealed record Passage(string id, int start, int end, string text);

    public static string Clean(string raw)
    {
        // The archive's JSON decoder already handles escapes. Literal backslashes are author text.
        var text = raw;
        text = Regex.Replace(text, @"\[(img|youtube|video|media|embed)\b[^\]]*\].*?\[/\1\]", " ", IC | RegexOptions.Singleline);
        text = Regex.Replace(text, @"\[url\b[^\]]*\](.*?)\[/url\]", "$1", IC | RegexOptions.Singleline);
        text = Regex.Replace(text, @"\[\*\]", "\n• ", IC);
        text = Regex.Replace(text, @"\[/\*\]", "", IC);
        text = Regex.Replace(text, @"\[/?(?:h[1-6]|p|list)\b[^\]]*\]", "\n", IC);
        // A closed markup list leaves bracketed words such as [ESL] and [Optional] intact.
        text = Regex.Replace(text, @"\[/?(?:b|i|u|s|strike|color|size|font|quote|spoiler|code|center|left|right|align|table|tr|td|th|sup|sub)(=[^\]]*)?\]", "", IC);
        text = Regex.Replace(text, @"<\s*br\s*/?>", "\n", IC);
        text = Regex.Replace(text, @"<\s*/?\s*(p|div|li|ul|ol|h[1-6]|tr|table)\b[^>]*>", "\n", IC);
        text = Regex.Replace(text, @"<[^>]+>", "", RegexOptions.Singleline);
        text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"[ \t]+", " ");
        text = Regex.Replace(text, @" *\n *", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Offsets count Unicode code points, as Python strings do, not UTF-16 code units.
    /// Each line is a passage, with its trailing separators: concatenation recreates every cleaned character once.</summary>
    public static IReadOnlyList<Passage> Passages(string text)
    {
        var passages = new List<Passage>();
        int offset = 0, at = 0;
        while (at < text.Length)
        {
            int end = text.IndexOf('\n', at);
            if (end < 0) end = text.Length;
            else { end++; while (end < text.Length && text[end] == '\n') end++; }
            string part = text[at..end];
            int length = 0;
            foreach (var rune in part.EnumerateRunes()) length++;
            passages.Add(new Passage($"p{passages.Count + 1:D6}", offset, offset + length, part));
            offset += length;
            at = end;
        }
        return passages;
    }
}
