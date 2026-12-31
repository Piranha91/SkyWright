using System.Numerics;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The access contracts that are code already in stage S0: the row identity, the not-assessed sentences and their
/// order, the conditions an outcome holds under, and the configuration identity. Green from S0 on.</summary>
public class AccessContractTests
{
    const string O = " A use that differs between the two results may differ because of that and not because of the load orders, so their rows are not shown side by side.";
    const string K = " Which one the game uses was not determined, so this run's access results are kept apart from other runs'.";
    const string Chair = "000801:AxMaster.esm", Chest = "000802:AxMaster.esm", DoorA = "000803:AxMaster.esm";

    [Fact]
    public void Row_identity_is_directional_and_keeps_its_slots_in_order()
    {
        var doorBlocksChest = new AccessUse(AccessCheckKind.PlayerAccess, "take", Chest, AccessActors.Player);
        var chestBlocksDoor = new AccessUse(AccessCheckKind.PlayerAccess, "open", DoorA, AccessActors.Player);
        string a = AccessIdentity.Row(doorBlocksChest, DoorA), b = AccessIdentity.Row(chestBlocksDoor, Chest);
        Assert.Equal("PLAYER-ACCESS|take|000802:AxMaster.esm|player|-|000803:AxMaster.esm", a);
        Assert.Equal("PLAYER-ACCESS|open|000803:AxMaster.esm|player|-|000802:AxMaster.esm", b);
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Row_identity_names_unknown_when_no_cause_is_isolated()
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, AccessActors.NpcsInRoom);
        Assert.Equal("NPC-ACCESS|sit|000801:AxMaster.esm|npcs-in-room|-|unknown", AccessIdentity.Row(use, null));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("Unknown")]
    [InlineData(" unknown ")]
    public void The_word_unknown_can_never_be_a_real_cause(string cause)
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, AccessActors.NpcsInRoom);
        var e = Assert.Throws<ArgumentException>(() => AccessIdentity.Row(use, cause));
        Assert.Equal("'unknown' is reserved for a cause that is not isolated and cannot be a cause", e.Message);
    }

    [Fact]
    public void Form_keys_are_written_in_the_one_canonical_form_and_anything_else_is_refused()
    {
        // FormIdToken.Of (SkyWright.Core) is the one place the saved files spell a FormKey: Mutagen's text, upper-case hex.
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", "000abc:AxMaster.esm", AccessActors.NpcsInRoom, "000a01:AxA.esp");
        Assert.Equal("NPC-ACCESS|sit|000ABC:AxMaster.esm|npcs-in-room|000A01:AxA.esp|000B01:AxC.esp", AccessIdentity.Row(use, "000b01:AxC.esp"));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(use with { Target = "chair01" }, null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(use, "the wall"));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(use with { Action = "Sit" }, null));
    }

    [Fact]
    public void Two_tasks_on_one_chair_and_actor_have_two_identities()
    {
        const string actor = "000900:AxA.esp";
        var morning = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, actor, "000A01:AxA.esp");
        var evening = new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, actor, "000A02:AxA.esp");
        Assert.NotEqual(AccessIdentity.Row(morning, null), AccessIdentity.Row(evening, null));
        Assert.Equal("NPC-ACCESS|sit|000801:AxMaster.esm|000900:AxA.esp|000A01:AxA.esp", AccessIdentity.Use(morning));
    }

    [Fact]
    public void A_slot_cannot_forge_another_slot()
    {
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "sit|x", Chair, AccessActors.NpcsInRoom), null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair, AccessActors.NpcsInRoom, "-"), null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "", Chair, AccessActors.NpcsInRoom), null));
        Assert.Throws<ArgumentException>(() => AccessIdentity.Row(new AccessUse(AccessCheckKind.NpcAccess, "sit", Chair + "|x", AccessActors.NpcsInRoom), null));
    }

    /// <summary>A sample value for a placeholder: a number for a measured number, else the name in angle brackets.</summary>
    internal static string Sample(string p) => NotAssessedReason.Numeric.Contains(p) ? "12" : $"<{p}>";

    [Theory]
    [InlineData("Whether NPCs cross a gap in their walking ground on an intact floor has not been measured.", "Whether it matters depends on the floor.")]
    [InlineData("The search stopped after 64 measurements.", "Scan this cell alone to finish it.")]
    [InlineData("The search stopped after 64 measurements.", "The rest is open; scan this cell alone to finish it.")]
    [InlineData("These two results differ.", "Scan both load orders again with this version of SkyWright.")]
    [InlineData("The shape was read twice.", "The load order was not compared; re-scan the load order.")]
    [InlineData("Objects outdoors are not assessed by this check.", "Whether they matter depends on the ground.")]
    [InlineData("The chair is behind a wall.", "Whether NPCs reach it is unknown.")]
    [InlineData("The chair is behind a wall.", "We cannot tell.")]
    [InlineData("The ledge was not tested.", "Whether the player climbs it depends on the game.")]
    [InlineData("The ledge is 70 units high.", "Please run SkyWright again.")]
    [InlineData("The ledge is 70 units high.", "")]
    [InlineData("", "Whether the player climbs it depends on the game.")]
    [InlineData("The ledge is 70 units high", "Whether the player climbs it depends on the game.")]
    public void The_wording_rule_refuses_the_old_forms(string established, string open) =>
        Assert.NotNull(AccessWording.Problem(new AccessSentence(established, open)));

    [Fact]
    public void A_search_that_reaches_its_budget_continues_with_a_larger_one_before_any_reason_remains()
    {
        Assert.Null(AccessLimits.Default.Problem());
        Assert.True(AccessLimits.Default.ContinuedDoorFollowDepth > AccessLimits.Default.DoorFollowDepth);
        Assert.True(AccessLimits.Default.ContinuedMeasurementsPerCell > AccessLimits.Default.MeasurementsPerCell);
        Assert.Equal("The continued search of a cell must follow more doors than the first (4), not 4.", (AccessLimits.Default with { ContinuedDoorFollowDepth = 4 }).Problem());
        Assert.Equal("The continued blame search of a cell must allow more measurements than the first (64), not 10.", (AccessLimits.Default with { ContinuedMeasurementsPerCell = 10 }).Problem());
    }

    static NotAssessedReason R(NotAssessedCode c, params (string, string)[] p) => NotAssessedReason.Of(c, p);
    [Fact]
    public void Steps_are_ordered_per_class()
    {
        Assert.Equal([AccessStep.Start, AccessStep.OnTheWay, AccessStep.WalkingGroundAtUsePoint, AccessStep.BodyRoomAtEntry, AccessStep.SweepIntoSeat, AccessStep.Completion],
                     AccessSteps.Of(ActorClass.Npc));
        Assert.Equal([AccessStep.Start, AccessStep.StanceReached, AccessStep.AimLine, AccessStep.Completion], AccessSteps.Of(ActorClass.Player));
        Assert.False(AccessSteps.Belongs(ActorClass.Player, AccessStep.SweepIntoSeat));
    }

    /// <summary>An NPC whose way is cut and one that has no ground at the use point have both not got there: neither is past the other, so a
    /// change that only turns the one into the other repairs nothing.</summary>
    [Theory]
    [InlineData(ActorClass.Npc, AccessStep.OnTheWay, AccessStep.WalkingGroundAtUsePoint, false)]
    [InlineData(ActorClass.Npc, AccessStep.WalkingGroundAtUsePoint, AccessStep.OnTheWay, false)]
    [InlineData(ActorClass.Npc, AccessStep.OnTheWay, AccessStep.BodyRoomAtEntry, true)]
    [InlineData(ActorClass.Npc, AccessStep.WalkingGroundAtUsePoint, AccessStep.BodyRoomAtEntry, true)]
    [InlineData(ActorClass.Npc, AccessStep.Start, AccessStep.WalkingGroundAtUsePoint, true)]
    [InlineData(ActorClass.Npc, AccessStep.BodyRoomAtEntry, AccessStep.BodyRoomAtEntry, false)]
    [InlineData(ActorClass.Player, AccessStep.StanceReached, AccessStep.AimLine, true)]
    [InlineData(ActorClass.Player, AccessStep.AimLine, AccessStep.StanceReached, false)]
    public void No_way_and_no_ground_at_the_use_point_are_not_past_each_other(ActorClass c, AccessStep lostAt, AccessStep now, bool past) =>
        Assert.Equal(past, AccessSteps.Past(c, lostAt, now));

    [Fact]
    public void An_outcome_states_what_its_kind_needs()
    {
        Assert.Equal("a not-assessed outcome needs a reason from the fixed list", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start).Problem());
        Assert.Equal("a StateChanged outcome needs the mod it names", new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start).Problem());
        Assert.Null(new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.WalkingGroundAtUsePoint).Problem());
    }

    static readonly AccessCondition RootAssumed = new(AccessConditionKind.AssumedRoot, "000805:AxMaster.esm", AccessConditionState.Assumed, "outside door");
    static readonly AccessCondition C1NotActive = new(AccessConditionKind.MovementSetup, "C1", AccessConditionState.NotActive);

    [Fact]
    public void An_outcome_holds_an_assumed_start_and_a_jump_setup_at_once_by_stable_ids()
    {
        var o = new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion) { Conditions = [RootAssumed, C1NotActive] };
        Assert.Null(o.Problem());
        Assert.Equal(["AssumedRoot:000805:AxMaster.esm", "MovementSetup:C1"], o.Conditions.Select(c => c.SubjectKey));
        Assert.Equal("the condition MovementSetup:C1 is stated twice", (o with { Conditions = [C1NotActive, C1NotActive with { State = AccessConditionState.Active }] }).Problem());
    }

    [Fact]
    public void A_stored_decision_is_reopened_when_only_one_of_two_conditions_changes_and_says_what_changed()
    {
        const string row = "PLAYER-ACCESS|sit|000801:AxMaster.esm|player|-|000B01:AxC.esp";
        var stored = new AccessStoredDecision(row, "accepted", [RootAssumed, C1NotActive]);
        var same = new AccessOutcome(AccessOutcomeKind.Lost, AccessStep.StanceReached) { Conditions = [C1NotActive, RootAssumed] };
        Assert.Null(AccessDecisions.ReopenBecause(stored, same));
        var setupChanged = same with { Conditions = [RootAssumed, C1NotActive with { State = AccessConditionState.Active }] };
        Assert.Equal("The conditions of this row changed since its decision was stored: the movement setup C1 was not in use and is now in use. " +
                     "The stored decision may not fit that change, so it is shown as open again.",
                     AccessDecisions.ReopenBecause(stored, setupChanged)?.Text);
        var rootProved = same with { Conditions = [C1NotActive] };
        Assert.Equal("The conditions of this row changed since its decision was stored: the assumed start outside door no longer applies. " +
                     "The stored decision may not fit that change, so it is shown as open again.",
                     AccessDecisions.ReopenBecause(stored, rootProved)?.Text);
        Assert.Null(AccessWording.Problem(AccessDecisions.ReopenBecause(stored, rootProved)!));
    }

    static ActiveSetup Setup(string name = "ordinary", string jump = "1.0") =>
        new ActiveSetup(new MovementSetup(name, []), SetupIdentification.FromProfile, "profile", [])
        { Settings = new Dictionary<string, string> { ["fJumpHeightMin"] = jump }, Files = [new SetupFile("SKSE/Plugins/Jump.dll", "aa11")] };

    static AccessConfigurationIdentity Id(string cal = "aaaa", ActiveSetup? setup = null, params ShapeDependency[] shapes) =>
        new(cal, setup ?? Setup(), shapes.Length > 0 ? shapes : [new ShapeDependency(@"meshes\a.nif", "Skyrim - Meshes0.bsa", "0101")], "87de8aee", AccessConfigurationIdentity.CurrentModelVersion);

    [Fact]
    public void A_changed_calibration_changes_the_identity_and_refuses_the_comparison()
    {
        var a = Id("aaaa"); var b = Id("bbbb");
        Assert.NotEqual(a.Key, b.Key);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(a, Id("AAAA")));
        Assert.Equal("The access calibration file differs between the two results." + O,
                     AccessConfigurationIdentity.RefuseComparison(a, b)?.Text);
        Assert.Contains("The movement setup differs: ordinary in the first result, better-jumping-ng in the second.", AccessConfigurationIdentity.RefuseComparison(a, Id(setup: Setup("better-jumping-ng")))?.Text);
    }

    /// <summary>Another version of the model is the reason given whatever else differs with it, and its own name is never said. A calibration file or a table of shapes that differs within one version is said as that and as nothing more.</summary>
    [Theory]
    [InlineData(true, false, false, "The two scans used different versions of SkyWright's access checks. A change in the checks could explain a difference in the warnings.")]
    [InlineData(true, true, true, "The two scans used different versions of SkyWright's access checks. A change in the checks could explain a difference in the warnings.")]
    [InlineData(false, true, true, "The access calibration file differs between the two results." + O)]
    [InlineData(false, false, true, "The table of collision shapes SkyWright measured differs between the two results." + O)]
    public void A_difference_in_versions_is_said_only_where_the_version_differs(bool model, bool calibration, bool shapes, string said)
    {
        var other = Id(calibration ? "bbbb" : "aaaa") with { ModelVersion = model ? "access-model-0" : AccessConfigurationIdentity.CurrentModelVersion, MarkerTableSha256 = shapes ? "00" : "87de8aee" };
        Assert.Equal(said, AccessConfigurationIdentity.RefuseComparison(Id(), other)?.Text);
        Assert.Equal(said, AccessConfigurationIdentity.RefuseComparison(other, Id())?.Text);
    }

    [Fact]
    public void The_serialization_is_unambiguous()
    {
        // Codex's reproduction: model "a@b" from "c" and model "a" from "b@c" gave one key.
        var x = Id(shapes: new ShapeDependency("a@b", "c", "01"));
        var y = Id(shapes: new ShapeDependency("a", "b@c", "01"));
        Assert.NotEqual(x.Key, y.Key);
        Assert.NotEqual(x.Canonical(), y.Canonical());
    }

    [Fact]
    public void A_loose_mesh_replaced_in_place_is_refused()
    {
        // the same path, the same provider (a loose file's mod), other bytes
        var before = Id(shapes: new ShapeDependency(@"meshes\ax\wall.nif", "Loose Wall Mod", "0101"));
        var after = Id(shapes: new ShapeDependency(@"Meshes/ax/wall.nif", "Loose Wall Mod", "0202"));
        Assert.NotEqual(before.Key, after.Key);
        Assert.Equal("The shape ax\\wall.nif has different contents in the two results." + O,
                     AccessConfigurationIdentity.RefuseComparison(before, after)?.Text);
    }

    [Fact]
    public void A_jump_setting_changed_under_the_same_plugins_and_setup_name_is_refused()
    {
        var a = Id(setup: Setup(jump: "1.0")); var b = Id(setup: Setup(jump: "1.5"));
        Assert.NotEqual(a.Key, b.Key);
        Assert.Equal("The movement setting fJumpHeightMin is 1.0 in the first result and 1.5 in the second." + O,
                     AccessConfigurationIdentity.RefuseComparison(a, b)?.Text);
        var c = Id(setup: Setup() with { Files = [new SetupFile("SKSE/Plugins/Jump.dll", "bb22")] });
        Assert.Contains("The movement setup's file skse\\plugins\\jump.dll has different contents in the two results.", AccessConfigurationIdentity.RefuseComparison(a, c)?.Text);
    }

    [Fact]
    public void Two_programs_reading_different_shape_subsets_with_equal_shared_bytes_compare()
    {
        var npc = Id(shapes: [new ShapeDependency(@"meshes\floor.nif", "M.bsa", "01"), new ShapeDependency(@"meshes\chair.nif", "M.bsa", "02")]);
        var player = Id(shapes: [new ShapeDependency(@"meshes\floor.nif", "M.bsa", "01"), new ShapeDependency(@"meshes\ladder.nif", "M.bsa", "03")]);
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(npc, player));
        Assert.NotEqual(npc.Key, player.Key);
        var other = Id(shapes: [new ShapeDependency(@"meshes\floor.nif", "N.bsa", "01")]);
        Assert.Contains("The shape floor.nif was read from M.bsa in the first result and from N.bsa in the second.", AccessConfigurationIdentity.RefuseComparison(npc, other)?.Text);
        Assert.Equal("This run read the shape floor.nif twice with different contents, from M.bsa." + K,
                     Id(shapes: [new ShapeDependency(@"meshes\floor.nif", "M.bsa", "01"), new ShapeDependency(@"floor.nif", "M.bsa", "02")]).Problem()?.Text);
    }

    // ---- Codex's recheck of 027bca29 (wordcheck2/console.txt): each was accepted or threw at be4bfb2c (impl/S0fix/repro3/before) ----

    [Fact]
    public void Recheck_an_added_climbing_mod_or_changed_movement_mods_change_the_key_and_refuse_the_comparison()
    {
        var a = Id();
        var climb = Id(setup: Setup() with { UncalibratedClimbingMods = ["SkyClimb.esp"] });
        var mods = Id(setup: Setup() with { Setup = new MovementSetup("ordinary", ["Other.esp"]) });
        Assert.NotEqual(a.Key, climb.Key);
        Assert.NotEqual(a.Key, mods.Key);
        Assert.Equal("The climbing or vaulting mods differ: skyclimb.esp only in the second result." + O, AccessConfigurationIdentity.RefuseComparison(a, climb)?.Text);
        Assert.Equal("The movement setup's mods differ: other.esp only in the second result." + O, AccessConfigurationIdentity.RefuseComparison(a, mods)?.Text);
        // the order and case of the mods do not matter
        Assert.Equal(Id(setup: Setup() with { UncalibratedClimbingMods = ["B.esp", "a.esp"] }).Key, Id(setup: Setup() with { UncalibratedClimbingMods = ["A.esp", "b.esp"] }).Key);
    }

    [Fact]
    public void Recheck_setup_files_at_one_path_are_a_problem_of_the_identity_not_an_exception()
    {
        var twice = Id(setup: Setup() with { Files = [new SetupFile("one.ini", "aa"), new SetupFile("ONE.ini", "ab")] });
        string expected = "This run listed the movement setup's file one.ini twice with different contents." + K;
        Assert.Equal(expected, twice.Problem()?.Text);
        Assert.Equal(expected, AccessConfigurationIdentity.RefuseComparison(Id(), twice)?.Text);
        Assert.Equal(expected, AccessConfigurationIdentity.RefuseComparison(twice, Id())?.Text);
        var same = Id(setup: Setup() with { Files = [new SetupFile("one.ini", "aa"), new SetupFile("ONE.ini", "AA")] });
        Assert.Null(same.Problem());
        Assert.Equal(Id(setup: Setup() with { Files = [new SetupFile("one.ini", "aa")] }).Key, same.Key);
        Assert.Equal("This run read the movement setting fJumpHeightMin twice, as 1.0 and 2.0." + K,
                     Id(setup: Setup() with { Settings = new Dictionary<string, string> { ["fJumpHeightMin"] = "1.0", ["fjumpheightmin"] = "2.0" } }).Problem()?.Text);
    }

    [Fact]
    public void Recheck_no_configuration_sentence_tells_the_modder_to_scan_again()
    {
        var sentences = new[]
        {
            AccessConfigurationIdentity.RefuseComparison(Id("aaaa"), Id("bbbb")),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(setup: Setup("C1"))),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(setup: Setup() with { UncalibratedClimbingMods = ["SkyClimb.esp"] })),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(setup: Setup(jump: "2.0"))),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(setup: Setup() with { Files = [new SetupFile("SKSE/Plugins/Jump.dll", "bb22")] })),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id() with { MarkerTableSha256 = "00" }),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id() with { ModelVersion = "access-model-0" }),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(shapes: new ShapeDependency(@"meshes\a.nif", "Skyrim - Meshes0.bsa", "0202"))),
            AccessConfigurationIdentity.RefuseComparison(Id(), Id(shapes: new ShapeDependency(@"meshes\a.nif", "Other.bsa", "0101"))),
            Id(shapes: [new ShapeDependency("a.nif", "M.bsa", "01"), new ShapeDependency("a.nif", "M.bsa", "02")]).Problem(),
            Id(setup: Setup() with { Files = [new SetupFile("one.ini", "aa"), new SetupFile("ONE.ini", "ab")] }).Problem(),
        };
        foreach (var s in sentences)
        {
            Assert.NotNull(s);
            Assert.Null(AccessWording.Problem(s!));
        }
    }

    [Fact]
    public void An_earlier_load_order_is_written_by_what_it_is_and_never_by_the_words_a_sentence_says()
    {
        string Written(AccessPreviousState s) => string.Join(", ", System.Text.Json.JsonDocument.Parse(AccessJson.Write(s)).RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("kind, arm, mods, key", Written(AccessPreviousState.OfArm(AccessArms.WithoutSelection)));
        Assert.Equal("kind, arm, mods, key", Written(AccessPreviousState.ModsOwnArm("A.esp")));
        Assert.Equal("kind, arm, mods, key", Written(AccessPreviousState.MastersAlone("A.esp")));
        Assert.Equal("kind, arm, mods, key", Written(AccessPreviousState.BaseGameAlone));
    }

    [Fact]
    public void The_base_game_as_an_earlier_load_order_has_its_words()
    {
        Assert.Equal("The load order with the base game's own plugins alone", AccessPreviousState.BaseGameAlone.Words);
        var said = NotAssessedReason.Of(NotAssessedCode.BaselineNotMeasured, ("setup", AccessPreviousState.BaseGameAlone.Words), ("target", "Chair01 (000A01:Skyrim.esm)"), ("why", "its plugins could not be read"));
        Assert.StartsWith("The load order with the base game's own plugins alone could not be built: its plugins could not be read.", said.Sentence);
    }
}

