using HarnessShared;
using SkyWright.Core;

namespace RunControl;

/// <summary>An in-place entry's two arms, from the chosen profile as MO2 resolves it: `combined` is the profile with
/// the selected mod folders enabled at their MO2 priority, `without-selection` the profile with them disabled. A
/// plugin only selected folders provide drops from the baseline; one an unselected folder or the game's Data also
/// provides stays, from there. The profile's files are never changed; both arms are candidates over it.
/// The profile is read by Mo2LoadOrder.ReadComposition and each plugin's copy by HarnessOrderCli.PluginLayerMap,
/// the readers the probes themselves use.</summary>
public static class InPlaceResolve
{
    public static PyDict Resolve(RunContext ctx)
    {
        string prof = ctx.Profile;
        string pdir = PyPath.Join(ctx.Folders.ProfilesDir, prof);
        if (!File.Exists(PyPath.Join(pdir, "modlist.txt")))
            throw new ChoiceRefusal($"the profile {prof} has no readable modlist.txt at {PyOrder.Fwd(pdir)}; name a profile of this instance.");
        var comp = Mo2LoadOrder.ReadComposition(pdir);
        var sel = Py.Strs(Py.DictOrEmpty(ctx.Entry.Get("selection")).Get("mods"));
        if (sel.Count == 0) throw new ChoiceRefusal("the selection names no mod folder; tick at least one of the profile's mods.");
        var known = comp.EnabledMods.Concat(comp.DisabledMods).Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        foreach (string m in sel)
            if (!known.Contains(PyText.Lower(m)))
                throw new ChoiceRefusal($"{m} is not a mod folder of profile {prof}; pick one of the mods its modlist.txt lists.");
        var selLow = sel.Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var choice = PluginChoice.Read(ctx.Entry, sel, ctx.Folders.ModsDir, prof, ProfilePlugins.Loads(comp), comp.EnabledMods, ProfilePlugins.AlwaysLoaded(comp));
        var enabledLow = comp.EnabledMods.Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var switchedOn = comp.DisabledMods.Where(m => selLow.Contains(PyText.Lower(m))).ToList();   // selected mods MO2 has disabled
        foreach (string need in new[] { "loadorder.txt", "plugins.txt" })
            if (!File.Exists(PyPath.Join(pdir, need)))
                throw new ChoiceRefusal($"the profile {prof} has no {need} at {PyOrder.Fwd(pdir)}, so its load order cannot be read; open the "
                                  + "profile in MO2 once so it writes the file, or pick another profile.");
        var order = Py.Strs(ctx.Names.Many(comp.OrderedPluginNames));
        // a name plugins.txt lists without `*` is unchecked and does not load; every other name in loadorder.txt loads
        var unchecked_ = new HashSet<string>(comp.InactivePluginNames, StringComparer.OrdinalIgnoreCase);
        var loads = SkyWright.Core.ProfilePlugins.Loads(comp);   // B-11 (R84): what the profile loads, by its one rule
        var asIs = order.Where(loads.Contains).ToList();
        // R13: a plugin ticked that MO2 has unchecked loads as if checked there, at its own place in loadorder.txt
        var active = order.Where(p => !unchecked_.Contains(p) || choice.ChecksOn(p)).ToList();
        var withoutMods = comp.EnabledMods.Where(m => !selLow.Contains(PyText.Lower(m))).ToList();
        var candidateMods = comp.ModsByPriority.Where(m => enabledLow.Contains(PyText.Lower(m)) || selLow.Contains(PyText.Lower(m))).ToList();

        string modsDir = ctx.Folders.ModsDir, dataDir = PyPath.Join(ctx.Game, "Data");
        string overwriteDir = ctx.Folders.OverwriteDir;

        // The plugins a view loads, each from the copy the probes would read; a plugin nothing in the view provides is left out.
        (List<string> plugins, PyDict providers, PyDict headers) View(List<string> mods, IEnumerable<string> names)
        {
            var copies = HarnessOrderCli.PluginLayerMap(pdir, mods, modsDir, dataDir, overwriteDir);
            var plugins = new List<string>();
            var providers = new PyDict();
            var headers = new PyDict();
            foreach (string p in names)
            {
                if (!copies.TryGetValue(PyPath.Name(p), out var path)) continue;
                string? layer = LayerInView(path, mods, modsDir, dataDir, overwriteDir);
                if (layer == null) continue;   // only a folder outside this view provides it: MO2 would not load it
                plugins.Add(p);
                providers[p] = layer is "Data" or "overwrite" ? null : layer;
                var h = PluginFiles.Header(path);
                h["masters"] = ctx.Names.Many(Py.L(h["masters"]));
                headers[p] = h;
            }
            return (plugins, providers, headers);
        }

        var strongestFirst = candidateMods.Where(m => switchedOn.Any(s => PyText.Lower(s) == PyText.Lower(m)));
        var added = NewPluginPlacement.Added(modsDir, strongestFirst, active, ctx.Names);
        var (cPlugins, cProviders, cHeaders) = View(candidateMods, active.Concat(added));
        // item 59: a mod with some of its plugins ticked loads only those, whether plugins.txt lists the others or the mod is
        // switched on here; so their archives do not load either (an archive loads beside a loaded plugin of its name).
        // Taken out before placement, so the ticked ones are placed as a whole mod's are.
        var leftOut = cPlugins.Where(p => !choice.Keeps(p, cProviders.Get(p) as string)).ToList();
        var leftOutMod = leftOut.ToDictionary(p => p, p => choice.UntickedIn(p) ?? cProviders.Get(p) as string, StringComparer.OrdinalIgnoreCase);
        cPlugins = cPlugins.Where(p => !leftOut.Contains(p)).ToList();
        foreach (string p in leftOut) { cProviders.Pop(p); cHeaders.Pop(p); }
        // R12, R75, R101: a plugin that stays can load only with its masters. One the candidate order does not hold (left
        // unticked, unchecked in MO2's Plugins tab, in a mod MO2 has off, not installed at all, or in the game's Data or MO2's
        // overwrite folder but not listed in loadorder.txt) would make the probes' reader refuse the whole arm later, so it is
        // refused here with what to change.
        var held = new HashSet<string>(cPlugins, StringComparer.OrdinalIgnoreCase);
        var allMods = comp.ModsByPriority.ToList();
        // each folder walk is made once, and only when some master is not held
        var copiesInView = new Lazy<IReadOnlyDictionary<string, string>>(() => HarnessOrderCli.PluginLayerMap(pdir, candidateMods, modsDir, dataDir, overwriteDir));
        var copiesAnywhere = new Lazy<IReadOnlyDictionary<string, string>>(() => HarnessOrderCli.PluginLayerMap(pdir, allMods, modsDir, dataDir, overwriteDir));
        string? ModOf(string plugin, List<string> mods) =>
            (ReferenceEquals(mods, allMods) ? copiesAnywhere : copiesInView).Value.TryGetValue(PyPath.Name(plugin), out var path)
            && LayerInView(path, mods, modsDir, dataDir, overwriteDir) is { } layer and not ("Data" or "overwrite") ? layer : null;
        // R85: the remedy for the plugin that needs the master: its own box, the mod's box for a one-plugin mod (no plugin
        // box), or MO2's Plugins tab for a plugin of a mod that is not ticked
        string Untick(string p, string? pMod) => pMod is not null && selLow.Contains(PyText.Lower(pMod))
            ? (PluginChoice.PluginFilesOf(modsDir, pMod).Count == 1 ? $"untick {pMod}" : $"untick {p}")
            : $"uncheck {p} in MO2's Plugins tab";
        foreach (string p in cPlugins)
            foreach (string m in Py.Strs(Py.DictOrEmpty(cHeaders.Get(p)).Get("masters")))
            {
                if (held.Contains(m)) continue;
                string? pMod = cProviders.Get(p) as string;
                string who = pMod is null ? p : $"{p} of {pMod}";
                bool modOff = false;
                if (!leftOutMod.TryGetValue(m, out string? mMod))
                {
                    mMod = ModOf(m, candidateMods);
                    // R108: only a mod MO2 has off, and not ticked here, has it (checked in plugins.txt or not)
                    if (mMod is null && ModOf(m, allMods) is { } offMod) { mMod = offMod; modOff = true; }
                    if (!unchecked_.Contains(m) && !modOff)
                    {
                        // B-4: a mod this view has holds it, yet it is not loaded: loadorder.txt does not list it (the mod was
                        // added while MO2 was closed), so it cannot be placed as MO2 would
                        if (mMod is not null)
                            throw new ChoiceRefusal($"{who} needs {(string.Equals(mMod, pMod, StringComparison.OrdinalIgnoreCase) ? m : $"{m} of {mMod}")}, which the "
                                                    + $"profile's loadorder.txt does not list; open the profile in MO2 once so it lists {m}, or {Untick(p, pMod)}.");
                        // R101: no mod folder has it; the game's Data or MO2's overwrite may, without loadorder.txt listing it
                        if (!copiesAnywhere.Value.TryGetValue(PyPath.Name(m), out var copy))
                            throw new ChoiceRefusal($"{who} needs {m}, which is not installed; install it, or {Untick(p, pMod)}.");
                        string where = LayerInView(copy, allMods, modsDir, dataDir, overwriteDir) == "overwrite" ? "MO2's overwrite folder" : "the game's Data folder";
                        throw new ChoiceRefusal($"{who} needs {m}, which is in {where} but the profile's loadorder.txt does not list it; "
                                          + $"open the profile in MO2 once so it lists {m}, or {Untick(p, pMod)}.");
                    }
                }
                bool sameMod = mMod is null || string.Equals(mMod, pMod, StringComparison.OrdinalIgnoreCase);
                bool masterHasBox = !modOff && (leftOutMod.ContainsKey(m) || (mMod is not null && selLow.Contains(PyText.Lower(mMod))));
                throw new ChoiceRefusal($"{who} needs {(sameMod ? m : $"{m} of {mMod}")}, "
                                  + (masterHasBox ? $"which is unticked; tick {m} too"
                                     : "which is off in MO2; " + (modOff
                                         ? (unchecked_.Contains(m) ? $"enable {mMod} in MO2 and check {m} in its Plugins tab" : $"enable {mMod} in MO2")
                                         : $"check {m} in MO2's Plugins tab"))
                                  + $", or {Untick(p, pMod)}.");
            }
        if (added.Count > 0) cPlugins = NewPluginPlacement.Place(cPlugins, added, p => PluginFiles.IsMaster(p, cHeaders));
        // R13: what the ticks say is what loads; a plugin shown ticked that this view does not load is refused, never dropped
        foreach (var (mod, p) in choice.ShownTicked)
            if (!cPlugins.Contains(p, StringComparer.OrdinalIgnoreCase))
                throw new ChoiceRefusal(choice.UntickedIn(p) is { } other
                    ? $"{p} is ticked in {mod} but unticked in {other}; it is one plugin in the load order, so tick or untick it in both."
                    : $"{p} of {mod} is ticked, but the profile's loadorder.txt does not list it, so it cannot be placed as MO2 would; "
                      + $"open the profile in MO2 once so it lists {p}, or untick it.");
        var (wPlugins, wProviders, wHeaders) = View(withoutMods, asIs);
        // R78 (decision ii): an unticked name is left out of BOTH arms. The arm without the mods would still load it from
        // overwrite, the game's Data or another mod, and the removal of its records would be put down to the checked mod.
        var leftOutSet = leftOut.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wLeftOut = wPlugins.Where(leftOutSet.Contains).ToList();
        wPlugins = wPlugins.Where(p => !leftOutSet.Contains(p)).ToList();
        foreach (string p in wLeftOut) { wProviders.Pop(p); wHeaders.Pop(p); }
        var subject = cPlugins.Where(p => selLow.Contains(PyText.Lower(cProviders.Get(p) as string ?? "")) && !wPlugins.Contains(p)).ToList();
        // R93: ONE record of the choice, per ticked mod (SkyWright.Core.ScanPlugins): what this arm loads of it, what was
        // left unticked, what is loaded as if checked although MO2 has it off, and whether MO2 has the mod disabled. The role,
        // the scope sentence, the headline and the patch write read this record, never the entry or leftOut again.
        var record = new List<object?>();
        foreach (string m in sel)
        {
            // B-3: by name, as the ticks say: the plugins this mod shows ticked that the arm loads, wherever the copy that loads
            // sits (MO2's overwrite or a higher mod), never by the folder of the winning copy
            var shown = choice.ShownTicked.Where(x => string.Equals(x.Mod, m, StringComparison.OrdinalIgnoreCase)).Select(x => x.Plugin)
                              .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var kept = cPlugins.Where(shown.Contains).OrderBy(PyText.Lower, StringComparer.Ordinal).ToList();
            var gone = leftOut.Where(p => string.Equals(leftOutMod[p], m, StringComparison.OrdinalIgnoreCase)).OrderBy(PyText.Lower, StringComparer.Ordinal).ToList();
            var on = kept.Where(choice.ChecksOn).ToList();
            // V1-2, RB0-4: a kept plugin the scan does not evaluate as this mod's, read from `subject`, the rule's one owner (a
            // plugin is evaluated as this mod's when `subject` holds it and the copy that loads is the mod's). Not the mod's copy:
            // MO2's overwrite (no provider) or a higher mod has the copy that loads. The mod's copy but not in `subject`: the arm
            // without the mods loads the same name too, from a lower mod or the game's Data (V1-2b; overwrite would win in both arms)
            var unseen = new List<object?>();
            foreach (string p in kept)
            {
                string? provider = cProviders.Get(p) as string;
                bool mine = string.Equals(provider, m, StringComparison.OrdinalIgnoreCase);
                if (mine && subject.Contains(p)) continue;
                unseen.Add(mine ? new PyDict { ["plugin"] = p, ["where"] = wProviders.Get(p) as string ?? "Data", ["replaced"] = false }
                                : new PyDict { ["plugin"] = p, ["where"] = provider ?? "overwrite", ["replaced"] = true });
            }
            record.Add(new PyDict
            {
                ["mod"] = m, ["kept"] = Py.Objs(kept), ["leftOut"] = Py.Objs(gone), ["switchedOn"] = Py.Objs(on),
                ["modOff"] = switchedOn.Any(s => string.Equals(s, m, StringComparison.OrdinalIgnoreCase)),
                ["looseFiles"] = ScanPlugins.HasLooseFiles(PyPath.Join(modsDir, m)), [ScanPlugins.UnseenKey] = unseen,
            });
        }
        string role = Role(record);
        var arms = new List<object?>
        {
            new PyDict
            {
                ["id"] = "combined", ["role"] = role,
                ["keys"] = new List<object?>(), ["evaluated"] = Py.Objs(subject), ["plugins"] = Py.Objs(cPlugins),
                ["mods"] = Py.Objs(candidateMods), ["switchedOn"] = Py.Objs(switchedOn),
                ["appendedPlugins"] = Py.Objs(added.Where(cPlugins.Contains)), ["leftOut"] = Py.Objs(leftOut),
            },
            new PyDict
            {
                // B-12 (R78): the arm leaves out the unticked plugins it would load too, and its role says so
                ["id"] = "without-selection", ["role"] = "the profile without the selected mods" + (wLeftOut.Count > 0 ? " and without " + string.Join(", ", wLeftOut) : ""), ["keys"] = new List<object?>(),
                ["evaluated"] = new List<object?>(), ["plugins"] = Py.Objs(wPlugins), ["mods"] = Py.Objs(withoutMods),
                ["leftOut"] = Py.Objs(wLeftOut),
            },
        };
        // RB0c-1: a name both arms load can come from two files (the ticked mod's copy, and a lower mod's or the game's Data's
        // without it). `headers` and `providers` stay the combined arm's copy for each name (the master checks, the placement,
        // the records forecast and the houseCARL module read them so); each arm's own copies are kept beside them, for the
        // scope stage's expectation and the order sentence
        return new PyDict
        {
            [ArmHeadersKey] = new PyDict { ["combined"] = cHeaders, ["without-selection"] = wHeaders },
            ["headers"] = new PyDict(wHeaders).Update(cHeaders), ["providers"] = new PyDict(wProviders).Update(cProviders),
            ["baseline"] = Py.Objs(wPlugins), ["arms"] = arms, ["subject"] = Py.Objs(subject), ["partners"] = new List<object?>(),
            ["keys"] = new List<object?>(), ["selection"] = Py.Objs(sel), ["withoutProviders"] = wProviders,
            ["pluginChoice"] = choice.ToDict(), ["leftOut"] = Py.Objs(leftOut), [RecordKey] = record,
        };
    }

