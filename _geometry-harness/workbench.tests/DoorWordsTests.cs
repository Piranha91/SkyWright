using System.Text.Json;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The load-door check's rows in a modder's words (DoorWords), read from the summaries doorprobe itself wrote
/// (fixtures/doors/kd-full.json, written by `doorprobe --write-kd-emits` and committed with this test), so a wording change in
/// the probe turns a test red (Gate A review ruling 15).</summary>
[Trait("tier", "unit")]
public sealed class DoorWordsTests
{
    // words a modder should never meet in the rows or the tile
    static readonly string[] Banned = { "own view", "winning", "form", "optIn", "opt-in", "emit", "predicate", "teleport", "XTEL", "DOOR-ARRIVAL-POINT", "DOOR-PAIR", "Unmeasured", "Holds", "beyond" };

    static void Plain(string text)
    {
        foreach (var b in Banned)
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(b).Replace(@"\ ", "[ -]")}\b"), $"'{b}' in: {text}");
        // a row claims only what the check measured (ruling 5): never that the door puts the player off the floor
        Assert.DoesNotContain("puts the player", text);
    }

    [Theory]
    [InlineData("own view")]
    [InlineData("own-view")]
    public void Internal_view_terms_are_caught_with_spaces_or_hyphens(string words)
        => Assert.Throws<Xunit.Sdk.FalseException>(() => Plain("the far door's " + words + " record is unread"));

    static string FixturePath() => Path.Combine(ReviewSpeedPart2Tests.RepoRoot(), "_geometry-harness", "workbench.tests", "fixtures", "doors", "kd-full.json");

    static List<(string Kind, string Summary)> Rows()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath()));
        return doc.RootElement.GetProperty("Conflicts").EnumerateArray()
                  .Select(c => (c.GetProperty("Kind").GetString()!, c.GetProperty("Summary").GetString()!)).ToList();
    }

    static string Row(string kind, string cell) => Rows().Single(r => r.Kind == kind && r.Summary.Contains($" in {cell}; to ", StringComparison.Ordinal)).Summary;

    static string Say(string summary) => DoorWords.Sentence(DoorWords.CheckId, summary) ?? throw new Xunit.Sdk.XunitException("no sentence for: " + summary);

    [Fact]
    public void Tile_and_help_say_what_is_compared_and_what_is_unconfirmed()
    {
        var help = ProbeHelp.Of(DoorWords.CheckId)!;
        Assert.Contains("no longer lead back", help.What);
        Assert.Contains("64 units", help.How);
        Assert.Contains("unconfirmed", help.How);
        foreach (var text in new[] { ProbeNames.Says(DoorWords.CheckId), help.What, help.How }) Plain(text);
    }

    [Fact]
    public void Every_row_the_probe_writes_reads_as_a_plain_sentence()
    {
        var rows = Rows();
        Assert.NotEmpty(rows);
        foreach (var (_, summary) in rows) Plain(Say(summary));
    }

    [Fact]
    public void An_arrival_point_left_behind_names_both_mods_and_claims_no_landing()
    {
        var s = Say(Row("DOOR-ARRIVAL-POINT", "SdHall26"));
        Assert.Contains("in SdHall26 from SdA.esp sends you to a point set for where its partner door in SdRoom26 used to stand.", s);
        Assert.Contains("SdB.esp moved that door 300 units sideways and 100 units up, so the arrival point, once 50 units from the door, is now 320 units from it.", s);
        Assert.Contains("unconfirmed", s);
        Plain(s);
    }

    [Theory]
    [InlineData("the far door leads nowhere with SdB.esp, carried on by SdPatch.esp; it led back with its own plugin's records")]
    [InlineData("SdB.esp, carried on by SdPatch.esp moved the far door 3.0 u across and -70.2 u up; the arrival point was 50.0 u from the far door and is now 99.0 u from it")]
    public void A_plugin_that_only_carries_a_change_on_is_shown_beside_the_mod_that_made_it(string rest)
    {
        var s = Say("door 000123:SdA.esp from SdA.esp in Hall; to 000124:SdA.esp in Outside; " + rest);
        Assert.Contains("SdPatch.esp loads last for that door and carries SdB.esp's change on.", s);
        Plain(s);
    }

    [Theory]
    [InlineData("SdAShop19", "now leads to another door (")]
    [InlineData("SdAShop20", "now leads nowhere because of SdB.esp")]
    [InlineData("SdAShop21", "has been removed because of SdB.esp")]
    public void A_far_door_that_no_longer_leads_back_says_what_it_does_now(string cell, string says)
    {
        var s = Say(Row("DOOR-PAIR", cell));
        Assert.Contains(says, s);
        Assert.Contains("With SdA.esp's own records the two doors led to each other.", s);
    }

    [Fact]
    public void A_door_not_judged_says_so_and_why()
        => Assert.Equal("The door 000123:SdA.esp in Hall from SdA.esp: not judged. The record could not be read.",
            Say("door 000123:SdA.esp from SdA.esp in Hall; to 000124:SdA.esp in Outside; not judged: the record could not be read"));

    [Fact]
    public void Another_checks_row_or_an_unknown_shape_gets_no_sentence()
    {
        var any = Rows()[0].Summary;
        Assert.Null(DoorWords.Sentence("geometry.object-overlap", any));
        Assert.Null(DoorWords.Sentence(DoorWords.CheckId, "something else"));
    }

    /// <summary>Both doors of a passage can have an arrival point left behind, each by the other's mod: two rows, neither hiding
    /// the other, and a recheck credits each.</summary>
    [Fact]
    public void Both_directions_of_one_passage_are_rows_of_their_own()
    {
        var file = ConflictIo.Read(FixturePath());
        var both = file with { Conflicts = file.Conflicts.Where(c => c.Kind == "DOOR-ARRIVAL-POINT").ToList() };
        Assert.Equal(new[] { ("SdA.esp", "SdB.esp"), ("SdB.esp", "SdA.esp") }, both.Conflicts.Select(c => (c.A, c.B)).Order());
        Assert.Equal(2, BundleConflicts.FindingRowsOf(both, DoorWords.CheckId, null).Select(r => r.Identity).Distinct().Count());
        var cleared = both with
        {
            Conflicts = [],
            Predicates = both.Conflicts.Select(c => new Predicate(c.Kind, c.A, c.B, c.Necessary[0].FormKey, c.Alternative![0].FormKey, PhysicalState.Gone, "back in place")).ToList(),
        };
        var credit = DifferentialRows.Credit(both, cleared);
        Assert.Equal(2, credit.Outcome.Count);
        Assert.All(credit.Outcome.Values, o => Assert.Equal(CreditOutcome.Repaired, o));
    }

    [Fact]
    public void The_check_runs_by_default_and_its_rows_can_be_rechecked()
    {
        var check = Launcher.Registry().Single(c => c.Id == DoorWords.CheckId);
        Assert.False(check.Held);
        Assert.Null(PipelineView.HeldNote(check.Id));
        Assert.Contains(check.Id, new Launcher().SwitchedOn());
        Assert.Equal("doorprobe", Recheck.ProbeOfCheck[check.Id]);
    }
}
