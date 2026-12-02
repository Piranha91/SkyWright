using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Xunit;

namespace WorkbenchTests;

/// <summary>Compaction changes record numbers and light-plugin state, not the author's metadata; one over its source is a
/// write into the modder's plugin, so its description also ends with SkyWright's note (PluginEditNote), as in every other lane.</summary>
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

        var day = DateTime.Now;
        var result = WritePatchBuilder.CompactBuild(source, _key, new Dictionary<FormKey, FormKey> { [oldKey] = newKey },
            _ => null, output, esl, 0x800, dataDir: null, isFaction: _ => false);
        var end = DateTime.Now;

        Assert.True(result.Success, result.Error);
        Assert.Null(result.NoNote);
        using var back = SkyrimMod.CreateFromBinaryOverlay(output, SkyrimRelease.SkyrimSE);
        Assert.Equal(author, back.ModHeader.Author);
        // in place: the author's text whole, then the note on a line of its own; a new copy changes no plugin of the modder's
        if (inPlace) Assert.Contains(back.ModHeader.Description, new[] { day, end }.Select(d => description + "\r\n" + PluginEditNote.Line(d)));
        else Assert.Equal(description, back.ModHeader.Description);
        Assert.Equal(esl, back.IsSmallMaster);
        Assert.Equal(newKey, Assert.Single(back.Statics).FormKey);
        Assert.Equal("KeepThisRecord", Assert.Single(back.Statics).EditorID);
        if (!inPlace) Assert.Equal(original, File.ReadAllBytes(source));
    }

    [Fact]
    public void A_compaction_in_place_with_no_room_for_the_note_keeps_the_description_and_says_so()
    {
        var source = Path.Combine(_root, _key.FileName.String);
        var mod = new SkyrimMod(_key, SkyrimRelease.SkyrimSE);
        var description = new string('d', 490);
        mod.ModHeader.Author = "Original author";
        mod.ModHeader.Description = description;
        var oldKey = new FormKey(_key, 0x1800);
        mod.Statics.Add(new Static(oldKey, SkyrimRelease.SkyrimSE) { EditorID = "KeepThisRecord" });
        mod.BeginWrite.ToPath(source).WithNoLoadOrder().Write();

        var result = WritePatchBuilder.CompactBuild(source, _key, new Dictionary<FormKey, FormKey> { [oldKey] = new FormKey(_key, 0x800) },
            _ => null, source, esl: true, 0x800, dataDir: null, isFaction: _ => false);

        Assert.True(result.Success, result.Error);
        Assert.Equal(PluginEditNote.NoRoom(_key.FileName.String), result.NoNote);
        using var back = SkyrimMod.CreateFromBinaryOverlay(source, SkyrimRelease.SkyrimSE);
        Assert.Equal(description, back.ModHeader.Description);
        Assert.Equal("Original author", back.ModHeader.Author);
        Assert.Equal(new FormKey(_key, 0x800), Assert.Single(back.Statics).FormKey);
    }
}