    /// <summary>R16, R93: the combined arm's role, from the record of the choice: "the profile as it is" only when no ticked
    /// mod was switched on, no plugin loaded as if checked and none left out; otherwise what differs.</summary>
    static string Role(IReadOnlyList<object?> record)
    {
        var mods = record.Select(r => Py.D(r)).ToList();
        var on = mods.SelectMany(r => Py.Strs(r["switchedOn"])).ToList();
        var parts = new List<string>();
        if (mods.Any(r => r["modOff"] is true)) parts.Add("with the selected mods enabled");
        if (on.Count > 0) parts.Add($"with {ScanPlugins.Names(on)} loaded as if checked, which MO2 has off");
        if (mods.Any(r => Py.Strs(r["leftOut"]).Count > 0)) parts.Add("without the unticked plugins");
        return parts.Count == 0 ? "the profile as it is" : "the profile " + string.Join(", ", parts);
    }

    /// <summary>R93: where the resolution keeps the one record of the choice (for its combined arm).</summary>
    public const string RecordKey = "pluginRecord";

    /// <summary>RB0c-1: where the resolution keeps each arm's own plugin headers, by arm id ({name: {path, sha256, masters}}
    /// of the copy that arm loads). A lab resolution has none: its arms all read one view.</summary>
    public const string ArmHeadersKey = "armHeaders";

