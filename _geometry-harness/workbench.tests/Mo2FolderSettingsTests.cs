using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class Mo2FolderSettingsTests : IDisposable
{
    readonly TiltedRefWorld _world = new();
    string Instance => _world.Instance;
    string Game => Path.GetDirectoryName(_world.DataDir)!;
    string Mods => Path.Combine(_world.Root, "relocated-mods");
    string Profiles => Path.Combine(_world.Root, "relocated-profiles");
    string Overwrite => Path.Combine(_world.Root, "relocated-overwrite");
    public void Dispose() => _world.Dispose();

    void Ini(string settings = "", string general = "") => File.WriteAllText(Mo2Instance.IniPath(Instance),
        $"[General]\r\nselected_profile=@ByteArray(Default)\r\ngamePath={Game.Replace('\\', '/')}\r\n{general}\r\n[Settings]\r\n{settings}\r\n");
    string Keys => $"mod_directory={Mods}\r\nprofiles_directory={Profiles}\r\noverwrite_directory={Overwrite}";
    void Relocate()
    {
        Directory.Move(Path.Combine(Instance, "mods"), Mods);
        Directory.Move(Path.Combine(Instance, "profiles"), Profiles);
        Directory.CreateDirectory(Overwrite);
        Ini(Keys);
    }

    [Fact]
    public void Three_independent_folders_supply_the_profile_and_winning_plugin()
    {
        Relocate();
        var p = Mo2Instance.Resolve(Instance);
        Assert.Equal(Mods, p.ModsDir);
        Assert.Equal(Path.Combine(Profiles, "Default"), p.ProfileDir);
        Assert.Equal(Overwrite, p.OverwriteDir);
        var order = Mo2LoadOrder.Build(p.ProfileDir, p.ModsDir, p.DataDir, p.OverwriteDir);
        Assert.Equal(new[] { Path.Combine(Mods, "WorldMod", TiltedRefWorld.Master.FileName.String) }, order.OrderedPaths);
    }

    [Fact]
    public void Output_and_work_folder_rules_cover_each_relocated_root()
    {
        Relocate();
        var layout = Mo2OutputLayout.Of(Instance, "Default", Game);
        Assert.Equal(Mods, layout.Mods);
        Assert.Null(OutputFolderPolicy.Refusal(Mods, layout));
        foreach (var folder in new[] { Path.Combine(Mods, "WorldMod"), Profiles, Overwrite })
            Assert.NotNull(OutputFolderPolicy.Refusal(folder, layout));
        foreach (var folder in new[] { Mods, Profiles, Overwrite })
            Assert.NotNull(Contract.Static("WorkFolderRule", "Check", "the work-folder rule", folder, Instance, "Default", Game));
        Assert.NotNull(Record.Exception(() => Contract.Static("WorkFolderRule", "Default", "the default work-folder rule", Mods, Instance)));
        Assert.Null(OutputFolderPolicy.Refusal(Path.Combine(_world.Root, "output"), layout));
    }

    [Fact]
    public void The_write_target_uses_the_resolved_mods_and_named_profile()
    {
        Relocate();
        var target = new WriteTarget(Instance, "Default", _world.DataDir, Path.Combine(_world.Root, "output"));
        Assert.Equal(Mods, target.ModsDir);
        Assert.Equal(Path.Combine(Profiles, "Default"), target.ProfileDir);
    }

    [Theory]
    [InlineData("mod_directory", "relative-mods")]
    [InlineData("mod_directory", "")]
    [InlineData("profiles_directory", "relative-profiles")]
    [InlineData("overwrite_directory", "C:relative-overwrite")]
    [InlineData("base_directory", "relative-base")]
    public void A_present_invalid_root_refuses_instead_of_using_the_portable_layout(string key, string value)
    {
        Ini($"{key}={value}");
        var result = Mo2Instance.Validate(Instance);
        Assert.False(result.ok);
        Assert.Null(result.paths);
        Assert.Contains(result.problems, x => x.Contains(key));
        Assert.False(Mo2Instance.TryResolve(Instance, out _));
    }

    [Fact]
    public void A_missing_base_does_not_fall_back_to_valid_portable_folders()
    {
        Ini("base_directory=" + Path.Combine(_world.Root, "missing-base"));
        var result = Mo2Instance.Validate(Instance);
        Assert.False(result.ok);
        Assert.Contains(result.problems, x => x.Contains("base_directory"));
    }

    [Fact]
    public void An_unused_bad_base_does_not_override_three_explicit_absolute_folders()
    {
        Relocate();
        Ini("base_directory=unused-relative-base\r\n" + Keys);
        var p = Mo2Instance.Resolve(Instance);
        Assert.Equal(Mods, p.ModsDir);
        Assert.Equal(Path.Combine(Profiles, "Default"), p.ProfileDir);
        Assert.Equal(Overwrite, p.OverwriteDir);
    }

    [Fact]
    public void The_base_token_and_trailing_separator_resolve_to_one_directory_spelling()
    {
        Relocate();
        Ini($"base_directory={_world.Root}\r\nmod_directory=%BASE_DIR%/relocated-mods/\r\nprofiles_directory=%BASE_DIR%/relocated-profiles/\r\noverwrite_directory=%BASE_DIR%/relocated-overwrite/");
        var p = Mo2Instance.Resolve(Instance);
        Assert.Equal(Mods, p.ModsDir);
        Assert.Equal(Path.Combine(Profiles, "Default"), p.ProfileDir);
        Assert.Equal(Overwrite, p.OverwriteDir);
    }

    [Fact]
    public void Only_Settings_folder_keys_count_and_absent_overwrite_keeps_the_default()
    {
        Ini(general: "mod_directory=wrong-section\r\nprofiles_directory=wrong-section");
        var p = Mo2Instance.Resolve(Instance);
        Assert.Equal(Path.Combine(Instance, "mods"), p.ModsDir);
        Assert.Equal(Path.Combine(Instance, "profiles", "Default"), p.ProfileDir);
        Assert.Equal(Path.Combine(Instance, "overwrite"), p.OverwriteDir);
        Assert.False(Directory.Exists(p.OverwriteDir));
    }
    [Fact]
    public void A_relocated_profile_selection_uses_its_known_instance()
    {
        Relocate();
        var path = Path.Combine(Profiles, "Default");
        Assert.Equal((Instance, "Default"), ProfileReader.Parse(path, Instance));
        Assert.Equal((Instance, "Default"), ProfileReader.Parse(Path.Combine(path, "modlist.txt"), Instance));
        Assert.Null(ProfileReader.Parse(path)); // An arbitrary external profile does not identify its instance.
    }

    [Fact]
    public async Task The_actual_binder_writes_beside_three_independent_roots()
    {
        Relocate();
        var output = Path.Combine(_world.Root, "output");
        using var library = HousecarlLibrary.Open(new WriteTarget(Instance, "Default", _world.DataDir, output),
            Path.Combine(_world.Root, "reader-data"), TestCorpus.Path);
        var answer = await library.CallAsync("housecarl_apply", new Dictionary<string, object?> {
            ["patch"] = "RelocatedWrite", ["out_path"] = output,
            ["ops"] = new[] { new Dictionary<string, object?> {
                ["formid"] = TiltedRefWorld.Ref.ToString(), ["field_path"] = "EditorID", ["value"] = "RelocatedEdited" } }
        });
        Assert.True(File.Exists(Path.Combine(output, "houseCARL - RelocatedWrite", "RelocatedWrite.esp")), answer);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Default_layout_preserves_recorded_configuration_spelling(bool forwardSlashes, bool explicitDefaults)
    {
        Ini(explicitDefaults
            ? "mod_directory=%BASE_DIR%/mods\nprofiles_directory=%BASE_DIR%/profiles\noverwrite_directory=%BASE_DIR%/overwrite"
            : "");
        var spelling = forwardSlashes ? Instance.Replace('\\', '/') : Instance;
        HarnessShared.ResolvedConfiguration Read(string mods, string profiles, string overwrite) =>
            HarnessShared.HarnessOrderCli.Resolve("Default", Path.Combine(profiles, "Default"), mods,
                _world.DataDir, overwrite, Game, null, null, null);
        // The pre-S70 callers used these exact concatenations, including the caller's slash spelling.
        var before = Read(Path.Combine(spelling, "mods"), Path.Combine(spelling, "profiles"), Path.Combine(spelling, "overwrite"));
        var folders = Mo2Instance.Folders(spelling);
        var after = Read(folders.ModsDir, folders.ProfilesDir, folders.OverwriteDir);
        Assert.False(before.Refused, before.RefusedReason); Assert.False(after.Refused, after.RefusedReason);
        static byte[] RecordedPlugins(HarnessShared.ResolvedConfiguration c) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            c.Plugins.Select(p => new[] { p.Name, p.Path, p.Sha256 }).ToArray());
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(RecordedPlugins(before)),
            System.Security.Cryptography.SHA256.HashData(RecordedPlugins(after)));
        Assert.Equal(before.Plugins.Select(p => p.Path), after.Plugins.Select(p => p.Path));
        Assert.Equal(RecordedPlugins(before), RecordedPlugins(after));
        Assert.Equal(before.Identity("load-time", "baseline").Fingerprint, after.Identity("load-time", "baseline").Fingerprint);
        Assert.Equal(Path.Combine(spelling, "mods"), folders.ModsDir);
        Assert.Equal(Path.Combine(spelling, "profiles"), folders.ProfilesDir);
        Assert.Equal(Path.Combine(spelling, "overwrite"), folders.OverwriteDir);
        var derived = Mo2Instance.Resolve(spelling);
        Assert.Equal(folders.ModsDir, derived.ModsDir);
        Assert.Equal(Path.Combine(folders.ProfilesDir, "Default"), derived.ProfileDir);
        Assert.Equal(folders.OverwriteDir, derived.OverwriteDir);
    }

}
