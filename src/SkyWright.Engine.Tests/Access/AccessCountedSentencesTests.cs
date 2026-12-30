using System.Text.RegularExpressions;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

/// <summary>A reason that several objects share is said once, of "these 2 objects": every such sentence reads right for one object and for
/// several, and begins with a capital.</summary>
public class AccessCountedSentencesTests
{
    static NotAssessedReason Of(NotAssessedCode code, string target) =>
        NotAssessedReason.Of(code, NotAssessedReason.Placeholders(code).Select(p => (p, p == "target" ? target : NotAssessedReason.Numeric.Contains(p) ? "7" : p == "actor" ? "an NPC" : p == NotAssessedReason.ChosenPart ? "OnlyHeadRoom" : "Some" + p)).ToArray());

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
    [InlineData(NotAssessedCode.EntrySideSenseUnmeasured, "Chair has entry flags for the sides an NPC approaches from (Somesides).", "These 2 objects have entry flags for the sides an NPC approaches from (Somesides).")]
    [InlineData(NotAssessedCode.NpcUsePointOffWalkingGround, "Chair stands at a spot with no navmesh near its height, in Someplace.", "These 2 objects stand at spots with no navmesh near their height, in Someplace.")]
    [InlineData(NotAssessedCode.OutdoorTarget, "Chair stands outdoors in Someplace, and outdoors this scan follows only the approach to load doors.", "These 2 objects stand outdoors in Someplace, and outdoors this scan follows only the approach to load doors.")]
    [InlineData(NotAssessedCode.ReservationUnmeasured, "Chair is claimed by an NPC, who can no longer reach it in this load order.", "These 2 objects are claimed by an NPC, who can no longer reach them in this load order.")]
    [InlineData(NotAssessedCode.EntryBandUnmeasured, "The nearest navmesh to the Someside entry of Chair is 7 units from it.", "The nearest navmesh to the Someside entry of these 2 objects is 7 units from them.")]
    public void One_object_and_two_are_said_so(NotAssessedCode code, string one, string two) =>
        Assert.Equal((one, two), (Of(code, "Chair").Established, Of(code, "these 2 objects").Established));

    /// <summary>Whom the records name for a use is said as the records' word, never as a use that takes place.</summary>
    [Theory]
    [InlineData(NotAssessedCode.NpcNotAPerson, "The records name BearRef, a creature, for {0}, and this check judges people only. Whether BearRef gets to {0} was not looked at, because how it walks is not a person's walk.")]
    [InlineData(NotAssessedCode.NpcKindUnread, "The records name BearRef for {0}. The NPC Bear names no race, so whether it is an NPC, a creature or a mannequin is not read. Whether BearRef gets to {0} was not looked at, because this check judges people only.")]
    [InlineData(NotAssessedCode.NpcNoPersonBefore, "The records name BearRef, a person now, for {0}. The load order before has it as a creature, and this check judges people only. Whether BearRef could get to {0} before was not measured, so its way being cut now is not shown to be a loss.")]
    public void An_actor_that_is_no_known_person_is_said_to_be_named_for_one_object_or_two(NotAssessedCode code, string sentence)
    {
        foreach (string target in new[] { "Chair", "these 2 objects" })
        {
            var parts = NotAssessedReason.Placeholders(code).Select(p => (p, p switch
            {
                "target" => target, "actor" => "BearRef", "what" => "a creature", "setup" => "The load order before",
                _ => "The NPC Bear names no race, so whether it is an NPC, a creature or a mannequin is not read",
            })).ToArray();
            Assert.Equal(string.Format(System.Globalization.CultureInfo.InvariantCulture, sentence, target), NotAssessedReason.Of(code, parts).Sentence);
        }
    }

