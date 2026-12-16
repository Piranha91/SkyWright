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
    public void A_missed_floor_is_labelled_and_a_second_check_is_unavailable_while_busy()
    {
        var c = Assert.Single(NudgeGhosts.Rank(Home, Box, Box, Array.Empty<Triangle>(), 1));
        Assert.False(c.Supported);
        Assert.Equal(Home.Position.Z, c.Pose.Position.Z);
        var tip = c.Tip(1, Home, null);
        Assert.True(tip.Warning);
        Assert.Contains("May float", tip.Headline);
        Assert.Equal("check", tip.CheckAction);
        Assert.Equal("Checking…", c.Tip(1, Home, null, 0).Headline);
        Assert.Null(c.Tip(1, Home, null, 0).CheckAction);
        Assert.Null(c.Tip(2, Home, null, 0).CheckAction);
        Assert.Equal(tip.Headline, c.Tip(2, Home, null, 0).Headline);
    }

    static readonly NudgeGhosts.Choice Candidate = new(Home with { Position = new Vec3(38.3f, 92.4f, 2.4f) }, true);

    [Theory]
    [InlineData("held", false, "Clears the overlap", false)]
    [InlineData("held", true, "Clears the overlap. A path stays blocked.", true)]
    [InlineData("not run", false, "Couldn’t fully verify this position", true)]
    public void Checked_tips_distinguish_existing_blocks_from_unchecked_routes(string route, bool blocked, string headline, bool warning)
    {
        var rc = new TrialRecheck(new RecheckResult(new RowVerdict("open", "resolved", "resolved", "ok"),
            [], "diff", [], "build", 1), [], [], "cell", ContactNew: [],
            Route: new RouteArmResult(route, "route", blocked ? ["object"] : []));
        var p = NudgeLane.Outcome(default, Candidate.Pose, NudgeRule.Move(Home, Candidate.Pose),
            new TrialVerdict("clear", "clear", []), rc, "sack", "building", _ => "column");
        var result = NudgeGhosts.Feedback.From(p);
        var tip = Candidate.Tip(1, Home, result);
        Assert.Equal(headline, tip.Headline);
        Assert.Equal(warning, tip.Warning);
        Assert.Equal("recheck", tip.CheckAction);
        Assert.Contains("building", result.Detail);
        Assert.DoesNotContain("Staged", result.Detail);
        if (blocked) Assert.Contains("column", result.Detail);
        // an object the route rule could judge neither before nor after stays out of the hover line and is in the details
        var unjudged = NudgeLane.Outcome(default, Candidate.Pose, NudgeRule.Move(Home, Candidate.Pose), new TrialVerdict("clear", "clear", []),
            rc with { Route = rc.Route! with { Unjudged = ["crate"] } }, "sack", "building", k => k == "crate" ? "Crate01" : "column");
        var named = NudgeGhosts.Feedback.From(unjudged);
        Assert.Equal(headline, named.Headline);
        Assert.Equal(route == "held", named.Detail.Contains("Crate01 could not be judged for walking routes before or after the move"));
        Assert.Equal(route == "held", p.Confirmed);
        Assert.Equal(route == "held", NudgeRule.Proved(p.Note));
        Assert.Equal(route == "held", NudgeGhosts.Feedback.From(p with { HasAdvisory = true }).Headline.Contains("quest"));
        Assert.True(NudgeGhosts.Feedback.From(p with { Word = "resolved here, but" }).Warning);
    }

    [Theory]
    [InlineData("route cut", "Blocks a walking path")]
    [InlineData("still there", "Still overlaps")]
    [InlineData("new conflict", "Creates a new conflict")]
    [InlineData("dependency refused", "This object may need to stay here")]
    [InlineData("not confirmed", "Couldn’t fully verify this position")]
    [InlineData("unknown", "Couldn’t verify this position")]
    public void Unsuccessful_checks_never_copy_diagnostics_into_hover_text(string word, string headline)
    {
        var details = new string('x', 300) + ".esp\n" + new string('y', 200);
        var feedback = NudgeGhosts.Feedback.From(new NudgeProved(default, Candidate.Pose, false, word, "", details));
        Assert.Equal(details, feedback.Detail);
        Assert.Equal(headline, feedback.Headline);
        Assert.True(feedback.Warning);
        var failure = NudgeGhosts.Feedback.Failed(new IOException(details));
        Assert.Contains(details, failure.Detail);
        Assert.DoesNotContain(".esp", failure.Headline);
    }

    [Fact]
    public void The_actual_popup_fits_three_lines_and_keeps_the_controls_visible()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var feedback = new NudgeGhosts.Feedback("Clears the overlap. A path stays blocked.", true, "a long report");
                foreach (var tip in new[] { Candidate.Tip(1, Home, null), Candidate.Tip(1, Home, feedback),
                                            Candidate.Tip(1, Home, null, 0) })
                {
                    var block = WorkbenchHost.GhostTipView(tip);
                    block.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                    var name = System.Windows.Automation.AutomationProperties.GetName(block);
                    var lines = name.ReplaceLineEndings("\n").Split('\n');
                    Assert.Equal(3, lines.Length);
                    Assert.Equal(tip.Headline, lines[0]);
                    Assert.Equal("Position 1   ·   100 units NNE   ·   2.4 up", lines[1]);
                    Assert.Contains("Left-click", lines[2]);
                    Assert.Contains("Esc", lines[2]);
                    Assert.Equal(tip.CheckAction is not null, lines[2].Contains("Right-click"));
                    Assert.DoesNotContain(feedback.Detail, name);
                    Assert.InRange(block.DesiredSize.Width, 100, 360);
                    Assert.InRange(block.DesiredSize.Height, 30, 75);
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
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
