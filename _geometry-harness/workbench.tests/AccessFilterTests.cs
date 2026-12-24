using System.Windows;
using System.Windows.Controls;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The room and check boxes above the access warnings: what they offer, what the list draws under them, and the
/// counts that follow.</summary>
[Collection("Shell")]
public sealed class AccessFilterTests : IDisposable
{
    const string I = "C:/Instance", P = "Default";
    static readonly HashSet<string> Nothing = [];
    static readonly DateTimeOffset When = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    readonly string _dir = Path.Combine(Path.GetTempPath(), "access-filter-" + Guid.NewGuid().ToString("N"));
    DecisionStore Store() => new(Path.Combine(_dir, DecisionStore.FileName));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static AccessView View() => AccessRows.Of(AccessSaved.TwoRooms());
    static List<string?> Warnings(IEnumerable<AccessLine> lines) => lines.Where(l => l.Kind == AccessLineKind.Warning).Select(l => l.Finding).ToList();
    static AccessWarningRow Shared(AccessView v) => v.Warnings.Single(w => w.Impacts.Select(i => i.Cell).Distinct().Count() == 2);

    [Fact]
    public void The_room_box_offers_every_room_with_an_interaction_by_name_and_the_check_box_only_when_two_checks_ran()
    {
        var v = View();
        var rooms = AccessTally.Rooms(v);
        Assert.Equal(AccessFilter.AllRooms, rooms[0].Words);
        Assert.Null(rooms[0].Key);
        Assert.Equal(new[] { AccessSaved.Hall, AccessSaved.Cellar }.Order(), rooms.Skip(1).Select(r => r.Key).Order());
        Assert.Equal(["Great Cellar", "Great Hall"], rooms.Skip(1).Select(r => r.Words));                    // in the names' order
        Assert.Empty(AccessTally.Checks(v));                                                                 // one check: nothing to choose
        Assert.Equal([(null, AccessFilter.AllChecks), (AccessKinds.NpcCheckId, AccessFilter.NpcsOnly), (AccessKinds.PlayerCheckId, AccessFilter.PlayerOnly)],
                     AccessTally.Checks(AccessRows.Of(AccessSaved.Both())).Select(c => (c.Key, c.Words)));
        // one room, or a result with no count: no box
        Assert.Empty(AccessTally.Rooms(AccessRows.Of(AccessSaved.NpcOnly())));
        Assert.Empty(AccessTally.Rooms(AccessRows.Missing("no joined file")));
    }

    [Fact]
    public void Two_rooms_of_one_name_are_told_apart()
    {
        var rooms = AccessTally.Rooms(AccessRows.Of(AccessSaved.TwoRooms(sameName: true))).Skip(1).ToList();
        Assert.Equal(2, rooms.Select(r => r.Words).Distinct().Count());
        Assert.All(rooms, r => { Assert.StartsWith("Great Hall", r.Words); Assert.Contains(r.Key!, r.Words); });
    }

    [Fact]
    public void Under_a_room_the_list_draws_that_rooms_interactions_and_the_count_above_it_is_of_them()
    {
        var v = View();
        var shared = Shared(v);
        Assert.Equal(2, Warnings(AccessLines.Of(v, Nothing)).Count);
        var filter = new AccessFilter(AccessSaved.Cellar, null);
        var lines = AccessLines.Of(v, Nothing, null, filter);
        Assert.Equal([shared.FindingId], Warnings(lines));
        Assert.All(lines.Where(l => l.Kind == AccessLineKind.Interaction), l => Assert.Equal(AccessSaved.Cellar, l.Cell));
        Assert.Single(lines, l => l.Kind == AccessLineKind.Interaction && l.Finding == shared.FindingId);
        var part = AccessTally.Filter(v, AccessSaved.Cellar, null);
        var said = lines.Select(l => l.Text).ToList();
        Assert.Contains(part.CountWords, said);
        Assert.DoesNotContain(AccessTally.CountWords(v), said);
        Assert.Equal((1, 1, 1), (part.Counts!.Warnings, part.Counts.Interactions, part.Counts.OutsideFilter));
        // what is measured clear is a number of the whole scan, so it is not said beside a part of the list
        Assert.Contains(v.Words!.KeepAccess, AccessLines.Of(v, Nothing).Select(l => l.Text));
        Assert.DoesNotContain(v.Words.KeepAccess, said);
    }

