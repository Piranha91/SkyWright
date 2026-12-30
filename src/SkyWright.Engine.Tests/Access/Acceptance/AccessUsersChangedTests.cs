using System.Numerics;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A mod changes whom the records send to a chair, and nothing in the chair's room: a skeever in another room is linked to it, by a package that is told so by its template.</summary>
public class AccessUsersChangedTests
{
    // the town's home has a chair, which the skeever at the inn is linked to; a later town is the earlier one with the mod's plugin edited. An earlier scan's answer for the home is used again only where the chair's users are the same
    [Theory]
    [InlineData("the link", false)]
    [InlineData("the package's template", false)]
    [InlineData("where the crate stands", true)]
    public void The_saved_answer_of_its_room_is_used_again_only_for_the_same_users(string what, bool reused)
    {
        using var store = new AccessSavedRunTests.StoreDir();
        (AccessOutcomeKind Kind, bool Reused) Scan(bool later)
        {
            var (s, home, inn, _, _, _) = Town.Build("Uc1"); using var _s = s; var m = s.F.Master;
            var chair = s.L(m.Place(home, s.F.Chair(), new Vector3(200, 470, 0), MathF.PI), "home chair"); var its = s.Linked(inn, chair.Key);
            var mod = Town.Crate(s, inn, "InnEdit", later && what == "where the crate stands" ? 160 : 100);
            if (later && what == "the link") { var held = its.Placed.DeepCopy(); held.LinkedReferences.Clear(); mod.Cell(inn).Persistent.Add(held); }
            if (later && what == "the package's template") { var t = its.Template.DeepCopy(); t.Data.Clear(); mod.Mod.Packages.Add(t); }
            var run = AccessS2ReuseTests.Run(s, [m, mod], store);
            return (run.Result.Uses.Single(u => u.Use.Target == chair.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass)).Outcome.Kind, run.Of(home.Cell.ToString()).Reused);
        }
        Assert.Equal((AccessOutcomeKind.OnlyCreatures, false), Scan(later: false));
        var (kind, again) = Scan(later: true); Assert.Equal((reused, reused), (kind == AccessOutcomeKind.OnlyCreatures, again));
    }

    /// <summary>A hall with a guest and a chair, to which a skeever in the den is linked, a mod that takes away the link or what the skeever's package has from its template, and a mod that walls the chair off (the master does where <paramref name="old"/>). Where <paramref name="adds"/>, the master lacks what the first mod then brings.</summary>
    static (Scene S, FixtureRef Chair, FixturePlugin Wall, FixturePlugin Change) Halls(string prefix, string what, bool old, bool adds = false)
    {
        var s = new Scene(prefix); var m = s.F.Master; var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var den = s.BuildHall("Den"); var its = s.Linked(den, chair.Key); var wall = s.F.Plugin("Wall");
        (old ? m : wall).Solid(hall, new Vector3(576, 256, 0), new Vector3(16, 512, 256));
        var change = s.F.Plugin("Change");
        if (what == "the link") { var held = its.Placed.DeepCopy(); (adds ? its.Placed : held).LinkedReferences.Clear(); change.Cell(den).Persistent.Add(held); }
        else { var t = its.Template.DeepCopy(); (adds ? its.Template : t).Data.Clear(); change.Mod.Packages.Add(t); }
        return (s, chair, wall, change);
    }

    static AccessUseResult Of(AccessCheckResult r, FixtureRef chair) => r.Uses.Single(u => u.Use.Target == chair.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass));

    // the wall stood there without the mod, so the mod that sends the skeever elsewhere took no way from anyone
    [Theory]
    [InlineData("the link")]
    [InlineData("the package's template")]
    public void A_way_that_was_closed_before_is_not_lost_to_the_mod_that_changed_who_is_sent(string what)
    {
        var (s, chair, _, change) = Halls("Uc2", what, old: true); using var _s = s;
        Assert.Equal(AccessOutcomeKind.OnlyCreatures, Of(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master])), chair).Outcome.Kind);
        var u = Of(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, change])), chair);
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, u.Outcome.Kind); Assert.Empty(u.Repairs);
    }

    // the loss is found while nobody is sent; then a mod that is not among those evaluated sends the skeever, and the wall still stands: nothing was repaired
    [Theory]
    [InlineData("the link")]
    [InlineData("the package's template")]
    public void A_recheck_after_a_change_of_who_is_sent_alone_reports_no_repair(string what)
    {
        var (s, chair, wall, change) = Halls("Uc3", what, old: false, adds: true); using var _s = s; s.NotSelected.Add(change);
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, wall])); Assert.Equal(AccessOutcomeKind.Lost, Of(before, chair).Outcome.Kind);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, wall, change], baseResult: before)); Assert.Equal(AccessOutcomeKind.OnlyCreatures, Of(after, chair).Outcome.Kind);
        var r = AccessRecheck.Of(AccessOnlyCreaturesTests.Saved(before).Join, after, null); Assert.Null(r.Refusal);
        var w = Assert.Single(r.Warnings); Assert.Equal((false, 0), (w.Cleared, w.UsesWorkAgain)); Assert.Equal(UseStatus.NoLongerPresent, Assert.Single(r.Rows).Value.Use);
    }
}
