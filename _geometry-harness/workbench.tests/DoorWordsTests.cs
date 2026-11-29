using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The load-door check's rows in a modder's words (DoorWords), read from the summaries doorprobe itself wrote
/// (fixtures/doors/kd-full.json, written by `doorprobe --write-kd-emits` and committed with this test), so a wording change in
/// the probe turns a test red (Gate A review ruling 15); and the held tile.</summary>
[Trait("tier", "unit")]
public sealed class DoorWordsTests
{
    // words a modder should never meet in the rows or the tile
    static readonly string[] Banned = { "own view", "winning", "form", "optIn", "opt-in", "emit", "predicate", "teleport", "XTEL", "DOOR-ARRIVAL", "DOOR-PAIR", "Unmeasured", "Holds", "beyond" };

    static void Plain(string text)
    {
        foreach (var b in Banned)
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(text, $@"\b{System.Text.RegularExpressions.Regex.Escape(b)}\b"), $"'{b}' in: {text}");
        // a row claims only what the check measured (ruling 5): never that the door puts the player off the floor
        Assert.DoesNotContain("puts the player", text);
    }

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
    public void Every_row_the_probe_writes_reads_as_a_plain_sentence()
    {
        var rows = Rows();
        Assert.NotEmpty(rows);
        foreach (var (_, summary) in rows) Plain(Say(summary));
    }

    [Fact]
    public void An_arrival_across_from_the_floor_names_the_door_both_mods_and_both_distances_and_says_the_player_is_not_checked()
    {
        var s = Say(Row("DOOR-ARRIVAL", "SdHall01"));
        Assert.StartsWith("Characters who follow you through the door ", s);
        Assert.Contains(" in SdHall01 from SdA.esp cannot walk on from where it puts them in SdRoom01: with SdB.esp's navmesh the floor they walk on is 60 units to the side, and with the navmesh SdA.esp was made for it is 0 units to the side.", s);
        Assert.EndsWith(DoorWords.PlayerNotChecked, s);
    }

    [Fact]
    public void Above_and_below_the_floor_say_which_way()
    {
        Assert.Contains("the floor they walk on is 70 units below where they arrive", Say(Row("DOOR-ARRIVAL", "SdHall07")));
        Assert.Contains("the floor they walk on is 70 units above where they arrive", Say(Row("DOOR-ARRIVAL", "SdHall08")));
    }

    [Fact]
    public void Nothing_found_outdoors_says_more_than_the_distance_searched()
    {
        Assert.Contains("the floor they walk on is more than 6144 units away", Say(Row("DOOR-ARRIVAL", "SdHall24")));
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
    {
        var s = Say(Row("DOOR-ARRIVAL", "SdHall02"));
        Assert.Contains(" in SdHall02 from SdA.esp: not judged. Within 8 u of where characters stop walking on", s);
    }

    [Fact]
    public void Another_checks_row_or_an_unknown_shape_gets_no_sentence()
    {
        var any = Rows()[0].Summary;
        Assert.Null(DoorWords.Sentence("geometry.object-overlap", any));
        Assert.Null(DoorWords.Sentence(DoorWords.CheckId, "something else"));
    }

    [Fact]
    public void The_check_is_held_with_its_own_sentence_from_the_registry()
    {
        var held = Launcher.Registry().Single(c => c.Id == DoorWords.CheckId);
        Assert.True(held.Held);
        Assert.Equal("it is held back until a look in the game sets where a door's arrival stops being usable", held.HeldReason);
        Assert.Equal(held.HeldReason, new Launcher().WhyNotHere(held));
        Plain(held.HeldReason!);
    }
}
