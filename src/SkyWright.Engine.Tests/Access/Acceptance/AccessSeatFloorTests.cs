using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A room with two floors, one above the other: a seat is used from the floor it stands on, wherever the other floor's navmesh lies in plan.</summary>
public class AccessSeatFloorTests
{
    const float Upper = 512;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_loss_needs_readable_entry_flags_in_the_earlier_setup(bool unread)
    {
        using var s = new Scene("Prior" + unread);
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front);
        var seat = s.F.ChairWithRecordMarkers("Armchair", [new(new Vector3(0, 0, 34), 0, "Sit", "Front")],
            [unread ? marker with { Sides = (Furniture.Entry)33 } : marker]);
        var at = new Vector3(720, 256, 0);
        var target = s.L(m.Place(hall, seat, at, MathF.PI), "chair");
        s.L(m.Actor(hall, s.F.Npc("Visitor").Npc, new Vector3(176, 256, 0)), "visitor");
        var mod = s.F.Plugin("Enclose");
        s.F.OverrideChairMarkers(mod, seat, s.F.Meshes.Keys.Single(k => k.EndsWith("armchair.nif", StringComparison.Ordinal)), [marker]);
        s.L(mod.Solid(hall, at, new Vector3(370, 370, 256)), "enclosure");
        var scan = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]));
        var row = Assert.Single(scan.Uses, u => u.Use.Target == target.Key.ToString());
        Assert.Null(AccessStanding.Contradiction(scan));
        Assert.Equal(unread ? AccessOutcomeKind.NotAssessed : AccessOutcomeKind.Lost, row.Outcome.Kind);
        if (!unread) return;
        Assert.Contains("0x20", row.Outcome.Reason!.Sentence);
        Assert.Contains("setup", row.Outcome.Reason.Parts.Keys);
        Assert.Empty(row.Repairs);
        Assert.Null(AccessEarlierResult.Of(AccessJson.Write(scan)).Why);
    }

    [Theory]
    [InlineData("record", "entry field in the record", "0x20")]
    [InlineData("model", "entry field in the model", "0x40")]
    [InlineData("mask", "disabled sides in the record", "0x80")]
    public void An_unread_entry_flag_affects_only_the_chair_that_has_it(string source, string field, string bit)
    {
        using var s = new Scene("Flag" + source);
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit,
            source == "record" ? (Furniture.Entry)33 : Furniture.Entry.Front, source == "mask" ? (Furniture.Entry)128 : 0);
        var model = s.F.ChairWithRecordMarkers("Chair", [new(new Vector3(0, 0, 34), 0, "Sit", source == "model" ? "Front, 64" : "Front")], [marker]);
        var bad = s.L(m.Place(hall, model, new Vector3(672, 192, 0), MathF.PI), "odd");
        var good = s.L(m.Place(hall, s.F.Chair("Ordinary"), new Vector3(352, 320, 0), MathF.PI), "ordinary");
        s.L(m.Actor(hall, s.F.Npc("Guest", bad).Npc, new Vector3(160, 192, 0)), "guest");
        var mod = s.F.Plugin("Rug");
        mod.Solid(hall, new Vector3(928, 48, 0), new Vector3(8, 8, 16));
        var scan = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]));
        Assert.Null(AccessStanding.Contradiction(scan));
        var text = AccessJson.Write(scan);
        var earlier = AccessEarlierResult.Of(text);
        Assert.Null(earlier.Why);
        var read = Assert.IsType<AccessCheckResult>(earlier.Result);
        var clear = Assert.Single(read.Uses, u => u.Use.Target == good.Key.ToString());
        Assert.Equal(AccessOutcomeKind.Accessible, clear.Outcome.Kind);
        var rows = read.Uses.Where(u => u.Use.Target == bad.Key.ToString()).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, u =>
        {
            Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
            Assert.Equal(AccessActions.Sit, u.Use.Action);
            var reason = Assert.IsType<NotAssessedReason>(u.Outcome.Reason);
            Assert.Contains(field, reason.Established);
            Assert.Contains(bit, reason.Established);
            Assert.Contains("marker 1", reason.Established);
            Assert.Contains("approach", reason.StillOpen);
            Assert.Empty(u.Repairs);
        });
        var npc = new AccessCheckFile(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs")
        {
            ReceiptId = "npc", Program = "npcaccessprobe", ProgramSha256 = "11", ResultPath = "npc-access.json", ResultSha256 = "aa", ResultText = text
        };
        var player = new AccessCheckFile(AccessCheckKind.PlayerAccess, AccessProgramState.Absent, AccessArms.Combined, "inputs")
            { Why = "The player check left no result." };
        var joined = AccessJoinStep.Make(npc, player, []);
        var saved = Assert.IsType<AccessJoinSaved>(AccessJoinFile.Read(AccessJoinFile.Write(joined)).Saved);
        Assert.Equal(AccessProgramState.Ran, saved.Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess).State);
        Assert.Equal(2, saved.Join.NotSettled.Count(u => u.Use.Target == bad.Key.ToString()));
        Assert.Contains(saved.Join.NotSettledGroups, g => g.Words.Text.Contains(bit, StringComparison.Ordinal));
        // The input is unusual. Replacing its conclusion with a clearance is still damage.
        var wrong = rows[0] with { Outcome = clear.Outcome };
        Assert.True(AccessStanding.WrongEntry(wrong));
        var seat = rows[0].Furniture!;
        var mark = Assert.Single(seat.Markers);
        Assert.True(AccessStanding.WrongEntry(rows[0] with { Furniture = seat with { Markers = [mark with { Disabled = (AccessEntrySides)256 }] } }));
    }

    [Theory]
    [InlineData("zero", "the record explicitly lists no sides, while the model names Left")]
    [InlineData("both", "the record explicitly lists no sides and the model names none")]
    [InlineData("up", "the only entry the flags allow is Up")]
    [InlineData("off", "the record switches off the entry marker")]
    [InlineData("mask", "the record rules out every side it names (Front)")]
    [InlineData("position", "the model has no position for the entry marker in the record")]
    public void Why_the_check_has_no_side_to_walk_to(string which, string fact)
    {
        var marker = new FixtureRecordMarker(which != "off", Furniture.AnimationType.Sit,
            which switch { "zero" or "both" => 0, "up" => (Furniture.Entry)16, _ => Furniture.Entry.Front },
            which == "mask" ? Furniture.Entry.Front : 0);
        var check = AtBench("Ef" + which, marker, "Sit", which == "both" ? "" : "Left", missing: which == "position");
        var use = Assert.Single(check.Uses, u => u.Use.OriginOrPackage is not null);
        Assert.Equal(AccessOutcomeKind.NotAssessed, use.Outcome.Kind);
        var reason = Assert.IsType<NotAssessedReason>(use.Outcome.Reason);
        Assert.Equal(NotAssessedCode.SeatNamesNoEntrySide, reason.Code);
        Assert.Equal($"For {reason.Parts["target"]}, {fact}.", reason.Established);
        Assert.DoesNotContain("blocked", reason.Sentence);
        Assert.Equal(which == "up" ? AccessActions.Sit : AccessActions.Use, use.Use.Action);
    }

    [Theory]
    [InlineData("Eh", Furniture.Entry.Left, true)]
    [InlineData("Ej", Furniture.Entry.Left, true)]
    [InlineData("Ej", Furniture.Entry.Front, true)]
    [InlineData("Ej", Furniture.Entry.Left, false)]
    public void A_marker_names_an_action_without_identifying_a_bed(string prefix, Furniture.Entry side, bool lie)
    {
        var animation = lie ? Furniture.AnimationType.Lay : Furniture.AnimationType.Sit;
        var marker = new FixtureRecordMarker(true, animation, side);
        var check = AtBench(prefix, marker, lie ? "Sleep" : "Sit", side.ToString(), shortOfEntry: side == Furniture.Entry.Front);
        var earlier = AccessEarlierResult.Of(AccessJson.Write(check));
        Assert.Null(earlier.Why);
        var saved = Assert.IsType<AccessCheckResult>(earlier.Result);
        Assert.Equal(2, saved.Uses.Count);
        Assert.All(saved.Uses, use =>
        {
            Assert.Equal(lie ? AccessActions.Lay : AccessActions.Sit, use.Use.Action);
            Assert.Equal(AccessOutcomeKind.NotAssessed, use.Outcome.Kind);
            var reason = Assert.IsType<NotAssessedReason>(use.Outcome.Reason);
            Assert.Equal(side == Furniture.Entry.Left ? NotAssessedCode.EntrySideSenseUnmeasured : NotAssessedCode.EntryBandUnmeasured, reason.Code);
            Assert.Equal(check.Uses.Single(u => u.Use == use.Use).Outcome.Reason!.Sentence, reason.Sentence);
            Assert.DoesNotContain("bed", reason.Sentence, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(lie, reason.Established.Contains("lying down", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void A_saved_walk_keeps_the_marker_that_named_its_action_and_refuses_a_different_story_on_recheck()
    {
        var marker = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, 0, Furniture.Entry.Right, Field: false);
        var check = AtBench("Eg", marker, "Sleep", "Left, Right");
        var text = AccessJson.Write(check);
        var earlier = AccessEarlierResult.Of(text);
        Assert.Null(earlier.Why);
        var good = Assert.IsType<AccessCheckResult>(earlier.Result);
        var named = Assert.Single(good.Uses, u => u.Use.OriginOrPackage is not null);
        var furniture = Assert.IsType<AccessSeatRead>(named.Furniture);
        var entry = Assert.Single(furniture.Markers);
        Assert.Null(entry.Record);
        Assert.Equal(("Sleep", AccessEntrySides.Left, AccessSidesFrom.Model), (entry.ModelAnimation, entry.Allowed, entry.From));
        Assert.Equal(AccessEntrySides.Left | AccessEntrySides.Right, entry.Model);
        Assert.Equal(AccessEntrySides.Right, entry.Disabled);
        Assert.Equal(AccessActions.Lay, named.Use.Action);
        Assert.Equal(check.Uses.Single(u => u.Use == named.Use).Outcome.Reason!.Sentence, named.Outcome.Reason!.Sentence);
        var npc = new AccessCheckFile(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs")
        {
            ReceiptId = "npc", Program = "npcaccessprobe", ProgramSha256 = "11", ResultPath = "npc-access.json", ResultSha256 = "aa", ResultText = text
        };
        var player = new AccessCheckFile(AccessCheckKind.PlayerAccess, AccessProgramState.Absent, AccessArms.Combined, "inputs")
            { Why = "The player check left no result." };
        var saved = AccessJoinStep.Make(npc, player, []);
        Assert.Equal(AccessProgramState.Ran, saved.Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess).State);
        var back = Assert.IsType<AccessJoinSaved>(AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved);
        Assert.Null(AccessJoinFile.TotalsDisagreement(back));
        var row = Assert.Single(back.Join.NotSettled, u => u.Use == named.Use);
        Assert.Equal(entry, Assert.Single(row.Furniture!.Markers));
        foreach (var altered in new AccessSeatRead?[]
        {
            furniture with { Markers = [entry with { Allowed = AccessEntrySides.Right }] },
            furniture with { Markers = [entry with { Enabled = false }] },
            furniture with { Markers = [entry with { Record = AccessEntrySides.None }] },
            furniture with { Markers = [entry with { From = AccessSidesFrom.Record }] },
            furniture with { Markers = [entry with { ModelAnimation = "Sit" }] },
            furniture with { Markers = [entry with { Index = 1 }] },
            furniture with { Markers = [entry, entry] },
            furniture with { PositionCount = null },
            furniture with { RecordCount = 0 },
            furniture with { Markers = [] },
            null
        })
        {
            AccessUseResult Change(AccessUseResult u) => u.Use == named.Use ? u with { Furniture = altered } : u;
            var damaged = good with { Uses = good.Uses.Select(Change).ToList() };
            var badText = AccessJson.Write(damaged);
            Assert.NotNull(AccessStanding.Contradiction(damaged));
            var refused = AccessEarlierResult.Of(badText);
            Assert.Null(refused.Result);
            Assert.Contains("entry", refused.Why);
            var rejected = AccessJoinStep.Make(npc with { ResultText = badText }, player, []);
            Assert.Equal(AccessProgramState.Failed, rejected.Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess).State);
            var badJoin = back with { Join = back.Join with { NotSettled = back.Join.NotSettled.Select(Change).ToList() } };
            Assert.NotNull(AccessJoinFile.TotalsDisagreement(badJoin));
            Assert.Null(AccessJoinFile.Read(AccessJoinFile.Write(badJoin)).Saved);
        }
        // Omitting index zero must not silently recreate the same marker by the integer default.
        var node = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        var markers = node["uses"]!.AsArray().First(u => u?["furniture"] is not null)!["furniture"]!["markers"]!;
        Assert.True(markers[0]!.AsObject().Remove("index"));
        Assert.Null(AccessEarlierResult.Of(node.ToJsonString()).Result);
    }

    static AccessCheckResult AtBench(string prefix, FixtureRecordMarker marker, string animation, string sides, bool extra = false, bool missing = false, bool shortOfEntry = false)
    {
        using var s = new Scene(prefix);
        var m = s.F.Master;
        var room = s.L(s.F.Room("Hall"));
        m.Floor(room, 0, 0, 512, 384);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, shortOfEntry ? 128 : 384, 0, 64));
        var point = new FixtureEntry(new Vector3(0, 0, 34), 0, animation, sides);
        var model = extra ? new[] { point, point with { Offset = new Vector3(52, 0, 34), Heading = MathF.PI } } : [point];
        var key = s.F.ChairWithRecordMarkers("Bench", missing ? [] : model, [marker]);
        var bench = s.L(m.Place(room, key, new Vector3(296, 200, 0), MathF.PI), "bench");
        s.Focus(bench);
        s.L(m.Actor(room, s.F.Npc("Guest", bench).Npc, new Vector3(72, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(440, 40, 0), new Vector3(16, 16, 16)), "crate");
        return NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, rug]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_walk_and_the_named_package_take_the_action_of_the_same_model_entry(bool first)
    {
        var marker = new FixtureRecordMarker(first, Furniture.AnimationType.Sit, Furniture.Entry.Front, Field: !first);
        var check = AtBench(first ? "Ea" : "Eb", marker, "Sleep", "Left", extra: !first);
        var named = Assert.Single(check.Uses, u => u.Use.OriginOrPackage is not null);
        var room = Assert.Single(check.Uses, u => u.Use.ActorOrClass == AccessActors.NpcsInRoom);
        Assert.Equal(AccessActions.Lay, named.Use.Action);
        Assert.Equal(AccessActions.Lay, room.Use.Action);
        Assert.All(new[] { named, room }, use =>
        {
            Assert.Equal(AccessOutcomeKind.NotAssessed, use.Outcome.Kind);
            Assert.Equal(NotAssessedCode.EntrySideSenseUnmeasured, use.Outcome.Reason?.Code);
            Assert.Contains(first ? "leaves out the entry field" : "has no matching marker", use.Outcome.Reason!.Established);
        });
    }

    // In a floor made of 16-unit squares the samples fall exactly on each square's diagonal.
    // The one triangle that stores a sample need not be the triangle on the walking side of it.
    [Theory]
    [InlineData("joined", true, true)]
    [InlineData("apart", false, false)]
    [InlineData("east", true, false)]
    [InlineData("west", false, true)]
    public void A_step_can_start_or_finish_on_a_shared_edge_only_in_the_recorded_direction(string links, bool east, bool west)
    {
        using var s = new Scene("Ed" + links);
        var room = s.F.Room("Floor");
        var nav = NavShape.Grid(0, 0, 32, 16, 0, 16);
        // The left square's lower triangle 0 touches the right square's upper triangle 3.
        if (links == "apart") nav.Unlinked.Add((0, 3));
        if (links == "east") nav.OneWay.Add((0, 3));
        if (links == "west") nav.OneWay.Add((3, 0));
        s.F.Master.Navmesh(room, nav);
        var g = RealShapes.Ground(s, room);
        int At(float x) => Assert.Single(g.Near(new Vector3(x, 8, 0), 0, 0));
        int a = At(8), b = At(24);
        bool Walk(int from, int to) => g.Reach([from], AccessPass.Strict, strips: false, gaps: false).Contains(to);
        Assert.Equal(east, Walk(a, b));
        Assert.Equal(west, Walk(b, a));
        Assert.Equal(east, g.GroundToEntry(new Vector3(21, 8, 0), new Vector3(27, 8, 0), AccessPass.Strict).Contains(a));
        Assert.Equal(west, g.GroundToEntry(new Vector3(11, 8, 0), new Vector3(5, 8, 0), AccessPass.Strict).Contains(b));
    }

    // The last walk to the front of a chair should survive a change of grid phase or a turn of the room.
    // A disconnected patch can move the sample grid without supplying a route. A missing front strip
    // leaves a real distance to judge. The shipped centre trials do not supply an entry tolerance.
    [Theory]
    [InlineData("ApA", 0, 0, false)]
    [InlineData("ApB", 0, 7, true)]
    [InlineData("ApC", 0.63f, 0, true)]
    [InlineData("ApD", 1.5707964f, 5, false)]
    public void Connected_ground_reaches_the_front_between_samples(string name, float turn, int shift, bool table)
    {
        var check = ApproachRoom(name, turn, shift, table);
        Assert.All(check, u =>
        {
            Assert.Equal(AccessActions.Sit, u.Use.Action);
            Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
            Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
            Assert.NotEmpty(u.ReachedFrom);
        });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0.63f, true)]
    public void A_ground_edge_short_of_the_approach_is_an_actual_gap(float turn, bool table)
    {
        var check = ApproachRoom("ApGap", turn, 7, table, cut: true);
        Assert.All(check, u =>
        {
            Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
            var reason = Assert.IsType<NotAssessedReason>(u.Outcome.Reason);
            Assert.Equal(NotAssessedCode.EntryBandUnmeasured, reason.Code);
            Assert.True(float.Parse(reason.Parts["distance"], System.Globalization.CultureInfo.InvariantCulture) > 0);
            Assert.DoesNotContain("100", reason.StillOpen);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_start_needs_a_way_to_the_allowed_front(bool table)
    {
        using var s = new Scene(table ? "ApTwo" : "ApRaw");
        var m = s.F.Master;
        var room = s.L(s.F.Room("Hall"));
        m.Floor(room, 0, 0, 512, 384);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var near = s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, 0)), "guest");
        var far = s.L(m.Actor(room, s.F.Npc("Other", chair).Npc, new Vector3(464, 72, 0)), "other");
        var divider = s.F.Plugin("Divider");
        s.L(divider.Solid(room, new Vector3(392, 192, 0), new Vector3(10, 384, 180)), "divider");
        var uses = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, divider]), new NpcAccessOptions { Table = table })
                                 .Uses.Where(u => s.InFocus(u.Use.Target)).ToArray();
        Assert.Equal(3, uses.Length);
        var any = Assert.Single(uses, u => u.Use.ActorOrClass == AccessActors.NpcsInRoom);
        Assert.Equal(AccessStep.SweepIntoSeat, any.Outcome.Step);
        Assert.Equal(AccessOutcomeKind.Accessible, any.Outcome.Kind);
        Assert.Equal(near.Key.ToString(), Assert.Single(any.ReachedFrom).Subject);
        Assert.Equal(far.Key.ToString(), Assert.Single(any.NotReachedFrom!).Subject);
        var reached = Assert.Single(uses, u => u.Use.ActorOrClass == near.Key.ToString());
        Assert.Equal(AccessOutcomeKind.Accessible, reached.Outcome.Kind);
        Assert.Equal(near.Key.ToString(), Assert.Single(reached.ReachedFrom).Subject);
        var cut = Assert.Single(uses, u => u.Use.ActorOrClass == far.Key.ToString());
        Assert.Equal(AccessOutcomeKind.NotAssessed, cut.Outcome.Kind);
        Assert.Empty(cut.ReachedFrom);
        Assert.NotNull(cut.Outcome.Reason);
        Assert.Contains("divider", cut.Outcome.Reason.Established, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0.63f, true)]
    public void Closing_the_only_front_is_different_from_closing_the_back(float turn, bool table)
    {
        var front = ApproachRoom("ApFront", turn, 7, table, barrier: true);
        var back = ApproachRoom("ApBack", turn, 7, table, barrier: true, reverse: true);
        var open = ApproachRoom("ApOpen", turn, 7, table);
        Assert.All(front, u => Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind));
        Assert.All(back.Concat(open), u =>
        {
            Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
            Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void The_shortest_gap_names_the_same_physical_entry_in_either_marker_order(bool reverse, bool table)
    {
        using var s = new Scene(reverse ? "ApFar" : "ApNear");
        var m = s.F.Master;
        var room = s.L(s.F.Room("Hall"));
        m.Floor(room, 0, 0, 512, 384);
        // The floor ends at y=160 on the west, y=128 on the east. Both front edges are at y=175.
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 160, 0, 32, (x, y) => x > 256 && y > 128));
        FixtureEntry Point(float x) => new(new Vector3(x, 0, 34), 0, "Sit", "Front");
        var flag = new FixtureRecordMarker(true, Furniture.AnimationType.Sit, Furniture.Entry.Front);
        var model = s.F.ChairWithRecordMarkers("Bench", reverse ? [Point(-20), Point(20)] : [Point(20), Point(-20)], [flag, flag]);
        var bench = s.L(m.Place(room, model, new Vector3(256, 200, 0), MathF.PI), "bench");
        s.Focus(bench);
        s.L(m.Actor(room, s.F.Npc("Guest", bench).Npc, new Vector3(72, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(440, 40, 0), new Vector3(16, 16, 16)), "crate");
        var uses = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, rug]), new NpcAccessOptions { Table = table })
                                 .Uses.Where(u => s.InFocus(u.Use.Target)).ToArray();
        Assert.Equal(2, uses.Length);
        Assert.All(uses, u =>
        {
            Assert.Equal(AccessOutcomeKind.NotAssessed, u.Outcome.Kind);
            var reason = Assert.IsType<NotAssessedReason>(u.Outcome.Reason);
            Assert.Equal(NotAssessedCode.EntryBandUnmeasured, reason.Code);
            Assert.Equal("15", reason.Parts["distance"]);
            Assert.Equal(reverse ? "1" : "0", reason.Parts["marker"]);
            Assert.Contains(reverse ? "marker 1" : "marker 0", reason.Established, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, false)]
    public void A_sloped_floor_meets_the_front_at_the_height_of_the_entry(int shift, bool table)
    {
        var uses = ApproachRoom("ApSlope", 0, shift, table, slope: true);
        Assert.All(uses, u =>
        {
            Assert.True(u.Outcome.Kind == AccessOutcomeKind.Accessible, u.Outcome.Reason?.Sentence);
            Assert.Equal(AccessStep.SweepIntoSeat, u.Outcome.Step);
        });
    }

    static AccessUseResult[] ApproachRoom(string prefix, float turn, int shift, bool table, bool cut = false, bool barrier = false, bool reverse = false, bool slope = false)
    {
        using var s = new Scene(prefix);
        var m = s.F.Master;
        var room = s.L(s.F.Room("Hall"));
        Vector3 World(Vector3 p) => Vector3.Transform(slope ? p with { Z = p.Z + p.Y / 8 } : p, Matrix4x4.CreateRotationZ(-turn)) + new Vector3(shift, -shift, 0);
        RealShapes.Piece(s, room, "floor", [.. Flat(0).Select(t => t with { A = World(t.A), B = World(t.B), C = World(t.C) })]);
        var nav = NavShape.Grid(0, 0, 512, cut ? 128 : 384, 0, 64);
        for (int i = 0; i < nav.Triangles.Count; i++)
        {
            var (a, b, c, deleted) = nav.Triangles[i];
            nav.Triangles[i] = (World(a), World(b), World(c), deleted);
        }
        if (shift != 0) nav.AddGrid(-800, -800, -736, -736, 0);
        m.Navmesh(room, nav);
        var chair = s.L(m.Place(room, s.F.Chair(), World(new Vector3(296, 200, 0)), turn + (reverse ? 0 : MathF.PI)), "chair01");
        s.Focus(chair);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, World(new Vector3(72, 72, 0))), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, World(new Vector3(440, 40, 0)), new Vector3(16, 16, 16), turn), "crate");
        if (barrier) s.L(rug.Solid(room, World(new Vector3(296, 148, 0)), new Vector3(8, 8, 100), turn), "barrier");
        var check = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, rug]), new NpcAccessOptions { Table = table });
        var uses = check.Uses.Where(u => s.InFocus(u.Use.Target)).ToArray();
        Assert.Equal(2, uses.Length);
        Assert.Single(uses, u => u.Use.OriginOrPackage is not null);
        Assert.Single(uses, u => u.Use.ActorOrClass == AccessActors.NpcsInRoom);
        return uses;
    }

    /// <summary>The chair and the guest that goes to it. <paramref name="cut"/>: the chair's own floor has no navmesh in the 64 u squares round it, so the other floor's is nearer in plan.</summary>
    static string Use(string id, float chairAt, float guestAt, bool otherFloor, bool otherFirst, bool cut, bool table, Cal cal = Cal.Test, bool inFront = false)
    {
        using var s = new Scene("Sf" + id); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        RealShapes.Piece(s, room, "floor", [.. Flat(chairAt)]);   // the other floor is navmesh alone here: solid, it would hang over the start, which is a question of its own
        bool Near(float x, float y) => cut && x is >= 192 and < 384 && y is >= 128 and < 256;
        var nav = new NavShape();
        void Floor(float z) { if (z == chairAt) nav.AddGrid(0, 0, 512, 384, z, 64, Near); else nav.AddGrid(0, 0, 512, 384, z, 64); }
        var other = chairAt == 0 ? Upper : 0;
        if (otherFloor && otherFirst) Floor(other);
        Floor(chairAt);
        if (otherFloor && !otherFirst) Floor(other);
        m.Navmesh(room, nav);
        var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, chairAt), MathF.PI), "chair01"); s.Focus(chair);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, guestAt)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(440, 40, 0), new Vector3(16, 16, 16)), "crate");
        if (inFront) s.L(rug.Solid(room, new Vector3(296, 140, chairAt), new Vector3(8, 8, 100)), "box in front");
        var u = NpcAccessCheck.Run(s.Input(cal, [m, rug]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null);
        return $"{u.Outcome.Kind} at {u.Outcome.Step}: " + string.Join(" | ", u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).Select(r => r?.Code.ToString() ?? "no reason"));
    }

    static IEnumerable<FixtureTriangle> Flat(float z) =>
        [new(new(0, 0, z), new(512, 0, z), new(512, 384, z), AccessFixture.Static), new(new(0, 0, z), new(512, 384, z), new(0, 384, z), AccessFixture.Static)];

    public static IEnumerable<object[]> Rooms() =>
        from up in new[] { false, true } from first in new[] { false, true } from cut in new[] { false, true } from table in new[] { true, false } select new object[] { up, first, cut, table };

    /// <summary>An NPC on the chair's own floor: the answer is the one the same floor gives alone.</summary>
    [Theory, MemberData(nameof(Rooms))]
    public void Another_floor_over_or_under_a_seat_changes_nothing_for_an_NPC_on_the_seats_own_floor(bool up, bool otherFirst, bool cut, bool table)
    {
        float at = up ? Upper : 0; string id = $"{(up ? "u" : "d")}{(otherFirst ? "o" : "s")}{(cut ? "c" : "w")}{(table ? "t" : "n")}";
        string alone = Use(id + "1", at, at, false, false, cut, table);
        if (!cut) Assert.StartsWith("Accessible", alone, StringComparison.Ordinal);
        Assert.Equal(alone, Use(id + "2", at, at, true, otherFirst, cut, table));
    }

    /// <summary>The chair's own shape is asked at the chair's floor: asked at a floor over it, nothing of the chair stands there and its edge would be at the marker itself.
    /// The box stands where a body gets into the chair from its real edge, and clear of a body at the marker.</summary>
    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(false, false)]
    public void The_edge_of_a_seat_is_measured_at_its_own_floor(bool otherFirst, bool cut)
    {
        string id = $"e{(otherFirst ? "o" : "s")}{(cut ? "c" : "w")}", alone = Use(id + "1", 0, 0, false, false, cut, true, Cal.Shipped, true);
        // Without walking ground here the wall at a substitute point cannot explain a failed approach.
        Assert.Contains(cut ? "EntryBandUnmeasured" : "NpcWallUnmeasured", alone, StringComparison.Ordinal);
        Assert.Equal(alone, Use(id + "2", 0, 0, true, otherFirst, cut, true, Cal.Shipped, true));
    }

    /// <summary>An NPC on the other floor, which nothing joins to the chair's: it is never said to get to the chair.</summary>
    [Theory, MemberData(nameof(Rooms))]
    public void An_NPC_on_another_floor_is_not_said_to_get_to_the_seat(bool up, bool otherFirst, bool cut, bool table)
    {
        string said = Use($"x{(up ? "u" : "d")}{(otherFirst ? "o" : "s")}{(cut ? "c" : "w")}{(table ? "t" : "n")}", up ? Upper : 0, up ? 0 : Upper, true, otherFirst, cut, table);
        Assert.False(said.StartsWith("Accessible", StringComparison.Ordinal), said);
    }

    /// <summary>The chair's own floor has no navmesh at all, and the guest walks the other floor, 512 units over or under it, right to where the chair is seen from above: that settles nothing,
    /// neither that the guest gets there nor, once a mod walls the other floor off, that it no longer does.</summary>
    [Theory]
    [InlineData(false, true, false)] [InlineData(false, false, false)] [InlineData(true, true, false)] [InlineData(true, false, false)]
    [InlineData(false, true, true)] [InlineData(false, false, true)] [InlineData(true, true, true)] [InlineData(true, false, true)]
    public void A_seat_whose_own_floor_has_no_navmesh_is_neither_reached_nor_lost_from_another_floor(bool up, bool table, bool walled)
    {
        float at = up ? Upper : 0, other = up ? 0 : Upper;
        using var s = new Scene($"Sn{(up ? "u" : "d")}{(table ? "t" : "n")}{(walled ? "w" : "o")}"); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        foreach (var z in new[] { 0f, Upper }) RealShapes.Piece(s, room, "floor " + z, [.. Flat(z)]);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, other, 64));
        var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, at), MathF.PI), "chair01"); s.Focus(chair);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, other)), "guest");
        var mod = s.F.Plugin("Rug"); s.L(walled ? mod.Solid(room, new Vector3(160, 192, other), new Vector3(8, 384, 200)) : mod.Solid(room, new Vector3(440, 40, other), new Vector3(16, 16, 16)), "wall");
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null).Outcome;
        var reasons = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).OfType<NotAssessedReason>().ToList(); string all = $"{o.Kind} at {o.Step}: " + string.Join(" | ", reasons.Select(r => r.Sentence));
        Assert.True(o.Kind == AccessOutcomeKind.NotAssessed, all);
        Assert.True(reasons.Count(r => r.Code == NotAssessedCode.NpcUsePointOffWalkingGround
            && r.Established.EndsWith($"seen from above, the nearest navmesh is {(up ? 546 : 478)} units {(up ? "lower" : "higher")}.", StringComparison.Ordinal)) == 1, all);
    }

    /// <summary>The control: the same chair with its own floor's navmesh alone, and the guest on it.</summary>
    [Theory]
    [InlineData(false, true)] [InlineData(false, false)] [InlineData(true, true)] [InlineData(true, false)]
    public void The_same_seat_with_its_own_floors_navmesh_alone_is_reached(bool up, bool table) =>
        Assert.StartsWith("Accessible", Use($"so{(up ? "u" : "d")}{(table ? "t" : "n")}", up ? Upper : 0, up ? Upper : 0, false, false, false, table), StringComparison.Ordinal);

    /// <summary>A room with no navmesh: no height of any is said.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void In_a_room_without_navmesh_no_height_of_one_is_said(bool table)
    {
        using var s = new Scene("Se" + (table ? "t" : "n")); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        RealShapes.Piece(s, room, "floor", [.. Flat(Upper)]);
        var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, Upper), MathF.PI), "chair01"); s.Focus(chair);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, Upper)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(440, 40, Upper), new Vector3(16, 16, 16)), "crate");
        var uses = NpcAccessCheck.Run(s.Input(Cal.Test, [m, rug]), new NpcAccessOptions { Table = table }).Uses.Where(x => s.InFocus(x.Use.Target)).ToList();
        Assert.NotEmpty(uses);
        Assert.All(uses, u =>
        {
            string all = $"{u.Outcome.Kind}: " + string.Join(" | ", u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).Select(r => r?.Sentence));
            Assert.True(u.Outcome.Kind == AccessOutcomeKind.NotAssessed && !all.Contains("seen from above", StringComparison.Ordinal), all);
        });
    }

    /// <summary>A seat with two places to use it from, one at the floor's height on one side and one 256 units higher on the other, with a wall between the two sides. Only the walk to the first counts:
    /// from the other side nothing is settled, also once a mod walls the guest off there. The guest on the first one's side gets to it, and once it is walled off there the seat is not lost, since nothing settles how the other place is come to.</summary>
    [Theory]
    [InlineData(true, false, true)] [InlineData(true, false, false)] [InlineData(true, true, true)] [InlineData(true, true, false)] [InlineData(false, false, true)] [InlineData(false, false, false)] [InlineData(false, true, true)] [InlineData(false, true, false)]
    public void Of_two_places_at_a_seat_only_the_one_at_the_navmeshs_height_is_walked_to(bool realSide, bool walled, bool table)
    {
        using var s = new Scene($"Sm{(realSide ? "r" : "o")}{(walled ? "w" : "f")}{(table ? "t" : "n")}"); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        RealShapes.Piece(s, room, "floor", [.. Flat(0)]);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 384, 0, 64));
        s.L(m.Solid(room, new Vector3(134, 200, 0), new Vector3(268, 4, 200)), "west wall"); s.L(m.Solid(room, new Vector3(418, 200, 0), new Vector3(188, 4, 200)), "east wall");
        var two = s.F.Chair("Two", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front"), new FixtureEntry(new Vector3(0, 2, 290), MathF.PI, "Sit", "Front")]);
        var chair = s.L(m.Place(room, two, new Vector3(296, 200, 0), MathF.PI), "chair01"); s.Focus(chair);
        float side = 200 + FurnitureEntrySides.Front(MathF.PI).Y * (realSide ? 128 : -128);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, side, 0)), "guest");
        var mod = s.F.Plugin("Rug"); s.L(walled ? mod.Solid(room, new Vector3(160, 192, 0), new Vector3(8, 384, 200)) : mod.Solid(room, new Vector3(440, 40, 0), new Vector3(8, 8, 8)), "box");
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null).Outcome;
        string all = $"{o.Kind} at {o.Step}: " + string.Join(" | ", o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).Select(r => r?.Sentence));
        Assert.True(o.Kind == (realSide && !walled ? AccessOutcomeKind.Accessible : AccessOutcomeKind.NotAssessed), all);
        if (!realSide || walled) Assert.Contains("1 of the 2 furniture markers of ", all, StringComparison.Ordinal);
        Saved(o);
    }

    /// <summary>The height said is from the marker to the navmesh nearest to that marker, not to the navmesh at the furniture's edge.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void The_height_said_is_to_the_navmesh_nearest_the_marker_itself(bool table)
    {
        using var s = new Scene("Sh" + (table ? "t" : "n")); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
        RealShapes.Piece(s, room, "floor", [.. Flat(Upper)]);
        // under the marker a patch 40 units over the rest
        m.Navmesh(room, NavShape.Grid(280, 184, 312, 216, 40, 16).AddGrid(0, 0, 512, 384, 0, 64));
        var chair = s.L(m.Place(room, s.F.Chair(), new Vector3(296, 200, Upper), MathF.PI), "chair01"); s.Focus(chair);
        s.L(m.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(72, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(440, 40, 0), new Vector3(16, 16, 16)), "crate");
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [m, rug]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null).Outcome;
        string all = $"{o.Kind}: " + string.Join(" | ", o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).Select(r => r?.Sentence));
        Assert.Contains("at the marker's own height: seen from above, the nearest navmesh is 506 units lower.", all, StringComparison.Ordinal);
    }

    /// <summary>As DweSphereCenturionPort01 (08B587) in MarkarthWizardsQuarters02: a marker of the lying kind, clear of the object's own collision and far over the only navmesh. Nothing in the row
    /// calls the object a bed, or tells the marker's distance to the object's own edge, 0, as one to the navmesh.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_port_far_over_the_navmesh_is_no_bed_0_units_from_it(bool table)
    {
        using var s = new Scene("Sp" + (table ? "t" : "n")); var hall = s.BuildHall();
        var port = s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Port", [new FixtureEntry(new Vector3(0, -30, 400), 0, "Lay", "Front")]))[0]; s.Focus(port);
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(1000, 200, 0), new Vector3(16, 16, 16));
        var u = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
        string all = $"{u.Outcome.Kind}: " + string.Join(" | ", u.Outcome.AlsoWithheldBy.Select(w => w.Reason).Prepend(u.Outcome.Reason).Select(r => r?.Sentence));
        Assert.True(!all.Contains(" bed", StringComparison.Ordinal) && !all.Contains(" 0 units", StringComparison.Ordinal), all);
        Assert.Contains("There is no navmesh near the furniture marker of ", all, StringComparison.Ordinal);
    }

    /// <summary>The outcome written and read again says the same sentences.</summary>
    static void Saved(AccessOutcome o)
    {
        static List<string?> Said(AccessOutcome x) => x.AlsoWithheldBy.Select(w => w.Reason).Prepend(x.Reason).Select(r => r?.Sentence).ToList();
        Assert.Equal(Said(o), Said(AccessJson.Read<AccessOutcome>(AccessJson.Write(o))));
    }

    static readonly FixtureEntry Lying = new(new Vector3(0, -30, 400), 0, "Lay", "Front");

    /// <summary>Two markers, both far over the only navmesh: one sentence for both, for the marker where the navmesh is closest, and the same sentence read back from the saved result.
    /// With the second marker turned, the side an NPC comes to it from is not measured, so nothing is said of that one beyond the count.</summary>
    [Theory]
    [InlineData(false, true)] [InlineData(false, false)] [InlineData(true, true)] [InlineData(true, false)]
    public void Markers_all_far_over_the_navmesh_are_told_in_one_sentence_that_a_saved_result_keeps(bool turned, bool table)
    {
        using var s = new Scene("Sa" + (turned ? "t" : "s") + (table ? "t" : "n")); var hall = s.BuildHall();
        var two = s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Two", [new FixtureEntry(new Vector3(0, -30, 400), 0, "Sit", "Front"), new FixtureEntry(new Vector3(0, 30, 500), turned ? MathF.PI : 0, "Sit", "Front")]))[0]; s.Focus(two);
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(1000, 200, 0), new Vector3(16, 16, 16));
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        string all = $"{o.Kind}: " + string.Join(" | ", o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).Select(r => r?.Sentence));
        Assert.Contains($"There is no navmesh near {(turned ? "1" : "any")} of the 2 furniture markers of ", all, StringComparison.Ordinal);
        Assert.Contains("at one of them, seen from above, the nearest navmesh is 400 units lower.", all, StringComparison.Ordinal);
        Saved(o);
    }

    /// <summary>Navmesh in two pieces far under the marker: how those pieces lie to one another is not told as what keeps an NPC from it.</summary>
    [Fact]
    public void Pieces_of_navmesh_far_under_the_marker_are_not_told_as_the_way_to_it()
    {
        using var s = new Scene("Sc"); var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Port", [Lying]))[0]);
        var mod = s.F.Plugin("Mod"); mod.Navmesh(hall, s.HallNavWithDoor((x, y) => !(x < 512 && y < 320 || x > 512 && y > 384)));
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        var reasons = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).OfType<NotAssessedReason>().ToList(); string all = $"{o.Kind}: " + string.Join(" | ", reasons.Select(r => r.Sentence));
        Assert.True(o.Kind == AccessOutcomeKind.NotAssessed && reasons.Select(r => r.Code).SequenceEqual([NotAssessedCode.NpcUsePointOffWalkingGround]), all);
    }

    /// <summary>A height over the place an NPC starts from does not tell a way on the floor below the marker as one to the seat.</summary>
    [Fact]
    public void A_height_over_a_start_says_its_way_to_a_seat_off_the_navmesh_is_not_shown()
    {
        using var s = new Scene("Sl"); var room = s.L(s.F.Room("Room"));
        var (floor, walls, ceiling) = RealShapes.RoomTriangles(); RealShapes.Piece(s, room, "room piece", [.. floor, .. walls, .. ceiling]);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 512, RealShapes.RoomY, 0));
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(340, 200, 100), MathF.PI), "chair01"); s.Focus(chair);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest", chair).Npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug])).Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is not null).Outcome;
        var reasons = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).OfType<NotAssessedReason>().ToList(); string all = $"{o.Kind}: " + string.Join(" | ", reasons.Select(r => r.Sentence));
        Assert.Contains(NotAssessedCode.NpcUsePointOffWalkingGround, reasons.Select(r => r.Code));
        var height = reasons.FirstOrDefault(r => r.Code == NotAssessedCode.NpcHeadRoomUnmeasured); Assert.True(height is not null, all);
        Assert.True(height.Sentence.Contains("because no navmesh was found where that object stands", StringComparison.Ordinal), all);
    }

    /// <summary>A seat whose marker is turned, so that the side an NPC comes to it from is not measured, behind a wall across the whole hall. With the marker over the navmesh by no more than a step
    /// the wall closes the only way to every side of it. With the marker far over the navmesh it closes the way to a spot under it, which is not said of the seat.</summary>
    [Theory]
    [InlineData(34, true)] [InlineData(34, false)] [InlineData(400, true)] [InlineData(400, false)]
    public void What_closes_the_way_to_a_spot_far_under_a_seat_is_not_said_to_close_the_way_to_the_seat(float up, bool table)
    {
        using var s = new Scene($"Sv{up}{(table ? "t" : "n")}"); var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440, s.F.Chair("Turned", [new FixtureEntry(new Vector3(0, 30, up), MathF.PI, "Sit", "Front")]))[0]; s.Focus(chair);
        var mod = s.F.Plugin("Wall"); s.L(mod.Wall(hall, new Vector2(512, 0), new Vector2(512, Scene.HallY)), "route wall");
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        var reasons = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).OfType<NotAssessedReason>().ToList(); string all = $"{o.Kind}: " + string.Join(" | ", reasons.Select(r => r.Sentence));
        Assert.True(o.Kind == AccessOutcomeKind.NotAssessed && reasons.Any(r => r.Code == NotAssessedCode.EntrySideSenseUnmeasured), all);
        Assert.True(reasons.Any(r => r.Code == NotAssessedCode.NpcWayClosedUnmeasured) == up < 100, all);
    }

    /// <summary>A seat with two markers, the first 400 units up where no navmesh is, the second at the floor's height, closed in on that floor but for a slot 24 units wide on its left. Under it lies a cellar
    /// whose navmesh is nearer in plan and where another guest walks. The seat's sides are those on the floor it is used from: the slot is named as for the seat with the second marker alone.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void The_sides_of_a_seat_are_measured_on_the_floor_of_the_marker_that_has_navmesh(bool table)
    {
        var alone = Sides(false);
        Assert.Equal("LastStretchUnmeasured: left piece, left, 24", alone);
        Assert.Equal(alone, Sides(true));

        string Sides(bool high)
        {
            using var s = new Scene($"Sc{(high ? "h" : "o")}{(table ? "t" : "n")}"); var m = s.F.Master; var room = s.L(s.F.Room("Room"));
            RealShapes.Piece(s, room, "floor", [.. Flat(0)]);
            m.Navmesh(room, new NavShape().AddGrid(0, 0, 512, 384, -200, 64).AddGrid(0, 0, 512, 384, 0, 16, (x, y) => x is >= 256 and < 304 && y is >= 192 and < 240));
            var low = new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front");
            var chair = s.L(m.Place(room, s.F.Chair("Two", high ? [low with { Offset = new Vector3(0, -2, 400) }, low] : [low]), new Vector3(288, 224, 0), MathF.PI), "chair01"); s.Focus(chair);
            s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(72, 72, 0)), "guest"); s.L(m.Actor(room, s.F.Npc("Miner").Npc, new Vector3(72, 72, -200)), "miner");
            var mod = s.F.Plugin("Box");
            foreach (var (x, y, w, d, name) in new[] { (-8, -32, 64, 16, "front"), (-8, 32, 64, 16, "back"), (-32, 0, 16, 48, "right"), (56, 0, 16, 80, "left") })
                s.L(mod.Solid(room, new Vector3(288 + x, 224 + y, 0), new Vector3(w, d, 200)), name + " piece");
            var o = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]), new NpcAccessOptions { Table = table }).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
            var said = o.AlsoWithheldBy.Select(w => w.Reason).Prepend(o.Reason).OfType<NotAssessedReason>().Where(r => r.Code != NotAssessedCode.NpcUsePointOffWalkingGround).ToList();
            return string.Join(" | ", said.Select(r => $"{r.Code}: {s.Sub(r.Parts.GetValueOrDefault("object", "-")).Split('(')[^1].TrimEnd(')')}, {r.Parts.GetValueOrDefault("side", "-")}, {r.Parts.GetValueOrDefault("width", "-")}").DefaultIfEmpty($"{o.Kind} at {o.Step}"));
        }
    }
}
