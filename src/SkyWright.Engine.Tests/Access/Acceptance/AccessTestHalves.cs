using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// The first release ships the NPC check alone. A test written when both checks were to ship together states both; it runs here
// as two tests over one body: its own name asserts the NPC share (every NPC and shared assertion it always had, with the NPC
// check run alone), and the same name with "_player_half" asserts the whole joint expectation, skipped until the player check
// returns. Resuming is removing the skip.

/// <summary>Which share of a test written for both checks runs.</summary>
public enum Half
{
    /// <summary>The NPC check alone, the player check skipped: what the first release shows.</summary>
    Npc,
    /// <summary>Both checks and the join, as the test was written.</summary>
    Both,
}

public static class PlayerDeferred
{
    public const string Why = "The owner deferred the player check to a later release on December 23; resume from impl/S5/RESUME-NOTE.md. Removing this skip resumes the test as written.";

    /// <summary>The ending of a deferred joint test whose NPC share runs under the name without it.</summary>
    public const string HalfEnding = "_player_half";
}

public sealed partial class Scene
{
    /// <summary>A run of one share of a test: both checks, or the NPC check with the player check skipped.
    /// <paramref name="calibration"/>: the rows the test declares itself, in place of a file's.</summary>
    public AccessRun Run(Half half, Cal cal, IReadOnlyList<FixturePlugin> order, ActiveSetup? setup = null, AccessLimits? limits = null,
                         IReadOnlyList<OtherCheckRow>? others = null, string testFile = "test-measured.json", AccessCalibration? calibration = null, NpcAccessOptions? npcOptions = null)
    {
        if (half == Half.Both && calibration is null && npcOptions is null) return Run(cal, order, setup, limits, others, testFile);
        var input = Input(cal, order, setup, limits, testFile: testFile);
        if (calibration is not null) input = input with { Calibration = calibration };
        var npc = NpcAccessCheck.Run(input, npcOptions ?? new NpcAccessOptions());
        string setupName = (setup ?? Ordinary).Setup?.Name ?? "not identified";
        var arms = Selection(order);
        if (half == Half.Npc) return NpcAlone(npc, setupName, arms, others);
        var player = PlayerAccessCheck.Run(input);
        return new AccessRun(npc, player, AccessCauses.Findings([npc, player]),
                             AccessJoin.Join(Receipt(npc, setup: setupName, arms: arms), Receipt(player, setup: setupName, arms: arms), others ?? []));
    }

    /// <summary>The NPC check's result in the view the first release shows: the join given a skipped player check.</summary>
    public static AccessRun NpcAlone(AccessCheckResult npc, string setup = MovementSetup.OrdinaryName, AccessArmSelection? arms = null, IReadOnlyList<OtherCheckRow>? others = null)
    {
        var none = new AccessCheckResult(AccessCheckKind.PlayerAccess, false, null, [], [], []);
        return new AccessRun(npc, none, AccessCauses.Findings([npc]),
                             AccessJoin.Join(Receipt(npc, setup: setup, arms: arms), Receipt(none, AccessProgramState.Skipped, setup, arms), others ?? []));
    }

    /// <summary>The one assertion of a test in either share: the joint expectation as written, or its NPC share
    /// (<see cref="Expect.NpcShare"/>) with the player's uses left out.</summary>
    public void Check(Half half, Expect expected, AccessRun run, Show show = Show.Default)
    {
        if (half == Half.Both) Check(expected, run, show);
        else Check(expected.NpcShare(), run, show & ~Show.PlayerUses);
    }

    /// <summary>The NPC share of a scene made for a player loss: no NPC warning and no NPC row anywhere in the scene (the
    /// focus does not narrow these two), and each NPC use of a focused target listed apart as judged or not assessed. An
    /// unexpected warning or row is printed with its use, step and repair. <paramref name="listUses"/> false: the uses are not
    /// stated, where what they should read is not settled.</summary>
    public void CheckNoNpcLoss(AccessRun run, string[]? judged = null, string[]? notAssessed = null, bool listUses = true)
    {
        string Report(IEnumerable<string> warnings, IEnumerable<string> rows, IEnumerable<string> yes, IEnumerable<string> no)
        {
            var sb = new StringBuilder();
            foreach (var (name, lines) in new[] { ("npc warnings", warnings), ("npc rows", rows), ("npc uses judged", yes), ("npc uses not assessed", no) })
            {
                var list = lines.Order(StringComparer.Ordinal).ToList();
                sb.Append(name).Append(": ").Append(list.Count).Append('\n');
                foreach (var l in list) sb.Append("  ").Append(l).Append('\n');
            }
            return sb.ToString();
        }
        var npc = AccessCheckKind.NpcAccess;
        var byId = run.Join.Warnings.ToDictionary(f => f.FindingId, Units);
        var uses = run.Npc.Uses.Where(u => listUses && InFocus(u.Use.Target)).ToList();
        string Line(AccessUseResult u) => $"{Sub(AccessIdentity.Use(u.Use))}: {Outcome(u.Outcome, Show.CodesOnly)}";
        string expected = Report([], [], judged ?? [], notAssessed ?? []),
               actual = Report(run.Join.Warnings.Where(f => f.Impacts.Any(i => i.Use.Kind == npc)).Select(f => Finding(f, byId, Show.Impacts).TrimEnd('\n')),
                            run.Findings.Rows.Where(r => r.Use.Kind == npc).Select(r => Sub(r.Identity)),
                            uses.Where(u => u.Outcome.Kind != AccessOutcomeKind.NotAssessed).Select(Line),
                            uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.NotAssessed).Select(Line));
        // both texts whole: Assert.Equal cuts them short, and the unexpected warning is what the reader needs
        Assert.True(expected == actual, $"expected\n{expected}actual\n{actual}");
    }
}