    /// <summary>Bedroll is the name of an object. The same animation can belong to an unnamed marker.</summary>
    [Theory]
    [InlineData("Bedroll", "sides", "For Bedroll, the entry flags for lying down list Left, Right. Whether an NPC can approach from there depends on how the game reads those flags.")]
    [InlineData("these 2 objects", "sides", "For these 2 objects, the entry flags for lying down list Left, Right. Whether an NPC can approach from there depends on how the game reads those flags.")]
    [InlineData("Bedroll", "away", "For Bedroll, the nearest navmesh is 7 units from the left entry for lying down. Whether an NPC walks that far off its navmesh to lie down depends on the game's pathfinding.")]
    [InlineData("these 2 objects", "away", "For these 2 objects, the nearest navmesh is 7 units from the left entry for lying down. Whether an NPC walks that far off its navmesh to lie down depends on the game's pathfinding.")]
    [InlineData("Marker", "edge", "For Marker, the navmesh runs up to the left entry for lying down. Whether an NPC leaves it there to lie down depends on the game's pathfinding.")]
    [InlineData("these 2 objects", "edge", "For these 2 objects, the navmesh runs up to the left entry for lying down. Whether an NPC leaves it there to lie down depends on the game's pathfinding.")]
    public void An_entry_for_lying_down_keeps_the_objects_name(string target, string which, string sentence)
    {
        var code = which == "sides" ? NotAssessedCode.EntrySideSenseUnmeasured : NotAssessedCode.EntryBandUnmeasured;
        (string, string)[] facts = which switch
        {
            "sides" => [("sides", "Left, Right")],
            "away" => [("side", "left"), ("distance", "7"), (NotAssessedReason.HeldPart, "one lab game so far")],
            _ => [("side", "left"), (NotAssessedReason.HeldPart, "one lab game so far")],
        };
        var r = NotAssessedReason.Of(code, [("target", target), ("animation", "lying down"), .. facts]);
        Assert.Equal(sentence, r.Sentence);
        Assert.Null(AccessWording.Problem(r.Words));
        Assert.Equal(sentence, NotAssessedReason.FromSaved(code.ToString(), r.Parts).Sentence);
    }

    const string Flags = "Whether those are the sides the game uses depends on which side of ";

    /// <summary>A cooking pot, a forge and a bench carry the same facts in a scan, so one sentence is said of them, and it calls none of them a seat.</summary>
    [Theory]
    [InlineData("CraftingCookingPotSm", "Behind", "CraftingCookingPotSm has entry flags for the sides an NPC approaches from (Behind). " + Flags + "the object the game reads each flag as.")]
    [InlineData("FarmTableBench01", "Behind", "FarmTableBench01 has entry flags for the sides an NPC approaches from (Behind). " + Flags + "the object the game reads each flag as.")]
    [InlineData("these 233 objects", "Behind", "These 233 objects have entry flags for the sides an NPC approaches from (Behind). " + Flags + "each object the game reads each flag as.")]
    public void What_an_npc_works_at_is_not_called_a_seat(string target, string sides, string sentence)
    {
        var r = NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured, ("target", target), ("sides", sides));
        Assert.Equal(sentence, r.Sentence);
        Assert.Null(AccessWording.Problem(r.Words));
    }

    /// <summary>Where neither the record nor the model names a side, the same: a spider's ambush place is no seat.</summary>
    [Theory]
    [InlineData("DweFurnitureBench01", "Neither the record nor the model of DweFurnitureBench01 names a side an NPC approaches from. Whether NPCs reach it depends on where the game sends an NPC to use such an object.")]
    [InlineData("these 354 objects", "Neither the record nor the model of these 354 objects names a side an NPC approaches from. Whether NPCs reach them depends on where the game sends an NPC to use such an object.")]
    public void What_names_no_side_is_not_called_a_seat(string target, string sentence)
    {
        var r = NotAssessedReason.Of(NotAssessedCode.SeatNamesNoEntrySide, ("target", target));
        Assert.Equal(sentence, r.Sentence);
        Assert.Null(AccessWording.Problem(r.Words));
    }

    /// <summary>Keep the same distinction when a headroom limit also mentions the entry.</summary>
    [Theory]
    [InlineData("CraftingBlacksmithForge", false, "it is not known which side an NPC approaches from")]
    [InlineData("CommonBed01R", true, "the approach for lying down depends on how the game reads the entry flags")]
    public void A_way_not_shown_to_lead_to_a_work_object_does_not_call_it_a_seat(string target, bool lie, string because)
    {
        var r = NotAssessedReason.Of(NotAssessedCode.NpcHeadRoomUnmeasured, ("object", "Beam"), ("mod", "B.esp"), ("height", "130"), ("actor", "Lydia"), ("target", target), ("starter", "Lydia"),
                                     (NotAssessedReason.ChosenPart, nameof(AccessNpcGround.HeadRoomChoice.AtStart)), ("link", lie ? NotAssessedReason.LinkLyingSideUnknown : NotAssessedReason.LinkSideUnknown));
        Assert.Contains($"This check could not show that the way from there leads to {target}, because {because}.", r.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_keeps_its_own_spelling_at_the_start()
    {
        Assert.StartsWith("dunChair has", Of(NotAssessedCode.EntrySideSenseUnmeasured, "dunChair").Sentence, StringComparison.Ordinal);
        Assert.StartsWith("An NPC starts at", Of(NotAssessedCode.NpcStartObstructed, "Chair").Sentence, StringComparison.Ordinal);
    }
}
