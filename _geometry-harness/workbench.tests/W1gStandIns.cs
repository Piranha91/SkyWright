using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace WorkbenchTests;

/// <summary>W1g (RW1f-1; Codex Q23 and Q24): made-up bundles, said to be stand-ins, read through the app's real reader
/// (<see cref="Workbench.BundleConflicts.Read"/>). Each starts from the real verified scan <c>fixtures/other-mods/w1d-scan.zip</c>
/// (S ticked: S.esp and Dup.esp; T: Third.esp; V1, V2: C.esp, D.esp; A.esp and B.esp in both load orders) and changes only
/// what it names: the switch-on check's receipts on both arms set to completed and accepted with one emit each (written
/// here, in the probe's conflict-file format, as the cut-down Sewers emit <c>fixtures/clash-merge</c> has it), the object
/// overlap emits' rows where a case needs other rows, and the names read for the new objects. Because those files changed
/// after the scan was verified, the bundle's verdict (<c>verify.json</c>) is brought up to date by hand: each changed or
/// added emit's entry in <c>receiptOutputs</c> carries the file's new hash, so the reader's own re-hash before reading
/// passes. runcontrol's verify-bundle would refuse the bundle (its ledger, manifest and receipts' hashes are the scan's), so
/// this is a stand-in, never a scan: the rows are made up; how they are read, stamped, listed, folded and counted is the
/// app's.</summary>
internal static class W1gStandIns
{
    internal const string Overlap = "geometry.object-overlap", Switch = "state.conditional-geometry";
    internal const string SleepingGiant = "0133C6:Skyrim.esm", Breezehome = "0165A8:Skyrim.esm", Dragonsreach = "0165A3:Skyrim.esm";
    /// <summary>The switch-on rows' kind: a switch of S.esp's (an enable parent) flips; the switch is named only in the kind,
    /// which is not a party of the row (ScanScope.Parties).</summary>
    internal const string Kind = "STATE-CONTACT@000900:S.esp@Unknown";

    /// <summary>One made-up row of a conflict file: <paramref name="a"/> and <paramref name="b"/> the check's two sides, the
    /// placed object <paramref name="refKey"/> (the necessary record) and the other <paramref name="other"/>.</summary>
    internal sealed record Row(string Kind, string A, string B, string RefKey, string Other, string Place);

