using System.Security.Cryptography;
using System.Text;
using SkyWright.Patch;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Skyrim;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class ExplicitOverwriteTests : IDisposable
{
    readonly TiltedRefWorld _world = new(withMesh: true);
    string Mods => Path.Combine(_world.Instance, "mods");
    string Profile => Path.Combine(_world.Instance, "profiles", "Default");
    string Overwrite => Path.Combine(_world.Root, "relocated-overwrite");
    const string Asset = "meshes/hcwb/box.nif";
    const string WinningBytes = "overwrite layer bytes";

    public ExplicitOverwriteTests()
    {
        Directory.CreateDirectory(Overwrite);
        var mod = SkyrimMod.CreateFromBinary(Path.Combine(Mods, "WorldMod", TiltedRefWorld.Master.FileName.String), SkyrimRelease.SkyrimSE);
        mod.EnumerateMajorRecords<PlacedObject>().Single().EditorID = "OverwriteRef";
        mod.BeginWrite.ToPath(Path.Combine(Overwrite, TiltedRefWorld.Master.FileName.String)).WithNoLoadOrder().Write();
        var asset = Path.Combine(Overwrite, Asset);
        Directory.CreateDirectory(Path.GetDirectoryName(asset)!); File.WriteAllText(asset, WinningBytes);
        File.WriteAllText(Path.Combine(_world.Instance, "ModOrganizer.ini"),
            "[General]\nselected_profile=Default\ngamePath=" + Path.GetDirectoryName(_world.DataDir)!.Replace('\\', '/')
            + "\n[Settings]\noverwrite_directory=" + Overwrite.Replace('\\', '/') + "\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_app_explicit_reader_uses_the_resolved_overwrite_winner(bool looseAsset)
    {
        using var library = HousecarlLibrary.Open(new WriteTarget(_world.Instance, "Default", _world.DataDir),
            Path.Combine(_world.Root, "app-data"), TestCorpus.Path);
        if (looseAsset)
        {
            var answer = await library.CallAsync("housecarl_asset_status", new Dictionary<string, object?>
                { ["asset_paths"] = new[] { Asset }, ["hash"] = true });
            Assert.Contains(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(WinningBytes))), answer, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            var answer = await library.CallAsync("housecarl_records", new Dictionary<string, object?>
                { ["formids"] = new[] { TiltedRefWorld.Ref.ToString() }, ["project"] = new { form = "fields", fields = new[] { "EditorID" } } });
            Assert.Contains("OverwriteRef", answer);
        }
    }

    [Fact]
    public void An_isolated_explicit_view_does_not_infer_an_overwrite_layer()
    {
        using var svc = HousecarlCalls.Open(_world.DataDir, Mods, Profile, Path.Combine(_world.Root, "isolated-data"), TestCorpus.Path);
        var answer = Record(svc);
        Assert.Contains("HcWbRef", answer);
        Assert.DoesNotContain("OverwriteRef", answer);
        var asset = svc.AssetStatus(new[] { Asset }, hash: true).Results.Single();
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(_world.MeshFile))), asset.WinnerSha256, ignoreCase: true);
    }

    [Fact]
    public void An_instance_overwrite_may_be_missing_then_created_before_the_next_open()
    {
        var ini = Path.Combine(_world.Instance, "ModOrganizer.ini");
        // No explicit overwrite setting: the owner supplies the default folder, which MO2 may create on demand.
        File.WriteAllText(ini, File.ReadAllText(ini).Replace("overwrite_directory=" + Overwrite.Replace('\\', '/') + "\n", ""));
        var folders = SkyWright.Core.Mo2Instance.Folders(_world.Instance);
        Assert.False(Directory.Exists(folders.OverwriteDir));
        using (var first = HousecarlCalls.Open(_world.DataDir, Mods, Profile, Path.Combine(_world.Root, "first-data"), TestCorpus.Path,
                   instanceRoots: folders.InstanceRoots))
            Assert.Contains("HcWbRef", Record(first));
        Directory.CreateDirectory(Path.Combine(folders.OverwriteDir, "meshes", "hcwb"));
        File.Copy(Path.Combine(Overwrite, TiltedRefWorld.Master.FileName.String), Path.Combine(folders.OverwriteDir, TiltedRefWorld.Master.FileName.String));
        File.Copy(Path.Combine(Overwrite, Asset), Path.Combine(folders.OverwriteDir, Asset));
        using var second = HousecarlCalls.Open(_world.DataDir, Mods, Profile, Path.Combine(_world.Root, "second-data"), TestCorpus.Path,
            instanceRoots: folders.InstanceRoots);
        Assert.Contains("OverwriteRef", Record(second));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(WinningBytes))),
            second.AssetStatus(new[] { Asset }, hash: true).Results.Single().WinnerSha256, ignoreCase: true);
    }

    static string Record(LoadOrderService svc) => RecordsTools.Records(svc,
        formids: new[] { TiltedRefWorld.Ref.ToString() }, project: new() { form = "fields", fields = new[] { "EditorID" } });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Both_explicit_factories_read_plugin_and_loose_winners(bool binder, bool instanceToo)
    {
        using var svc = Open(binder, Overwrite, instanceToo ? new[] { _world.Instance } : null);
        Assert.Contains("OverwriteRef", Record(svc));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(WinningBytes))),
            svc.AssetStatus(new[] { Asset }, hash: true).Results.Single().WinnerSha256, ignoreCase: true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Missing_or_disagreeing_explicit_overwrite_refuses_without_writing(bool binder, bool disagree)
    {
        var named = Path.Combine(_world.Root, disagree ? "different-overwrite" : "missing-overwrite");
        if (disagree) Directory.CreateDirectory(named);
        var before = Snapshot();
        var ex = Assert.Throws<InvalidOperationException>(() => Open(binder, named, disagree ? new[] { _world.Instance } : null));
        Assert.Contains(named, ex.Message);
        Assert.DoesNotContain('\n', ex.Message);
        if (disagree) Assert.Contains(Overwrite, ex.Message);
        else Assert.Contains("does not exist", ex.Message);
        Assert.Equal(before, Snapshot());
    }

    LoadOrderService Open(bool binder, string? overwrite, string[]? roots) => binder
        ? HousecarlCalls.Open(_world.DataDir, Mods, Profile, Path.Combine(_world.Root, "explicit-data"), TestCorpus.Path,
            instanceRoots: roots, overwriteDir: overwrite)
        : LoadOrderService.WithExplicitPaths(_world.DataDir, Mods, Profile, 0,
            new SkyWright.Core.UserConfigStore(Path.Combine(_world.Root, "explicit-data", "user.json")),
            instanceRoots: roots, overwriteDir: overwrite);

    string[] Snapshot() => Directory.EnumerateFileSystemEntries(_world.Root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(p => Path.GetRelativePath(_world.Root, p) + ":" +
            (File.Exists(p) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))) : "directory")).ToArray();

    [Theory]
    [InlineData("isolated")]
    [InlineData("instance")]
    [InlineData("explicit")]
    public void Replay_passes_the_layer_to_both_wire_and_binder(string layer)
    {
        var service = new Dictionary<string, object?> { ["data"] = _world.DataDir, ["mods"] = Mods, ["profile"] = Profile };
        if (layer == "instance") service["instance"] = _world.Instance;
        if (layer == "explicit") service["overwrite"] = Overwrite;
        var calls = new List<object>();
        foreach (var via in new[] { "wire", "binder" })
        {
            calls.Add(new { name = "record-" + via, via, tool = "housecarl_records", args = new {
                formids = new[] { TiltedRefWorld.Ref.ToString() }, project = new { form = "fields", fields = new[] { "EditorID" } } } });
            calls.Add(new { name = "asset-" + via, via, tool = "housecarl_asset_status", args = new { asset_paths = new[] { Asset }, hash = true } });
        }
        var script = Path.Combine(_world.Root, "replay.json");
        var output = Path.Combine(_world.Root, "replay-out");
        File.WriteAllText(script, System.Text.Json.JsonSerializer.Serialize(new { schema = 1, service, calls }));
        var psi = new System.Diagnostics.ProcessStartInfo(R3Bundle.Runcontrol) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "tool-replay", "--script", script, "--out", output }) psi.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000))
        {
            process.Kill(entireProcessTree: true); process.WaitForExit();
            Assert.Fail("synthetic tool replay did not finish in 60 seconds");
        }
        Assert.True(process.ExitCode == 0, stdout.Result + stderr.Result);
        var files = Directory.GetFiles(Path.Combine(output, "calls"));
        foreach (var via in new[] { "wire", "binder" })
        {
            var record = File.ReadAllText(files.Single(p => Path.GetFileName(p).Contains("record-" + via)));
            Assert.Contains(layer == "isolated" ? "HcWbRef" : "OverwriteRef", record);
            var asset = File.ReadAllText(files.Single(p => Path.GetFileName(p).Contains("asset-" + via)));
            var bytes = layer == "isolated" ? File.ReadAllBytes(_world.MeshFile) : Encoding.UTF8.GetBytes(WinningBytes);
            Assert.Contains(Convert.ToHexString(SHA256.HashData(bytes)), asset, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Dispose() => _world.Dispose();
}
