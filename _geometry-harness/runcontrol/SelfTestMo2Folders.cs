using System.Text;

namespace RunControl;

public static partial class SelfTest
{
    // Move real fixture folders, leaving no default-root copy to mask a missed consumer.
    static string Relocate(Temp t, string inst, params string[] names)
    {
        var settings = new StringBuilder("[Settings]\n");
        foreach (string name in names)
        {
            string path = t.At("relocated-" + name);
            Directory.Move(Path.Combine(inst, name), path);
            string key = name == "mods" ? "mod_directory" : name == "profiles" ? "profiles_directory" : "overwrite_directory";
            settings.Append(key).Append('=').Append(path.Replace('\\', '/')).Append('\n');
        }
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), settings.ToString());
        return t.At("relocated-profiles/P");
    }

    static void Mo2FolderCases()
    {
        foreach (bool all in new[] { false, true })
            Case($"MO2 folders: in-place prepare keeps Unicode plugins with {(all ? "three" : "mods")} folders relocated", () =>
            {
                using var t = new Temp();
                var (inst, game) = World(t, [Mod("Selected", "Café.esp"), Mod("Other", "Other.esp")],
                    ["Selected", "Other"], ["Other.esp", "Café.esp"]);
                var before = InPlace(t, inst, game, "Selected").Resolve();
                string profile = Relocate(t, inst, all ? ["mods", "profiles", "overwrite"] : ["mods"]);
                if (!all) profile = Path.Combine(inst, "profiles", "P");
                var ctx = InPlace(t, inst, game, "Selected");
                var after = ctx.Resolve();
                // One run keeps its first resolved layout even if MO2 rewrites Settings mid-run.
                File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), "[Settings]\nmod_directory=invalid-relative\n");
                var repeated = ctx.Resolve();
                if (PyJson.Dumps(repeated) != PyJson.Dumps(after)) return "the run changed its resolved layout mid-run";
                var why = Same("resolved arms", PyJson.Dumps(after["arms"]), PyJson.Dumps(before["arms"]))
                    ?? Same("providers", PyJson.Dumps(after["providers"]), PyJson.Dumps(before["providers"]));
                if (why != null) return why;
                string listing = Listing(profile);
                string output = t.At("out/prepare");
                StageBodies.Prepare(ctx, after, output);
                var record = Py.D(PyJson.ReadPipelineFile(Path.Combine(output, "preparation.json")));
                return Same("profile directory", Py.S(record["profileDir"]), PyOrder.Fwd(profile))
                    ?? Same("profile unchanged", Listing(profile), listing);
            });

        foreach (string changed in new[] { "mods", "overwrite", "profiles" })
            Case($"MO2 folders: preparation reuse sees changes in relocated {changed}", () =>
            {
                using var t = new Temp();
                var (inst, game) = World(t, [Mod("Selected", "Selected.esp")], ["Selected"], ["Selected.esp"]);
                var ctx = InPlace(t, inst, game, "Selected");
                var res = ctx.Resolve();
                var arms = Py.L(res["arms"]).Select(Py.D).ToList();
                Relocate(t, inst, "mods", "profiles", "overwrite");
                string Key() => PyJson.Dumps(PrepReuse.Key(inst, "P", game, ["Selected"], arms, new PyDict()));
                string before = Key();
                string path = t.At("relocated-" + changed + (changed == "mods" ? "/Selected/new.txt" : changed == "profiles" ? "/P/new.ini" : "/new.txt"));
                File.WriteAllText(path, "changed");
                return Key() != before ? null : $"changing the real {changed} folder did not invalidate reuse";
            });

        Case("MO2 folders: disabled scope and population use relocated mods", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Selected", "Selected.esp"), Mod("Disabled", "Disabled.esp")], ["Selected"], ["Selected.esp"]);
            Relocate(t, inst, "mods");
            var ctx = InPlace(t, inst, game, "Selected");
            var res = new PyDict { ["selection"] = new List<object?> { "Selected" } };
            string? why = Same("disabled folders", Py.S(ScopeRules.DisabledModOf(ctx, res).Get("disabled.esp")), "Disabled");
            if (why != null) return why;
            var files = ScopeRules.DisabledPluginFiles(ctx, res);
            if (files.Count != 1 || !File.Exists(files[0])) return "the relocated disabled plugin was not scanned";
            var made = PlanPopulation.PopulationFile([], ["Selected"], [], inst);
            return made.refusal ?? Same("population folder", Py.S(made.mods.Single()["path"]), t.At("relocated-mods/Selected"));
        });

        Case("MO2 folders: lab provider, source, template and profile write use resolved roots", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Selected", "Selected.esp")], ["Selected"], ["Selected.esp"]);
            File.WriteAllText(Path.Combine(inst, "profiles", "P", "Skyrim.ini"), "[General]\nsLanguage=ENGLISH\n");
            var res = InPlace(t, inst, game, "Selected").Resolve();
            Relocate(t, inst, "mods", "profiles", "overwrite");
            var ctx = new RunContext(new PyDict {
                ["schema"] = 1L, ["id"] = "relocated-lab", ["profile"] = "Prepared",
                ["lab"] = new PyDict { ["instance"] = inst, ["game"] = game, ["templateProfile"] = "P" },
                ["source"] = new PyDict { ["instance"] = inst, ["profile"] = "P" },
                ["subject"] = new PyDict { ["plugin"] = "Selected.esp", ["mod"] = "Selected" }
            }, new PyDict(), t.At("out"));
            if (!File.Exists(LabResolve.ProviderOf(ctx, "Selected.esp").file)) return "lab provider is missing";
            if (!LabResolve.SourceOrder(ctx).Contains("Selected.esp")) return "source order lost the plugin";
            var payload = Candidates.ProfilePayload(ctx, res);
            if (!payload.ContainsKey("Skyrim.ini")) return "template INI was not read";
            string target = Candidates.WriteProfile(ctx, payload);
            return Same("written profile", target, t.At("relocated-profiles/Prepared"))
                ?? (Directory.Exists(Path.Combine(inst, "profiles")) ? "wrote to the obsolete profile root" : null);
        });
    }
}