    [Fact]
    public void Under_a_room_only_that_rooms_interactions_not_settled_are_counted_and_explained()
    {
        var v = View();
        Assert.Contains(AccessLines.Of(v, Nothing), l => l.Text.StartsWith("2 NPC interactions could not be settled", StringComparison.Ordinal));
        var cellar = AccessLines.Of(v, Nothing, null, new(AccessSaved.Cellar, null)).Select(l => l.Text).ToList();
        Assert.Contains(cellar, t => t.StartsWith("1 NPC interaction could not be settled, for 1 reason", StringComparison.Ordinal));
        Assert.Single(v.NotSettled, g => cellar.Contains(g.Words.Text));
    }

    [Fact]
    public void Under_a_check_only_that_checks_interactions_not_settled_are_counted()
    {
        AccessCheckFile Checked(AccessCheckKind kind, params AccessUse[] open) => AccessSaved.File(kind,
            open.Aggregate(new ResultBuilder(kind, AccessSaved.Config()), (r, use) => r.NotAssessedAt(use, ResultBuilder.First(kind))).Build());
        var v = AccessRows.Of(AccessJoinStep.Make(Checked(AccessCheckKind.NpcAccess, ResultBuilder.Npc("000A01"), ResultBuilder.Npc("000A02")),
                                                  Checked(AccessCheckKind.PlayerAccess, ResultBuilder.Player("000A03")), []));
        string? Said(string? check) => AccessTally.NotSettled(v, new(null, check)).Words;
        Assert.StartsWith("3 interactions could not be settled", Said(null));
        Assert.StartsWith("2 interactions could not be settled", Said(AccessKinds.NpcCheckId));
        Assert.StartsWith("1 interaction could not be settled", Said(AccessKinds.PlayerCheckId));
    }

    [Fact]
    public void Under_a_check_a_warning_of_both_checks_lists_that_checks_interactions_only()
    {
        var v = AccessRows.Of(AccessSaved.Both());
        var lines = AccessLines.Of(v, Nothing, null, new(null, AccessKinds.PlayerCheckId));
        var line = Assert.Single(lines, l => l.Kind == AccessLineKind.Warning);
        Assert.Single(lines, l => l.Kind == AccessLineKind.Interaction && l.Finding == line.Finding);
        Assert.Contains(AccessTally.Filter(v, null, AccessKinds.PlayerCheckId).CountWords, lines.Select(l => l.Text));
    }

    [Fact]
    public void A_decision_that_differs_between_the_rooms_is_said_for_the_part_shown_and_for_the_whole_warning()
    {
        var w = Shared(View());
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        var cellar = w.Impacts.Single(i => i.Cell == AccessSaved.Cellar);
        string? Said(AccessFilter f) => AccessLines.Of(View(), Nothing, x => AccessWarningDecisions.Words(AccessWarningDecisions.StandingOf(Store(), I, P, x)), f)
            .SingleOrDefault(l => l.Kind == AccessLineKind.Decision && l.Finding == w.FindingId)?.Text.Replace("Your decision: ", "");
        // decided alike: the filter changes nothing
        Assert.Equal("intentional", Said(AccessFilter.None));
        Assert.Equal("intentional", Said(new(AccessSaved.Cellar, null)));
        // the interaction in the cellar decided otherwise: under the cellar its own word, and that the whole warning is mixed
        var one = w.Members.Single(m => cellar.Members.Contains(m.Identity));
        Store().Put(Store().FindExact(I, P, one.Identity)! with { Verdict = "real problem", Group = null });
        Assert.Equal("mixed: 1 real problem, 1 intentional", Said(AccessFilter.None));
        Assert.Equal("real problem — the whole warning: mixed: 1 real problem, 1 intentional", Said(new(AccessSaved.Cellar, null)));
        Assert.Equal("intentional — the whole warning: mixed: 1 real problem, 1 intentional", Said(new(AccessSaved.Hall, null)));
    }

