using System.Diagnostics;
using System.Text.Json;
using HarnessShared;
using F = HarnessShared.RouteCutFixture;

// blockprobe --self-test, Gate E's part: the per-reference arm (--near) on RouteCutFixture's near fixture, laid out as an MO2
// instance and judged by THIS program run as a child process, as the app runs it. Profile P loads RnMaster.esm; profile Q adds
// RnMover.esp, which moves G onto the corridor. Each case against the fixture's table (RouteCutFixture.WriteNear):
//   NR-1  a whole-plugin run lists every reference it judged, a fine or unmeasured one too, so absent is never read as fine
//   NR-2  --near K judges K and the neighbour whose route window reaches K (N1), not F or G, and K's and N1's verdicts are the
//         whole run's
//   NR-3  --also-at widens the set to what K's box reaches at the other place (F at K moved to -400, 0)
//   NR-4  the created cut: G not measured under P, cut under Q, and the two runs (each --also-at the other's place) judge
//         the same set
//   NR-5  the rows file names what it was asked about
//   NR-6  --near-file (Gate D, a batch nudge's proof) with K and G judges the union of their two --near sets, and each Judged
//         row's NearOf names the near reference(s) whose window admitted it
//   NR-7  every verdict of that one run is the verdict of the --near run of its own near reference
//   NR-8  each Judged row of a --near-file run names in FloorFrom the near references whose floor shape, at any of their places,
//         gives an up-facing surface within a floor reading's reach at a point its route measurement read: K's names the slab S
//         (its other place lies in K's window, its top 30 u up), not G (its box lies there too, its top 70 u up); unmeasured G's
//         and S's name none
static class BlockNearSelfTest
{
    static string Fk(Mutagen.Bethesda.Plugins.FormKey k) => k.ToString();

