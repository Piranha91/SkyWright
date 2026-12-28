using System.Numerics;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A navmesh edit that cut a way, and a later scan in which the navmesh is as the earlier proof walked it: that cause is gone, and nothing more is said.</summary>
public class AccessNavmeshRestoredTests
{
    // ---- the state of one navmesh -------------------------------------------------------------------------------------------------------------------

    static readonly FormKey K = FormKey.Factory("000D01:Strip.esp"), N = FormKey.Factory("000D02:Strip.esp"), Door = FormKey.Factory("000E01:Strip.esp"), OtherDoor = FormKey.Factory("000E02:Strip.esp");
    const string Room = "000C01:Chairs.esp";
    static readonly Vec3[] Corners = [new(0, 0, 0), new(64, 0, 0), new(64, 64, 0), new(0, 64, 0)];

    /// <summary>A square of two triangles joined on its diagonal, with a link over its east side; the navmesh beside it links in over that side, and over the south side without a link back.</summary>
    static NavmeshGeometry Own() => new(K, Corners, [new(0, 1, 2, 0x02, -1, 0, 1), new(0, 2, 3, 0x400, 0, -1, -1)], Corners[0], Corners[2], [new(N, 0)], [new(Door, 1)]);
    static NavmeshGeometry Beside() => new(N, [new(64, 0, 0), new(128, 0, 0), new(64, 64, 0), new(0, -64, 0)], [new(0, 1, 2, 0x04, -1, -1, 0), new(3, 0, 1, 0x01, 1, -1, -1)], new(0, -64, 0), new(128, 64, 0), [new(K, 0), new(K, 0)], []);
    static (AccessNavmeshState? State, string? Why) Of(NavmeshGeometry own, NavmeshGeometry? beside, params string[] mismatch) =>
        AccessNavmeshState.Of(Room, beside is null ? [new(own, "Strip.esp")] : [new(beside, "Strip.esp"), new(own, "Strip.esp")], mismatch, K);
    static NavmeshGeometry With(NavmeshGeometry g, int at, Func<NavTri, NavTri> f) => g with { Triangles = [.. g.Triangles.Select((t, i) => i == at ? f(t) : t)] };

    /// <summary>Corners b, c, a, with each side's link and the bit that says which table it is in on the side it was on.</summary>
    static NavTri Turned(NavTri t) => new(t.B, t.C, t.A, t.Flags & ~7 | (t.Flags & 2) >> 1 | (t.Flags & 4) >> 1 | (t.Flags & 1) << 2, t.EdgeLink12, t.EdgeLink20, t.EdgeLink01);

    [Fact]
    public void The_same_navmesh_in_another_order_of_triangles_and_corners_has_the_same_state()
    {
        var (state, why) = Of(Own(), Beside());
        Assert.Null(why);
        Assert.Equal((K.ToString(), Room, 2, 3), (state!.Navmesh, state.Cell, state.Triangles, state.BorderLinks));
        // the first triangle turned once and twice, and the neighbour's triangle that only links in
        Assert.Equal(state, Of(With(Own(), 0, Turned), Beside()).State);
        Assert.Equal(state, Of(With(With(Own(), 0, Turned), 0, Turned), With(Beside(), 1, Turned)).State);
        // the two triangles in the other order, with every number that names them
        var own = Own();
        var other = own with { Triangles = [own.Triangles[1] with { EdgeLink01 = 1 }, own.Triangles[0] with { EdgeLink20 = 0 }], DoorTriangles = [new(Door, 0)] };
        Assert.Equal(state, Of(other, Beside() with { EdgeLinks = [new(K, 1), new(K, 1)] }).State);
    }