/// <summary>The keys of a lost connection and the resolver contract the join uses (Codex's S0 review item 2). The resolver
/// against a real scene comes with the join in stage S3; here it is shown on synthetic connections.</summary>
public class AccessConnectionTests
{
    const string Nav = "000C01:AxMaster.esm", Wall = "000B01:AxC.esp";

    [Fact]
    public void Edges_a_fraction_of_a_unit_apart_have_different_keys()
    {
        // Codex's reproduction: 128.1 and 128.4 rounded to one edge.
        var a = AccessConnections.NavmeshEdge(Nav, 3, 4, new Vector3(128.1f, 50, 0), new Vector3(128.1f, 80, 0));
        var b = AccessConnections.NavmeshEdge(Nav, 3, 4, new Vector3(128.4f, 50, 0), new Vector3(128.4f, 80, 0));
        Assert.NotEqual(a.Key, b.Key);
        Assert.False(a.Same(b));
    }

    [Fact]
    public void An_undirected_edge_is_the_same_named_from_either_side_and_a_directed_one_is_not()
    {
        var p = new Vector3(512, 256, 0); var q = new Vector3(512, 320, 0);
        Assert.True(AccessConnections.NavmeshEdge(Nav, 142, 145, p, q).Same(AccessConnections.NavmeshEdge(Nav, 145, 142, q, p)));
        // Codex's recheck: the same undirected edge named from the other side had another key
        Assert.Equal(AccessConnections.NavmeshEdge(Nav, 142, 145, p, q).Key, AccessConnections.NavmeshEdge(Nav, 145, 142, q, p).Key);
        Assert.Equal(AccessConnections.NavmeshEdge(Nav, 142, 145, p, q).Key, AccessConnections.NavmeshEdge(Nav, 142, 145, q, p).Key);
        var up = AccessConnections.NavmeshEdge(Nav, 142, 145, p, q, directed: true);
        Assert.False(up.Same(AccessConnections.NavmeshEdge(Nav, 145, 142, p, q, directed: true)));
        Assert.True(up.Same(AccessConnections.NavmeshEdge(Nav, 142, 145, q, p, directed: true)));
        Assert.NotEqual(up.Key, AccessConnections.NavmeshEdge(Nav, 145, 142, p, q, directed: true).Key);
        Assert.False(up.Same(AccessConnections.NavmeshEdge(Nav, 142, 145, p, q)));
    }

