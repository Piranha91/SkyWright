using System.Text;
using SkyWright.Core;
using Xunit;

namespace WorkbenchTests;

public sealed class ProfileFileEncodingTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-profile-encoding-" + Guid.NewGuid().ToString("N"));
    public ProfileFileEncodingTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("modlist.txt")]
    [InlineData("loadorder.txt")]
    public void Invalid_utf8_refuses_without_replacing_a_name(string file)
    {
        File.WriteAllBytes(Path.Combine(_root, file), [0x2B, 0xC3, 0x28, 0x0A]);
        var ex = Assert.Throws<InvalidOperationException>(() => Mo2LoadOrder.ReadComposition(_root));
        Assert.Contains(file, ex.Message);
        Assert.Contains("UTF-8", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unicode_names_survive_existing_utf8_and_bom_profiles(bool utf16)
    {
        Encoding encoding = utf16 ? new UnicodeEncoding(false, true, true) : new UTF8Encoding(true, true);
        File.WriteAllText(Path.Combine(_root, "modlist.txt"), "+café-日本\n", encoding);
        File.WriteAllText(Path.Combine(_root, "loadorder.txt"), "café-日本.esp\n", encoding);
        var c = Mo2LoadOrder.ReadComposition(_root);
        Assert.Equal(new[] { "café-日本" }, c.EnabledMods);
        Assert.Equal(new[] { "café-日本.esp" }, c.OrderedPluginNames);
    }
}
