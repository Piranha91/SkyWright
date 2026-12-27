using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A warning needs two mods (plan 10R.5 (c), 13.22, 13.24, 13.201). A mod that closes the base game's own chairs is shown and not
/// counted, and that is measured on every side: within reach with the base game alone, out of reach with the mod and its masters alone,
/// every repair the mod's. A second mod's chairs behind the same wardrobe are one warning.</summary>
public class AccessOneModTests
{
    /// <summary>The base game's hall with a guest and two chairs in its east half, and a plugin that needs only the base game and whose wardrobe
    /// closes the whole width between the door and the chairs. The guest stands on the door's side.</summary>
    static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixtureRef Guest, FixturePlugin Closes, FixtureRef Wardrobe) Closed(string prefix, string master = "Skyrim")
    {
        var s = new Scene(prefix, masterName: master);
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 2, 640, 900, 440);
        s.Focus([.. chairs]);
        var (npc, _) = s.F.Npc("Guest");
        var guest = s.L(s.F.Master.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        var p = s.F.Plugin("Closes");
        var wardrobe = s.L(p.Solid(hall, new Vector3(544, 256, 0), new Vector3(65, 512, 184)), "wardrobe");
        return (s, hall, chairs, guest, p, wardrobe);
    }

    static AccessUseResult Of(AccessRun r, FixtureRef target) => r.Npc.Uses.Single(u => u.Use.Target == target.Key.ToString());

    [Fact]
    public void A_mod_that_closes_the_base_games_chairs_alone_is_shown_with_its_three_measurements_and_not_counted()
    {
        var (s, _, chairs, guest, closes, wardrobe) = Closed("Om1");
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, closes]);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        foreach (var chair in chairs)
        {
            var u = Of(run, chair);
            Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, AccessStep.OnTheWay, closes.FileName), (u.Outcome.Kind, u.Outcome.Step, u.Outcome.Mod));
            Assert.Equal($"{s.Name(chair)} is out of reach with {closes.FileName} and its masters alone.", u.Outcome.Words(s.Name(chair)));
            // the base game alone: reached; the mod and its masters alone: measured out of reach; the one repair: the mod's wardrobe
            Assert.Equal(AccessComparisonVerdict.Loss, u.Comparisons.Single(x => x.From == AccessPreviousState.BaseGameAlone.Key).Verdict);
            Assert.Equal(NoPreviousUseKind.MeasuredFailure, u.Comparisons.Single(x => x.From == AccessPreviousState.MastersAlone(closes.FileName).Key).NoPreviousUse);
            Assert.Equal([wardrobe.Key.ToString()], u.Repairs.SelectMany(r => r.Units).Select(x => x.FormKey));
        }
    }

    [Fact]
    public void Two_chairs_of_a_second_mod_are_one_warning_naming_the_wardrobe_and_the_base_games_two_stay_apart()
    {
        var (s, hall, chairs, _, closes, wardrobe) = Closed("Om2");
        using var _s = s;
        var seats = s.F.Plugin("Seats");
        var added = new[] { 880f, 960 }.Select((x, i) => s.L(seats.Place(hall, s.F.Chair(), new Vector3(x, 440, 0), MathF.PI), "seat " + i)).ToList();
        s.Focus([.. chairs, .. added]);
        var run = s.Run(Cal.Test, [s.F.Master, seats, closes]);
        var warning = Assert.Single(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.Equal([(wardrobe.Key.ToString(), closes.FileName)], warning.Units.Select(u => (u.FormKey, u.Plugin)));
        Assert.Equal(added.Select(x => x.Key.ToString()).Order(), warning.Impacts.Where(i => i.Use.Kind == AccessCheckKind.NpcAccess).Select(i => i.Use.Target).Order());
        Assert.All(added, x => Assert.Equal(AccessOutcomeKind.Lost, Of(run, x).Outcome.Kind));
        Assert.All(chairs, x => Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, closes.FileName), (Of(run, x).Outcome.Kind, Of(run, x).Outcome.Mod)));
        Assert.Equal(2, run.Join.Totals.NpcImpacts);
    }

    /// <summary>The planted inn (Moorside Inn 0138CE, a wardrobe of one test plugin, two chairs of another): both chairs are reached with their
    /// plugin alone and lost with the wardrobe's, by one proved repair that restores the same joins for both. One warning lists both; neither
    /// plugin alone gives one, and the base game's two stay with the wardrobe's plugin and its masters alone.</summary>
    [Fact]
    public void Two_uses_lost_to_one_wardrobe_share_one_proved_repair_and_one_warning_and_neither_plugin_alone_gives_any()
    {
        var (s, hall, chairs, _, closes, wardrobe) = Closed("Om9");
        using var _s = s;
        var seats = s.F.Plugin("Seats");
        var added = new[] { 880f, 960 }.Select((x, i) => s.L(seats.Place(hall, s.F.Chair(), new Vector3(x, 440, 0), MathF.PI), "seat " + i)).ToList();
        s.Focus([.. chairs, .. added]);
        static IEnumerable<AccessFinding> Warnings(AccessRun r) => r.Join.Warnings.Where(w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));

        var chairsAlone = s.Run(Cal.Test, [s.F.Master, seats]);
        Assert.Empty(Warnings(chairsAlone));
        Assert.All(added.Concat(chairs), x => Assert.Equal(AccessOutcomeKind.Accessible, Of(chairsAlone, x).Outcome.Kind));
        var wardrobeAlone = s.Run(Cal.Test, [s.F.Master, closes]);
        Assert.Empty(Warnings(wardrobeAlone));
        Assert.DoesNotContain(wardrobeAlone.Npc.Uses, u => added.Any(x => x.Key.ToString() == u.Use.Target));

        var both = s.Run(Cal.Test, [s.F.Master, seats, closes]);
        var lost = added.Select(x => Of(both, x)).ToList();
        Assert.All(lost, u =>
        {
            Assert.Equal((AccessOutcomeKind.Lost, AccessStep.OnTheWay), (u.Outcome.Kind, u.Outcome.Step));
            Assert.True(u.Search!.Complete);
            var repair = Assert.Single(u.Repairs);
            Assert.Equal(RepairStrength.Proved, repair.Strength);
            Assert.Equal((wardrobe.Key.ToString(), closes.FileName), (Assert.Single(repair.Units).FormKey, repair.Units[0].Plugin));
            Assert.NotEmpty(repair.Restores);
        });
        Assert.Equal(lost[0].Repairs[0].Restores.Select(r => r.Key).Order(), lost[1].Repairs[0].Restores.Select(r => r.Key).Order());
        Assert.Equal(added.Select(x => x.Key.ToString()).Order(), Assert.Single(Warnings(both)).Impacts.Where(i => i.Use.Kind == AccessCheckKind.NpcAccess).Select(i => i.Use.Target).Order());
        Assert.All(chairs, x => Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, closes.FileName), (Of(both, x).Outcome.Kind, Of(both, x).Outcome.Mod)));
    }

    [Fact]
    public void A_chair_of_the_wardrobes_own_plugin_is_no_warning()
    {
        var (s, hall, _, _, closes, _) = Closed("Om3");
        using var _s = s;
        var own = s.L(closes.Place(hall, s.F.Chair(), new Vector3(840, 440, 0), MathF.PI), "own chair");
        s.Focus(own);
        var run = s.Run(Cal.Test, [s.F.Master, closes]);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, closes.FileName), (Of(run, own).Outcome.Kind, Of(run, own).Outcome.Mod));
    }

    /// <summary>A list of masters proves nothing: each case has a plugin that needs only the base game and closes a base-game chair, and a
    /// second mod's part in it.</summary>
    [Theory]
    [InlineData("a mod opened the way")]
    [InlineData("a mod moved the chair")]
    [InlineData("the way stays open with the mod alone")]
    [InlineData("the way stays open with the mod alone and its master is needed")]
    public void A_loss_another_mod_has_a_part_in_stays_a_warning(string part)
    {
        var s = new Scene("Om4" + part.Length, masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        if (part == "a mod opened the way")
        {
            // it opened it before the selected mod came: the use worked, and not in the base game
            other.Remove(s.F.Master.Solid(hall, new Vector3(544, 256, 0), new Vector3(16, 512, 256)));
            s.NotSelected.Add(other);
        }
        else if (part.EndsWith("needed", StringComparison.Ordinal))
        {
            // half a wall of a mod the selected one needs: each is passed alone, and every repair found is the selected mod's
            s.L(other.Solid(hall, new Vector3(544, 128, 0), new Vector3(65, 256, 184)), "half");
            s.NotSelected.Add(other);
        }
        else if (part == "a mod moved the chair") other.Move(chair, new Vector3(840, 440, 0));
        else other.Solid(hall, new Vector3(544, 128, 0), new Vector3(65, 256, 184));
        var closes = part.EndsWith("needed", StringComparison.Ordinal) ? s.F.Plugin("Closes", s.F.Master, other) : s.F.Plugin("Closes");
        bool half = part.StartsWith("the way", StringComparison.Ordinal);
        var wardrobe = s.L(closes.Solid(hall, new Vector3(544, half ? 384 : 256, 0), new Vector3(65, half ? 256 : 512, 184)), "wardrobe");
        var run = s.Run(Cal.Test, [s.F.Master, other, closes]);
        Assert.Equal(AccessOutcomeKind.Lost, Of(run, chair).Outcome.Kind);
        Assert.Contains(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        // with the other mod's half put back the wardrobe stands on a short way and the way round it is open: whether that mod has a part in it is not known, and the loss says so
        Assert.Equal(part.EndsWith("needed", StringComparison.Ordinal) ? $"Whether {s.Name(chair)} would be out of reach without the changes of {other.FileName} is not known. With only the changes of {closes.FileName}: "
                         + NotAssessedReason.Of(NotAssessedCode.NpcWayRoundUnmeasured, ("object", s.Name(wardrobe)), ("mod", closes.FileName), ("target", s.Name(chair))).Sentence : null,
                     Of(run, chair).Outcome.Words(s.Name(chair)));
        // and so does its warning
        Assert.All(run.Join.Warnings.SelectMany(w => w.Impacts).Where(i => i.Use.Equals(Of(run, chair).Use)), i => Assert.Equal(Of(run, chair).Outcome.Note, i.Outcome.Note));
        if (part.EndsWith("needed", StringComparison.Ordinal)) Assert.All(Of(run, chair).Repairs, r => Assert.All(r.Units, u => Assert.Equal(closes.FileName, u.Plugin)));
    }

    /// <summary>With both mods selected the setup before them is the base game, whose wall one of them takes away: out of reach already.</summary>
    [Fact]
    public void A_way_one_of_two_selected_mods_opened_was_out_of_reach_before_them()
    {
        var s = new Scene("Om7", masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        other.Remove(s.F.Master.Solid(hall, new Vector3(544, 256, 0), new Vector3(16, 512, 256)));
        var closes = s.F.Plugin("Closes");
        closes.Solid(hall, new Vector3(544, 256, 0), new Vector3(65, 512, 184));
        var run = s.Run(Cal.Test, [s.F.Master, other, closes]);
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, Of(run, chair).Outcome.Kind);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
    }

    /// <summary>A master that is itself a mod and changes the room (plan 13.24 (5), 13.27): with its changes undone the wardrobe still closes
    /// the way, and without the wardrobe the way is open then. Where that cannot be measured, the sentence says what is not known.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_needed_mod_with_no_part_in_it_is_measured_and_where_it_cannot_be_the_limit_is_said(bool refused)
    {
        var s = new Scene("Om8" + refused, masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        var box = other.Solid(hall, new Vector3(960, 40, 0), new Vector3(16, 16, 16));
        s.NotSelected.Add(other);
        var closes = s.F.Plugin("Closes", s.F.Master, other);
        closes.Solid(hall, new Vector3(544, 256, 0), new Vector3(65, 512, 184));
        var input = s.Input(Cal.Test, [s.F.Master, other, closes]);
        if (refused) ((FixtureSceneSource)input.Scenes!).Refuse[box.Key.ToString()] = "the box cannot be taken out";
        var u = NpcAccessCheck.Run(input).Uses.Single(x => x.Use.Target == chair.Key.ToString());
        Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, closes.FileName), (u.Outcome.Kind, u.Outcome.Mod));
        string settled = $"{s.Name(chair)} is out of reach with {closes.FileName} and its masters alone.";
        Assert.Equal(refused ? settled + $" Whether {s.Name(chair)} would be out of reach without the changes of {other.FileName} is not known, because the setup with them undone could not be built: the box cannot be taken out."
                             : settled, u.Outcome.Words(s.Name(chair)));
    }

    /// <summary>Each of two mods closes half the way, and the scan cannot take the other's half out: every repair it finds is the first mod's.
    /// With that mod and its masters alone the way is open, which is measured, so the loss stays a warning.</summary>
    [Fact]
    public void A_repair_that_could_not_be_tried_does_not_make_the_loss_one_mods_own()
    {
        var s = new Scene("Om10", masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        var half = other.Solid(hall, new Vector3(544, 128, 0), new Vector3(65, 256, 184));
        var closes = s.F.Plugin("Closes");
        closes.Solid(hall, new Vector3(544, 384, 0), new Vector3(65, 256, 184));
        var input = s.Input(Cal.Test, [s.F.Master, other, closes]);
        ((FixtureSceneSource)input.Scenes!).Refuse[half.Key.ToString()] = "the half cannot be taken out";
        var u = NpcAccessCheck.Run(input).Uses.Single(x => x.Use.Target == chair.Key.ToString());
        Assert.Equal(AccessOutcomeKind.Lost, u.Outcome.Kind);
        Assert.All(u.Repairs.SelectMany(r => r.Units), x => Assert.Equal(closes.FileName, x.Plugin));
    }

    [Fact]
    public void A_second_mod_that_only_renames_the_chair_has_no_part_in_the_loss()
    {
        var (s, _, chairs, _, closes, _) = Closed("Om5");
        using var _s = s;
        var rename = s.F.Plugin("Rename"); rename.Move(chairs[0], new Vector3(640, 440, 0));   // an override that changes nothing the use depends on
        var run = s.Run(Cal.Test, [s.F.Master, rename, closes]);
        Assert.Equal((AccessOutcomeKind.OutOfReachWithItsMastersAlone, closes.FileName), (Of(run, chairs[0]).Outcome.Kind, Of(run, chairs[0]).Outcome.Mod));
    }

    [Fact]
    public void Taking_the_second_mod_out_repairs_nothing()
    {
        var (s, hall, _, _, closes, _) = Closed("Om6");
        using var _s = s;
        var seats = s.F.Plugin("Seats");
        var seat = s.L(seats.Place(hall, s.F.Chair(), new Vector3(840, 440, 0), MathF.PI), "seat");
        s.Focus(seat);
        var first = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, seats, closes]));
        Assert.Equal(AccessOutcomeKind.Lost, first.Uses.Single(u => u.Use.Target == seat.Key.ToString()).Outcome.Kind);
        var without = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, closes]) with { Base = first });
        var row = Assert.Single(without.BaseAnswers, r => r.Use.Target == seat.Key.ToString());
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured), (row.Status!.Cause, row.Status.Use));
        Assert.False(string.IsNullOrWhiteSpace(row.Status.UseWhy));
    }
}