public sealed partial class Expect
{
    /// <summary>The NPC share of this joint expectation, derived and never typed a second time: every NPC use, NPC impact and
    /// NPC row as stated; a finding with NPC impacts keeps its shape, units and links and loses its player count; one with player
    /// impacts alone goes; the totals count what is left. An expectation this cannot split safely throws.</summary>
    public Expect NpcShare()
    {
        var e = new Expect { _npcShown = _npcShown, _npcCount = _npcCount };
        e._npc.AddRange(_npc);
        e._rows.AddRange(_rows.Where(r => !r.StartsWith("PLAYER-ACCESS|", StringComparison.Ordinal)));
        int npcImpacts = 0;
        foreach (var w in _warnings)
        {
            var lines = w.TrimEnd('\n').Split('\n');
            var head = Regex.Match(lines[0], @"^(finding \w+ \[.+\] npc )(\d+)( player )\d+(.*)$");
            if (!head.Success) throw new InvalidOperationException($"not a finding line: {lines[0]}");
            int npc = int.Parse(head.Groups[2].Value);
            if (npc == 0) continue;
            npcImpacts += npc;
            string[] kept = [$"{head.Groups[1].Value}{npc}{head.Groups[3].Value}0{head.Groups[4].Value}",
                             .. lines.Skip(1).Where(l => !l.StartsWith("  impact PLAYER-ACCESS|", StringComparison.Ordinal))];
            e._warnings.Add(string.Join('\n', kept));
        }
        if (_w != _warnings.Count && _warnings.Count > 0) throw new InvalidOperationException($"{_w} warnings are expected and {_warnings.Count} are stated");
        if (_w > 0 && _warnings.Count == 0) throw new InvalidOperationException("the expected warnings are counted and not stated, so whose they are is not known");
        e._w = e._warnings.Count;
        if (_totals is { } t)
        {
            if (t[4] != 0) throw new InvalidOperationException("uses listed under several warnings are not split");
            if (t[2] != npcImpacts) throw new InvalidOperationException($"the totals say {t[2]} NPC impacts and the findings {npcImpacts}");
            if (t[5] != 0 && !_npcShown) throw new InvalidOperationException("uses out of reach with their masters alone are counted and not stated");
            int inside = t[5] == 0 ? 0 : _npc.Where(l => l.Line.StartsWith("OutOfReachWithItsMastersAlone ", StringComparison.Ordinal)).Sum(l => l.N);
            // the player check did not run, so the join gives no number for it
            e._totals = [e._w, t[3] == 0 ? t[1] : t[2], t[2], null, 0, inside];   // with no player impact every lost use stated is an NPC's, also one in no warning
        }
        return e;
    }
}

public class AccessTestHalvesTests
{
    [Fact]
    public void The_npc_share_of_an_expectation_keeps_every_npc_statement_and_drops_only_the_players()
    {
        var joint = new Expect().Warnings(3)
            .Finding("finding OneUnit [wall by A.esp] npc 2 player 1 hosted by X\n  impact NPC-ACCESS|a: Lost\n  impact PLAYER-ACCESS|b: Lost")
            .Finding("finding OneUnit [screen by B.esp] npc 0 player 1\n  impact PLAYER-ACCESS|c: Lost")
            .Finding("finding Alternatives [x by A.esp | y by B.esp] npc 1 player 0")
            .Npc(4, (3, "Lost"), (1, "OutOfReachWithItsMastersAlone at AimLine by A.esp")).Player(2, (2, "Lost"))
            .Row("NPC-ACCESS|a|wall").Row("PLAYER-ACCESS|b|wall").Totals(3, 5, 3, 2, inside: 2);
        Assert.Equal("warnings: 2\nfinding Alternatives [x by A.esp | y by B.esp] npc 1 player 0\n" +
                     "finding OneUnit [wall by A.esp] npc 2 player 0 hosted by X\n  impact NPC-ACCESS|a: Lost\n" +
                     "npc uses: 4\n  3 x Lost\n  1 x OutOfReachWithItsMastersAlone at AimLine by A.esp\nrow NPC-ACCESS|a|wall\n" +
                     "totals: warnings 2, lost uses 3, npc impacts 3, player impacts none, listed under several 0, with its masters alone 1\n",
                     joint.NpcShare().Render(Show.Default | Show.Rows));
    }

