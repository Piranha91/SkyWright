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
    public void Return_links_keep_their_comparison_and_the_walking_limit_in_either_saved_order()
    {
        var links = new HarnessShared.CoverageLine("load doors: the far door leads back", 2212);
        var walk = new HarnessShared.CoverageLine("load doors: characters walking on from where the door puts them", 0,
            new Dictionary<string, long> { ["unknown landing"] = 2212 });
        var limit = Assert.IsType<string>(DoorWords.Limits([links, walk]));
        Assert.Equal(limit, DoorWords.Limits([walk, links]));
        Assert.Null(DoorWords.Limits([links, walk with { Judged = 1 }]));
        Assert.Null(DoorWords.Limits([walk]));
        var saved = System.Text.Json.JsonSerializer.SerializeToElement(new { coverage = new[] { walk, links } });
        string rejection = $"extraction-failed: population '{walk.Population}' judged 0 with 2212 unjudgeable: zero findings here is zero assessed subjects";
        var line = Assert.IsType<string>(DoorWords.EarlierReceipt(saved, rejection));
        Assert.Contains(limit, line);
        var full = System.Text.Json.JsonSerializer.SerializeToElement(new { coverage = new[] { walk, links,
            walk with { Population = "load doors: the player where the door puts them (falls, stuck, inside an object)" },
            walk with { Population = "load doors: harmful fall after arrival" } } });
        Assert.Equal(line, DoorWords.EarlierReceipt(full, rejection));
        Assert.Null(DoorWords.EarlierReceipt(full, rejection.Replace("2212", "4")));
        Assert.Null(DoorWords.EarlierReceipt(System.Text.Json.JsonSerializer.SerializeToElement(
            new { coverage = new[] { walk, links, links } }), rejection));
        Assert.Null(DoorWords.EarlierReceipt(saved, "a plugin was unreadable"));
        var earlier = new CheckStatus(DoorWords.CheckId, "rejected", null, rejection) { Lines = [line] };
        Assert.Equal(line, CheckStatusWords.Short(earlier));
        Assert.Equal(line, Shell.CheckStateWords(earlier).Words);
        var c = new CheckStatus(DoorWords.CheckId, "ran", 0, null, 2) { Lines = [limit] };
        Assert.Contains("0 new", CheckStatusWords.Short(c));
        Assert.Contains($"{2212:N0} return links checked.", CheckStatusWords.Short(c));
        Assert.Contains("2 already there without them", CheckStatusWords.Rows(c));
        Assert.Contains("walk away", CheckStatusWords.Short(c with { Rows = 1 }));
    }

    [Fact]
    public void Tile_and_help_do_not_turn_navigation_distance_into_a_gameplay_claim()
    {
        var help = ProbeHelp.Of(DoorWords.CheckId)!;
        foreach (var text in new[] { ProbeNames.Says(DoorWords.CheckId), help.What, help.How })
        {
            Assert.Contains("unconfirmed", text);
            Assert.DoesNotContain("characters cannot walk on", text);
            Assert.DoesNotContain("have nowhere to walk on", text);
        }
        Assert.Contains("does not establish whether characters can walk on", help.How);
        Assert.Contains("normal comparison", help.How);
    }

    [Fact]
    public void Every_row_the_probe_writes_reads_as_a_plain_sentence()
    {
        var rows = Rows();
        Assert.NotEmpty(rows);
        foreach (var (_, summary) in rows) Plain(Say(summary));
    }

    [Theory]
    [InlineData("SdHall01")]
    [InlineData("SdHall24")]
    public void Navigation_readings_cannot_be_presented_as_unusable_arrivals(string cell)
    {
        var s = Say(Row("DOOR-ARRIVAL", cell));
        Assert.Contains("not judged.", s);
        Assert.Contains("Distance from the navmesh does not establish whether characters can walk on", s);
        Assert.DoesNotContain("cannot walk on from where it puts them", s);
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
    {
        var s = Say(Row("DOOR-ARRIVAL", "SdHall02"));
        Assert.Contains(" in SdHall02 from SdA.esp: not judged. Distance from the navmesh", s);
    }

    [Fact]
    public void Another_checks_row_or_an_unknown_shape_gets_no_sentence()
    {
        var any = Rows()[0].Summary;
        Assert.Null(DoorWords.Sentence("geometry.object-overlap", any));
        Assert.Null(DoorWords.Sentence(DoorWords.CheckId, "something else"));
    }

    [Fact]
    public void Historical_distance_rows_preserve_measurements_without_repeating_the_rejected_behavior_claim()
    {
        var said = Say("door 000123:SdA.esp from SdA.esp in Hall; to 000124:SdA.esp in Outside; characters: 259.7 u across and 0 u up from SdB.esp's navmesh; own: 0 u across and 0 u up; across");
        Assert.Contains("An older check measured", said);
        Assert.Contains("260 units", said);
        Assert.Contains("does not establish whether characters can walk on", said);
        Assert.DoesNotContain("cannot walk on from where it puts them", said);
        Plain(said);
    }

    [Fact]
    public void The_check_is_held_with_its_own_sentence_from_the_registry()
    {
        var held = Launcher.Registry().Single(c => c.Id == DoorWords.CheckId);
        Assert.True(held.Held);
        Assert.Equal("the arrival rules still need confirmation in the game", held.HeldReason);
        Assert.Equal(held.HeldReason, new Launcher().WhyNotHere(held));
        Plain(held.HeldReason!);
    }
}
