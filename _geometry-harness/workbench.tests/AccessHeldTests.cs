using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The NPC access check on the Start page: off at every start with its one reason, a switch that turns it on, and no
/// player check, which is not part of this version.</summary>
public sealed class AccessHeldTests
{
    const string Why = "Off by default: its results have not yet been confirmed in the game on a real load order.";

    static Launcher.RegistryCheck Npc() => Assert.Single(Launcher.Registry(), c => c.Id == AccessKinds.NpcCheckId);

    [Fact]
    public void The_npc_check_is_off_with_its_one_reason_and_the_player_check_is_not_offered()
    {
        var c = Npc();
        Assert.True(c.Held && !c.Required && !c.RequiresExplicitSelection);
        Assert.Equal(Why, c.HeldReason);
        Assert.DoesNotContain(Launcher.Registry(), x => x.Id == AccessKinds.PlayerCheckId);
        var l = new Launcher();
        Assert.DoesNotContain(c.Id, l.SwitchedOn());
        var row = Assert.Single(l.Planned(), p => p.Id == c.Id);
        Assert.Equal((Launcher.HeldBypass, Why), (row.Bypass, row.Why));
        Assert.DoesNotContain(l.Planned(), p => p.Id == AccessKinds.PlayerCheckId);
        Assert.Equal(Why, PipelineView.HeldNote(c.Id));
        // another held check's words keep their lead
        Assert.StartsWith("Not validated: held back until", PipelineView.HeldNote("loadability.missing-assets"));
        Assert.StartsWith("Skipped: held back until", l.Planned().Single(p => p.Id == "loadability.missing-assets").Why);
    }

    [Fact]
    public void Its_switch_turns_it_on_for_this_session_and_says_what_is_not_confirmed()
    {
        var c = Npc();
        var l = new Launcher();
        string name = ScanPipeline.ShortName(c.Id);
        Assert.Equal($"\"{name}\" is on until SkyWright closes; its results have not yet been confirmed in the game on a real load order.", l.SetSwitch(c.Id, true));
        Assert.Contains(c.Id, l.SwitchedOn());
        Assert.Null(l.Planned().Single(p => p.Id == c.Id).Bypass);
        Assert.Equal($"\"{name}\" is off.", l.SetSwitch(c.Id, false));
        Assert.DoesNotContain(c.Id, l.SwitchedOn());
        Assert.DoesNotContain(c.Id, new Launcher().SwitchedOn());
    }

    [Fact]
    public void Chosen_while_it_is_off_the_refusal_ends_in_one_full_stop()
    {
        var c = Npc();
        var ex = Assert.Throws<InvalidOperationException>(() => new Launcher().SelectProbes([c.Id]));
        Assert.EndsWith(Why, ex.Message);
        Assert.DoesNotContain("..", ex.Message);
    }
}