    /// <summary>R93: the record of the choice the resolution carries for its combined arm, as SkyWright.Core reads it.</summary>
    public static List<ScanPluginsMod> RecordOf(PyDict res)
    {
        return Py.ListOrEmpty(res.Get(RecordKey)).Select(Py.D)
                 .Select(r => new ScanPluginsMod(Py.S(r["mod"]), Py.Strs(r["kept"]), Py.Strs(r["leftOut"]), Py.Strs(r["switchedOn"]),
                                                 r["modOff"] is true, r["looseFiles"] is true,
                                                 Py.ListOrEmpty(r.Get(ScanPlugins.UnseenKey)).Select(Py.D)
                                                   .Select(u => new ScanPluginsUnseen(Py.S(u["plugin"]), Py.S(u["where"]), u["replaced"] is true)).ToList())).ToList();
    }

    // Which of a view's own layers holds a copy: "overwrite", the view's mod folder as the view spells it, "Data";
    // null when the copy sits in a folder the view does not contain.
    static string? LayerInView(string path, IReadOnlyList<string> viewMods, string modsDir, string dataDir, string overwriteDir)
    {
        string folder = Path.GetDirectoryName(path) ?? "";
        if (PyOrder.SamePath(folder, overwriteDir)) return "overwrite";
        foreach (string m in viewMods)
            if (PyOrder.SamePath(folder, PyPath.Join(modsDir, m))) return m;
        return PyOrder.SamePath(folder, dataDir) ? "Data" : null;
    }

