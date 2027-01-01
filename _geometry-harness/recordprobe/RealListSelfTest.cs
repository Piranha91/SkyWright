using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.Patch;

/// <summary>recordprobe --self-test: form lists in plugins written to disk and read by houseCARL's own record tool, so the
/// shape of a list's answer (its count in a note, its items in values) is the reader's and never this test's. Base.esp's list
/// holds one copy of an item, Inn.esp's two, and the ticked Light.esp's one again.</summary>
static class RealListSelfTest
{
    const string ListId = "000823:Base.esp";
    static readonly ModKey Base = ModKey.FromNameAndExtension("Base.esp");
    static readonly FormKey Item = new(Base, 0x821), Own = new(Base, 0x822);

    /// <summary>Writes the order, opens the reader over it, and hands <paramref name="body"/> the check's context.</summary>
    static string? With(FormKey[] light, bool forward, Func<RecordContext, string?> body)
    {
        if (RulebookCheck.Require("recordprobe --self-test", "no record can be read") is { } none) return none;
        string root = Path.Combine(Path.GetTempPath(), "recordprobe-lists-" + Guid.NewGuid().ToString("N"));
        try
        {
            string data = Dir(root, "game", "Data"), mods = Dir(root, "mods"), view = Dir(root, "profile");
            var copies = new List<(string Name, FormKey[] Items, string[] Masters)>
                { ("Base", [Item], []), ("Inn", [Item, Item], ["Base.esp"]), ("Light", light, ["Base.esp"]) };
            if (forward) copies.Add(("Forward", light, ["Base.esp", "Light.esp"]));
            foreach (var (name, items, masters) in copies)
            {
                var mod = new SkyrimMod(new ModKey(name, ModType.Plugin), SkyrimRelease.SkyrimSE);
                foreach (var m in masters) mod.ModHeader.MasterReferences.Add(new MasterReference { Master = ModKey.FromNameAndExtension(m) });
                if (name == "Base") foreach (var k in new[] { Item, Own }) mod.Statics.Add(new Static(k, SkyrimRelease.SkyrimSE) { EditorID = "Item" + k.ID });
                var list = new FormList(new FormKey(Base, 0x823), SkyrimRelease.SkyrimSE) { EditorID = "Registry" };
                foreach (var k in items) list.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(k));
                mod.FormLists.Add(list);
                mod.WriteToBinary(Path.Combine(Dir(mods, name), name + ".esp"),
                    new Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryWriteParameters { MastersListContent = Mutagen.Bethesda.Plugins.Binary.Parameters.MastersListContentOption.NoCheck });
            }
            File.WriteAllLines(Path.Combine(view, "loadorder.txt"), copies.Select(c => c.Name + ".esp"));
            File.WriteAllLines(Path.Combine(view, "plugins.txt"), copies.Select(c => "*" + c.Name + ".esp"));
            File.WriteAllLines(Path.Combine(view, "modlist.txt"), copies.AsEnumerable().Reverse().Select(c => "+" + c.Name));
            var order = copies.Select(c => new OrderPlugin(c.Name + ".esp", RecordClashRule.ModOf(Path.Combine(mods, c.Name, c.Name + ".esp"), mods),
                RecordChecks.IsGameFile(c.Name + ".esp"), c.Name == "Light", c.Masters)).ToList();
            using var svc = HousecarlCalls.Open(data, mods, view, Path.Combine(root, "store"), CorpusRulebook.CorpusPath);
            return body(new RecordContext((tool, a) => HousecarlCalls.Invoke(svc, tool, a), order));
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    static string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine(parts)).FullName;

