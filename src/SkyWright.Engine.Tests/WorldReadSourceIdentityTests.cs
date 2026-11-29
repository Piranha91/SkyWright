using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class WorldReadSourceIdentityTests(ITestOutputHelper output)
{
    [Fact]
    public void Actual_key_binds_packaged_reader_sources_without_the_engine_module_id()
    {
        var resources = typeof(WorldRead).Assembly.GetManifestResourceNames();
        foreach (string file in new[] { "WorldRead.cs", "WorldReadFile.cs", "WorldReadSourceIdentity.cs", "WorldGrid.cs",
            "PlacementExtract.cs", "LandHeight.cs", "BaseModel.cs", "EnableState.cs", "PluginTextEncoding.cs" })
            Assert.Contains(WorldReadSourceIdentity.ResourcePrefix + file, resources);
        Assert.Equal(WorldRead.ReaderVersion, WorldRead.EngineVersion);
        Assert.NotEqual(typeof(WorldRead).Module.ModuleVersionId, WorldRead.ReaderVersion);
        Assert.Equal(64, WorldReadSourceIdentity.Fingerprint.Length);
        output.WriteLine("WORLD-READER-SHA " + WorldReadSourceIdentity.Fingerprint);
    }

    [Fact]
    public void Source_edits_and_parser_byte_changes_invalidate_but_line_endings_and_input_order_do_not()
    {
        var sources = new Dictionary<string, string> { ["reader"] = "line1\nline2\n", ["extract"] = "placement rule" };
        var libraries = new Dictionary<string, string> { ["parser"] = new string('a', 64) };
        string first = WorldReadSourceIdentity.Compute(sources, libraries);
        sources["reader"] = "line1\r\nline2\r\n";
        Assert.Equal(first, WorldReadSourceIdentity.Compute(sources.Reverse(), libraries));
        sources["extract"] = "changed placement rule";
        Assert.NotEqual(first, WorldReadSourceIdentity.Compute(sources, libraries));
        sources["extract"] = "placement rule"; libraries["parser"] = new string('b', 64);
        Assert.NotEqual(first, WorldReadSourceIdentity.Compute(sources, libraries));
    }

    [Fact]
    public void Ambiguous_source_identity_is_refused()
    {
        Assert.Throws<ArgumentException>(() => WorldReadSourceIdentity.Compute(new[] {
            KeyValuePair.Create("reader", "one"), KeyValuePair.Create("reader", "two") }, Array.Empty<KeyValuePair<string, string>>()));
        Assert.Throws<InvalidOperationException>(() => WorldReadSourceIdentity.Compute(new[] {
            KeyValuePair.Create("reader", "#if DEBUG\ndifferent parse\n#endif") }, Array.Empty<KeyValuePair<string, string>>()));
    }
}
