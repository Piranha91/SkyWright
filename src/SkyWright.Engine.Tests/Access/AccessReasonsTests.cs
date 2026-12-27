using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

/// <summary>A use keeps every reason it waits for, in the run's summary line, on its page and in its saved file alike, and is counted once
/// (S2 turn 15: 16 of 19 uses of the seat-both room carried reasons the summary did not say).</summary>
public class AccessReasonsTests
{
    static NotAssessedReason Switched(string item) => NotAssessedReason.Of(NotAssessedCode.ObjectPresenceUnread, ("object", item), ("mod", "A.esp"), ("place", "the floor"), ("switch", "a quest"), ("setup", "with all mods on"), ("target", "chest01"));
    static readonly NotAssessedReason Sides = NotAssessedReason.Of(NotAssessedCode.SeatNamesNoEntrySide, ("target", "Chair|A"));
    static readonly NotAssessedReason Width = NotAssessedReason.Of(NotAssessedCode.PlayerBodyUnmeasured, ("target", "chest01"), ("width", "40"), ("object", "Crate"), ("passed", "30"), ("refused", "48.5"));

    static AccessUseResult Use(string target, AccessOutcome outcome) =>
        new(new AccessUse(AccessCheckKind.NpcAccess, "sit", target, AccessActors.NpcsInRoom), "000001:A.esp", outcome, [], [], [], null, "test", []) { TargetName = "Seat" + target[..6], PlaceName = "Hall" };

    static AccessOutcome Open(params NotAssessedReason[] why) =>
        new(AccessOutcomeKind.NotAssessed, AccessStep.Start, why[0]) { AlsoWithheldBy = why.Skip(1).Select(r => new AccessWithheld(AccessStep.Completion, r)).ToList() };

    static AccessCheckResult Result() => new(AccessCheckKind.NpcAccess, true, null,
        [Use("000801:A.esp", Open(Sides, Width, Switched("Crate"))), Use("000802:A.esp", Open(Width)), Use("000803:A.esp", Open(Width, Switched("Crate"), Switched("Barrel"))),
         Use("000804:A.esp", new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion))], [], []);

    [Fact]
    public void A_use_with_three_reasons_shows_three_in_the_saved_file_the_page_and_the_summary()
    {
        var result = Result();
        string[] three = [Sides.Sentence, Width.Sentence, Switched("Crate").Sentence];

        var saved = AccessJson.Read<AccessCheckResult>(AccessJson.Write(result));
        Assert.Equal(three, AccessReasons.Of(saved.Uses[0].Outcome).Select(r => r.Reason.Sentence));

        foreach (var uses in new[] { result.Uses, saved.Uses })
        {
            var lines = AccessReasons.Page(uses).Split('\n').Where(l => l.Contains("000801:A.esp", StringComparison.Ordinal)).ToList();
            Assert.Equal(3, lines.Count);
            for (int i = 0; i < 3; i++)
            {
                Assert.Contains($"| {i + 1} of 3: ", lines[i], StringComparison.Ordinal);
                Assert.Contains(three[i].Replace("|", "\\|"), lines[i], StringComparison.Ordinal);
            }
            Assert.DoesNotContain("000804:A.esp", AccessReasons.Page(uses), StringComparison.Ordinal);

            // each use once under a reason, though the third has the same one for two objects
            Assert.Equal("uses not settled, by first reason: PlayerBodyUnmeasured 2, SeatNamesNoEntrySide 1; "
                         + "by all reasons, a use counted under each of its own: PlayerBodyUnmeasured 3, ObjectPresenceUnread 2, SeatNamesNoEntrySide 1", AccessReasons.Line(uses));
            Assert.Contains("| ObjectPresenceUnread | 0 | 2 |", AccessReasons.Page(uses), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_run_that_settled_every_use_says_so_and_names_no_reason()
    {
        var settled = Result().Uses.Where(u => u.Outcome.Reason is null).ToList();
        Assert.Null(AccessReasons.Line(settled));
        Assert.Contains("Every use was settled.", AccessReasons.Page(settled), StringComparison.Ordinal);
    }
}