    /// <summary>The item Inn.esp added is one row that says one copy is left, against the plugin whose list wins.</summary>
    static string? OneCopyLeft(FormKey[] light, bool forward) => With(light, forward, ctx =>
    {
        var r = RegistrationCheck.Run(ctx);
        if (r.Rows.Count != 1)
            return $"{r.Rows.Count} rows; not judged: {string.Join(", ", (r.Coverage[0].Unjudgeable ?? new Dictionary<string, long>()).Select(x => $"{x.Key} {x.Value}"))}";
        var row = r.Rows[0];
        bool sides = row.A == "Inn.esp" && row.B == "Light.esp" && (!forward || row.Summary.Contains("Forward.esp"));
        return sides && row.Summary.Contains("2 copies") && row.Summary.Contains("the list holds 1 copy in game") && row.Necessary[0].Values!["winner"] == $"{Item} (1 copy)"
            ? null : $"{row.A} against {row.B}: {row.Summary}";
    });

    static JsonElement ListIn(RecordContext ctx, string plugin) => LostEditCheck.Ask(ctx, new()
    {
        ["formids"] = new[] { ListId }, ["source"] = plugin,
        ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Items" }, ["depth"] = 2 },
    }, "a form list").GetProperty("records")[0];

    static List<string>? Read(JsonElement rec) => LostEditCheck.ItemsOf(rec, ["Items"])?["Items"];
    static List<string>? Read(string rec) { using var d = JsonDocument.Parse(rec); return Read(d.RootElement); }

    public static readonly (string Name, Func<string?> Check)[] Cases =
    {
        ("RL1 real plugins, a list's item 1 > 2 > 1: one row, saying one copy is left", () => OneCopyLeft([Item], false)),
        ("RL2 the same where the winning list also adds an item of its own", () => OneCopyLeft([Item, Own], false)),
        ("RL3 real plugins, 1 > 2 > 1 with a later plugin carrying the list unchanged: one row, against the plugin it was made with", () => OneCopyLeft([Item, Own], true)),
        ("RL4 real plugins, a winning list with an item that names nothing: not judged, never a clean result", () => With([Item, FormKey.Null], false, ctx =>
        {
            var r = RegistrationCheck.Run(ctx);
            return r.Rows.Count == 0 && r.Coverage[0].Unjudgeable?.GetValueOrDefault(RegistrationCheck.ItemsUnread) == 1 ? null
                : $"{r.Rows.Count} rows; not judged {r.Coverage[0].Unjudgeable?.GetValueOrDefault(RegistrationCheck.ItemsUnread)}; the list reads {ListIn(ctx, "Light.esp").GetRawText()}";
        })),
        ("RL5 the reader's own answer is read in full, and refused with an item missing, unreadable, or no count", () => With([Item, Own], false, ctx =>
        {
            string raw = ListIn(ctx, "Inn.esp").GetRawText();
            if (Read(raw) is not { Count: 2 } whole || whole.Any(x => x != Item.ToString())) return "the whole list was not read: " + raw;
            var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw)!;
            var lines = fields["fields"].EnumerateArray().Select(x => JsonSerializer.Deserialize<Dictionary<string, string>>(x.GetRawText())!).ToList();
            string Edited(Action<List<Dictionary<string, string>>> edit)
            {
                var copy = lines.Select(x => new Dictionary<string, string>(x)).ToList(); edit(copy);
                return JsonSerializer.Serialize(new Dictionary<string, object> { ["formid"] = ListId, ["fields"] = copy });
            }
            if (Read(Edited(_ => { })) is not { Count: 2 }) return "the unedited answer was refused";
            foreach (var (what, edit) in new (string, Action<List<Dictionary<string, string>>>)[]
            {
                ("its last item missing", l => l.RemoveAt(2)),
                ("its first item missing", l => l.RemoveAt(1)),
                ("an unreadable item", l => { l[1].Remove("value"); l[1]["note"] = "(unreadable: a fault)"; }),
                ("no count line", l => l.RemoveAt(0)),
                ("an unreadable list", l => { l.RemoveRange(1, 2); l[0]["note"] = "(unreadable: a fault)"; }),
                ("a list not compared", l => { l.RemoveRange(1, 2); l[0]["note"] = "(not compared: too long)"; }),
            })
                if (Read(Edited(edit)) is { } got) return $"{what} read as {got.Count} item(s)";
            return null;
        })),
    };
}
