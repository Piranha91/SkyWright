using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Saved results whose plan does not lead to the load order file they were made from: they open with every warning they
/// hold, nothing ends the app, and the lists say that nothing in them can be checked again and what to try.</summary>
[Collection("Shell")]
public sealed class AccessIncompletePlanTests
{
    const string Arm = "candidate-01";

    static FindingsBundle Results(string candidate)
    {
        var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.NpcOnly()), playerRan: false);
        var path = Path.Combine(f.Dir, "plan.json");
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        var arm = plan["arms"]!.AsArray().Single(a => (string)a!["armId"]! == Arm)!.AsObject();
        if (candidate != "missing") arm["candidateFile"] = candidate == "null" ? null : candidate == "number" ? 7 : JsonValue.Create(candidate);
        File.WriteAllText(path, plan.ToJsonString());
        return f;
    }

    static void SaysWhatAndWhatToTry(string said, string candidate)
    {
        Assert.Contains("cannot be checked again after a fix", said);
        Assert.Contains("scan again", said);
        Assert.Contains(candidate == "gone.json" ? "gone.json" : "plan.json", said);
        Assert.Equal(1, said.Split(". ").Length);                   // one sentence
        Assert.EndsWith(".", said);
    }

    [Theory, InlineData("missing"), InlineData("null"), InlineData("number"), InlineData("gone.json")]
    public void Asking_for_the_load_order_file_is_refused_in_one_sentence_and_the_undo_button_is_not_offered(string candidate)
    {
        using var f = Results(candidate);
        var target = new WriteTarget(f.Root, "Default", Path.Combine(f.Root, "Data"));
        var desk = new RepairDesk(() => (BundleConflicts.CandidateFile(f.Dir, Arm), target, "navownprobe", f.Root), _ => throw new InvalidOperationException("no writer here"));
        var ended = Record.Exception(() => desk.Made);                // what the Other issues tab asks for as it is drawn
        Assert.True(ended is null, "drawing the Other issues tab ended with " + ended);
        Assert.Null(desk.Made);
        SaysWhatAndWhatToTry(Assert.IsType<InvalidOperationException>(Record.Exception(() => BundleConflicts.CandidateFile(f.Dir, Arm))).Message, candidate);
        var (label, missing) = Workbench.Program.SceneOrder(f.Dir, Arm, []);
        Assert.Equal("the bundle's profile", label);
        SaysWhatAndWhatToTry(missing!, candidate);
    }

    [Theory, InlineData("missing"), InlineData("null"), InlineData("number"), InlineData("gone.json"), InlineData("there")]
    public void The_window_lists_the_warnings_and_says_that_nothing_can_be_checked_again_when_opened_and_opened_again(string candidate)
    {
        using var f = Results(candidate == "there" ? "candidate-01.json" : candidate);
        if (candidate == "there") { Directory.CreateDirectory(Path.Combine(f.Dir, "candidates")); File.WriteAllText(Path.Combine(f.Dir, "candidates", "candidate-01.json"), "{}"); }
        T? Field<T>(string name) where T : class => (T?)typeof(Shell).GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.GetValue(null);
        for (int time = 0; time < 2; time++)
        {
            var opened = AccessSaved.Open(f).In(ReportMode.LoadOrder);
            Assert.Equal(3, opened.Access!.Warnings.Count);
            Assert.Null(opened.Access.Recheck);
            Exception? failed = null; var said = new List<(bool Shown, string Text)>(); int warnings = 0;
            ShellCollection.Ui.Value.Invoke(() =>
            {
                var before = (Shell.Bundle, Shell.Ranked, Shell.Findings);
                try
                {
                    Shell.Bundle = opened; Shell.Ranked = []; Shell.Findings = [];
                    Shell.FillConflicts(); Shell.FillFindings();
                    warnings = Field<ListBox>("ConflictList")!.Items.OfType<ListBoxItem>().Count(i => i.Tag is AccessLine { Kind: AccessLineKind.Warning });
                    foreach (var name in new[] { "ConflictsNotAgain", "FindingsNotAgain" })
                        said.Add(Field<TextBlock>(name) is { } line ? (line.Visibility == Visibility.Visible, line.Text) : (false, ""));
                }
                catch (Exception ex) { failed = ex; }
                finally { (Shell.Bundle, Shell.Ranked, Shell.Findings) = before; Shell.FillConflicts(); Shell.FillFindings(); }
            });
            Assert.True(failed is null, "the results did not draw: " + failed);
            Assert.Equal(3, warnings);
            Assert.All(said, s => Assert.Equal(candidate != "there", s.Shown));
            if (candidate != "there") Assert.All(said, s => SaysWhatAndWhatToTry(s.Text, candidate));
        }
    }
}
