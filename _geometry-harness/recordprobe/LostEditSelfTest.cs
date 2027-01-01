using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;

/// <summary>recordprobe --self-test: the lost-edit checks' known answers (LE1-LE24), each one assertion, over houseCARL
/// answers in the shapes its record tool gives (summary, tree, delta: lab3's transcripts, record checks Gate A), written
/// here so each clause of the rule has a case that only it decides. A fixture is the order, its records (each with its
/// touching plugins in load order, winner last, and each other version's delta lines against the winner) and each
/// plugin's delta lines against another plugin; a pair with no lines is identical.</summary>
static class LostEditSelfTest
{
    const string Mods = @"X:\inst\mods";

    internal sealed record Rec(string FormId, string Type, string[] Touchers, Dictionary<string, string[]> VsWinner, string? Edid = null,
                      HashSet<string>? Incomplete = null, bool NoDepth = false, string? Winner = null, HashSet<string>? Partials = null);

    internal sealed class Fx
    {
        public List<OrderPlugin> Order = new();
        public List<Rec> Recs = new();
        public Dictionary<(string Source, string Versus, string FormId), string[]> Auth = new();
        /// <summary>The change reads (form delta) houseCARL marks incomplete.</summary>
        public HashSet<(string Source, string Versus, string FormId)> AuthIncomplete = new();
        /// <summary>The registration check's reads (RegistrationSelfTest): each copy's form-list items, by plugin and record,
        /// and the item a copy's read could not give (its line a note); and houseCARL's errors-check answer.</summary>
        public Dictionary<(string Source, string FormId), string[]> Items = new();
        public HashSet<(string Source, string FormId)> ItemNote = new();
        public string? CheckAnswer;

        public string Call(string tool, IReadOnlyDictionary<string, object?> args)
        {
            // the check tool: the case's own answer, else houseCARL's answer with no record with scripts and no seed reached
            if (tool == ToolNames.Check)
                return CheckAnswer ?? "{\"families\":{\"scripts\":{\"records_with_scripts\":0,\"unbound\":0,\"unverifiable\":0,\"records\":[]},"
                                    + "\"dialogue\":{\"seeds_validated\":0,\"seeds_unreachable_total\":0,\"findings_found\":0,\"seeds\":[]}}}";
            if (tool != ToolNames.Records) throw new InvalidOperationException($"the fixture answers {ToolNames.Records} only, not {tool}");
            string form = (string)((Dictionary<string, object?>)args["project"]!)["form"]!;
            var ids = args.TryGetValue("formids", out var f) && f is string[] fs ? fs : Array.Empty<string>();
            Rec R(string id) => Recs.First(r => r.FormId == id);
            object reply = form switch
            {
                "summary" => Summary((IEnumerable<string>)((Dictionary<string, object?>)args["plugins"]!)["names"]!),
                "tree" => new Dictionary<string, object?> { ["form"] = "tree", ["count"] = ids.Length, ["truncated"] = false, ["rows"] = ids.Select(id => Tree(R(id))).ToList() },
                "delta" => new Dictionary<string, object?> { ["form"] = "delta", ["count"] = ids.Length, ["truncated"] = false,
                    ["rows"] = ids.Select(id => Delta(R(id), (string)args["source"]!, (string)args["versus"]!)).ToList() },
                "fields" => new Dictionary<string, object?> { ["count"] = ids.Length, ["truncated"] = false,
                    ["records"] = ids.Select(id => Fields(R(id), (string)args["source"]!)).ToList() },
                _ => throw new InvalidOperationException("form " + form),
            };
            return JsonSerializer.Serialize(reply);
        }

        object Summary(IEnumerable<string> names)
        {
            var set = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var m = Recs.Where(r => r.Touchers.Any(set.Contains)).Select(r =>
            {
                var d = new Dictionary<string, object?> { ["formid"] = r.FormId, ["type"] = r.Type, ["winner"] = r.Winner ?? r.Touchers[^1] };
                if (!r.NoDepth) d["override_depth"] = r.Touchers.Length;
                return d;
            }).ToList();
            return new Dictionary<string, object?> { ["form"] = "summary", ["total"] = m.Count, ["truncated"] = false, ["matches"] = m };
        }

        // what the server's writer counts and says (FieldsDiff): its no-verdict lines, in the two forms it writes them, and no cap
        static int NoVerdict(IEnumerable<string> lines) => lines.Count(l => l.Contains(": NOT COMPARED ", StringComparison.Ordinal) || l.Contains(": UNREADABLE ", StringComparison.Ordinal));

        static object Tree(Rec r) => new Dictionary<string, object?>
        {
            ["formid"] = r.FormId, ["type"] = r.Type, ["editorid"] = r.Edid, ["touchers"] = r.Touchers,
            ["nodes"] = r.Touchers.Select(t =>
            {
                var node = t == (r.Winner ?? r.Touchers[^1])
                    ? new Dictionary<string, object?> { ["plugin"] = t, ["is_winner"] = true }
                    : new Dictionary<string, object?> { ["plugin"] = t, ["is_winner"] = false, ["complete"] = r.Incomplete?.Contains(t) != true,
                                                        ["deltas"] = r.VsWinner.GetValueOrDefault(t) ?? Array.Empty<string>(),
                                                        ["no_verdict_count"] = NoVerdict(r.VsWinner.GetValueOrDefault(t) ?? Array.Empty<string>()), ["capped"] = false };
                if (r.Partials?.Contains(t) == true) node["is_partial"] = true;
                return node;
            }).ToList(),
        };

        object Fields(Rec r, string source)
        {
            if (!Items.TryGetValue((source, r.FormId), out var items))
                return new Dictionary<string, object?> { ["formid"] = r.FormId, ["error"] = $"source: '{source}' has no version of {r.FormId}." };
            var fields = new List<Dictionary<string, object?>> { new() { ["path"] = "Items", ["note"] = $"[list: {items.Length} item(s)]" } };
            for (int i = 0; i < items.Length; i++)
                fields.Add(ItemNote.Contains((source, r.FormId)) && i == 0 ? new() { ["path"] = $"Items[{i}]", ["note"] = "UNREADABLE (a fault reading the link)" }
                                                                          : new() { ["path"] = $"Items[{i}]", ["value"] = items[i] });
            return new Dictionary<string, object?> { ["formid"] = r.FormId, ["type"] = r.Type, ["source"] = source, ["fields"] = fields };
        }