    /// <summary>Extract w1d-scan into <paramref name="dir"/> and make it the stand-in <paramref name="name"/>.</summary>
    internal static void Make(string name, string dir)
    {
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "other-mods", "w1d-scan.zip"), dir);
        switch (name)
        {
            case "merged": Merged(dir); break;
            case "q23-standalone": Q23Standalone(dir); break;
            case "q23-mixed": Q23Mixed(dir); break;
            case "wc7-lab": Wc7Lab(dir); break;
            case "q26-reversed": Q26Reversed(dir); break;
            case "q26-hosts": Q26Hosts(dir); break;
            case "q26-unplaced": Q26Unplaced(dir); break;
            case "q26-folded": Q26Folded(dir); break;
            case "k1-two-outside": K1TwoOutside(dir); break;
            default: throw new ArgumentException($"no stand-in '{name}'");
        }
    }

    /// <summary>RW1f-1's cases on the real w1d overlap rows (C.esp x D.esp in Breezehome; S.esp x Dup.esp, S.esp x Third.esp,
    /// and in both load orders Dup.esp x Third.esp and A.esp x B.esp, in the Sleeping Giant Inn), with switch-on rows, all new
    /// with S (the baseline arm's switch-on emit holds none):
    /// <list type="bullet">
    /// <item>held: S.esp's 000801 with Third.esp's 000800 (the same pair and cell as S.esp x Third.esp), and C.esp's 000800 with
    /// D.esp's 000800 (the pair of C.esp x D.esp, a host that can be marked intended);</item>
    /// <item>22 other issues in the Sleeping Giant Inn, S.esp's 000810 to 000825 each with Third.esp's 000800, past the fold at 20;</item>
    /// <item>2 in Dragonsreach, a place with only other issues: S.esp's 000830 and 000831 each with Third.esp's 000832;</item>
    /// <item>1 tied to no place: S.esp's 000840 with Third.esp's 000841, neither in the names read;</item>
    /// <item>1 of S's own in Breezehome: S.esp's 000850 with S.esp's 000851 (listed only under "Everything", never counted).</item>
    /// </list></summary>
    static void Merged(string dir)
    {
        var rows = new List<Row>
        {
            new(Kind, "S.esp", "Third.esp", "000801:S.esp", "000800:Third.esp", "RiverwoodSleepingGiantInn (int)"),
            new(Kind, "C.esp", "D.esp", "000800:C.esp", "000800:D.esp", "WhiterunBreezehome (int)"),
        };
        var refs = new List<(string Ref, string Plugin, string Cell)>();
        foreach (var i in Enumerable.Range(0x10, 22))
        {
            var k = $"0008{i:X2}:S.esp";
            rows.Add(new(Kind, "S.esp", "Third.esp", k, "000800:Third.esp", "RiverwoodSleepingGiantInn (int)"));
            refs.Add((k, "S.esp", SleepingGiant));
        }
        foreach (var k in new[] { "000830:S.esp", "000831:S.esp" })
        {
            rows.Add(new(Kind, "S.esp", "Third.esp", k, "000832:Third.esp", "WhiterunDragonsreach (int)"));
            refs.Add((k, "S.esp", Dragonsreach));
        }
        refs.Add(("000832:Third.esp", "Third.esp", Dragonsreach));
        rows.Add(new(Kind, "S.esp", "Third.esp", "000840:S.esp", "000841:Third.esp", "somewhere the names read did not reach"));
        rows.Add(new(Kind, "S.esp", "S.esp", "000850:S.esp", "000851:S.esp", "WhiterunBreezehome (int)"));
        refs.Add(("000850:S.esp", "S.esp", Breezehome));
        refs.Add(("000851:S.esp", "S.esp", Breezehome));
        AddNames(dir, refs);
        SwitchOn(dir, rows);
    }

    /// <summary>K1 (RW1i-2): the only clash is a switch-on row whose two sides are both outside S and its masters (Third.esp
    /// and C.esp) while its objects are S.esp's 000801 and Skyrim.esm's 012345 in the Sleeping Giant Inn: a line that names
    /// neither side; the object overlap check found nothing.</summary>
    static void K1TwoOutside(string dir)
    {
        AddNames(dir, new[] { ("012345:Skyrim.esm", "Skyrim.esm", SleepingGiant) });
        OverlapRows(dir, Array.Empty<Row>());
        SwitchOn(dir, new[] { new Row(Kind, "Third.esp", "C.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
    }

    /// <summary>Codex Q23 case 1: the only clash is a judged switch-on row new with S between two unticked mods' plugins
    /// (C.esp's 000800 with D.esp's 000800 in Breezehome); the object overlap check ran and found nothing on either arm.</summary>
    static void Q23Standalone(string dir)
    {
        OverlapRows(dir, Array.Empty<Row>());
        SwitchOn(dir, new[] { new Row(Kind, "C.esp", "D.esp", "000800:C.esp", "000800:D.esp", "WhiterunBreezehome (int)") });
    }

    /// <summary>Codex Q23 case 2: the object overlap check's only row is S's own, S.esp's 000801 with Skyrim.esm's 012345 in
    /// the Sleeping Giant Inn (every party S.esp or its master), new with S; the switch-on check's only row names the same two
    /// objects in the same cell and credits the vanilla object to Third.esp (an unticked mod's later change of its base), so
    /// it is a clash with the load order, new with S.</summary>
    static void Q23Mixed(string dir)
    {
        AddNames(dir, new[] { ("012345:Skyrim.esm", "Skyrim.esm", SleepingGiant) });
        OverlapRows(dir, new[] { new Row("OVERLAP", "Skyrim.esm", "S.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
        SwitchOn(dir, new[] { new Row(Kind, "S.esp", "Third.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
    }

    /// <summary>W1h (Codex Q26, the reverse direction): the object overlap check's only row is a clash with the load order
    /// (Third.esp's side against S.esp, S.esp's 000801 with Skyrim.esm's 012345 in the Sleeping Giant Inn); the switch-on
    /// check's only row names the same two objects in the same cell with only S.esp and its master, so it is S's own.</summary>
    static void Q26Reversed(string dir)
    {
        AddNames(dir, new[] { ("012345:Skyrim.esm", "Skyrim.esm", SleepingGiant) });
        OverlapRows(dir, new[] { new Row("OVERLAP", "Third.esp", "S.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
        SwitchOn(dir, new[] { new Row(Kind, "S.esp", "Skyrim.esm", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
    }

    /// <summary>W1h (Codex Q26, rule 3): three object overlap rows on the same two objects in the same cell (S.esp's 000801 with
    /// Skyrim.esm's 012345 in the Sleeping Giant Inn), told apart by made-up kinds so each is a row of its own: "OVERLAP", S's
    /// own (Skyrim.esm against S.esp), which ranks first; "OVERLAP~1" and "OVERLAP~2", each a clash (Third.esp against
    /// S.esp), ranked after it in that order. The switch-on check's only row names the same two objects and credits the
    /// vanilla object to Third.esp, a clash.</summary>
    static void Q26Hosts(string dir)
    {
        AddNames(dir, new[] { ("012345:Skyrim.esm", "Skyrim.esm", SleepingGiant) });
        OverlapRows(dir, new[]
        {
            new Row("OVERLAP", "Skyrim.esm", "S.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)"),
            new Row("OVERLAP~1", "Third.esp", "S.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)"),
            new Row("OVERLAP~2", "Third.esp", "S.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)"),
        });
        SwitchOn(dir, new[] { new Row(Kind, "S.esp", "Third.esp", "000801:S.esp", "012345:Skyrim.esm", "RiverwoodSleepingGiantInn (int)") });
    }

    /// <summary>W1h (Codex Q26, case 1 unplaced): the only clash is a judged switch-on row new with S between C.esp's 000870 and
    /// D.esp's 000871, neither in the names read, so it is tied to no place; the object overlap check found nothing.</summary>
    static void Q26Unplaced(string dir)
    {
        OverlapRows(dir, Array.Empty<Row>());
        SwitchOn(dir, new[] { new Row(Kind, "C.esp", "D.esp", "000870:C.esp", "000871:D.esp", "somewhere the names read did not reach") });
    }

    /// <summary>W1h (Codex Q26, case 1 folded): 21 judged switch-on rows new with S, each C.esp's 000880 to 000894 with D.esp's
    /// 000800, in Breezehome, a place with only other issues (the object overlap check found nothing), past the fold at 20.</summary>
    static void Q26Folded(string dir)
    {
        OverlapRows(dir, Array.Empty<Row>());
        var keys = Enumerable.Range(0x80, 21).Select(i => $"0008{i:X2}:C.esp").ToList();
        AddNames(dir, keys.Select(k => (k, "C.esp", Breezehome)));
        SwitchOn(dir, keys.Select(k => new Row(Kind, "C.esp", "D.esp", k, "000800:D.esp", "WhiterunBreezehome (int)")).ToList());
    }

    /// <summary>WC-7 (RW1f-4 (a), (c)): w1d-scan read as a lab bundle, on its candidate arm with no review arm in its plan (so
    /// not a manual run: rows found in both load orders stay among the rows read, BundleConflicts.Placed), with one switch-on
    /// row in both load orders naming Dup.esp (an unchecked plugin whose winning copy S provides) and Third.esp: Dup.esp's
    /// 000860 with Third.esp's 000861 in the Sleeping Giant Inn.</summary>
    static void Wc7Lab(string dir)
    {
        var plan = Path.Combine(dir, "plan.json");
        var node = JsonNode.Parse(File.ReadAllText(plan))!;
        node.AsObject().Remove("reviewArm");
        File.WriteAllText(plan, node.ToJsonString());
        AddNames(dir, new[] { ("000860:Dup.esp", "Dup.esp", SleepingGiant), ("000861:Third.esp", "Third.esp", SleepingGiant) });
        var both = new[] { new Row(Kind, "Dup.esp", "Third.esp", "000860:Dup.esp", "000861:Third.esp", "RiverwoodSleepingGiantInn (int)") };
        SwitchOn(dir, both, both);
    }

    static JsonObject Conflict(Row r) => new()
    {
        ["Kind"] = r.Kind, ["A"] = r.A, ["B"] = r.B,
        ["Summary"] = r.Kind.StartsWith("OVERLAP", StringComparison.Ordinal)
            ? $"Static from {r.B} / Static from {r.A}: crossing, containment unassessed, 2 triangle pairs in {r.Place} [mm] {r.RefKey} / {r.Other}"
            : $"Contact StateConditional under W1gSwitch ({r.A}): {r.RefKey} [Static FarmIntInnEnd03] leaves; under the winner it sits 12.0u inside something else in {r.Place}",
        ["Necessary"] = new JsonArray(new JsonObject { ["FormKey"] = r.RefKey, ["Role"] = "placed-ref", ["Label"] = r.Place, ["Physical"] = "Holds",
                                                      ["PhysicalDetail"] = "12.0u inside something in the state" }),
        ["Alternative"] = new JsonArray(new JsonObject { ["FormKey"] = r.Other, ["Role"] = "placed-ref" }),
    };

    /// <summary>The object overlap emits on both arms hold <paramref name="candidate"/> and nothing on the baseline arm.</summary>
    static void OverlapRows(string dir, IReadOnlyList<Row> candidate)
    {
        foreach (var (arm, rows) in new[] { ("candidate-01", candidate), ("baseline", (IReadOnlyList<Row>)Array.Empty<Row>()) })
        {
            var rel = $"evidence/sweep/inv-0001/overlapprobe/{arm}.json";
            var p = Path.Combine(dir, rel);
            var node = JsonNode.Parse(File.ReadAllText(p))!;
            node["Conflicts"] = new JsonArray(rows.Select(r => (JsonNode)Conflict(r)).ToArray());
            File.WriteAllText(p, node.ToJsonString());
            Seal(dir, rel);
        }
    }

    /// <summary>The switch-on check completed and accepted on both arms: the candidate arm's emit holds <paramref name="rows"/>,
    /// the baseline arm's <paramref name="baseline"/> (none unless given, so each row is new with S).</summary>
    static void SwitchOn(string dir, IReadOnlyList<Row> rows, IReadOnlyList<Row>? baseline = null)
    {
        var template = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "clash-merge", "switch-on-candidate-01.json")))!;
        foreach (var (arm, armRows) in new[] { ("candidate-01", rows), ("baseline", baseline ?? Array.Empty<Row>()) })
        {
            var emit = template.DeepClone();
            emit["Conflicts"] = new JsonArray(armRows.Select(r => (JsonNode)Conflict(r)).ToArray());
            var recorded = $"outputs/{Switch}/{arm}.json";
            var rel = "evidence/" + recorded;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, rel))!);
            File.WriteAllText(Path.Combine(dir, rel), emit.ToJsonString());
            var rp = Path.Combine(dir, "receipts", $"{Switch}__{arm}.json");
            var receipt = JsonNode.Parse(File.ReadAllText(rp))!;
            receipt["result"]!["execution"] = "completed";
            receipt["result"]!["findings"] = armRows.Count;
            receipt["result"]!["note"] = null;
            receipt["validation"]!["accepted"] = true;
            receipt["outputs"] = new JsonArray(new JsonObject { ["path"] = recorded, ["sha256"] = Sha(Path.Combine(dir, rel)), ["bytes"] = new FileInfo(Path.Combine(dir, rel)).Length });
            File.WriteAllText(rp, receipt.ToJsonString());
            Seal(dir, rel, $"{Switch}__{arm}", recorded, arm);
        }
    }

    /// <summary>The names read for the new objects: each placed in <c>Cell</c> by <c>Plugin</c>, on a vanilla base.</summary>
    static void AddNames(string dir, IEnumerable<(string Ref, string Plugin, string Cell)> refs)
    {
        var p = Path.Combine(dir, "enrichment", "names", "names.json");
        var node = JsonNode.Parse(File.ReadAllText(p))!;
        foreach (var (k, plugin, cell) in refs)
            node["refs"]![k] = new JsonObject { ["base"] = "05ED83:Skyrim.esm", ["carriedBy"] = new JsonArray(plugin), ["scale"] = 1.0, ["cells"] = new JsonObject { [plugin] = cell } };
        File.WriteAllText(p, node.ToJsonString());
    }

    static string Sha(string path) { using var fs = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant(); }

    /// <summary>The verdict brought up to date for a changed emit (its entries' hash), or an added one (a new entry).</summary>
    static void Seal(string dir, string rel, string? receipt = null, string? recorded = null, string? arm = null)
    {
        var vp = Path.Combine(dir, "verify.json");
        var v = JsonNode.Parse(File.ReadAllText(vp))!;
        var outs = v["receiptOutputs"]!.AsArray();
        var sha = Sha(Path.Combine(dir, rel));
        var hits = outs.Where(e => e!["path"]!.GetValue<string>() == rel).ToList();
        if (hits.Count > 0) foreach (var e in hits) e!["sha256"] = sha;
        else
            outs.Add(new JsonObject { ["receipt"] = receipt, ["receiptId"] = "w1g-stand-in", ["checkId"] = Switch, ["armId"] = arm, ["part"] = null,
                                      ["recordedPath"] = recorded, ["path"] = rel, ["sha256"] = sha, ["present"] = true, ["matches"] = true });
        File.WriteAllText(vp, v.ToJsonString());
    }
}
