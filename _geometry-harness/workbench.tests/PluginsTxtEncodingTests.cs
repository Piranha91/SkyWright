using System.Text;
using SkyWright.Core;
using Xunit;

namespace WorkbenchTests;

/// <summary>
/// MO2 writes plugins.txt in the system ANSI code page, so a non-ASCII plugin name arrives as that page's bytes (cp1252
/// on a Western Windows), not UTF-8; loadorder.txt is UTF-8. The order is read through the public boundary,
/// <see cref="Mo2LoadOrder.Build"/> and <see cref="Mo2LoadOrder.ReadComposition"/>: a misdecoded name would drop out of
/// the order, and an unticked one would be read as force-loaded. A file that is valid UTF-8 still reads as UTF-8; a name
/// that decodes in neither is refused in one sentence naming the file. Adapted from houseCARL's PluginsTxtEncodingTests
/// (upstream 2e62fea8..e0772796).
/// </summary>
[Trait("tier", "unit")]
public sealed class PluginsTxtEncodingTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-plugins-encoding-" + Guid.NewGuid().ToString("N"));
    string Profile => Path.Combine(_root, "profiles", "Default");
    string Mods => Path.Combine(_root, "mods");
    string Data => Path.Combine(_root, "Data");

    public PluginsTxtEncodingTests()
    {
        Directory.CreateDirectory(Profile);
        Directory.CreateDirectory(Path.Combine(Mods, "ModA"));
        Directory.CreateDirectory(Data);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>The host's ANSI page, as MO2 writes with it; null where the system page is UTF-8 (65001), which the
    /// code-page provider leaves to the built-in UTF-8.</summary>
    static Encoding? HostAnsi => CodePagesEncodingProvider.Instance.GetEncoding(0);

    static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Names for the host's own ANSI page, first ones first: on a Windows-1252 host the pair is Café.esp and Épée.esp.
    // Every Windows ANSI page (874, 932, 936, 949, 950, 1250-1258) spells at least two of them.
    static readonly string[] HostNames =
    [
        "Café.esp", "Épée.esp", "Œuvre.esp", "Rüstung.esp", "Броня.esp", "Меч.esp", "鎧.esp", "剣.esp", "劍.esp",
        "Ξίφος.esp", "Ασπίδα.esp", "חרב.esp", "מגן.esp", "ดาบ.esp", "โล่.esp",
    ];

    /// <summary>The profile: ModA provides both plugins, loadorder.txt (UTF-8, as MO2 writes it) lists both, and
    /// plugins.txt ticks the first and leaves the second unticked, written as <paramref name="pluginsBytes"/>.</summary>
    void Stage(string ticked, string unticked, byte[] pluginsBytes)
    {
        File.WriteAllBytes(Path.Combine(Mods, "ModA", ticked), []);
        File.WriteAllBytes(Path.Combine(Mods, "ModA", unticked), []);
        File.WriteAllText(Path.Combine(Profile, "modlist.txt"), "# header\r\n+ModA\r\n", Utf8NoBom);
        File.WriteAllText(Path.Combine(Profile, "loadorder.txt"), $"# header\r\n{ticked}\r\n{unticked}\r\n", Utf8NoBom);
        File.WriteAllBytes(Path.Combine(Profile, "plugins.txt"), pluginsBytes);
    }

    static byte[] PluginsTxt(Encoding encoding, string ticked, string unticked, bool bom = false)
        => [.. bom ? encoding.GetPreamble() : [], .. encoding.GetBytes($"# header\r\n*{ticked}\r\n{unticked}\r\n")];

    /// <summary>The ticked plugin is in the order at its real path and the unticked one is out, through both public reads.</summary>
    void AssertTicks(string ticked, string unticked)
    {
        var order = Mo2LoadOrder.Build(Profile, Mods, Data);
        Assert.Equal(new[] { Path.Combine(Mods, "ModA", ticked) }, order.OrderedPaths);
        Assert.Equal(1, order.ActiveCount);
        Assert.Empty(order.Warnings);

        var comp = Mo2LoadOrder.ReadComposition(Profile);
        Assert.Equal(new[] { ticked }, comp.ActivePluginNames);
        Assert.Equal(new[] { unticked }, comp.InactivePluginNames);
        Assert.Empty(comp.ImplicitPluginNames);   // a misread unticked name would land here: force-loaded
    }

    /// <summary>The names the host's page can spell, the first two of <see cref="HostNames"/> that round-trip.</summary>
    static (string Ticked, string Unticked, Encoding Page) HostPair()
    {
        var page = HostAnsi ?? Utf8NoBom;
        var names = HostNames.Where(n => page.GetString(page.GetBytes(n)) == n).ToArray();
        Assert.True(names.Length >= 2, $"no two test names fit code page {page.CodePage}");
        return (names[0], names[1], page);
    }

    // The fault: on a Windows-1252 host this is Café.esp and Épée.esp written in Windows-1252.
    [Fact]
    public void AnsiPluginsTxtKeepsItsNonAsciiNames()
    {
        var (ticked, unticked, page) = HostPair();
        Stage(ticked, unticked, PluginsTxt(page, ticked, unticked));
        AssertTicks(ticked, unticked);
    }

    [Fact]
    public void Utf8PluginsTxtWithoutBomKeepsItsNames()
    {
        Stage("Café.esp", "Épée.esp", PluginsTxt(Utf8NoBom, "Café.esp", "Épée.esp"));
        AssertTicks("Café.esp", "Épée.esp");
    }

    [Fact]
    public void Utf8PluginsTxtWithBomKeepsItsNames()
    {
        // the three BOM bytes written out: UTF8Encoding's own preamble depends on how it was made
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. PluginsTxt(Utf8NoBom, "Café.esp", "Épée.esp")];
        Stage("Café.esp", "Épée.esp", bytes);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'#' }, File.ReadAllBytes(Path.Combine(Profile, "plugins.txt"))[..4]);
        AssertTicks("Café.esp", "Épée.esp");
    }

    [Fact]
    public void AsciiPluginsTxtKeepsItsNames()
    {
        Stage("Plain.esp", "Other.esp", PluginsTxt(Encoding.ASCII, "Plain.esp", "Other.esp"));
        AssertTicks("Plain.esp", "Other.esp");
    }

    // A UTF-16 BOM names the file's encoding, as Notepad's "Unicode" save writes it.
    [Fact]
    public void Utf16PluginsTxtKeepsItsNames()
    {
        Stage("Café.esp", "Épée.esp", PluginsTxt(Encoding.Unicode, "Café.esp", "Épée.esp", bom: true));
        AssertTicks("Café.esp", "Épée.esp");
    }

    // The other BOMs that name the encoding: UTF-16 big-endian and UTF-32 little-endian (whose BOM starts with UTF-16 LE's).
    [Fact]
    public void Utf16BigEndianPluginsTxtKeepsItsNames()
    {
        Stage("Café.esp", "Épée.esp", PluginsTxt(Encoding.BigEndianUnicode, "Café.esp", "Épée.esp", bom: true));
        AssertTicks("Café.esp", "Épée.esp");
    }

    [Fact]
    public void Utf32PluginsTxtKeepsItsNames()
    {
        Stage("Café.esp", "Épée.esp", PluginsTxt(Encoding.UTF32, "Café.esp", "Épée.esp", bom: true));
        Assert.Equal(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }, File.ReadAllBytes(Path.Combine(Profile, "plugins.txt"))[..4]);
        AssertTicks("Café.esp", "Épée.esp");
    }

    // A BOM names the encoding, so a body malformed in it is refused in a sentence naming that encoding: a lone UTF-16
    // high surrogate, and a UTF-32 value past U+10FFFF.
    [Theory]
    [InlineData(1200, "UTF-16 little-endian")]
    [InlineData(12000, "UTF-32 little-endian")]
    public void AMalformedBodyAfterAUnicodeBomNamesThatEncoding(int codePage, string named)
    {
        var encoding = Encoding.GetEncoding(codePage);
        byte[] bad = codePage == 1200 ? [0x00, 0xD8, 0x41, 0x00] : [0x00, 0x00, 0x11, 0x00];
        Stage("Plain.esp", "Other.esp",
            [.. encoding.GetPreamble(), .. encoding.GetBytes("# header\r\n*Plain.esp\r\n*Caf"), .. bad, .. encoding.GetBytes(".esp\r\nOther.esp\r\n")]);

        var message = Refused().Message;
        Assert.Contains($"byte-order mark of {named}", message);
        Assert.Contains($"not valid {named}", message);
    }

    // A UTF-8 BOM ahead of ANSI bytes is skipped, not taken as the file's encoding.
    [Fact]
    public void Utf8BomBeforeAnsiBytesKeepsTheAnsiNames()
    {
        var (ticked, unticked, page) = HostPair();
        Stage(ticked, unticked, [.. Encoding.UTF8.GetPreamble(), .. PluginsTxt(page, ticked, unticked)]);
        AssertTicks(ticked, unticked);
    }

    /// <summary>A byte that is not UTF-8 on its own and that the host's page does not assign: <c>C1</c> true when the
    /// page's best fit turns it into a C1 control (Windows-1252: 0x81), false when it does not decode at all; 0x81,
    /// undecodable, where the system page is UTF-8.</summary>
    static (byte Byte, bool C1) UnassignedByte()
    {
        if (HostAnsi is not { } page) return (0x81, false);
        var strict = CodePagesEncodingProvider.Instance.GetEncoding(page.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;
        for (int b = 0x80; b <= 0xFF; b++)
        {
            try { if (strict.GetString([(byte)b]) is [var c] && c is >= '\u0080' and <= '\u009F') return ((byte)b, true); }
            catch (DecoderFallbackException) { return ((byte)b, false); }
        }
        throw new Xunit.Sdk.XunitException($"code page {page.CodePage} assigns every byte, so no name fails to decode in it");
    }

    /// <summary>Both public reads refuse the staged profile with the same message: one sentence naming plugins.txt.</summary>
    InvalidDataException Refused()
    {
        var build = Assert.Throws<InvalidDataException>(() => Mo2LoadOrder.Build(Profile, Mods, Data));
        var read = Assert.Throws<InvalidDataException>(() => Mo2LoadOrder.ReadComposition(Profile));
        Assert.Equal(build.Message, read.Message);
        Assert.Contains(Path.Combine(Profile, "plugins.txt"), build.Message);
        Assert.Single(build.Message.Split(". ", StringSplitOptions.RemoveEmptyEntries));   // one sentence
        return build;
    }

    // A name holding a byte the host's page does not assign: refused in one sentence naming plugins.txt and the line,
    // never a dropped or garbled name. On a single-byte page the byte decodes to a C1 control and the sentence says the
    // name holds a control character; where the byte does not decode at all, it says the file is in neither encoding.
    [Fact]
    public void ANameWithAnUnassignedByteIsRefusedInOneSentence()
    {
        var (b, c1) = UnassignedByte();
        Stage("Plain.esp", "Other.esp", [.. Encoding.ASCII.GetBytes("# header\r\n*Plain.esp\r\n*Caf"), b, .. Encoding.ASCII.GetBytes(".esp\r\nOther.esp\r\n")]);

        var message = Refused().Message;
        Assert.Contains("line 3", message);
        Assert.Contains(c1 ? "control character" : "neither UTF-8 nor", message);
    }

    // The control-character rule is about names: a comment line holding such a byte is ignored, as every comment is.
    // Branched by host, both branches asserted: where the page's best fit turns the byte into a C1 control (Windows-1252
    // and the other single-byte pages), the file loads; where the byte does not decode at all (a system page of UTF-8,
    // 65001, or a page with no such mapping), the file cannot be decoded, and the refusal names line 1.
    [Fact]
    public void ACommentLineWithAControlCharacterDoesNotRefuseTheFile()
    {
        var (b, c1) = UnassignedByte();
        Stage("Plain.esp", "Other.esp", [.. Encoding.ASCII.GetBytes("# header "), b, .. Encoding.ASCII.GetBytes("\r\n*Plain.esp\r\nOther.esp\r\n")]);
        if (c1)
            AssertTicks("Plain.esp", "Other.esp");
        else
        {
            var message = Refused().Message;
            Assert.Contains("line 1", message);
            Assert.Contains("neither UTF-8 nor", message);
        }
    }
}
