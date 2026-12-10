using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 65, question 4 (decided on Piranha's behalf): in free mode the choices that depend on no profile (the view's
/// colours, controls, layers and switches) are kept when they change with no profile open, and restored at the next start;
/// a file that names an instance keeps it when a choice is saved with none open, and a file that cannot be read is never
/// written over. Through the launcher's own save (RememberView, what the app wires to every change) and restore.</summary>
[Collection("palette")]
public class NoProfileChoicesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-noprofile-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NoProfileChoicesTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    [Fact]
    public async Task Choices_changed_with_no_profile_open_are_kept_and_come_back_at_the_next_start()
    {
        var first = new Launcher { SettingsPath = SettingsFile };
        Assert.Null(first.Instance);
        ViewLayers.Choose(Layer.Markers, true);
        Palette.Set(Palette.Role.Navmesh, "#123456");
        ViewGestures.Set(ViewGestures.Act.Undo, "Ctrl+U");
        first.RememberView();
        Assert.Null(first.SettingsNote);
        var kept = LauncherSettings.Load(SettingsFile).Settings;
        Assert.True(kept is not null, "nothing was written with no profile open");
        Assert.Null(kept!.Instance);

        Reset();                                                           // as after a restart
        var next = new Launcher { SettingsPath = SettingsFile };
        Assert.Equal("restored the last session's choices (no profile was open)", await next.RestoreAsync());
        Assert.Null(next.Instance);
        Assert.True(ViewLayers.IsOn(Layer.Markers));
        Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
        Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
    }

    [Fact]
    public async Task A_choice_saved_with_no_profile_open_keeps_the_instance_the_file_names()
    {
        // the file names an instance this machine cannot open (a moved folder): the restore cannot open it, and a choice
        // changed afterwards must not forget it
        var gone = Path.Combine(_root, "moved-instance");
        Assert.Null(LauncherSettings.Save(SettingsFile, new LauncherSettings(gone, "Test Drive", "C:/Game", "X:/Out", null)));
        var l = new Launcher { SettingsPath = SettingsFile };
        Assert.StartsWith("the saved instance could not be opened: ", await l.RestoreAsync());
        Assert.Null(l.Instance);
        ViewChoices.FarGrid = false;
        l.RememberView();
        var kept = LauncherSettings.Load(SettingsFile).Settings!;
        Assert.Equal((gone, "Test Drive", "C:/Game", "X:/Out"), (kept.Instance, kept.Profile, kept.Game, kept.Output));
        Assert.False(kept.View?.FarGrid ?? true);
    }

    // CORRECTED (R21): a file that cannot be read was never written over only with no profile open; opening one wrote a fresh
    // file over it and every saved setting was gone, said nowhere. Now it is never lost: it is kept as
    // workbench-settings.bad.json, said, and then written over; it is never written over when it could not be kept aside.
    // R66: a second bad hand edit replaced the first kept copy, the only copy of the first defaulted section. A kept copy is
    // never replaced: the next goes under the next free name, which is said; the same bad file kept twice is one copy.
    [Fact]
    public void A_second_unreadable_settings_file_never_replaces_the_first_kept_copy()
    {
        foreach (var n in new[] { 1, 2, 3 }) if (File.Exists(LauncherSettings.BadCopy(SettingsFile, n))) File.Delete(LauncherSettings.BadCopy(SettingsFile, n));
        var l = new Launcher { SettingsPath = SettingsFile };
        ViewChoices.PreloadCells = false;
        File.WriteAllText(SettingsFile, "{ not json");
        l.RememberView();
        Assert.EndsWith("the file as it was is kept as 'workbench-settings.bad.json'.", l.SettingsNote);
        File.WriteAllText(SettingsFile, "{ still not json");
        l.RememberView();
        Assert.Equal("{ not json", File.ReadAllText(LauncherSettings.BadCopy(SettingsFile)));
        Assert.Equal("{ still not json", File.ReadAllText(LauncherSettings.BadCopy(SettingsFile, 2)));
        Assert.EndsWith("the file as it was is kept as 'workbench-settings.bad-2.json'.", l.SettingsNote);
        // the same bad file read again is the copy already kept, not a third
        Assert.EndsWith("kept as 'workbench-settings.bad.json'.", LauncherSettings.Load(WriteBack(SettingsFile, "{ not json")).Refusal);
        Assert.False(File.Exists(LauncherSettings.BadCopy(SettingsFile, 3)));
    }

    // R70: a restore that opens a profile from a file with a bad section said it twice: on the Start line and, from the
    // profile opening's write, in SettingsNote. It is said once, on the Start line.
    [Fact]
    public async Task A_restore_says_a_bad_section_once_on_the_start_line()
    {
        foreach (var n in new[] { 1, 2 }) if (File.Exists(LauncherSettings.BadCopy(SettingsFile, n))) File.Delete(LauncherSettings.BadCopy(SettingsFile, n));
        var inst = Path.Combine(_root, "inst"); var game = Path.Combine(_root, "game"); var mods = Path.Combine(_root, "mods"); var profiles = Path.Combine(_root, "profiles");
        Directory.CreateDirectory(Path.Combine(game, "Data")); Directory.CreateDirectory(Path.Combine(mods, "Example")); Directory.CreateDirectory(Path.Combine(profiles, "Test Drive"));
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(profiles, "Test Drive", "modlist.txt"), "+Example" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(inst, "ModOrganizer.ini"), new[] { "[General]", "selected_profile=Test Drive", "[Settings]", $"mod_directory={mods}", $"profiles_directory={profiles}" });
        File.WriteAllText(SettingsFile, System.Text.Json.JsonSerializer.Serialize(new { instance = inst, profile = "Test Drive", game, view = new { snapGrid = "8" } }));
        var l = new Launcher { SettingsPath = SettingsFile };
        var said = await l.RestoreAsync();
        Assert.StartsWith("restored the last session: profile 'Test Drive'", said);   // the profile opened, and wrote
        Assert.Contains("hold a value that could not be read (view.snapGrid), so its section keeps its defaults; the file as it was is kept as 'workbench-settings.bad.json'", said);
        Assert.Null(l.SettingsNote);
        Assert.False(File.Exists(LauncherSettings.BadCopy(SettingsFile, 2)));   // the profile's write kept no second copy (R66)
    }

    // R97: a --bundle start (Program.StartOnBundle, through RestoreChoicesOnly) put what it could not restore on the banner,
    // which the bundle's own banners then wrote over, and never checked the folder could be written. The sentence stays on
    // the settings line, after the folder's.
    [Fact]
    public void A_bundle_start_keeps_what_it_could_not_restore_on_the_settings_line()
    {
        foreach (var n in new[] { 1, 2 }) if (File.Exists(LauncherSettings.BadCopy(SettingsFile, n))) File.Delete(LauncherSettings.BadCopy(SettingsFile, n));
        File.WriteAllText(SettingsFile, System.Text.Json.JsonSerializer.Serialize(new { controls = new { Undo = "Ctrl+U" }, view = new { snapGrid = "8" } }));
        var l = new Launcher { SettingsPath = SettingsFile };
        var said = l.RestoreChoicesOnly();
        Assert.Equal($"the last session's choices were not all restored: the saved settings at '{SettingsFile}' hold a value that could not be read (view.snapGrid), so its section keeps its defaults; the file as it was is kept as 'workbench-settings.bad.json'.", said);
        Assert.Equal(said, l.SettingsNote);
    }

    [Fact]
    public void A_bundle_start_says_a_settings_folder_it_cannot_write()
    {
        var dir = Path.Combine(_root, "locked"); Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, LauncherSettings.FileName);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { controls = new { Undo = "Ctrl+U" } }));
        var info = new DirectoryInfo(dir);
        var sec = info.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        sec.AddAccessRule(deny); info.SetAccessControl(sec);
        try
        {
            var l = new Launcher { SettingsPath = path };
            Assert.Null(l.RestoreChoicesOnly());
            // R27: the colours, controls and view are not kept either, not only the instance, profile and Output Folder
            Assert.Equal("Changes won't be kept: SkyWright can't write to its folder.", l.SettingsNote);   // RS1-3: one short line
            Assert.StartsWith($"SkyWright keeps its settings in '{dir}', which it could not write (", l.SettingsMore);
            Assert.EndsWith("so no setting or choice you change is kept for the next session. Make the folder writable, or run SkyWright from a folder you can write.", l.SettingsMore);
        }
        finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }
    }

    static string WriteBack(string path, string text) { File.WriteAllText(path, text); return path; }

    [Fact]
    public void A_settings_file_that_cannot_be_read_is_kept_aside_and_said_before_it_is_written_over()
    {
        var bad = LauncherSettings.BadCopy(SettingsFile);
        if (File.Exists(bad)) File.Delete(bad);
        File.WriteAllText(SettingsFile, "{ not json");
        var l = new Launcher { SettingsPath = SettingsFile };
        ViewChoices.PreloadCells = false;
        l.RememberView();
        Assert.Equal("{ not json", File.ReadAllText(bad));
        Assert.NotNull(LauncherSettings.Load(SettingsFile).Settings);          // written over with the choices, readable
        Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read (", l.SettingsNote);
        Assert.EndsWith("so nothing was restored; the file as it was is kept as 'workbench-settings.bad.json'.", l.SettingsNote);
        // held open by another program, it cannot be kept aside... is not testable without a lock; one that cannot be read is
        // never written over
        File.WriteAllText(SettingsFile, "{ not json");
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            l.RememberView();                                                      // Q22 (A2): nothing differs from the file, so nothing is outstanding
            Assert.Null(l.NotKept);
            ViewChoices.PreloadCells = true;
            l.RememberView();
            // R70: mid-session the change is what is not saved yet, and the fix is now, not at the next start; RS1-5: the change
            // stays in use and is saved with the next one, so the modder is not told to make it again
            Assert.Equal("Preload cells not saved yet: another program has the settings file open.", l.SettingsNote);
            Assert.Contains($"\nWhy, and what to do: The settings file '{SettingsFile}' could not be read (", l.SettingsMore);
            Assert.EndsWith("Your change is in use now. It is saved with the next change you make after that program closes the file; if you close SkyWright first, it is not kept. Close the program that holds it (another SkyWright?).", l.SettingsMore);
            Assert.DoesNotContain("again", l.SettingsNote + l.SettingsMore);
        }
        Assert.Equal("{ not json", File.ReadAllText(SettingsFile));
        File.Delete(bad);
    }

    /// <summary>R21: a hand edit with one bad value per section ("snapGrid": "8" in the view, a number for a colour) costs
    /// only those sections: the rest is restored, the two are said once, the file is kept aside, and the next write keeps every
    /// section that was read.</summary>
    [Fact]
    public async Task A_bad_value_costs_only_its_own_section_and_the_rest_is_restored_and_kept()
    {
        var bad = LauncherSettings.BadCopy(SettingsFile);
        if (File.Exists(bad)) File.Delete(bad);
        string text = """
            {
              "instance": "X:/gone-instance",
              "profile": "Test Drive",
              "game": "C:/Game",
              "output": "X:/Out",
              "workFolder": null,
              "weather": "area",
              "colours": { "Overlap": 5 },
              "controls": { "Undo": "Ctrl+U" },
              "view": { "snapGrid": "8" }
            }
            """;
        File.WriteAllText(SettingsFile, text);
        var (s, why, safe) = LauncherSettings.Load(SettingsFile);
        Assert.True(safe);
        Assert.Equal($"the saved settings at '{SettingsFile}' hold values that could not be read (colours.Overlap, view.snapGrid), so their sections keep their defaults; the file as it was is kept as 'workbench-settings.bad.json'.", why);
        Assert.Equal(("X:/gone-instance", "Test Drive", "area"), (s!.Instance, s.Profile, s.Weather));
        Assert.Equal("Ctrl+U", s.Controls!["Undo"]);
        Assert.Null(s.Colours);
        Assert.Null(s.View);
        Assert.Equal(text, File.ReadAllText(bad));
        try
        {
            var l = new Launcher { SettingsPath = SettingsFile };
            var said = await l.RestoreAsync();
            Assert.Contains("hold values that could not be read (colours.Overlap, view.snapGrid)", said);   // said on the short line
            ViewChoices.PreloadCells = false;
            l.RememberView();
            var kept = LauncherSettings.Load(SettingsFile);
            Assert.Null(kept.Refusal);
            Assert.Equal(("X:/gone-instance", "Test Drive", "area"), (kept.Settings!.Instance, kept.Settings.Profile, kept.Settings.Weather));
            Assert.Equal("Ctrl+U", kept.Settings.Controls!["Undo"]);
        }
        finally { WeatherChoice.Set(null); File.Delete(bad); }
    }
}