    [Fact]
    public void A_key_resolves_to_exactly_one_lost_connection_or_says_why_not()
    {
        var p = new Vector3(512, 256, 0); var q = new Vector3(512, 320, 0); var r = new Vector3(512, 384, 0);
        var lost = new[] { AccessConnections.NavmeshEdge(Nav, 142, 145, p, q), AccessConnections.NavmeshEdge(Nav, 174, 177, q, r) };
        var (m, problem) = AccessConnections.Resolve(AccessConnections.NavmeshEdge(Nav, 145, 142, q, p), lost);
        Assert.Null(problem);
        Assert.Same(lost[0], m);
        Assert.Equal("The other check's row names a connection that none of this finding's lost connections is, so it does not host the finding.",
                     AccessConnections.Resolve(AccessConnections.NavmeshEdge(Nav, 142, 145, p, r), lost).Problem);
        Assert.Equal("The other check's row names a connection that fits 2 lost connections, so it cannot host the finding.",
                     AccessConnections.Resolve(lost[1], [lost[1], lost[1] with { }]).Problem);
        Assert.Equal("A lost navmesh edge needs its two end points.",
                     AccessConnections.Resolve(new AccessConnection(AccessConnectionKind.NavmeshEdge, Nav, new AccessTransition(Nav, "1", "2", false)), lost).Problem);
    }

