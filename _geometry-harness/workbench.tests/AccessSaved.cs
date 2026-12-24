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

    static AccessConfigurationIdentity Config() => Cfg() with { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], [])) };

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
    public static FindingsBundle Bundle(string? text, bool npcRan = true, bool playerRan = true)
    {
        var f = new FindingsBundle();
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
            var file = Path.Combine(f.Dir, AccessRows.FileRel);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllText(file, text);
        }
        return f;
    }

    public static BundleConflicts Open(FindingsBundle f) => BundleConflicts.Read(f.Dir, "candidate-01", f.Verify, "verify: fixture verdict");
}
