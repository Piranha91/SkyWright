using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RunControl;

/// <summary>tool-replay's confinement (review 0c M1, M2): every argument naming a place a tool writes must be an
/// absolute path under the output folder, on every tool and both routes. Each refused script is run through the command
/// itself against a synthetic load order whose mods folder holds a SkyWright patch (named and marked as the writer makes
/// one); the order's files must be unchanged by hash, and the output folder must not exist afterwards.</summary>
internal static class SelfTestToolReplay
{
    /// <summary>The load order's own patch folder, named as the writer names it.</summary>
    static readonly string LabPatch = SkyWright.Core.HousecarlOwnerMeta.FolderName("LabPatch");

    internal static void Run(Action<string, Func<string?>> Case)
    {
        Case("tool-replay: every string argument of the bound tools is classified", () => ToolReplay.TableGap());

        var cases = new (string Name, string Tool, string Via, Func<string, string, JsonObject> Args, string Says)[]
        {
            ("out_path under the output folder beside into naming the load order's patch", "housecarl_apply", "binder",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["out_path"] = o + "\\x", ["into"] = LabPatch }, "not an absolute path"),
            ("out_path and into both under the output folder", "housecarl_apply", "binder",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["out_path"] = o + "\\x", ["into"] = o + "\\y" }, "both out_path and into"),
            ("a bare into (a mod name)", "housecarl_remove", "binder",
             (o, lab) => new() { ["formids"] = new JsonArray("000801:Lab.esm"), ["into"] = LabPatch }, "not an absolute path"),
            ("a relative into", "housecarl_forward", "binder",
             (o, lab) => new() { ["formids"] = new JsonArray("000801:Lab.esm"), ["into"] = "..\\lab\\mods\\" + LabPatch }, "not an absolute path"),
            ("into the load order's patch by its absolute path", "housecarl_apply", "binder",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["into"] = lab + "\\mods\\" + LabPatch }, "outside the output folder"),
            ("records to_file into the load order, through the wire", "housecarl_records", "wire",
             (o, lab) => new() { ["formids"] = new JsonArray("000801:Lab.esm"), ["to_file"] = lab + "\\mods\\Foo\\x.jsonl" }, "outside the output folder"),
            ("records to_file into the load order, through the binder", "housecarl_records", "binder",
             (o, lab) => new() { ["formids"] = new JsonArray("000801:Lab.esm"), ["to_file"] = lab + "\\mods\\Foo\\x.jsonl" }, "outside the output folder"),
            ("asset_status to_file climbing out with ..", "housecarl_asset_status", "wire",
             (o, lab) => new() { ["asset_paths"] = new JsonArray("meshes\\a.nif"), ["to_file"] = o + "\\..\\lab\\x.jsonl" }, "outside the output folder"),
            ("check to_file as a relative name", "housecarl_check", "binder",
             (o, lab) => new() { ["findings"] = new JsonArray("dangling"), ["to_file"] = "x.jsonl" }, "not an absolute path"),
            ("a \\\\?\\ path to the output folder", "housecarl_records", "wire",
             (o, lab) => new() { ["formids"] = new JsonArray("000801:Lab.esm"), ["to_file"] = "\\\\?\\" + o + "\\x.jsonl" }, "outside the output folder"),
            ("in_place", "housecarl_apply", "binder",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["out_path"] = o + "\\x", ["in_place"] = "Lab.esm" }, "in place"),
            ("a write with no destination", "housecarl_apply", "binder",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["patch"] = "P" }, "no out_path or into"),
            ("a write through the wire", "housecarl_apply", "wire",
             (o, lab) => new() { ["ops"] = new JsonArray(), ["out_path"] = o + "\\x" }, "reads only"),
        };
        foreach (var c in cases)
            Case("tool-replay refuses " + c.Name + " and writes nothing anywhere", () => Refused(c.Tool, c.Via, c.Args, c.Says));

        Case("tool-replay accepts a write with out_path under the output folder", () =>
        {
            var o = Path.Combine(Path.GetTempPath(), "rc-replay-ok-" + Guid.NewGuid().ToString("N")[..8]);
            return ToolReplay.CallRefusal("ok", "housecarl_apply", "binder", new JsonObject { ["ops"] = new JsonArray(), ["patch"] = "P", ["out_path"] = o + "\\x" }, o);
        });
    }

    static string? Refused(string tool, string via, Func<string, string, JsonObject> args, string says)
    {
        var root = Path.Combine(Path.GetTempPath(), "rc-replay-" + Guid.NewGuid().ToString("N")[..8]);
        var lab = Path.Combine(root, "lab");
        var outDir = Path.Combine(root, "out");
        try
        {
            var patch = Path.Combine(lab, "mods", LabPatch);
            Directory.CreateDirectory(patch);
            Directory.CreateDirectory(Path.Combine(lab, "profiles", "P"));
            Directory.CreateDirectory(Path.Combine(lab, "Data"));
            File.WriteAllText(Path.Combine(patch, "LabPatch.esp"), "the load order's patch");
            File.WriteAllText(Path.Combine(patch, "meta.ini"), SkyWright.Core.HousecarlOwnerMeta.Section + "\r\ngenerated=true\r\n");
            File.WriteAllText(Path.Combine(lab, "profiles", "P", "plugins.txt"), "*LabPatch.esp\r\n");
            var before = Hashes(lab);
            var script = Path.Combine(root, "script.json");
            File.WriteAllText(script, new JsonObject
            {
                ["schema"] = 1,
                ["service"] = new JsonObject { ["data"] = Path.Combine(lab, "Data"), ["mods"] = Path.Combine(lab, "mods"), ["profile"] = Path.Combine(lab, "profiles", "P") },
                ["calls"] = new JsonArray(new JsonObject { ["name"] = "c", ["tool"] = tool, ["via"] = via, ["args"] = args(outDir, lab) }),
            }.ToJsonString());
            string? said = null;
            try { ToolReplay.Run(new[] { "--script", script, "--out", outDir }); }
            catch (Refusal r) { said = r.Message; }
            if (said is null) return "the script was not refused";
            if (!said.Contains(says)) return $"refused, but not for the reason expected ({says}): {said}";
            var after = Hashes(lab);
            if (!before.SequenceEqual(after)) return "the load order's files changed";
            if (Directory.Exists(outDir)) return "the output folder was made";
            return null;
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static List<string> Hashes(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => f + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).ToList();
}
