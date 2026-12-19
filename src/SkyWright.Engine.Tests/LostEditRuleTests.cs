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
    [Theory]
    [InlineData("Npc", "PlayerSkills.Unused", false)]
    [InlineData("Npc", "PlayerSkills.Unused2", false)]
    [InlineData("Npc", "PlayerSkills.Unused3", true)]
    [InlineData("Npc", "Other.Unused", true)]
    [InlineData("Npc", "PlayerSkills.GearedUpWeapons", true)]
    [InlineData("Npc", "PlayerSkills.FarAwayModelDistance", true)]
    [InlineData("Npc", "PlayerSkills.SkillOffsets", true)]
    [InlineData("Npc", "PlayerSkills.SkillValues", true)]
    [InlineData("Npc", "PlayerSkills.Stamina", true)]
    [InlineData("Npc", "PlayerSkills.Magicka", true)]
    [InlineData("Npc", "PlayerSkills.Health", true)]
    [InlineData("Other", "PlayerSkills.Unused", true)]
    [InlineData("PlacedNpc", "SkyrimMajorRecordFlags", true)]
    public void Only_known_Npc_padding_leaves_are_set_aside(string type, string path, bool keep)
    {
        var r = LostEditRule.Judge(type, [$"{path}=0 (Base.esm 1)"], [$"{path}=0 (B.esp 1)"],
            ["Base.esm", "A.esp", "B.esp"], RecordFieldScope.Shipped);
        Assert.Equal(keep ? 1 : 0, r.FieldsJudged);
        Assert.Equal(keep ? new[] { path } : [], r.Lost.SelectMany(f => f.Paths));
        Assert.Empty(r.NotJudged);
    }

    [Fact]
    public void Direct_master_and_winner_pairs_keep_the_original_path_and_precision()
    {
        var scope = RecordFieldScope.Shipped;
        string[] names = ["Base.esm", "A.esp", "B.esp"];
        using var pairs = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "record-pairs.json")));
        foreach (var row in pairs.RootElement.EnumerateArray())
        {
            string type = row[0].GetString()!, path = row[1].GetString()!;
            string[] authored = [$"{path}={row[3]} (Base.esm {row[2]})"];
            string[] winning = [$"{path}={row[3]} (B.esp {row[4]})"];
            var master = new LostEditRule.MasterDelta(names[0], authored, true, names);
            Assert.Equal(row[5].GetBoolean(), master.Changed(path, type, scope, null));
            var result = LostEditRule.Judge(type, authored, winning, names, scope);
            Assert.Equal(row[6].GetBoolean() ? new[] { path } : [], result.Lost.SelectMany(r => r.Paths));
        }
    }

    [Fact]
    public void Placement_paths_can_have_different_suppliers_and_only_a_readable_match_settles_a_carry()
    {
        const string pos = "Placement.Position", rot = "Placement.Rotation", type = "PlacedObject";
        string[] names = ["Base.esm", "C.esp", "A.esp", "B.esp"];
        string[] AgainstPose(string name, string x, string turn) =>
            [$"{pos}=0.49,0,0 ({name} {x},0,0)", $"{rot}=0.0002,0,0 ({name} {turn},0,0)"];
        var first = new LostEditRule.MasterDelta(names[0], AgainstPose(names[0], "0", "0"), true, names);
        var next = new LostEditRule.MasterDelta(names[1], AgainstPose(names[1], "2", "0.00021"), true, names);
        var unknown = new LostEditRule.MasterDelta(names[1], [], false, names);
        var scope = RecordFieldScope.Shipped;
        var winner = AgainstPose(names[3], "0.8", "1");
        Assert.False(LostEditRule.Owns(pos, [unknown, first], type, scope));
        Assert.Null(LostEditRule.Owns(rot, [unknown, first], type, scope));
        Assert.False(LostEditRule.Owns(rot, [first, next], type, scope));
        Assert.False(LostEditRule.Owns(pos, [first, next], type, scope));
        Assert.Empty(LostEditRule.Judge(type, first.Lines, winner, names, scope, otherMasters: [next]).Lost);
        Assert.Empty(LostEditRule.Judge(type, next.Lines, winner, names, scope).Lost);
        Assert.Equal(new[] { rot }, Assert.Single(LostEditRule.Judge(type, first.Lines, winner, names, scope).Lost).Paths);
    }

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

    static LostEditRule.MasterDelta Against(params string[] lines) => new("A.esp", lines, true, Lists);

    [Fact]
    public void A_match_settles_ownership_in_either_order_and_unreadable_values_cannot_prove_an_edit()
    {
        var scope = RecordFieldScope.Shipped;
        var changed = Against("Scale=2 (A.esp 1)");
        var unknown = new LostEditRule.MasterDelta("B.esp", [], false, Lists);
        bool? Own(params LostEditRule.MasterDelta[] ds) => LostEditRule.Owns("Scale", ds, "PlacedObject", scope);
        Assert.True(Own());
        Assert.True(Own(changed, Against("Scale=2 (B.esp 3)")));
        Assert.False(Own(changed, Against()));
        Assert.False(Own(Against(), changed));
        Assert.False(Own(unknown, Against()));
        Assert.Null(Own(changed, unknown));
        Assert.Null(Own(changed, Against("Scale=5 (NotLoaded.esp 1")));
        Assert.Null(Own(Against("~ a line of no known shape")));
    }

    [Fact]
    public void Only_a_changed_leaf_counts_and_a_winner_can_carry_different_leaves_from_different_masters()
    {
        var scope = RecordFieldScope.Shipped;
        string[] both = ["Data.One=3 (A.esp 2)", "Data.Two=5 (A.esp 4)"];
        string[] vsWinner = ["Data.One=3 (Z.esp 1)", "Data.Two=5 (Z.esp 1)"];
        var r = LostEditRule.Judge("PlacedObject", both, vsWinner, Lists, scope, otherMasters: [Against(both[0])]);
        Assert.Equal(new[] { "Data.One" }, Assert.Single(r.Lost).Paths);
        var field = new LostField("Data", ["Data.One", "Data.Two"], null, null, null);
        Assert.False(LostEditRule.WinnerChanged(field, [Against(both[0]), Against(both[1])], "PlacedObject", scope, null));
        Assert.True(LostEditRule.WinnerChanged(field, [Against(both[0]), Against(both)], "PlacedObject", scope, null));
    }

    [Fact]
    public void A_matching_masked_value_counts_and_equal_list_lengths_alone_do_not()
    {
        var scope = RecordFieldScope.Shipped;
        Assert.False(Against("Grid.Flags=5576960 (A.esp -410465792)").Changed("Grid.Flags", "Cell", scope, null));
        Assert.True(Against("Grid.Flags=5576960 (A.esp -410465791)").Changed("Grid.Flags", "Cell", scope, null));
        Assert.True(Against("Regions: 1 vs A.esp 1 item(s), contents differ").Changed("Regions", "Cell", scope, null));
    }

    [Fact]
    public void A_removal_matching_another_master_is_carried()
    {
        string[] mine = ["Climate only in A.esp: 00ABCD"];
        VersionResult J(LostEditRule.MasterDelta d) => LostEditRule.Judge("Worldspace", mine, ["Climate only in Z.esp: 00ABCD"],
            Lists, RecordFieldScope.Shipped, masters: new HashSet<string> { "A.esp" }, otherMasters: [d]);
        Assert.Empty(J(Against()).Lost);
        Assert.Single(J(Against("Climate only in Skyrim.esm: 001234")).Lost);
    }

    [Fact]
    public void Worldspace_bookkeeping_stays_out_of_ownership_and_derived_data_is_set_aside()
    {
        string[] fields = ["SubCellsTimestamp=10869 (Z.esp 9802)", "OffsetData=AA (Z.esp BB)", "TopCell.Timestamp=10869 (Z.esp 9802)",
            "DistantLodMultiplier=1 (Z.esp 2)", "MaxHeight=AA (Z.esp BB)"];
        var r = LostEditRule.Judge("Worldspace", fields, fields, Lists, RecordFieldScope.Shipped, otherMasters: [Against(fields)]);
        Assert.Equal("DistantLodMultiplier", Assert.Single(r.Lost).Field);
        Assert.Empty(r.NotJudged);
        Assert.Equal(1, r.SetAside![LostEditRule.Derived]);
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
        var d = Against("WaterHeight=4.2949532E+09 (A.esp 3.4028235E+38)");
        bool? Changed(bool? outdoors) => d.Changed("WaterHeight", "Cell", RecordFieldScope.Shipped, () => outdoors);   // [contract]
        Assert.False(Changed(true));
        Assert.True(Changed(false));
        Assert.Null(Changed(null));
    }
}
