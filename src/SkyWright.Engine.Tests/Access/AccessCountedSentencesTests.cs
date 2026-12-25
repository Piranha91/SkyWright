using System.Text.RegularExpressions;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

/// <summary>A reason that several objects share is said once, of "these 2 objects": every such sentence reads right for one object and for
/// several, and begins with a capital.</summary>
public class AccessCountedSentencesTests
{
    static NotAssessedReason Of(NotAssessedCode code, string target) =>
        NotAssessedReason.Of(code, NotAssessedReason.Placeholders(code).Select(p => (p, p == "target" ? target : NotAssessedReason.Numeric.Contains(p) ? "7" : p == "actor" ? "an NPC" : "Some" + p)).ToArray());

    public static TheoryData<NotAssessedCode> NamingATarget()
    {
        var d = new TheoryData<NotAssessedCode>();
        foreach (var code in NotAssessedReason.Templates.Keys.Where(c => NotAssessedReason.IsVisible(c) && NotAssessedReason.Placeholders(c).Contains("target"))) d.Add(code);
        return d;
    }

    [Theory]
    [MemberData(nameof(NamingATarget))]
    public void Every_reason_reads_right_for_one_object_and_for_two(NotAssessedCode code)
    {
        string one = Of(code, "Chair").Sentence, two = Of(code, "these 2 objects").Sentence;
        // "the way to these 2 objects is": there the verb is the way's
        const string itsOwn = @"(?<!\b(to|of|for) )";
        Assert.DoesNotMatch(itsOwn + @"[Tt]hese 2 objects (is|was|has|lets|stands|starts|needs|keeps|leads|sits)\b", two);
        Assert.DoesNotMatch(itsOwn + @"\bChair (are|were|have|let|stand|start|need|keep|lead|sit)\b", one);
        Assert.DoesNotContain('[', one + two);
        Assert.DoesNotContain('|', one + two);
        Assert.Matches("^[A-Z]", one);
        Assert.Matches("^[A-Z]", two);
    }

    [Theory]
    [InlineData(NotAssessedCode.EntrySideSenseUnmeasured, "Chair lets a sitter in from the sides its entry flags name (Somesides).", "These 2 objects let a sitter in from the sides their entry flags name (Somesides).")]
    [InlineData(NotAssessedCode.NpcUsePointOffWalkingGround, "Chair stands where there is no navmesh, in Someplace.", "These 2 objects stand where there is no navmesh, in Someplace.")]
    [InlineData(NotAssessedCode.OutdoorTarget, "Chair stands outdoors in Someplace, and outdoors this scan follows only the approach to load doors.", "These 2 objects stand outdoors in Someplace, and outdoors this scan follows only the approach to load doors.")]
    [InlineData(NotAssessedCode.ReservationUnmeasured, "Chair is claimed by an NPC, who can no longer reach it in this load order.", "These 2 objects are claimed by an NPC, who can no longer reach them in this load order.")]
    [InlineData(NotAssessedCode.EntryBandUnmeasured, "The nearest navmesh to the Someside entry of Chair is 7 units from it.", "The nearest navmesh to the Someside entry of these 2 objects is 7 units from them.")]
    public void One_object_and_two_are_said_so(NotAssessedCode code, string one, string two) =>
        Assert.Equal((one, two), (Of(code, "Chair").Established, Of(code, "these 2 objects").Established));

    [Fact]
    public void A_name_keeps_its_own_spelling_at_the_start()
    {
        Assert.StartsWith("dunChair lets", Of(NotAssessedCode.EntrySideSenseUnmeasured, "dunChair").Sentence, StringComparison.Ordinal);
        Assert.StartsWith("An NPC starts at", Of(NotAssessedCode.NpcStartObstructed, "Chair").Sentence, StringComparison.Ordinal);
    }
}
