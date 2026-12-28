using System.IO;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The saved access findings are listed only as the verdict on their folder allows: this version's own file where the verdict names that very file, the verdict's sentences where another version wrote it, and otherwise one sentence that says why nothing is listed and
/// what to try. Every case opens the folder as the app does (<see cref="BundleConflicts.Read"/>) and reads the lines of the list.</summary>
public class AccessVerdictTests
{
    const string FindingsNotVerified = "SkyWright could not verify the saved access findings file, so it hid the NPC and player access findings. Scanning the same mods again may help.",
                 AnswersNotMatched = "SkyWright could not match the saved answers to the earlier scan's warnings to the files it verified, so it hid them. Scanning again with that earlier scan selected may help.",
                 FindingsNotRecorded = "The check of these results did not record which version of SkyWright wrote the saved access findings file or which file it confirmed, so SkyWright hid the NPC and player access findings. Open this scan with the latest SkyWright and its matching tools.",
                 AnswersNotRecorded = "The check of these results did not record whether the saved answers to the earlier scan's warnings agree with this scan, so SkyWright hid those answers. Open this scan with the latest SkyWright and its matching tools.";
    const string NoEarlierFile = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format, counts and states of the saved answers.",
                 NoEarlierFileOrLinks = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format and states of the answers. The answers do not say which warning each belongs to, so SkyWright could not verify the counts for each warning.";
    const string ScanAgain = "Scanning", Update = "latest SkyWright", Whose = "Whose sentences the findings are.", WhoseAnswers = "Whose sentences the answers are.", Old = "The earlier change no longer blocks the way there, says an older version.";

    static readonly AccessFilter Hall = new(AccessSaved.Hall, null);
    static readonly AccessFilter?[] WithAndWithoutFilter = [null, Hall];

