using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Uses whose walk ends where no step of the check had a reason to give: a named NPC stopped in a room before the target's, and a load door nobody starts away from. Each keeps the reason that was
/// measured, and a walk from another room says the last room the NPC gets to.</summary>
public class AccessWalkEndsTests
{
    /// <summary>The guest starts in the cellar and its package names the hall's chair; a mod's two blocks before the cellar's door leave an opening of <paramref name="opening"/> units (null: no blocks).</summary>
    static (Scene S, AccessUseResult Use, FixtureRoom Cellar, FixtureRef Guest) Cellar(string prefix, float? opening)
    {
        var s = new Scene(prefix); var m = s.F.Master;
        var hall = s.BuildHall(); var cellar = s.L(s.F.Room("Cellar"));
        m.Floor(cellar, 0, 0, 512, 512);
        var (_, door) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), door.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(cellar, npc, new Vector3(256, 400, 0)), "guest");
        var mod = s.F.Plugin("Block");
        if (opening is { } gap)
            foreach (int side in new[] { -1, 1 })
                s.L(mod.Solid(cellar, new Vector3(256 + side * (gap / 2 + 150), 200, 0), new Vector3(300, 16, 256)), side < 0 ? "left" : "right");
        else s.L(mod.Solid(cellar, new Vector3(40, 480, 0), new Vector3(16, 16, 16)), "crate");
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.ActorOrClass == guest.Key.ToString());
        return (s, u, cellar, guest);
    }

    static string Said(AccessOutcome o) => $"{o.Kind} at {o.Step}{(o.Reason is { } r ? " " + r.Code : "")}";

    /// <summary>The control and the premises: open without the blocks; out of reach with no opening between them.</summary>
    [Fact]
    public void A_named_npc_from_another_room_gets_there_without_the_blocks_and_not_past_closed_ones()
    {
        var (s, open, _, _) = Cellar("Wea", null); using (s) Assert.Equal("Accessible at Completion", Said(open.Outcome));
        var (t, shut, _, _) = Cellar("Web", 0); using (t) Assert.Equal("Lost at Start", Said(shut.Outcome with { Reason = null }));
    }

    [Fact]
    public void A_named_npc_stopped_in_an_earlier_room_keeps_its_reason_and_says_how_far_it_gets()
    {
        // 40 units: the narrower body gets through and the wider one does not
        var (s, u, cellar, guest) = Cellar("Wec", 40); using var _ = s;
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start), (u.Outcome.Kind, u.Outcome.Step));
        var why = u.Outcome.Reason!;
        Assert.NotEqual("NotImplemented", why.Code.ToString());
        Assert.Matches(System.Text.RegularExpressions.Regex.Escape(guest.Key.ToString()) + @"\)? gets as far as ", why.Sentence);
        Assert.Equal(why.Sentence, NotAssessedReason.FromSaved(why.Code.ToString(), why.Parts).Sentence);
        Assert.Null(AccessWording.Problem(why.Words));
    }

    /// <summary>The room a named NPC gets to and the door named are those of the walk that does get there. Two doors lead from the cellar into the store, one into a part with no way on; or the way leads out of the store and into its
    /// other part through the attic, where the blocks are. Neither the order of the doors nor the first time a room is come into decides it ("the dead end last" is the control: it was named rightly before).</summary>
    [Theory]
    [InlineData("the dead end first")] [InlineData("the dead end last")] [InlineData("the store twice")]
    public void The_door_named_is_on_the_way_that_gets_there(string how)
    {
        using var s = new Scene("Weh" + how.Length + how[^1]); var m = s.F.Master; var hall = s.BuildHall(); var mod = s.F.Plugin("Block");
        FixtureRoom Room(string name) { var r = s.L(s.F.Room(name)); m.Floor(r, 0, 0, 512, 512); return r; }
        var cellar = Room("Cellar"); var store = Room("Store"); var attic = Room("Attic"); var into = new Dictionary<FixtureRoom, List<(Vector2 At, FixtureRef Door)>> { [cellar] = [], [store] = [], [attic] = [] };
        float north = Scene.FacingYaw(new Vector2(0, 1)), south = Scene.FacingYaw(new Vector2(0, -1));
        // a door on the south side of one room and on the north side of another: the walk goes in at the south and comes out at the north
        FixtureRef Join(FixtureRoom a, float ax, FixtureRoom b, float bx)
        {
            var (here, there) = m.LoadDoors(a, new Vector3(ax, 8, 0), north, new Vector3(ax, 64, 0), b, new Vector3(bx, 504, 0), south, new Vector3(bx, 448, 0));
            into[a].Add((new Vector2(ax, 32), here)); into[b].Add((new Vector2(bx, 480), there)); return here;
        }
        // the store's west part (under 256) has no way on to the hall; its east part has
        m.Wall(store, new Vector2(256, 0), new Vector2(256, 512));
        FixtureRef named;
        if (how == "the store twice")
        {
            Join(cellar, 256, store, 96); Join(store, 96, attic, 256); named = Join(attic, 256, store, 416);
        }
        else
        {
            FixtureRef Dead() => Join(cellar, 160, store, 96); if (how == "the dead end first") Dead(); named = Join(cellar, 352, store, 416); if (how == "the dead end last") Dead();
        }
        var (_, exit) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), store, new Vector3(416, 8, 0), north, new Vector3(416, 64, 0)); into[store].Add((new Vector2(416, 32), exit));
        foreach (var (r, doors) in into) m.Navmesh(r, doors.Aggregate(NavShape.Grid(0, 0, 512, 512, 0, 64), (n, d) => n.DoorAt(d.At, d.Door.Key)));
        var blocked = how == "the store twice" ? attic : cellar;
        foreach (int side in new[] { -1, 1 }) mod.Solid(blocked, new Vector3(256 + side * 170, 200, 0), new Vector3(300, 16, 256));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair); var (npc, _) = s.F.Npc("Guest", chair); var guest = m.Actor(cellar, npc, new Vector3(256, 400, 0));
        var u = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.ActorOrClass == guest.Key.ToString());
        Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind); string reached = u.Outcome.Reason!.Parts.GetValueOrDefault("reached") ?? "nothing";
        Assert.EndsWith($" goes on through {s.Name(named)}.", reached, StringComparison.Ordinal); Assert.Contains(blocked.EditorId, reached, StringComparison.Ordinal);
    }

    /// <summary>The step a version lacks is an internal state. It is in no field of the use: not its outcome, not a comparison with an earlier setup, not the counts of the report's page.</summary>
    [Theory]
    [InlineData("stopped in an earlier room", "outcome")] [InlineData("stopped in an earlier room", "comparisons")] [InlineData("stopped in an earlier room", "report counts")]
    [InlineData("nobody at the door", "outcome")] [InlineData("nobody at the door", "comparisons")] [InlineData("nobody at the door", "report counts")]
    public void No_field_of_a_use_carries_the_internal_state(string how, string field)
    {
        Scene s; AccessUseResult u;
        if (how == "nobody at the door") (s, u) = Lift("Wee" + field[0]); else (s, u, _, _) = Cellar("Wef" + field[0], 40);
        using var _s = s; Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
        IReadOnlyList<NotAssessedReason> said = field switch
        {
            "outcome" => [u.Outcome.Reason!, .. u.Outcome.AlsoWithheldBy.Select(x => x.Reason)],
            "comparisons" => [.. u.Comparisons.Select(c => c.Open).OfType<NotAssessedReason>()],
            _ => [],
        };
        if (field == "report counts") { var codes = AccessReasons.Counts([u]).Select(c => c.Code).ToList(); Assert.NotEmpty(codes); Assert.DoesNotContain(NotAssessedCode.NotImplemented, codes); return; }
        Assert.NotEmpty(said); Assert.All(said, r => { Assert.True(NotAssessedReason.IsVisible(r.Code), r.Sentence); Assert.DoesNotContain("This version of SkyWright", r.Sentence, StringComparison.Ordinal); });
    }

    /// <summary>A result saved before these reasons existed is read again: it says which question that scan could not answer, in every field, and never names a step of the program.</summary>
    [Theory]
    [InlineData("outcome")] [InlineData("beside the first reason")] [InlineData("comparisons")] [InlineData("a named NPC's walk")] [InlineData("headline")] [InlineData("report")]
    public void An_earlier_saved_internal_state_reads_as_a_use_that_was_not_settled(string field)
    {
        var (s, now, _, _) = Cellar("Weg" + field.Length, 40); using var _s = s;
        var stub = NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names what stops a named actor's strict walk before the target's room"));
        bool open = field is "headline" or "report" or "a named NPC's walk"; var c = Assert.Single(now.Comparisons.Take(1));
        var old = now with
        {
            Outcome = open ? new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion) : new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, stub) { AlsoWithheldBy = [new AccessWithheld(AccessStep.OnTheWay, stub)] },
            Comparisons = [c with { Verdict = AccessComparisonVerdict.Open, Open = stub }],
            NamedElsewhere = [new AccessNamedElsewhere("001:A.esp", "Owner", now.Use.Action, now.Use.Target, "Cellar", true, null, AccessOutcomeKind.NotAssessed, stub)],
        };
        string saved = AccessJson.Write(old); Assert.Contains("NotImplemented", saved, StringComparison.Ordinal); var read = AccessJson.Read<AccessUseResult>(saved);
        string said = field switch
        {
            "outcome" => read.Outcome.Reason!.Sentence, "beside the first reason" => read.Outcome.AlsoWithheldBy[0].Reason.Sentence, "comparisons" => read.Comparisons[0].Open!.Sentence,
            "a named NPC's walk" => read.NamedElsewhere[0].Why!.Sentence, "headline" => read.Headline!, _ => AccessStanding.Page([read]),
        };
        Assert.DoesNotContain("This version of SkyWright", said, StringComparison.Ordinal);
        Assert.Contains("The earlier scan recorded that it could not answer what stops the NPC's walk before the room the target is in. It saved no measured cause, so it cannot show whether this use was lost.", said, StringComparison.Ordinal);
    }

    /// <summary>The counts of an earlier whole result are read under the codes its uses are read with: none stays under the internal state, and none is dropped or counted twice.</summary>
    [Fact]
    public void An_earlier_results_counts_agree_with_its_uses_when_read()
    {
        var (s, now, _, _) = Cellar("Wei", 40); using var _s = s;
        AccessUseResult Old(NotAssessedReason why) => now with { Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), Comparisons = [], NamedElsewhere = [] };
        var internalState = NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that judges a load door no NPC starts away from"));
        var before = NotAssessedReason.Of(NotAssessedCode.EarlierScanWithoutValues, ("recorded", "a gap"), ("missing", "width"), ("question", "how wide it was"));
        IReadOnlyList<AccessUseResult> uses = [Old(internalState), Old(internalState), Old(before), Old(NotAssessedReason.Of(NotAssessedCode.OutdoorTarget, ("target", "Chair"), ("place", "Outside")))];
        Dictionary<NotAssessedCode, int> Count(IEnumerable<AccessUseResult> of) => of.GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count());
        var old = new AccessCheckResult(AccessCheckKind.NpcAccess, true, null, uses, [new AccessCoverage("NPC uses", 0, Count(uses), new Dictionary<string, int>())], []);
        string saved = AccessJson.Write(old); Assert.Contains("\"NotImplemented\": 2", saved, StringComparison.Ordinal);
        var read = AccessJson.Read<AccessCheckResult>(saved); var counts = Assert.Single(read.Coverage).NotAssessed;
        Assert.DoesNotContain(NotAssessedCode.NotImplemented, counts.Keys);
        Assert.Equal(Count(read.Uses).OrderBy(p => p.Key), counts.OrderBy(p => p.Key));
        Assert.Equal(4, counts.Values.Sum());
    }

    /// <summary>The reasons of a real run saved before some values were kept (rows of 11C34A and of the inn's narrow start): a wall of width 0 and a narrow start without its measured width are read as an earlier scan without values, a wall with
    /// a width and an NPC off the walking ground keep their reasons. The result's counts are exactly those of its uses as read; a line that does not account for every use is left as saved.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void An_earlier_runs_counts_are_those_of_its_uses_as_they_are_read(bool whole)
    {
        var (s, now, _, _) = Cellar("Wej", 40); using var _s = s; const string Chair = "CommonChair01 (1BE77D:COTN - Falkreath.esp)";
        System.Text.Json.Nodes.JsonNode Row(string code, params (string Name, string Value)[] parts)
        {
            var row = System.Text.Json.Nodes.JsonNode.Parse(AccessJson.Write(now with { Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay), Comparisons = [], NamedElsewhere = [] }))!;
            var held = new System.Text.Json.Nodes.JsonObject(); foreach (var (name, value) in parts) held[name] = value;
            row["outcome"]!["reason"] = new System.Text.Json.Nodes.JsonObject { ["code"] = code, ["parts"] = held }; return row;
        }
        System.Text.Json.Nodes.JsonNode Wall(string width) => Row("NpcWallUnmeasured", ("mod", "COTN - Falkreath.esp"), ("object", "CommonTable02 (1BE774:COTN - Falkreath.esp)"), ("target", Chair), ("width", width));
        System.Text.Json.Nodes.JsonNode[] rows = [Wall("541"), Wall("0"), Wall("0"), Row("NpcStartOnNarrowNavmesh", ("actor", "an NPC coming through FarmhouseLDoor01 (039C5E:Skyrim.esm)"), ("start", "XTestGrantInt"), ("target", Chair), ("width", "518")),
                         Row("NpcStartOffWalkingGround", ("actor", "ThadgeirRef (04E5EA:Skyrim.esm)"), ("start", "FalkreathDengeirsHall"), ("target", Chair))];
        var empty = new AccessCheckResult(AccessCheckKind.NpcAccess, true, null, [], [new AccessCoverage("NPC uses", whole ? 0 : 1, new Dictionary<NotAssessedCode, int> { [NotAssessedCode.NpcWallUnmeasured] = 3, [NotAssessedCode.NpcStartOnNarrowNavmesh] = 1, [NotAssessedCode.NpcStartOffWalkingGround] = 1 }, new Dictionary<string, int>())], []);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(AccessJson.Write(empty))!; saved["uses"] = new System.Text.Json.Nodes.JsonArray(rows);
        var read = AccessJson.Read<AccessCheckResult>(saved.ToJsonString());
        string Said(IEnumerable<KeyValuePair<NotAssessedCode, int>> of) => string.Join(", ", of.OrderBy(p => p.Key.ToString(), StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"));
        string uses = Said(read.Uses.GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count())), counts = Said(Assert.Single(read.Coverage).NotAssessed);
        Assert.Equal("EarlierScanWithoutValues 3, NpcStartOffWalkingGround 1, NpcWallUnmeasured 1", uses);
        Assert.Equal(whole ? uses : "NpcStartOffWalkingGround 1, NpcStartOnNarrowNavmesh 1, NpcWallUnmeasured 3", counts);
    }

    /// <summary>What an earlier scan saved with the internal state is the question it could not answer. It is said where it is known, and is never given as a measured cause; where it is not known, the reading says that no reason was saved.</summary>
    [Theory]
    [InlineData("that judges a load door no NPC starts away from", "The earlier scan recorded that it could not answer whether a load door is within reach when no NPC starts away from it. It saved no measured cause, so it cannot show whether this use was lost.")]
    [InlineData("that names what narrows an NPC's way where only the strict pass is stopped", "The earlier scan recorded that it could not answer what leaves too little room on the NPC's way. It saved no measured cause, so it cannot show whether this use was lost.")]
    [InlineData("that no version has saved", "The earlier scan recorded that it did not settle this use. It saved no reason for that, so it cannot show what on the way was open.")]
    [InlineData(null, "The earlier scan recorded that it did not settle this use. It saved no reason for that, so it cannot show what on the way was open.")]
    public void An_earlier_internal_state_says_the_question_where_it_is_known(string? part, string said)
    {
        var parts = new Dictionary<string, string>(); if (part is not null) parts["part"] = part;
        Assert.Equal(said, NotAssessedReason.FromSaved("NotImplemented", parts).Sentence);
    }

    /// <summary>A load door to a place no plugin holds, in a room with nobody in it and no way into it: nobody is there to go through it.</summary>
    [Fact]
    public void A_load_door_in_a_room_nobody_is_in_says_that_nobody_is()
    {
        var (s, u) = Lift("Wed"); using var _ = s; Assert.Equal("NotAssessed at Start NpcNoStart", Said(u.Outcome));
    }

    static (Scene S, AccessUseResult Use) Lift(string prefix)
    {
        var s = new Scene(prefix); var m = s.F.Master;
        var room = s.BuildHall(outsideDoor: false); var door = s.L(m.LoadDoorNowhere(room, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0))), "lift door"); s.Focus(door);
        var mod = s.F.Plugin("Mod"); s.L(mod.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        return (s, NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(x => s.InFocus(x.Use.Target)));
    }
}
