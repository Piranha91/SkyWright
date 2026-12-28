using Xunit;

namespace WorkbenchTests;

/// <summary>Items 21 and 25: a bundle's scene is built on the load order the check measured its arm on (the arm's
/// candidate file, which lists a ticked mod MO2 has switched off), not on the profile's own enabled list.</summary>
public sealed class BundleSceneOrderTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "bundle-scene-order-" + Guid.NewGuid().ToString("N"));

    public BundleSceneOrderTests()
    {
        Directory.CreateDirectory(Path.Combine(dir, "candidates"));
        File.WriteAllText(Path.Combine(dir, "plan.json"),
            """{"reviewArm":"candidate-01","arms":[{"armId":"baseline","candidateFile":"candidate-00-baseline.json"},{"armId":"candidate-01","candidateFile":"candidate-01.json"}]}""");
        File.WriteAllText(Path.Combine(dir, "candidates", "candidate-01.json"), "{}");
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void The_scene_is_built_on_the_review_arms_candidate_file()
    {
        var rest = new List<string> { "--instance", "X:\\Lab", "--profile", "Test Drive" };
        var (label, missing) = Workbench.Program.SceneOrder(dir, "candidate-01", rest);
        Assert.Null(missing);
        Assert.Equal("the check's load order", label);
        Assert.Equal(new[] { "--instance", "X:\\Lab", "--profile", "Test Drive", "--order", Path.Combine(dir, "candidates", "candidate-01.json") }, rest);
    }

    [Fact]
    public void A_missing_candidate_file_falls_back_to_the_profile_and_says_why()
    {
        var rest = new List<string> { "--profile", "Test Drive" };
        var (label, missing) = Workbench.Program.SceneOrder(dir, "baseline", rest);
        Assert.Equal("the bundle's profile", label);
        Assert.Equal("The load order file these results were made from (candidate-00-baseline.json) is not in their candidates folder, so a clash in them cannot be checked again after a fix; what the scan found stands, and its NPC warnings can still be compared with a new scan; put the file back there or scan again.", missing);
        Assert.Equal(new[] { "--profile", "Test Drive" }, rest);
    }

    [Fact]
    public void A_plan_with_no_arms_falls_back_to_the_profile_and_says_why()
    {
        File.WriteAllText(Path.Combine(dir, "plan.json"), """{"reviewArm":"baseline"}""");
        var rest = new List<string>();
        var (label, missing) = Workbench.Program.SceneOrder(dir, "baseline", rest);
        Assert.Equal("the bundle's profile", label);
        Assert.Equal("These results do not name the load order file they were made from (their plan.json has none for 'baseline'), so a clash in them cannot be checked again after a fix; what the scan found stands, and its NPC warnings can still be compared with a new scan; scan again to make complete results.", missing);
        Assert.Empty(rest);
    }

    [Fact]
    public void An_order_given_on_the_command_line_is_kept()
    {
        var rest = new List<string> { "--order", "mine.json" };
        var (label, missing) = Workbench.Program.SceneOrder(dir, "candidate-01", rest);
        Assert.Null(missing);
        Assert.Equal("the given load order", label);
        Assert.Equal(new[] { "--order", "mine.json" }, rest);
    }
}

/// <summary>Items 21 and 25: the Edits status says when a patch will need a plugin MO2 has switched off as a master.</summary>
public sealed class PatchMastersTests
{
    static readonly SkyWright.Core.Mo2Composition Profile = new(
        new[] { "Capital Whiterun Expansion" }, new[] { "Skyrim Sewers 4" },
        new[] { "Skyrim.esm", "SurWR.esp", "SkyrimSewers.esp" },
        new HashSet<string> { "SurWR.esp" }, new[] { "SkyrimSewers.esp" }, new[] { "Skyrim.esm" });

    [Fact]
    public void A_plugin_the_profile_switched_off_is_named_and_the_others_are_not()
    {
        var off = Workbench.PatchMasters.OffInProfile(new[] { "Skyrim.esm", "surwr.esp", "SkyrimSewers.esp" }, Profile);
        Assert.Equal(new[] { "SkyrimSewers.esp" }, off);
        var sewers = Mutagen.Bethesda.Plugins.FormKey.Factory("036228:SkyrimSewers.esp");
        var tower = Mutagen.Bethesda.Plugins.FormKey.Factory("259CA7:SurWR.esp");
        Assert.Equal("the patch needs SkyrimSewers.esp as a master, and profile 'Test Drive' has it switched off: enable it in MO2 before playing",
                     Workbench.PatchMasters.Note(new[] { tower, sewers, sewers }, off, "Test Drive"));
        Assert.Null(Workbench.PatchMasters.Note(new[] { tower }, off, "Test Drive"));
    }

    [Fact]
    public void B11_a_plugin_checked_in_plugins_txt_that_loadorder_txt_does_not_list_is_off_before_and_after_the_write()
    {
        // plugins.txt checks Ghost.esp, loadorder.txt does not list it: the profile does not load it (R84's rule), and the
        // check before the write says so as the one after it does
        var ghost = new SkyWright.Core.Mo2Composition(new[] { "Ghost" }, Array.Empty<string>(), new[] { "Skyrim.esm", "SurWR.esp" },
                                                      new HashSet<string> { "SurWR.esp", "Ghost.esp" }, Array.Empty<string>(), new[] { "Skyrim.esm" });
        Assert.Equal(new[] { "Ghost.esp" }, Workbench.PatchMasters.OffInProfile(new[] { "Skyrim.esm", "SurWR.esp", "Ghost.esp" }, ghost));
        Assert.DoesNotContain("Ghost.esp", SkyWright.Core.ProfilePlugins.Loads(ghost));
    }
}
