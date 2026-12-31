using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>The sentences for what is not known of an NPC's walk: each names the one outcome still open and why, and none calls the
/// way good or tells the modder to do anything.</summary>
public class AccessNotKnownTests
{
    static readonly (string, string) Object = ("object", "Table (000B01:Walls.esp)"), By = ("mod", "Walls.esp"), Chair = ("target", "NobleChair01 (000A01:Chairs.esp)"), Room = ("place", "000C01:Chairs.esp");

    /// <summary>The reason as the joined file shows it.</summary>
    static string Shown(NotAssessedReason why, AccessNames? names = null)
    {
        var npc = Npcs().Use(new AccessUseResult(Npc("000A01"), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why), [], [], [], null, "test", []));
        var j = AccessJoin.Join(Receipt(npc.Build()), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), [], names ?? AccessWordsTests.Names);
        string text = Assert.Single(j.NotSettledGroups).Words.Text;
        Holds(why.Words); Holds(Assert.Single(j.NotSettledGroups).Words);
        return text;
    }

    static void Holds(AccessSentence s)
    {
        Assert.Null(AccessWording.Problem(s));
        foreach (var praise in new[] { "accessible", "clear", "fine", "safe" }) Assert.DoesNotContain(praise, s.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"(?i)\b(you|your|test it|in game)\b", s.Text);
        Assert.Contains("hether ", s.StillOpen);
    }

    // ---- head room for a body the lab did not measure ----

    static AccessActorScope Body(float own, float race = 1, AccessNpcBodyKind kind = AccessNpcBodyKind.Adult, AccessGait gait = AccessGait.Walk) => new(kind, race, own, 1, AccessUnderside.Flat, gait);
    static readonly AccessVerdictBand OpenBand = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath).HeadRoomFor(new AccessScopeClaim()).Verdict;
    static AccessHeadRoomReading Near(AccessActorScope[] shorter, AccessActorScope[] taller) => new(OpenBand, false, "open", shorter, taller);
}