    /// <summary>A results folder with both checks' findings and the answers to an earlier scan, both saved in an older version's sentences.</summary>
    static FindingsBundle Older()
    {
        var f = AccessSaved.Bundle(Reworded(AccessJoinFile.Write(AccessSaved.Both())));
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), Reworded(AccessJoinFile.WriteRecheck(AccessSaved.Recheck())));
        return f;
    }

    // the sentences an older version wrote otherwise: a warning's title, and every answer
    static string Reworded(string text)
    {
        var n = JsonNode.Parse(text)!;
        if (n["join"] is { } join) join["warnings"]![0]!["words"]!["title"] = Old;
        else foreach (var x in n["recheck"]!["members"]!.AsArray().Concat(n["recheck"]!["warnings"]!.AsArray())) x!["words"] = Old;
        return n.ToJsonString();
    }

    static string[] Lines(AccessView v, AccessFilter? filter = null) => [.. AccessLines.Of(v, new HashSet<string>(), filter: filter).Select(l => l.Text)];
    static string[] Lines(FindingsBundle f, AccessFilter? filter = null) => Lines(AccessSaved.OpenAsJudged(f).In(ReportMode.LoadOrder).Access!, filter);

    /// <summary>The lines of both checks' findings in this version's sentences, without the heading; and of the answers.</summary>
    static string[] Findings(AccessFilter? filter = null) => Lines(AccessRows.Of(AccessSaved.Both()), filter)[1..];
    static string[] Answers() => Lines(AccessRows.Of(AccessSaved.Both()) with { Recheck = AccessSaved.Recheck().Recheck })[(1 + Findings().Length)..];

    static JsonObject AnotherWriter(FindingsBundle f)
    {
        var said = AccessSaved.SameWriter(f);
        said["writer"] = "another";
        said["results"] = new JsonObject { ["notice"] = Whose, ["display"] = JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both())) };
        said["recheck"] = new JsonObject { ["lines"] = new JsonArray(), ["notice"] = WhoseAnswers, ["display"] = JsonNode.Parse(AccessJoinFile.WriteRecheck(AccessSaved.Recheck())) };
        return said;
    }

    static void Lists(FindingsBundle f, string never, Func<AccessFilter?, string[]> want)
    {
        foreach (var filter in WithAndWithoutFilter)
        {
            var lines = Lines(f, filter);
            Assert.Equal([AccessLines.Heading, .. want(filter)], lines);
            Assert.DoesNotContain(lines, t => t.Contains(never, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>An older verifier passes the folder and says nothing of who wrote the findings: a clearance saved there is not listed, and the other checks' findings are.</summary>
    [Fact]
    public void An_older_verdict_that_passes_lists_no_saved_access_sentence_and_names_what_is_missing()
    {
        using var f = Older(); AccessSaved.Verdict(f, null);
        Lists(f, ScanAgain, _ => [FindingsNotRecorded]);
        Assert.NotEmpty(AccessSaved.OpenAsJudged(f).Findings);
    }

    [Theory]
    [InlineData("no writer"), InlineData("a writer of no known name"), InlineData("no files"), InlineData("no findings file named"), InlineData("a notice alone"), InlineData("the findings without a notice"), InlineData("this version with a notice")]
    public void A_verdict_that_leaves_out_part_of_what_it_found_lists_no_finding(string which)
    {
        using var f = Older(); var said = which == "this version with a notice" ? AccessSaved.SameWriter(f) : AnotherWriter(f);
        switch (which)
        {
            case "no writer": said.Remove("writer"); break;
            case "a writer of no known name": said["writer"] = "newer"; break;
            case "no files": said.Remove("files"); break;
            case "no findings file named": said["files"]!.AsObject().Remove("join"); break;
            case "a notice alone": said["results"]!.AsObject().Remove("display"); break;
            case "the findings without a notice": said["results"]!.AsObject().Remove("notice"); break;
            default: said["results"] = new JsonObject { ["notice"] = Whose }; break;
        }
        AccessSaved.Verdict(f, said);
        Lists(f, ScanAgain, _ => [FindingsNotRecorded]);
    }

    [Theory]
    [InlineData("another path", true), InlineData("changed", true), InlineData("gone", true), InlineData("another path", false), InlineData("changed", false), InlineData("gone", false)]
    public void Findings_that_are_not_the_file_that_was_checked_are_hidden_with_their_answers(string which, bool own)
    {
        using var f = Older(); var said = own ? AccessSaved.SameWriter(f) : AnotherWriter(f); string path = AccessJoinFile.PathIn(f.Dir);
        if (which == "another path") said["files"]!["join"]!["path"] = "enrichment/access-join/other.json";
        AccessSaved.Verdict(f, said);
        if (which == "changed") File.AppendAllText(path, " "); else if (which == "gone") File.Delete(path);
        Lists(f, Update, _ => [FindingsNotVerified]);
    }

    [Fact]
    public void Findings_by_another_version_are_listed_in_the_verdicts_sentences_under_its_notice()
    {
        using var f = Older(); AccessSaved.Verdict(f, AnotherWriter(f));
        Lists(f, Old, filter => [Whose, .. Findings(filter), WhoseAnswers, .. filter is null ? Answers() : []]);
    }

    [Fact]
    public void This_versions_own_file_is_listed_as_it_was_saved()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), AccessJoinFile.WriteRecheck(AccessSaved.Recheck()));
        AccessSaved.Verdict(f, AccessSaved.SameWriter(f));
        Lists(f, Update, filter => [.. Findings(filter), .. filter is null ? Answers() : []]);
    }

    /// <summary>The verdict is a current one and the answers in the folder are not among the files it checked, or no longer those: the findings stay.</summary>
    [Theory]
    [InlineData("not named"), InlineData("another path"), InlineData("changed"), InlineData("gone")]
    public void Answers_that_are_not_a_file_that_was_checked_are_hidden_and_the_findings_stay(string which)
    {
        using var f = Older(); File.WriteAllText(AccessJoinFile.PathIn(f.Dir), AccessJoinFile.Write(AccessSaved.Both()));
        var said = AccessSaved.SameWriter(f); string path = AccessJoinFile.RecheckPathIn(f.Dir);
        if (which == "not named") said["files"]!.AsObject().Remove("recheck"); else if (which == "another path") said["files"]!["recheck"]!["path"] = "enrichment/access-join/other.json";
        AccessSaved.Verdict(f, said);
        if (which == "changed") File.AppendAllText(path, " "); else if (which == "gone") File.Delete(path);
        Lists(f, Update, filter => [.. Findings(filter), AnswersNotMatched]);
    }

    [Theory]
    [InlineData("nothing"), InlineData("a notice alone"), InlineData("the answers without a notice")]
    public void Answers_the_verdict_does_not_speak_for_are_hidden_and_the_findings_stay(string which)
    {
        using var f = Older(); var said = AnotherWriter(f);
        if (which == "nothing") said.Remove("recheck"); else said["recheck"]!.AsObject().Remove(which == "a notice alone" ? "display" : "notice");
        AccessSaved.Verdict(f, said);
        Lists(f, ScanAgain, filter => [Whose, .. Findings(filter), AnswersNotRecorded]);
    }

    /// <summary>The earlier scan's file is not in the folder: only what was not checked is said, whoever wrote the answers and whatever else the verdict holds.</summary>
    [Theory]
    [InlineData(NoEarlierFile, true), InlineData(NoEarlierFileOrLinks, true), InlineData(NoEarlierFile, false), InlineData(NoEarlierFileOrLinks, false)]
    public void Answers_that_could_not_be_checked_are_replaced_by_the_verdicts_sentence_whatever_else_it_holds(string why, bool own)
    {
        using var f = Older(); if (own) File.WriteAllText(AccessJoinFile.PathIn(f.Dir), AccessJoinFile.Write(AccessSaved.Both()));
        var said = own ? AccessSaved.SameWriter(f) : AnotherWriter(f);
        if (own) said["recheck"] = new JsonObject { ["lines"] = new JsonArray(), ["notChecked"] = why }; else said["recheck"]!["notChecked"] = why;
        AccessSaved.Verdict(f, said);
        Lists(f, Old, filter => [.. own ? Array.Empty<string>() : [Whose], .. Findings(filter), why]);
    }

    /// <summary>A scan of another format: one sentence and nothing else, whatever else the verifier found, and no list.</summary>
    [Fact]
    public void A_scan_by_another_version_gives_that_sentence_alone()
    {
        using var f = Older(); AccessSaved.Verdict(f, null);
        var v = JsonNode.Parse(File.ReadAllText(f.Verify))!; v["bundle"]!["structurallyValid"] = false;
        const string sentence = "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again.";
        v["bundle"]!["defects"] = new JsonArray(new JsonObject { ["kind"] = "another", ["path"] = "plan.json", ["detail"] = "something else" },
            new JsonObject { ["kind"] = "access-join-version", ["path"] = AccessJoinFile.BundleFile, ["detail"] = sentence });
        File.WriteAllText(f.Verify, v.ToJsonString());
        Assert.Equal(sentence, Assert.Throws<InvalidOperationException>(() => AccessSaved.OpenAsJudged(f)).Message);
    }

    /// <summary>A folder the verifier refuses opens as nothing at all, whatever its verdict holds of the access checks: the one sentence says what it found.</summary>
    [Fact]
    public void A_refused_folder_gives_its_one_sentence_and_no_list()
    {
        using var f = Older(); AccessSaved.Verdict(f, AnotherWriter(f));
        var v = JsonNode.Parse(File.ReadAllText(f.Verify))!; v["bundle"]!["structurallyValid"] = false;
        v["bundle"]!["defects"] = new JsonArray(new JsonObject { ["kind"] = "access-join-content", ["path"] = AccessJoinFile.BundleFile, ["detail"] = "what the verifier found" });
        File.WriteAllText(f.Verify, v.ToJsonString());
        var refused = Assert.Throws<InvalidOperationException>(() => AccessSaved.OpenAsJudged(f));
        Assert.Contains("what the verifier found", refused.Message); Assert.DoesNotContain(Old, refused.Message);
    }

    /// <summary>A comparison with an earlier scan was asked for and refused, so no answers were written: the reason is said beside this scan's findings, and nothing is said to be fixed. Without a request nothing of it is said.</summary>
    [Theory]
    [InlineData("The earlier scan's saved access findings are damaged or contradict themselves, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan."),
     InlineData("SkyWright could not read the earlier scan's saved access findings, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan."),
     InlineData("The NPC and player checks of the earlier scan did not measure the same thing, so nothing was compared with that scan and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan."),
     InlineData("The earlier scan was made by another version of SkyWright, and this version cannot use it, so nothing was compared with it and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan."),
     InlineData(null)]
    public void A_comparison_that_was_asked_for_and_refused_is_said_beside_the_findings(string? why)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both())); var said = AccessSaved.SameWriter(f);
        if (why is not null) said["recheck"] = new JsonObject { ["lines"] = new JsonArray(), ["notChecked"] = why };
        AccessSaved.Verdict(f, said);
        Assert.Null(AccessSaved.OpenAsJudged(f).In(ReportMode.LoadOrder).Access!.Recheck);
        Lists(f, "works again", filter => [.. Findings(filter), .. why is null ? Array.Empty<string>() : [why]]);
    }

    [Fact]
    public void Answers_beside_no_findings_file_are_never_listed()
    {
        using var f = Older(); AccessSaved.Verdict(f, null); File.Delete(AccessJoinFile.PathIn(f.Dir));
        var lines = Lines(f);
        Assert.Equal(2, lines.Length); Assert.Contains("does not exist", lines[1]);
    }
}
