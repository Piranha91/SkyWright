using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Known answers for the lost-edit rule's parts that have one owner here: houseCARL's delta lines read
/// (<see cref="RecordDelta"/>, lines as lab3's transcripts hold them, record checks Gate A), the field scope and equality
/// (<see cref="RecordFieldScope"/> over the shipped data/record-field-scope.json), the masters closure and the between-mods
/// clauses (<see cref="RecordClashRule"/>). The probe's end-to-end cases are recordprobe --self-test's LE1-LE23.</summary>
[Trait("tier", "unit")]
public sealed class LostEditRuleTests
{
    static readonly string[] Um = { "Skyrim.esm", "Unofficial Skyrim Special Edition Patch.esp", "Ultimate Markarth.esp", "Ultimate Markarth Expanded.esp", "JKs Skyrim.esp" };

    [Fact]
    public void A_value_line_names_the_field_both_values_and_the_other_plugin()
    {
        var d = RecordDelta.Parse("Placement.Position=-1655.3932,-431.34982,208 (Ultimate Markarth Expanded.esp -1655.5768,-429.9593,208.59436)", Um);
        Assert.Equal(new DeltaLine("Placement.Position", "-1655.3932,-431.34982,208", "Ultimate Markarth Expanded.esp", "-1655.5768,-429.9593,208.59436", DeltaKind.Value), d);
    }

    [Fact]
    public void A_field_this_side_lacks_is_own_absent()
    {
        var d = RecordDelta.Parse("LocationReference: ABSENT here (Ultimate Markarth Expanded.esp has 00085A:Ultimate Markarth.esp)", Um);
        Assert.Equal(new DeltaLine("LocationReference", null, "Ultimate Markarth Expanded.esp", "00085A:Ultimate Markarth.esp", DeltaKind.OwnAbsent), d);
    }

    [Fact]
    public void A_field_the_other_side_lacks_is_absent()
    {
        var d = RecordDelta.Parse("LocationReference=018A59:Skyrim.esm (Skyrim.esm has LocationReference ABSENT)", Um);
        Assert.Equal(new DeltaLine("LocationReference", "018A59:Skyrim.esm", "Skyrim.esm", null, DeltaKind.Absent), d);
    }

    [Fact]
    public void A_plugin_is_named_in_the_orders_spelling_whatever_its_case_on_disk()
    {
        var d = RecordDelta.Parse("Scale=2 (unofficial skyrim special edition patch.esp 1)", Um);
        Assert.Equal("Unofficial Skyrim Special Edition Patch.esp", d?.Other);
        Assert.Equal("1", d?.OtherValue);
    }

    [Fact]
    public void Lists_read_as_reordered_or_by_content_and_a_line_of_no_known_shape_is_unreadable()
    {
        Assert.Equal(DeltaKind.Order, RecordDelta.Parse("Items: same 3 item(s), ORDER DIFFERS from Skyrim.esm", Um)?.Kind);
        Assert.Equal(new DeltaLine("Items", "3", "Skyrim.esm", "2", DeltaKind.List), RecordDelta.Parse("Items: 3 vs Skyrim.esm 2 item(s)", Um));
        Assert.Null(RecordDelta.Parse("Wiggle~ a line of no known shape", Um));
        Assert.Null(RecordDelta.Parse("Scale=2 (NotLoaded.esp 1", Um));
    }

    [Fact]
    public void Numbers_are_equal_at_four_decimals_and_minus_zero_is_zero()
    {
        Assert.True(RecordFieldScope.SameValue("1.34", "1.3399999"));
        Assert.True(RecordFieldScope.SameValue("0,-0,1.5707964", "0,0,1.5707964"));
        Assert.False(RecordFieldScope.SameValue("1.34", "1.35"));
        Assert.False(RecordFieldScope.SameValue("Door=1", "Gate=1"));
        Assert.True(RecordFieldScope.SameValue(null, null));
        Assert.False(RecordFieldScope.SameValue("1", null));
    }