    [Fact]
    public void An_expectation_that_does_not_say_whose_its_warnings_are_is_not_split()
    {
        Assert.Throws<InvalidOperationException>(() => new Expect().Warnings(1).NpcShare());
        Assert.Throws<InvalidOperationException>(() => new Expect().Warnings(0).Totals(0, 1, 1, 0).NpcShare());
    }

    /// <summary>Only the tests that ask the player check alone are skipped whole; every other deferred test keeps its NPC share
    /// running under its own name, on every case it defers, but for those whose NPC share asked what only the retired NPC check
    /// answered: they are named here, so that a test which loses its NPC share by accident is told.</summary>
    [Fact]
    public void Only_the_two_tests_of_the_player_check_alone_are_deferred_whole()
    {
        var skipped = typeof(PlayerDeferred).Assembly.GetTypes().SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttributes<FactAttribute>().Any(a => a.Skip == PlayerDeferred.Why)).ToList();
        static List<string> Cases(MethodInfo m) => [.. m.GetCustomAttributes<InlineDataAttribute>().SelectMany(d => d.GetData(m)).Select(d => "(" + string.Join(", ", d) + ")")];
        var whole = new List<string>(); var retired = new List<string>();
        foreach (var m in skipped)
        {
            if (!m.Name.EndsWith(PlayerDeferred.HalfEnding, StringComparison.Ordinal)) { whole.Add(m.Name); continue; }
            if (NpcShareRetired.Contains(m.Name)) { retired.Add(m.Name); continue; }
            var running = m.DeclaringType!.GetMethod(m.Name[..^PlayerDeferred.HalfEnding.Length]);
            Assert.True(running?.GetCustomAttribute<FactAttribute>() is { Skip: null }, $"{m.Name} is deferred and its NPC share does not run");
            Assert.Empty(Cases(m).Except(Cases(running!)));
        }
        Assert.Equal(["Case08a_a_block_an_exterior_mod_stands_over_the_load_door_outside_cuts_the_players_way_in",
                      "Case26_the_only_door_to_one_of_two_seats_is_lost_and_the_other_seat_still_works"], whole.Order(StringComparer.Ordinal));
        Assert.Equal(NpcShareRetired, retired.Order(StringComparer.Ordinal));
    }

    /// <summary>The deferred player halves whose NPC share went with the retired NPC check. The player share stays, for when that check is taken up again.</summary>
    static readonly string[] NpcShareRetired =
    [
        "A_bridge_added_and_then_blocked_does_not_make_the_first_closing_needed_player_half",
        "A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result_player_half",
        "A_cupboard_in_front_of_one_stranded_chair_with_its_sides_open_adds_no_warning_player_half",
        "A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_player_half",
        "A_missing_strip_of_walking_ground_strands_20_chairs_and_the_player_still_sits_player_half",
        "A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_player_half",
        "A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_player_half",
        "A_screen_stops_the_players_line_while_NPCs_come_round_and_sit_player_half",
        "A_third_alternative_keeps_the_earlier_rows_and_their_decisions_player_half",
        "A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_player_half",
        "Adjacent_shutters_serving_separate_routes_are_two_warnings_player_half",
        "An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_player_half",
        "An_unread_shape_on_the_only_route_is_named_per_use_player_half",
        "Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing_player_half",
        "Case_2c_a_side_left_open_narrower_than_the_lab_tried_is_not_settled_for_either_actor_player_half",
        "On_C1_there_is_no_warning_and_the_use_is_reached_by_a_jump_with_C1_player_half",
        "On_the_ordinary_game_one_warning_says_reachable_by_a_jump_with_C1_player_half",
        "One_wall_closes_a_chair_to_both_actors_with_the_navmesh_unchanged_player_half",
        "Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_player_half",
        "Two_blockers_that_each_alone_leave_a_way_are_one_joint_warning_and_an_unrelated_navmesh_edit_is_named_nowhere_player_half",
        "Two_doors_that_lead_only_to_each_other_give_no_strict_start_player_half",
        "Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved_player_half",
        "Two_tasks_of_one_actor_on_one_chair_are_two_rows_player_half",
        "Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named_player_half",
        "With_the_active_setup_not_identified_both_conditional_results_are_shown_and_no_warning_player_half",
        "With_the_file_before_the_player_lab_the_jump_limits_are_not_assessed_player_half",
        "With_the_route_restored_chair07s_sit_past_the_cupboard_is_not_settled_for_either_actor_player_half",
    ];
}