    [Fact]
    public void The_words_before_the_boxes_fit_the_boxes_that_are_there()
    {
        Assert.Equal(("Access warnings in", ""), AccessFilter.BoxWords(rooms: true, checks: false));
        Assert.Equal(("Access warnings for", ""), AccessFilter.BoxWords(rooms: false, checks: true));
        Assert.Equal(("Access warnings in", "for"), AccessFilter.BoxWords(rooms: true, checks: true));
    }

    [Fact]
    public void Choosing_a_room_in_the_window_redraws_the_list_and_the_line_above_it_says_what_is_left_out()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.TwoRooms()), playerRan: false);
        using var one = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.NpcOnly()), playerRan: false);
        var whole = AccessSaved.Open(f).In(ReportMode.LoadOrder);
        var oneRoom = AccessSaved.Open(one).In(ReportMode.LoadOrder);
        T Field<T>(string name) where T : class =>
            (T)typeof(Shell).GetField(name, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = (Shell.Bundle, Shell.Ranked, Shell.Findings);
            var list = Field<ListBox>("ConflictList");
            string shared = Shared(whole.Access!).FindingId;
            int Drawn() => list.Items.OfType<ListBoxItem>().Count(i => i.Tag is AccessLine { Kind: AccessLineKind.Warning });
            try
            {
                Shell.Bundle = whole; Shell.Ranked = []; Shell.Findings = [];
                Shell.FillConflicts();
                var room = Field<ComboBox>("AccessRoomBox"); var check = Field<ComboBox>("AccessCheckBox");
                Assert.Equal((Visibility.Visible, Visibility.Collapsed, 3, 2), (room.Visibility, check.Visibility, room.Items.Count, Drawn()));
                var all = Shell.AccountNow()!;
                room.SelectedIndex = 1;                                                                   // Great Cellar
                Assert.Equal((AccessSaved.Cellar, 1), (Shell.AccessShown.Cell, Drawn()));
                // a decision covers the whole warning, so the menu says so while the box hides some of its interactions
                List<string> Menu() => list.Items.OfType<ListBoxItem>().Single(i => i.Tag is AccessLine { Kind: AccessLineKind.Warning } l && l.Finding == shared)
                                           .ContextMenu!.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();
                Assert.All(Menu(), h => Assert.EndsWith(" (all 2 interactions of this warning)", h));
                room.SelectedIndex = 0;
                Assert.All(Menu(), h => Assert.DoesNotContain("(", h));
                room.SelectedIndex = 1;
                var now = Shell.AccountNow()!;
                Assert.Equal((all.Found, all.Listed - 1, 1), (now.Found, now.Listed, now.OutsideFilter));   // the Start tab's number stays
                Assert.NotNull(Shell.ListedLine(now));
                Assert.Contains("1 access warning outside the room chosen above the list (choose \"All rooms\" to list it)", Shell.ListedWhy(now));
                // results without that room: the choice is let go, so nothing is hidden by a box that is not there
                Shell.Bundle = oneRoom;
                Shell.FillConflicts();
                Assert.Equal((AccessFilter.None, Visibility.Collapsed, 3), (Shell.AccessShown, room.Visibility, Drawn()));
            }
            catch (Exception ex) { failed = ex; }
            finally { (Shell.Bundle, Shell.Ranked, Shell.Findings) = before; Shell.FillConflicts(); }
        });
        Assert.True(failed is null, "the filter in the window: " + failed);
    }
}
