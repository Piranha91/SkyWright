using System.Text.Json;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Patch;
using Xunit;

namespace WorkbenchTests;

public sealed class NavEditOwnedWriteTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "skywright-navwrite-" + Guid.NewGuid().ToString("N"));
    const SkyrimRelease Release = SkyrimRelease.SkyrimSE;

    public NavEditOwnedWriteTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    SkyrimMod NewMod() => new(new ModKey("NavWrite" + Guid.NewGuid().ToString("N"), ModType.Plugin), Release);
    string PathOf(SkyrimMod mod) => Path.Combine(_root, mod.ModKey.FileName.String);
    static SkyrimMod Read(string path) => SkyrimMod.CreateFromBinary(path, Release, PluginTextEncoding.ReadFor(path));

    string Write(SkyrimMod mod, bool utf8 = false, params ISkyrimModGetter[] masters)
    {
        mod.ModHeader.Stats.NextFormID = 0x901;
        var path = PathOf(mod);
        mod.BeginWrite.ToPath(path).WithLoadOrder(masters).NoNextFormIDProcessing()
            .WithEmbeddedEncodings(utf8 ? PluginTextEncoding.Utf8Bundle : PluginTextEncoding.LegacyBundle).Write();
        return path;
    }

    SkyrimMod Item(string text)
    {
        var mod = NewMod();
        mod.MiscItems.Add(new MiscItem(new FormKey(mod.ModKey, 0x900), Release) { EditorID = "NavWriteItem", Name = text });
        return mod;
    }

    void NoStage() => Assert.False(Directory.Exists(Path.Combine(_root, ".housecarl-tmp")));

    [Theory]
    [InlineData("Plain text", false)]
    [InlineData("café", false)]
    [InlineData("漢字", true)]
    public void Unchanged_text_and_plugin_bytes_survive_the_rewrite(string text, bool utf8)
    {
        var path = Write(Item(text), utf8);
        var before = File.ReadAllBytes(path);
        var patch = Read(path);
        WriteEngine.RewriteWithMasters(patch, Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(text, Read(path).MiscItems.Single().Name!.String);
        NoStage();
    }

    [Fact]
    public void A_legacy_patch_stays_legacy_when_its_master_is_utf8()
    {
        var master = Item("漢字");
        var masterPath = Write(master, utf8: true);
        master = Read(masterPath); // resolves this master's UTF-8 lane
        var patch = NewMod();
        patch.MiscItems.Add(new MiscItem(master.MiscItems.Single().FormKey, Release) { Name = "café" });
        var path = Write(patch, false, master);
        var before = File.ReadAllBytes(path);
        patch = Read(path);
        Assert.True(PluginTextEncoding.NewFileIsUtf8(patch)); // a new-file policy would change these bytes
        Assert.False(PluginTextEncoding.InPlaceIsUtf8(path));
        WriteEngine.RewriteWithMasters(patch, new[] { master }, Array.Empty<ModKey>(), path);
        Assert.Equal(before, File.ReadAllBytes(path));
        NoStage();
    }

    [Fact]
    public void Extra_masters_are_ordered_deduplicated_and_keep_referenced_masters_and_the_id_floor()
    {
        var first = Item("referenced");
        var second = NewMod();
        var patch = Item("local");
        patch.MiscItems.Add(new MiscItem(first.MiscItems.Single().FormKey, Release) { Name = "override" });
        var path = Write(patch, false, first, second);
        patch = Read(path);
        patch.ModHeader.Stats.NextFormID = 1;
        WriteEngine.RewriteWithMasters(patch, new[] { first, second }, new[] { second.ModKey, second.ModKey }, path);
        var back = Read(path);
        Assert.Equal(new[] { first.ModKey, second.ModKey }, back.ModHeader.MasterReferences.Select(x => x.Master));
        Assert.Equal(0x901u, back.ModHeader.Stats.NextFormID);
        Assert.Equal(2, back.MiscItems.Count);
        var once = File.ReadAllBytes(path);
        WriteEngine.RewriteWithMasters(back, new[] { first, second }, new[] { second.ModKey }, path);
        Assert.Equal(once, File.ReadAllBytes(path));
        NoStage();
    }

    [Fact]
    public void Missing_master_refuses_without_changing_the_target()
    {
        var path = Write(Item("unchanged"));
        var before = File.ReadAllBytes(path);
        var error = Assert.Throws<WriteEngine.MissingRewriteMastersException>(() => WriteEngine.RewriteWithMasters(Read(path), Array.Empty<ISkyrimModGetter>(),
            new[] { new ModKey("Missing", ModType.Master) }, path));
        Assert.Contains("Missing.esm", error.Message);
        Assert.Equal(new[] { new ModKey("Missing", ModType.Master) }, error.Masters);
        Assert.Equal(before, File.ReadAllBytes(path));
        NoStage();
    }

    [Fact]
    public void Localized_and_misnamed_targets_refuse_before_staging()
    {
        var path = Write(Item("unchanged"));
        var before = File.ReadAllBytes(path);
        var patch = Read(path);
        patch.UsingLocalization = true;
        Assert.Throws<LocalizedTargetUnsupportedException>(() => WriteEngine.RewriteWithMasters(patch,
            Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path));
        Assert.Throws<InvalidOperationException>(() => WriteEngine.RewriteWithMasters(NewMod(),
            Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path));
        Assert.Equal(before, File.ReadAllBytes(path));
        NoStage();
    }

    [Fact]
    public void A_rewrite_never_creates_a_missing_target()
    {
        var patch = Item("missing");
        var path = PathOf(patch);
        Assert.Throws<FileNotFoundException>(() => WriteEngine.RewriteWithMasters(patch,
            Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path));
        Assert.False(File.Exists(path));
        NoStage();
    }

    [Fact]
    public void A_failed_commit_preserves_the_target_and_cleans_the_stage()
    {
        var path = Write(Item("unchanged"));
        var before = File.ReadAllBytes(path);
        var patch = Read(path);
        patch.MiscItems.Single().Name = "changed";
        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.NotNull(Record.Exception(() => WriteEngine.RewriteWithMasters(patch,
                Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path)));
            Assert.Equal(before, File.ReadAllBytes(path));
            NoStage();
        }
    }

    [Fact]
    public void An_unspellable_edit_cannot_promote_an_existing_legacy_patch_to_utf8()
    {
        var path = Write(Item("café"));
        var before = File.ReadAllBytes(path);
        var patch = Read(path);
        patch.MiscItems.Single().Name = "漢字";
        Assert.NotNull(Record.Exception(() => WriteEngine.RewriteWithMasters(patch,
            Array.Empty<ISkyrimModGetter>(), Array.Empty<ModKey>(), path)));
        Assert.Equal(before, File.ReadAllBytes(path));
        NoStage();
    }

    [Fact]
    public void Compose_mapping_preserves_nested_values_and_uses_the_shared_path_and_default_verb_rules()
    {
        var input = JsonSerializer.Deserialize<StructInput>("""
            {"type":"NavigationMapInfo","fields":{"Unknown":"32"},"ctor_args":["arg"],
             "sets":[{"path":" . Parent .. Cell . ","verb":" ","value":"000900:Skyrim.esm"},
                     {"path":"Island","compose":{"type":"IslandData","sets":[{"path":"Min","value":"1,2,3"}]}}]}
            """, HousecarlCalls.ArgumentOptions)!;
        var spec = input.ToSpec("test", out var error);
        Assert.Null(error);
        Assert.Equal("NavigationMapInfo", spec!.Type);
        Assert.Equal("32", spec.Fields!["Unknown"]);
        Assert.Equal(new[] { "arg" }, spec.CtorArgs);
        Assert.Equal(new[] { "Parent", "Cell" }, spec.Sets![0].Path);
        Assert.Equal(WriteTools.SplitFieldPath(" . Parent .. Cell . "), spec.Sets[0].Path);
        Assert.Equal("Set", spec.Sets[0].Verb);
        Assert.Equal("000900:Skyrim.esm", spec.Sets[0].Value);
        Assert.Equal("1,2,3", spec.Sets[1].Struct!.Sets!.Single().Value);
        Assert.Equal("Set", spec.Sets[1].Struct!.Sets!.Single().Verb);
    }

    [Fact]
    public void Compose_mapping_keeps_empty_sets_and_names_invalid_type_or_nested_path()
    {
        Assert.Null(new StructInput { Type = "Arm", Sets = Array.Empty<NestedSet>() }.ToSpec("test", out var valid)!.Sets);
        Assert.Null(valid);
        Assert.Null(new StructInput { Type = " " }.ToSpec("test", out var typeError));
        Assert.Contains("compose.type", typeError);
        var bad = new StructInput { Type = "Arm", Sets = new[] { new NestedSet { Path = " " } } };
        Assert.Null(bad.ToSpec("test", out var pathError));
        Assert.Contains("path", pathError);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StructInput>("""{"type":"Arm","sets":42}""",
            HousecarlCalls.ArgumentOptions));
    }
}
