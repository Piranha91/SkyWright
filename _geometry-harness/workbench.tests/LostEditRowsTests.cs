using HarnessShared;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Lost-edit rows as the app sorts, joins and words them: whose clash a row is comes from the mods in it, never from
/// the key that tells two fields of one object apart.</summary>
[Trait("tier", "unit")]
public sealed class LostEditRowsTests
{
    const string Wall = "000801:Skyrim.esm", Player = "EnableParent=[EnableParent] Reference=000014:Skyrim.esm; Reference=000014:Skyrim.esm; Flags=SetEnableStateToOppositeOfParent; Unknown=000000";

    static Conflict Edit(string field, string? lost, string? winner, string? was, string key = Wall, string a = "Town.esp", string b = "Rooms.esp") =>
        new("LOST-EDIT", a, b, $"{a} changed the {field}.", [new ConflictRecord(key, "record", null, PhysicalState.Holds)
            { Values = new Dictionary<string, string?> { ["lost"] = lost, ["winner"] = winner, ["overridden"] = was }, Paths = [field] }],
            [new ConflictRecord($"{key}#{field}#{a}", "field", field)]) { Field = field, RecordType = "PlacedObject" };

    static List<FindingRow> Rows(string check, params Conflict[] conflicts) =>
        LostEditWords.Group(BundleConflicts.FindingRowsOf(new ConflictFile("recordprobe", "", "", conflicts), check, null).Select(r => r with { NewOnArm = true }).ToList());

    static ScanScope Ticked(params string[] plugins) => new(plugins, p => p == "Skyrim.esm" ? [] : ["Skyrim.esm"]);

    [Fact]
    public void A_clash_inside_the_ticked_mods_is_their_own_and_one_with_another_mod_is_a_conflict()
    {
        var row = Assert.Single(Rows(LostEditRule.FieldsCheck, Edit("Base", "0A:X", "0B:X", "0B:X")));
        Assert.Equal($"{Wall}#Base#Town.esp", row.OtherKey);   // kept for comparing scans
        var both = Ticked("Town.esp", "Rooms.esp");
        Assert.Equal(RowScope.Own, both.Of(row));
        Assert.Empty(both.Outside(row));
        Assert.True(ScanScope.Listed(both.Of(row), ReportMode.Everything));
        Assert.False(ScanScope.Listed(both.Of(row), ReportMode.LoadOrder));
        var one = Ticked("Rooms.esp");
        Assert.Equal(RowScope.Conflict, one.Of(row));
        Assert.Equal(["Town.esp"], one.Outside(row));
    }

    [Theory]
    [InlineData(LostEditRule.FieldsCheck)]
    [InlineData(LostEditRule.CellsCheck)]
    [InlineData("records.registration-and-dialogue")]
    public void A_patch_only_the_other_ticked_mod_was_made_with_is_still_outside(string check)
    {
        // Town.esp was made with Patch.esp; Rooms.esp was not, and undoes an edit of Patch.esp
        var ticked = new ScanScope(["Town.esp", "Rooms.esp"], p => p switch { "Skyrim.esm" => [], "Town.esp" => ["Skyrim.esm", "Patch.esp"], _ => ["Skyrim.esm"] });
        var patch = Assert.Single(Rows(check, Edit("Base", "0A:X", "0B:X", "0B:X", a: "Patch.esp")));
        Assert.Equal(["Patch.esp"], ticked.Outside(patch));
        Assert.Equal(RowScope.Conflict, ticked.Of(patch));
        Assert.Equal(RowScope.NotAboutMod, ticked.Of(Assert.Single(Rows(check, Edit("Base", "1", "2", "2", a: "Patch.esp", b: "Other.esp"))) with { NewOnArm = false }));
        // another kind of row keeps the pooled masters: a mod's own master is not a clash by itself
        Assert.Equal(RowScope.Own, ticked.Of(patch with { Kind = "CUT" }));
        Assert.Equal(RowScope.Own, ticked.Of(Assert.Single(Rows(check, Edit("Base", "1", "2", "2")))));
    }