        object Delta(Rec r, string source, string versus)
        {
            if (versus == "previous_provider")
            {
                int i = Array.IndexOf(r.Touchers, source);
                if (i == 0) return new Dictionary<string, object?> { ["formid"] = r.FormId, ["error"] = $"versus: no previous provider — '{source}' DEFINES {r.FormId} (bottom of the touching list); there is nothing beneath it to compare against." };
                versus = r.Touchers[i - 1];
            }
            var lines = Auth.GetValueOrDefault((source, versus, r.FormId)) ?? Array.Empty<string>();
            return new Dictionary<string, object?> { ["formid"] = r.FormId, ["type"] = r.Type, ["complete"] = !AuthIncomplete.Contains((source, versus, r.FormId)), ["deltas"] = lines,
                                                     ["no_verdict_count"] = NoVerdict(lines), ["capped"] = false };
        }
    }

    internal static OrderPlugin P(string name, string? folder, bool selected, params string[] masters) =>
        new(name, RecordClashRule.ModOf(folder is null ? Path.Combine(@"X:\game\Data", name) : Path.Combine(Mods, folder, name), Mods),
            RecordChecks.IsGameFile(name), selected, masters);

    /// <summary>The order every case uses; <paramref name="selected"/> names the selection.</summary>
    internal static List<OrderPlugin> Order(params string[] selected)
    {
        bool S(string n) => selected.Contains(n);
        return new()
        {
            P("Skyrim.esm", null, S("Skyrim.esm")), P("Update.esm", null, S("Update.esm"), "Skyrim.esm"),
            P("Base.esp", "Base Mod", S("Base.esp"), "Skyrim.esm"), P("Base - Extra.esp", "Base Mod", S("Base - Extra.esp"), "Skyrim.esm"),
            P("Patch.esp", "Patch Mod", S("Patch.esp"), "Skyrim.esm", "Base.esp"), P("Hub.esp", "Hub Mod", S("Hub.esp"), "Skyrim.esm", "Patch.esp"),
            P("Mid.esp", "Mid Mod", S("Mid.esp"), "Skyrim.esm"), P("Late.esp", "Late Mod", S("Late.esp"), "Skyrim.esm"),
            P("Other.esp", "Other Mod", S("Other.esp"), "Skyrim.esm"),
        };
    }

    const string R1 = "000801:Skyrim.esm";