    /// <summary>The entry's ticked checks closed over the registry: every prerequisite of a ticked check, every derived
    /// check whose prerequisites are all selected and which the controller computes, and depth deep when a ticked check
    /// judges a state other than the baseline. Returns (check ids, depth).</summary>
    public static (List<string> select, string depth) Select(RunContext ctx, string? registryPath = null)
    {
        var reg = new PyDict();
        foreach (var c in Py.L(Py.D(PyJson.ReadPipelineFile(registryPath ?? Checkout.Registry))["checks"]).Select(Py.D)) reg[Py.S(c["id"])] = c;
        var evaluation = Py.DictOrEmpty(ctx.Entry.Get("evaluation"));
        var sel = Py.Strs(evaluation.Get("select")).ToHashSet(StringComparer.Ordinal);
        var unknown = PyOrder.SortedByCodePoint(sel.Where(c => !reg.ContainsKey(c)));
        if (unknown.Count > 0) throw new Refusal($"the selection names {string.Join(", ", unknown)}, which the check registry does not have.");
        var todo = new Stack<string>(sel);
        while (todo.Count > 0)
            foreach (string pre in Py.Strs(Py.D(reg[todo.Pop()]).Get("prerequisites")))
                if (sel.Add(pre)) todo.Push(pre);
        string[] computedDerived = ["patch.order-evaluation", "patch.candidate-qualification"];   // the controller's own derived set
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var (id, c) in reg)
                if (Py.DictOrEmpty(Py.D(c).Get("adapter")).Get("kind") as string == "derived" && computedDerived.Contains(id) && !sel.Contains(id)
                    && Py.Strs(Py.D(c).Get("prerequisites")).All(sel.Contains))
                {
                    sel.Add(id);
                    changed = true;
                }
        }
        bool deep = sel.Any(c => Py.DictOrEmpty(Py.D(reg[c]).Get("inputs")).Get("states") as string == "selected");
        string depth = deep ? "deep" : Py.Truthy(evaluation.Get("depth")) ? Py.S(evaluation["depth"]) : "standard";
        return (PyOrder.SortedByCodePoint(sel), depth);
    }
}
