using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>What is said of a chair nobody in its room is judged for. That the check starts from no NPC says nothing of whom the records send there: a person in another room linked to it is a user, and one whose
/// packages do not say where the link leads leaves the users not read.</summary>
public class AccessWhomTheRecordsSendTests
{
    static (Scene S, FixtureRoom Hall, FixtureRoom Den, FixtureRef Chair) Empty(string prefix)
    {
        var s = new Scene(prefix); var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair); return (s, hall, s.BuildHall("Den"), chair);
    }

    static AccessUseResult Of(AccessCheckResult r, FixtureRef chair) => r.Uses.Single(u => u.Use.Target == chair.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass));

    [Theory]
    [InlineData("nobody", false, true)]
    [InlineData("a person", false, false)]
    [InlineData("a person", true, false)]
    [InlineData("not read", false, false)]
    [InlineData("not read", true, false)]
    public void Only_users_that_were_read_and_are_none_are_called_nobody(string who, bool walled, bool nobody)
    {
        var (s, hall, den, chair) = Empty("Ws1"); using var _s = s;
        if (who != "nobody") { var its = s.Linked(den, chair.Key, person: true); if (who == "not read") its.Npc.Packages.Clear(); }
        var mod = s.F.Plugin("Mod"); if (walled) mod.Wall(hall, new Vector2(512, 0), new Vector2(512, Scene.HallY)); else mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])); var u = Of(r, chair);
        Assert.Equal(walled ? AccessOutcomeKind.Lost : AccessOutcomeKind.Accessible, u.Outcome.Kind);
        Assert.Equal(nobody, u.Outcome.TiedToNobody is not null);
        Assert.Equal(who switch
        {
            "nobody" => null,
            "a person" => "The records identify a person as a user of the chair, and no way to it was checked for that person.",
            _ => "Whether a person comes to the chair is not known: for it, or a marker that leads to it, an actor is linked to it, and none of that actor's packages goes to that link.",
        }, u.Outcome.UsersNotJudged is { } said ? System.Text.RegularExpressions.Regex.Replace(said, $@"\S+ \({chair.Key}\)", "the chair") : null);
        // the joined file, written and read back: a way that is clear is counted beside that limit, and never where the users are none
        var j = AccessJoinFile.Read(AccessJoinFile.Write(AccessOnlyCreaturesTests.Saved(r))).Saved!.Join; var limited = (j.ClearInRoom ?? []).Where(c => c.Use == u.Use).ToList();
        if (walled || nobody) { Assert.Empty(limited); return; }
        var one = Assert.Single(limited); Assert.Equal((who == "a person" ? AccessUsersKind.People : AccessUsersKind.NotRead, 0, 0), (one.Users!.Value, one.Open.Count, one.Blocked.Count));
        Assert.StartsWith("Accessible from the door", one.Words, StringComparison.Ordinal); Assert.EndsWith(who == "a person" ? "and no way to it was checked for that person." : "none of that actor's packages goes to that link.", one.Words, StringComparison.Ordinal);
        Assert.Contains("1 other NPC interaction was measured clear from the starts in its room, while a person the records identify as a user was not checked or whom they send there was not read in full; it is listed with that limit.", j.Words!.KeepAccess, StringComparison.Ordinal);
    }

    // a guard stands in the chair's room, and its way there is clear. A person who is a user, is there at load and stands elsewhere was not judged by that, unless a walk of that person's own was measured
    [Theory]
    [InlineData("nobody", false)]
    [InlineData("a person elsewhere", true)]
    [InlineData("a person elsewhere and one who is switched off", true)]
    [InlineData("a person elsewhere who is switched off", false)]
    [InlineData("a person in the room", false)]
    [InlineData("a person elsewhere whose package names the chair", false)]
    public void A_person_the_records_send_from_elsewhere_keeps_the_limit_whoever_stands_in_the_room(string who, bool limit)
    {
        var (s, hall, den, chair) = Empty("Ws2"); using var _s = s; var m = s.F.Master; var (guard, _) = s.F.Npc("Guard"); m.Actor(hall, guard, new(260, 420, 0));
        if (who != "nobody")
        {
            var its = s.Linked(who.EndsWith("in the room", StringComparison.Ordinal) ? hall : den, chair.Key, person: true);
            if (who.EndsWith("elsewhere who is switched off", StringComparison.Ordinal)) its.Placed.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
            if (who.Contains("and one who", StringComparison.Ordinal))
            {
                var put = m.Actor(den, its.Npc.FormKey, new(360, 300, 0), switchedOff: true); var link = new LinkedReferences(); link.Reference.SetTo(chair.Key);
                m.Cell(den).Persistent.Concat(m.Cell(den).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == put.Key).LinkedReferences.Add(link);
            }
            if (who.EndsWith("names the chair", StringComparison.Ordinal)) { var at = new PackageTargetSpecificReference(); at.Reference.SetTo(chair.Key); its.Act.Data[1] = new PackageDataTarget { Name = "Chair", Target = at }; }
        }
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.Accessible, who == "a person in the room" ? 2 : 1), (u.Outcome.Kind, u.SpeaksFor)); Assert.Null(u.Outcome.TiedToNobody);
        Assert.Equal(limit, u.Outcome.UsersNotJudged is not null); Assert.Equal(who.EndsWith("names the chair", StringComparison.Ordinal) ? 1 : 0, r.Uses.Count(x => x.Use.Target == u.Use.Target && x != u));
        if (limit) Assert.EndsWith(", and no way to it was checked for that person.", u.Outcome.UsersNotJudged!, StringComparison.Ordinal);
        var j = AccessJoinFile.Read(AccessJoinFile.Write(AccessOnlyCreaturesTests.Saved(r))).Saved!.Join;
        Assert.Equal(limit, (j.ClearInRoom ?? []).Any(c => c.Use == u.Use && c.Users == AccessUsersKind.People && c.IsOpen));
        Assert.Equal(limit, j.Words!.KeepAccess.Contains("while a person the records identify as a user was not checked", StringComparison.Ordinal));
    }
}
