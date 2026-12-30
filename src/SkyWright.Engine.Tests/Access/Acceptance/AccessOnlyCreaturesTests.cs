using System.Numerics;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A use of an object only animals or monsters are sent to has a kind of its own: no walk of the room's NPCs is measured for it, it is in no count of theirs, and who is sent there is saved with it. An object with a
/// person among those sent, or with one of them unread, is judged as before, whoever stands in the room.</summary>
public class AccessOnlyCreaturesTests
{
    internal static readonly AccessObjectUsers Skeevers = new(AccessUsersKind.CreaturesOnly, [new("000F01:Us.esm", "Skeever", AccessUserTie.DefaultPackageList, AccessUserWay.Link)]);

    /// <summary>A hall with a guest and a chair, whose way a mod's wall closes.</summary>
    static (Scene S, FixtureRef Chair, FixturePlugin Mod) Hall(string prefix)
    {
        var s = new Scene(prefix); var m = s.F.Master; var hall = s.BuildHall(); var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod"); mod.Solid(hall, new Vector3(576, 256, 0), new Vector3(16, 512, 256));
        return (s, chair, mod);
    }

    static AccessCheckResult Check(Scene s, FixtureRef chair, AccessObjectUsers? sent, FixturePlugin mod, AccessCheckResult? than = null)
    {
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = sent } : u;
        return NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod], baseResult: than));
    }

    static AccessUseResult Of(AccessCheckResult r, FixtureRef chair) => r.Uses.Single(u => u.Use.Target == chair.Key.ToString());
    internal static AccessJoinSaved Saved(AccessCheckResult r) => AccessJoinStep.Make(
        new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ReceiptId = "receipt", Program = "probe", ProgramSha256 = "11", ResultPath = "evidence/access.json", ResultSha256 = "aa", ResultText = AccessJson.Write(r) },
        new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not run in this run, so its uses are not in this view." }, []);

    [Fact]
    public void Its_use_is_neither_lost_nor_open_and_says_who_is_sent()
    {
        var (s, chair, mod) = Hall("Oc1"); using var _s = s;
        Assert.Equal(AccessOutcomeKind.Lost, Of(Check(s, chair, null, mod), chair).Outcome.Kind);
        var r = Check(s, chair, Skeevers, mod); var u = Of(r, chair);
        Assert.Equal((AccessOutcomeKind.OnlyCreatures, null, AccessAssessment.Unassessed, Skeevers), (u.Outcome.Kind, u.Outcome.Reason, u.Assessment, u.Users));
        Assert.Null(u.Outcome.Problem()); Assert.Empty(u.Repairs); Assert.Empty(u.ReachedFrom);
        // a guest stands in the hall, and no walk was made for that person or any other
        Assert.Equal(1, Of(Check(s, chair, null, mod), chair).SpeaksFor); Assert.Equal((null, null, null, null), (u.SpeaksFor, u.SpeaksForNotRead, u.SpeaksForPossible, u.SpeaksForText)); Assert.Empty(u.NotTraced);
        var line = Assert.Single(r.Coverage);   // the hall's load door is the other use, and clear
        Assert.Equal((1, 1), (line.Judged, line.SetAside[AccessStanding.Creatures])); Assert.Empty(line.NotAssessed);
        Assert.Equal("NPC uses tried 1, settled 1, not settled 0, and left out 1 only for animals or monsters", AccessCoverage.Tried("NPC uses", AccessStanding.Outcomes(r.Uses)));
    }

    // Mzulft's marker (0F0961, no way read to its end) and Tolvald's Cave's (0F6782 and four more in 0275D8, a person read through): judged as they were, whatever stands in the room
    [Theory] [InlineData(AccessUsersKind.NotRead)] [InlineData(AccessUsersKind.People)] [InlineData(AccessUsersKind.NotNamed)]
    public void An_object_with_a_person_or_an_unread_user_is_judged_as_before(AccessUsersKind kind)
    {
        var (s, chair, mod) = Hall("Oc2"); using var _s = s;
        var u = Of(Check(s, chair, Skeevers with { Kind = kind }, mod), chair);
        Assert.Equal((AccessOutcomeKind.Lost, kind), (u.Outcome.Kind, u.Users!.Kind)); Assert.Single(u.Repairs);
        var j = AccessJson.Read<AccessJoinResult>(AccessJson.Write(Saved(Check(s, chair, Skeevers with { Kind = kind }, mod)).Join));
        Assert.Empty(j.OnlyCreatures); Assert.Null(j.Words!.OnlyCreatures); Assert.Single(j.Warnings); Assert.Equal(0, j.Totals.NpcOnlyCreatures);
    }

    [Fact]
    public void The_joined_file_lists_it_apart_and_counts_it_once()
    {
        var (s, chair, mod) = Hall("Oc3"); using var _s = s;
        var saved = Saved(Check(s, chair, Skeevers, mod)); var text = AccessJoinFile.Write(saved); var j = AccessJoinFile.Read(text).Saved!.Join;
        Assert.Equal(Skeevers, Assert.Single(j.OnlyCreatures).Users);
        Assert.Empty(j.NotLost); Assert.Empty(j.NotSettled); Assert.DoesNotContain(AccessIdentity.Use(j.OnlyCreatures[0].Use), j.KeepsAccess); Assert.Empty(j.Warnings); Assert.Equal((1, 1, 0), (j.Totals.NpcAccessible, j.Totals.NpcOnlyCreatures, j.Totals.LostUses));
        Assert.Equal("1 interaction is in none of these numbers: the records identify only animals or monsters as its users.", j.Words!.OnlyCreatures);
        Assert.Equal([AccessIdentity.Use(j.OnlyCreatures[0].Use)], Assert.Single(j.OnlyCreaturesGroups).Uses);
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        Assert.Contains("for animals or monsters only", AccessJoinFile.TotalsDisagreement(saved with { Join = saved.Join with { OnlyCreatures = [], OnlyCreaturesGroups = [] } }));
        Assert.Contains("but does not say which", AccessJoinFile.TotalsDisagreement(saved with { Join = saved.Join with { OnlyCreatures = [j.OnlyCreatures[0] with { Users = null }] } }));
        var without = JsonNode.Parse(text)!; without["join"]!.AsObject().Remove("onlyCreatures"); Assert.Null(AccessJoinFile.Read(without.ToJsonString()).Saved);
        var older = JsonNode.Parse(text)!; older["schemaVersion"] = 5; Assert.Null(AccessJoinFile.Read(older.ToJsonString()).Saved);
    }

    [Theory]
    [InlineData("clear too", "both among the interactions measured clear and as used by animals or monsters only")]
    [InlineData("another's key", "both among the interactions measured clear and as used by animals or monsters only")]
    [InlineData("not settled too", "both as not settled and as used by animals or monsters only")]
    [InlineData("no groups", "do not cover those objects")]
    [InlineData("a group of another", "do not cover those objects")]
    [InlineData("a nameless user", "but does not say which")]
    [InlineData("a person spoken for", "although no way was checked for a person")]
    public void A_file_that_lists_it_twice_or_not_in_its_sentences_is_refused(string damage, string says)
    {
        var (s, chair, mod) = Hall("Oc6"); using var _s = s; s.Chairs(chair.Room!, 1, 200, 200, 440);
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = Skeevers } : u;
        var saved = Saved(NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod]))); var j = saved.Join; var it = Assert.Single(j.OnlyCreatures); string clear = Assert.Single(j.KeepsAccess, k => k.Contains("|sit|")); var open = AccessIdentity.ParseUse(clear)!;
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        var why = NotAssessedReason.Of(NotAssessedCode.EntrySideSenseUnmeasured, ("sides", "Right"), ("target", "chair"));
        var bad = damage switch
        {
            "clear too" => j with { KeepsAccess = [.. j.KeepsAccess.Where(k => k != clear), AccessIdentity.Use(it.Use)] },
            "another's key" => j with { OnlyCreatures = [it with { Use = open }], OnlyCreaturesGroups = [j.OnlyCreaturesGroups[0] with { Uses = [clear] }] },
            "not settled too" => j with { NotSettled = [it with { Outcome = new(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), Users = null }] },
            "no groups" => j with { OnlyCreaturesGroups = [] },
            "a group of another" => j with { OnlyCreaturesGroups = [j.OnlyCreaturesGroups[0] with { Uses = [clear] }] },
            "a person spoken for" => j with { OnlyCreatures = [it with { SpeaksFor = 1, SpeaksForNotRead = 0 }] },
            _ => j with { OnlyCreatures = [it with { Users = Skeevers with { Creatures = [Skeevers.Creatures[0] with { Actor = "" }] } }] },
        };
        Assert.Contains(says, AccessJoinFile.TotalsDisagreement(saved with { Join = bad }));
    }

    [Theory]
    [InlineData(AccessUserTie.Owner, AccessUserWay.Object, "one of these animals or monsters owns it")]
    [InlineData(AccessUserTie.Package, AccessUserWay.Object, "a package of their own targets it")]
    [InlineData(AccessUserTie.AliasPackage, AccessUserWay.Object, "a package a quest gives them targets it")]
    [InlineData(AccessUserTie.DefaultPackageList, AccessUserWay.Link, "they are linked to it, and a package of their default package list targets that linked reference")]
    [InlineData(AccessUserTie.Package, AccessUserWay.Path, "a package of their own sends them along a path of linked markers that includes it")]
    public void The_sentence_names_the_record_and_the_way(AccessUserTie tie, AccessUserWay way, string says)
    {
        var (s, chair, mod) = Hall("Oc7"); using var _s = s;
        var group = Assert.Single(Saved(Check(s, chair, Skeevers with { Creatures = [new("000F01:Us.esm", "Skeever", tie, way)] }, mod)).Join.OnlyCreaturesGroups);
        Assert.StartsWith("The records identify only animals or monsters as the users of ", group.Words); Assert.EndsWith($": {says}. No person's way to it was checked.", group.Words);
    }

    // one wall closed two chairs, a fix takes the wall away, and one chair is an animal's by then: its change was not measured for it, so the warning is not repaired
    [Fact]
    public void A_warning_of_two_chairs_is_not_repaired_where_one_of_them_goes_to_animals()
    {
        var (s, chair, mod) = Hall("Oc8"); using var _s = s; var room = chair.Room!; var other = s.Chairs(room, 1, 860, 860, 440)[0];
        var wall = mod.Cell(room).Temporary.Concat(mod.Cell(room).Persistent).Single(); var fix = s.F.Plugin("Fix", s.F.Master, mod); s.NotSelected.Add(fix); fix.Remove(new FixtureRef(wall.FormKey, default, room, default, 0));
        var before = Check(s, chair, null, mod); Assert.Equal(2, before.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost));
        s.UseHook = u => u.Use.Target == chair.Key.ToString() ? u with { Users = Skeevers } : u;
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod, fix], baseResult: before));
        Assert.Equal((AccessOutcomeKind.OnlyCreatures, AccessOutcomeKind.Accessible), (Of(after, chair).Outcome.Kind, Of(after, other).Outcome.Kind));
        var r = AccessRecheck.Of(Saved(before).Join, after, null); var w = Assert.Single(r.Warnings);
        Assert.Equal((false, 1, 1), (w.Cleared, w.UsesWorkAgain, w.UsesGone)); Assert.Null(Of(after, chair).SpeaksForText); Assert.NotNull(Of(after, other).SpeaksForText);
    }

    /// <summary>Two uses, one settled and one an animal's: a counted line that says other numbers of them is refused where the result comes into the join and where a bundle is checked. One that counts fewer, each truly, is what a line of a part says.</summary>
    [Theory]
    [InlineData(1, 1, null)]
    [InlineData(1, 0, null)]
    [InlineData(0, 1, null)]
    [InlineData(2, 0, "counts 2 interactions as settled, and its interactions give 1")]
    [InlineData(0, 2, "counts 2 interactions as only for animals or monsters, and its interactions give 1")]
    [InlineData(1, 2, "counts 2 interactions as only for animals or monsters, and its interactions give 1")]
    public void A_line_of_counts_its_uses_contradict_is_refused(int settled, int creatures, string? says)
    {
        var (s, chair, mod) = Hall("Oc9"); using var _s = s; var r = Check(s, chair, Skeevers, mod); var line = Assert.Single(r.Coverage); Assert.Equal((1, 1), (line.Judged, line.SetAside[AccessStanding.Creatures]));
        var told = r with { Coverage = [line with { Judged = settled, SetAside = creatures == 0 ? new Dictionary<string, int>() : new Dictionary<string, int> { [AccessStanding.Creatures] = creatures } }] };
        var saved = Saved(told); var npc = saved.Receipts.Single(x => x.Kind == AccessCheckKind.NpcAccess);
        Assert.Equal(says is null ? AccessProgramState.Ran : AccessProgramState.Failed, npc.State);
        var whole = Saved(r); string? other = AccessJoinCheck.Disagreement(AccessJoinFile.Write(says is null ? saved : whole), saved, new Dictionary<AccessCheckKind, string?> { [AccessCheckKind.NpcAccess] = AccessJson.Write(told) }, AccessNames.None, AccessWriter.Same);
        if (says is null) { Assert.Equal((1, 1), (saved.Join.KeepsAccess.Count, saved.Join.OnlyCreatures.Count)); Assert.Null(other); return; }
        Assert.Contains(says, npc.Why); Assert.Contains(says, other); Assert.Empty(saved.Join.KeepsAccess); Assert.Empty(saved.Join.OnlyCreatures);
    }

    // a mod sends a person to an object that was an animal's: the later scan judges it, and the earlier result held no warning that could be called cleared
    [Fact]
    public void A_person_a_mod_adds_makes_it_an_NPCs_use_and_clears_nothing()
    {
        var (s, chair, mod) = Hall("Oc4"); using var _s = s;
        var before = Check(s, chair, Skeevers, mod); var after = Check(s, chair, Skeevers with { Kind = AccessUsersKind.People }, mod, than: before);
        Assert.Equal((AccessOutcomeKind.OnlyCreatures, AccessOutcomeKind.Lost), (Of(before, chair).Outcome.Kind, Of(after, chair).Outcome.Kind));
        var r = AccessRecheck.Of(Saved(before).Join, after, null);
        Assert.Null(r.Refusal); Assert.Empty(r.Rows); Assert.Empty(r.Warnings); Assert.Single(Saved(after).Join.Warnings);
    }

    // the other way round: the way of the earlier loss was not measured again, so its change is not credited with anything
    [Theory] [InlineData(true)] [InlineData(false)]
    public void An_earlier_loss_is_not_cleared_where_only_animals_are_sent_now(bool than)
    {
        var (s, chair, mod) = Hall("Oc5"); using var _s = s;
        var before = Check(s, chair, null, mod); var after = Check(s, chair, Skeevers, mod, than: than ? before : null);
        var r = AccessRecheck.Of(Saved(before).Join, after, null);
        Assert.Null(r.Refusal); var w = Assert.Single(r.Warnings); var row = Assert.Single(r.Rows).Value;
        Assert.Equal((false, 0, CauseStatus.NotMeasured, UseStatus.NoLongerPresent), (w.Cleared, w.UsesWorkAgain, row.Cause, row.Use));
        Assert.Contains("only animals or monsters", row.UseWhy);
    }
}
