using System.Numerics;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;
using Pose = ViewProbe.RefPlacementEdit.Pose;
using Triangle = Workbench.NudgeGhosts.Triangle;

namespace WorkbenchTests;

public sealed class NudgeGhostTests
{
    static readonly Pose Home = new(new Vec3(0, 0, 0), new Vec3(0, 0, 1), 1.2f);
    static readonly Aabb Box = new(new Vec3(-12, -10, 0), new Vec3(12, 10, 20), false);
    static readonly Triangle Ground = new(new(-400, -300, 2), new(400, -300, 2), new(0, 400, 2), false);
    static readonly Triangle Wall = new(new(0, -400, -10), new(0, 400, -10), new(0, 0, 100), true);

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void Suggestions_are_distinct_within_range_and_keep_the_original_orientation(int n)
    {
        var choices = NudgeGhosts.Rank(Home, Box, Box, new[] { Ground, Wall }, n);
        Assert.Equal(n, choices.Count);
        Assert.Equal(choices, NudgeGhosts.Rank(Home, Box, Box, new[] { Ground, Wall }, n));
        foreach (var c in choices)
        {
            Assert.True(c.Supported);
            var p = c.Pose.Position;
            Assert.Equal(2, p.Z, 3);
            Assert.True(MathF.Abs(p.X) > 8);
            Assert.InRange(new Vector3(p.X,p.Y,p.Z).Length(), 0.1f, NudgeRule.Cap);
            Assert.Equal(Home.Rotation, c.Pose.Rotation);
            Assert.Equal(Home.Scale, c.Pose.Scale);
            foreach (var other in choices.Where(x => x != c))
                Assert.True(Vector2.Distance(new(p.X,p.Y), new(other.Pose.Position.X,other.Pose.Position.Y)) >= 20);
        }
    }

    [Fact]
    public void A_missed_floor_is_labelled_and_the_controls_remain_visible_after_a_check()
    {
        var c = Assert.Single(NudgeGhosts.Rank(Home, Box, Box, Array.Empty<Triangle>(), 1));
        Assert.False(c.Supported);
        Assert.Equal(Home.Position.Z, c.Pose.Position.Z);
        Assert.Contains("support", c.Tip(1, Home, null));
        foreach (var status in new[] { null, "Checking", "Route cut" })
        {
            string tip = c.Tip(1, Home, status);
            Assert.Contains("Left-click", tip);
            Assert.Contains("Right-click", tip);
            Assert.Contains("Esc", tip);
            Assert.Contains(status ?? "Unchecked", tip);
            Assert.Contains(NudgeRule.Move(Home, c.Pose), tip);
        }
    }

    [Fact]
    public void The_count_survives_restart_and_preserves_other_editing_settings()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            File.WriteAllText(path, """{"allowEditing":true,"autoBackups":false}""");
            var settings = new EditingSettingsStore(path);
            Assert.Equal(3, settings.Current.GhostCount);
            Assert.Null(settings.Set(null, null, ghostCount: 5));
            settings.Forget();
            Assert.Equal(5, settings.Current.GhostCount);
            Assert.True(settings.Current.AllowEditing);
            Assert.False(settings.Current.AutoBackups);
            Assert.Null(settings.Set(false, true));
            settings.Forget();
            Assert.Equal(5, settings.Current.GhostCount);
            Assert.Null(settings.Set(null, null, ghostCount: 90));
            Assert.Equal(6, settings.Current.GhostCount);
        }
        finally { folder.Delete(true); }
    }
}