    [Fact]
    public void Record_flags_differing_only_in_the_storage_bit_are_equal_and_a_flag_the_game_reads_is_not()
    {
        var s = RecordFieldScope.Shipped;
        Assert.True(s.MaskedEqual("PlacedObject", "SkyrimMajorRecordFlags", "Compressed", "0"));
        Assert.True(s.MaskedEqual("PlacedObject", "MajorFlags", "262144", "0"));
        Assert.False(s.MaskedEqual("PlacedObject", "SkyrimMajorRecordFlags", "Compressed, InitiallyDisabled", "Compressed"));
        Assert.False(s.MaskedEqual("PlacedObject", "SkyrimMajorRecordFlags", "Compressed, NoSuchFlag", "0"));
    }

    [Fact]
    public void A_cells_grid_flags_compare_only_the_byte_the_game_reads_with_enum_names_as_numbers()
    {
        var s = RecordFieldScope.Shipped;
        Assert.True(s.MaskedEqual("Cell", "Grid.Flags", "256", "Quad1"));
        Assert.False(s.MaskedEqual("Cell", "Grid.Flags", "1", "Quad1"));
        Assert.False(s.MaskedEqual("PlacedObject", "Grid.Flags", "256", "0"));
    }

    [Fact]
    public void The_scope_leaves_out_bookkeeping_child_records_and_runtime_merged_data()
    {
        var s = RecordFieldScope.Shipped;
        Assert.Equal("file bookkeeping", s.Excluded("PlacedObject", "VersionControl"));
        Assert.Equal("group bookkeeping", s.Excluded("Cell", "Timestamp"));
        Assert.Equal("child records", s.Excluded("Worldspace", "SubCells"));
        Assert.Equal("runtime-merged field", s.Excluded("Location", "PersistentActorReferencesAdded"));
        Assert.Equal("runtime-merged record", s.Excluded("NavigationMeshInfoMap", "Anything"));
        Assert.True(s.RuntimeMergedRecord("NavigationMeshInfoMap"));
        Assert.Null(s.Excluded("PlacedObject", "Placement.Position"));
    }

    [Fact]
    public void A_rotation_a_full_turn_apart_is_the_same_rotation_and_only_the_scopes_angle_fields_are_angles()
    {
        var s = RecordFieldScope.Shipped;
        Assert.True(s.AngleEqual("Placement.Rotation", "0.72266406,5.2217526,0.61273974", "0.72266406,-1.0614327,0.61273974"));
        Assert.False(s.AngleEqual("Placement.Rotation", "0,1,0", "0,1.5,0"));
        Assert.False(s.AngleEqual("Placement.Position", "0,5.2217526,0", "0,-1.0614327,0"));
    }

    [Fact]
    public void A_reorder_matters_only_where_the_game_reads_the_order()
    {
        Assert.True(RecordFieldScope.OrderIsRead("FormList", "Items"));
        Assert.True(RecordFieldScope.OrderIsRead("Npc", "Packages"));
        Assert.False(RecordFieldScope.OrderIsRead("Container", "Items"));
    }

