using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Who a result is about (brief S2 turn 15 item 1). A use by a room's NPCs starts only from the NPCs the order read lists for it and
/// from the doors NPCs come in by, says which of the two it covers, and never speaks for an NPC a record names who starts elsewhere; such an
/// NPC who never comes into the room is not settled, and not "out of reach before". Each is read back from its saved form.</summary>
public class AccessWhoIsJudgedTests
{
    static AccessCheckResult Run(Scene s, params FixturePlugin[] order) =>
        AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, order))));

    static AccessUseResult RoomsOwn(Scene s, AccessCheckResult r) => r.Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
    static AccessUseResult Named(Scene s, AccessCheckResult r) => r.Uses.Single(x => s.InFocus(x.Use.Target) && !AccessActors.IsToken(x.Use.ActorOrClass));

    /// <summary>The hall with its door and the chair, a guest in a closed cellar whose task is the chair, and a crate of a selected plugin.</summary>
    static (Scene S, FixtureRef Chair, FixtureRef Guest, FixturePlugin Mod, FixtureRoom Hall) FromElsewhere(string prefix, bool switchedOff = false)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var cellar = RealShapes.Plain(s, "Cellar");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        var guest = s.L(s.F.Master.Actor(cellar, npc, new Vector3(152, 136, 0), switchedOff: switchedOff), "guest");
        s.L(packs[0], "guest task");
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        return (s, chair, guest, mod, hall);
    }

    /// <summary>Erik (0656E2, chair 0E09AE), Katria (006754, marker 014F2E) and the guard 000BC1 (marker 000BC2): each starts in another room
    /// and never came into the target's room, and each read "already out of reach before these mods".</summary>
    [Fact]
    public void A_named_NPC_who_never_comes_into_the_room_is_not_settled_and_not_out_of_reach_before()
    {
        var (s, chair, guest, mod, _) = FromElsewhere("Wj1");
        using var _s = s;
        var u = Named(s, Run(s, s.F.Master, mod));
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start, NotAssessedCode.NpcRouteNotFound), (u.Outcome.Kind, u.Outcome.Step, u.Outcome.Reason?.Code));
        Assert.Contains("starts in Wj1Cellar, and no way from there into Wj1Hall was found", u.Outcome.Reason!.Sentence, StringComparison.Ordinal);
        Assert.Contains(guest.Key.ToString(), u.Outcome.Reason.Parts["actor"], StringComparison.Ordinal);
        Assert.Contains($"to {s.Name(chair)}", u.Outcome.Reason.Sentence, StringComparison.Ordinal);
    }

    /// <summary>The hired Erik (0656E2) stands in the inn switched off until a quest brings him: "already out of reach before" was said of
    /// a walk nobody had measured, from other NPCs' starts.</summary>
    [Fact]
    public void A_named_NPC_switched_off_when_the_room_loads_is_not_settled_and_not_out_of_reach_before()
    {
        var (s, chair, guest, mod, _) = FromElsewhere("Wj5", switchedOff: true);
        using var _s = s;
        var u = Named(s, Run(s, s.F.Master, mod));
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start, NotAssessedCode.NpcNotThereAtLoad), (u.Outcome.Kind, u.Outcome.Step, u.Outcome.Reason?.Code));
        Assert.Contains("is switched off there when the room loads", u.Outcome.Reason!.Sentence, StringComparison.Ordinal);
        Assert.Contains(guest.Key.ToString(), u.Outcome.Reason.Parts["actor"], StringComparison.Ordinal);
    }

    /// <summary>Brynjolf (020545, markers 0FB8E7 and 0FB8FE in Irkngthand04): the room's own use works and spoke for him, one NPC.</summary>
    [Fact]
    public void A_result_for_the_rooms_NPCs_neither_counts_nor_clears_one_named_for_the_target_who_starts_elsewhere()
    {
        var (s, chair, guest, mod, hall) = FromElsewhere("Wj2");
        using var _s = s;
        var (other, _) = s.F.Npc("Other");
        s.L(s.F.Master.Actor(hall, other, new Vector3(300, 320, 0)), "other");
        // as the order read lists them: the NPC placed in the room and the one a package names
        s.UseHook = u => AccessActors.IsToken(u.Use.ActorOrClass) && u.Use.Target == chair.Key.ToString() && u.Actors is { } here
            ? u with { Actors = [.. here, new AccessUseActor(guest.Key, s.Name(guest), 1.03f, 1, 1, AccessActorTie.Named)] } : u;
        var u = RoomsOwn(s, Run(s, s.F.Master, mod));
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
        Assert.Equal(1, u.SpeaksFor);
        Assert.Equal([guest.Key.ToString()], u.NotTraced);
        // after ruling (turn 20): what ties it to the chair and that it has a row of its own, in place of "This does not cover"
        Assert.StartsWith($"{s.Name(guest)} is named for {s.Name(chair)}", Assert.Single(u.Covers), StringComparison.Ordinal);
        Assert.Contains($"{s.Name(guest)} has a row of its own; it is ", Assert.Single(u.Covers), StringComparison.Ordinal);
    }

    /// <summary>PatrolIdleMarker 001714 in puzzle room 001703: one NPC and four a levelled list picks were saved as "5 NPCs". All five stay in the
    /// assessment, and the four are counted apart, in the result, in the saved file and after it is read back.</summary>
    [Fact]
    public void Actors_whose_kind_was_not_read_are_counted_apart_from_the_known_NPCs_and_stay_in_the_assessment()
    {
        var s = new Scene("Wj7");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var placed = Enumerable.Range(0, 5).Select(i => s.L(s.F.Master.Actor(hall, s.F.Npc("Guard" + i).Npc, new Vector3(200, 100 + 60 * i, 0)), "guard" + i)).ToList();
        AccessSpokenFor Actor(int i) => new(placed[i].Key.ToString(), "Guard" + i, "placed in the room", i == 0 ? AccessSpokenForKind.Npc : AccessSpokenForKind.NotRead,
                                            i == 0 ? null : $"The game picks Guard{i} from a levelled list when it loads.", null);
        int asked = 0;
        s.UseHook = u =>
        {
            if (!AccessActors.IsToken(u.Use.ActorOrClass) || u.Use.Target != chair.Key.ToString()) return u;
            var five = Enumerable.Range(0, 5).Select(i => Actor(i).ForCheck()).ToList();
            asked = five.Count;
            return u with { Actors = five };
        };
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var made = RoomsOwn(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])));
        var saved = RoomsOwn(s, Run(s, s.F.Master, mod));   // read back from its saved form
        Assert.Equal(5, asked);
        foreach (var u in new[] { made, saved })
        {
            Assert.Equal(((int?)1, (int?)4), (u.SpeaksFor, u.SpeaksForNotRead));
            Assert.Equal("1 known NPC and 4 whose kind could not be read", u.SpeaksForText);
        }
        // a file saved before they were counted apart does not claim five known NPCs
        Assert.Equal("5 NPCs, which may include some whose kind could not be read: the earlier scan did not count them apart", (saved with { SpeaksFor = 5, SpeaksForNotRead = null }).SpeaksForText);
    }

    /// <summary>Two chairs of one kind in one warning: the result itself says which is which, in which room, with no names step.</summary>
    [Fact]
    public void A_result_names_its_target_and_its_room_and_keeps_them_when_saved()
    {
        var s = new Scene("Wj6");
        using var _s = s;
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 2, 640, 900, 440);
        s.Focus([.. chairs]);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var saved = Run(s, s.F.Master, mod);   // read back from its saved form
        foreach (var chair in chairs)
        {
            var u = saved.Uses.First(x => x.Use.Target == chair.Key.ToString());
            Assert.Equal((s.Name(chair).Replace($" ({chair.Key})", "", StringComparison.Ordinal), "Wj6Hall"), (u.TargetName, u.PlaceName));
            Assert.DoesNotContain(':', u.TargetName!);
        }
        // of one name, and told apart by the reference's id and plugin
        var two = saved.Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
        Assert.Equal((1, 2), (two.Select(u => u.TargetName).Distinct().Count(), two.Select(u => u.Use.Target).Distinct().Count()));
    }

    /// <summary>Jail marker 000BC2 and 0FB8E7, confirmed on the real rooms: one run keeps the clear walk of the NPCs who come in through the door apart
    /// from the named guard who is switched off, or who is elsewhere. Neither answer takes the other's.</summary>
    [Theory]
    [InlineData(true, NotAssessedCode.NpcNotThereAtLoad)]
    [InlineData(false, NotAssessedCode.NpcRouteNotFound)]
    public void A_clear_walk_from_the_door_and_a_named_NPC_who_is_not_there_are_two_answers(bool switchedOff, NotAssessedCode why)
    {
        var (s, chair, guest, mod, _) = FromElsewhere("Wj8" + (switchedOff ? "a" : "b"), switchedOff);
        using var _s = s;
        s.UseHook = u => AccessActors.IsToken(u.Use.ActorOrClass) && u.Use.Target == chair.Key.ToString() && u.Actors is { } here
            ? u with { Actors = [.. here, new AccessUseActor(guest.Key, s.Name(guest), 1.03f, 1, 1, AccessActorTie.Named)] } : u;
        var r = Run(s, s.F.Master, mod);
        AccessUseResult door = RoomsOwn(s, r), named = Named(s, r);
        Assert.Equal((AccessOutcomeKind.Accessible, (int?)0), (door.Outcome.Kind, door.SpeaksFor));
        Assert.All(door.ReachedFrom, x => Assert.Equal(AccessStartKind.DoorArrival, x.Kind));
        Assert.Equal([guest.Key.ToString()], door.NotTraced);
        Assert.Equal(2, door.Covers.Count);
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start, why), (named.Outcome.Kind, named.Outcome.Step, named.Outcome.Reason?.Code));
        Assert.Empty(named.ReachedFrom);
    }

    /// <summary>Mzulft04z (014F2E), whose only start is door 0AF24C.</summary>
    [Fact]
    public void A_result_from_a_door_alone_says_it_covers_the_walk_from_that_door()
    {
        var s = new Scene("Wj3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = RoomsOwn(s, Run(s, s.F.Master, mod));
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
        Assert.All(u.ReachedFrom, x => Assert.Equal(AccessStartKind.DoorArrival, x.Kind));
        Assert.StartsWith($"This covers the walk to {s.Name(chair)} from where NPCs come in through ", Assert.Single(u.Covers), StringComparison.Ordinal);
    }

    /// <summary>Puzzle rooms 00268C and 001B73: the one "NPC" of each lies dead inside a wall and an icicle, and 36 uses read "starts with its body
    /// reaching into" them. A named NPC who starts dead is said to be dead, wherever the body lies.</summary>
    [Fact]
    public void A_named_NPC_who_starts_dead_has_no_start_and_the_sentence_says_dead()
    {
        var (s, chair, guest, mod, _) = FromElsewhere("Wj9");
        using var _s = s;
        s.UseHook = u => AccessActors.IsToken(u.Use.ActorOrClass) ? u : u with { Actors = [new AccessUseActor(guest.Key, s.Name(guest), 1.03f, 1, 1, AccessActorTie.Named) { StartsDead = true }] };
        var u = Named(s, Run(s, s.F.Master, mod));
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start, NotAssessedCode.NpcStartsDead), (u.Outcome.Kind, u.Outcome.Step, u.Outcome.Reason?.Code));
        Assert.Contains("is placed dead in Wj9Cellar", u.Outcome.Reason!.Sentence, StringComparison.Ordinal);
        Assert.Empty(u.ReachedFrom);
    }

    /// <summary>The way through a load door's own triangle, cut between the door's arrival and that triangle: with the shipped rows, or with an
    /// opening width declared, the run stopped with "this is a fault in SkyWright" where the ground under the
    /// door itself was clear.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_load_door_shut_off_from_its_own_ground_is_answered_not_a_fault(bool shipped)
    {
        var (s, hall, cellar, block) = WhoAndHowFar.HallAndCellar("Wj10" + (shipped ? "s" : "d"));
        using var _s = s;
        var (cook, _) = s.F.Npc("Cook");
        s.L(s.F.Master.Actor(cellar, cook, new Vector3(256, 400, 0)), "cook");
        var cal = shipped ? Scene.Calibration(Cal.Shipped) : BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, block]) with { Calibration = cal });
        var door = Assert.Single(r.Uses, u => u.Cell == cellar.Cell.ToString() && AccessActors.IsToken(u.Use.ActorOrClass));
        if (shipped)
        {
            // the block's face is 24 units from where the door brings an NPC out: the shipped strict body (24) touches it there, the test
            // file's (22) does not and is shut off beyond it; the shipped body is not measured at such a start, so it is said, and no loss
            Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.NpcStartObstructed), (door.Outcome.Kind, door.Outcome.Reason!.Code));
            Assert.Contains(block.FileName, door.Outcome.Reason.Sentence, StringComparison.OrdinalIgnoreCase);
            return;
        }
        Assert.Equal(AccessOutcomeKind.Lost, door.Outcome.Kind);
        Assert.Equal([block.FileName], door.Repairs.SelectMany(x => x.Units).Select(x => x.Plugin).Distinct());
    }

    /// <summary>A creature stands in the room's cut-off part with the chair: it is listed apart, so it makes no way there.</summary>
    [Fact]
    public void An_actor_the_order_read_leaves_out_is_no_start()
    {
        var s = new Scene("Wj4");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, _) => x is > 448 and < 576);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (wolf, _) = s.F.Npc("Wolf");
        var placed = s.L(s.F.Master.Actor(hall, wolf, new Vector3(800, 256, 0)), "wolf");
        s.UseHook = u => u with { Actors = u.Actors?.Where(a => a.Actor != placed.Key).ToList(), CreaturesNotJudged = 1 };
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = RoomsOwn(s, Run(s, s.F.Master, mod));
        Assert.DoesNotContain(u.ReachedFrom, x => x.Subject == placed.Key.ToString());
        Assert.NotEqual(AccessOutcomeKind.Accessible, u.Outcome.Kind);
    }
}
