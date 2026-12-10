using System.Text;
using HarnessShared;
using SkyWright.Core;

namespace RunControl;

/// <summary>The scope stage's rules: which plugins an arm's scope targets, whether a scope is accepted against what
/// the arm prepared, the order reader's refusal read from a probe log, and the tab's scope line.</summary>
public static class ScopeRules
{
    // A row's value under a camelCase key, or under the same key with a capital first letter.
    static object? Named(PyDict row, string key) => row.ContainsKey(key) ? row.Get(key) : row.Get(char.ToUpperInvariant(key[0]) + key[1..]);

    // A cell of a placed footprint that is neither the persistent cell nor a grid key.
    static bool OwnCell(PyDict c) => c.Get("kind") as string != "persistent" && !PyText.Str(c["cell"]).StartsWith("grid:", StringComparison.Ordinal);

    /// <summary>The cells a target's footprint places into, sorted; each once unless `repeats` keeps the rows as they are.</summary>
    public static List<string> PlacedCells(PyDict placed, bool repeats = false)
    {
        var cells = Py.ListOrEmpty(placed.Get("cells")).Select(Py.D).Where(OwnCell).Select(c => Py.S(c["cell"]));
        return PyOrder.SortedByCodePoint(repeats ? cells : cells.Distinct());
    }

    /// <summary>Accepts one arm's scopeprobe output against what the arm prepared, or refuses with the reason.</summary>
    public static PyDict Accept(PyDict scope, PyDict expect)
    {
        if (scope.Get("complete") is not true || Py.Truthy(scope.Get("walkFailures")) || Py.Truthy(scope.Get("unreadableRecords")))
            throw new Refusal("the scope is incomplete (complete flag, walk failures or unreadable records); "
                              + "read its log and rerun the scope after fixing the cause.");
        var cfg = Py.DictOrEmpty(scope.Get("configuration"));
        var rows = Py.ListOrEmpty(cfg.Get("plugins")).Select(Py.D).ToList();
        var want = Py.L(expect["plugins"]).Select(Py.D).ToList();
        if (!Py.Eq(rows.Select(r => Named(r, "name")).ToList(), want.Select(w => w["name"]).ToList()))
            throw new Refusal("the scope's plugin order differs from the arm's prepared order; the scope read another view.");
        foreach (var (r, w) in rows.Zip(want))
            if (!PyOrder.SamePath(Named(r, "path") as string ?? "", Py.S(w["path"])) || !Py.Eq(Named(r, "sha256"), w["sha256"]))
                throw new Refusal($"{PyText.Str(w["name"])}: the scope read other bytes or another provider than the prepared copy.");
        var mods = Py.ListOrEmpty(cfg.Get("providers")).Select(Py.D)
            .Where(r => PyText.Lower(PyText.Str(Named(r, "kind"))) == "mod").Select(r => Named(r, "name")).ToList();
        if (!Py.Eq(mods, Py.L(expect["mods"])) || !Py.Truthy(cfg.Get("fingerprint")))
            throw new Refusal("the scope's asset provider view differs from the arm's prepared view.");
        var targets = Py.ListOrEmpty(scope.Get("targets")).Select(Py.D).ToList();
        var got = PyOrder.SortedByCodePoint(targets.Select(t => Py.S(t.Get("name"))));
        var asked = PyOrder.SortedByCodePoint(Py.Strs(expect["targets"]));
        if (!got.SequenceEqual(asked))
            throw new Refusal($"the scope's target population {PyText.Repr(Py.Objs(got))} differs from the "
                              + $"requested target {PyText.Repr(Py.Objs(asked))}.");
        var shas = new PyDict();
        foreach (var w in want) shas[Py.S(w["name"])] = w["sha256"];
        var accepted = new PyDict();
        foreach (var t in targets)
        {
            string name = Py.S(t["name"]);
            if (shas.ContainsKey(name) && !Py.Eq(t.Get("sha256"), shas[name]))
                throw new Refusal($"{name}: the scope's target bytes differ from the prepared copy.");
            var cells = PlacedCells(Py.DictOrEmpty(Py.DictOrEmpty(t.Get("footprint")).Get("placed")));
            var census = PyOrder.SortedByCodePoint(Py.Strs(Py.DictOrEmpty(expect.Get("censusCells")).Get(name)).Distinct());
            var missing = census.Where(c => !cells.Contains(c)).ToList();
            if (missing.Count > 0)
                throw new Refusal($"{name}: the scope misses census cells {string.Join(", ", missing)}; reconcile the census and "
                                  + "the arm's view before evaluating.");
            accepted[name] = new PyDict
            {
                ["measuredCells"] = Py.Objs(cells), ["censusCells"] = Py.Objs(census), ["missingCensusCells"] = Py.Objs(missing),
                ["additionalCells"] = Py.Objs(census.Count > 0 ? cells.Where(c => !census.Contains(c)) : []),
            };
        }
        return new PyDict { ["targets"] = accepted };
    }

