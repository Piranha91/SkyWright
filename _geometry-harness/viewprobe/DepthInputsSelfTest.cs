using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SkyWright.Core;

namespace ViewProbe;

static class DepthInputsSelfTest
{
    internal static void Run(Action<string, bool, bool> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "depth-inputs-" + Guid.NewGuid().ToString("N"));
        string data = Path.Combine(dir, "data"), overwrite = Path.Combine(dir, "overwrite"), mods = Path.Combine(dir, "mods");
        foreach (string path in new[] { data, overwrite, mods, Path.Combine(data, "textures"), Path.Combine(data, "meshes") }) Directory.CreateDirectory(path);
        string texture = Path.Combine(data, "textures", "cutout.dds"), model = Path.Combine(data, "meshes", "wall.nif");
        void Put(string path, byte value) => File.WriteAllBytes(path, new[] { value });
        bool Refused(Action action) { try { action(); return false; } catch (IOException) { return true; } }
        AssetResolver Resolver() => AssetResolver.Build(overwrite, mods, data, Array.Empty<string>(), Array.Empty<ActiveArchive>());
        try
        {
            Put(texture, 1); Put(model, 2);
            using (var resolver = Resolver())
            {
                var inputs = new DepthInputs(resolver);
                inputs.Model("meshes/wall.nif", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(model))));
                inputs.Texture("textures/cutout.dds", texture);
                check("DI1 unverified render inputs cannot be complete", inputs.Complete, false);
                inputs.ConfirmUnchanged();
                var report = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(inputs.Report()))!;
                check("DI2 unchanged model and alpha identities verify together", inputs.Complete && report["assets"]!.AsArray().Count == 2, true);
                var stamp = File.GetLastWriteTimeUtc(texture); Put(texture, 3); File.SetLastWriteTimeUtc(texture, stamp);
                inputs.BeginShot();
                check("DI3 retained pixels reject a changed file even with the same metadata", Refused(() => inputs.Texture("cutout.dds", texture)), true);
            }
            using (var resolver = Resolver())
            {
                var inputs = new DepthInputs(resolver); inputs.Texture("textures/cutout.dds", texture); Put(texture, 4);
                check("DI4 changes after texture preparation refuse the completed report", Refused(inputs.ConfirmUnchanged), true);
            }
            using (var resolver = Resolver())
            {
                var inputs = new DepthInputs(resolver); inputs.Texture("textures/missing.dds", null); inputs.ConfirmUnchanged();
                check("DI5 an absent alpha texture is recorded and incomplete", inputs.Complete, false);
                var invalid = new DepthInputs(resolver); invalid.Model("meshes/wall.nif", ""); invalid.ConfirmUnchanged();
                check("DI6 unrecorded consumed model bytes remain incomplete", invalid.Complete, false);
                var unknown = new DepthInputs(resolver); unknown.Unmodelled("fixture unmeasured dynamic inputs"); unknown.ConfirmUnchanged();
                check("DI7 unmodelled depth inputs cannot become complete", unknown.Complete, false);
                unknown.BeginShot(); unknown.ConfirmUnchanged();
                check("DI13 a previous shot's unmodelled inputs do not taint a clean shot", unknown.Complete, true);
                invalid.BeginShot(); invalid.ConfirmUnchanged();
                check("DI14 cached models with unknown consumed bytes stay incomplete on later shots", invalid.Complete, false);
                var stale = new DepthInputs(resolver); stale.Model("meshes/wall.nif", new string('0', 64));
                check("DI8 deferred model verification refuses different consumed bytes", Refused(stale.ConfirmUnchanged), true);
                var changed = new DepthInputs(resolver);
                changed.Model("meshes/wall.nif", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(model))));
                changed.ConfirmUnchanged(); Put(model, 9); changed.BeginShot();
                check("DI9 a retained model is verified again on the next shot", Refused(changed.ConfirmUnchanged), true);
            }
            Directory.CreateDirectory(Path.Combine(overwrite, "textures")); Directory.CreateDirectory(Path.Combine(overwrite, "meshes"));
            string winningTexture = Path.Combine(overwrite, "textures", "cutout.dds"), winningModel = Path.Combine(overwrite, "meshes", "wall.nif");
            Put(winningTexture, 5); Put(winningModel, 6);
            using (var resolver = Resolver())
            {
                var inputs = new DepthInputs(resolver);
                inputs.Model("meshes/wall.nif", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(winningModel))));
                inputs.Texture("textures/cutout.dds", winningTexture); inputs.ConfirmUnchanged();
                var report = JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(inputs.Report()))!;
                check("DI10 ordinary ordered model and alpha overrides remain complete with their winner receipts",
                    inputs.Complete && report["assets"]!.AsArray().All(a => a!["Ambiguous"]!.GetValue<bool>()), true);
                check("DI11 decoding a losing alpha provider refuses even though the path exists",
                    Refused(() => new DepthInputs(resolver).Texture("textures/cutout.dds", texture)), true);
                var wrongModel = new DepthInputs(resolver);
                wrongModel.Model("meshes/wall.nif", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(model))));
                check("DI12 decoding a losing model provider refuses the measured report", Refused(wrongModel.ConfirmUnchanged), true);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