    [Fact]
    public void A_second_object_and_a_missing_record_are_still_parties_and_a_file_key_is_not()
    {
        FindingRow Row(string other, string role) => Assert.Single(BundleConflicts.FindingRowsOf(new ConflictFile("p", "", "",
            [new Conflict("K", "A.esp", "B.esp", "s", [new ConflictRecord(Wall, "record", null)], [new ConflictRecord(other, role, null)])]), "c", null));
        Assert.Contains("000001:Third.esp", ScanScope.Parties(Row("000001:Third.esp", "placed-ref")));
        Assert.Contains("000001:Third.esp", ScanScope.Parties(Row("000001:Third.esp", "missing record")));
        Assert.DoesNotContain("meshes\\x.nif#B.bsa", ScanScope.Parties(Row("meshes\\x.nif#B.bsa", "file")));
    }

    [Fact]
    public void One_removed_object_is_one_row_in_plain_words_with_both_fields_kept()
    {
        var row = Assert.Single(Rows(LostEditRule.FieldsCheck,
            Edit("EnableParent", Player, "EnableParent=None; Reference=None", "EnableParent=None; Reference=None"), Edit("SkyrimMajorRecordFlags", "InitiallyDisabled", "0", "0")));
        Assert.Equal(["EnableParent", "SkyrimMajorRecordFlags"], row.Edits.Select(e => e.Field));
        Assert.Contains("Town.esp removed this object, and Rooms.esp brings it back.", FindingWords.Participants(row));
        Assert.Contains("Town.esp changed the EnableParent.", row.Summary);
        Assert.Contains("Town.esp changed the SkyrimMajorRecordFlags.", row.Summary);
        Assert.DoesNotContain("EnableParent", FindingWords.Participants(row));
    }

    [Fact]
    public void Rows_join_only_for_one_object_between_the_same_two_mods_and_the_same_comparison()
    {
        Assert.Equal(3, Rows(LostEditRule.FieldsCheck, Edit("Base", "1", "2", "2"), Edit("Base", "1", "2", "2", "000802:Skyrim.esm"), Edit("Base", "1", "2", "2", a: "Third.esp")).Count);
        var rows = Rows(LostEditRule.FieldsCheck, Edit("Base", "1", "2", "2"));
        var old = Rows(LostEditRule.FieldsCheck, Edit("Name", "1", "2", "2")).Select(r => r with { NewOnArm = false });
        Assert.Equal(2, LostEditWords.Group([.. rows, .. old]).Count);
        // a list's items stay one row each
        Assert.Equal(2, Rows("records.registration-and-dialogue", Edit("Items", "1", "2", "2"), Edit("Keywords", "1", "2", "2")).Count);
    }

    [Theory]
    [InlineData("SkyrimMajorRecordFlags", "0", "InitiallyDisabled", "0", "left this object on")]
    [InlineData("SkyrimMajorRecordFlags", "InitiallyDisabled", "0", "0", "switched this object off at the start of the game")]
    [InlineData("SkyrimMajorRecordFlags", "VisibleWhenDistant", "0", "0", "changed this record's flags")]
    [InlineData("EnableParent", "Reference=000900:Town.esp; Flags=0", "Reference=None", "Reference=None", "changed what switches this object on and off")]
    [InlineData("Base", "1", "2", "2", "puts the old one back")]
    [InlineData("Base", "1", "3", "2", "uses a different one")]
    [InlineData("NavigationDoorLink", "1", "3", "2", "changed where this door leads")]
    [InlineData("LocationReference", "1", "3", "2", "changed its location reference")]
    public void The_sentence_follows_the_values(string field, string lost, string winner, string was, string said) =>
        Assert.Contains(said, LostEditWords.Lead("Town.esp", "Rooms.esp", [new("i", field, lost, winner, was, "")]));
}
