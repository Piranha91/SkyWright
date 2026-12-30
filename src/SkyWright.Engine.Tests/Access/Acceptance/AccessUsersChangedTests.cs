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
}
