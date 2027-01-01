using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A quest's note that lost the table it lay on is one problem: the floating-object row lists it and carries the
/// quest check's sentence. Without that row the quest check lists the note itself.</summary>
[Trait("tier", "unit")]
public sealed class QuestObjectRowsTests
{
    const string Note = "000E10:" + FindingsBundle.Other, Said = "Quest 'Read the note' has the objective \"Find the note\", which points at the note.",
                 Pairs = "Quests name 12 pairs of characters or objects in a scene or a routine: 7 clear, 1 pulled apart, 4 not assessed (4 the game fills a role while you play), 0 not applicable.";

    static ConflictFile Quest(params Conflict[] rows) => new("driftprobe", "i", "2027-01-01T00:00:00Z", rows,
        new CoverageLine[] { new(QuestObjectRows.PairsPopulation, 8, new Dictionary<string, long> { ["the game fills a role while you play"] = 4 }, null, Pairs) });
    static Conflict Left(string key = Note, string by = FindingsBundle.Sel) => new(QuestObjectRows.LeftKind, FindingsBundle.Other, by, Said,
        new[] { new ConflictRecord(key, "objective-target", null) }, new[] { new ConflictRecord("000E01:" + FindingsBundle.Other, "quest", "Read the note") });
    static ConflictFile Contact() => new("contactprobe", "i", "2027-01-01T00:00:00Z", new[] { new Conflict("CONTACT", FindingsBundle.Other, FindingsBundle.Sel, "the note rests on nothing",
        new[] { new ConflictRecord(Note, "placed-ref", null, PhysicalState.Holds) }, new[] { new ConflictRecord("000900:" + FindingsBundle.Base, "placed-ref", null) }) });

    static BundleConflicts Read(ConflictFile quest, bool contact, ConflictFile? questWithout = null)
    {
        using var f = new FindingsBundle(variant: "clean");
        f.Add(QuestObjectRows.CheckId, "baseline", questWithout ?? Quest());
        f.Add(QuestObjectRows.CheckId, "candidate-01", quest);
        if (contact) f.Add(QuestObjectRows.ContactCheck, "candidate-01", Contact(), placed: true);
        return BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
    }

    [Fact]
    public void The_note_is_listed_once_as_the_floating_object_with_the_quests_sentence()
    {
        var b = Read(Quest(Left()), contact: true);
        var row = Assert.Single(b.Rows, r => r.RefKey == Note);
        Assert.Equal(Said, row.QuestNote);
        Assert.Equal("the note rests on nothing", row.Summary);                       // the floating row's own sentence and identity stand
        Assert.DoesNotContain(b.Findings, f => f.CheckId == QuestObjectRows.CheckId);
        var check = b.Checks.Single(c => c.CheckId == QuestObjectRows.CheckId);
        Assert.Equal(0, check.Rows);
        Assert.Contains("1 object a quest objective points at is listed under \"Floating objects\"", CheckStatusWords.Rows(check));
    }

    [Fact]
    public void Without_a_floating_row_for_that_object_and_those_mods_the_quest_check_lists_it()
    {
        foreach (var b in new[] { Read(Quest(Left()), contact: false), Read(Quest(Left("000E11:" + FindingsBundle.Other)), contact: true), Read(Quest(Left(by: FindingsBundle.Base)), contact: true) })
        {
            Assert.Equal(Said, Assert.Single(b.Findings, f => f.CheckId == QuestObjectRows.CheckId).Summary);
            Assert.All(b.Rows, r => Assert.Null(r.QuestNote));
            Assert.DoesNotContain("listed under", CheckStatusWords.Rows(b.Checks.Single(c => c.CheckId == QuestObjectRows.CheckId)));
        }
    }

    [Fact]
    public void A_row_the_load_order_has_without_the_mods_joins_nothing()
    {
        var b = Read(Quest(Left()), contact: true, questWithout: Quest(Left()));
        Assert.All(b.Rows, r => Assert.Null(r.QuestNote));
        Assert.DoesNotContain(b.Findings, f => f.CheckId == QuestObjectRows.CheckId);   // counted as the load order's own
    }

    [Fact]
    public void The_check_says_how_many_named_pairs_it_could_judge_and_why_not_the_rest()
    {
        var said = CheckStatusWords.Rows(Read(Quest(), contact: false).Checks.Single(c => c.CheckId == QuestObjectRows.CheckId));
        Assert.Contains("Quests name 12 pairs", said);
        Assert.Contains("4 not assessed (4 the game fills a role while you play)", said);
        Assert.Contains("was not recorded", string.Join(" ", QuestObjectRows.Lines(null, 0)));
    }
}
