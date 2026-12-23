using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 13.117 (8), 13.129: one owner of "the same row" and of the two checks' registry ids.</summary>
public class AccessIdentityTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp");

    [Fact]
    public void Two_identities_are_the_same_row_when_only_the_case_of_a_plugin_name_differs()
    {
        string row = AccessIdentity.Row(Npc("000A01"), Wall.FormKey), use = AccessIdentity.Use(Npc("000A01"));
        Assert.Equal(row, row, AccessIdentity.Same);
        Assert.Equal(row, row.Replace("Walls.esp", "WALLS.esp"), AccessIdentity.Same);
        Assert.Equal(use, use.Replace("Chairs.esp", "chairs.ESP"), AccessIdentity.Same);
        Assert.NotEqual(row, AccessIdentity.Row(Npc("000A02"), Wall.FormKey), AccessIdentity.Same);
        Assert.NotEqual(row, AccessIdentity.Row(Player("000A01"), Wall.FormKey), AccessIdentity.Same);
        // a text that is no whole identity equals only itself
        Assert.NotEqual("NPC-ACCESS|sit|written|x|y", "NPC-ACCESS|sit|WRITTEN|x|y", AccessIdentity.Same);
    }

    [Fact]
    public void The_registry_ids_are_spelled_once()
    {
        Assert.Equal("functional.npc-interaction-access", AccessKinds.CheckId(AccessCheckKind.NpcAccess));
        Assert.Equal("functional.player-interaction-access", AccessKinds.CheckId(AccessCheckKind.PlayerAccess));
    }
}
