using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.71 (3): LabRule.Short is not a calibration field but a test helper. It writes a test calibration in which one row is
// measured with both ends short of the lab's rule (3 attempts in one game at each end), so a case can show what a detector says
// while a measured row is still open for verdicts. It must never turn an open row into an end: pinned here for every threshold
// row the test file leaves open, through every way a detector reads a band.

public class AccessLabRuleShortTests
{
    [Fact]
    public void A_short_form_of_any_open_row_gives_no_end_to_a_verdict()
    {
        var test = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.TestPath(), allowTest: true);
        var open = test.Entries.Values.Where(e => e.Type == AccessEntryType.Threshold && e.Band.Strict is null && e.Band.Generous is null)
                                     .Select(e => e.Id).Order(StringComparer.Ordinal).ToList();
        Assert.Contains(AccessBehaviours.NpcHeadRoom, open);
        var gave = new List<string>();
        foreach (var id in open)
        {
            // the strict end passed and the generous end failed: for a row that favours higher values the strict end is lower
            bool higher = test.Entry(id).Favours == AccessFavours.Higher;
            var cal = LabRule.Short(id, higher ? 10 : 20, higher ? 20 : 10);
            var verdict = cal.ForVerdict(id).Band;
            var scoped = cal.ForScope(id, new AccessScopeClaim(HeadRoom.Standard)).Band;
            if (verdict.Strict is not null || verdict.Generous is not null || scoped.Strict is not null || scoped.Generous is not null
                || cal.StrictEnd(id) is not null || cal.GenerousEnd(id) is not null)
                gave.Add(id);
        }
        Assert.True(gave.Count == 0, "short forms that gave a verdict an end: " + string.Join(", ", gave));
    }
}
