using System.Text.Json.Nodes;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace WorkbenchTests;

/// <summary>Saved joined files made by the engine's own join step on the findings lane's hand-built results, and a bundle that
/// holds one: a wall blocks two NPC interactions and one player interaction, two boxes together block one more NPC
/// interaction, one NPC interaction is clear and one is not settled.</summary>
static class AccessSaved
{
    public static readonly RepairUnit Wall = Ref("000B01", "Wall.esp"), BoxA = Ref("000B02", "Boxes.esp"), BoxB = Ref("000B03", "Boxes.esp");
    public const string Hall = "000C01:Chairs.esp";
    const string Arm = AccessArms.Combined;

    internal static AccessConfigurationIdentity Config() => Cfg() with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };

    public static AccessCheckResult NpcResult() => new ResultBuilder(AccessCheckKind.NpcAccess, Config())
        .Lost(Npc("000A01"), new Rep([Wall], Restores: [Edge(1, 2)])).Lost(Npc("000A02"), new Rep([Wall], Restores: [Edge(1, 2)]))
        .Lost(Npc("000A03"), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Accessible(Npc("000A04"))
        .NotAssessedAt(Npc("000A05"), AccessStep.WalkingGroundAtUsePoint).Build();

    public static AccessCheckResult PlayerResult() =>
        new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).Lost(Player("000A01"), new Rep([Wall], Restores: [Edge(1, 2)])).Build();

    /// <summary>The later results of a recheck: the wall blocks nothing any more.</summary>
    public static AccessCheckResult NpcResultWithoutTheWall() => new ResultBuilder(AccessCheckKind.NpcAccess, Config())
        .Accessible(Npc("000A01")).NotAssessedAt(Npc("000A02"), AccessStep.WalkingGroundAtUsePoint)
        .Lost(Npc("000A03"), new Rep([BoxA, BoxB], Needed: [BoxA, BoxB])).Build();

    /// <summary>A bundle with no joined file whose NPC check's receipt holds this status, as the scan writes it; the player check has none.</summary>
    public static FindingsBundle WithoutJoin(string npcStatus, bool accepted = false)
    {
        var f = Bundle(null);
        var receipts = Path.Combine(f.Dir, "receipts");
        System.IO.File.Delete(Directory.EnumerateFiles(receipts, AccessKinds.PlayerCheckId + "__*").Single());
        var npc = Directory.EnumerateFiles(receipts, AccessKinds.NpcCheckId + "__*").Single();
        var r = JsonNode.Parse(System.IO.File.ReadAllText(npc))!;
        r["result"]!["execution"] = npcStatus; r["validation"]!["accepted"] = accepted;
        System.IO.File.WriteAllText(npc, r.ToJsonString());
        return f;
    }

    /// <summary>An NPC result in which every way was measured clear.</summary>
    public static AccessCheckResult NpcResultClear() => new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Accessible(Npc("000A01")).Accessible(Npc("000A02")).Build();

    public static AccessCheckFile File(AccessCheckKind kind, AccessCheckResult? r, string inputs = "inputs-1") =>
        new(kind, AccessProgramState.Ran, Arm, inputs)
        { ReceiptId = "receipt-" + kind, Program = "probe", ProgramSha256 = "11", ResultPath = "evidence/access.json", ResultSha256 = "aa", ResultText = r is null ? null : AccessJson.Write(r) };

    public static AccessCheckFile NotRun(AccessCheckKind kind, AccessProgramState state, string why) => new(kind, state, "", "") { Why = why };

    public const string PlayerSkipped = "The player check was not run in this run, so its uses are not in this view.";
    public const string NpcSkipped = "The NPC check was not run in this run, so its uses are not in this view.";

    /// <summary>Another check's warning about the hall's navmesh, whose landing links to a triangle that is not there; without
    /// <paramref name="to"/> it was saved without that triangle.</summary>
    public static OtherCheckRow Landing(int? to = 250) =>
        new("geometry.navmesh-ownership", $"edge-idx|000D02:Strip.esp|000D01:Strip.esp|{to}",
            to is { } t ? AccessConnections.NavmeshLink("000D02:Strip.esp", "000D01:Strip.esp", t, null) : null, "000D02:Strip.esp")
        { LinkedNavmesh = "000D01:Strip.esp", Title = to is null ? "An edge of the hall's navmesh" : "The landing's link to the hall is broken",
          NotComparable = to is null ? "that warning was saved without the triangle its link leads to" : null };

    /// <summary>The NPC check alone, beside two warnings of the navmesh check: one warning counted under the first and not
    /// comparable with the second, one of its own (a wall).</summary>
    public static AccessJoinSaved Hosted() => AccessJoinStep.Make(File(AccessCheckKind.NpcAccess, new ResultBuilder(AccessCheckKind.NpcAccess, Config())
            .Lost(Npc("000A01"), new Rep([Nav("000D01")], Restores: [AccessConnections.NavmeshLink("000D02:Strip.esp", "000D01:Strip.esp", 250, 5)]))
            .Lost(Npc("000A02"), new Rep([Wall], Restores: [Edge(1, 2)])).Build()),
        NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, PlayerSkipped), [Landing(), Landing(null)]);

    public const string Cellar = "000C02:Chairs.esp";

    /// <summary>The NPC check over two named rooms: the wall blocks one chair in each (one warning), a box blocks a second chair in
    /// the hall; one interaction in each room is not settled, for its own reason.</summary>
    public static AccessJoinSaved TwoRooms(bool sameName = false)
    {
        static AccessUseResult Open(string id, string width) => new(Npc(id), Hall, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.NpcShapeUnread, ("target", Npc(id).Target), ("why", $"the model of the {width} u wide doorway holds no collision that can be read"))), [], [], [], null, "test", []);
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, Config())
            .Lost(Npc("000A01"), new Rep([Wall], Restores: [Edge(1, 2)])).Lost(Npc("000A02"), new Rep([Wall], Restores: [Edge(1, 2)]))
            .Lost(Npc("000A03"), new Rep([BoxA])).Accessible(Npc("000A04")).Use(Open("000A05", "64")).Use(Open("000A06", "50")).Build();
        r = r with { Uses = r.Uses.Select(u => u.Use.Target is "000A02:Chairs.esp" or "000A06:Chairs.esp" ? u with { Cell = Cellar } : u).ToList() };
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [Hall] = new("Great Hall", null), [Cellar] = new(sameName ? "Great Hall" : "Great Cellar", null) });
        return AccessJoinStep.Make(File(AccessCheckKind.NpcAccess, r), NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, PlayerSkipped), [], names);
    }

    /// <summary>The six seats of the own mod scan's reason "EntrySideSenseUnmeasured (Right, Left)" with their rooms, as that
    /// scan's result of December 2026 (own-new, SUP Cities of the North - Falkreath) names them; it had no warning itself.</summary>
    public static readonly (string Target, string EditorId, string Action, string Cell)[] SixSeats =
    [
        ("081EAA:Skyrim.esm", "CommonChair01LR", "sit", "013A73:Skyrim.esm"), ("0821E2:Skyrim.esm", "CommonChair01LR", "sit", "013A73:Skyrim.esm"),
        ("000807:Snazzy Interiors - Falkreath AIO.esp", "UpperChair01LR", "sit", "013A78:Skyrim.esm"), ("0EF42B:Skyrim.esm", "CommonChair01LR", "sit", "0EF324:Skyrim.esm"),
        ("108580:COTN - Falkreath.esp", "CommonBed01", "lay", "108514:COTN - Falkreath.esp"), ("1085A3:COTN - Falkreath.esp", "CommonChair01LR", "sit", "108514:COTN - Falkreath.esp"),
    ];
    public const string TwoSeatsRoom = "013A73:Skyrim.esm", OneSeatRoom = "013A78:Skyrim.esm", OpenOnlyRoom = "0EF324:Skyrim.esm", TwoOpenOnlyRoom = "108514:COTN - Falkreath.esp";

    static readonly Dictionary<string, AccessNamed> SeatRooms = new()
    {
        [TwoSeatsRoom] = new("Falkreath Lodge", null), [OneSeatRoom] = new("Falkreath Hall", null), [OpenOnlyRoom] = new("Falkreath Barracks", null), [TwoOpenOnlyRoom] = new("Falkreath Inn", null),
        ["081EAA:Skyrim.esm"] = new("Oak Chair", null),
    };

    /// <summary>Those six seats, not settled for their one reason, and a wall that blocks one more chair in each of two of the
    /// rooms; one more chair is clear. <paramref name="again"/>: the first seat is asked about a second time, for another package.</summary>
    public static AccessJoinSaved Seats(bool named = false, bool again = false)
    {
        var b = new ResultBuilder(AccessCheckKind.NpcAccess, Config()).Lost(Npc("000A01"), new Rep([Wall], Restores: [Edge(1, 2)])).Lost(Npc("000A02"), new Rep([Wall], Restores: [Edge(1, 2)]))
            .Accessible(Npc("000A03"));
        foreach (var (s, origin) in SixSeats.Select(s => (s, (string?)null)).Concat(again ? [(SixSeats[0], "0A0001:Chairs.esp")] : []))
            b.Use(new(new AccessUse(AccessCheckKind.NpcAccess, s.Action, s.Target, AccessActors.NpcsInRoom, origin), s.Cell, new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
                NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", $"{s.EditorId} ({s.Target})"), ("why", "its model names no side"))), [], [], [], null, "test", []));
        var r = b.Build();
        r = r with { Uses = r.Uses.Select(u => u.Use.Target switch { "000A01:Chairs.esp" => u with { Cell = TwoSeatsRoom }, "000A02:Chairs.esp" => u with { Cell = OneSeatRoom }, _ => u }).ToList() };
        return AccessJoinStep.Make(File(AccessCheckKind.NpcAccess, r), NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, PlayerSkipped), [], named ? new AccessNames(SeatRooms) : null);
    }

    /// <summary><see cref="Seats"/> saved in a bundle with the names its scan read.</summary>
    public static FindingsBundle SeatsBundle(bool again = false)
    {
        var f = Bundle(AccessJoinFile.Write(Seats(named: true, again)), playerRan: false);
        var path = Path.Combine(f.Dir, "enrichment", "names", "names.json");
        var doc = JsonNode.Parse(System.IO.File.ReadAllText(path))!;
        doc["access"] = new JsonObject(SeatRooms.Select(n => KeyValuePair.Create(n.Key, (JsonNode?)new JsonObject { ["name"] = n.Value.Name })));
        System.IO.File.WriteAllText(path, doc.ToJsonString());
        return f;
    }

    /// <summary>That bundle's access view, read back from it.</summary>
    public static AccessView SeatsReopened(bool again = false)
    {
        using var f = SeatsBundle(again);
        return Open(f).In(ReportMode.LoadOrder).Access!;
    }

    static AccessCheckFile NpcFile => File(AccessCheckKind.NpcAccess, NpcResult());
    static AccessCheckFile PlayerFile => File(AccessCheckKind.PlayerAccess, PlayerResult());

    public static AccessJoinSaved Both() => AccessJoinStep.Make(NpcFile, PlayerFile, []);
    public static AccessJoinSaved NpcOnly() => AccessJoinStep.Make(NpcFile, NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, PlayerSkipped), []);
    public static AccessJoinSaved Neither() => AccessJoinStep.Make(NotRun(AccessCheckKind.NpcAccess, AccessProgramState.Skipped, NpcSkipped),
                                                                   NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, PlayerSkipped), []);
    public static AccessJoinSaved OtherInputs() => AccessJoinStep.Make(NpcFile, PlayerFile with { InputDigest = "inputs-2" }, []);

    /// <summary>The engine's recheck of <see cref="Both"/>: chair 1 clear again, chair 2 not measured, chair 3 still blocked.</summary>
    public static AccessRecheckSaved Recheck() => AccessJoinStep.Recheck(AccessJoinFile.Write(Both()), File(AccessCheckKind.NpcAccess, NpcResultWithoutTheWall()),
        File(AccessCheckKind.PlayerAccess, new ResultBuilder(AccessCheckKind.PlayerAccess, Config()).Accessible(Player("000A01")).Build())).Saved!;

    /// <summary>The findings fixture's bundle with both access checks' receipts and <paramref name="text"/> as its joined file
    /// (null: none was written).</summary>
    public static FindingsBundle Bundle(string? text, bool npcRan = true, bool playerRan = true, string variant = "full")
    {
        var f = new FindingsBundle(variant: variant);
        var planPath = Path.Combine(f.Dir, "plan.json");
        var plan = JsonNode.Parse(System.IO.File.ReadAllText(planPath))!;
        foreach (var (id, ran) in new[] { (AccessKinds.NpcCheckId, npcRan), (AccessKinds.PlayerCheckId, playerRan) })
        {
            plan["checks"]!.AsArray().Add(new JsonObject { ["checkId"] = id, ["evidence"] = new JsonObject { ["strength"] = "calibrated-inference" } });
            System.IO.File.WriteAllText(Path.Combine(f.Dir, "receipts", id + "__candidate-01__arm.json"), new JsonObject
            {
                ["checkId"] = id, ["result"] = new JsonObject { ["execution"] = ran ? "completed" : "rejected(exit-nonzero)" },
                ["validation"] = new JsonObject { ["accepted"] = ran, ["rejections"] = new JsonArray() }, ["outputs"] = new JsonArray(),
            }.ToJsonString());
        }
        System.IO.File.WriteAllText(planPath, plan.ToJsonString());
        if (text is not null)
        {
            var file = AccessJoinFile.PathIn(f.Dir);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllText(file, text);
        }
        return f;
    }

    /// <summary>What the verifier says of the joined file and the recheck that lie in the bundle where this version wrote both: the two files with their bytes, and the manifest where the bundle has one.</summary>
    public static JsonObject SameWriter(FindingsBundle f)
    {
        var files = new JsonObject();
        foreach (var (key, rel) in new[] { ("join", AccessJoinFile.BundleFile), ("recheck", AccessJoinFile.BundleRecheckFile) })
            if (System.IO.File.Exists(Path.Combine(f.Dir, rel)))
                files[key] = new JsonObject { ["path"] = rel, ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(Path.Combine(f.Dir, rel)))) };
        if (Path.Combine(f.Dir, "manifest.json") is var manifest && System.IO.File.Exists(manifest))
            files["manifest"] = new JsonObject { ["path"] = "manifest.json", ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(manifest))), ["createdUtc"] = JsonNode.Parse(System.IO.File.ReadAllText(manifest))!["createdUtc"]?.DeepClone() };
        return new JsonObject { ["writer"] = "same", ["files"] = files };
    }

    /// <summary>Puts <paramref name="checks"/> into the bundle's verdict as what it says of the access checks; null: a verdict that says nothing of them.</summary>
    public static void Verdict(FindingsBundle f, JsonObject? checks)
    {
        var v = JsonNode.Parse(System.IO.File.ReadAllText(f.Verify))!.AsObject();
        v.Remove("accessChecks"); if (checks is not null) v["accessChecks"] = checks;
        System.IO.File.WriteAllText(f.Verify, v.ToJsonString());
    }

    /// <summary>The bundle opened with the verdict it would get now, from the version that wrote its joined file.</summary>
    public static BundleConflicts Open(FindingsBundle f)
    {
        if (System.IO.File.Exists(AccessJoinFile.PathIn(f.Dir))) Verdict(f, SameWriter(f));
        return OpenAsJudged(f);
    }

    /// <summary>The bundle opened with the verdict that lies there.</summary>
    public static BundleConflicts OpenAsJudged(FindingsBundle f) => BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
}