    [Fact]
    public void Masters_are_transitive_and_an_unreadable_or_absent_header_makes_the_closure_blind()
    {
        var direct = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Skyrim.esm"] = Array.Empty<string>(), ["Base.esp"] = new[] { "Skyrim.esm" }, ["Patch.esp"] = new[] { "Base.esp" },
            ["Hub.esp"] = new[] { "Patch.esp" }, ["Odd.esp"] = new[] { "Gone.esp" }, ["Blind.esp"] = null,
        };
        IReadOnlyList<string>? D(string p) => direct.TryGetValue(p, out var m) ? m : null;
        var (hub, hubBlind) = RecordClashRule.Masters("Hub.esp", D);
        Assert.Equal(new[] { "base.esp", "patch.esp", "skyrim.esm" }, hub.Select(x => x.ToLowerInvariant()).OrderBy(x => x));
        Assert.False(hubBlind);
        Assert.True(RecordClashRule.Masters("Odd.esp", D).Blind);
        Assert.True(RecordClashRule.Masters("Blind.esp", D).Blind);
    }

    [Fact]
    public void Between_mods_a_lost_edit_needs_the_selection_two_mods_no_game_file_and_a_winner_not_made_with_the_loser()
    {
        LinkEnd E(string p, string mod, bool sel, bool game = false) => new(p, mod, game, sel);
        var loser = E("Base.esp", "folder:Base Mod", true);
        Assert.Equal(new RecordVerdict(true, RecordClashRule.BetweenMods), RecordClashRule.LostEdit(loser, E("Other.esp", "folder:Other Mod", false), false));
        Assert.Equal(RecordClashRule.MadeWith, RecordClashRule.LostEdit(loser, E("Patch.esp", "folder:Patch Mod", false), true).Reason);
        Assert.Equal(RecordClashRule.SameModEdit, RecordClashRule.LostEdit(loser, E("Base - Extra.esp", "folder:Base Mod", false), false).Reason);
        Assert.Equal(RecordClashRule.GameFileSide, RecordClashRule.LostEdit(E("Update.esm", "plugin:Update.esm", false, true), E("Other.esp", "folder:Other Mod", true), false).Reason);
        Assert.Equal(RecordClashRule.NotSelected, RecordClashRule.LostEdit(loser with { Selected = false }, E("Other.esp", "folder:Other Mod", false), false).Reason);
        Assert.True(RecordClashRule.LostEdit(loser with { Selected = false }, E("Other.esp", "folder:Other Mod", true), false).Row);
    }

    static readonly string[] Lists = { "Skyrim.esm", "A.esp", "B.esp", "X.esp", "Z.esp" };

    static Dictionary<string, (IReadOnlyList<string> Lines, bool Complete)> Providers(params (string Plugin, string[] Lines)[] ps) =>
        ps.ToDictionary(p => p.Plugin.ToLowerInvariant(), p => ((IReadOnlyList<string>)p.Lines, true));

    /// <summary>Batch B, 2026-12-08 (the run copy's "Reverted record changes: could judge nothing"): the base game's copy of
    /// Tamriel and of WhiterunWorld read "incomplete" only because a worldspace's child cells passed the comparison read's
    /// bound. The scope leaves child cells out, so that read is complete for this check and its line is dropped; a field the
    /// check does compare with no verdict keeps the read incomplete, and so does an incomplete read that names no field.</summary>
    [Fact]
    public void A_read_incomplete_only_in_a_field_the_check_leaves_out_is_complete_for_it()
    {
        var scope = RecordFieldScope.Shipped;
        const string subCells = "SubCells: NOT COMPARED here (not compared: element [0] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        const string texture = @"HdLodDiffuseTexture=Data\Textures\Landscape\Mountains\MountainSlab02.dds (Z.esp data\textures\landscape\mountains\mountainslab02.dds)";
        var read = LostEditRule.ForCheck("Worldspace", new[] { subCells, texture }, false, scope, 1, false);
        Assert.True(read.Complete);
        Assert.Equal(new[] { texture }, read.Lines);
        // a field the scope does not leave out with no verdict: still incomplete, its line kept. MaxHeight is derived data (B19:
        // not a field the check compares under tolerances), but only a field the scope leaves OUT drops its line here:
        // whether a derived field is set aside is the judge's call, made with the tolerances on (LostEditRule.Judge)
        const string maxHeight = "MaxHeight: NOT COMPARED here (not compared: element [0] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        var compared = LostEditRule.ForCheck("Worldspace", new[] { subCells, maxHeight }, false, scope, 2, false);
        Assert.False(compared.Complete);
        Assert.Equal(new[] { maxHeight }, compared.Lines);
        Assert.False(LostEditRule.ForCheck("Worldspace", new[] { "MaxHeight: UNREADABLE here — not compared (unreadable: x)" }, false, scope, 1, false).Complete);
        // marked incomplete with no line to say why: incomplete
        Assert.False(LostEditRule.ForCheck("Worldspace", new[] { texture }, false, scope, 0, false).Complete);
        Assert.True(LostEditRule.ForCheck("Worldspace", new[] { texture }, true, scope, 0, false).Complete);
    }

    /// <summary>B18: a no-verdict line whose path the reader's pattern cannot read is a compared field with no verdict, never
    /// one the scope leaves out: beside a left-out SubCells line it keeps the read incomplete and its line kept. Three path
    /// shapes the pattern does not read: a key holding ':' and spaces, a list path with an ellipsis, a '*parent' path; and the
    /// winner's-side form ("in X").</summary>
    [Theory]
    [InlineData("Ranks[Rank: Guard Captain].Title: UNREADABLE here — not compared (unreadable: x)")]
    [InlineData("Conditions[5…]: NOT COMPARED in Skyrim.esm (not compared: element [5] passed the comparison read's 50000-line bound)")]
    [InlineData("*parent: UNREADABLE on both sides — not compared (unreadable: x)")]
    public void A_no_verdict_line_the_reader_cannot_read_keeps_the_read_incomplete(string odd)
    {
        var scope = RecordFieldScope.Shipped;
        const string subCells = "SubCells: NOT COMPARED here (not compared: element [0] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        var read = LostEditRule.ForCheck("Worldspace", new[] { subCells, odd }, false, scope, 2, false);
        Assert.False(read.Complete);
        Assert.Equal(new[] { odd }, read.Lines);
    }

    /// <summary>B27: the field a no-verdict line names is the text before its marker, so a list path the old pattern could
    /// not read ("SubCells[5…]") is still the child records the scope leaves out.</summary>
    [Fact]
    public void A_left_out_list_path_with_an_ellipsis_is_still_left_out()
    {
        const string subCells5 = "SubCells[5…]: NOT COMPARED here (not compared: element [5] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        const string texture = @"HdLodDiffuseTexture=Data\Textures\Landscape\Mountains\MountainSlab02.dds (Z.esp data\textures\landscape\mountains\mountainslab02.dds)";
        var read = LostEditRule.ForCheck("Worldspace", new[] { subCells5, texture }, false, RecordFieldScope.Shipped, 1, false);
        Assert.True(read.Complete);
        Assert.Equal(new[] { texture }, read.Lines);
    }

    /// <summary>B27: an incomplete read passes as complete only when its lines account for every reason it is incomplete:
    /// each of the writer's no-verdict lines read and left out, and no cap. The reader's line formats: FieldsDiff writes
    /// "{path}: NOT COMPARED {side}…" and "{path}: UNREADABLE {side} — not compared…" and counts them (no_verdict_count); a
    /// capped read writes no line at all. A line carrying a marker in any other form, one carrying none that the writer
    /// counted, a cap, or a read with no count or cap flag keeps the read incomplete.</summary>
    [Theory]
    [InlineData("MaxHeight: NOT COMPARED", 2, false)]                 // a marker with no trailing space: still a no-verdict line, on a compared field
    [InlineData("MaxHeight: not compared here", 2, false)]            // the writer counted a line carrying neither marker
    [InlineData("SubCells: UNREADABLE", 3, false)]                     // both left out, but the writer counted one more no-verdict line than they are
    [InlineData(null, 1, true)]                                        // the read stopped at its cap: no line names what it missed
    [InlineData(null, 1, null)]                                        // a read that does not say whether it was capped
    [InlineData(null, null, false)]                                    // a read that does not carry the writer's count
    public void An_incomplete_read_passes_as_complete_only_when_its_lines_account_for_it(string? extra, int? noVerdictCount, bool? capped)
    {
        const string subCells = "SubCells: NOT COMPARED here (not compared: element [0] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        var lines = extra is null ? new[] { subCells } : new[] { subCells, extra };
        Assert.False(LostEditRule.ForCheck("Worldspace", lines, false, RecordFieldScope.Shipped, noVerdictCount, capped).Complete);
        // control: the same read with its lines accounting for it, left out only, uncapped
        Assert.True(LostEditRule.ForCheck("Worldspace", new[] { subCells }, false, RecordFieldScope.Shipped, 1, false).Complete);
    }

    /// <summary>B27, the writer's side: a read that stopped at its cap says so (FieldsDiff.Result.Capped, written as "capped"),
    /// with no line naming what it missed, and the check keeps it incomplete even beside a left-out SubCells line.</summary>
    [Fact]
    public void A_capped_read_says_it_is_capped_and_stays_incomplete()
    {
        static SkyWright.Core.RecordFields Read(params SkyWright.Core.FieldValue[] f) => new("WRLD", "000D74:Skyrim.esm", "Tamriel", f);
        static SkyWright.Core.FieldValue V(string path, string? token) => new(path, token is not null, token, null);
        var theirs = Read(V("Name", "A"), V("…", null));
        var winner = Read(V("Name", "B"));
        var d = SkyWright.Core.FieldsDiff.Compare(theirs, winner);
        Assert.True(d.Capped);
        Assert.False(d.Complete);
        Assert.Equal(0, d.NoVerdictCount);
        var uncapped = SkyWright.Core.FieldsDiff.Compare(Read(V("Name", "A")), winner);
        Assert.False(uncapped.Capped);
        const string subCells = "SubCells: NOT COMPARED here (not compared: element [0] passed the comparison read's 50000-line bound; read this field alone with fields=)";
        Assert.False(LostEditRule.ForCheck("Worldspace", d.Deltas.Append(subCells).ToArray(), d.Complete, RecordFieldScope.Shipped, 1, d.Capped).Complete);
    }

    /// <summary>Batch B, 2026-12-08: the plugins Tamriel was built on (Skyrim to Dragonborn) hold its group bookkeeping and
    /// offset table differently, which the check never compares (and MaxHeight, derived data, is set aside); only a field it compares can be one it leaves unjudged for
    /// that (the run copy counted 38 such fields of bookkeeping before).</summary>
    [Fact]
    public void Only_a_compared_field_is_unjudged_for_built_on_disagreement()
    {
        var p = Providers(("Skyrim.esm", new[] { "SubCellsTimestamp=10869 (Z.esp 9802)", "OffsetData=AA (Z.esp BB)", "TopCell.Timestamp=10869 (Z.esp 9802)", "DistantLodMultiplier=1 (Z.esp 2)", "MaxHeight=AA (Z.esp BB)" }),
                          ("A.esp", new[] { "SubCellsTimestamp=2322950 (Z.esp 9802)", "OffsetData=CC (Z.esp BB)", "TopCell.Timestamp=2322950 (Z.esp 9802)", "DistantLodMultiplier=1.5 (Z.esp 2)", "MaxHeight=CC (Z.esp BB)" }));
        var d = LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, p, Lists, RecordFieldScope.Shipped, "Worldspace");
        Assert.Equal(new[] { "DistantLodMultiplier" }, d!.ToArray());
        // without the scope every field they hold differently counts: the scope is what leaves the rest out, MaxHeight (derived
        // data, B19: the half of the rule no test held) among them
        var all = LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, p, Lists)!;
        Assert.Equal(5, all.Count);
        Assert.Contains("MaxHeight", all);
    }

    /// <summary>B20: two plugins built on that hold a cell's grid flags differently only in the bits the game does not read (his run:
    /// Tamriel's persistent cell, 5576960 in Dragonborn.esm and -410465792 in SurWR.esp's master chain, both 0 in the low byte) hold
    /// them alike, as the judge reads them (LE8); a difference in the byte the game reads is still a disagreement.</summary>
    [Fact]
    public void Built_on_copies_differing_only_in_unread_flag_bits_agree()
    {
        IReadOnlySet<string>? D(string a, string b) => LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" },
            Providers(("Skyrim.esm", new[] { $"Grid.Flags={a} (Z.esp -1462371584)" }), ("A.esp", new[] { $"Grid.Flags={b} (Z.esp -1462371584)" })),
            Lists, RecordFieldScope.Shipped, "Cell");
        Assert.Empty(D("5576960", "-410465792")!);
        Assert.Equal(new[] { "Grid.Flags" }, D("5576960", "-410465791")!.ToArray());
    }

    /// <summary>B20: a field the plugins built on hold differently is not judged only where the version can lose it. When the winner
    /// holds this version's value (no line against the winner names the field: his run, SurWR.esp's Regions on Tamriel's persistent
    /// cell) it cannot be lost whatever it was made with, so it is compared; a line naming it, or a line naming no field, leaves it not judged.</summary>
    [Fact]
    public void A_disagreed_field_the_winner_holds_alike_is_compared_not_unjudged()
    {
        VersionResult J(params string[] vsWinner) => LostEditRule.Judge("PlacedObject", new[] { "Scale=2 (Skyrim.esm 1)" }, vsWinner, Lists, RecordFieldScope.Shipped,
            builtOnDisagree: new HashSet<string> { "Scale" });
        var kept = J();
        Assert.Equal(1, kept.FieldsJudged);
        Assert.False(kept.NotJudged.ContainsKey(LostEditRule.BuiltOnDisagree));
        Assert.Empty(kept.Lost);
        var differs = J("Scale=2 (Z.esp 3)");
        Assert.Equal(0, differs.FieldsJudged);
        Assert.Equal(1, differs.NotJudged[LostEditRule.BuiltOnDisagree]);
        Assert.Equal(1, J("Wiggle~ a line of no known shape").NotJudged[LostEditRule.BuiltOnDisagree]);
    }

    /// <summary>B19: a field only the winner holds ("&lt;f&gt; only in &lt;winner&gt;: &lt;value&gt;", the plugin built on lacks it) is that
    /// plugin's value "none": two plugins that both lack it agree, and one that lacks it disagrees with one that holds it.</summary>
    [Fact]
    public void A_field_only_the_winner_holds_is_none_for_each_plugin_built_on()
    {
        var bothLack = Providers(("Skyrim.esm", new[] { "Climate only in Z.esp: 00ABCD" }), ("A.esp", new[] { "Climate only in Z.esp: 00ABCD" }));
        Assert.Empty(LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, bothLack, Lists, RecordFieldScope.Shipped, "Worldspace")!);
        var oneHolds = Providers(("Skyrim.esm", new[] { "Climate only in Z.esp: 00ABCD" }), ("A.esp", new[] { "Climate=001234 (Z.esp 00ABCD)" }));
        Assert.Equal(new[] { "Climate" }, LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, oneHolds, Lists, RecordFieldScope.Shipped, "Worldspace")!.ToArray());
    }

    /// <summary>Codex's review of core 3, MF2: the cell's regions in Skyrim, A and B are [R0], [R1] and [R2], and Z wins with
    /// [R3]; each built-on copy's line against Z reads "1 vs Z.esp 1 item(s), contents differ". The counts agree; the lists
    /// do not, so the field is one the built-on copies hold differently (not judged), never one they agree on.</summary>
    [Fact]
    public void Built_on_lists_of_the_same_count_are_never_taken_to_agree()
    {
        string[] line = { "Regions: 1 vs Z.esp 1 item(s), contents differ" };
        var d = LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp", "B.esp" },
            Providers(("Skyrim.esm", line), ("A.esp", line), ("B.esp", line), ("Z.esp", Array.Empty<string>())), Lists);
        Assert.NotNull(d);
        Assert.Contains("Regions", d!);
        // a scalar the built-on copies hold alike is still agreement
        string[] scalar = { "WaterHeight=5 (Z.esp 1)" };
        var same = LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, Providers(("Skyrim.esm", scalar), ("A.esp", scalar)), Lists);
        Assert.DoesNotContain("WaterHeight", same!);
    }

    /// <summary>MF2's second part: a provider line this reader cannot parse is unknown for the field it names, not "the
    /// winner's value"; a line that names no field leaves every field unknown (the version is not judged).</summary>
    [Fact]
    public void An_unreadable_built_on_line_is_unknown_never_the_winners_value()
    {
        var d = LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" },
            Providers(("Skyrim.esm", Array.Empty<string>()), ("A.esp", new[] { "WaterHeight=5 (NotLoaded.esp 1" })), Lists);
        Assert.NotNull(d);
        Assert.Contains("WaterHeight", d!);
        Assert.Null(LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" },
            Providers(("Skyrim.esm", Array.Empty<string>()), ("A.esp", new[] { "~ a line of no known shape" })), Lists));
    }

    /// <summary>The water-height rule's values in the lost-edit check (the coordinator's ruling of 2026-11-30, measured in
    /// game): outdoors a water height of 3.4e38, of 4294953216 or none is one value, so a plugin that only swaps one marker for
    /// another lost nothing; indoors they stay distinct, and where the cell's kind cannot be read the field is not judged.
    /// -2147483648 ("no water") is a value of its own.</summary>
    [Fact]
    public void An_exterior_cells_default_water_heights_are_one_value_and_not_indoors()
    {
        var scope = RecordFieldScope.Shipped;   // [contract]
        string[] order = { "Skyrim.esm", "WaterMod.esp", "Unaware.esp" };   // [contract]
        Assert.True(scope.ExteriorSame("Cell", "WaterHeight", "3.4028235E+38", "4.2949532E+09"));   // [contract]
        Assert.True(scope.ExteriorSame("Cell", "WaterHeight", "(absent)", "3.4028235E+38"));   // [contract]
        Assert.False(scope.ExteriorSame("Cell", "WaterHeight", "-2.1474836E+09", "4.2949532E+09"));   // [contract]
        Assert.False(scope.ExteriorSame("Cell", "WaterHeight", "0", "4.2949532E+09"));   // [contract]
        Assert.False(scope.ExteriorSame("Worldspace", "WaterHeight", "3.4028235E+38", "4.2949532E+09"));   // [contract]
        string[] authored = { "WaterHeight=3.4028235E+38 (Skyrim.esm 4.2949532E+09)" };   // [contract]
        string[] vsWinner = { "WaterHeight=3.4028235E+38 (Unaware.esp 4.2949532E+09)" };   // [contract]
        VersionResult J(Func<bool?>? ext, string[] a, string[] w) => LostEditRule.Judge("Cell", a, w, order, scope, exterior: ext);   // [contract]
        Assert.Empty(J(() => true, authored, vsWinner).Lost);   // [contract]
        Assert.Single(J(() => false, authored, vsWinner).Lost);   // [contract]
        var unknown = J(() => null, authored, vsWinner);   // [contract]
        Assert.Empty(unknown.Lost);   // [contract]
        Assert.Equal(1, unknown.NotJudged[LostEditRule.ExteriorUnread]);   // [contract]
        // a real change to "no water" lost to the default is a row outdoors too
        string[] noWater = { "WaterHeight=-2.1474836E+09 (Skyrim.esm 4.2949532E+09)" };   // [contract]
        string[] noWaterVsWinner = { "WaterHeight=-2.1474836E+09 (Unaware.esp 4.2949532E+09)" };   // [contract]
        Assert.Single(J(() => true, noWater, noWaterVsWinner).Lost);   // [contract]
        // a change from "no water" to the default, where the winner holds no water height at all: one value outdoors
        string[] toDefault = { "WaterHeight=3.4028235E+38 (Skyrim.esm -2.1474836E+09)" };   // [contract]
        string[] winnerAbsent = { "WaterHeight=3.4028235E+38 (Unaware.esp has WaterHeight ABSENT)" };   // [contract]
        Assert.Empty(J(() => true, toDefault, winnerAbsent).Lost);   // [contract]
        Assert.Single(J(() => false, toDefault, winnerAbsent).Lost);   // [contract]
    }

    /// <summary>The round-4 review's should-fix 5: built-on copies that differ only by an outdoor default marker (Skyrim.esm's
    /// 4294953216 against a re-save's 3.4e38) agree on an exterior cell's water height; indoors, or where that cannot be read,
    /// they do not.</summary>
    [Fact]
    public void Built_on_default_water_markers_agree_outdoors_only()
    {
        var providers = Providers(("Skyrim.esm", new[] { "WaterHeight=4.2949532E+09 (Z.esp -13600)" }), ("A.esp", new[] { "WaterHeight=3.4028235E+38 (Z.esp -13600)" }));
        IReadOnlySet<string>? D(bool? outdoors) => LostEditRule.Disagreeing(new[] { "Skyrim.esm", "A.esp" }, providers, Lists, RecordFieldScope.Shipped, "Cell", () => outdoors);   // [contract]
        Assert.DoesNotContain("WaterHeight", D(true)!);   // [contract]
        Assert.Contains("WaterHeight", D(false)!);   // [contract]
        Assert.Contains("WaterHeight", D(null)!);   // [contract]
    }
}
