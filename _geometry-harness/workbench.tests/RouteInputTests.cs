using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class RouteInputTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "route-inputs-" + Guid.NewGuid().ToString("N"));
    const string Key = "000800:Skyrim.esm";
    readonly ConfigurationIdentity configuration;
    readonly RouteCutQuestion question;
    readonly RouteCutInputs inputs;
    readonly string order, rows, asset;
    string Instance => Path.Combine(root, "instance");
    string Game => Path.Combine(root, "game");

    public RouteInputTests()
    {
        foreach (string path in new[] { "instance/profiles/P", "instance/mods", "instance/overwrite", "game/Data/meshes" })
            Directory.CreateDirectory(Path.Combine(root, path));
        string data = Path.Combine(Game, "Data"), profile = Path.Combine(Instance, "profiles/P");
        new SkyrimMod(new ModKey("Skyrim", ModType.Master), SkyrimRelease.SkyrimSE).BeginWrite.ToPath(Path.Combine(data, "Skyrim.esm"))
            .WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
        File.WriteAllText(Path.Combine(profile, "modlist.txt"), "# fixture\n");
        File.WriteAllText(Path.Combine(profile, "plugins.txt"), "*Skyrim.esm\n");
        File.WriteAllText(Path.Combine(profile, "loadorder.txt"), "Skyrim.esm\n");
        order = Path.Combine(root, "order.json");
        File.WriteAllText(order, JsonSerializer.Serialize(new CandidateFile(1, "fixture", "P", new[] { "Skyrim.esm" }, null, Array.Empty<string>(), null), CandidateFile.Json));
        var cfg = HarnessOrderCli.Resolve("P", profile, Path.Combine(Instance, "mods"), data, Path.Combine(Instance, "overwrite"), Game, order, null, null);
        Assert.False(cfg.Refused, cfg.RefusedReason);
        configuration = cfg.Identity("load-time", "baseline");
        question = RouteCutQuestion.ForProof(new[] { "Skyrim.esm" }, new[] { new RouteCutNear(Key, new[] { new[] { 1f, 2, 3 } }) }, false);
        asset = Path.Combine(data, "meshes", "receipt.nif"); File.WriteAllBytes(asset, new byte[] { 1, 2, 3 });
        using var resolver = AssetResolver.Build(Path.Combine(Instance, "overwrite"), Path.Combine(Instance, "mods"), data, cfg.EnabledMods, cfg.Archives.Archives);
        var snapshot = new AssetInputSnapshot(resolver); snapshot.Read("meshes/receipt.nif");
        inputs = new(RouteCutInputs.CurrentPolicy, configuration, question, snapshot.Identities.ToArray());
        rows = Path.Combine(root, "rows.json"); Write(inputs);
    }
    void Write(RouteCutInputs? value) => File.WriteAllText(rows, JsonSerializer.Serialize(new
    {
        Probe = "blockprobe", Schema = "route-cut-rows/1", Inputs = value, Near = new { Reference = Key },
        Judged = new[] { new { FormKey = Key, Verdict = "None", Cell = "cell", Navcut = false } }
    }));
    RouteRun Bound() => Recheck.ReadBoundRoute(rows, order, question, configuration, Instance, "P", Game, CancellationToken.None);
    public void Dispose() => Directory.Delete(root, true);

    [Fact] public void Current_route_receipts_bind_and_survive_json_roundtrip()
    {
        var run = Bound(); Assert.Null(run.Refused);
        Assert.Equal("held", RouteCutProof.Judge(run, run, Key).Word);
        var receipt = RouteCutProof.Receipt(run, "unpatched", "build");
        Assert.Equal(configuration.Fingerprint, receipt.Fingerprint); Assert.Equal(question.Fingerprint(), receipt.Domain);
        Assert.Equal(ConfigurationIdentity.Sha256File(rows), receipt.EmitSha256);
    }
    [Fact] public void Old_rows_remain_readable_but_cannot_prove_a_current_route()
    {
        Write(null); Assert.Null(RouteCutProof.Read(rows).Refused);
        Assert.Contains("no configuration", Bound().Refused);
        Assert.Equal("not confirmed", RouteCutProof.Judge(Bound(), Bound(), Key).Word);
    }
    [Fact] public void Route_binding_rejects_changed_order_provider_state_and_forged_fingerprint()
    {
        foreach (var changed in new[] {
            configuration with { Plugins = configuration.Plugins.Select(p => p with { Sha256 = new string('f',64) }).ToArray() },
            configuration with { Providers = new[] { new ConfigProvider("Other", "mod") } },
            configuration with { State = "changed" }, configuration with { Fingerprint = new string('f',64) } })
        { Write(inputs with { Configuration = changed }); Assert.NotNull(Bound().Refused); }
        var other = ConfigurationIdentity.Compute("other", configuration.Plugins, new[] { new ConfigProvider("Other", "mod") }, configuration.Overlays, "load-time", "baseline");
        Write(inputs with { Configuration = other }); Assert.Contains("another load order", Bound().Refused);
    }
    [Fact] public void Route_binding_keeps_patch_domain_separate_from_world_state()
    {
        var scoped = ConfigurationIdentity.Compute("proof", configuration.Plugins, configuration.Providers, configuration.Overlays,
            "load-time+population:abc", "baseline");
        Assert.Null(RouteCutProof.Bind(RouteCutProof.Read(rows), scoped, question).Refused);
        Assert.NotNull(RouteCutProof.Bind(RouteCutProof.Read(rows), scoped with { State = "other" }, question).Refused);
    }
    [Fact] public void Route_binding_rejects_stale_positions_and_changed_measurement_options()
    {
        foreach (var changed in new[] { question with { Geometry = "render" }, question with { Bos = false }, question with { Batch = true },
            question with { ControllerBand = false }, question with { Excluded = new[] { "Skyrim.esm" } },
            question with { Near = new[] { new RouteCutNear(Key, new[] { new[] { 9f, 2, 3 } }) } } })
        { Write(inputs with { Question = changed }); Assert.Contains("another set", Bound().Refused); }
        var a = new RouteCutNear(Key, new[] { new[] { 1f, 2, 3 } }); var b = new RouteCutNear("000801:Skyrim.esm", new[] { new[] { 4f, 5, 6 } });
        Assert.NotEqual((question with { Near = new[] { a, b }, Batch = true }).Fingerprint(),
            (question with { Near = new[] { a with { AlsoAt = b.AlsoAt }, b with { AlsoAt = a.AlsoAt } }, Batch = true }).Fingerprint());
    }
    [Fact] public void Route_revalidation_rejects_changed_asset_bytes_and_new_winning_provider()
    {
        var time = File.GetLastWriteTimeUtc(asset); File.WriteAllBytes(asset, new byte[] { 3, 2, 1 }); File.SetLastWriteTimeUtc(asset, time);
        Assert.NotNull(Bound().Refused);
        File.WriteAllBytes(asset, new byte[] { 1, 2, 3 }); Assert.Null(Bound().Refused);
        string winner = Path.Combine(Instance, "overwrite", "meshes", "receipt.nif"); Directory.CreateDirectory(Path.GetDirectoryName(winner)!);
        File.WriteAllBytes(winner, new byte[] { 1, 2, 3 }); Assert.NotNull(Bound().Refused);
    }
    [Fact] public void Route_revalidation_rejects_plugin_mutation_despite_unchanged_length_and_timestamp()
    {
        string path = configuration.Plugins[0].Path; var stamp = File.GetLastWriteTimeUtc(path); var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1; File.WriteAllBytes(path, bytes); File.SetLastWriteTimeUtc(path, stamp);
        Assert.NotNull(Bound().Refused);
    }
}