    /// <summary>Base.esp moved a placed object of Skyrim.esm; <paramref name="winner"/> overrides it with another position.</summary>
    static Fx Moved(string winner, params string[] selected)
    {
        var fx = new Fx
        {
            Order = Order(selected),
            Recs = { new Rec(R1, "PlacedObject", new[] { "Skyrim.esm", "Base.esp", winner }, new() { ["Base.esp"] = new[] { $"Placement.Position=1,2,3 ({winner} 4,5,6)" } }) },
        };
        fx.Auth[("Base.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=1,2,3 (Skyrim.esm 0,0,0)" };
        return fx;
    }

    static CheckResult Run(Fx fx, bool cells = false, bool instrument = false, Selection? sel = null) =>
        LostEditCheck.Run(new RecordContext(fx.Call, fx.Order, instrument, sel), cells);

    /// <summary>The setup without the selected mods: LE3's order with Base.esp (the selection, mod Base Mod) not loaded.</summary>
    static Fx Without()
    {
        var fx = Moved("Other.esp");
        fx.Order = fx.Order.Where(p => p.Mod != "folder:Base Mod").ToList();
        fx.Recs[0] = fx.Recs[0] with { Touchers = new[] { "Skyrim.esm", "Other.esp" }, VsWinner = new() };
        return fx;
    }
    static readonly Selection BaseSelected = new(new[] { "Base.esp" }, new[] { "Base Mod" });

    static string Show(IReadOnlyDictionary<string, long>? d) => string.Join(", ", (d ?? new Dictionary<string, long>()).Select(kv => $"{kv.Key} {kv.Value}"));

    /// <summary>Exactly these rows (loser, winner, field) and these no-row reasons; and, when given, these not-judged reasons.</summary>
    static string? Expect(CheckResult r, (string A, string B, string Field)[] rows, (string Why, long N)[] aside, (string Why, long N)[]? unj = null)
    {
        var got = r.Rows.Select(c => (c.A, c.B, c.Alternative?[0].Label ?? "")).ToList();
        var sa = r.Coverage[0].SetAside ?? new Dictionary<string, long>();
        var un = r.Coverage[0].Unjudgeable ?? new Dictionary<string, long>();
        bool ok = got.SequenceEqual(rows) && sa.Count == aside.Length && aside.All(x => sa.GetValueOrDefault(x.Why) == x.N)
                  && (unj is null || (un.Count == unj.Length && unj.All(x => un.GetValueOrDefault(x.Why) == x.N)));
        return ok ? null : $"expected rows [{string.Join("; ", rows)}], no row: {string.Join(", ", aside.Select(x => $"{x.Why} {x.N}"))}"
                           + (unj is null ? "" : $", not judged: {string.Join(", ", unj.Select(x => $"{x.Why} {x.N}"))}")
                           + $"; got rows [{string.Join("; ", got)}], no row: {Show(sa)}, not judged: {Show(un)}";
    }

    static readonly (string, long)[] None = Array.Empty<(string, long)>();

    /// <summary>Mid.esp changed a Scale; Late.esp, made with Skyrim.esm only, restates Skyrim.esm's value over it; Other.esp wins.</summary>
    static Fx Restated(params string[] selected)
    {
        const string id = "000810:Skyrim.esm";
        var fx = new Fx
        {
            Order = Order(selected),
            Recs = { new Rec(id, "PlacedObject", new[] { "Skyrim.esm", "Mid.esp", "Late.esp", "Other.esp" },
                             new() { ["Mid.esp"] = new[] { "Scale=2 (Other.esp 3)" }, ["Late.esp"] = new[] { "Scale=1 (Other.esp 3)" } }) },
        };
        fx.Auth[("Mid.esp", "Skyrim.esm", id)] = new[] { "Scale=2 (Skyrim.esm 1)" };
        fx.Auth[("Late.esp", "Mid.esp", id)] = new[] { "Scale=1 (Mid.esp 2)" };
        return fx;
    }

    static Fx OneRecord(string id, string type, string[] vsWinner, string[] authored, bool selectedBase = true)
    {
        var fx = new Fx { Order = Order(selectedBase ? "Base.esp" : "Mid.esp"), Recs = { new Rec(id, type, new[] { "Skyrim.esm", "Base.esp", "Other.esp" }, new() { ["Base.esp"] = vsWinner }) } };
        fx.Auth[("Base.esp", "Skyrim.esm", id)] = authored;
        return fx;
    }

    /// <summary>A row's full values (CheckResult.Detail), read as the rows.json file holds them.</summary>
    static JsonElement DetailOf(CheckResult r, int i) => JsonSerializer.SerializeToElement(r.Detail![i]);
    static string? Value(CheckResult r, int i, string k) => DetailOf(r, i).GetProperty(k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static IReadOnlyList<string> PathsOf(CheckResult r, int i) => DetailOf(r, i).GetProperty("paths").EnumerateArray().Select(x => x.GetString() ?? "").ToList();

    static bool OneSentence(string s) => s.EndsWith('.') && System.Text.RegularExpressions.Regex.Matches(s, @"[.!?](\s|$)").Count == 1;

    public static readonly (string Name, Func<string?> Check)[] Cases =
    {
        ("LE-P1 White River Watch 0E1F81 loses padding alone, with no skills warning", () =>
        {
            var fx = Skills();
            var r = Run(fx);
            return r.Coverage[0] is { Judged: 1, Compared: 0 } && r.Rows.Count == 0 && r.Detail!.Count == 0
                && r.Coverage[0].SetAside?.GetValueOrDefault(LostEditRule.Padding) == 2
                && r.Coverage[0].Unjudgeable?.Count == 0 && Run(fx, instrument: true).Rows.Count == 1
                ? null : $"rows {r.Rows.Count}, coverage {JsonSerializer.Serialize(r.Coverage)}";
        }),
        ("LE-P2 zero health amid padding remains a single change with its own evidence", () =>
        {
            var r = Run(Skills(health: true));
            return r.Rows.Count == 1 && r.Coverage[0].Compared == 1 && PathsOf(r, 0).SequenceEqual(["PlayerSkills.Health"])
                && Value(r, 0, "lost") == "Health=0" && Value(r, 0, "winning") == "Health=90"
                && Value(r, 0, "madeWithValue") == "Health=80"
                ? null : JsonSerializer.Serialize(r.Detail);
        }),
        ("LE-P3 an incomplete read beside padding still prevents a verdict", () =>
        {
            var fx = Skills(health: true);
            fx.AuthIncomplete.Add(("Base.esp", "Skyrim.esm", SkillsId));
            var r = Run(fx);
            return r.Rows.Count == 0 && r.Coverage[0].Judged == 0 && r.Coverage[0].Unjudgeable?.GetValueOrDefault(LostEditRule.Incomplete) == 1
                ? null : JsonSerializer.Serialize(r.Coverage);
        }),
        ("LE0 both lost-edit checks count candidates before excluding the winner’s masters", () =>
        {
            foreach (bool cells in new[] { false, true })
            {
                var fx = Moved("Patch.esp", "Base.esp");
                if (cells) fx.Recs[0] = fx.Recs[0] with { Type = "Cell" };
                var c = Run(fx, cells).Coverage.Single();
                if (c.CandidateVersions != 2 || c.Judged != 0 || c.Compared != 0 || c.SetAside?.Values.Sum() != 2)
                    return "excluded versions did not reconcile";
            }
            return null;
        }),
        ("LE1 a winner made with the plugin whose change it overrides gives 0 rows, counted as made with it", () =>
            Expect(Run(Moved("Patch.esp", "Base.esp")), [], [(RecordClashRule.MadeWith, 1), (RecordClashRule.NotSelected, 1)])),
        ("LE2 made with, through another master: Hub.esp masters Patch.esp, which masters Base.esp, so 0 rows, counted as made with it", () =>
            Expect(Run(Moved("Hub.esp", "Base.esp")), [], [(RecordClashRule.MadeWith, 1), (RecordClashRule.NotSelected, 1)])),
        ("LE3 a winner of another mod not made with the plugin is exactly 1 row, its field", () =>
            Expect(Run(Moved("Other.esp", "Base.esp")), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)])),
        ("LE4 R5: a plugin that restates what it was made with has not changed the field (0 rows; the other version outside the selection)", () =>
            Expect(Run(Restated("Late.esp")), [], [(RecordClashRule.NotSelected, 2)])),
        ("LE5 R5: the same fixture IS a row under the instrument's previous provider (the plugin beneath it)", () =>
            Expect(Run(Restated("Late.esp"), instrument: true), [("Late.esp", "Other.esp", "Scale")], [(RecordClashRule.NotSelected, 2)])),
        ("LE6 a record stored compressed is no change in game: only the Scale changed is a row", () =>
            Expect(Run(OneRecord(R1, "PlacedObject", new[] { "SkyrimMajorRecordFlags=Compressed (Other.esp 0)", "Scale=2 (Other.esp 1)" },
                                 new[] { "SkyrimMajorRecordFlags=Compressed (Skyrim.esm 0)", "Scale=2 (Skyrim.esm 1)" })), [("Base.esp", "Other.esp", "Scale")], [(RecordClashRule.NotSelected, 1)])),
        ("LE7 numbers at four decimals and -0 equal to 0: a Scale written 1.34 for 1.3399999 is no change, a rotation equal in game is not lost", () =>
        {
            var r = Run(OneRecord(R1, "PlacedObject",
                new[] { "Scale=1.34 (Other.esp 1.2)", "Placement.Position=5,0,0 (Other.esp 1,0,0)", "Placement.Rotation=0,1,2 (Other.esp -0,1,2.00001)" },
                new[] { "Scale=1.34 (Skyrim.esm 1.3399999)", "Placement.Position=5,0,0 (Skyrim.esm 1,0,0)", "Placement.Rotation=0,1,2 (Skyrim.esm 0,1,1)" }));
            return Expect(r, [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)])
                   ?? (r.Rows[0].Necessary[0].PhysicalDetail == "its Placement field" && PathsOf(r, 0).SequenceEqual(new[] { "Placement.Position" })
                       ? null : "the row's paths are not exactly Placement.Position");
        }),
        ("LE8 a cell's grid flags outside the byte the game reads are no change: only the water height is a row", () =>
            Expect(Run(OneRecord("000D00:Skyrim.esm", "Cell", new[] { "Grid.Flags=256 (Other.esp 0)", "WaterHeight=10 (Other.esp 0)" },
                                 new[] { "Grid.Flags=256 (Skyrim.esm Quad1)", "WaterHeight=10 (Skyrim.esm 0)" }), cells: true),
                   [("Base.esp", "Other.esp", "WaterHeight")], [(RecordClashRule.NotSelected, 1)])),
        ("LE9 a list only reordered is no change where the game does not read its order, and not judged where it does", () =>
        {
            var fx = OneRecord("000802:Skyrim.esm", "Container", new[] { "Items: same 3 item(s), ORDER DIFFERS from Other.esp" }, new[] { "Items: same 3 item(s), ORDER DIFFERS from Skyrim.esm" });
            fx.Recs.Add(new Rec("000803:Skyrim.esm", "Npc", new[] { "Skyrim.esm", "Base.esp", "Other.esp" }, new() { ["Base.esp"] = new[] { "Packages: same 2 item(s), ORDER DIFFERS from Other.esp" } }));
            fx.Auth[("Base.esp", "Skyrim.esm", "000803:Skyrim.esm")] = new[] { "Packages: same 2 item(s), ORDER DIFFERS from Skyrim.esm" };
            return Expect(Run(fx), [], [(RecordClashRule.NotSelected, 2)], [(LostEditRule.OrderRead, 1)]);
        }),
        ("LE10 R6: a navmesh record is set aside, counted as the navmesh check's", () =>
            Expect(Run(OneRecord("000804:Skyrim.esm", "NavigationMesh", new[] { "Data.Vertices=1 (Other.esp 2)" }, new[] { "Data.Vertices=1 (Skyrim.esm 0)" })), [], [(LostEditRule.Navmesh, 2)])),
        ("LE11 the instrument keeps navmesh records, as the Python capture did", () =>
            Expect(Run(OneRecord("000804:Skyrim.esm", "NavigationMesh", new[] { "Data.Vertices=1 (Other.esp 2)" }, new[] { "Data.Vertices=1 (Skyrim.esm 0)" }), instrument: true),
                   [("Base.esp", "Other.esp", "Data")], [(RecordClashRule.NotSelected, 1)])),
        ("LE12 a form list is set aside for the registration and dialogue check (unit 4)", () =>
            Expect(Run(OneRecord("000805:Skyrim.esm", "FormList", new[] { "Items: 3 vs Other.esp 4 item(s)" }, new[] { "Items: 3 vs Skyrim.esm 2 item(s)" })), [], [(LostEditRule.Registration, 2)])),
        ("LE13 a pair with neither plugin in the selection is 0 rows, counted as outside the selection", () =>
        {
            // Mid.esp, selected, has the record too, so the record is read; Base.esp's change lost to Other.esp involves neither
            var fx = Moved("Other.esp", "Mid.esp");
            fx.Recs[0] = fx.Recs[0] with { Touchers = new[] { "Skyrim.esm", "Base.esp", "Mid.esp", "Other.esp" } };
            return Expect(Run(fx), [], [(RecordClashRule.NotSelected, 2)]);
        }),
        ("LE14 C5, the other direction: another mod's change lost to a selected plugin is 1 row", () =>
            Expect(Run(Moved("Other.esp", "Other.esp")), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.GameFileSide, 1)])),
        ("LE15 a delta line SkyWright cannot read is counted as not judged, and the rest of the version is still judged", () =>
        {
            var fx = Moved("Other.esp", "Base.esp");
            fx.Auth[("Base.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=1,2,3 (Skyrim.esm 0,0,0)", "Wiggle~ a line of no known shape" };
            return Expect(Run(fx), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)], [(LostEditRule.Unreadable, 1)]);
        }),
        ("LE16 a read houseCARL marks incomplete is not judged, never a clean result", () =>
        {
            var fx = Moved("Other.esp", "Base.esp");
            fx.Recs[0] = fx.Recs[0] with { Incomplete = new() { "Base.esp" } };
            return Expect(Run(fx), [], [(RecordClashRule.NotSelected, 1)], [(LostEditRule.Incomplete, 1)]);
        }),
        ("LE16b (B19) the selection's own read, marked incomplete only for a field the check leaves out (VersionControl, file bookkeeping), is judged as LE14's row; incomplete for a field it compares, it is not judged as LE16", () =>
        {
            var fx = Moved("Other.esp", "Base.esp");
            var vs = fx.Recs[0].VsWinner["Base.esp"];
            fx.Recs[0] = fx.Recs[0] with { Incomplete = new() { "Base.esp" }, VsWinner = new() { ["Base.esp"] = vs.Append("VersionControl: NOT COMPARED here (not compared: a test)").ToArray() } };
            var leftOut = Expect(Run(fx), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)]);
            if (leftOut is not null) return "left-out field: " + leftOut;
            fx.Recs[0] = fx.Recs[0] with { VsWinner = new() { ["Base.esp"] = vs.Append("Scale: NOT COMPARED here (not compared: a test)").ToArray() } };
            var compared = Expect(Run(fx), [], [(RecordClashRule.NotSelected, 1)], [(LostEditRule.Incomplete, 1)]);
            return compared is null ? null : "compared field: " + compared;
        }),
        ("LE16c (B19) a plugin the version was built on, its read incomplete only for a field the check leaves out, still settles agreement (1 row); incomplete for a field it compares, the version is not judged", () =>
        {
            // Patch.esp (selected) masters Base.esp: built on Skyrim.esm and Base.esp, both of which hold the winner's Scale
            const string id = "000811:Skyrim.esm";
            Fx Fixture(string baseLine)
            {
                var fx = new Fx { Order = Order("Patch.esp"), Recs = { new Rec(id, "PlacedObject", new[] { "Skyrim.esm", "Base.esp", "Patch.esp", "Other.esp" },
                    new() { ["Patch.esp"] = new[] { "Scale=2 (Other.esp 1)" }, ["Base.esp"] = new[] { baseLine } }) { Incomplete = new() { "Base.esp" } } } };
                fx.Auth[("Patch.esp", "Skyrim.esm", id)] = ["Scale=2 (Skyrim.esm 1)"];
                fx.Auth[("Patch.esp", "Base.esp", id)] = new[] { "Scale=2 (Base.esp 1)" };
                return fx;
            }
            var leftOut = Expect(Run(Fixture("VersionControl: NOT COMPARED here (not compared: a test)")), [("Patch.esp", "Other.esp", "Scale")], [(RecordClashRule.NotSelected, 2)]);
            if (leftOut is not null) return "left-out field: " + leftOut;
            var compared = Expect(Run(Fixture("Scale: NOT COMPARED here (not compared: a test)")), [], [(RecordClashRule.NotSelected, 2)], [(LostEditRule.Incomplete, 1)]);
            return compared is null ? null : "compared field: " + compared;
        }),
        ("LE16d (B19) the selection's change read (what it changed from what it was made with), incomplete only for a field the check leaves out, is LE3's row; incomplete for a field it compares, it is not judged", () =>
        {
            Fx Fixture(string extra)
            {
                var fx = Moved("Other.esp", "Base.esp");
                fx.Auth[("Base.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=1,2,3 (Skyrim.esm 0,0,0)", extra };
                fx.AuthIncomplete.Add(("Base.esp", "Skyrim.esm", R1));
                return fx;
            }
            var leftOut = Expect(Run(Fixture("VersionControl: NOT COMPARED here (not compared: a test)")), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)]);
            if (leftOut is not null) return "left-out field: " + leftOut;
            var compared = Expect(Run(Fixture("Scale: NOT COMPARED here (not compared: a test)")), [], [(RecordClashRule.NotSelected, 1)], [(LostEditRule.Incomplete, 1)]);
            return compared is null ? null : "compared field: " + compared;
        }),
        ("LE16e (B19) the winner's own change read, incomplete only for a field the check leaves out, still says the winner changed the field itself; incomplete for a field it compares, it says unknown", () =>
        {
            string? Changed(string extra)
            {
                var fx = Moved("Other.esp", "Base.esp");
                fx.Auth[("Other.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=4,5,6 (Skyrim.esm 0,0,0)", extra };
                fx.AuthIncomplete.Add(("Other.esp", "Skyrim.esm", R1));
                var r = Run(fx);
                return r.Rows.Count == 1 ? Value(r, 0, "winnerChangedIt") : $"{r.Rows.Count} rows";
            }
            var leftOut = Changed("VersionControl: NOT COMPARED here (not compared: a test)");
            var compared = Changed("Scale: NOT COMPARED here (not compared: a test)");
            return leftOut == "yes" && compared == "unknown" ? null : $"the winner changed it: left-out field '{leftOut}' (want yes), compared field '{compared}' (want unknown)";
        }),
        ("LE16f (B21) the coverage line carries how many fields were compared: LE3's version 1; a version whose change is only file bookkeeping is judged and compares 0", () =>
        {
            var one = Run(Moved("Other.esp", "Base.esp")).Coverage[0];
            var fx = Moved("Other.esp", "Base.esp");
            fx.Recs[0] = fx.Recs[0] with { VsWinner = new() { ["Base.esp"] = new[] { "VersionControl=5 (Other.esp 6)" } } };
            fx.Auth[("Base.esp", "Skyrim.esm", R1)] = new[] { "VersionControl=5 (Skyrim.esm 1)" };
            var none = Run(fx).Coverage[0];
            return one.Compared == 1 && none.Judged == 1 && none.Compared == 0 ? null : $"compared {one.Compared} (want 1); bookkeeping only: judged {none.Judged} (want 1), compared {none.Compared} (want 0)";
        }),
        ("LE17 two plugins of one mod are 0 rows, counted as one mod's own business", () =>
            Expect(Run(Moved("Base - Extra.esp", "Base.esp")), [], [(RecordClashRule.SameModEdit, 1), (RecordClashRule.NotSelected, 1)])),
        ("LE18 a game file's version lost to a mod is 0 rows, counted as the game's own file", () =>
        {
            var fx = new Fx { Order = Order("Other.esp"), Recs = { new Rec(R1, "PlacedObject", new[] { "Skyrim.esm", "Update.esm", "Other.esp" }, new() { ["Update.esm"] = new[] { "Scale=2 (Other.esp 1)" } }) } };
            fx.Auth[("Update.esm", "Skyrim.esm", R1)] = new[] { "Scale=2 (Skyrim.esm 1)" };
            return Expect(Run(fx), [], [(RecordClashRule.GameFileSide, 2)]);
        }),
        ("LE19 a plugin that defines the record authored every field it holds: its value lost is a row with nothing it was made with", () =>
        {
            var fx = new Fx { Order = Order("Base.esp"), Recs = { new Rec("000900:Base.esp", "PlacedObject", new[] { "Base.esp", "Other.esp" }, new() { ["Base.esp"] = new[] { "Scale=2 (Other.esp 1)" } }) } };
            var r = Run(fx);
            return Expect(r, [("Base.esp", "Other.esp", "Scale")], None)
                   ?? (Value(r, 0, "madeWithValue") is null && Value(r, 0, "lost") == "2" && Value(r, 0, "winning") == "1" ? null : "the row's values are not lost 2, winning 1, made with nothing");
        }),
        ("LE20 a field the plugin removed from what it was made with, restored by the winner, is a row", () =>
            Expect(Run(OneRecord(R1, "PlacedObject", new[] { "LocationReference: ABSENT here (Other.esp has 00085A:Skyrim.esm)" },
                                 new[] { "LocationReference: ABSENT here (Skyrim.esm has 00085A:Skyrim.esm)" })), [("Base.esp", "Other.esp", "LocationReference")], [(RecordClashRule.NotSelected, 1)])),
        ("LE21 a plugin whose masters' header could not be read is not judged", () =>
        {
            var fx = Moved("Other.esp", "Base.esp");
            fx.Order = fx.Order.Select(p => p.Name == "Base.esp" ? p with { Masters = null } : p).ToList();
            return Expect(Run(fx), [], [(RecordClashRule.NotSelected, 1)], [(LostEditRule.MastersUnread, 1)]);
        }),
        ("LE22 the row says it in a modder's words: the plugins and their mods, what wins and that the winner was not made with the loser, one sentence", () =>
        {
            var fx = Moved("Other.esp", "Base.esp");
            var carried = Run(fx);
            fx.Auth[("Other.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=4,5,6 (Skyrim.esm 0,0,0)" };
            var own = Run(fx);
            if (carried.Rows.Count != 1 || own.Rows.Count != 1) return $"{carried.Rows.Count} and {own.Rows.Count} rows";
            string[] banned = { "provider", "delta", "FormKey", "override depth", "versus", "toucher", "loser", "selection", "instrument" };
            foreach (var s in new[] { carried.Rows[0].Summary, own.Rows[0].Summary })
            {
                if (banned.FirstOrDefault(b => s.Contains(b, StringComparison.OrdinalIgnoreCase)) is { } bad) return $"'{bad}' in: {s}";
                if (!s.Contains("Base.esp (mod Base Mod)") || !s.Contains("Other.esp (mod Other Mod) wins") || !s.Contains("not made with Base.esp")) return "the plugins, their mods, the winner or 'not made with' are not named: " + s;
                if (!OneSentence(s)) return "not one sentence: " + s;
            }
            if (!carried.Rows[0].Summary.Contains("the value it was made with")) return "a winner carrying an older value is not said: " + carried.Rows[0].Summary;
            return own.Rows[0].Summary.Contains("a change of its own") ? null : "a winner's own change is not said: " + own.Rows[0].Summary;
        }),
        ("LE23 what the row names: the record, and one row per field and losing plugin, each its own identity", () =>
        {
            var fx = Moved("Other.esp", "Base.esp", "Mid.esp");
            fx.Recs[0] = fx.Recs[0] with { Touchers = new[] { "Skyrim.esm", "Base.esp", "Mid.esp", "Other.esp" },
                VsWinner = new() { ["Base.esp"] = new[] { "Placement.Position=1,2,3 (Other.esp 4,5,6)", "Scale=2 (Other.esp 1)" }, ["Mid.esp"] = new[] { "Placement.Position=7,8,9 (Other.esp 4,5,6)" } } };
            fx.Auth[("Base.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=1,2,3 (Skyrim.esm 0,0,0)", "Scale=2 (Skyrim.esm 1)" };
            fx.Auth[("Mid.esp", "Skyrim.esm", R1)] = new[] { "Placement.Position=7,8,9 (Skyrim.esm 0,0,0)" };
            var r = Run(fx);
            if (r.Rows.Count != 3) return $"{r.Rows.Count} rows, not 3";
            if (r.Rows.Any(c => c.Necessary.Count != 1 || c.Necessary[0].FormKey != R1)) return "a row does not name exactly the record " + R1;
            var ids = r.Rows.Select(c => ConflictIo.RowIdentity(c.Kind, c.Necessary[0].FormKey, c.Alternative?[0].FormKey, c.A)).ToList();
            return ids.Distinct().Count() == 3 ? null : "two rows share an identity: " + string.Join(" | ", ids);
        }),
        ("LE24 a rotation written a full turn apart is no change in game (the scope's anglesRadians); the instrument, as the Python capture, compares it as numbers", () =>
        {
            Fx Turned() => OneRecord(R1, "PlacedObject", new[] { "Placement.Rotation=0,5.2217526,0 (Other.esp 0,1,0)", "Placement.Position=5,0,0 (Other.esp 1,0,0)" },
                new[] { "Placement.Rotation=0,5.2217526,0 (Skyrim.esm 0,-1.0614327,0)", "Placement.Position=5,0,0 (Skyrim.esm 1,0,0)" });
            var shipped = Run(Turned());
            var instrument = Run(Turned(), instrument: true);
            IReadOnlyList<string> Paths(CheckResult r) => r.Detail is { Count: 1 } ? PathsOf(r, 0) : Array.Empty<string>();
            return Expect(shipped, [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)])
                   ?? (Paths(shipped).SequenceEqual(new[] { "Placement.Position" }) && Paths(instrument).SequenceEqual(new[] { "Placement.Rotation", "Placement.Position" })
                       ? null : $"paths {string.Join(",", Paths(shipped))} and under the instrument {string.Join(",", Paths(instrument))}, not Placement.Position and Placement.Rotation,Placement.Position");
        }),
        ("LE26 review U2-F2: two positions 0.157 units apart (the lab's row 119) are one position in game: no row; the instrument, as the Python capture, keeps it", () =>
        {
            Fx Nudged() => OneRecord(R1, "PlacedObject", new[] { "Placement.Position=-80589.77,5339.966,-4773.748 (Other.esp -80589.77,5339.966,-4773.591)" },
                new[] { "Placement.Position=-80589.77,5339.966,-4773.748 (Skyrim.esm -80589.77,5339.966,-4765.8276)" });
            return Expect(Run(Nudged()), [], [(RecordClashRule.NotSelected, 1)])
                   ?? Expect(Run(Nudged(), instrument: true), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)]);
        }),
        ("LE27 review U2-F2: a position lost by 0.72 units (the lab's row 62, the nearest real one) is still a row", () =>
            Expect(Run(OneRecord(R1, "PlacedObject", new[] { "Placement.Position=23873.617,-45234.43,-28.741133 (Other.esp 23873.617,-45234.43,-29.464401)" },
                new[] { "Placement.Position=23873.617,-45234.43,-28.741133 (Skyrim.esm 23873.617,-45234.43,-29.464401)" })), [("Base.esp", "Other.esp", "Placement")], [(RecordClashRule.NotSelected, 1)])),
        ("LE28 review U2-F2: a cell's occlusion data and height map (the lab's rows 420 and 421) are derived data, counted and never a row; the instrument keeps them", () =>
        {
            Fx Cell() => OneRecord("000D00:Skyrim.esm", "Cell",
                new[] { "OcclusionData=0300AB (Other.esp 0300CD)", "MaxHeightData.HeightMap: 1024 vs Other.esp 1024 item(s)", "WaterHeight=10 (Other.esp 0)" },
                new[] { "OcclusionData=0300AB (Skyrim.esm 0300CD)", "MaxHeightData.HeightMap: 1024 vs Skyrim.esm 1024 item(s)", "WaterHeight=10 (Skyrim.esm 0)" });
            return Expect(Run(Cell(), cells: true), [("Base.esp", "Other.esp", "WaterHeight")], [(RecordClashRule.NotSelected, 1), (LostEditRule.Derived, 2)])
                   ?? Expect(Run(Cell(), cells: true, instrument: true),
                       [("Base.esp", "Other.esp", "OcclusionData"), ("Base.esp", "Other.esp", "MaxHeightData"), ("Base.esp", "Other.esp", "WaterHeight")], [(RecordClashRule.NotSelected, 1)]);
        }),
        ("LE29 a partial CELL above the full winner contributes no lost edits; a full-copy control still does", () =>
        {
            var fx = OneRecord(R1, "Cell", new[] { "WaterHeight=0 (Other.esp 123)" }, new[] { "WaterHeight=0 (Skyrim.esm 1)" });
            fx.Recs[0] = fx.Recs[0] with { Touchers = new[] { "Skyrim.esm", "Other.esp", "Base.esp" }, Winner = "Other.esp", Partials = new() { "Base.esp" } };
            var partial = Run(fx, cells: true);
            if (partial.Rows.Count != 0) return $"partial copy reported {partial.Rows.Count} lost-edit rows";
            if (!partial.Coverage.Any(c => c.SetAside?.GetValueOrDefault("a partial-form copy with no fields to compare") == 1))
                return "partial copy was not counted as set aside";
            fx.Recs[0] = fx.Recs[0] with { Partials = null };
            var full = Run(fx, cells: true);
            return full.Rows.Count == 1 ? null : $"full-copy control reported {full.Rows.Count} rows, not 1";
        }),
        ("LE30 C1797 Lux matches USSEP, which it does not master. COTN carries Skyrim's height but undoes Lux's change", () =>
        {
            var result = Run(Hut(false), cells: true);
            var row = result.Rows.SingleOrDefault();
            var detail = DetailOf(result, 0);
            return row?.A == "Lux.esp" && row.Field == "WaterHeight" && row.Necessary[0].Values?["lost"] == "-2.1474836E+09" &&
                   detail.GetProperty("winnerChangedIt").GetString() == "no"
                ? null : "Lux owns the height, COTN carries it from Skyrim";
        }),
        ("LE31 C1797 reversed. COTN matches Skyrim even though its nearer master USSEP differs", () =>
        {
            var result = Run(Hut(true), cells: true);
            return result.Rows.Count == 0 && result.Coverage[0].Unjudgeable?.Count is null or 0
                ? null : "the match against Skyrim settles ownership";
        }),
        ("LE32 different from both masters owns the field even when they disagree", () =>
        {
            var result = Run(Hut(true, "17"), cells: true);
            return result.Rows.SingleOrDefault()?.A == "COTN - Morthal.esp" ? null : "expected the new height";
        }),
        ("LE33 a missing comparison leaves ownership open unless another master matches", () =>
        {
            foreach (string value in new[] { "17", "0" })
            {
                var fx = Hut(true, value);
                fx.AuthIncomplete.Add(("COTN - Morthal.esp", "USSEP.esp", HutId));
                var result = Run(fx, cells: true);
                if (result.Rows.Count != 0 || (result.Coverage[0].Unjudgeable?.GetValueOrDefault(LostEditRule.Incomplete) ?? 0) != (value == "17" ? 1 : 0))
                    return $"incomplete nearer master, value {value}";
            }
            return null;
        }),
        ("LE25 review U2-F1: the setup without the selected mods gives 0 rows and says what it looked at, the selection's plugin and mod folder, neither loaded", () =>
        {
            var r = Run(Without(), sel: BaseSelected);
            if (r.Rows.Count != 0) return $"{r.Rows.Count} rows";
            var looked = r.Coverage.FirstOrDefault(c => c.Population == RecordChecks.SelectionLooked);
            if (looked is null) return $"no '{RecordChecks.SelectionLooked}' line; coverage: {string.Join(" | ", r.Coverage.Select(c => $"{c.Population} judged {c.Judged}"))}";
            var sa = looked.SetAside ?? new Dictionary<string, long>();
            return looked.Judged == 2 && sa.Count == 2 && sa.GetValueOrDefault(RecordChecks.PluginNotLoaded) == 1 && sa.GetValueOrDefault(RecordChecks.ModNoPlugin) == 1
                ? null : $"judged {looked.Judged}, no row: {Show(sa)}; not judged 2 with the plugin 1 and the mod folder 1";
        }),
        ("LE-SF4 X carries Skyrim and WaterMod's Scale even though Lux differs", () =>
        {
            var r = Run(BuiltOnExample(partialLux: false));
            var un = r.Coverage[0].Unjudgeable ?? new Dictionary<string, long>();
            return r.Rows.Count == 0 && un.Count == 0
                ? null : $"want 0 rows and no unknowns, got {r.Rows.Count} rows, not judged: {Show(un)}";
        }),
        ("LE-SF5 a partial-form copy is not a plugin X was built on (MadeFrom.FullCopies, the parent rule's predicate): with Lux's copy partial, X is measured against WaterMod alone and changed nothing", () =>
        {
            var r = Run(BuiltOnExample(partialLux: true));
            var un = r.Coverage[0].Unjudgeable ?? new Dictionary<string, long>();
            return r.Rows.Count == 0 && un.Count == 0 && r.Coverage[0].Judged == 1
                ? null : $"want 0 rows, 1 judged, nothing not judged for disagreement; got {r.Rows.Count} rows, judged {r.Coverage[0].Judged}, not judged: {Show(un)}";
        }),
        ("FW1 a change lost under a selected mod's value is found when a third plugin only copies that value: credited to the mod that made it, the copier in the details", () =>
            new[] { "Static", "Cell" }.Select(type => OnlyRow(Run(Forwarded([], ["Light.esp"], type: type, selected: ["Light.esp"]), cells: type == "Cell"), "Inn.esp", "Light.esp", "Forward.esp")).FirstOrDefault(e => e is not null)),
        ("FW2 the same with the losing mod selected names the mod that made the winning value, not the copier", () =>
            OnlyRow(Run(Forwarded([], ["Light.esp"], selected: ["Inn.esp"])), "Inn.esp", "Light.esp", "Forward.esp")),
        ("FW3 a selected plugin that only copies the winning value is not blamed for it", () =>
            NoRow(Run(Forwarded([], ["Light.esp"], selected: ["Forward.esp"])), LostEditRule.SourceAside)),
        ("FW4 a winning plugin with a value of its own stays the winner", () =>
            OnlyRow(Run(Forwarded([], ["Light.esp"], "4", selected: ["Inn.esp"])), "Inn.esp", "Forward.esp", "Forward.esp")),
        ("FW5 a value whose maker was made with the losing mod is no row, whoever copies it", () =>
            NoRow(Run(Forwarded(["Inn.esp"], ["Light.esp"], selected: ["Inn.esp"])), RecordClashRule.MadeWith)),
        ("FW6 an unchanged copy made with both mods does not hide the lost edit", () =>
            OnlyRow(Run(Forwarded([], ["Inn.esp", "Light.esp"], selected: ["Light.esp"])), "Inn.esp", "Light.esp", "Forward.esp")),
        ("FW7 a patch made with both mods that edits the record itself chose the value it carries: no row", () =>
            NoRow(Run(Forwarded([], ["Inn.esp", "Light.esp"], "3/b", selected: ["Light.esp"])), RecordClashRule.MadeWith)),
        ("FW8 a plugin that edits another field of the record does not hide whose value it carries", () =>
            OnlyRow(Run(Forwarded([], ["Light.esp"], "3/b", selected: ["Light.esp"])), "Inn.esp", "Light.esp", "Forward.esp")),
        ("FW9 a comparison on the way that could not be read is not judged, never a clean result", () =>
        {
            var fx = Forwarded([], ["Light.esp"], selected: ["Light.esp"]);
            fx.AuthIncomplete.Add(("Forward.esp", "Light.esp", "000830:Skyrim.esm"));
            var r = Run(fx);
            return r.Rows.Count == 0 && r.Coverage[0].Unjudgeable?.ContainsKey(LostEditRule.Incomplete) == true ? null : $"{r.Rows.Count} rows, not judged: {Show(r.Coverage[0].Unjudgeable)}";
        }),
        ("FW10 how a loose item came to rest is counted and never a row; a placed NPC's pose is a row", () =>
        {
            static Fx Posed(string type)
            {
                var fx = Moved("Other.esp", "Base.esp");
                fx.Recs[0] = new Rec(R1, type, ["Skyrim.esm", "Base.esp", "Other.esp"], new() { ["Base.esp"] = ["RagdollData=00AA (Other.esp 00BB)"] });
                fx.Auth[("Base.esp", "Skyrim.esm", R1)] = ["RagdollData=00AA (Skyrim.esm 00CC)"];
                return fx;
            }
            int item = Run(Posed("PlacedObject")).Rows.Count, body = Run(Posed("PlacedNpc")).Rows.Count;
            return item == 0 && body == 1 ? null : $"object {item} rows, NPC {body}";
        }),
    };

    // Original WRW baseline, with plugin names shortened. Health is the mixed-edit control.
    /// <summary>A record of Skyrim.esm with each plugin's value of Scale (and, after a "/", of Base), every comparison
    /// written out. Inn.esp changes it, Light.esp (made without Inn) changes it again and Forward.esp wins; the masters of
    /// Light and Forward and the selection are the case's.</summary>
    static Fx Forwarded(string[] lightMasters, string[] forwardMasters, string forward = "3", string type = "Static", params string[] selected)
    {
        const string id = "000830:Skyrim.esm";
        string field = type == "Cell" ? "WaterHeight" : "Scale";
        var values = new Dictionary<string, string> { ["Skyrim.esm"] = "1", ["Inn.esp"] = "2", ["Light.esp"] = "3", ["Forward.esp"] = forward };
        string[] plugins = [.. values.Keys];
        string[] Diff(string a, string b)
        {
            string[] x = values[a].Split('/'), y = values[b].Split('/');
            var lines = new List<string>();
            if (x[0] != y[0]) lines.Add($"{field}={x[0]} ({b} {y[0]})");
            string own = x.ElementAtOrDefault(1) ?? "a", other = y.ElementAtOrDefault(1) ?? "a";
            if (own != other) lines.Add($"Name={own} ({b} {other})");
            return [.. lines];
        }
        var fx = new Fx
        {
            Order = [P("Skyrim.esm", null, false), P("Inn.esp", "Inn", selected.Contains("Inn.esp"), "Skyrim.esm"),
                     P("Light.esp", "Light", selected.Contains("Light.esp"), ["Skyrim.esm", .. lightMasters]),
                     P("Forward.esp", "Forward", selected.Contains("Forward.esp"), ["Skyrim.esm", .. forwardMasters])],
            Recs = { new Rec(id, type, plugins, plugins.ToDictionary(p => p, p => Diff(p, "Forward.esp"))) },
        };
        foreach (var a in plugins) foreach (var b in plugins.TakeWhile(p => p != a)) fx.Auth[(a, b, id)] = Diff(a, b);
        return fx;
    }

    static string? OnlyRow(CheckResult r, string loser, string source, string detailWinner)
    {
        if (r.Rows.Count != 1 || r.Rows[0].A != loser || r.Rows[0].B != source) return "rows: " + string.Join(" | ", r.Rows.Select(c => $"{c.A} under {c.B}")) + "; no row: " + Show(r.Coverage[0].SetAside);
        string? won = JsonSerializer.SerializeToElement(r.Detail![0]).GetProperty("winner").GetString();
        return won != detailWinner ? $"the details say {won} wins" : detailWinner != source && !r.Rows[0].Summary.Contains("carried by " + detailWinner) ? "the row does not say who carries it: " + r.Rows[0].Summary : null;
    }
    static string? NoRow(CheckResult r, string why) => r.Rows.Count == 0 && r.Coverage[0].SetAside?.ContainsKey(why) == true ? null
        : $"{r.Rows.Count} row(s), no row: {Show(r.Coverage[0].SetAside)}";

    const string SkillsId = "0E1F81:Skyrim.esm";
    static Fx Skills(bool health = false)
    {
        string[] Lines(string plugin, int unused, string bytes, int hp) =>
            [$"PlayerSkills.Unused=16743 ({plugin} {unused})", $"PlayerSkills.Unused2=A08700 ({plugin} {bytes})",
             .. health ? new[] { $"PlayerSkills.Health=0 ({plugin} {hp})" } : Array.Empty<string>()];
        return OneRecord(SkillsId, "Npc", Lines("Other.esp", 16748, "977147", 90), Lines("Skyrim.esm", 14, "7E5400", 80));
    }

    const string HutId = "0138CB:Skyrim.esm";
    static Fx Hut(bool reverse, string height = "0")
    {
        const string sk = "Skyrim.esm", patch = "USSEP.esp", lux = "Lux.esp", cotn = "COTN - Morthal.esp";
        var values = new Dictionary<string, string> { [sk] = "0", [patch] = "-2.1474836E+09", [lux] = "-2.1474836E+09", [cotn] = height };
        var plugins = new[] { sk, patch, reverse ? cotn : lux, reverse ? lux : cotn };
        string[] Diff(string a, string b) => values[a] == values[b] ? [] : [$"WaterHeight={values[a]} ({b} {values[b]})"];
        var fx = new Fx
        {
            Order = plugins.Select(p => P(p, p == sk ? null : p, p == plugins[2],
                p == sk ? [] : p == cotn ? [sk, patch] : [sk])).ToList(),
            Recs = { new Rec(HutId, "Cell", plugins, plugins.ToDictionary(p => p, p => Diff(p, plugins[^1]))) }
        };
        foreach (var a in plugins)
            foreach (var b in plugins.TakeWhile(p => p != a)) fx.Auth[(a, b, HutId)] = Diff(a, b);
        return fx;
    }

    /// <summary>The final review's SF4 example on a placed object's Scale: Skyrim.esm 1, Lux.esp 2, WaterMod.esp 1 (unchanged),
    /// X.esp (masters Lux and WaterMod) 1, Z.esp (masters Lux only) 2 and wins; X is the selection. With
    /// <paramref name="partialLux"/> Lux's copy is a partial form.</summary>
    static Fx BuiltOnExample(bool partialLux)
    {
        const string id = "000820:Skyrim.esm";
        var fx = new Fx
        {
            Order = new()
            {
                P("Skyrim.esm", null, false), P("Lux.esp", "Lux", false, "Skyrim.esm"), P("WaterMod.esp", "WaterMod", false, "Skyrim.esm"),
                P("X.esp", "X", true, "Skyrim.esm", "Lux.esp", "WaterMod.esp"), P("Z.esp", "Z", false, "Skyrim.esm", "Lux.esp"),
            },
            Recs = { new Rec(id, "PlacedObject", new[] { "Skyrim.esm", "Lux.esp", "WaterMod.esp", "X.esp", "Z.esp" },
                             new() { ["Skyrim.esm"] = new[] { "Scale=1 (Z.esp 2)" }, ["WaterMod.esp"] = new[] { "Scale=1 (Z.esp 2)" }, ["X.esp"] = new[] { "Scale=1 (Z.esp 2)" } },
                             Partials: partialLux ? new HashSet<string> { "Lux.esp" } : null) },
        };
        fx.Auth[("X.esp", "Lux.esp", id)] = ["Scale=1 (Lux.esp 2)"];
        fx.Auth[("X.esp", "WaterMod.esp", id)] = Array.Empty<string>();
        return fx;
    }

    /// <summary>LE3's emit, for runcontrol's self-test: one row between two mods.</summary>
    public static CheckResult CrossModEmit() => Run(Moved("Other.esp", "Base.esp"));

    /// <summary>LE25's emit, for runcontrol's self-test: the setup without the selected mods.</summary>
    public static CheckResult WithoutSelectionEmit() => Run(Without(), sel: BaseSelected);
}
