using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using SkyWright.TestKit;
using Xunit;
using Hall = SkyWright.Engine.Tests.Access.Acceptance.AccessPossibleNpcsTests.Hall;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The chair's owner starts in another room, and a wall stands between the door the owner comes in by and the chair, while the guard in the hall still reaches it. The joined file says beside its count that the owner's walk is blocked.</summary>
public class AccessNamedWalkReportedTests
{
    [Theory]
    [InlineData("a mod's wall")] [InlineData("the first plugin's wall")] [InlineData("own row")]
    public void A_blocked_walk_of_the_owner_stands_beside_the_count(string how)
    {
        bool row = how == "own row", first = how.StartsWith("the first", StringComparison.Ordinal);
        using var h = new Hall($"Nwr{how.Length}", float.NaN); var hall = h.M.Cell(h.Room);
        foreach (var l in new[] { hall.Persistent, hall.Temporary }) for (int i = l.Count - 1; i >= 0; i--) if (l[i] is PlacedNpc) l.RemoveAt(i);
        h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(850, 256, 0));
        FormKey npc; if (row) { npc = h.S.F.Npc("Owner", h.Chair).Npc; h.Record(npc).Race.SetTo(FormKey.Factory("013746:Skyrim.esm")); h.Record(npc).Height = 1; } else npc = h.Person("NordRace o");
        AccessPossibleNpcsTests.Own(h, npc);
        var cellar = h.S.L(h.S.F.Room("Cellar")); h.S.L(h.M.Floor(cellar, 0, 0, 304, 272), "cellar floor");
        var (there, _) = h.M.LoadDoors(cellar, new(16, 136, 0), 0, new(64, 136, 0), h.Room, new(500, 40, 0), 0, new(500, 100, 0));
        h.M.Navmesh(cellar, NavShape.Grid(0, 0, 304, 272, 0).DoorAt(new Vector2(32, 136), there.Key));
        var owner = h.M.Actor(cellar, npc, new Vector3(272, 136, 0)).Key.ToString();
        (first ? h.M : h.Bar).Wall(h.Room, new Vector2(700, 0), new Vector2(700, 512));

        using var store = new AccessSavedRunTests.StoreDir(); var r = AccessS2ReuseTests.Run(h.S, [h.M, h.Bar], store).Result;
        var u = Assert.Single(r.Uses, x => h.S.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)); var one = Assert.Single(u.NamedElsewhere);
        Assert.True(AccessStanding.IsBlocked(u), $"the owner's walk is not blocked: {one.Outcome}");
        var j = AccessJoinStep.Make(AccessNamedWalkCase.File(r), AccessNamedWalkCase.NoPlayer, []).Join; bool only = !row && !first;
        Assert.Contains("1 other NPC interaction was measured clear inside its room, while the walk of an NPC who owns the object or is named for it is blocked"
            + (only ? " (that walk was open in the load order it was compared with)" : "") + "; it is listed with that NPC.", j.Words!.KeepAccess, StringComparison.Ordinal);
        // said as it was measured, blocked before the mods too or only with them; a walk without a row is no warning and names no cause
        string text = AccessJson.Write(j); Assert.Contains(owner, text, StringComparison.Ordinal); Assert.Equal(first, text.Contains("and was already blocked before these mods", StringComparison.Ordinal));
        Assert.Equal(only, text.Contains("SkyWright did not look for what blocks it", StringComparison.Ordinal)); Assert.Equal(row, text.Contains("the result of its own says where", StringComparison.Ordinal)); if (!row) Assert.Empty(j.Warnings);
    }
}
