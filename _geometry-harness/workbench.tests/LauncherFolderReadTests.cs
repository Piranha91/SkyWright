using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Real file-sharing failures while MO2 updates its settings, against the launcher callers that refresh the UI.</summary>
[Trait("tier", "unit")]
public sealed class LauncherFolderReadTests : IAsyncLifetime
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-launcher-folders-" + Guid.NewGuid().ToString("N"));
    readonly Launcher _launcher = new();
    string Instance => Path.Combine(_root, "instance");
    string Game => Path.Combine(_root, "game");
    string Ini => Path.Combine(Instance, "ModOrganizer.ini");
    string Mods(string name) => Path.Combine(_root, name, "mods");
    string Profiles(string name) => Path.Combine(_root, name, "profiles");
    static readonly Launcher.RegistryCheck Bos = new("geometry.bos-overlay", "probe-json", "Base Object Swapper", "bosprobe");
    static readonly Launcher.RegistryCheck Ordinary = new("geometry.object-overlap", "probe-json", "Overlap", "overlapprobe");

    void Settings(string name, bool swap)
    {
        Directory.CreateDirectory(Path.Combine(Mods(name), "Example"));
        var profile = Path.Combine(Profiles(name), name);
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "+Example\n");
        if (swap) File.WriteAllText(Path.Combine(Mods(name), "Example", "Example_SWAP.ini"), "");
        File.WriteAllText(Ini, $"[General]\nselected_profile={name}\n[Settings]\nmod_directory={Mods(name)}\nprofiles_directory={Profiles(name)}\n");
    }

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Instance);
        Directory.CreateDirectory(Path.Combine(Game, "Data"));
        _launcher.SettingsPath = Path.Combine(_root, "launcher.json");
        Settings("first", swap: true);
        return _launcher.OpenProfileAsync("free", Instance, "first", Game);
    }

    public async Task DisposeAsync()
    {
        await _launcher.DisposeAsync();
        Directory.Delete(_root, true);
    }

    FileStream LockIni() => new(Ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public void The_check_table_uses_the_open_profiles_folders_while_MO2_holds_the_ini()
    {
        using var held = LockIni();
        Assert.Null(_launcher.WhyNotHere(Ordinary));
        Assert.Null(_launcher.WhyNotHere(Bos));
    }

    [Fact]
    public void Projecting_the_open_profile_does_not_reread_locked_settings()
    {
        using var held = LockIni();
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        Assert.Equal("first", state.GetProperty("profile").GetString());
        Assert.Equal(new[] { "first" }, state.GetProperty("profiles").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(state.GetProperty("probes").EnumerateArray(), x => x.GetProperty("checkId").GetString() == Bos.Id && x.GetProperty("selectable").GetBoolean());
    }

    [Fact]
    public void New_profiles_appear_without_reopening_or_reading_locked_settings()
    {
        Directory.CreateDirectory(Path.Combine(Profiles("first"), "new-profile"));
        using var held = LockIni();
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        Assert.Equal(new[] { "first", "new-profile" }, state.GetProperty("profiles").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(new[] { "first", "new-profile" }, _launcher.ProfilesFor(Instance));
    }

    [Fact]
    public void Invalid_settings_keep_the_named_setting_and_remedy_in_the_output_verdict()
    {
        _launcher.SetOutput(Mods("first"));
        File.WriteAllText(Ini, "[Settings]\nmod_directory=relative-folder\n");
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        string? verdict = state.GetProperty("outputVerdict").GetString();
        Assert.Contains("mod_directory", verdict);
        Assert.Contains("absolute folder path", verdict);
        Assert.Contains("Settings > Paths", verdict);
        Assert.DoesNotContain("try again", verdict);
        var error = Assert.Throws<InvalidOperationException>(() => Launcher.ProfilesOf(Instance));
        Assert.Contains("mod_directory", error.Message);
    }

    [Fact]
    public void A_locked_output_recheck_is_reported_and_never_called_allowed()
    {
        // Choosing the mods root leaves no default Work Folder, so no background world read starts.
        _launcher.SetOutput(Mods("first"));
        using var held = LockIni();
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        Assert.Contains("try again", state.GetProperty("outputVerdict").GetString());
        Assert.Equal(Mods("first"), state.GetProperty("output").GetString());
    }

    [Fact]
    public void A_newly_protected_output_folder_is_rechecked_against_current_settings()
    {
        _launcher.SetOutput(Mods("first"));
        Settings("second", swap: false);
        File.AppendAllText(Ini, $"overwrite_directory={Mods("first")}\n");
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        Assert.NotEqual("allowed", state.GetProperty("outputVerdict").GetString());
        Assert.Throws<InvalidOperationException>(() => _launcher.SetOutput(Mods("first")));
    }

    [Fact]
    public async Task New_folder_settings_take_effect_together_when_the_profile_is_reopened()
    {
        Settings("second", swap: false);
        // The visible mod list and the folders used to judge it remain one opened profile.
        Assert.Null(_launcher.WhyNotHere(Bos));
        await _launcher.OpenProfileAsync("free", Instance, "second", Game);
        Assert.NotNull(_launcher.WhyNotHere(Bos));
        using var held = LockIni();
        var state = JsonSerializer.SerializeToElement(_launcher.Project());
        Assert.Equal("second", state.GetProperty("profile").GetString());
        Assert.Equal(new[] { "second" }, state.GetProperty("profiles").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task A_failed_reopen_says_to_retry_and_preserves_the_open_profiles_folders()
    {
        using (LockIni())
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _launcher.OpenProfileAsync("free", Instance, "first", Game));
            Assert.Contains("try again", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Null(_launcher.WhyNotHere(Bos));
        }
        Assert.Equal("first", _launcher.Profile);
        Assert.Single(_launcher.Mods);
    }

    [Fact]
    public void Listing_profiles_from_a_locked_new_instance_has_an_actionable_refusal()
    {
        using var held = LockIni();
        var error = Assert.Throws<InvalidOperationException>(() => Launcher.ProfilesOf(Instance));
        Assert.Contains("try again", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}

[Collection("Shell"), Trait("tier", "unit")]
public sealed class LauncherFolderPickerTests
{
    [Fact]
    public void The_profile_picker_reports_a_locked_ini_in_its_status_line()
    {
        var instance = Path.Combine(Path.GetTempPath(), "sw-profile-picker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(instance);
        var ini = Path.Combine(instance, "ModOrganizer.ini");
        File.WriteAllText(ini, "[General]\n");
        try
        {
            using var held = new FileStream(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            ShellCollection.Ui.Value.Invoke(() =>
            {
                LauncherView.Build();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                var input = (System.Windows.Controls.TextBox)typeof(LauncherView).GetField("Instance", flags)!.GetValue(null)!;
                var status = (System.Windows.Controls.TextBlock)typeof(LauncherView).GetField("Status", flags)!.GetValue(null)!;
                var picker = (System.Windows.Controls.ComboBox)typeof(LauncherView).GetField("Profile", flags)!.GetValue(null)!;
                string before = input.Text, priorStatus = status.Text;
                var priorItems = picker.ItemsSource; string priorProfile = picker.Text;
                try
                {
                    input.Text = instance;
                    input.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.UIElement.LostFocusEvent));
                    Assert.Contains("try again", status.Text, StringComparison.OrdinalIgnoreCase);
                }
                finally { input.Text = before; status.Text = priorStatus; picker.ItemsSource = priorItems; picker.Text = priorProfile; }
            });
        }
        finally { Directory.Delete(instance, true); }
    }

    [Fact]
    public async Task Repainting_the_opened_picker_keeps_the_action_status_when_the_ini_is_locked()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-open-picker-" + Guid.NewGuid().ToString("N"));
        var instance = Path.Combine(root, "instance");
        Directory.CreateDirectory(Path.Combine(instance, "profiles", "Example"));
        File.WriteAllText(Path.Combine(instance, "profiles", "Example", "modlist.txt"), "");
        var ini = Path.Combine(instance, "ModOrganizer.ini");
        File.WriteAllText(ini, "[General]\n");
        try
        {
            await using var launcher = new Launcher { SettingsPath = Path.Combine(root, "settings.json") };
            await launcher.OpenProfileAsync("free", instance, "Example", Path.Combine(root, "game"));
            using var held = new FileStream(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            ShellCollection.Ui.Value.Invoke(() =>
            {
                LauncherView.Build();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
                var input = (System.Windows.Controls.TextBox)typeof(LauncherView).GetField("Instance", flags)!.GetValue(null)!;
                var status = (System.Windows.Controls.TextBlock)typeof(LauncherView).GetField("Status", flags)!.GetValue(null)!;
                var picker = (System.Windows.Controls.ComboBox)typeof(LauncherView).GetField("Profile", flags)!.GetValue(null)!;
                string before = input.Text, priorStatus = status.Text, priorProfile = picker.Text;
                var priorItems = picker.ItemsSource;
                try
                {
                    input.Text = instance; status.Text = "the Output Folder is set";
                    LauncherView.FillProfiles(launcher);
                    Assert.Equal("the Output Folder is set", status.Text);
                    Assert.Equal(new[] { "Example" }, picker.Items.Cast<string>());
                }
                finally { input.Text = before; status.Text = priorStatus; picker.ItemsSource = priorItems; picker.Text = priorProfile; }
            });
        }
        finally { Directory.Delete(root, true); }
    }
}