    [Fact]
    public void One_long_wall_beside_two_unrelated_routes_gives_two_keys_and_the_reference_alone_names_neither()
    {
        var north = new AccessTransition(Nav, "40", "41", false);
        var south = new AccessTransition(Nav, "2", "3", false);
        var lost = new[] { AccessConnections.Obstacle(Wall, north), AccessConnections.Obstacle(Wall, south) };
        Assert.NotEqual(lost[0].Key, lost[1].Key);
        Assert.Same(lost[1], AccessConnections.Resolve(AccessConnections.Obstacle(Wall, new AccessTransition(Nav, "3", "2", false)), lost).Match);
        Assert.Equal("A lost connection names no record or no transition.",
                     AccessConnections.Resolve(AccessConnections.Obstacle(Wall, new AccessTransition("", "", "", false)), lost).Problem);
    }

    /// <summary>The planted room under the shipped calibration (run t15r1): 17 uses tried, 16 with their start obstructed and 1 with the head room not
    /// measured. The report and the command line called all 17 judged where the coverage says 0.</summary>
    [Fact]
    public void A_use_that_is_not_settled_is_counted_as_tried_and_never_as_settled()
    {
        Assert.Equal("NPC uses tried 17, settled 0, not settled 17", AccessCoverage.Tried("NPC uses", new Dictionary<string, int> { ["NotAssessed"] = 17 }));
        Assert.Equal("NPC uses tried 1,017, settled 1,000, not settled 17",
                     AccessCoverage.Tried("NPC uses", new Dictionary<string, int> { ["NotAssessed"] = 17, ["Accessible"] = 990, ["Lost"] = 10 }));
        Assert.Equal("NPC uses tried 2, settled 2, not settled 0", AccessCoverage.Tried("NPC uses", new Dictionary<string, int> { ["Lost"] = 2 }));
    }
}
