using HarnessShared;
using SkyWright.Core;

namespace RunControl;

// Item 59: a mod with several plugins scanned with some of them ticked. Each case goes through the real entry-building
// path: the in-place resolve, the candidate file the probes read, and the probes' own reader of it (HarnessOrderCli),
// which finds the archives and the loose roots.
public static partial class SelfTest
{
    // Multi has three plugins, an archive for two of them and a loose mesh; A is another enabled mod.
    static (string inst, string game) ChoiceWorld(Temp t, bool multiEnabled = true)
    {
        ModFolder[] mods = [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("A", "A.esp")];
        var (inst, game) = World(t, mods, multiEnabled ? ["Multi", "A"] : ["A"],
                                 multiEnabled ? ["Lib.esm", "A.esp", "Main.esp", "Extra.esp"] : ["A.esp"]);
        foreach (string f in new[] { "Main.bsa", "Extra.bsa", "Extra - Textures.bsa", "Lib.bsa", "meshes/multi/rock.nif" })
        {
            string p = PyPath.Join(inst, "mods", "Multi", f);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, "x");
        }
        return (inst, game);
    }

    static RunContext Chosen(Temp t, string inst, string game, PyDict? plugins, string mod = "Multi", string run = "out")
    {
        var entry = InPlaceEntry(inst, game, [mod], ["geometry.object-overlap"]);
        if (plugins is not null) D(entry["selection"])["plugins"] = plugins;
        return new RunContext(entry, new PyDict(), t.At(run));
    }

    // The whole refusal sentence, not a part of it: "untick A." is inside "untick A.esp." (R85).
    static string? RefusesExactly(Action act, string sentence)
    {
        try { act(); }
        catch (Refusal r) { return Same("refusal", r.Message, sentence) ?? (Exit.Of(r) == Exit.Choice ? null : $"'{r.Message}' ends with exit {Exit.Of(r)}, not the choice exit {Exit.Choice}"); }
        return $"expected the refusal '{sentence}'; it was accepted";
    }

    static PyDict Ticks(params string[] plugins) => new() { ["Multi"] = Py.Objs(plugins) };

    // The combined arm's candidate, written as the stages write it and read by the probes' reader.
    static ResolvedConfiguration ReadByProbes(Temp t, string inst, string game, RunContext ctx, PyDict res, string name)
    {
        var combined = Candidates.Files(ctx, res).First(c => c.arm["id"] as string == "combined");
        string file = t.At($"cand-{name}.json");
        Candidates.Write(file, combined.doc);
        return HarnessOrderCli.Resolve("P", PyPath.Join(inst, "profiles", "P"), PyPath.Join(inst, "mods"), PyPath.Join(game, "Data"),
                                       PyPath.Join(inst, "overwrite"), game, file, null, null);
    }

    static string ArchiveNames(ResolvedConfiguration cfg) =>
        string.Join(" ", cfg.Archives.Archives.Select(a => Path.GetFileName(a.Path)).Order(StringComparer.OrdinalIgnoreCase));

    static void PluginChoiceCases()
    {
        Case("case p59a a mod with one plugin ticked loads that plugin, its archive and the whole folder's loose files", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            var ctx = Chosen(t, inst, game, Ticks("Main.esp"));
            var res = ctx.Resolve();
            var by = ArmsById(res);
            string? why = Same("combined plugins", Plugins(by["combined"]), "Base.esm A.esp Main.esp")
                          ?? Same("subject", string.Join(" ", Strings(res["subject"])), "Main.esp")
                          ?? Same("left out", string.Join(" ", Strings(res["leftOut"]).Order(StringComparer.OrdinalIgnoreCase)), "Extra.esp Lib.esm")
                          ?? Same("without-selection plugins", Plugins(by["without-selection"]), "Base.esm A.esp");
            if (why != null) return why;
            // the write gate names the plugins the check left out from the candidate's provenance; the arm without the mod has none
            var files = Candidates.Files(ctx, res);
            string LeftOutOf(string arm) => string.Join(" ", Py.ListOrEmpty(D(files.First(c => c.arm["id"] as string == arm).doc["Provenance"]).Get("leftOut")).Select(S)
                                                                .Order(StringComparer.OrdinalIgnoreCase));
            why = Same("the combined candidate's left-out plugins", LeftOutOf("combined"), "Extra.esp Lib.esm")
                  ?? Same("the without-selection candidate's left-out plugins", LeftOutOf("without-selection"), "")
                  ?? Same("the without-selection arm's role (B-12)", S(ArmsById(res)["without-selection"]["role"]), "the profile without the selected mods");
            if (why != null) return why;
            var cfg = ReadByProbes(t, inst, game, ctx, res, "main");
            if (cfg.Refused) return "the probes' reader refused the candidate: " + cfg.RefusedReason;
            why = Same("loaded by the probes", string.Join(" ", cfg.Plugins.Select(p => p.Name)), "Base.esm A.esp Main.esp")
                  ?? Same("archives", ArchiveNames(cfg), "Main.bsa");
            if (why != null) return why;
            // the loose files: the whole Multi folder is a root of the view, so its mesh resolves
            var roots = HarnessOrderCli.LooseRoots(PyPath.Join(inst, "overwrite"), PyPath.Join(inst, "mods"), PyPath.Join(game, "Data"), cfg.EnabledMods);
            return roots.Any(r => r.Name == "Multi" && File.Exists(Path.Combine(r.Dir, "meshes", "multi", "rock.nif")))
                ? null : $"the folder's loose mesh is not in the view ({string.Join(", ", roots.Select(r => r.Name))})";
        });
        Case("case p59h R16: an arm the ticks left plugins out of does not call itself the profile as it is, and the scope sentence names the ticked plugins", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            var some = Chosen(t, inst, game, Ticks("Main.esp")).Resolve();
            var whole = Chosen(t, inst, game, null, run: "whole").Resolve();
            using var t2 = new Temp();
            var (inst2, game2) = ChoiceWorld(t2, multiEnabled: false);
            var switched = Chosen(t2, inst2, game2, Ticks("Main.esp")).Resolve();
            string Sentence(PyDict res) => ScopeRules.Line(new PyDict { ["targets"] = new List<object?>() }, res, new PyDict());
            return Same("role, a plugin left out", S(ArmsById(some)["combined"]["role"]), "the profile without the unticked plugins")
                   ?? Same("role, the whole mod", S(ArmsById(whole)["combined"]["role"]), "the profile as it is")
                   ?? Same("role, the mod switched on and a plugin left out", S(ArmsById(switched)["combined"]["role"]),
                           "the profile with the selected mods enabled, without the unticked plugins")
                   ?? Same("scope sentence, one plugin of the mod", Sentence(some), "Main.esp of Multi places nothing in any cell, so no other plugin shares its cells.")
                   ?? Same("scope sentence, the whole mod", Sentence(whole), "Multi places nothing in any cell, so no other plugin shares its cells.");
        });
        Case("case p59b the ticked plugins are placed by the same rule as a whole mod", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            var whole = ArmsById(Chosen(t, inst, game, null).Resolve());
            var part = ArmsById(Chosen(t, inst, game, Ticks("Lib.esm", "Extra.esp"), run: "out2").Resolve());
            // the order of a whole mod with Main.esp taken out
            var want = Strings(whole["combined"]["plugins"]).Where(p => p != "Main.esp");
            string? why = Same("profile order", Plugins(part["combined"]), string.Join(" ", want));
            if (why != null) return why;
            // a mod MO2 has disabled: its ticked plugins are appended as a whole mod's are, the master after the masters
            using var t2 = new Temp();
            var (inst2, game2) = ChoiceWorld(t2, multiEnabled: false);
            var off = ArmsById(Chosen(t2, inst2, game2, Ticks("Lib.esm", "Extra.esp")).Resolve());
            var offWhole = ArmsById(Chosen(t2, inst2, game2, null, run: "out2").Resolve());
            return Same("disabled mod, whole", Plugins(offWhole["combined"]), "Base.esm Lib.esm A.esp Extra.esp Main.esp")
                   ?? Same("disabled mod, two ticked", Plugins(off["combined"]), "Base.esm Lib.esm A.esp Extra.esp")
                   ?? Same("appended", string.Join(" ", Strings(off["combined"]["appendedPlugins"])), "Extra.esp Lib.esm");
        });
        Case("case p59c two plugin choices of one mod are two configurations; every plugin ticked is the whole mod", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            (string fp, PyDict key) Of(PyDict? choice, string run)
            {
                var ctx = Chosen(t, inst, game, choice, run: run);
                var res = ctx.Resolve();
                var cfg = ReadByProbes(t, inst, game, ctx, res, run);
                var key = PrepReuse.Key(inst, "P", game, Strings(res["selection"]), L(res["arms"]).Select(D), new PyDict(), null, ctx.Folders,
                                        Py.DictOrEmpty(res.Get("pluginChoice")));
                return (cfg.Identity("load-time", "baseline").Fingerprint, key);
            }
            var main = Of(Ticks("Main.esp"), "r1");
            var extra = Of(Ticks("Extra.esp", "Lib.esm"), "r2");
            var whole = Of(null, "r3");
            var all = Of(Ticks("Main.esp", "Extra.esp", "Lib.esm"), "r4");
            if (main.fp == extra.fp || main.fp == whole.fp) return "two plugin choices share a configuration identity";
            if (Py.Eq(main.key["identity"], extra.key["identity"])) return "two plugin choices share a preparation key's identity";
            if (Py.Eq(main.key["identity"], whole.key["identity"])) return "a plugin choice shares the whole mod's preparation key";
            if (all.fp != whole.fp) return "every plugin ticked is not the same configuration as the whole mod";
            return Py.Eq(all.key["identity"], whole.key["identity"]) ? null : "every plugin ticked has another preparation key than the whole mod";
        });
        Case("case p59e R14, R78: an unticked plugin with a copy in overwrite is left out by its name of both arms, not loaded from there", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            WritePlugin(PyPath.Join(inst, "overwrite", "Extra.esp"), ["Base.esm"]);
            var ctx = Chosen(t, inst, game, Ticks("Main.esp"));
            var res = ctx.Resolve();
            string? why = Same("combined plugins", Plugins(ArmsById(res)["combined"]), "Base.esm A.esp Main.esp")
                          ?? Same("left out", string.Join(" ", Strings(res["leftOut"]).Order(StringComparer.OrdinalIgnoreCase)), "Extra.esp Lib.esm")
                          // R78 (decision ii): the arm without the mods leaves the unticked name out too, and says so once
                          ?? Same("without-selection plugins", Plugins(ArmsById(res)["without-selection"]), "Base.esm A.esp")
                          ?? Same("baseline", string.Join(" ", Strings(res["baseline"])), "Base.esm A.esp");
            if (why != null) return why;
            var files = Candidates.Files(ctx, res);
            string LeftOutOf(string arm) => string.Join(" ", Py.ListOrEmpty(D(files.First(c => c.arm["id"] as string == arm).doc["Provenance"]).Get("leftOut")).Select(S));
            why = Same("the without-selection candidate's left-out plugins", LeftOutOf("without-selection"), "Extra.esp")
                  ?? Same("the without-selection arm's role (B-12)", S(ArmsById(res)["without-selection"]["role"]), "the profile without the selected mods and without Extra.esp");
            if (why != null) return why;
            var cfg = ReadByProbes(t, inst, game, ctx, res, "overwrite");
            if (cfg.Refused) return "the probes' reader refused the candidate: " + cfg.RefusedReason;
            // B-7: the record runcontrol wrote to disk, read back through the reader the write uses (ScanPlugins.Read)
            var written = CandidateFile.Read(t.At("cand-overwrite.json")).Provenance?.GetValueOrDefault(ScanPlugins.Key) is { } pr ? ScanPlugins.Read(pr) : new();
            return Same("loaded by the probes", string.Join(" ", cfg.Plugins.Select(p => p.Name)), "Base.esm A.esp Main.esp")
                   ?? Same("the written record's left-out plugins, as the write reads them (B-7)",
                           string.Join(" ", written.SelectMany(m => m.LeftOut).Order(StringComparer.OrdinalIgnoreCase)), "Extra.esp Lib.esm");
        });
        Case("case p59f R12: a kept plugin whose master is unticked is refused with what to change, in its own mod or another", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            WritePlugin(PyPath.Join(inst, "mods", "Multi", "Main.esp"), ["Base.esm", "Lib.esm"]);
            string? why = Refuses(() => Chosen(t, inst, game, Ticks("Main.esp")).Resolve(),
                                  "Main.esp of Multi needs Lib.esm, which is unticked; tick Lib.esm too, or untick Main.esp.");
            if (why != null) return why;
            var ctx = Chosen(t, inst, game, Ticks("Main.esp", "Lib.esm"), run: "both");
            var res = ctx.Resolve();
            why = Same("combined plugins", Plugins(ArmsById(res)["combined"]), "Base.esm Lib.esm A.esp Main.esp");
            if (why != null) return why;
            var cfg = ReadByProbes(t, inst, game, ctx, res, "master");
            if (cfg.Refused) return "the probes' reader refused the candidate with its master ticked: " + cfg.RefusedReason;
            using var t2 = new Temp();
            var (inst2, game2) = ChoiceWorld(t2);
            WritePlugin(PyPath.Join(inst2, "mods", "A", "A.esp"), ["Base.esm", "Lib.esm"]);
            return Refuses(() => Chosen(t2, inst2, game2, Ticks("Main.esp")).Resolve(),
                           "A.esp of A needs Lib.esm of Multi, which is unticked; tick Lib.esm too, or uncheck A.esp in MO2's Plugins tab.");
        });
        Case("case p59i R75: a kept plugin whose master MO2 has unchecked is refused at the resolve, as unticked where it has a box and as off in MO2 where it has none", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            string ptxt = PyPath.Join(inst, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt, File.ReadAllText(ptxt).Replace("*Extra.esp", "Extra.esp").Replace("*Lib.esm", "Lib.esm"));
            WritePlugin(PyPath.Join(inst, "mods", "Multi", "Extra.esp"), ["Base.esm", "Lib.esm"]);
            string? why = Refuses(() => Chosen(t, inst, game, Ticks("Main.esp", "Extra.esp")).Resolve(),
                                  "Extra.esp of Multi needs Lib.esm, which is unticked; tick Lib.esm too, or untick Extra.esp.");
            if (why != null) return why;
            var ctx = Chosen(t, inst, game, Ticks("Main.esp", "Extra.esp", "Lib.esm"), run: "all");
            var res = Resolved(ctx, out why);
            if (res is null) return "with the master ticked too: " + why;
            if ((why = Same("with the master ticked too", Plugins(ArmsById(res)["combined"]), "Base.esm Lib.esm A.esp Main.esp Extra.esp")) != null) return why;
            var cfg = ReadByProbes(t, inst, game, ctx, res, "master-on");
            if (cfg.Refused) return "the probes' reader refused the candidate with its master ticked: " + cfg.RefusedReason;
            using var t2 = new Temp();
            var (inst2, game2) = ChoiceWorld(t2);
            string ptxt2 = PyPath.Join(inst2, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt2, File.ReadAllText(ptxt2).Replace("*A.esp", "A.esp"));
            WritePlugin(PyPath.Join(inst2, "mods", "Multi", "Main.esp"), ["Base.esm", "A.esp"]);
            return Refuses(() => Chosen(t2, inst2, game2, null).Resolve(),
                           "Main.esp of Multi needs A.esp of A, which is off in MO2; check A.esp in MO2's Plugins tab, or untick Main.esp.");
        });
        Case("case p59g R13: a plugin MO2 has unchecked starts unticked; ticked, it loads at its own place; one not listed is refused when ticked", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            string ptxt = PyPath.Join(inst, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt, File.ReadAllText(ptxt).Replace("*Extra.esp", "Extra.esp"));
            const string asMo2 = "Base.esm Lib.esm A.esp Main.esp";
            var none = Resolved(Chosen(t, inst, game, null, run: "none"), out string? why);
            if (none is null) return "the mod as MO2 has it: " + why;
            if ((why = Same("the mod as MO2 has it", Plugins(ArmsById(none)["combined"]), asMo2)) != null) return why;
            var same = Resolved(Chosen(t, inst, game, Ticks("Main.esp", "Lib.esm"), run: "same"), out why);
            if (same is null) return "MO2's checked plugins ticked: " + why;
            if ((why = Same("MO2's checked plugins ticked", Plugins(ArmsById(same)["combined"]), asMo2)) != null) return why;
            if (D(same["pluginChoice"]).Count != 0) return "ticking just MO2's checked plugins was recorded as a choice, so it is another configuration";
            var ctx = Chosen(t, inst, game, Ticks("Main.esp", "Extra.esp", "Lib.esm"), run: "on");
            var on = Resolved(ctx, out why);
            if (on is null) return "a ticked plugin MO2 has unchecked was not loaded: " + why;
            if ((why = Same("ticked though MO2 has it unchecked", Plugins(ArmsById(on)["combined"]), asMo2 + " Extra.esp")) != null) return why;
            var cfg = ReadByProbes(t, inst, game, ctx, on, "checked-on");
            if (cfg.Refused) return "the probes' reader refused the candidate: " + cfg.RefusedReason;
            if ((why = Same("loaded by the probes", string.Join(" ", cfg.Plugins.Select(p => p.Name)), asMo2 + " Extra.esp")) != null) return why;
            // a plugin of the mod that loadorder.txt does not list starts unticked (the scan as before); ticked, it cannot be
            // placed as MO2 would, so it is refused, never dropped
            WritePlugin(PyPath.Join(inst, "mods", "Multi", "Late.esp"), ["Base.esm"]);
            var late = Resolved(Chosen(t, inst, game, null, run: "late-off"), out why);
            if (late is null) return "a plugin loadorder.txt does not list, left as it is: " + why;
            if ((why = Same("a plugin loadorder.txt does not list, left as it is", Plugins(ArmsById(late)["combined"]), asMo2)) != null) return why;
            return Refuses(() => Chosen(t, inst, game, Ticks("Main.esp", "Lib.esm", "Late.esp"), run: "late").Resolve(),
                           "Late.esp of Multi is ticked, but the profile's loadorder.txt does not list it, so it cannot be placed as MO2 would; "
                           + "open the profile in MO2 once so it lists Late.esp, or untick it.");
        });
        Case("case p59l R101, R85: a master no folder has, or one in Data or overwrite that loadorder.txt does not list, is refused at resolve in one sentence", () =>
        {
            string? Run(string master, Action<string, string>? place, string mod, string plugin, string want)
            {
                using var t = new Temp();
                var (inst, game) = ChoiceWorld(t);
                place?.Invoke(inst, game);
                WritePlugin(PyPath.Join(inst, "mods", mod, plugin), ["Base.esm", master]);
                return RefusesExactly(() => Chosen(t, inst, game, null, mod: mod).Resolve(), want);
            }
            return Run("Framework.esm", null, "Multi", "Main.esp",
                       "Main.esp of Multi needs Framework.esm, which is not installed; install it, or untick Main.esp.")
                   // R85: a one-plugin mod has no plugin box, so the remedy is the mod's
                   ?? Run("Framework.esm", null, "A", "A.esp", "A.esp of A needs Framework.esm, which is not installed; install it, or untick A.")
                   ?? Run("Frame.esm", (_, game) => WritePlugin(PyPath.Join(game, "Data", "Frame.esm"), esm: true), "Multi", "Main.esp",
                          "Main.esp of Multi needs Frame.esm, which is in the game's Data folder but the profile's loadorder.txt does not list it; "
                          + "open the profile in MO2 once so it lists Frame.esm, or untick Main.esp.")
                   ?? Run("Over.esm", (inst, _) => WritePlugin(PyPath.Join(inst, "overwrite", "Over.esm"), esm: true), "Multi", "Main.esp",
                          "Main.esp of Multi needs Over.esm, which is in MO2's overwrite folder but the profile's loadorder.txt does not list it; "
                          + "open the profile in MO2 once so it lists Over.esm, or untick Main.esp.");
        });
        Case("case p59q B-4: a master in an enabled mod that loadorder.txt does not list is refused at resolve in one sentence", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("FrameMod", "Frame.esm")], ["Multi", "FrameMod"],
                                     ["Lib.esm", "Main.esp", "Extra.esp"]);
            WritePlugin(PyPath.Join(inst, "mods", "Multi", "Main.esp"), ["Base.esm", "Frame.esm"]);
            return RefusesExactly(() => Chosen(t, inst, game, null).Resolve(),
                                  "Main.esp of Multi needs Frame.esm of FrameMod, which the profile's loadorder.txt does not list; "
                                  + "open the profile in MO2 once so it lists Frame.esm, or untick Main.esp.");
        });
        Case("case p59r B-3, V1-2: a ticked plugin whose loading copy sits in MO2's overwrite is in the record by its name, and the scan says it cannot see it", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            WritePlugin(PyPath.Join(inst, "overwrite", "Main.esp"), ["Base.esm"]);
            var (why, rec, line, headline) = ThroughScope(t, inst, game, Ticks("Main.esp"));
            if (why != null) return why;
            return Same("kept", string.Join(" ", rec!.Kept), "Main.esp") ?? Same("left out", string.Join(" ", rec.LeftOut), "Extra.esp Lib.esm")
                   ?? Same("switched on", string.Join(" ", rec.SwitchedOn), "")
                   ?? Same("headline", headline,
                           "Checked none of Multi's plugins. Main.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot see it. "
                           + "The loose files in the mod's folder still load.")
                   ?? Same("scope sentence", line,
                           "Main.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot see it. Multi has no plugin this check "
                           + "can see, and no placed object uses any of its 1 mesh file, so object overlap and placement contact have nothing of it to compare. "
                           + "Worn and actor meshes (body and armour replacers) are not measured, nor are its textures (0 files). With no plugin to read, the "
                           + "two checks cannot be ruled out, so they show as not complete; that is not a fault in the mod.")
                   ?? Same("not seen", Unseen(rec), "Main.esp in overwrite, replaced");
        });
        Case("case p59s B-3, V1-2: a plugin ticked though MO2 has it off, whose loading copy sits in MO2's overwrite, is switched on by its name and said apart", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            string ptxt = PyPath.Join(inst, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt, File.ReadAllText(ptxt).Replace("*Extra.esp", "Extra.esp"));
            WritePlugin(PyPath.Join(inst, "overwrite", "Extra.esp"), ["Base.esm"]);
            var (why, rec, line, headline) = ThroughScope(t, inst, game, Ticks("Main.esp", "Extra.esp", "Lib.esm"));
            if (why != null) return why;
            return Same("kept", string.Join(" ", rec!.Kept), "Extra.esp Lib.esm Main.esp") ?? Same("switched on", string.Join(" ", rec.SwitchedOn), "Extra.esp")
                   ?? Same("headline", headline,
                           "Checked only Lib.esm and Main.esp of Multi. Extra.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot "
                           + "see it; this check loads that copy as if checked, which MO2 has off.")
                   ?? Same("scope sentence", line,
                           "Extra.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot see it; this check loads that copy as if "
                           + "checked, which MO2 has off. Lib.esm and Main.esp of Multi edits 1 interior (Room); no other enabled plugin besides the base game "
                           + "touches those cells or the 2 cells around them (persistent references placed into those cells are not read). No placed object "
                           + "uses any of Multi's meshes.")
                   ?? Same("not seen", Unseen(rec), "Extra.esp in overwrite, replaced");
        });
        Case("case p59u V1-2b: a ticked plugin whose copy replaces a lower mod's, which loads without the mod too, is not named checked, and the scan says why", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("Lower", "Main.esp"), Mod("A", "A.esp")],
                                     ["Multi", "Lower", "A"], ["Lib.esm", "A.esp", "Main.esp", "Extra.esp"]);
            Directory.CreateDirectory(PyPath.Join(inst, "mods", "Multi", "meshes"));
            File.WriteAllText(PyPath.Join(inst, "mods", "Multi", "meshes", "rock.nif"), "x");
            var (why, rec, line, headline) = ThroughScope(t, inst, game, Ticks("Main.esp", "Lib.esm"));
            if (why != null) return why;
            return Same("kept", string.Join(" ", rec!.Kept), "Lib.esm Main.esp") ?? Same("left out", string.Join(" ", rec.LeftOut), "Extra.esp")
                   ?? Same("headline", headline,
                           "Checked only Lib.esm of Multi. Main.esp of Multi replaces the Main.esp in Lower, which still loads without Multi, so this check "
                           + "compares its objects only in the cells the checked plugins edit. The loose files in the mod's folder still load.")
                   ?? Same("scope sentence", line,
                           "Main.esp of Multi replaces the Main.esp in Lower, which still loads without Multi, so this check compares its objects only in the "
                           + "cells the checked plugins edit. Lib.esm of "
                           + "Multi edits 1 interior (Room); no other enabled plugin besides the base game touches those cells or the 2 cells around them "
                           + "(persistent references placed into those cells are not read). No placed object uses any of Multi's meshes.")
                   ?? Same("not seen", Unseen(rec), "Main.esp in Lower, not replaced");
        });
        // RB0-1: two whole mods ticked, one of which has every plugin unseen; the results' headline says so, and the scope
        // sentence names only the mod it evaluates
        string? TwoMods(bool shadow)
        {
            using var t = new Temp();
            ModFolder[] mods = shadow ? [Mod("X", "X.esp"), Mod("Lower", "X.esp"), Mod("Y", "Y.esp"), Mod("A", "A.esp")] : [Mod("X", "X.esp"), Mod("Y", "Y.esp"), Mod("A", "A.esp")];
            var (inst, game) = World(t, mods, mods.Select(m => m.Name).ToArray(), ["A.esp", "X.esp", "Y.esp"]);
            if (!shadow) WritePlugin(PyPath.Join(inst, "overwrite", "X.esp"), ["Base.esm"]);
            // the fixture: where each copy of X.esp sits, and no mesh anywhere
            string? why = Same("copies of X.esp", string.Join(" ", Directory.EnumerateFiles(inst, "X.esp", SearchOption.AllDirectories)
                                   .Select(f => Path.GetRelativePath(inst, f).Replace('\\', '/')).Order(StringComparer.Ordinal)),
                               shadow ? "mods/Lower/X.esp mods/X/X.esp" : "mods/X/X.esp overwrite/X.esp")
                          ?? Same("meshes", Directory.EnumerateFiles(inst, "*.nif", SearchOption.AllDirectories).Count().ToString(), "0");
            if (why != null) return why;
            var (bad, written, line, headline) = ThroughScopeOf(t, inst, game, ["X", "Y"], null);
            if (bad != null) return bad;
            string unseen = shadow ? "X.esp of X replaces the X.esp in Lower, which still loads without X, so this check compares its objects only in the cells the checked plugins edit."
                                   : "X.esp of X is replaced by the copy in MO2's overwrite folder, so this check cannot see it.";
            // the headline as the app reads it from the combined candidate: whole mods are ticked, so the record is written only
            // because X has a plugin the scan does not see; the scope sentence credits only Y with the cells
            return Same("headline", headline, "Checked none of X's plugins. " + unseen)
                   ?? Same("checked of each mod", string.Join("; ", written!.Select(m => $"{m.Mod}: {string.Join(" ", m.Checked)}")), "X: ; Y: Y.esp")
                   ?? Same("scope sentence", line, unseen + " Y edits 1 interior (Room); no other enabled plugin besides the base game touches those cells or the "
                                                    + "2 cells around them (persistent references placed into those cells are not read).");
        }
        Case("case p59v RB0-1: two whole mods ticked, X's only plugin replaced by a copy in MO2's overwrite: the headline says X is not checked, the scope sentence that only Y edits the cells", () => TwoMods(shadow: false));
        Case("case p59w RB0-1: two whole mods ticked, X's only plugin replacing a lower mod's: the headline says X is not compared, the scope sentence that only Y edits the cells", () => TwoMods(shadow: true));
        Case("case p59x RB0-6: a ticked mod whose only ticked plugin is replaced by a copy in MO2's overwrite, with no mesh, is refused; with a mesh, or the copy moved out, it is not", () =>
        {
            (string? why, string? line) Run(bool mesh, bool overwriteCopy)
            {
                using var t = new Temp();
                var (inst, game) = World(t, [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("A", "A.esp")], ["Multi", "A"], ["Lib.esm", "A.esp", "Main.esp", "Extra.esp"]);
                if (overwriteCopy) WritePlugin(PyPath.Join(inst, "overwrite", "Main.esp"), ["Base.esm"]);
                if (mesh)
                {
                    Directory.CreateDirectory(PyPath.Join(inst, "mods", "Multi", "meshes", "multi"));
                    File.WriteAllText(PyPath.Join(inst, "mods", "Multi", "meshes", "multi", "rock.nif"), "x");
                }
                // the fixture: Multi's folder holds a loose file exactly when the case gives it a mesh; the copy in overwrite as the case says
                if (ScanPlugins.HasLooseFiles(PyPath.Join(inst, "mods", "Multi")) != mesh) return ($"the fixture: Multi's loose files are not {mesh}", null);
                if (File.Exists(PyPath.Join(inst, "overwrite", "Main.esp")) != overwriteCopy) return ("the fixture: overwrite's Main.esp is not as the case says", null);
                var (why, _, line, _) = ThroughScopeOf(t, inst, game, ["Multi"], Ticks("Main.esp"));
                return (why, line);
            }
            var refused = Run(mesh: false, overwriteCopy: true);
            string? bad = Same("no mesh", refused.why, $"exit {Exit.Choice}: scope: REFUSED: Nothing of Multi would be checked: Main.esp of Multi is replaced by the copy in "
                                                         + "MO2's overwrite folder, and Multi has no mesh; move that copy out of MO2's overwrite folder, or pick another mod.");
            if (bad != null) return bad;
            var meshed = Run(mesh: true, overwriteCopy: true);
            if (meshed.why != null) return "with one mesh: " + meshed.why;
            bad = Same("with one mesh, today's words", meshed.line,
                       "Main.esp of Multi is replaced by the copy in MO2's overwrite folder, so this check cannot see it. Multi has no plugin this check "
                       + "can see, and no placed object uses any of its 1 mesh file, so object overlap and placement contact have nothing of it to compare. "
                       + "Worn and actor meshes (body and armour replacers) are not measured, nor are its textures (0 files). With no plugin to read, the "
                       + "two checks cannot be ruled out, so they show as not complete; that is not a fault in the mod.");
            if (bad != null) return bad;
            // the remedy holds: with the copy moved out of overwrite, Multi's own Main.esp is checked
            var moved = Run(mesh: false, overwriteCopy: false);
            return moved.why != null ? "with the copy moved out: " + moved.why
                : Same("with the copy moved out", moved.line, "Main.esp of Multi edits 1 interior (Room); no other enabled plugin besides the base game touches "
                                                              + "those cells or the 2 cells around them (persistent references placed into those cells are not read).");
        });
        Case("case p59y RB0-6: a ticked mod whose only plugin replaces a lower mod's, with no mesh, is refused; with the lower mod ticked too, it is not", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp"), Mod("Lower", "Main.esp"), Mod("A", "A.esp")], ["Multi", "Lower", "A"], ["A.esp", "Main.esp"]);
            string? why = Same("meshes", Directory.EnumerateFiles(inst, "*.nif", SearchOption.AllDirectories).Count().ToString(), "0");
            if (why != null) return why;
            var (refused, _, _, _) = ThroughScopeOf(t, inst, game, ["Multi"], null);
            why = Same("refusal", refused, $"exit {Exit.Choice}: scope: REFUSED: Nothing of Multi would be checked: Main.esp of Multi replaces the Main.esp in Lower, "
                                           + "which still loads without Multi, and Multi has no mesh; tick Lower too, or pick another mod.");
            if (why != null) return why;
            using var t2 = new Temp();
            var (inst2, game2) = World(t2, [Mod("Multi", "Main.esp"), Mod("Lower", "Main.esp"), Mod("A", "A.esp")], ["Multi", "Lower", "A"], ["A.esp", "Main.esp"]);
            var (bad, _, line, _) = ThroughScopeOf(t2, inst2, game2, ["Multi", "Lower"], null);
            return bad != null ? "with Lower ticked too: " + bad
                : Same("with Lower ticked too", line, "Main.esp of Lower is replaced by the copy in Multi, so this check cannot see it. Multi edits 1 interior (Room); "
                                                      + "no other enabled plugin besides the base game touches those cells or the 2 cells around them (persistent "
                                                      + "references placed into those cells are not read).");
        });
        Case("case p59z RB0c-6: a ticked mod whose only plugin a higher mod replaces is refused with advice that gets its own copy checked, and the advice holds", () =>
        {
            // High (enabled, not ticked) is above Multi in MO2's priority and has Multi's Main.esp too; no mesh anywhere
            (string? why, string? line) Run(string[] ticked, string[] enabled)
            {
                using var t = new Temp();
                var (inst, game) = World(t, [Mod("Multi", "Main.esp"), Mod("High", "Main.esp"), Mod("A", "A.esp")], enabled, ["A.esp", "Main.esp"]);
                string order = string.Join(" ", File.ReadAllLines(PyPath.Join(inst, "profiles", "P", "modlist.txt")));
                if (Same("the fixture's modlist", order, string.Join(" ", enabled.Select(m => "+" + m))) is { } fx) return (fx, null);
                if (Directory.EnumerateFiles(inst, "*.nif", SearchOption.AllDirectories).Any()) return ("the fixture has a mesh", null);
                var (why, _, line, _) = ThroughScopeOf(t, inst, game, ticked, null);
                return (why, line);
            }
            var refused = Run(["Multi"], ["High", "Multi", "A"]);
            string? bad = Same("refusal", refused.why, $"exit {Exit.Choice}: scope: REFUSED: Nothing of Multi would be checked: Main.esp of Multi is replaced by the copy in "
                                                       + "High, and Multi has no mesh; give Multi a higher priority than High in MO2 and tick High too, or pick another mod.");
            if (bad != null) return bad;
            // the advice followed: Multi above High, both ticked; Multi's own Main.esp is checked
            var followed = Run(["Multi", "High"], ["Multi", "High", "A"]);
            return followed.why != null ? "with the advice followed: " + followed.why
                : Same("with the advice followed", followed.line, "Main.esp of High is replaced by the copy in Multi, so this check cannot see it. Multi edits 1 interior "
                                                                  + "(Room); no other enabled plugin besides the base game touches those cells or the 2 cells around them "
                                                                  + "(persistent references placed into those cells are not read).");
        });
        Case("case p59za RB0c-6: a ticked mod whose only plugin is not checked and whose only archive the game does not load is refused as having no mesh the game loads", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp"), Mod("Lower", "Main.esp"), Mod("A", "A.esp")], ["Multi", "Lower", "A"], ["A.esp", "Main.esp"]);
            File.WriteAllText(PyPath.Join(inst, "mods", "Multi", "Loose.bsa"), "x");   // named after no plugin, so the game does not load it
            string? why = Same("meshes", Directory.EnumerateFiles(inst, "*.nif", SearchOption.AllDirectories).Count().ToString(), "0")
                          ?? Same("archives", string.Join(" ", Directory.EnumerateFiles(inst, "*.bsa", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(inst, f).Replace('\\', '/'))),
                                  "mods/Multi/Loose.bsa");
            if (why != null) return why;
            var (refused, _, _, _) = ThroughScopeOf(t, inst, game, ["Multi"], null, archives: true);
            return Same("refusal", refused, $"exit {Exit.Choice}: scope: REFUSED: Nothing of Multi would be checked: Main.esp of Multi replaces the Main.esp in Lower, "
                                            + "which still loads without Multi, and Multi has no mesh the game loads; tick Lower too, or pick another mod.");
        });
        Case("case rb3-2: the ticked mod's own copy of a plugin it does not check is named as the mod's, not among the other enabled plugins", () =>
        {
            // Sel ships Dup.esp, which replaces Other's (still enabled): the real resolve records it as Sel's, loaded, not checked.
            // The scope is the shape scopeprobe wrote for B3's real scan P: Sel.esp's one interior, and the plugins with records there.
            using var t = new Temp();
            var (inst, game) = World(t, ShadowMods, ShadowEnabled, ShadowPlugins);
            var res = Chosen(t, inst, game, null, mod: "Sel").Resolve();
            var sel = InPlaceResolve.RecordOf(res).Single(r => r.Mod == "Sel");
            string? fx = Same("Sel's unseen plugin", string.Join(" ", sel.NotSeen.Select(u => $"{u.Plugin}@{u.Where}:{(u.Replaced ? "replaced" : "own copy")}")), "Dup.esp@Other:own copy");
            if (fx != null) return fx;
            var scope = D(PyJson.Loads("""
                {"targets": [{"name": "Sel.esp", "footprint": {"placed": {"cells": [{"cell": "000802:Base.esm", "kind": "interior", "name": "Room"}]}}}],
                 "locationContributors": {"complete": true, "locations": [{"cell": "000802:Base.esm", "plugins": [{"name": "Dup.esp"}, {"name": "Sel.esp"}, {"name": "Third.esp"}]}]},
                 "nearby": {"ring": 2, "plugins": []}}
                """));
            return Same("scope sentence", ScopeRules.Line(scope, res, new PyDict()),
                        "Sel.esp of Sel edits 1 interior (Room); 1 other enabled plugin touches those cells or the 2 cells around them: Third.esp. Sel's own Dup.esp also touches them.");
        });
        Case("case p59m R108: a master whose only copy is in a mod MO2 has off names the mod to enable, checked in plugins.txt or not", () =>
        {
            string? Run(bool listedUnchecked, string want)
            {
                using var t = new Temp();
                var (inst, game) = ChoiceWorld(t);
                WritePlugin(PyPath.Join(inst, "mods", "LibMod", "Lib2.esm"), ["Base.esm"], esm: true);
                string prof = PyPath.Join(inst, "profiles", "P");
                File.AppendAllText(PyPath.Join(prof, "modlist.txt"), "-LibMod\r\n");
                if (listedUnchecked)
                {
                    File.AppendAllText(PyPath.Join(prof, "loadorder.txt"), "Lib2.esm\r\n");
                    File.AppendAllText(PyPath.Join(prof, "plugins.txt"), "Lib2.esm\r\n");
                }
                WritePlugin(PyPath.Join(inst, "mods", "Multi", "Main.esp"), ["Base.esm", "Lib2.esm"]);
                return RefusesExactly(() => Chosen(t, inst, game, null).Resolve(), want);
            }
            return Run(true, "Main.esp of Multi needs Lib2.esm of LibMod, which is off in MO2; enable LibMod in MO2 and check Lib2.esm in its Plugins tab, or untick Main.esp.")
                   ?? Run(false, "Main.esp of Multi needs Lib2.esm of LibMod, which is off in MO2; enable LibMod in MO2, or untick Main.esp.");
        });
        Case("case p59n R94: a mixed folder's plugins are Core's rule through Resolve, and a folder that cannot be read says so", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Mixed", ("A2.esp", ["Base.esm"]), ("B.ESM", ["Base.esm"]), ("c.esl", ["Base.esm"]))],
                                     ["Mixed"], ["B.ESM", "c.esl", "A2.esp"]);
            string dir = PyPath.Join(inst, "mods", "Mixed");
            File.WriteAllText(PyPath.Join(dir, "x.esp.bak"), "x");
            File.WriteAllText(PyPath.Join(dir, "notes.txt"), "x");
            Directory.CreateDirectory(PyPath.Join(dir, "Sub.esp"));
            PyDict res;
            try { res = Chosen(t, inst, game, null, mod: "Mixed").Resolve(); }
            catch (Refusal r) { return "the mixed folder was refused: " + r.Message; }
            string? why = Same("combined plugins", Plugins(ArmsById(res)["combined"]), "Base.esm B.ESM c.esl A2.esp");
            if (why != null) return why;
            // the folder cannot be read: Core's one sentence, not a folder with no plugins
            var info = new DirectoryInfo(dir);
            var sec = info.GetAccessControl();
            var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            sec.AddAccessRule(deny);
            info.SetAccessControl(sec);
            try
            {
                Chosen(t, inst, game, null, mod: "Mixed", run: "locked").Resolve();
                return "a folder that cannot be read was resolved";
            }
            catch (PluginFolderUnreadableException u)
            {
                return u.Message.StartsWith($"the folder {dir} cannot be read (") && u.Message.EndsWith("); check that Windows lets you open it, then try again.")
                    ? null : "the sentence: " + u.Message;
            }
            finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }
        });
        Case("case p59t B-5: the reader for --enable/--disable orders reads a folder's plugins through Core, and a folder that cannot be read says so", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [new ModFolder("Mixed", ("A2.esp", ["Base.esm"]), ("B.ESM", ["Base.esm"]))], ["Mixed"], ["B.ESM", "A2.esp"]);
            string dir = PyPath.Join(inst, "mods", "Mixed");
            File.WriteAllText(PyPath.Join(dir, "x.esp.bak"), "x");
            var comp = Mo2LoadOrder.ReadComposition(PyPath.Join(inst, "profiles", "P"));
            Dictionary<string, string> Map() => HarnessShared.SyntheticOrder.BuildFilenameMap(comp, PyPath.Join(inst, "mods"), PyPath.Join(game, "Data"), PyPath.Join(inst, "overwrite"));
            string? why = Same("the folder's plugins", string.Join(" ", Map().Keys.Where(k => !k.Equals("Base.esm", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase)),
                               "A2.esp B.ESM");
            if (why != null) return why;
            var info = new DirectoryInfo(dir);
            var sec = info.GetAccessControl();
            var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
            sec.AddAccessRule(deny);
            info.SetAccessControl(sec);
            try
            {
                var got = Map();
                return $"a folder that cannot be read was read as holding {got.Count} plugin(s)";
            }
            catch (PluginFolderUnreadableException u)
            {
                return u.Message.StartsWith($"the folder {dir} cannot be read (") ? null : "the sentence: " + u.Message;
            }
            finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }
        });
        Case("case p59o R85: a plugin name ticked in one ticked mod and unticked in another is refused: it is one plugin in the load order", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("Two", "Two.esp", "Extra.esp")],
                                     ["Multi", "Two"], ["Lib.esm", "Main.esp", "Extra.esp", "Two.esp"]);
            var entry = InPlaceEntry(inst, game, ["Multi", "Two"], ["geometry.object-overlap"]);
            D(entry["selection"])["plugins"] = new PyDict { ["Multi"] = Py.Objs(["Main.esp", "Extra.esp", "Lib.esm"]), ["Two"] = Py.Objs(["Two.esp"]) };
            return RefusesExactly(() => new RunContext(entry, new PyDict(), t.At("out")).Resolve(),
                                  "Extra.esp is ticked in Multi but unticked in Two; it is one plugin in the load order, so tick or untick it in both.");
        });
        Case("case p59p R85: a ticked plugin MO2 has unchecked loads at its own loadorder.txt place, not appended", () =>
        {
            using var t = new Temp();
            var (inst, game) = World(t, [Mod("Multi", "Main.esp", "Extra.esp", "Lib.esm"), Mod("A", "A.esp")],
                                     ["Multi", "A"], ["Lib.esm", "Extra.esp", "A.esp", "Main.esp"]);
            string ptxt = PyPath.Join(inst, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt, File.ReadAllText(ptxt).Replace("*Extra.esp", "Extra.esp"));
            var res = Resolved(Chosen(t, inst, game, Ticks("Main.esp", "Extra.esp", "Lib.esm")), out string? why);
            if (res is null) return "all three ticked: " + why;
            return Same("combined plugins", Plugins(ArmsById(res)["combined"]), "Base.esm Lib.esm Extra.esp A.esp Main.esp");
        });
        Case("case p59k R93, R79: a ticked plugin MO2 has off is in the one record of the choice, and the role, the scope sentence and the candidate read it", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            string ptxt = PyPath.Join(inst, "profiles", "P", "plugins.txt");
            File.WriteAllText(ptxt, File.ReadAllText(ptxt).Replace("*Extra.esp", "Extra.esp"));
            var ctx = Chosen(t, inst, game, Ticks("Main.esp", "Extra.esp", "Lib.esm"));
            var res = Resolved(ctx, out string? why);
            if (res is null) return "all three ticked: " + why;
            var rec = InPlaceResolve.RecordOf(res).SingleOrDefault(r => r.Mod == "Multi");
            if (rec is null) return "the record has no entry for Multi";
            string? bad = Same("switched on", string.Join(" ", rec.SwitchedOn), "Extra.esp") ?? Same("left out", string.Join(" ", rec.LeftOut), "")
                       ?? Same("role", S(ArmsById(res)["combined"]["role"]), "the profile with Extra.esp loaded as if checked, which MO2 has off")
                       ?? Same("scope sentence", ScopeRules.Line(new PyDict { ["targets"] = new List<object?>() }, res, new PyDict()),
                               "Multi with Extra.esp, which MO2 has off places nothing in any cell, so no other plugin shares its cells.");
            if (bad is not null) return bad;
            var combined = Candidates.Files(ctx, res).First(c => c.arm["id"] as string == "combined");
            var prov = Py.D(combined.doc["Provenance"]);
            return prov.ContainsKey(ScanPlugins.Key) ? null : "the combined candidate does not carry the record";
        });
        Case("case p59j R80: a mod's plugin the game always loads (loadorder.txt lists it, plugins.txt never does) cannot be left out", () =>
        {
            using var t = new Temp();
            var (inst, game) = ChoiceWorld(t);
            WritePlugin(PyPath.Join(inst, "mods", "Multi", "Update.esm"), ["Base.esm"]);
            string lo = PyPath.Join(inst, "profiles", "P", "loadorder.txt");
            File.WriteAllText(lo, File.ReadAllText(lo).Replace("Base.esm", "Base.esm\r\nUpdate.esm"));
            var all = Resolved(Chosen(t, inst, game, Ticks("Main.esp", "Lib.esm", "Update.esm"), run: "kept"), out string? why);
            if (all is null) return "Update.esm ticked with the rest: " + why;
            if (!Plugins(ArmsById(all)["combined"]).Split(' ').Contains("Update.esm")) return "Update.esm ticked was not loaded: " + Plugins(ArmsById(all)["combined"]);
            return Refuses(() => Chosen(t, inst, game, Ticks("Main.esp", "Lib.esm"), run: "out").Resolve(),
                           "Update.esm of Multi is loaded by the game whatever MO2's Plugins tab says, so it cannot be left out; tick it.");
        });
        Case("case p59d a plugin choice that cannot be loaded is refused with what to change", () =>
            PluginChoiceRefusal(new PyDict { ["Multi"] = new List<object?>() }, "tick at least one")
            ?? PluginChoiceRefusal(Ticks("Nope.esp"), "is not a plugin in the folder of Multi")
            ?? PluginChoiceRefusal(new PyDict { ["A"] = Py.Objs(["A.esp"]) }, "not a ticked mod"));
    }

    // V1-2: the modder's scan of Multi with these ticks, run through the scope stage by the driver (scopeprobe and the mesh
    // reach stood in; Multi has 1 mesh file no placed object uses). Returns Multi's record as written in the combined
    // candidate and read back by the reader the app's headline uses (ScanPlugins.Read), the tab's scope sentence, and the
    // headline (ScanPlugins.Headline, the call ScanScope.PluginsChecked makes).
    static (string? why, ScanPluginsMod? rec, string? line, string? headline) ThroughScope(Temp t, string inst, string game, PyDict ticks)
    {
        var (why, written, line, headline) = ThroughScopeOf(t, inst, game, ["Multi"], ticks);
        if (why != null) return (why, null, null, null);
        var rec = written!.SingleOrDefault(r => r.Mod == "Multi");
        return rec is null ? ("the written record has no entry for Multi", null, null, null) : (null, rec, line, headline);
    }

    // The scan of the ticked mods (`ticks`: the plugin choice, or null for whole mods) through the scope stage by the driver, as
    // ThroughScope. The mesh reach is stood in with each folder's mesh files as the fixture holds them on disk (*.nif under the
    // mod's folder), so a case's "no mesh" is the fixture's. Returns the written record as the app's reader reads it, the scope
    // sentence and the headline; or, when the run does not end with exit 0, why: "exit N: <what the driver printed>".
    // With `archives`, each folder's archives are the *.bsa files at its top on disk ("held"), and those the probes' own reader
    // loads for the scan's load order ("loaded"); otherwise none.
    static (string? why, List<ScanPluginsMod>? written, string? line, string? headline) ThroughScopeOf(Temp t, string inst, string game, string[] mods, PyDict? ticks,
                                                                                                    bool archives = false)
    {
        var entry = InPlaceEntry(inst, game, mods, ["geometry.object-overlap"]);
        if (ticks is not null) D(entry["selection"])["plugins"] = ticks;
        PyDict res;
        try { res = new RunContext(entry, new PyDict(), t.At("run")).Resolve(); }
        catch (Refusal r) { return ("refused: " + r.Message, null, null, null); }
        var saved = ChildLaunch.RunJob;
        var launched = new List<string>();
        ChildLaunch.RunJob = (_, _, _, job) => StandInScopeprobe(res, job, launched);
        List<object?> Held(string name) => archives && Directory.Exists(PyPath.Join(inst, "mods", name))
            ? Directory.EnumerateFiles(PyPath.Join(inst, "mods", name), "*.bsa").Select(f => (object?)PyPath.Name(f)).ToList() : new List<object?>();
        HashSet<string> Loaded() => HarnessOrderCli.Resolve("P", PyPath.Join(inst, "profiles", "P"), PyPath.Join(inst, "mods"), PyPath.Join(game, "Data"),
                                                            PyPath.Join(inst, "overwrite"), game, t.At("run/prepare/candidates/candidate-01.json"), null, null)
            .Archives.Archives.Select(a => Path.GetFileName(a.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        StandInReachNumbers = name => new PyDict
        {
            ["name"] = name, ["textureFiles"] = 0L,
            ["meshFiles"] = (long)(Directory.Exists(PyPath.Join(inst, "mods", name))
                                   ? Directory.EnumerateFiles(PyPath.Join(inst, "mods", name), "*.nif", SearchOption.AllDirectories).Count() : 0),
            ["archives"] = new PyDict { ["held"] = Held(name), ["loaded"] = Held(name).Where(a => Loaded().Contains(S(a))).ToList() },
            ["references"] = 0L, ["credited"] = 0L, ["equalBytes"] = 0L, ["overriddenBy"] = new PyDict(), ["noFallback"] = 0L, ["unreadable"] = 0L,
            ["notLoaded"] = 0L, ["examples"] = new List<object?>(),
        };
        try
        {
            var (exit, stdout, stderr) = Drive(new Driver { OpenRun = QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!) },
                                               new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "scope"));
            if (exit != Exit.Ok) return ($"exit {exit}: {(stderr.Trim().Length > 0 ? stderr.Trim() : stdout.Trim())}", null, null, null);
        }
        finally { ChildLaunch.RunJob = saved; StandInReachNumbers = null; }
        string cand = t.At("run/prepare/candidates/candidate-01.json");
        var written = CandidateFile.Read(cand).Provenance?.GetValueOrDefault(ScanPlugins.Key) is { } pr ? ScanPlugins.Read(pr) : new();
        return (null, written, S(D(PyJson.ReadPipelineFile(t.At("run/scope/scope-line.json")))["line"]), ScanPlugins.Headline(written));
    }

    static string Unseen(ScanPluginsMod rec) => string.Join("; ", rec.NotSeen.Select(u => $"{u.Plugin} in {u.Where}, {(u.Replaced ? "" : "not ")}replaced"));

    static PyDict? Resolved(RunContext ctx, out string? why)
    {
        try { why = null; return ctx.Resolve(); }
        catch (Refusal r) { why = "refused: " + r.Message; return null; }
    }

    static string? PluginChoiceRefusal(PyDict choice, string needle)
    {
        using var t = new Temp();
        var (inst, game) = ChoiceWorld(t);
        return Refuses(() => Chosen(t, inst, game, choice).Resolve(), needle);
    }
}
