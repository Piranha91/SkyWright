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

    /// <summary>What was seen beside a loss goes with the use where the loss turns out to be one mod's own work against its masters: the check's page and
    /// the app's words for that use both say it.</summary>
    [Theory]
    [InlineData(AccessOutcomeKind.Lost)]
    [InlineData(AccessOutcomeKind.OutOfReachWithItsMastersAlone)]
    public void What_was_seen_beside_a_use_is_said_whether_or_not_one_mod_alone_puts_it_out_of_reach(AccessOutcomeKind kind)
    {
        const string seen = "An NPC coming through Door01 comes out inside Crate.";
        var use = Use("000801:A.esp", new AccessOutcome(kind, AccessStep.OnTheWay, Mod: kind == AccessOutcomeKind.Lost ? null : "Walls.esp")) with { Notes = [seen] };
        Assert.Contains(seen, AccessReasons.Beside([use]) ?? "no section");
        if (kind != AccessOutcomeKind.Lost) Assert.Contains(seen, AccessWords.Of(AccessNames.None, []).NotLost(use));
        Assert.Null(AccessReasons.Beside([use with { Notes = [] }]));
    }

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

    /// <summary>Two packages of one person for one seat, answered alike, are one line that names both and stay two uses in the saved result; one
    /// package two records name is one use, and its line names both; packages answered differently keep a line each, told apart by name.</summary>
    [Fact]
    public void A_line_names_the_packages_it_speaks_for_and_no_two_lines_are_the_same()
    {
        AccessUseResult By(string package, string? name, NotAssessedReason why) { var u = Use("000801:A.esp", Open(why)); return u with { Use = u.Use with { ActorOrClass = "000901:A.esp", OriginOrPackage = package }, OriginName = name }; }
        List<string> Lines(params AccessUseResult[] uses) => AccessReasons.Page(uses).Split('\n').Where(l => l.Contains("000801:A.esp", StringComparison.Ordinal)).ToList();
        AccessUseResult[] two = [By("000A01:A.esp", "SitByDay", Sides), By("000A02:A.esp", "SitByNight", Sides)];
        Assert.Contains("by 000901:A.esp for SitByDay (000A01:A.esp) and SitByNight (000A02:A.esp) |", Assert.Single(Lines(two)));
        Assert.Equal(2, AccessJson.Read<AccessCheckResult>(AccessJson.Write(Result() with { Uses = two })).Uses.Count);
        Assert.Contains("| SeatNamesNoEntrySide | 2 | 2 |", AccessReasons.Page(two));
        Assert.Contains("by 000901:A.esp for SitByDay and BearAlias (000A01:A.esp) |", Assert.Single(Lines(By("000A01:A.esp", "SitByDay and BearAlias", Sides))));
        var apart = Lines(two[0], By("000A02:A.esp", "SitByNight", Switched("one")));
        Assert.Equal(2, apart.Distinct().Count());
    }

    [Fact]
    public void A_run_that_settled_every_use_says_so_and_names_no_reason()
    {
        var settled = Result().Uses.Where(u => u.Outcome.Reason is null).ToList();
        Assert.Null(AccessReasons.Line(settled));
        Assert.Contains("Every use was settled.", AccessReasons.Page(settled), StringComparison.Ordinal);
    }
}