    [Theory]
    [InlineData("a link severed")] [InlineData("a link severed on the neighbour's side")] [InlineData("the link that only comes in severed")] [InlineData("the link that only comes in on another side")] [InlineData("a link made one-way")]
    [InlineData("corners turned and links left")] [InlineData("a flag")] [InlineData("a neighbour's flag")] [InlineData("the type of a link")] [InlineData("a door at another triangle")] [InlineData("another door")] [InlineData("no door")] [InlineData("a corner by 0.004")]
    public void One_thing_changed_is_another_state(string what)
    {
        var (own, beside) = (Own(), Beside());
        (own, beside) = what switch
        {
            "a link severed" => (With(own, 0, t => t with { EdgeLink12 = -1 }), beside),
            "a link severed on the neighbour's side" => (own, With(beside, 0, t => t with { EdgeLink20 = -1 })),
            "the link that only comes in severed" => (own, With(beside, 1, t => t with { EdgeLink01 = -1 })),
            "the link that only comes in on another side" => (own, With(beside, 1, t => t with { Flags = 0x02, EdgeLink01 = -1, EdgeLink12 = 1 })),
            "a link made one-way" => (With(own, 1, t => t with { EdgeLink01 = -1 }), beside),
            "corners turned and links left" => (With(own, 0, t => t with { A = t.B, B = t.C, C = t.A }), beside),
            "a flag" => (With(own, 0, t => t with { Flags = t.Flags | 0x40 }), beside),
            "a neighbour's flag" => (own, With(beside, 1, t => t with { Flags = t.Flags | 0x40 })),
            "the type of a link" => (own with { EdgeLinks = [new(N, 0, 3)] }, beside),
            "a door at another triangle" => (own with { DoorTriangles = [new(Door, 0)] }, beside),
            "another door" => (own with { DoorTriangles = [new(OtherDoor, 1)] }, beside),
            "no door" => (own with { DoorTriangles = [] }, beside),
            _ => (own with { Vertices = [new(0.004f, 0, 0), .. Corners[1..]] }, beside),
        };
        var (state, why) = Of(own, beside);
        Assert.Null(why);
        Assert.NotEqual(Of(Own(), Beside()).State!.Digest, state!.Digest);
    }

    [Fact]
    public void A_navmesh_that_cannot_be_compared_whole_has_no_state()
    {
        Assert.Equal("one of its links leads to a navmesh that was not read", Of(Own(), null).Why);
        Assert.Equal("one of its links leads to no triangle that was read", Of(Own() with { EdgeLinks = [new(N, 9)] }, Beside()).Why);
        Assert.Equal("one of its links leads to no triangle that was read", Of(With(Own(), 0, t => t with { EdgeLink20 = 7 }), Beside()).Why);
        Assert.Equal("the links between the navmeshes of its room could not be matched", Of(Own(), Beside(), "no edge along it").Why);
        Assert.Equal("it is flagged deleted", Of(Own() with { Deleted = true }, Beside()).Why);
        Assert.Equal("a navmesh beside it is flagged deleted", Of(Own(), Beside() with { Deleted = true }).Why);
        Assert.Equal("one of its doors belongs to no triangle that was read", Of(Own() with { DoorTriangles = [new(Door, -1)] }, Beside()).Why);
        Assert.Equal("two of its triangles have the same corners", Of(Own() with { Triangles = [.. Own().Triangles, new(2, 0, 1, 0)] }, Beside()).Why);
        Assert.Equal("its room does not hold it", AccessNavmeshState.Of(Room, [new(Beside(), "Strip.esp")], [], K).Why);
        // a triangle beside it that links into it and has a corner that is not there, and one whose link is in no table
        Assert.Equal("a triangle beside it that links into it could not be read", Of(Own(), With(Beside(), 1, t => t with { C = 99 })).Why);
        Assert.Equal("a link of a navmesh beside it leads to no place that was read", Of(Own(), With(Beside(), 1, t => t with { EdgeLink01 = 9 })).Why);
    }

    /// <summary>Two triangles of the navmesh beside it stand on the same corners with other ways on: which of them a link joins cannot be told by the corners, so there is no state, whichever way the link leads.</summary>
    [Theory]
    [InlineData(0, "outgoing")] [InlineData(1, "incoming only")]
    public void A_link_with_a_triangle_beside_it_that_has_a_twin_leaves_no_state(int twin, string link)
    {
        var beside = Beside(); var twins = beside with { Triangles = [.. beside.Triangles, beside.Triangles[twin] with { Flags = 0, EdgeLink01 = -1, EdgeLink12 = -1, EdgeLink20 = -1 }] };
        Assert.Equal((null, "a triangle beside it that it is linked with has the same corners as another"), Of(Own(), twins));
        // a twin that has nothing to do with it leaves the state as it was
        var apart = beside with { Vertices = [.. beside.Vertices, new(256, 0, 0), new(320, 0, 0), new(320, 64, 0)], Triangles = [.. beside.Triangles, new(4, 5, 6, 0), new(4, 5, 6, 0)] };
        Assert.True(Of(Own(), Beside()).State == Of(Own(), apart).State, link);
    }

