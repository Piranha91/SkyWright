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
        Assert.Equal("the bundle does not carry arm 'baseline''s candidate file candidate-00-baseline.json.", missing);
        Assert.Equal(new[] { "--profile", "Test Drive" }, rest);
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
