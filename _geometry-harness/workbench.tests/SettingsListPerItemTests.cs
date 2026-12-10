using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1b-2: after a start that could not read the settings file (held by another program), the merge that takes the
/// file's choices back kept a list-valued choice (the marker kinds and the LOD kinds switched off) as one entry: hiding one
/// marker kind wrote that kind alone, and every kind the file had hidden was drawn again. Now each item the modder touched
/// keeps the state he left it in and every other item is the file's, matched as the settings reader matches them (marker
/// kinds by name in any case; LOD kinds by name trimmed, in any case). Through the app's own start (RestoreAsync) on a real
/// file held with FileShare.None, the switches' own setters with the app's own wiring (Program.RememberViewChoice on
/// ViewChoices.Changed, which every toolbar handler reaches through them), and the file as written after the release.</summary>
[Collection("palette")]
public class SettingsListPerItemTests : IDisposable
{
    // under the temp folder (a test run may point TEMP at a scratch folder); never the app's own settings file
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-list-item-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public SettingsListPerItemTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    // the marker kinds of the cases: A, B and C hidden in the file, D shown
    const string A = "DoorMarker", B = "HeadingMarker", C = "XMarker", D = "XMarkerHeading";

    /// <summary>The last session, through the app's own save: A, B and C hidden, tree LOD hidden, scans report everything.</summary>
    void LastSession()
    {
        var last = new Launcher { SettingsPath = SettingsFile };
        Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(last.SettingsPath));
        foreach (var k in new[] { A, B, C }) ViewLayers.ChooseMarkerKind(k, false);
        ViewLayers.Choose(ViewLayers.LodKind.Trees, false);
        last.SetReport(ReportMode.Everything);
        Reset();
        var v = LauncherSettings.Load(SettingsFile).Settings!.View!;                 // what the fixture really holds
        Assert.Equal(new[] { A, B, C }, v.MarkerKindsOff);
        Assert.Equal(new[] { "trees" }, v.LodKindsOff);
    }

    /// <summary>The app's own start with the file held, the <paramref name="held"/> changes made while it is still held (not
    /// saved), then the release and the next change (the report choice); the file as then written.</summary>
    ViewSettings? Session(Action held)
    {
        ViewSettings? after = null;
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;               // as the app's start wires it
            try
            {
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                var before = File.ReadAllText(SettingsFile);
                using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var start = Shell.Launcher.RestoreAsync();
                    Assert.True(start.IsCompleted);
                    Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read (", start.Result);
                    Assert.Empty(ViewLayers.MarkerKindsOffNow);                       // nothing restored
                    held();
                }
                Assert.Equal(before, File.ReadAllText(SettingsFile));                // nothing was written while held
                Shell.Launcher.SetReport(ReportMode.Everything);                      // the next change, after the release
                after = LauncherSettings.Load(SettingsFile).Settings!.View;
            }
            catch (Exception ex) { failed = ex; }
            finally { ViewChoices.Changed -= Workbench.Program.RememberViewChoice; Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
        return after;
    }

    static void Hide(string kind) => ViewLayers.ChooseMarkerKind(kind, false);
    static void Show(string kind) => ViewLayers.ChooseMarkerKind(kind, true);

    /// <summary>The file's marker kinds and the session's agree.</summary>
    static void Kinds(string[] hidden, ViewSettings? v)
    {
        Assert.Equal(hidden, v?.MarkerKindsOff ?? new List<string>());
        foreach (var k in new[] { A, B, C, D }) Assert.Equal(!hidden.Contains(k), ViewLayers.MarkerKindOn(k));
    }

    [Fact]
    public void A_kind_hidden_after_a_held_start_is_added_to_the_saved_kinds()
    {
        LastSession();
        var v = Session(() => Hide(D));
        Kinds(new[] { A, B, C, D }, v);
        Assert.Equal(new[] { "trees" }, v?.LodKindsOff);
    }

    [Fact]
    public void A_saved_kind_hidden_and_shown_again_after_a_held_start_is_shown()
    {
        LastSession();
        var v = Session(() => { Hide(A); Show(A); });
        Kinds(new[] { B, C }, v);
    }

    [Fact]
    public void A_kind_hidden_and_shown_again_after_a_held_start_leaves_the_saved_kinds()
    {
        LastSession();
        var v = Session(() => { Hide(D); Show(D); });
        Kinds(new[] { A, B, C }, v);
    }

    [Fact]
    public void A_saved_kind_shown_and_hidden_again_after_a_held_start_stays_hidden()
    {
        LastSession();
        var v = Session(() => { Hide(A); Show(A); Hide(A); });
        Kinds(new[] { A, B, C }, v);
    }

    [Fact]
    public void Both_lists_touched_in_one_session_each_keep_the_saved_items()
    {
        LastSession();
        var v = Session(() => { Hide(D); ViewLayers.Choose(ViewLayers.LodKind.Water, false); });
        Kinds(new[] { A, B, C, D }, v);
        Assert.Equal(new[] { "trees", "water" }, v?.LodKindsOff);
        Assert.False(ViewLayers.IsOn(ViewLayers.LodKind.Trees));
        Assert.False(ViewLayers.IsOn(ViewLayers.LodKind.Water));
    }

    /// <summary>Q18: an item is matched as the settings reader matches it. A file written by hand names a marker kind in
    /// another case and a LOD kind with spaces; the reader takes both. The modder hides and shows each again: they are shown.</summary>
    [Fact]
    public void Kinds_are_matched_as_the_reader_matches_them_in_any_case_and_trimmed()
    {
        File.WriteAllText(SettingsFile, "{\n  \"report\": \"everything\",\n  \"view\": {\n    \"markerKindsOff\": [\"doormarker\", \"" + B + "\"],\n    \"lodKindsOff\": [\" Trees \", \"water\"]\n  }\n}");
        var read = LauncherSettings.Load(SettingsFile).Settings!.View!;                // what the fixture really holds
        Assert.Equal(new[] { "doormarker", B }, read.MarkerKindsOff);
        Assert.Equal(new[] { " Trees ", "water" }, read.LodKindsOff);
        var v = Session(() =>
        {
            Hide(A); Show(A);
            ViewLayers.Choose(ViewLayers.LodKind.Trees, false); ViewLayers.Choose(ViewLayers.LodKind.Trees, true);
        });
        Kinds(new[] { B }, v);
        Assert.Equal(new[] { "water" }, v?.LodKindsOff);
        Assert.True(ViewLayers.IsOn(ViewLayers.LodKind.Trees));
    }

    /// <summary>Q18: an empty list in the file and no list at all are both "nothing hidden", as the reader takes them.</summary>
    [Fact]
    public void An_empty_or_absent_saved_list_takes_the_kinds_hidden_after_a_held_start()
    {
        File.WriteAllText(SettingsFile, "{\n  \"report\": \"everything\",\n  \"view\": {\n    \"markerKindsOff\": [],\n    \"lodKindsOff\": null,\n    \"farGrid\": false\n  }\n}");
        var read = LauncherSettings.Load(SettingsFile).Settings!.View!;                // what the fixture really holds
        Assert.Equal(Array.Empty<string>(), read.MarkerKindsOff);
        Assert.Null(read.LodKindsOff);
        var v = Session(() => { Hide(D); Hide(C); Show(C); ViewLayers.Choose(ViewLayers.LodKind.Water, false); });
        Kinds(new[] { D }, v);
        Assert.Equal(new[] { "water" }, v?.LodKindsOff);
        Assert.False(v?.FarGrid);                                                       // the rest of the file is back
    }
}
