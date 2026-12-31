using SkyWright.Engine;
using SkyWright.Engine.Tests.Access;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace WorkbenchTests;

/// <summary>A way that is risky or blocked in the finished setup and is no loss: the Results tab counts it and shows it, after the scan is saved and opened again, beside no loss and without a mod named.</summary>
public class AccessCurrentWarningTests
{
    [Theory]
    [InlineData(NpcAccessReason.WayRound)] [InlineData(NpcAccessReason.NoWayRound)]
    public void It_is_shown_and_counted_after_reopening_and_is_no_loss(NpcAccessReason why)
    {
        var made = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Accessible(Npc("000A01")).Accessible(Npc("000A02")).Build();
        var state = NpcStands.Now(why); string target = Npc("000A02").Target;
        made = made with { Uses = [.. made.Uses.Select(u => u.Use.Target == target ? u with { Outcome = new(AccessOutcomeKind.NoLoss, AccessStep.BodyRoomAtEntry), Now = state, Before = state } : u)] };
        var read = AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, made), AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), [])));
        Assert.Null(read.Refusal); Assert.Equal((0, 1), (read.Saved!.Join.Totals.LostUses, read.Saved.Join.Totals.NpcCurrentWarnings));
        var view = AccessRows.Of(read.Saved); Assert.Empty(view.Warnings);
        var lines = AccessLines.Of(view, new HashSet<string>(), null, AccessFilter.None);
        var line = Assert.Single(lines, l => l.Kind == AccessLineKind.Current); Assert.Equal(target, line.Target);
        Assert.Contains(lines, l => l.Text == AccessWords.CurrentCount(1));
        Assert.DoesNotContain(".esp", line.Text.Replace("Chairs.esp", ""), StringComparison.OrdinalIgnoreCase);
        // no loss beside a warning: the count says both, in the whole view and in a filtered one, and never that no warning lists an interaction by NPCs
        Assert.Contains(lines, l => l.Text.StartsWith("0 NPC interactions are confirmed as lost to these mods, beside 1 listed as a warning; ", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Text.Contains("No warning lists an interaction", StringComparison.Ordinal));
        Assert.StartsWith("0 NPC interactions are confirmed", AccessTally.LineWords(view, AccessCheckKind.NpcAccess));
        // a filter on the player leaves it out
        Assert.DoesNotContain(AccessLines.Of(view, new HashSet<string>(), null, new(null, AccessKinds.PlayerCheckId)), l => l.Kind == AccessLineKind.Current);
    }
}
