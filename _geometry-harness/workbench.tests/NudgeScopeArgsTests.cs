using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The nudge's neighbourhood read (overlapprobe --nudge-scope) reads the world from the app's own prepared files.</summary>
public sealed class NudgeScopeArgsTests
{
    [Fact]
    public void The_neighbourhood_read_is_given_the_apps_world_read_folder_and_none_without_one()
    {
        var folder = WorldReadFolder.Choose(null, @"C:\Work", null)!;
        var with = WorkbenchHost.NudgeScopeArgs("order.json", @"X:\Lab", "P", @"C:\Game", "req.json", "scope.bin", folder);
        int at = Array.IndexOf(with, "--world-read-cache");
        Assert.True(at >= 0 && at + 1 < with.Length && with[at + 1] == Path.Combine(@"C:\Work", "world-read"),
                    "the scope's arguments must carry --world-read-cache <Work Folder>/world-read; got: " + string.Join(" ", with));
        var without = WorkbenchHost.NudgeScopeArgs("order.json", @"X:\Lab", "P", @"C:\Game", "req.json", "scope.bin", null);
        Assert.True(!without.Contains("--world-read-cache") && without.Contains("--nudge-scope"),
                    "with no world-read folder the scope's arguments carry no --world-read-cache; got: " + string.Join(" ", without));
    }
}
