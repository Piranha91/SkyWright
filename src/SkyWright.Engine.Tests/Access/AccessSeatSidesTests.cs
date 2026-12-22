using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>S0fix part 5, the reviewer's seat points 1 and 2: an enclosure is declared only from an observation of each of the
/// four physical sides, and an open side alone earns nothing. The seat decision is the same function for both actors, each
/// reading the sides with its own body; every case runs for both.</summary>
public class AccessSeatSidesTests
{
    const SeatSideOpening O = SeatSideOpening.Open, N = SeatSideOpening.Narrowed, C = SeatSideOpening.Closed;

    static Dictionary<string, SeatSideOpening> Read(params (string Side, SeatSideOpening Opening)[] sides) =>
        sides.ToDictionary(x => x.Side, x => x.Opening, StringComparer.Ordinal);

    [Theory]
    [InlineData(ActorClass.Npc)]
    [InlineData(ActorClass.Player)]
    public void Only_the_front_observed_closed_declares_no_enclosure_and_names_the_three_sides_missing(ActorClass actor)
    {
        _ = actor;
        var e = Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read(("front", C))));
        Assert.Equal("An enclosure is declared only from an observation of all four sides of a seat, and its back, left and right were not observed.", e.Message);
        var one = Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read(("front", C), ("left", C), ("right", C))));
        Assert.Equal("An enclosure is declared only from an observation of all four sides of a seat, and its back was not observed.", one.Message);
        // an open side does not excuse a missing one either
        Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read(("front", C), ("left", O))));
        Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read()));
    }

    [Theory]
    [InlineData(ActorClass.Npc, "other", C)]
    [InlineData(ActorClass.Player, "other", C)]
    [InlineData(ActorClass.Npc, "sideways", O)]
    [InlineData(ActorClass.Player, "sideways", O)]
    [InlineData(ActorClass.Npc, "Back", C)]
    [InlineData(ActorClass.Player, "left ", C)]
    public void Three_sides_and_an_unrecognised_fourth_are_refused_by_its_name(ActorClass actor, string odd, SeatSideOpening opening)
    {
        _ = actor;
        var e = Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read(("front", C), ("left", C), ("right", C), (odd, opening))));
        Assert.Equal($"A seat has no side called \"{odd}\"; its sides are front, back, left and right.", e.Message);
        // a fifth, unrecognised side beside all four is refused as well
        Assert.Throws<ArgumentException>(() => AccessSeatSides.Of(Read(("front", C), ("back", C), ("left", C), ("right", C), (odd, opening))));
    }

    [Theory]
    [InlineData(ActorClass.Npc)]
    [InlineData(ActorClass.Player)]
    public void All_four_observed_closed_is_the_enclosure_loss(ActorClass actor)
    {
        _ = actor;
        Assert.Equal(AccessSeatSides.Verdict.Lost, AccessSeatSides.Of(Read(("front", C), ("back", C), ("left", C), ("right", C))));
    }

    [Theory]
    [InlineData(ActorClass.Npc, "front")]
    [InlineData(ActorClass.Npc, "back")]
    [InlineData(ActorClass.Npc, "left")]
    [InlineData(ActorClass.Npc, "right")]
    [InlineData(ActorClass.Player, "front")]
    [InlineData(ActorClass.Player, "back")]
    [InlineData(ActorClass.Player, "left")]
    [InlineData(ActorClass.Player, "right")]
    public void All_four_observed_with_one_open_is_not_enclosed_and_one_narrowed_is_in_between(ActorClass actor, string side)
    {
        _ = actor;
        var sides = AccessSeatSides.Sides.ToDictionary(k => k, k => k == side ? O : C, StringComparer.Ordinal);
        Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(sides));
        sides[side] = N;
        Assert.Equal(AccessSeatSides.Verdict.InBetween, AccessSeatSides.Of(sides));
    }

    [Fact]
    public void The_seat_note_names_the_open_space_and_claims_no_way_prompt_or_sit()
    {
        var note = AccessSentences.SeatFrontBlockedSideOpen("cupboard", "chair07", "left");
        Assert.Equal("cupboard stands in front of chair07; the space on its left is still open.", note.Established);
        Assert.Null(AccessWording.Problem(note));
        foreach (var claim in new[] { "can still come in", "can come in", "sat down from the left", "96 by 40" })
            Assert.DoesNotContain(claim, note.Text, StringComparison.OrdinalIgnoreCase);
        // the lab's own box and what was seen in each layout
        Assert.Contains("100 by 34 unit box", note.StillOpen);
        Assert.Contains("aimed from the west side and sat down", note.StillOpen);
        Assert.Contains("moved through the box", note.StillOpen);
        Assert.Contains("the NPC came in from the east", note.StillOpen);
    }

    [Fact]
    public void A_use_whose_only_support_is_an_open_side_is_not_assessed_with_its_own_reason()
    {
        var r = NotAssessedReason.Of(NotAssessedCode.SeatOpenSideUnmeasured, ("object", "cupboard"), ("mod", "Cupboard.esp"), ("side", "left"), ("target", "chair07"));
        Assert.Equal("cupboard from Cupboard.esp stands in front of chair07, across the entry its markers allow; the space on its left is still open.", r.Words.Established);
        Assert.StartsWith("Whether a sitter still sits down there depends on how the game places the sitter; at the one chair tested in the lab", r.Words.StillOpen);
        Assert.Null(AccessWording.Problem(r.Words));
        foreach (var actor in new[] { (ActorClass.Npc, AccessStep.BodyRoomAtEntry), (ActorClass.Player, AccessStep.Completion) })
        {
            var o = NotAssessedOrder.Outcome(actor.Item1, [(actor.Item2, r)]);
            Assert.Equal(AccessOutcomeKind.NotAssessed, o.Kind);
            Assert.Null(o.Problem());
            // the open space never makes an accessible outcome: an accessible outcome refuses the reason
            Assert.NotNull((new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion, r)).Problem());
        }
    }
}
