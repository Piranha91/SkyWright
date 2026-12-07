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
            "PlacementExtract.cs", "LoadDoors.cs", "LandHeight.cs", "BaseModel.cs", "EnableState.cs",
            "BaseObjectSwaps.cs", "PluginTextEncoding.cs", "RecordNaming.cs" })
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

    [Theory]
    [InlineData("BaseObjectSwaps.cs")]
    [InlineData("RecordNaming.cs")]
    [InlineData("LoadDoors.cs")]
    public void Stored_fact_helpers_participate_in_the_packaged_source_identity(string changed)
    {
        var assembly = typeof(WorldRead).Assembly;
        var sources = assembly.GetManifestResourceNames().Where(n => n.StartsWith(WorldReadSourceIdentity.ResourcePrefix))
            .ToDictionary(n => n[WorldReadSourceIdentity.ResourcePrefix.Length..], n =>
            {
                using var stream = assembly.GetManifestResourceStream(n)!;
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            });
        Assert.Contains(changed, sources.Keys);
        var libraries = Array.Empty<KeyValuePair<string, string>>();
        string old = WorldReadSourceIdentity.Compute(sources, libraries);
        sources[changed] += "\n// changed stored facts\n";
        Assert.NotEqual(old, WorldReadSourceIdentity.Compute(sources, libraries));
    }

    [Fact]
    public void A_parser_library_another_process_holds_open_for_writing_is_still_read()
    {
        // item 8: a preload started from Mod Organizer 2 could not hash the parser files the running app shares with it.
        // A handle with write access (here this test's own) made the old read-only-share open fail; the library read
        // shares read, write and delete, so the hash is taken as it is.
        var path = Path.Combine(Path.GetTempPath(), "sw-parser-" + Guid.NewGuid().ToString("N") + ".dll");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
        try
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            Assert.Throws<IOException>(() => WorldReadFile.ContentSha(path));            // the old way: a sharing violation
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new byte[] { 1, 2, 3 })).ToLowerInvariant(), WorldReadFile.LibrarySha(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Missing_or_unreadable_parser_inputs_give_the_world_reader_refusal()
    {
        // Includes the actual Assembly.Load failure caught at the same identity boundary as production Create.
        var missing = Assert.Throws<WorldReadException>(() => WorldReadSourceIdentity.ReadInput(() =>
            System.Reflection.Assembly.Load("SkyWright.Missing.Parser." + Guid.NewGuid().ToString("N"))));
        Assert.IsType<FileNotFoundException>(missing.InnerException);
        foreach (var failure in new Exception[] { new FileLoadException("one\r\nfile."), new UnauthorizedAccessException("denied."), new BadImageFormatException("bad image.") })
        {
            var error = Assert.Throws<WorldReadException>(() => WorldReadSourceIdentity.ReadInput<string>(() => throw failure));
            Assert.Same(failure, error.InnerException);
            Assert.DoesNotContain('\n', error.Message);
        }
        // the sentence names the failure itself, not only that something failed (item 8)
        Assert.StartsWith("The world reader could not read its parser files (Could not load file or assembly 'SkyWright.Missing.Parser.", missing.Message);
        Assert.EndsWith("); retry, and if it fails again, rebuild the complete SkyWright package.", missing.Message);
        Assert.Equal("The world reader could not read its parser files (one file); retry, and if it fails again, rebuild the complete SkyWright package.",
                     Assert.Throws<WorldReadException>(() => WorldReadSourceIdentity.ReadInput<string>(() => throw new FileLoadException("one\r\nfile."))).Message);
        Assert.DoesNotContain('\n', missing.Message);
        Assert.Throws<OperationCanceledException>(() => WorldReadSourceIdentity.ReadInput<string>(() => throw new OperationCanceledException()));
    }
}
