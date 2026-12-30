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
        Assert.StartsWith("The approach is clear from a door of this room. No NPC starts in it. ", one.Words, StringComparison.Ordinal); Assert.EndsWith(who == "a person" ? "and no way to it was checked for that person." : "none of that actor's packages goes to that link.", one.Words, StringComparison.Ordinal);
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
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])); var u = Of(r, chair); Assert.Null(u.NotReachedFrom);
        Assert.Equal((AccessOutcomeKind.Accessible, who == "a person in the room" ? 2 : 1), (u.Outcome.Kind, u.SpeaksFor)); Assert.Null(u.Outcome.TiedToNobody);
        Assert.Equal(limit, u.Outcome.UsersNotJudged is not null); Assert.Equal(who.EndsWith("names the chair", StringComparison.Ordinal) ? 1 : 0, r.Uses.Count(x => x.Use.Target == u.Use.Target && x != u));
        if (limit) Assert.EndsWith(", and no way to it was checked for that person.", u.Outcome.UsersNotJudged!, StringComparison.Ordinal);
        var j = AccessJoinFile.Read(AccessJoinFile.Write(AccessOnlyCreaturesTests.Saved(r))).Saved!.Join;
        Assert.Equal(limit, (j.ClearInRoom ?? []).Any(c => c.Use == u.Use && c.Users == AccessUsersKind.People && c.IsOpen));
        Assert.Equal(limit, j.Words!.KeepAccess.Contains("while a person the records identify as a user was not checked", StringComparison.Ordinal));
    }

    // a levelled list fills one of the starts, and which NPC that is, or whether that one walks, is not known: it is saved as that, and never said as an NPC
    [Fact]
    public void A_start_that_a_levelled_list_fills_is_saved_apart_from_a_known_NPCs()
    {
        using var h = new AccessPossibleNpcsTests.Hall("Ws4", float.NaN, "NordRace a"); var guard = h.M.Actor(h.Room, h.Person("NordRace g"), new Vector3(200, 256, 0)); var u = h.Use();
        Assert.Equal((AccessOutcomeKind.Accessible, (int?)1, (int?)1), (u.Outcome.Kind, u.SpeaksFor, u.SpeaksForPossible)); var placed = u.ReachedFrom.Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject).ToList();
        Assert.Equal(2, placed.Count); var filled = Assert.Single(u.StartsNotOneNpc!); Assert.Equal((AccessStartFill.LevelledList, true), (filled.Fill, placed.Contains(filled.Subject))); Assert.NotEqual(guard.Key.ToString(), filled.Subject);
    }

    // a user by the records who starts in the room was judged with it: what the door shows is not that user's way. It stays clear, and beside it stands how far the check got from the user's start
    [Theory]
    [InlineData("shut in", AccessStartGap.NoWayFound, "no way to {0} was found from there.")]
    [InlineData("in a solid", AccessStartGap.NoPlaceForSure, "the check found a usable starting point there only when it treated uncertain places as open, so no way to {0} was confirmed from it.")]
    [InlineData("off the floor", AccessStartGap.NoPlace, "no usable starting point was found there, so no way to {0} was measured from it.")]
    [InlineData("free", null, null)]
    [InlineData("shut in, with a walk of its own", null, null)]
    public void A_user_who_starts_in_the_room_and_does_not_get_there_is_said_beside_the_clear_way(string how, AccessStartGap? gap, string? then)
    {
        var (s, hall, _, chair) = Empty("Ws5"); using var _s = s; var m = s.F.Master; var its = s.Linked(hall, chair.Key, person: true); var at = new Vector2(800, 100);
        its.Placed.Placement!.Position = new(at.X, at.Y, how == "off the floor" ? 1500 : 0);
        if (how == "in a solid") m.Solid(hall, new Vector3(at.X, at.Y, 60), new Vector3(120, 120, 60));
        else if (how.StartsWith("shut in", StringComparison.Ordinal)) foreach (var (a, b) in new[] { (new Vector2(-80, -80), new Vector2(80, -80)), (new(80, -80), new(80, 80)), (new(80, 80), new(-80, 80)), (new(-80, 80), new(-80, -80)) }) m.Wall(hall, at + a, at + b);
        if (how.EndsWith("of its own", StringComparison.Ordinal)) { var to = new PackageTargetSpecificReference(); to.Reference.SetTo(chair.Key); its.Act.Data[1] = new PackageDataTarget { Name = "Chair", Target = to }; }
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        var r = AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]))))!; var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.Accessible, true, 0), (u.Outcome.Kind, u.Outcome.UsersNotJudged is null, u.Repairs.Count)); string actor = its.Placed.FormKey.ToString();
        Assert.Equal(how.EndsWith("of its own", StringComparison.Ordinal), r.Uses.Any(x => x.Use.Target == u.Use.Target && x.Use.ActorOrClass == actor));
        var j = AccessJoinFile.Read(AccessJoinFile.Write(AccessOnlyCreaturesTests.Saved(r))).Saved!.Join; var one = (j.ClearInRoom ?? []).SingleOrDefault(c => c.Use == u.Use);
        if (gap is null) { Assert.Null(u.UsersNotReaching); Assert.Null(one?.NotReaching); return; }
        Assert.NotNull(u.UsersNotReaching); var user = Assert.Single(u.UsersNotReaching); Assert.Equal((actor, gap), (user.Actor, (AccessStartGap?)user.Gap)); Assert.Null(user.Fill);
        string chairs = u.TargetName is { } plain ? $"{plain} ({u.Use.Target})" : u.Use.Target;
        Assert.EndsWith($"The records identify {user.Name} as a user of {chairs}. {user.Name} starts in this room, and {string.Format(then!, chairs)}", u.Headline, StringComparison.Ordinal);
        Assert.Equal([actor], one?.NotReaching); Assert.True(one!.IsOpen); Assert.Empty(j.Warnings);
        Assert.Contains("measured clear from the starts in its room, while no way was confirmed for a user who starts in the room; it is listed with that limit.", j.Words!.KeepAccess, StringComparison.Ordinal);
    }

    // the door gets there and the guard does not, who is shut in or stands in a solid: the guard is counted among those the use is judged for, and never among those who get there
    [Theory]
    [InlineData("shut in", AccessStartGap.NoWayFound)]
    [InlineData("in a solid", AccessStartGap.NoPlaceForSure)]
    [InlineData("off the floor", AccessStartGap.NoPlace)]
    public void An_NPC_of_the_room_who_does_not_get_there_is_saved_as_that_and_not_counted(string how, AccessStartGap gap)
    {
        var (s, hall, den, chair) = Empty("Ws3"); using var _s = s; var m = s.F.Master; var (guard, _) = s.F.Npc("Guard"); var at = new Vector2(800, 100); var put = m.Actor(hall, guard, new(at.X, at.Y, how == "off the floor" ? 1500 : 0)); s.Linked(den, chair.Key, person: true);
        if (how == "in a solid") m.Solid(hall, new Vector3(at.X, at.Y, 60), new Vector3(120, 120, 60));
        else if (how == "shut in") foreach (var (a, b) in new[] { (new Vector2(-80, -80), new Vector2(80, -80)), (new(80, -80), new(80, 80)), (new(80, 80), new(-80, 80)), (new(-80, 80), new(-80, -80)) }) m.Wall(hall, at + a, at + b);
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16));
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])); var u = AccessJson.Read<AccessCheckResult>(AccessJson.Write(r))!.Uses.Single(x => x.Use == Of(r, chair).Use);
        Assert.Equal((AccessOutcomeKind.Accessible, (int?)1), (u.Outcome.Kind, u.SpeaksFor)); Assert.All(u.ReachedFrom, x => Assert.Equal(AccessStartKind.DoorArrival, x.Kind));
        Assert.NotNull(u.NotReachedFrom); Assert.Equal(new AccessStartNotReaching(AccessStartKind.PlacedActor, put.Key.ToString(), gap), Assert.Single(u.NotReachedFrom!)); Assert.StartsWith("The approach is clear from a door of this room. It was not shown to be clear for the NPC who starts in it. The records identify", u.Headline, StringComparison.Ordinal);
    }
}
