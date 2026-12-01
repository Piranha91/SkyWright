using SkyWright.Patch;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class Mo2PathComparisonTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Recognising_a_known_profile_preserves_its_instance_spelling(bool forward)
    {
        using var w = new TiltedRefWorld();
        string instance = forward ? w.Instance.Replace('\\', '/') : w.Instance;
        var found = ProfileReader.Parse(Path.Combine(w.Instance, "profiles", "Default"), instance);
        Assert.NotNull(found);
        Assert.Equal(instance, found.Value.Instance);
        Assert.Equal("Default", found.Value.Profile);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Patch_mod_entry_is_a_name_for_either_slash_spelling(bool forward, bool relocated)
    {
        using var w = new TiltedRefWorld();
        string mods = Path.Combine(relocated ? w.Root : w.Instance, relocated ? "separate-mods" : "mods");
        if (relocated) File.AppendAllText(Path.Combine(w.Instance, "ModOrganizer.ini"), "\n[Settings]\nmod_directory=" + mods.Replace('\\', '/') + "\n");
        string instance = forward ? w.Instance.Replace('\\', '/') : w.Instance;
        Assert.Equal("Patch Mod", Recheck.ModsEntry(Path.Combine(mods, "Patch Mod"), instance));
        string outside = Path.Combine(w.Root, "outside");
        Assert.Equal(Path.GetFullPath(outside), Recheck.ModsEntry(outside, instance));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Explicit_overwrite_agrees_with_the_same_default_folder(bool forward, bool calls)
    {
        using var w = new TiltedRefWorld();
        string overwrite = Path.Combine(w.Instance, "overwrite");
        Directory.CreateDirectory(overwrite);
        string instance = forward ? w.Instance.Replace('\\', '/') : w.Instance;
        string spelledOverwrite = forward ? overwrite.Replace('\\', '/') : overwrite;
        using IDisposable service = calls
            ? HousecarlCalls.Open(w.DataDir, Path.Combine(w.Instance, "mods"), Path.Combine(w.Instance, "profiles", "Default"),
                Path.Combine(w.Root, "reader"), TestCorpus.Path, instanceRoots: [instance], overwriteDir: spelledOverwrite)
            : LoadOrderService.WithExplicitPaths(w.DataDir, Path.Combine(w.Instance, "mods"), Path.Combine(w.Instance, "profiles", "Default"),
                0, new SkyWright.Core.UserConfigStore(Path.Combine(w.Root, "user.json")), instanceRoots: [instance], overwriteDir: spelledOverwrite);
    }
}
