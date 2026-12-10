using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 65: the 3D view's choices that do not depend on a scene are kept in the settings file and read back after
/// a restart, by one owner (<see cref="ViewChoices"/>). One test per group (the layers and their options; the switches), the
/// file left without a view entry when all are the defaults, an entry that names nothing said once, a change said once and
/// a read said never, and the launcher's real restore path.</summary>
[Collection("palette")]
public class ViewChoicesTests
{
    static (LauncherSettings S, string Path, string Dir) File0()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return (new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null), Path.Combine(dir, LauncherSettings.FileName), dir);
    }

    /// <summary>As after a restart: the file written now, every choice back to its default, then the file read.</summary>
    static string? Restart(string path, LauncherSettings s)
    {
        Assert.Null(LauncherSettings.Save(path, s with { View = ViewChoices.ToSettings() }));
        ViewChoices.FromSettings(null);
        return ViewChoices.FromSettings(LauncherSettings.Load(path).Settings!.View);
    }

    [Fact]
    public void The_layers_their_options_and_the_marker_and_LOD_kinds_survive_a_restart()
    {
        var (s, path, dir) = File0();
        try
        {
            ViewChoices.FromSettings(null);
            Assert.Null(ViewChoices.ToSettings());
            Assert.Null(LauncherSettings.Save(path, s with { View = ViewChoices.ToSettings() }));
            Assert.DoesNotContain("\"view\"", File.ReadAllText(path), StringComparison.Ordinal);   // the defaults write nothing

            ViewLayers.Choose(Layer.Markers, true);
            ViewLayers.Choose(Layer.Statics, false);
            ViewLayers.Choose(LayerOption.Fence, true);
            ViewLayers.Choose(LayerOption.PlaneSolid, true);
            ViewLayers.Choose(LayerOption.PlaneThrough, false);
            ViewLayers.ChooseMarkerKind("XMarker", false);
            ViewLayers.LodOn = false;
            ViewLayers.Choose(ViewLayers.LodKind.Trees, false);
            Assert.Null(Restart(path, s));
            Assert.Contains("\"borders.fence\": true", File.ReadAllText(path), StringComparison.Ordinal);

            Assert.True(ViewLayers.IsOn(Layer.Markers));
            Assert.False(ViewLayers.IsOn(Layer.Statics));
            Assert.True(ViewLayers.IsOn(Layer.Terrain));                  // untouched: still its default
            Assert.True(ViewLayers.IsOn(LayerOption.Fence));
            Assert.False(ViewLayers.IsOn(LayerOption.Through));
            Assert.True(ViewLayers.IsOn(LayerOption.PlaneSolid));
            Assert.False(ViewLayers.IsOn(LayerOption.PlaneThrough));
            Assert.False(ViewLayers.MarkerKindOn("XMarker"));
            Assert.True(ViewLayers.MarkerKindOn("HeadingMarker"));
            Assert.False(ViewLayers.LodOn);
            Assert.False(ViewLayers.IsOn(ViewLayers.LodKind.Trees));
            Assert.True(ViewLayers.IsOn(ViewLayers.LodKind.Water));
        }
        finally { ViewChoices.FromSettings(null); Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Draw_through_the_snap_the_frame_rate_and_the_cell_switches_survive_a_restart()
    {
        var (s, path, dir) = File0();
        try
        {
            ViewChoices.FromSettings(null);
            ViewState.ThroughChoice = false;
            ViewChoices.ChooseSnap("grid 32");
            ViewChoices.ChooseSnap("turn 15°");                            // a turn step keeps the grid step
            bool fps = !FrameStats.ShowByDefault;
            ViewChoices.FrameRate = fps;
            ViewChoices.FarGrid = false;
            ViewChoices.FollowCamera = false;
            ViewChoices.PreloadCells = false;
            Assert.Null(Restart(path, s));

            Assert.False(ViewState.ThroughChoice);
            Assert.Equal(32f, ViewChoices.SnapGrid);
            Assert.Equal(15f, ViewChoices.SnapTurn);
            // R26: what a new scene's snap list shows is both steps, not the grid step alone (the turn step snapped unseen)
            Assert.Equal("grid 32, turn 15°", ViewChoices.SnapList[ViewChoices.SnapIndex()]);
            Assert.Equal(fps, ViewChoices.FrameRate);
            Assert.False(ViewChoices.FarGrid);
            Assert.False(ViewChoices.FollowCamera);
            Assert.False(ViewChoices.PreloadCells);

            ViewChoices.ChooseSnap("no snap");
            Assert.Equal((0f, 0f), (ViewChoices.SnapGrid, ViewChoices.SnapTurn));
            Assert.Equal(0, ViewChoices.SnapIndex());
        }
        finally { ViewChoices.FromSettings(null); Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_change_is_said_once_a_repeat_or_a_read_never_and_a_bad_entry_keeps_its_default_in_one_sentence()
    {
        int told = 0;
        void Count() => told++;
        ViewChoices.FromSettings(null);
        ViewChoices.Changed += Count;
        try
        {
            ViewLayers.Choose(Layer.Grass, false); ViewLayers.Choose(Layer.Grass, false);
            ViewChoices.FarGrid = false; ViewChoices.FarGrid = false;
            ViewState.ThroughChoice = false;
            ViewChoices.ChooseSnap("grid 8"); ViewChoices.ChooseSnap("grid 8");
            Assert.Equal(4, told);

            var said = ViewChoices.FromSettings(new ViewSettings
            {
                Layers = new() { ["sparkles"] = true, ["water"] = false },
                Options = new() { ["planes.wobble"] = true },
                LodKindsOff = new() { "grass" },
                SnapGrid = 7, SnapTurn = 45,
            });
            Assert.Equal(4, told);                                          // reading the file is not a change to keep
            Assert.Equal("the settings file's 3D view choices could not all be used ('sparkles' names no layer; 'planes.wobble' names no "
                       + "layer option; 'grass' names no kind of distant LOD; a snap grid of 7 is not in the snap list), so those keep their default.", said);
            Assert.False(ViewLayers.IsOn(Layer.Water));                     // the good ones are used
            Assert.Equal((0f, 45f), (ViewChoices.SnapGrid, ViewChoices.SnapTurn));
            Assert.True(ViewLayers.IsOn(Layer.Grass));                      // a read starts from the defaults
            Assert.True(ViewChoices.FarGrid);
        }
        finally { ViewChoices.Changed -= Count; ViewChoices.FromSettings(null); }
    }

    /// <summary>Through the real path: the launcher's restore takes the file's view choices, says one it could not use, and
    /// the settings it writes back keep the good ones.</summary>
    [Fact]
    public async Task The_launchers_restore_takes_the_saved_view_choices_and_writes_them_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-view-restore-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(root, "inst"); var game = Path.Combine(root, "game"); var mods = Path.Combine(root, "mods"); var profiles = Path.Combine(root, "profiles");
        Directory.CreateDirectory(Path.Combine(game, "Data")); Directory.CreateDirectory(Path.Combine(mods, "Example")); Directory.CreateDirectory(Path.Combine(profiles, "Test Drive"));
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(profiles, "Test Drive", "modlist.txt"), "+Example\n");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), $"[General]\nselected_profile=Test Drive\n[Settings]\nmod_directory={mods}\nprofiles_directory={profiles}\n");
        var path = Path.Combine(root, LauncherSettings.FileName);
        try
        {
            ViewChoices.FromSettings(null);
            Assert.Null(LauncherSettings.Save(path, new LauncherSettings(inst, "Test Drive", game, null, null,
                View: new ViewSettings { Layers = new() { ["markers"] = true, ["sparkles"] = true }, SnapGrid = 128, FollowCamera = false })));
            var said = await new Launcher { SettingsPath = path }.RestoreAsync();
            Assert.Equal("restored the last session: profile 'Test Drive'; the settings file's 3D view choices could not all be used ('sparkles' names no layer), so that one keeps its default", said);
            Assert.True(ViewLayers.IsOn(Layer.Markers));
            Assert.Equal(128f, ViewChoices.SnapGrid);
            Assert.False(ViewChoices.FollowCamera);
            var back = LauncherSettings.Load(path).Settings!.View;
            Assert.True(back is not null, "the settings written back hold no view choices");
            Assert.Equal(new Dictionary<string, bool> { ["markers"] = true }, back!.Layers);
            Assert.Equal(128f, back.SnapGrid);
            Assert.False(back.FollowCamera);
        }
        finally { ViewChoices.FromSettings(null); Directory.Delete(root, recursive: true); }
    }
}