    /// <summary>The plugin an arm is scoped to when it loads none of the selection's: its last one, only to prove the order loads.</summary>
    public static string? OrderProof(IReadOnlyList<string> plugins) => plugins.Count > 0 ? plugins[^1] : null;

    // The reach's numbers, summed over its folders (the delta's), with the stronger folders named.
    sealed record Reach(long Refs, long Credited, long Equal, long Fresh, long NotLoaded, long Over, SortedDictionary<string, long> Stronger, long Meshes,
                        long Textures, long Held, long Loaded, bool Complete, string Why, PyDict? Example);

    static long N(PyDict d, string k) => Py.Truthy(d.Get(k)) ? (long)PyValue.Int(d[k]) : 0;

    static Reach Read(PyDict reach)
    {
        var folders = Py.ListOrEmpty(reach.Get("folders")).Select(Py.D).ToList();
        long Sum(string k) => folders.Sum(f => N(f, k));
        var stronger = new SortedDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders)
            foreach (var (k, v) in Py.DictOrEmpty(f.Get("overriddenBy"))) stronger[k] = stronger.GetValueOrDefault(k) + (long)PyValue.Int(v);
        long held = folders.Sum(f => (long)Py.ListOrEmpty(Py.DictOrEmpty(f.Get("archives")).Get("held")).Count);
        long loaded = folders.Sum(f => (long)Py.ListOrEmpty(Py.DictOrEmpty(f.Get("archives")).Get("loaded")).Count);
        var example = folders.SelectMany(f => Py.ListOrEmpty(f.Get("examples"))).Select(Py.D).FirstOrDefault();
        string why = string.Join("; ", Py.ListOrEmpty(reach.Get("why")).Select(PyText.Str));
        return new Reach(Sum("references"), Sum("credited"), Sum("equalBytes"), Sum("noFallback"), Sum("notLoaded"),
                         stronger.Values.Sum(), stronger, Sum("meshFiles"), Sum("textureFiles"), held, loaded,
                         reach.Get("complete") is true, why.Length > 0 ? why : "no reason given", example);
    }

    static string Count(long n, string one) => $"{n} {one}{(n != 1 ? "s" : "")}";
    static string Use(long n) => n == 1 ? "uses" : "use";

    // Of the placed objects that use one of the folders' meshes, why none gets a changed one.
    static string Split(Reach r)
    {
        var parts = new List<string>();
        if (r.Equal > 0) parts.Add($"{r.Equal} {(r.Equal == 1 ? "gets" : "get")} the same bytes {(r.Equal == 1 ? "it" : "they")} had without it");
        if (r.Over > 0)
            parts.Add($"{r.Over} {(r.Over == 1 ? "gets" : "get")} the copy of a stronger folder ("
                      + (r.Stronger.Count == 1 ? r.Stronger.Keys.First() : string.Join(", ", r.Stronger.Select(kv => $"{kv.Key} {kv.Value}"))) + ")");
        if (r.Fresh > 0) parts.Add($"{r.Fresh} {Use(r.Fresh)} a mesh only it has");
        if (r.NotLoaded > 0) parts.Add($"{r.NotLoaded} would read it from an archive the game does not load");
        return string.Join(", ", parts);
    }

    // The archive sentence (3466b0a3): the game loads a folder's archive only beside a plugin of the same name or from the INI's list.
    // RW1b-2: with several ticked mods (reach given), the archives are named by the folders that hold one the game does not load
    static string Unloaded(Reach r, PyDict? reach = null)
    {
        if (r.Held <= r.Loaded) return "";
        string its = "its";
        if (reach is not null)
        {
            var holders = Py.ListOrEmpty(reach.Get("folders")).Select(Py.D)
                .Where(f => Py.ListOrEmpty(Py.DictOrEmpty(f.Get("archives")).Get("held")).Count > Py.ListOrEmpty(Py.DictOrEmpty(f.Get("archives")).Get("loaded")).Count)
                .Select(f => PyText.Str(f.Get("name"))).ToList();
            its = holders.Count == 1 ? holders[0] + "'s" : $"{ScanPlugins.Names(holders)}'s";
        }
        return $" The game does not load {(r.Loaded == 0 ? (r.Held == 1 ? $"{its} archive" : $"{its} {r.Held} archives") : $"{r.Held - r.Loaded} of {its} {r.Held} archives")}: "
               + "an archive loads only beside a loaded plugin of the same name or from the INI's archive list, so what it holds is not measured.";
    }

    // RB0c-6: a folder with no loose mesh and no loaded archive: "no mesh", or "no mesh the game loads" when it holds an archive
    // the game does not load (which may hold meshes). AssetOnlyLine and NothingChecked both say it by this rule.
    static string NoMesh(Reach r) => "no mesh" + (r.Held > 0 ? " the game loads" : "");

    const string WhyUnknown = " With no plugin to read, the two checks cannot be ruled out, so they show as not complete; that is not a fault in the mod.";

    /// <summary>The tab's plain sentence for a selection with no plugin, from the mesh reach (scope/mesh-reach.json): how many
    /// placed objects use a mesh it provides that wins and differs, why none does, and what is not measured.</summary>
    public static string AssetOnlyLine(PyDict reach, PyDict res)
    {
        // RW1b-2: with several ticked mods, each is named with what is true of it: all of them have no plugin (a plural verb),
        // and the meshes are the reach's own folders that hold one (MeshFolders, as MeshClause names them), never "its"
        var ticked = WhoList(res);
        bool many = ticked.Count > 1;
        var r = Read(reach);
        var owners = MeshFolders(reach);
        string Mine(string one) => !many ? "its " + one : owners.Count == 1 ? $"{owners[0]}'s {one}" : $"the {one} of {ScanPlugins.Names(owners)}";
        string it = !many ? "it" : owners.Count == 1 ? owners[0] : ScanPlugins.Names(owners), their = many ? "their" : "its", they = many ? "they" : "it";
        string changes = !many || owners.Count == 1 ? "changes" : "change", provides = !many || owners.Count == 1 ? "provides" : "provide";
        string whyUnknown = many ? WhyUnknown[..^".".Length] + "s." : WhyUnknown;   // "...not a fault in the mods."
        // V1-2: a ticked mod whose plugins the scan loads but does not evaluate has plugins, just none this check can see
        string none = $"{(many ? ScanPlugins.Names(ticked) : Who(res))} {(many ? "have" : "has")} no plugin"
                      + (InPlaceResolve.RecordOf(res).Any(m => m.NotSeen.Count > 0) ? " this check can see" : "");
        string notMeasured = $"Worn and actor meshes, {their} textures ({Count(r.Textures, "file")}) and other files are not measured.";
        string unloaded = Unloaded(r, many ? reach : null);
        if (r.Credited > 0)
        {
            string eg = r.Example is { } e ? $" (for example {PyPath.Name(PyText.Str(e.Get("model")))} in {PyText.Str(e.Get("cell"))})" : "";
            return $"{none}, so {they} {(many ? "place" : "places")} nothing; {Count(r.Credited, "placed object")} {Use(r.Credited)} a mesh {it} {provides} that wins and "
                   + $"differs from the one it replaces{eg}. Object overlap and placement contact compare those with and without {it}. "
                   + notMeasured + unloaded;
        }
        if (!r.Complete)
            return $"{none}; whether a placed object uses a mesh {it} {changes} is not known: {r.Why}." + unloaded;
        if (r.Meshes == 0 && r.Loaded == 0)
            return $"{none} and {NoMesh(r)} ({Count(r.Textures, "texture file")}{(r.Held > 0 ? $", {Count(r.Held, "archive")}" : "")}), "
                   + $"so no check here can measure {(many ? "them" : "it")}: textures, sounds and scripts change nothing these checks read." + whyUnknown + unloaded;
        if (r.Refs == 0)
            return $"{none}, and no placed object uses any of {Mine(Count(r.Meshes, "mesh file"))}, so object overlap and placement "
                   + $"contact have nothing of {it} to compare. Worn and actor meshes (body and armour replacers) are not measured, nor are {their} "
                   + $"textures ({Count(r.Textures, "file")})." + whyUnknown + unloaded;
        return $"{none}, and no placed object uses a mesh {it} {changes}: of the {Count(r.Refs, "placed object")} that {Use(r.Refs)} one of "
               + $"{Mine("meshes")}, {Split(r)}. " + notMeasured + whyUnknown + unloaded;
    }

    /// <summary>RW1-2, RW1b-2: whose meshes, by the reach's own folders: those holding a mesh file or a loaded archive, else
    /// every folder of the reach. The one rule <see cref="MeshClause"/> and <see cref="AssetOnlyLine"/> name the meshes by.</summary>
    static List<string> MeshFolders(PyDict reach)
    {
        var folders = Py.ListOrEmpty(reach.Get("folders")).Select(Py.D).ToList();
        var named = folders.Where(f => N(f, "meshFiles") > 0 || Py.ListOrEmpty(Py.DictOrEmpty(f.Get("archives")).Get("loaded")).Count > 0)
                           .Select(f => PyText.Str(f.Get("name"))).ToList();
        return named.Count > 0 ? named : folders.Select(f => PyText.Str(f.Get("name"))).ToList();
    }

    /// <summary>RB0-6 (decided 2026-12-09): the refusal of a scan that would check nothing of the ticked mods, or null. It
    /// holds when no ticked mod has a plugin the scan evaluates as its own, at least one has a plugin the scan loads but does
    /// not evaluate (<see cref="ScanPlugins.UnseenClause"/>: replaced, or replacing a copy that still loads without it), and the
    /// mesh reach is complete with no mesh file and no loaded archive in the folders the arms differ by (the case
    /// <see cref="AssetOnlyLine"/> says "no mesh ... so no check here can measure it" of). A selection with no plugin at all
    /// (a texture mod) is not refused here: it has no plugin to be unseen. One sentence: what would be checked (nothing), why,
    /// and what to try.</summary>
    public static string? NothingChecked(PyDict reach, PyDict res)
    {
        var record = InPlaceResolve.RecordOf(res);
        if (record.Count == 0 || record.Any(m => m.Checked.Count > 0) || !record.Any(m => m.NotSeen.Count > 0)) return null;
        var r = Read(reach);
        if (!r.Complete || r.Meshes > 0 || r.Loaded > 0) return null;
        var why = record.SelectMany(m => m.NotSeen.Count > 0 ? m.NotSeen.Select(u => ScanPlugins.UnseenClause(m, u)) : [$"{m.Mod} has no plugin"]).ToList();
        var remedies = record.SelectMany(m => m.NotSeen.Select(u => ScanPlugins.UnseenRemedy(m, u))).OfType<string>().Distinct().ToList();
        string mods = string.Join(" or ", record.Select(m => m.Mod));
        return $"Nothing of {mods} would be checked: {string.Join(", ", why)}, and {(record.Count == 1 ? $"{record[0].Mod} has" : "they have")} {NoMesh(r)}; "
               + string.Concat(remedies.Select(x => x + ", or ")) + "pick another mod.";
    }

    /// <summary>The mesh sentence after a plugin selection's scope line, when the arms differ by a mod folder that holds a mesh;
    /// null otherwise.</summary>
    public static string? MeshClause(PyDict reach)
    {
        var folders = Py.ListOrEmpty(reach.Get("folders")).Select(Py.D).ToList();
        if (folders.Count == 0) return null;
        var r = Read(reach);
        if (r.Meshes == 0 && r.Loaded == 0 && r.Refs == 0) return null;   // a plugin mod that ships no mesh: nothing to say about meshes
        // RW1-2: whose meshes, by the reach's own folders (a mesh mod ticked beside a plugin mod is named, never "its" after
        // the plugin mod's sentence)
        var named = MeshFolders(reach);
        string who = ScanPlugins.Names(named), whose = named.Count == 1 ? $"{who}'s meshes" : $"the meshes of {who}", changes = named.Count == 1 ? "changes" : "change";
        if (r.Credited > 0) return $" {char.ToUpperInvariant(whose[0])}{whose[1..]}: {Count(r.Credited, "placed object")} {Use(r.Credited)} one that wins and differs from the one it replaces.";
        if (!r.Complete) return $" Whether a placed object uses a mesh {who} {changes} is not known: {r.Why}.";
        if (r.Refs == 0) return $" No placed object uses any of {whose}.";
        return $" No placed object uses a mesh {who} {changes}: of the {Count(r.Refs, "placed object")} that {Use(r.Refs)} one of {whose}, {Split(r)}.";
    }

    /// <summary>The list files the scope stage writes beside each arm's scope for scopeprobe's --target-file and
    /// --also-scan-file (scopeprobe's ListFile reads them).</summary>
    public const string TargetListName = "targets.txt", AlsoScanListName = "also-scan.txt";

    /// <summary>Writes a list file for scopeprobe: one entry a line, UTF-8 without a byte order mark.</summary>
    public static void WriteList(string path, IEnumerable<string> entries) =>
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(string.Concat(entries.Select(e => e + "\n"))));

    /// <summary>The plugins one arm's scope targets.</summary>
    public static List<string> Targets(RunContext ctx, PyDict res, PyDict arm)
    {
        var plugins = Py.Strs(arm["plugins"]);
        var subject = Py.Strs(res["subject"]);
        if (ctx.InPlace != null)
        {
            // the selection's plugins this arm loads; an arm that loads none scopes its last plugin only, to prove the order loads
            var mine = subject.Where(plugins.Contains).ToList();
            return mine.Count > 0 ? mine : OrderProof(plugins) is { } last ? [last] : [];
        }
        List<string> targets;
        if (plugins.Contains(subject[0])) targets = [subject[0]];
        else
        {
            targets = Py.ListOrEmpty(ctx.Entry.Get("partners")).Select(p => Py.D(p).Get("plugin") as string)
                .Where(p => p != null && plugins.Contains(p)).Select(p => p!).ToList();
            if (targets.Count == 0)
                targets = [Py.Truthy(ctx.Entry.Get("baselineScopeTarget")) ? Py.S(ctx.Entry.Get("baselineScopeTarget")) : Py.Strs(res["baseline"])[^1]];
        }
        return targets.Concat(Py.Strs(res["keys"]).Where(plugins.Contains)).ToList();
    }

    /// <summary>The words by which the probes' order reader refuses an order (HarnessOrderCli and OrderMasters write them).</summary>
    public static readonly string[] OrderRefusalMarkers = ["MISSING MASTER", "CANNOT ENABLE", "PROFILE MISMATCH"];

    /// <summary>The order reader's own refusal from a probe's job logs, as one line, or null.</summary>
    public static string? OrderRefusal(string logs)
    {
        if (!Directory.Exists(logs)) return null;
        foreach (string log in PyOrder.SortedPaths(Directory.GetFiles(logs, "*.txt")))
        {
            List<string> lines;
            try { lines = PyText.SplitLines(Encoding.UTF8.GetString(File.ReadAllBytes(log))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            for (int i = 0; i < lines.Count; i++)
            {
                if (!OrderRefusalMarkers.Any(lines[i].Contains)) continue;
                var more = lines.Skip(i + 1).Take(3).Where(x => x.Trim().StartsWith('-') || x.Trim().StartsWith('\'') || PyText.Lower(x).Contains("master"))
                    .Select(x => x.Trim());
                return string.Join(" ", new[] { string.Join(" ", PyText.Split(lines[i])) }.Concat(more)).TrimEnd('.') + ".";
            }
        }
        return null;
    }

    /// <summary>B-2: the order reader's refusal in the probes' logs (<see cref="OrderRefusal"/>) read into its parts and said
    /// as one plain sentence, for the scan's own load order (<paramref name="combined"/>) or the profile without the selected
    /// mods; null when there is none, or when it cannot be read into parts (a fault, shown with the log). The plugin is named
    /// with its mod (<paramref name="res"/>'s providers); the remedy is R85's: the plugin's own box, the mod's box for a
    /// one-plugin mod, MO2's Plugins tab for a plugin of a mod not ticked.</summary>
    public static string? OrderSentence(string logs, PyDict res, string modsDir, bool combined)
    {
        if (OrderRefusal(logs) is not { } raw) return null;
        // RB0-2: each load order's own providers; without the selected mods, a name a ticked mod also has loads from a lower
        // mod or the game's Data, never from the ticked mod (`providers` holds the scan's own load order's)
        var providers = Py.DictOrEmpty(combined ? res.Get("providers") : res.Get("withoutProviders") ?? res.Get("providers"));
        var sel = Py.Strs(res.Get("selection")).Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        string? ModOf(string p) => providers.Get(p) as string;
        string Who(string p) => ModOf(p) is { } m ? $"{p} of {m}" : p;
        string Untick(string p) => ModOf(p) is { } m && sel.Contains(PyText.Lower(m))
            ? (PluginChoice.PluginFilesOf(modsDir, m).Count == 1 ? $"untick {m}" : $"untick {p}")
            : $"uncheck {p} in MO2's Plugins tab";
        var quoted = System.Text.RegularExpressions.Regex.Matches(raw, "'([^']+)'").Select(x => x.Groups[1].Value).ToList();
        if (raw.Contains("MISSING MASTER") && quoted.Count >= 2)
        {
            // "'X' masters 'Y'" or "'X' needs 'Y'"; SyntheticOrder's "disabling 'Y' orphans 'X'" names the master first
            bool masterFirst = raw.Contains(" orphans ");
            string plugin = masterFirst ? quoted[1] : quoted[0], master = masterFirst ? quoted[0] : quoted[1];
            return combined
                ? $"{Who(plugin)} needs {master}, which the load order this scan checks does not load; install {master} or check it in MO2's Plugins tab, or {Untick(plugin)}."
                : $"without the selected mods, {Who(plugin)} needs {master}, which only they load; "
                  // V1-8 (R85): a plugin in the game's Data or MO2's overwrite has no mod to tick; it is unchecked in MO2's Plugins tab
                  + (ModOf(plugin) is { } pm ? $"tick {pm} too" : $"uncheck {plugin} in MO2's Plugins tab") + ", or pick another mod.";
        }
        string where = combined ? "the load order this scan checks" : "the profile without the selected mods";
        if (raw.Contains("CANNOT ENABLE") && quoted.Count >= 1)
        {
            string p = quoted[0];
            return raw.Contains("is listed in loadorder.txt")
                ? $"{Who(p)} is in {where}, but no mod folder, MO2's overwrite folder or the game's Data folder has it; install the mod that provides {p}, or {Untick(p)}."
                : $"{Who(p)} is in {where}, but the profile's loadorder.txt does not list it; open the profile in MO2 once so it lists {p}, or {Untick(p)}.";
        }
        // V1-3: PROFILE MISMATCH is not worded here. runcontrol itself writes the candidate that names the profile, so the
        // marker is SkyWright's fault, never the modder's choice: it stays a fault, shown with its log, and its words for the
        // modder have one owner, the app's ProbeRuns.LoadOrder
        return null;
    }

    /// <summary>{plugin file name, lower case: mod folder} for the plugins of the profile's disabled mod folders nobody ticked.</summary>
    public static PyDict DisabledModOf(RunContext ctx, PyDict res)
    {
        var disabled = Mo2LoadOrder.ReadComposition(PyPath.Join(ctx.Folders.ProfilesDir, ctx.Profile)).DisabledMods;
        var sel = Py.Strs(res.Get("selection")).Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var found = new PyDict();
        foreach (string m in disabled)
        {
            if (sel.Contains(PyText.Lower(m))) continue;
            string folder = PyPath.Join(ctx.Folders.ModsDir, m);
            if (!Directory.Exists(folder)) continue;
            foreach (string name in PyOrder.SortedByLowerKey(SkyWright.Core.PluginFile.NamesIn(folder)))
                if (!found.ContainsKey(PyText.Lower(name))) found[PyText.Lower(name)] = m;
        }
        return found;
    }

    /// <summary>The plugin files of the profile's disabled, unticked mod folders (scopeprobe reads them for CELL records only).</summary>
    public static List<string> DisabledPluginFiles(RunContext ctx, PyDict res)
    {
        var files = new List<string>();
        foreach (var (low, mod) in DisabledModOf(ctx, res))
            files.AddRange(Directory.GetFiles(PyPath.Join(ctx.Folders.ModsDir, Py.S(mod))).Where(f => PyText.Lower(PyPath.Name(f)) == low));
        return files;
    }

    // The base game's own plugins and Creation Club content, by the probes' two tests.
    static bool BaseGame(string name) => BaseGamePlugins.IsBaseGame(name) || BaseGamePlugins.IsCreationClub(name);

    /// <summary>Who the tab's sentence is about: each ticked mod in the words of the one record of the choice (R16, R93:
    /// "Main.esp of Multi", "Multi with Extra.esp, which MO2 has off"). RB0-1: with <paramref name="evaluatedOnly"/>, only the
    /// mods with a plugin the scan evaluates as theirs (<see cref="ScanPluginsMod.Checked"/>), so a mod whose plugins are all
    /// unseen is not said to edit the cells; every ticked mod when none has one (a record from no plugin choice).</summary>
    static string Who(PyDict res, bool evaluatedOnly = false)
    {
        var ticked = Py.Strs(res.Get("selection"));
        if (ticked.Count == 0) return "the selection";
        var record = InPlaceResolve.RecordOf(res);
        if (evaluatedOnly) return NamesOf(ScanPlugins.Named(ticked, record), 3);   // RB0c-2: the rule's one owner
        return NamesOf(WhoList(res), 3);
    }

    /// <summary>Each ticked mod in the record's words (<see cref="ScanPlugins.Words"/>), in the order ticked.</summary>
    static List<string> WhoList(PyDict res)
    {
        var by = InPlaceResolve.RecordOf(res).ToDictionary(r => r.Mod, StringComparer.OrdinalIgnoreCase);
        return Py.Strs(res.Get("selection")).Select(m => by.TryGetValue(m, out var r) ? ScanPlugins.Words(r) : m).ToList();
    }

    /// <summary>V1-2: what opens the tab's scope sentence: why each kept plugin of a ticked mod is not evaluated as the mod's
    /// (<see cref="ScanPlugins.UnseenLines"/>, the rule's one owner), then a space; empty when every kept plugin is.</summary>
    public static string Unseen(PyDict res) => ScanPlugins.UnseenLines(InPlaceResolve.RecordOf(res)) is { Length: > 0 } s ? s + " " : "";

    static string NamesOf(IEnumerable<string> items, int most = 6)
    {
        var all = items.ToList();
        return string.Join(", ", all.Take(most)) + (all.Count > most ? $" and {all.Count - most} more" : "");
    }

    /// <summary>The tab's plain sentence on what the ticked mods touch, from the combined arm's scope: the cells their
    /// plugins edit, the other enabled plugins with records in those cells or within the ring around them, and the
    /// disabled, unticked mods whose plugins also edit them.</summary>
    public static string Line(PyDict scope, PyDict res, PyDict disabledMods)
    {
        var ticked = Py.Strs(res.Get("selection"));
        var targets = Py.ListOrEmpty(scope.Get("targets")).Select(Py.D).ToList();
        var mine = targets.Select(t => PyText.Lower(PyText.Str(t.Get("name")))).ToHashSet(StringComparer.Ordinal);
        var cells = targets.SelectMany(t => Py.ListOrEmpty(Py.DictOrEmpty(Py.DictOrEmpty(t.Get("footprint")).Get("placed")).Get("cells"))).Select(Py.D);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ext = new List<(string worldspace, List<string?> names)>();
        var interiors = new List<string>();
        foreach (var c in cells)
        {
            string cell = PyText.Repr(c.Get("cell"));
            if (c.Get("kind") as string == "persistent" || !seen.Add(cell)) continue;
            if (c.Get("kind") as string == "interior")
                interiors.Add(Py.Truthy(c.Get("name")) ? Py.S(c["name"]) : Py.S(c.Get("cell")));
            else
            {
                string ws = Py.Truthy(c.Get("worldspace")) ? Py.S(c["worldspace"]) : Py.Truthy(c.Get("worldspaceKey")) ? Py.S(c["worldspaceKey"]) : "a worldspace";
                int at = ext.FindIndex(x => x.worldspace == ws);
                if (at < 0) { ext.Add((ws, [])); at = ext.Count - 1; }
                ext[at].names.Add(c.Get("name") as string);
            }
        }
        string who = Who(res, evaluatedOnly: true);
        var parts = new List<string>();
        foreach (var (ws, names) in ext)
        {
            var named = names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList();
            parts.Add($"{names.Count} cell{(names.Count != 1 ? "s" : "")} in {ws}" + (named.Count > 0 ? $" ({NamesOf(named, 3)})" : ""));
        }
        if (interiors.Count > 0) parts.Add($"{interiors.Count} interior{(interiors.Count != 1 ? "s" : "")} ({NamesOf(interiors, 3)})");
        if (parts.Count == 0) return $"{who} places nothing in any cell, so no other plugin shares its cells.";
        var contributors = Py.DictOrEmpty(scope.Get("locationContributors"));
        var nearby = Py.DictOrEmpty(scope.Get("nearby"));
        var inside = Py.ListOrEmpty(contributors.Get("locations")).SelectMany(loc => Py.ListOrEmpty(Py.D(loc).Get("plugins"))).Select(p => Py.S(Py.D(p)["name"]));
        var near = Py.ListOrEmpty(nearby.Get("plugins")).Select(p => Py.S(Py.D(p)["name"]));
        // RB3-2: a ticked mod's own copy of a plugin it does not check is the mod's, not another plugin: said as the mod's
        var touching = inside.Concat(near).Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var own = ScanPlugins.OwnUnchecked(InPlaceResolve.RecordOf(res))
            .Select(o => (o.Mod, Plugins: o.Plugins.Where(p => touching.Contains(PyText.Lower(p)) && !mine.Contains(PyText.Lower(p))).ToList())).Where(o => o.Plugins.Count > 0).ToList();
        var ownNames = own.SelectMany(o => o.Plugins).Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var others = PyOrder.SortedByLowerKey(PyOrder.SortedByCodePoint(inside.Concat(near).Distinct().Where(n => !mine.Contains(PyText.Lower(n)) && !ownNames.Contains(PyText.Lower(n)) && !BaseGame(n))));
        object ring = Py.Truthy(nearby.Get("ring")) ? nearby["ring"]! : 0L;
        string joined = string.Join(" and ", parts);
        if (contributors.Get("complete") is false)
        {
            // never "no other plugin" from a walk that did not finish: say what could not be read
            var missing = Py.ListOrEmpty(contributors.Get("missing"));
            string first = missing.Count > 0 ? PyText.Str(missing[0]) : "";
            return $"{who} edits " + joined + "; which other plugins touch those cells is not known: "
                   + (missing.Count > 0 ? $"{missing.Count} plugin(s) could not be read for it ({(first.Length > 160 ? first[..160] : first)})"
                       : "the probe's footprint walk was incomplete") + ".";
        }
        string line = $"{who} edits " + joined + "; ";
        line += others.Count > 0
            ? $"{others.Count} other enabled plugin{(others.Count != 1 ? "s touch" : " touches")} those cells"
              + (Py.Truthy(ring) ? $" or the {PyText.Str(ring)} cells around them" : "") + $": {NamesOf(others, 6)}."
            : "no other enabled plugin besides the base game touches those cells"
              + (Py.Truthy(ring) ? $" or the {PyText.Str(ring)} cells around them (persistent references placed into those cells are not read)" : "") + ".";
        foreach (var (mod, plugins) in own) line += $" {mod}'s own {ScanPlugins.Names(plugins)} also {(plugins.Count == 1 ? "touches" : "touch")} them.";
        var alsoScanned = Py.ListOrEmpty(nearby.Get("alsoScanned")).Select(Py.D).ToList();
        var hintMods = new List<string>();
        foreach (var x in alsoScanned)
            if (Py.Truthy(x.Get("footprintCells")) || Py.Truthy(x.Get("ringCells")))
                if (disabledMods.Get(PyText.Lower(PyText.Str(x.Get("name")))) is string m && m.Length > 0 && !hintMods.Contains(m)) hintMods.Add(m);
        foreach (string m in hintMods.Take(3)) line += $" {m} (disabled in MO2) also edits these cells; tick it to test them together.";
        if (hintMods.Count > 3) line += $" {hintMods.Count - 3} more disabled mods also edit them.";
        var unread = alsoScanned.Where(x => Py.Truthy(x.Get("unreadable"))).ToList();
        if (unread.Count > 0)
            line += $" {unread.Count} disabled plugin{(unread.Count != 1 ? "s" : "")} could not be read for this "
                    + $"({NamesOf(unread.Select(x => PyText.Str(x.Get("name"))), 3)}), so whether they edit these cells is not known.";
        return line;
    }
}
