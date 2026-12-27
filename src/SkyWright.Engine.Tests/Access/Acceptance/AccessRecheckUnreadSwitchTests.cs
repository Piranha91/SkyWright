using System.Numerics;
using System.Text.Json.Nodes;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A wall of a mod closes the hall between the guest and the chair. A fix beside the mod then takes the wall into another room, where it hangs on a switch no plugin places; or deletes it; or leaves
/// it where it is. The way to the chair is measured open in the first two, and only the deleted wall is shown to be gone. The three are told apart by the later scan itself, which is given the earlier result, and by
/// a recheck of the saved join against the later result read back from its file, which holds no answers of its own.</summary>
public class AccessRecheckUnreadSwitchTests
{
    public const string Fresh = "fresh", Reopened = "reopened";

    sealed record Asked(RowStatus Row, WarningRecheck Warning, string Wall, string Switch, string Chair);

    /// <summary>The recheck of the wall's row and of its warning. <paramref name="moved"/>: the wall is the game's own and the mod moved it into the hall. <paramref name="old"/>: the later result was saved before results said which switches were not read.
    /// <paramref name="kept"/>: the answer such a file still holds for the row.</summary>
    static Asked Ask(string wall, string path, bool moved = false, bool old = false, RowStatus? kept = null, bool capitals = false)
    {
        using var s = new Scene("Aru"); var m = s.F.Master; var hall = s.BuildHall(); var attic = RealShapes.Plain(s, "Attic");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod"); Vector3 across = new(576, 256, 0), size = new(16, 512, 256);
        FixtureRef w;
        if (moved) { w = m.Solid(hall, across with { Z = -2000 }, size); mod.Move(w, across); } else w = mod.Solid(hall, across, size);
        var fix = s.F.Plugin("Fix", m, mod); s.NotSelected.Add(fix); var gone = new FormKey(m.Key, 0xDEAD);
        if (wall == "deleted") fix.Remove(w);
        if (wall == "unread switch")
        {
            var up = w with { Room = attic }; fix.Move(up, new Vector3(256, 256, 0));
            var to = new EnableParent(); to.Reference.SetTo(gone);
            fix.Cell(attic).Temporary.OfType<PlacedObject>().Single(x => x.FormKey == w.Key).EnableParent = to;
        }
        FixturePlugin[] order = [m, mod], then = [m, mod, fix];
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, order)); var was = before.Uses.Single(u => u.Use.Target == chair.Key.ToString());
        // the premises: the wall alone made the loss, and the later scan measures the way open wherever the wall is not in the hall
        Assert.Equal((AccessOutcomeKind.Lost, w.Key.ToString()), (was.Outcome.Kind, Assert.Single(Assert.Single(was.Repairs, r => r.Strength == RepairStrength.Proved).Units).FormKey));
        // the earlier result as another load order spells its plugins: the uses, their repairs and the measurements, and not the setup it ran on
        if (capitals)
        {
            // a key is written with its extension in small letters whatever a file says, so the name alone is in capitals
            static string Capitals(string file) => Path.GetFileNameWithoutExtension(file).ToUpperInvariant() + Path.GetExtension(file);
            var spelled = JsonNode.Parse(AccessJson.Write(before))!.AsObject();
            foreach (string part in new[] { "uses", "measurements" })
                spelled[part] = JsonNode.Parse(spelled[part]!.ToJsonString().Replace(":" + m.FileName, ":" + Capitals(m.FileName)).Replace(":" + mod.FileName, ":" + Capitals(mod.FileName)));
            // a measurement names the configuration it ran on by a key, which stays the run's own
            foreach (var (now, own) in spelled["measurements"]!.AsArray().Zip(JsonNode.Parse(AccessJson.Write(before))!["measurements"]!.AsArray())) now!["configurationKey"] = own!["configurationKey"]!.DeepClone();
            before = AccessJson.Read<AccessCheckResult>(spelled.ToJsonString()); var again = before.Uses.Single(u => string.Equals(u.Use.Target, was.Use.Target, StringComparison.OrdinalIgnoreCase));
            Assert.NotEqual(was.Use.Target, again.Use.Target); var proof = new AccessRepairCheck(before).Of(again); Assert.True(proof.Proved.Count == 1, string.Join(" ", proof.Unusable.Select(x => x.Said(again.Use.Target))));
        }
        var input = s.Input(Cal.Test, then, baseResult: before); var after = NpcAccessCheck.Run(input); var view = input.Scenes!.Build(AccessArms.Combined, []).View!;
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!));
        Assert.Equal(wall == "in the hall" ? AccessOutcomeKind.Lost : AccessOutcomeKind.Accessible, after.Uses.Single(u => u.Use.Equals(was.Use)).Outcome.Kind);
        Assert.Equal(wall switch { "deleted" => AccessAtLoad.Deleted, "in the hall" => AccessAtLoad.On, _ => AccessAtLoad.NotDecided }, view.AtLoad(w.Key));
        var join = AccessJson.Read<AccessJoinResult>(AccessJson.Write(AccessJoin.Join(Scene.Receipt(before), Scene.Receipt(new AccessCheckResult(AccessCheckKind.PlayerAccess, true, before.Configuration, [], [], [])), [])));
        if (path == Reopened) after = after with { BaseAnswers = [] };
        if (kept is not null) after = after with { BaseAnswers = [.. after.BaseAnswers.Select(x => x with { Status = kept })] };
        var file = JsonNode.Parse(AccessJson.Write(after))!.AsObject(); if (old) file.Remove("switchesNotRead");
        after = AccessJson.Read<AccessCheckResult>(file.ToJsonString());
        var row = Assert.Single(join.Rows); var r = AccessRecheck.Of(join, after, null);
        Assert.Equal((null, path == Reopened ? 1 : 0), (r.Refusal, r.Unanswered));
        return new(r.Rows[row.Identity], Assert.Single(r.Warnings), s.Name(w), gone.ToString(), view.Name(chair.Key));
    }

    const string OpenButNotKnown = "The way was measured open, and whether that object stands in it is not known.",
                 NotKnown = "Whether {wall} is there when the room loads is not known: it is switched on and off by {switch}, which is placed by no plugin of this load order.";

    static string? Said(string? template, Asked a) => template?.Replace("{wall}", a.Wall).Replace("{switch}", a.Switch);

    [Theory]
    [InlineData("unread switch", Fresh, CauseStatus.NotMeasured)] [InlineData("unread switch", Reopened, CauseStatus.NotMeasured)]
    [InlineData("deleted", Fresh, CauseStatus.Cleared)] [InlineData("deleted", Reopened, CauseStatus.Cleared)]
    [InlineData("in the hall", Fresh, CauseStatus.StillBlocks)] [InlineData("in the hall", Reopened, CauseStatus.StillBlocks)]
    public void What_is_said_of_the_wall(string wall, string path, CauseStatus cause) => Assert.Equal(cause, Ask(wall, path).Row.Cause);

    [Theory]
    [InlineData("unread switch", Fresh, UseStatus.NotMeasured)] [InlineData("unread switch", Reopened, UseStatus.NotMeasured)]
    [InlineData("deleted", Fresh, UseStatus.WorksAgain)] [InlineData("deleted", Reopened, UseStatus.WorksAgain)]
    [InlineData("in the hall", Fresh, UseStatus.StillOutOfReach)] [InlineData("in the hall", Reopened, UseStatus.StillOutOfReach)]
    public void What_is_said_of_the_chair(string wall, string path, UseStatus use) => Assert.Equal(use, Ask(wall, path).Row.Use);

    [Theory]
    [InlineData("unread switch", Fresh, NotKnown)] [InlineData("unread switch", Reopened, NotKnown)]
    [InlineData("deleted", Fresh, null)] [InlineData("deleted", Reopened, null)] [InlineData("in the hall", Fresh, null)] [InlineData("in the hall", Reopened, null)]
    public void Why_the_wall_is_not_known_names_it_and_its_switch(string wall, string path, string? why) { var a = Ask(wall, path); Assert.Equal(Said(why, a), a.Row.CauseWhy); }

    [Theory]
    [InlineData("unread switch", Fresh, OpenButNotKnown)] [InlineData("unread switch", Reopened, OpenButNotKnown)]
    [InlineData("deleted", Fresh, null)] [InlineData("deleted", Reopened, null)]
    [InlineData("in the hall", Fresh, "it now stops at OnTheWay")] [InlineData("in the hall", Reopened, "it now stops at OnTheWay")]
    public void Why_the_chair_is_or_is_not_within_reach(string wall, string path, string? why) => Assert.Equal(why, Ask(wall, path).Row.UseWhy);

    [Theory]
    [InlineData("unread switch", Fresh, false, 0, 0, 1)] [InlineData("unread switch", Reopened, false, 0, 0, 1)]
    [InlineData("deleted", Fresh, true, 1, 0, 0)] [InlineData("deleted", Reopened, true, 1, 0, 0)]
    [InlineData("in the hall", Fresh, false, 0, 1, 0)] [InlineData("in the hall", Reopened, false, 0, 1, 0)]
    public void The_warning_counts_its_uses_by_what_is_known(string wall, string path, bool cleared, int again, int still, int notMeasured)
    {
        var w = Ask(wall, path).Warning;
        Assert.Equal((cleared, again, still, notMeasured), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured));
    }

    [Theory]
    [InlineData("unread switch", Fresh, OpenButNotKnown + " " + NotKnown)] [InlineData("unread switch", Reopened, OpenButNotKnown + " " + NotKnown)]
    [InlineData("deleted", Fresh, " no longer blocks this interaction. It is clear again.")] [InlineData("deleted", Reopened, " no longer blocks this interaction. It is clear again.")]
    [InlineData("in the hall", Fresh, " still blocks this interaction. Still blocked: ")] [InlineData("in the hall", Reopened, " still blocks this interaction. Still blocked: ")]
    public void The_warnings_words_say_which_of_the_three_it_is(string wall, string path, string words)
    {
        var a = Ask(wall, path);
        // a warning's words name an object by its editor id alone, and one that no plugin places by the mod whose number it has
        string said = words.Replace("{wall}", a.Wall[..a.Wall.IndexOf(" (", StringComparison.Ordinal)]).Replace("{switch}", "an object from " + a.Switch[(a.Switch.IndexOf(':') + 1)..]);
        Assert.Contains(said, a.Warning.Words, StringComparison.Ordinal);
        Assert.Equal(wall == "deleted", a.Warning.Words.Contains("clear again", StringComparison.Ordinal));
    }

    /// <summary>The earlier result spells the plugins in capitals and the later scan does not: the later scan finds the chair and the wall it had named, in its own answers and in the recheck of a file that holds none.</summary>
    [Theory]
    [InlineData("unread switch", Fresh, CauseStatus.NotMeasured, UseStatus.NotMeasured, NotKnown)] [InlineData("unread switch", Reopened, CauseStatus.NotMeasured, UseStatus.NotMeasured, NotKnown)]
    [InlineData("deleted", Fresh, CauseStatus.Cleared, UseStatus.WorksAgain, null)] [InlineData("deleted", Reopened, CauseStatus.Cleared, UseStatus.WorksAgain, null)]
    [InlineData("in the hall", Fresh, CauseStatus.StillBlocks, UseStatus.StillOutOfReach, null)] [InlineData("in the hall", Reopened, CauseStatus.StillBlocks, UseStatus.StillOutOfReach, null)]
    public void The_answer_is_the_same_where_the_earlier_result_spells_the_plugins_in_capitals(string wall, string path, CauseStatus cause, UseStatus use, string? why)
    {
        var a = Ask(wall, path, capitals: true);
        Assert.Equal((cause, use, Said(why, a)), (a.Row.Cause, a.Row.Use, a.Row.CauseWhy));
    }

    /// <summary>What the later scan read of the wall names it as the later scan's plugins are spelled (above). Where the later result says nothing of the wall, it is named from the earlier result, as that one spells it.</summary>
    [Fact]
    public void A_wall_only_the_earlier_result_names_keeps_that_results_spelling()
    {
        var a = Ask("unread switch", Reopened, old: true, capitals: true); Assert.EndsWith(":AruMod.esp)", a.Wall);
        Assert.Equal(OldFile(a with { Wall = a.Wall.Replace(":AruMod.esp)", ":ARUMOD.esp)", StringComparison.Ordinal) }), a.Row.CauseWhy);
    }

    /// <summary>A wall of the game's own that the mod moved into the hall is as unknown on an unread switch as one the mod placed.</summary>
    [Theory]
    [InlineData(Fresh)] [InlineData(Reopened)]
    public void A_wall_the_mod_had_moved_is_not_known_either(string path)
    {
        var a = Ask("unread switch", path, moved: true);
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, Said(NotKnown, a)), (a.Row.Cause, a.Row.Use, a.Row.CauseWhy));
    }

    /// <summary>A later result saved before results said which switches were not read cannot tell a deleted wall from one on such a switch, so it repairs neither, and says so; a wall it measured to block still blocks.</summary>
    [Theory]
    [InlineData("unread switch", "NotMeasured, NotMeasured")] [InlineData("deleted", "NotMeasured, NotMeasured")] [InlineData("in the hall", "StillBlocks, StillOutOfReach")]
    public void An_older_result_that_does_not_say_which_switches_were_read_repairs_nothing(string wall, string said)
    {
        var a = Ask(wall, Reopened, old: true);
        Assert.Equal(said, $"{a.Row.Cause}, {a.Row.Use}");
        Assert.Equal(wall == "in the hall" ? null : OldFile(a), a.Row.CauseWhy);
    }

    static string OldFile(Asked a) => $"Whether {a.Wall} is there when the room loads is not known: that result does not say which switches could not be read. Scan again to find out.";

    /// <summary>The same older file with the answer it was saved with, which called the wall no longer in the way because the way was measured open. The file is still read, since what it measured to block still blocks; only its
    /// word that the chair works again is not repeated.</summary>
    [Theory]
    [InlineData("unread switch", false)] [InlineData("unread switch", true)] [InlineData("deleted", false)]
    public void An_older_files_own_word_that_the_chair_works_again_is_not_repeated(string wall, bool moved)
    {
        var a = Ask(wall, Fresh, moved, old: true, kept: new(CauseStatus.Cleared, UseStatus.WorksAgain));
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, OpenButNotKnown, OldFile(a)), (a.Row.Cause, a.Row.Use, a.Row.UseWhy, a.Row.CauseWhy));
        Assert.Equal((false, 0, 0, 1), (a.Warning.Cleared, a.Warning.UsesWorkAgain, a.Warning.UsesStillOut, a.Warning.UsesNotMeasured));
    }

    [Fact]
    public void An_older_files_own_word_that_the_wall_still_blocks_stands()
    {
        var saved = new RowStatus(CauseStatus.StillBlocks, UseStatus.StillOutOfReach, "it now stops at OnTheWay") { LastFailingStep = AccessStep.OnTheWay };
        var a = Ask("in the hall", Fresh, old: true, kept: saved);
        Assert.Equal(saved, a.Row); Assert.Equal((false, 0, 1, 0), (a.Warning.Cleared, a.Warning.UsesWorkAgain, a.Warning.UsesStillOut, a.Warning.UsesNotMeasured));
    }
}