    public static void Checks(ProbeSelfTest t)
    {
        var w = F.WriteNear(Path.Combine(t.Root, "near"));
        var inst = Path.Combine(t.Root, "near-instance"); var game = Path.Combine(t.Root, "near-game");
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        Directory.CreateDirectory(Path.Combine(inst, "overwrite"));
        CopyDir(Path.Combine(w.ModsDir, F.NearKey.Name), Path.Combine(inst, "mods", F.NearKey.Name));
        File.Copy(w.Master, Path.Combine(inst, "mods", F.NearKey.Name, Path.GetFileName(w.Master)), true);
        Directory.CreateDirectory(Path.Combine(inst, "mods", F.NearMoverKey.Name));
        File.Copy(w.Mover, Path.Combine(inst, "mods", F.NearMoverKey.Name, Path.GetFileName(w.Mover)), true);
        foreach (var (prof, plugins) in new[] { ("P", new[] { "RnMaster.esm" }), ("Q", new[] { "RnMaster.esm", "RnMover.esp" }) })
        {
            var pd = Path.Combine(inst, "profiles", prof); Directory.CreateDirectory(pd);
            File.WriteAllLines(Path.Combine(pd, "plugins.txt"), plugins.Select(p => "*" + p));
            File.WriteAllLines(Path.Combine(pd, "loadorder.txt"), plugins);
            File.WriteAllLines(Path.Combine(pd, "modlist.txt"), plugins.Length == 1 ? new[] { "+RnMaster" } : new[] { "+RnMover", "+RnMaster" });
        }

        var nearOf = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);   // label -> judged key -> NearOf
        var floorFrom = new Dictionary<string, Dictionary<string, List<string>?>>(StringComparer.Ordinal);   // label -> judged key -> FloorFrom
        string readMode = "on";
        (int Exit, string Out, Dictionary<string, string>? Judged, JsonElement? Near) Probe(string profile, string label, params string[] args)
        {
            var rows = Path.Combine(t.Root, label + ".route-cut-rows.json");
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args.Concat(new[] { "--rows", rows })) psi.ArgumentList.Add(a);
            psi.Environment["SKYWRIGHT_MO2_INSTANCE"] = inst; psi.Environment["SKYWRIGHT_MO2_PROFILE"] = profile; psi.Environment["SKYWRIGHT_GAME_PATH"] = game;
            psi.Environment["SKYWRIGHT_RUNLOG_DIR"] = Path.Combine(t.Root, "runlog");
            psi.Environment[WorldReadSwitch.SwitchVariable] = readMode;
            psi.Environment[WorldReadSwitch.CacheVariable] = Path.Combine(t.Root, "near-world-read");
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            var text = o.Result + e.Result;
            if (p.ExitCode != 0 || !File.Exists(rows)) return (p.ExitCode, text, null, null);
            using var doc = JsonDocument.Parse(File.ReadAllText(rows));
            Dictionary<string, string>? judged = null;
            if (doc.RootElement.TryGetProperty("Judged", out var j) && j.ValueKind == JsonValueKind.Array)
            {
                judged = j.EnumerateArray().ToDictionary(x => x.GetProperty("FormKey").GetString()!, x => x.GetProperty("Verdict").GetString()!, StringComparer.OrdinalIgnoreCase);
                nearOf[label] = j.EnumerateArray().ToDictionary(x => x.GetProperty("FormKey").GetString()!,
                    x => x.TryGetProperty("NearOf", out var no) && no.ValueKind == JsonValueKind.Array ? no.EnumerateArray().Select(y => y.GetString()!).ToList() : new List<string>(),
                    StringComparer.OrdinalIgnoreCase);
                floorFrom[label] = j.EnumerateArray().ToDictionary(x => x.GetProperty("FormKey").GetString()!,
                    x => x.TryGetProperty("FloorFrom", out var ff) && ff.ValueKind == JsonValueKind.Array ? ff.EnumerateArray().Select(y => y.GetString()!).ToList() : null,
                    StringComparer.OrdinalIgnoreCase);
            }
            JsonElement? near = doc.RootElement.TryGetProperty("Near", out var n) && n.ValueKind == JsonValueKind.Object ? n.Clone() : null;
            return (p.ExitCode, text, judged, near);
        }
        static string Show(Dictionary<string, string>? j) => j is null ? "no Judged list" : string.Join(", ", j.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {kv.Value}"));
        static string Last(string s) => s.Length <= 300 ? s.Trim() : s[^300..].Trim();

        var whole = Probe("P", "nr-whole", "RnMaster.esm");
        t.Check("NR-1 a whole run lists every reference it judged, the unmeasured G too (absent is never fine)",
                whole.Exit == 0 && whole.Judged is { } wj && F.NearBoxes.All(b => wj.ContainsKey(Fk(b.Key))) && wj.GetValueOrDefault(Fk(F.G)) == "NotMeasured",
                whole.Exit == 0 ? Show(whole.Judged) : $"exit {whole.Exit}: {Last(whole.Out)}");

        var near = Probe("P", "nr-near", "RnMaster.esm", "--near", Fk(F.K));
        bool sameAsWhole(string k) => near.Judged is { } nj && whole.Judged is { } wj2 && nj.TryGetValue(k, out var a) && wj2.TryGetValue(k, out var b) && a == b;
        t.Check("NR-2 --near K judges K and N1 (its window reaches K), not F or G",
                near.Exit == 0 && near.Judged is { } n2 && n2.Keys.OrderBy(x => x).SequenceEqual(new[] { Fk(F.K), Fk(F.N1) }.OrderBy(x => x), StringComparer.OrdinalIgnoreCase),
                near.Exit == 0 ? Show(near.Judged) : $"exit {near.Exit}: {Last(near.Out)}");
        t.Check("NR-2b K's and N1's verdicts under --near are the whole run's",
                sameAsWhole(Fk(F.K)) && sameAsWhole(Fk(F.N1)) && whole.Judged?.GetValueOrDefault(Fk(F.K)) is "Blocked" or "LikelyBlocked",
                $"near {Show(near.Judged)} / whole {Show(whole.Judged)}");

        var also = Probe("P", "nr-also", "RnMaster.esm", "--near", Fk(F.K), "--also-at", "-400,0,0");
        t.Check("NR-3 --also-at -400,0,0 widens the set to F, which K's box reaches there",
                also.Exit == 0 && also.Judged is { } n3 && n3.ContainsKey(Fk(F.F)) && n3.ContainsKey(Fk(F.K)) && !n3.ContainsKey(Fk(F.G)),
                also.Exit == 0 ? Show(also.Judged) : $"exit {also.Exit}: {Last(also.Out)}");

        var before = Probe("P", "nr-g-before", "RnMaster.esm", "--near", Fk(F.G), "--also-at", FormattableString.Invariant($"{F.GMoved.X},{F.GMoved.Y},0"));
        var after = Probe("Q", "nr-g-after", "RnMaster.esm", "--near", Fk(F.G), "--also-at", "-300,700,0");
        string? gb = before.Judged?.GetValueOrDefault(Fk(F.G)), ga = after.Judged?.GetValueOrDefault(Fk(F.G));
        t.Check("NR-4 the created cut: G not measured where RnMaster places it, Blocked or LikelyBlocked where RnMover moves it",
                gb == "NotMeasured" && ga is "Blocked" or "LikelyBlocked", $"before {gb ?? "absent"} ({(before.Exit == 0 ? "exit 0" : Last(before.Out))}), after {ga ?? "absent"} ({(after.Exit == 0 ? "exit 0" : Last(after.Out))})");
        t.Check("NR-4b the two runs, each also at the other's place, judge the same references",
                before.Judged is { } bj && after.Judged is { } aj && bj.Keys.OrderBy(x => x).SequenceEqual(aj.Keys.OrderBy(x => x), StringComparer.OrdinalIgnoreCase) && bj.Count >= 2,
                $"before {Show(before.Judged)} / after {Show(after.Judged)}");

        t.Check("NR-5 the rows file names the reference it was asked about",
                near.Near is { } nn && nn.TryGetProperty("Reference", out var r) && string.Equals(r.GetString(), Fk(F.K), StringComparison.OrdinalIgnoreCase),
                near.Near?.ToString() ?? "no Near");

        // Gate D: one run for a batch's moved objects, K at its place and G also at the place RnMover moves it to (as nr-g-before)
        var file = Path.Combine(t.Root, "nr-batch.near.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new object[]
        {
            new { key = Fk(F.K), alsoAt = Array.Empty<float[]>() },
            new { key = Fk(F.G), alsoAt = new[] { new[] { F.GMoved.X, F.GMoved.Y, 0f } } },
        }));
        var batch = Probe("P", "nr-batch", "RnMaster.esm", "--near-file", file);
        var union = (near.Judged?.Keys ?? Enumerable.Empty<string>()).Concat(before.Judged?.Keys ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var of = nearOf.GetValueOrDefault("nr-batch");
        bool Admitted(IEnumerable<string>? keys, string by) => keys is not null && of is not null && keys.All(k => of.TryGetValue(k, out var l) && l.Contains(by, StringComparer.OrdinalIgnoreCase));
        string ShowOf() => of is null ? "no Judged list" : string.Join(", ", of.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} by [{string.Join("+", kv.Value)}]"));
        t.Check("NR-6 --near-file with K and G judges the union of their --near sets, and NearOf names who admitted each",
                batch.Exit == 0 && batch.Judged is { } bj6 && bj6.Keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).SequenceEqual(union, StringComparer.OrdinalIgnoreCase) && union.Count >= 3
                && Admitted(near.Judged?.Keys, Fk(F.K)) && Admitted(before.Judged?.Keys, Fk(F.G)),
                batch.Exit == 0 ? $"judged {Show(batch.Judged)}; NearOf {ShowOf()}; the --near sets' union [{string.Join(", ", union)}]" : $"exit {batch.Exit}: {Last(batch.Out)}");
        t.Check("NR-7 every verdict of the one run is its own --near run's",
                batch.Judged is { } bj7 && near.Judged is { } kj && before.Judged is { } gj
                && kj.All(kv => bj7.GetValueOrDefault(kv.Key) == kv.Value) && gj.All(kv => bj7.GetValueOrDefault(kv.Key) == kv.Value),
                $"one run {Show(batch.Judged)} / K's {Show(near.Judged)} / G's {Show(before.Judged)}");

        // Gate D's drop rule: K is measured (NR-2b) and its route window (box -70..70 grown 256 u) runs along the corridor over
        // x -326..326. G's box at its other place (-300, 0) lies there, but its top stands 70 u up, out of a floor reading's reach,
        // so it changes no floor K read; the slab S, given (-200, 0, -40) as its other place, has its top 30 u up there, a floor a
        // reading can return. G and S at their own places are not measured: their verdicts read no floor.
        var slab = Path.Combine(t.Root, "nr-floor.near.json");
        File.WriteAllText(slab, JsonSerializer.Serialize(new object[]
        {
            new { key = Fk(F.K), alsoAt = Array.Empty<float[]>() },
            new { key = Fk(F.S), alsoAt = new[] { new[] { F.SMoved.X, F.SMoved.Y, F.SMoved.Z } } },
        }));
        var floorRun = Probe("P", "nr-floor", "RnMaster.esm", "--near-file", slab);
        var ffG = floorFrom.GetValueOrDefault("nr-batch"); var ffS = floorFrom.GetValueOrDefault("nr-floor");
        static string ShowFf(Dictionary<string, List<string>?>? ff) => ff is null ? "no Judged list" : string.Join(", ", ff.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} [{(kv.Value is null ? "none" : string.Join("+", kv.Value))}]"));
        t.Check("NR-8 --near-file: each Judged row names the near references that could change a floor its route measurement read (an up-facing surface within reach)",
                ffG is not null && ffS is not null && ffG.Values.Concat(ffS.Values).All(v => v is not null)
                && batch.Judged?.GetValueOrDefault(Fk(F.K)) is "Blocked" or "LikelyBlocked" && floorRun.Judged?.GetValueOrDefault(Fk(F.K)) is "Blocked" or "LikelyBlocked"
                && ffG.GetValueOrDefault(Fk(F.K)) is { } kg && !kg.Contains(Fk(F.G), StringComparer.OrdinalIgnoreCase)
                && ffS.GetValueOrDefault(Fk(F.K)) is { } ks && ks.Contains(Fk(F.S), StringComparer.OrdinalIgnoreCase)
                && batch.Judged?.GetValueOrDefault(Fk(F.G)) == "NotMeasured" && ffG.GetValueOrDefault(Fk(F.G)) is { Count: 0 }
                && floorRun.Judged?.GetValueOrDefault(Fk(F.S)) == "NotMeasured" && ffS.GetValueOrDefault(Fk(F.S)) is { Count: 0 },
                $"with G: FloorFrom {ShowFf(ffG)}; verdicts {Show(batch.Judged)} / with S: FloorFrom {ShowFf(ffS)}; verdicts {(floorRun.Exit == 0 ? Show(floorRun.Judged) : $"exit {floorRun.Exit}: {Last(floorRun.Out)}")}");
        string candidate = Path.Combine(t.Root, "nr-order.json");
        File.WriteAllText(candidate, JsonSerializer.Serialize(new CandidateFile(1, "route receipt", "P", new[] { "RnMaster.esm" },
            null, Array.Empty<string>(), null), CandidateFile.Json));
        var bound = Probe("P", "nr-bound", "--order", candidate, "RnMaster.esm", "--near", Fk(F.K), "--also-at", "-400,0,0");
        var cfg = HarnessOrderCli.Resolve("P", Path.Combine(inst, "profiles", "P"), Path.Combine(inst, "mods"), Path.Combine(game, "Data"),
            Path.Combine(inst, "overwrite"), game, candidate, null, null);
        RouteCutInputs? receipt = null;
        if (bound.Exit == 0)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(t.Root, "nr-bound.route-cut-rows.json")));
            receipt = document.RootElement.GetProperty("Inputs").Deserialize<RouteCutInputs>();
        }
        var question = RouteCutQuestion.ForProof(new[] { "RnMaster.esm" }, new[] { new RouteCutNear(Fk(F.K), new[] { new[] { -400f, 0, 0 } }) }, false);
        t.Check("NR-9 actual ordered route rows bind configuration, question and model bytes", receipt is not null
            && receipt.Unbound(cfg.Identity("load-time", "baseline"), question) is null && receipt.Assets.Count > 0
            && receipt.Assets.All(a => a.Complete) && bound.Judged is { } boundJudged && also.Judged is { } alsoJudged
            && boundJudged.Count == alsoJudged.Count && boundJudged.All(p => alsoJudged.GetValueOrDefault(p.Key) == p.Value),
            "same route verdicts as the profile run; " + Last(bound.Out));
        using var assets = SkyWright.Core.AssetResolver.Build(Path.Combine(inst, "overwrite"), Path.Combine(inst, "mods"), Path.Combine(game, "Data"), cfg.EnabledMods, cfg.Archives.Archives);
        var tracked = new SkyWright.Engine.AssetInputSnapshot(assets);
        var races = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, ActorBand.RaceFacts>
        { [F.K] = new(1, 1, true, "receipt", "missing-skeleton.nif", "missing-skeleton.nif") };
        ActorBand.ResolveControllers(races, assets, (path, hash) => tracked.MatchDecoded(path, hash));
        t.Check("NR-10 skeleton reads include the missing input once", tracked.Identities.SingleOrDefault() is
            { Source: null, Sha256: null } missing && missing.RelativePath == SkyWright.Engine.AssetInputSnapshot.PathOf("meshes/missing-skeleton.nif"),
            "controller input cannot disappear from the receipt");
        readMode = "off";
        var fullBound = Probe("P", "nr-full-bound", "--order", candidate, "RnMaster.esm", "--near", Fk(F.K), "--also-at", "-400,0,0");
        var fullFloor = Probe("P", "nr-full-floor", "RnMaster.esm", "--near-file", slab);
        bool Same(string a, string b) => System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(t.Root, a + ".route-cut-rows.json"))),
            System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(t.Root, b + ".route-cut-rows.json"))));
        t.Check("NR-11 prepared single reads preserve the entire ordered proof including asset receipts", fullBound.Exit == 0
            && bound.Out.Contains("world read: route spaces and complete holders:", StringComparison.Ordinal)
            && Same("nr-bound", "nr-full-bound"), Last(fullBound.Out));
        t.Check("NR-12 prepared batch reads preserve every row and floor dependency", fullFloor.Exit == 0
            && floorRun.Out.Contains("world read: route spaces and complete holders:", StringComparison.Ordinal)
            && Same("nr-floor", "nr-full-floor"), Last(fullFloor.Out));
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, true);
        }
    }
}
