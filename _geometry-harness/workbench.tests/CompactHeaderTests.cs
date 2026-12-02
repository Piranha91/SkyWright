using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Xunit;

namespace WorkbenchTests;

/// <summary>Compaction changes record numbers and light-plugin state, not the author's metadata.</summary>
public sealed class CompactHeaderTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-compact-header-" + Guid.NewGuid().ToString("N"));
    readonly ModKey _key = ModKey.FromFileName("Metadata.esp");

    public CompactHeaderTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Compaction_preserves_author_and_description_in_place_and_in_a_new_file(bool inPlace, bool esl)
    {
        var source = Path.Combine(_root, _key.FileName.String);
        var mod = new SkyrimMod(_key, SkyrimRelease.SkyrimSE);
        const string author = "  Original author  ";
        const string description = "Original description.\r\nSecond line with trailing spaces.  ";
        mod.ModHeader.Author = author;
        mod.ModHeader.Description = description;
        var oldKey = new FormKey(_key, 0x1800);
        var newKey = new FormKey(_key, 0x800);
        mod.Statics.Add(new Static(oldKey, SkyrimRelease.SkyrimSE) { EditorID = "KeepThisRecord" });
        mod.BeginWrite.ToPath(source).WithNoLoadOrder().Write();
        var original = File.ReadAllBytes(source);
        var output = inPlace ? source : Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "copy")).FullName, _key.FileName.String);

        var result = WritePatchBuilder.CompactBuild(source, _key, new Dictionary<FormKey, FormKey> { [oldKey] = newKey },
            _ => null, output, esl, 0x800, dataDir: null, isFaction: _ => false);

        Assert.True(result.Success, result.Error);
        using var back = SkyrimMod.CreateFromBinaryOverlay(output, SkyrimRelease.SkyrimSE);
        Assert.Equal(author, back.ModHeader.Author);
        Assert.Equal(description, back.ModHeader.Description);
        Assert.Equal(esl, back.IsSmallMaster);
        Assert.Equal(newKey, Assert.Single(back.Statics).FormKey);
        Assert.Equal("KeepThisRecord", Assert.Single(back.Statics).EditorID);
        if (!inPlace) Assert.Equal(original, File.ReadAllBytes(source));
    }
}
