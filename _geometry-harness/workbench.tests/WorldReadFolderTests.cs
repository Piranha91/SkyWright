using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Where the app's scenes keep the world read's prepared files (WorldReadFolder.cs).</summary>
public sealed class WorldReadFolderTests
{
    [Fact]
    public void A_folder_given_before_the_app_started_wins_else_the_work_folder_else_wb_out_else_viewprobes_default()
    {
        Assert.Equal(@"D:\mine", WorldReadFolder.Choose(@"D:\mine", @"C:\Work", @"E:\out"));
        Assert.Equal(Path.Combine(@"C:\Work", "world-read"), WorldReadFolder.Choose(null, @"C:\Work", @"E:\out"));
        Assert.Equal(Path.Combine(@"C:\Work", "world-read"), WorldReadFolder.Choose("  ", @"C:\Work", null));
        Assert.Equal(Path.Combine(@"E:\out", "world-read"), WorldReadFolder.Choose(null, null, @"E:\out"));
        Assert.Null(WorldReadFolder.Choose(null, null, null));
    }
}
