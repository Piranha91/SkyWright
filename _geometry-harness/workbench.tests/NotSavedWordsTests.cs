using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1b-4 and RS1b-9: a change not saved yet said two sentences on its line, the second ("Your change is kept and
/// saved with your next one once it is closed.", "It is saved with your next change.") true only if the modder makes another
/// change after the other program lets go, and "kept" for a change only in use now. The line is now its first sentence; when
/// it is saved, and that closing SkyWright first loses it, is behind its "?". A settings file marked read-only in a writable
/// folder was told to make its folder writable. Through the launcher's own write of a change (RememberView), on a real file.</summary>
[Collection("palette")]
public sealed class NotSavedWordsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-not-saved-words-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NotSavedWordsTests() { Directory.CreateDirectory(_root); ViewChoices.FromSettings(null); }
    public void Dispose()
    {
        ViewChoices.FromSettings(null);
        if (File.Exists(SettingsFile)) File.SetAttributes(SettingsFile, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A launcher whose file holds the last session (written by its own save), then a view change written.</summary>
    Launcher Saved()
    {
        var l = new Launcher { SettingsPath = SettingsFile };
        Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(l.SettingsPath));
        Assert.Null(l.SetReport(ReportMode.Everything));
        Assert.True(File.Exists(SettingsFile));
        return l;
    }

    const string After = " It is saved with the next change you make after ";
    const string Lost = "; if you close SkyWright first, it is not kept.";

    [Fact]
    public void A_change_while_another_program_holds_the_file_says_one_sentence_and_the_rest_behind_the_question_mark()
    {
        var l = Saved();
        KeptNote? said;
        ViewChoices.FarGrid = false;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) said = l.RememberView();
        Assert.Equal("Not saved yet: another program has the settings file open.", said?.Line);
        Assert.Contains("Your change is in use now." + After + "that program closes the file" + Lost, said?.More);
        Assert.DoesNotContain("kept", said!.Line, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Far grid not saved yet: " + said.Line["Not saved yet: ".Length..], l.SettingsNote);   // the Start line: the one fact, named (SC-5)
    }

    [Fact]
    public void A_change_written_while_another_program_reads_the_file_says_one_sentence_and_the_rest_behind_the_question_mark()
    {
        var l = Saved();
        KeptNote? said;
        ViewChoices.FarGrid = false;
        // the other program lets SkyWright read the file but not replace it
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read)) said = l.RememberView();
        Assert.Equal("Not saved yet: another program has the settings file open.", said?.Line);
        Assert.EndsWith("so this change is not saved yet. It is in use now." + After + "that program lets go of the file" + Lost, said?.More);
        Assert.DoesNotContain("kept", said!.Line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_settings_file_marked_read_only_is_told_to_clear_the_mark_not_to_make_its_folder_writable()
    {
        var l = Saved();
        File.SetAttributes(SettingsFile, FileAttributes.ReadOnly);
        ViewChoices.FarGrid = false;
        var said = l.RememberView();
        Assert.Equal("This change is not kept for next time: SkyWright can't save its settings.", said?.Line);
        Assert.StartsWith($"The settings file '{SettingsFile}' could not be written (", said?.More);
        Assert.EndsWith("). The file is marked read-only: clear that mark in its properties, or remove the file.", said?.More);
    }
}