    // ---- the stranded hall: chair20 stays unmeasured behind a crate whose model cannot be read ----------------------------------------------------------

    static AccessCheckFile File(AccessCheckResult npc) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc) };
    static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run, so its uses are not in this view." };
    static string JoinOf(AccessCheckResult r) => AccessJoinFile.Write(AccessJoinStep.Make(File(r), NoPlayer, [], AccessWordsTests.Names));

    static AccessRecheckSaved Recheck(string join, string later, IReadOnlyList<string>? fix = null)
    {
        var r = AccessJoinStep.Recheck(join, File(Npcs().Build()) with { ResultText = later }, NoPlayer, names: AccessWordsTests.Names, fixPlugins: fix);
        Assert.Null(r.Refusal); Assert.Null(r.Saved!.Recheck.Refusal);
        return r.Saved;
    }

    /// <summary>The hall with the strip cut out, then with a plugin after it that holds the hall's navmesh in this shape (the master's where none is given) and the crate. The plugin is whole before the first scan: the fixture writes the folder once.</summary>
    static (string Join, string Later, string Chair20, string Fix, string Own) InHall(Func<Scene, NavShape>? shape = null, Func<AccessCheckResult, AccessCheckResult>? earlier = null)
    {
        var (s, hall, chairs, strip) = StrandedHall.Build(); using var _s = s;
        var fix = s.F.Plugin("Fix", s.F.Master, strip);
        fix.Navmesh(hall, shape?.Invoke(s) ?? s.HallNavWithDoor());
        fix.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-48, -8, 0), new Vector3(48, 8, 128))), new Vector3(1664, 296, 0));
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip])); before = earlier?.Invoke(before) ?? before;
        var later = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip, fix], baseResult: before) with { FixPlugins = [fix.FileName] });
        return (JoinOf(before), AccessJson.Write(later), chairs[19].Key.ToString(), fix.FileName, AccessJson.Write(before));
    }

    static readonly Lazy<(string Join, string Later, string Chair20, string Fix, string Own)> Restored = new(() => InHall());

    static (WarningRecheck Warning, RowStatus Chair20, AccessRecheckResult All) Case24(string join, string later)
    {
        var r = Recheck(join, later, [Restored.Value.Fix]).Recheck;
        return (Assert.Single(r.Warnings), Assert.Single(r.Rows, x => x.Key.Contains(Restored.Value.Chair20, StringComparison.OrdinalIgnoreCase)).Value, r);
    }

    static (bool, int, int, int) Counts(WarningRecheck w) => (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured);

    [Fact]
    public void The_cut_is_shown_put_back_and_chair20_is_still_not_measured_with_its_own_reason()
    {
        var (w, chair, all) = Case24(Restored.Value.Join, Restored.Value.Later);
        Assert.Equal((true, 19, 0, 1), Counts(w));
        Assert.Equal((CauseStatus.Cleared, UseStatus.NotMeasured, AccessStep.OnTheWay, "The walkable surface and connections match those before the edit."), (chair.Cause, chair.Use, chair.LastFailingStep, chair.CauseWhy));
        Assert.False(string.IsNullOrWhiteSpace(chair.UseWhy));
        Assert.Equal(chair.Navmesh!.Earlier, chair.Navmesh.Later);
        var line = Assert.Single(all.Members, m => m.State == AccessMemberState.NotMeasured).Words;
        Assert.StartsWith("The later scan did not settle whether ", line, StringComparison.Ordinal);
        Assert.EndsWith(" The walkable surface and connections match those before the edit.", line, StringComparison.Ordinal);
        Assert.Null(AccessJoinCheck.OwnDisagreement(all));
    }

    /// <summary>The later plugin's navmesh is not the one from before: nothing is called put back, though 19 chairs work again.</summary>
    [Theory]
    [InlineData("a link severed")] [InlineData("a link made one-way")] [InlineData("a door at another triangle")]
    public void Another_navmesh_than_the_one_before_is_not_put_back(string what)
    {
        var (join, later, chair20, fix, _) = InHall(s => what switch
        {
            "a link severed" => Cut(s.HallNavWithDoor(), both: true),
            "a link made one-way" => Cut(s.HallNavWithDoor(), both: false),
            _ => MovedDoor(s),
        });
        var r = Recheck(join, later, [fix]).Recheck; var chair = Assert.Single(r.Rows, x => x.Key.Contains(chair20, StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal((false, 19, 0, 1), Counts(Assert.Single(r.Warnings)));
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured), (chair.Cause, chair.Use));
        Assert.Null(chair.Navmesh);
        Assert.Contains("The walkable surface and connections do not match those before the edit, which does not show whether the change still blocks the way.", chair.CauseWhy);

        // the side between the two triangles of the first square, in a corner that no chair's way needs
        static NavShape Cut(NavShape n, bool both) { n.OneWay.Add((0, 1)); if (both) n.OneWay.Add((1, 0)); return n; }
        static NavShape MovedDoor(Scene s) { var n = s.HallNavWithDoor(); n.DoorTriangles.Clear(); return n.DoorAt(new Vector2(32, 320), s.HallDoor!.Key); }
    }

    static string Edited(string text, Action<JsonObject> edit) { var n = JsonNode.Parse(text)!.AsObject(); edit(n); return n.ToJsonString(); }
    static IEnumerable<JsonObject> Rows(JsonObject join) => join["join"]!["rows"]!.AsArray().Select(r => r!.AsObject());
    static IEnumerable<JsonObject> Answers(JsonObject later) => later["baseAnswers"]!.AsArray().Select(r => r!["status"]!.AsObject());
    const string AnotherDigest = "00000000000000000000000000000000000000000000000000000000000000ff";

    /// <summary>The evidence is held against what the earlier join kept in the row itself.</summary>
    [Theory]
    [InlineData("the later state altered")] [InlineData("the earlier state altered in the later result")] [InlineData("both altered alike")] [InlineData("the evidence taken out")] [InlineData("the earlier join's state altered")] [InlineData("the earlier join's row without its state")]
    public void A_state_altered_in_either_file_clears_nothing(string how)
    {
        int n = 0;
        string later = Edited(Restored.Value.Later, o =>
        {
            foreach (var m in Answers(o).Where(a => a["navmesh"] is not null))
            {
                n++;
                if (how is "the later state altered" or "both altered alike") m["navmesh"]!["later"]!["digest"] = AnotherDigest;
                if (how is "the earlier state altered in the later result" or "both altered alike") m["navmesh"]!["earlier"]!["digest"] = AnotherDigest;
                if (how == "the evidence taken out") m.Remove("navmesh");
            }
        });
        string join = Edited(Restored.Value.Join, o =>
        {
            foreach (var row in Rows(o).Where(r => ((string)r["identity"]!).Contains(Restored.Value.Chair20, StringComparison.OrdinalIgnoreCase)))
                if (how == "the earlier join's state altered") row["navmeshesBefore"]![0]!["state"]!["digest"] = AnotherDigest;
                else if (how == "the earlier join's row without its state") Assert.True(row.Remove("navmeshesBefore"));   // the other 19 rows keep the same state, and it is not theirs to lend
        });
        var (w, chair, _) = Case24(join, later);
        Assert.Equal(1, n);
        Assert.Equal((false, 19, 0, 1), Counts(w));
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, AccessNavmeshProof.NotTheEarlier), (chair.Cause, chair.Use, chair.CauseWhy));
    }

    /// <summary>A scan whose earlier result kept no state says so and clears nothing. That is what a file of this format written before the state was kept holds, so reading one on gives no credit and the format stays as it was.</summary>
    [Fact]
    public void An_earlier_result_without_the_state_earns_nothing_and_its_file_is_read_as_it_was()
    {
        Assert.Equal(4, AccessJoinFile.SchemaVersion);
        var (join, later, chair20, fix, _) = InHall(earlier: r => r with { Uses = [.. r.Uses.Select(u => u with { Repairs = [.. u.Repairs.Select(x => x with { NavmeshesBefore = null })] })] });
        join = Edited(join, o => { foreach (var r in Rows(o)) r.Remove("navmeshesBefore"); });
        Assert.DoesNotContain("navmeshesBefore", join, StringComparison.Ordinal);
        var r = Recheck(join, later, [fix]).Recheck; var chair = Assert.Single(r.Rows, x => x.Key.Contains(chair20, StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal((false, 19, 0, 1), Counts(Assert.Single(r.Warnings)));
        Assert.Equal(CauseStatus.NotMeasured, chair.Cause);
        Assert.Contains("The earlier scan did not keep the navmesh as it was before the edit, so nothing shows whether it was put back.", chair.CauseWhy);
    }

    /// <summary>The states of one row lost from a joined file, all of them, though the check's own result beside it has them: the file is not the one that result gives.</summary>
    [Fact]
    public void A_joined_file_that_lost_a_rows_states_does_not_agree_with_the_checks_own_result()
    {
        var own = Restored.Value.Own; var npc = File(Npcs().Build()) with { ResultText = own };
        var remade = AccessJoinStep.Make(npc, NoPlayer, [], AccessWordsTests.Names);
        string? Said(string join) => AccessJoinCheck.Disagreement(join, remade, new Dictionary<AccessCheckKind, string?> { [npc.Kind] = own }, AccessWordsTests.Names, AccessWriter.Same);
        string lost = Edited(Restored.Value.Join, o => Assert.True(Rows(o).First().Remove("navmeshesBefore")));
        Assert.Equal((null, "the joined file, join, rows 1 lacks the property navmeshesBefore"), (Said(Restored.Value.Join), Said(lost)));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_saved_answer_that_calls_a_navmesh_put_back_without_its_evidence_is_refused_when_opened_alone(bool altered)
    {
        string whole = AccessJoinFile.WriteRecheck(Recheck(Restored.Value.Join, Restored.Value.Later, [Restored.Value.Fix]));
        int n = 0;
        string less = Edited(whole, o =>
        {
            foreach (var row in o["recheck"]!["rows"]!.AsObject().Select(r => r.Value!.AsObject()).Where(r => r["navmesh"] is not null)) { n++; if (altered) row["navmesh"]!["later"]!["digest"] = AnotherDigest; else row.Remove("navmesh"); }
        });
        Assert.Equal(1, n);
        Assert.Null(AccessJoinCheck.OwnDisagreement(AccessJoinFile.ReadRecheck(whole)!.Recheck));
        Assert.StartsWith("the recheck calls a navmesh put back for the interaction ", AccessJoinCheck.OwnDisagreement(AccessJoinFile.ReadRecheck(less)!.Recheck), StringComparison.Ordinal);
    }

    /// <summary>Chairs 07 and 08 were proved to need the strip and the cupboard undone together. The strip is put back and the cupboard stands: the strip's own cause is gone for them, and the warning over both is not cleared.</summary>
    [Fact]
    public void With_the_cupboard_still_there_putting_the_navmesh_back_does_not_clear_the_warning_over_both()
    {
        var (s, hall, _, strip, cupboard, _) = AccessCase2CupboardTests.Build(); using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        var before = s.Run(Cal.Test, [s.F.Master, strip, cupboard]);
        var later = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip, cupboard, fix], baseResult: before.Npc) with { FixPlugins = [fix.FileName] });
        var rec = AccessRecheck.Of(before.Join, later, null, fixPlugins: [fix.FileName]);
        Assert.Equal([(false, 0, 0, 2), (true, 18, 0, 0)], rec.Warnings.Select(Counts).Order());
        var two = rec.Rows.Where(r => r.Value.Use == UseStatus.NotMeasured).Select(r => r.Value).ToList();
        // each of the two chairs' rows by what it says, whichever changes the warning gave rows
        Assert.All(two, r => Assert.Equal(r.Navmesh is not null, r.Cause == CauseStatus.Cleared));
        Assert.Contains(two, r => r.Units?.Any(u => u.State == AccessUnitState.PutBack) == true || r.Navmesh is not null);
    }

    // ---- hand-built: a navmesh edit proved only together with a crate, which alone was likely, so that only the crate has a row --------------------------

    static readonly RepairUnit Edit = Nav("000D01"), Crate = Ref("000B02", "BoxA.esp"), Barrel = Ref("000B03", "BoxB.esp");
    static readonly AccessUse Chair = Npc("000A01");
    static AccessNavmeshState State(string digest = "aa") => new(K.ToString(), Room, digest, 2, 0);

    static AccessCheckResult Kept(AccessCheckResult r, Func<AccessRepair, AccessNavmeshState?> state) =>
        r with { Uses = [.. r.Uses.Select(u => u with { Repairs = [.. u.Repairs.Select(x => state(x) is { } s ? x with { NavmeshesBefore = [s] } : x)] })] };

    static (WarningRecheck Warning, AccessRecheckResult All) Pair(AccessNavmeshState? kept, AccessNavmeshMatch? match, bool crateGone = true)
    {
        var before = Kept(Npcs().Lost(Chair, R(Edit, Crate), new Rep([Crate], Likely: true)).Build(), r => r.Strength == RepairStrength.Proved ? kept : null);
        string join = JoinOf(before);
        var row = Assert.Single(AccessJoinFile.Read(join).Saved!.Join.Rows); Assert.Equal(Crate.Cause, row.Cause);
        var status = new RowStatus(crateGone ? CauseStatus.Cleared : CauseStatus.NotMeasured, UseStatus.NotMeasured, "The way was not settled.")
        {
            CauseWhy = crateGone ? AccessRecheck.Absent : null, LastFailingStep = row.Outcome.Step,
            Units = [new(Crate.Identity, crateGone ? AccessUnitState.Deleted : AccessUnitState.There), new(Edit.Identity, AccessUnitState.PutBack) { Navmesh = match }],
        };
        var r = Recheck(join, AccessJson.Write(Npcs().NotAssessedAt(Chair, AccessStep.OnTheWay).Build([row with { Status = status }]))).Recheck;
        return (Assert.Single(r.Warnings), r);
    }

    [Fact]
    public void A_navmesh_proved_only_with_a_crate_is_put_back_by_its_own_evidence_and_clears_with_the_crate_gone()
    {
        var (w, all) = Pair(State(), new(State(), State()));
        Assert.Equal((true, 0, 0, 1), Counts(w));
        Assert.Null(AccessJoinCheck.OwnDisagreement(all));
        // with the crate still there it is not cleared, and each is said by itself
        var (open, _) = Pair(State(), new(State(), State()), crateGone: false);
        Assert.Equal((false, 0, 0, 1), Counts(open));
        Assert.StartsWith("Narrow Halls' navmesh edit is put back: the walkable surface and connections match those before the edit. ", open.Words, StringComparison.Ordinal);
        Assert.Contains("Crate added by BoxA.esp is still there", open.Words, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("both altered alike")] [InlineData("no evidence")] [InlineData("none kept")] [InlineData("another navmesh's state")]
    public void A_navmesh_of_a_pair_without_its_evidence_clears_nothing(string how)
    {
        var another = State() with { Navmesh = N.ToString() };
        var (w, _) = how switch
        {
            "both altered alike" => Pair(State(), new(State("bb"), State("bb"))), "no evidence" => Pair(State(), null), "none kept" => Pair(null, new(State(), State())),
            _ => Pair(another, new(another, another)),
        };
        Assert.Equal((false, 0, 0, 1), Counts(w));
        Assert.Contains("The later result calls the navmesh put back, and its evidence does not match the earlier scan, so that is not taken.", w.Words, StringComparison.Ordinal);
    }

    /// <summary>A use that two repairs open, each with the navmesh edit: the state of one is missing, or they are two.</summary>
    [Theory]
    [InlineData("aa", "aa", null)] [InlineData("aa", null, AccessNavmeshProof.NotKept)] [InlineData(null, "aa", AccessNavmeshProof.NotKept)] [InlineData("aa", "bb", AccessNavmeshProof.TwoKept)]
    public void Every_proved_repair_with_the_edit_keeps_one_and_the_same_state(string? withCrate, string? withBarrel, string? why)
    {
        var before = Kept(Npcs().Lost(Chair, R(Edit, Crate), R(Edit, Barrel)).Build(), r => (r.Units.Any(u => u.Identity == Crate.Identity) ? withCrate : withBarrel) is { } d ? State(d) : null);
        var join = AccessJoinFile.Read(JoinOf(before)).Saved!.Join;
        var row = Assert.Single(join.Rows, r => r.Cause == Edit.Cause);
        Assert.Equal((why is null ? State() : null, why), AccessNavmeshProof.Kept(join.Warnings, row, Edit.Identity));
        // another navmesh's edit has no proof in this row
        Assert.Equal((null, AccessNavmeshProof.NotProved), AccessNavmeshProof.Kept(join.Warnings, row, Nav("000D02").Identity));
    }
}
