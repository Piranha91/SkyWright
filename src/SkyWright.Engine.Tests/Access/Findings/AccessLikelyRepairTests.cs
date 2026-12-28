using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>What the findings make of a repair that is likely and not proved, on hand-built results: it is an alternative, named as likely in a list of its own, and it never takes the place of a proved one.</summary>
public class AccessLikelyRepairTests
{
    static readonly RepairUnit A = Ref("000B01"), B = Ref("000B02"), C = Ref("000B03");
    static AccessUse Chair(int i) => Npc($"000A{i:00}");
    static Rep Likely(params RepairUnit[] units) => new(units, Likely: true);
    static string Names(IEnumerable<RepairUnit> units) => string.Join("+", units.Select(u => u.Identity == A.Identity ? "A" : u.Identity == B.Identity ? "B" : u.Identity == C.Identity ? "C" : "?").Order(StringComparer.Ordinal));
    static string Name(AccessRow r) => r.Cause == AccessIdentity.UnknownCause ? "unknown" : r.Cause == A.Cause ? "A" : r.Cause == B.Cause ? "B" : r.Cause == C.Cause ? "C" : "?";

    /// <summary>Every warning in one line: its shape, its proved changes, its uses, its likely repairs.</summary>
    static IEnumerable<string> Say(AccessFindings f) => f.Findings.Select(x => $"{x.Shape} {Names(x.Units)} for {string.Join(",", x.Impacts.Select(i => i.Use.Target[4..6]))}; likely {(x.LikelyRepairs is { } l ? string.Join(",", l.Select(r => Names(r.Units))) : "none")}").Order(StringComparer.Ordinal);
    static IEnumerable<string> Rows(AccessFindings f) => f.Rows.Select(r => $"{r.Use.Target[4..6]} {Name(r)}{(r.Likely is null ? "" : " likely")}{(r.ProvedTogether is { } all ? $" proved as {string.Join(" or ", all.Select(Names))}" : "")}{(r.FindingId is null ? " in no warning" : "")}").Order(StringComparer.Ordinal);

    static AccessJoinResult Join(AccessCheckResult r) => AccessJson.Read<AccessJoinResult>(AccessJson.Write(AccessJoin.Join(Receipt(r), Receipt(Players().Build()), [])));

    /// <summary>The findings. Asserted of every one: each id is there once, also after the result was saved and read and after the checks were joined, which hold the same warnings and rows; each lost use of
    /// these results is in one place, one warning or none; and a warning has rows for the uses it lists and for no other.</summary>
    static AccessFindings Of(AccessCheckResult r)
    {
        var f = AccessCauses.Findings([r]);
        static void Once(IEnumerable<string> ids) { var l = ids.ToList(); Assert.Equal(l.Count, l.Distinct(StringComparer.Ordinal).Count()); }
        Once(f.Findings.Select(x => x.FindingId)); Once(f.Rows.Select(x => x.Identity));
        Assert.Equal(Dump(f), Dump(AccessCauses.Findings([AccessJson.Read<AccessCheckResult>(AccessJson.Write(r))])));
        var join = Join(r);
        Assert.Equal(Dump(f), Dump(new AccessFindings(join.Warnings, join.Rows)));
        LossPlaces.Check(f, r);
        Assert.All(r.Uses.Where(AccessCauses.IsLoss), u => Assert.Single(f.Rows.Where(x => x.Use.Equals(u.Use)).Select(x => x.FindingId).Distinct()));
        Assert.All(f.Findings, x => Assert.Equal(x.Impacts.Select(i => AccessIdentity.Use(i.Use)).Order(), f.Rows.Where(w => w.FindingId == x.FindingId).Select(w => AccessIdentity.Use(w.Use)).Distinct().Order()));
        return f;
    }

    /// <summary>One change proved, another likely: the proved one alone is the warning's, the likely one stands beside it with its reason. Both proved: both are the warning's and nothing is likely.</summary>
    [Fact]
    public void Only_the_proved_change_is_the_warnings_and_the_likely_one_is_listed_apart_with_its_reason()
    {
        var f = Of(Npcs().Lost(Chair(1), R(A), Likely(B)).Build());
        Assert.Equal(["Alternatives A for 01; likely B"], Say(f)); Assert.Equal(["01 A", "01 B likely"], Rows(f));
        var x = Assert.Single(f.Findings); var l = Assert.Single(x.LikelyRepairs!);
        Assert.Equal(($"[{A.FormKey}]", NotAssessedCode.NpcGapUnmeasured, AccessIdentity.Use(Chair(1))), (Assert.Single(x.Impacts).RepairedBy, l.Why.Code, Assert.Single(l.Uses)));
        var both = Of(Npcs().Lost(Chair(1), R(A), R(B)).Build());
        Assert.Equal(["Alternatives A+B for 01; likely none"], Say(both)); Assert.Equal(["01 A", "01 B"], Rows(both));
    }

    /// <summary>A warning and a row saved before a likely repair was told apart read as having none; one without any writes no such field.</summary>
    [Fact]
    public void A_warning_saved_without_the_list_reads_as_none_likely()
    {
        var f = Of(Npcs().Lost(Chair(1), R(A)).Build());
        string finding = AccessJson.Write(f.Findings[0]), row = AccessJson.Write(f.Rows[0]);
        Assert.DoesNotContain("likely", finding + row, StringComparison.OrdinalIgnoreCase);
        Assert.Null(AccessJson.Read<AccessFinding>(finding).LikelyRepairs); Assert.Null(AccessJson.Read<AccessRow>(row).Likely);
    }

    /// <summary>Chair 1: A proved, B likely. Chair 2: B proved, A likely. Two warnings with two ids, the same in either order of the uses.</summary>
    [Fact]
    public void Two_uses_with_each_others_likely_repair_are_two_warnings_with_two_ids()
    {
        var crossed = Npcs().Lost(Chair(1), R(A), Likely(B)).Lost(Chair(2), R(B), Likely(A)).Build();
        var one = Of(crossed); var two = Of(Npcs().Lost(Chair(2), Likely(A), R(B)).Lost(Chair(1), Likely(B), R(A)).Build());
        Assert.Equal(["Alternatives A for 01; likely B", "Alternatives B for 02; likely A"], Say(one));
        Assert.Equal(["01 A", "01 B likely", "02 A likely", "02 B"], Rows(one));
        Assert.Equal(Dump(one), Dump(two));
        // chair 1's warning keeps its id whatever is likely beside it for another use, and the recheck answers each by its own id
        var (a, b) = (ResultBuilder.Of(one, A).FindingId, ResultBuilder.Of(one, B).FindingId);
        Assert.Equal(a, Assert.Single(Of(Npcs().Lost(Chair(1), R(A), Likely(B)).Build()).Findings).FindingId);
        var again = AccessRecheck.Of(Join(crossed), Npcs().Accessible(Chair(1)).Lost(Chair(2), R(B), Likely(A)).Build(), null);
        Assert.Equal(new[] { (a, true), (b, false) }.Order(), again.Warnings.Select(w => (w.FindingId, w.Cleared)).Order());
    }

    /// <summary>Only both together are proved, each alone is likely: one warning, that asks for neither by itself.</summary>
    [Fact]
    public void Two_likely_changes_proved_only_together_are_one_warning_and_neither_is_needed()
    {
        var f = Of(Npcs().Lost(Chair(1), R(A, B), Likely(A), Likely(B)).Build());
        Assert.Equal(["Alternatives A+B for 01; likely A,B"], Say(f)); Assert.Equal(["01 A likely proved as A+B", "01 B likely proved as A+B"], Rows(f));
        var i = Assert.Single(Assert.Single(f.Findings).Impacts);
        Assert.Equal(($"[{A.FormKey} + {B.FormKey}]", 0), (i.RepairedBy, i.AlsoNeeds.Count));
    }

    /// <summary>The cross-references of one warning, after it is asserted that one of them leads to the other: a missing one is the stated failure, and nothing is read from it.</summary>
    static IReadOnlyList<AccessSeeAlso> Linked(AccessFinding from, AccessFinding to, string way)
    {
        Assert.True(from.SeeAlso?.Any(x => x.FindingId == to.FindingId) == true, $"no cross-reference {way}: {from.FindingId} names {(from.SeeAlso is { Count: > 0 } s ? string.Join(", ", s.Select(x => x.FindingId)) : "no other warning")}");
        return from.SeeAlso!;
    }
    const string ToProved = "from the warning where the change is only likely to the one where it is proved", ToLikely = "from the warning where the change is proved to the one where it is only likely";

    /// <summary>Such a use beside others for which one of the two, or each of the two, is proved alone: it is merged into neither warning and has its own, whose id is what is proved for it; no navmesh row that
    /// hosts the other's hosts this one.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_use_whose_single_repairs_are_only_likely_has_its_own_warning(bool two)
    {
        var b = Npcs().Lost(Chair(1), new Rep([A], Restores: [Edge(1, 2)])).Lost(Chair(3), R(A, B), Likely(A), Likely(B));
        if (two) b.Lost(Chair(2), R(B));
        var r = b.Build(); var f = Of(r);
        // after ruling (turn 20): it had no warning
        Assert.Equal(two ? ["Alternatives A+B for 03; likely A,B", "OneUnit A for 01; likely none", "OneUnit B for 02; likely none"] : ["Alternatives A+B for 03; likely A,B", "OneUnit A for 01; likely none"], Say(f));
        Assert.Equal([.. two ? new[] { "01 A", "02 B" } : ["01 A"], "03 A likely proved as A+B", "03 B likely proved as A+B"], Rows(f));
        // each says how it is with the other's use, and neither says that one change alone opens chair 3's way
        string T(int i) => Chair(i).Target; string why = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", T(3)), ("width", "64"), ("place", "Hall")).Sentence.TrimEnd('.');
        (string, string) Here(RepairUnit u, int other) => (At(f, other).FindingId, $"Undoing {u.FormKey} alone is proved for sit {T(other)} by the room's NPCs; for sit {T(3)} by the room's NPCs it is only likely, because: {why}; undoing {A.FormKey} and {B.FormKey} opens its way.");
        (string, string) There(RepairUnit u) => (At(f, 3).FindingId, $"sit {T(3)} by the room's NPCs may also be helped by undoing {u.FormKey} alone; not confirmed.");
        IEnumerable<(string, string)> See(int chair, int to) => Linked(At(f, chair), At(f, to), chair == 3 ? ToProved : ToLikely).Select(x => (x.FindingId, x.Sentence)).OrderBy(x => x.Sentence, StringComparer.Ordinal);
        Assert.Equal(two ? [Here(A, 1), Here(B, 2)] : [Here(A, 1)], See(3, 1)); Assert.Equal([There(A)], See(1, 3));
        if (two) { Linked(At(f, 3), At(f, 2), ToProved); Assert.Equal([There(B)], See(2, 3)); }
        // the ids do not depend on each other
        Assert.Equal(At(f, 3).FindingId, Assert.Single(Of(Npcs().Lost(Chair(3), R(A, B), Likely(A), Likely(B)).Build()).Findings).FindingId);
        Assert.Equal(At(f, 1).FindingId, Assert.Single(Of(Npcs().Lost(Chair(1), R(A)).Build()).Findings).FindingId);
        // hosted by the row that names the edge undoing A alone restores for chair 1; nothing says that of chair 3
        var hosted = AccessJoin.Join(Receipt(r), Receipt(Players().Build()), [new OtherCheckRow("route", "route-1", Edge(1, 2), null)]);
        Assert.Equal([("01", "route-1"), .. two ? new[] { ("02", (string?)null) } : [], ("03", null)], hosted.Warnings.Select(w => (w.Impacts.Single().Use.Target[4..6], w.HostedBy)).Order());
        LossPlaces.Check(new AccessFindings(hosted.Warnings, hosted.Rows), r);
    }

    static AccessFinding At(AccessFindings f, int chair) => f.Findings.Single(x => x.Impacts.Any(i => i.Use.Equals(Chair(chair))));

    /// <summary>Two chairs for which the same pair is proved, one of them with the first of the two likely alone, the other with the second: one pair, one warning with both chairs, each with its own reason,
    /// in either order; and a later scan that finds one of them open answers both.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void One_proved_pair_is_one_warning_whatever_is_likely_beside_it_for_each_use(bool otherFirst)
    {
        var b = Npcs(); if (otherFirst) b.Lost(Chair(2), R(A, B), Likely(B)).Lost(Chair(1), R(A, B), Likely(A)); else b.Lost(Chair(1), R(A, B), Likely(A)).Lost(Chair(2), R(A, B), Likely(B));
        var f = Of(b.Build());
        Assert.Equal(["Alternatives A+B for 01,02; likely A,B"], Say(f)); Assert.Equal(["01 A likely proved as A+B", "02 B likely proved as A+B"], Rows(f));
        var w = Assert.Single(f.Findings);
        Assert.Equal([("A", "01", Chair(1).Target), ("B", "02", Chair(2).Target)], w.LikelyRepairs!.Select(l => (Names(l.Units), Assert.Single(l.Uses).Split('|')[2][4..6], l.Why.Parts["target"])));
        Assert.Equal((2, 0, 0), LossPlaces.Check(f, b.Build()));
        // the pair alone, and one of the chairs alone, have the same warning
        Assert.All(new[] { Npcs().Lost(Chair(1), R(A, B), Likely(A)), Npcs().Lost(Chair(2), R(A, B), Likely(B)) }, x => Assert.Equal(w.FindingId, Assert.Single(Of(x.Build()).Findings).FindingId));
        var again = Assert.Single(AccessRecheck.Of(Join(b.Build()), Npcs().Accessible(Chair(1)).Lost(Chair(2), R(A, B), Likely(B)).Build(), null).Warnings);
        Assert.Equal((false, 1, 1, 0), (again.Cleared, again.UsesWorkAgain, again.UsesStillOut, again.UsesNotMeasured));
    }

    static AccessUse By(int actor, int? package = null) => new(AccessCheckKind.NpcAccess, "sit", Chair(1).Target, $"000D{actor:00}:People.esp", package is { } p ? $"000E{p:00}:People.esp" : null);
    static string Said(int actor, int? package = null) => $"sit {Chair(1).Target} by 000D{actor:00}:People.esp{(package is { } p ? $" (package 000E{p:00}:People.esp)" : "")}";

    /// <summary>One chair used by several NPCs, or by one NPC through two packages: a sentence names each use by its NPC, and by its package where the NPC has two there; one sentence for the other warning
    /// however many uses it is about, and no use is dropped because its words are another's.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Uses_of_one_chair_are_named_by_their_npc_and_package_in_one_sentence_for_each_warning(bool packages)
    {
        int? P(int i) => packages ? i : null; int N(int i) => packages ? 1 : i;
        AccessUse U(int i) => By(N(i), P(i)); string S(int i) => Said(N(i), P(i));
        string why = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", Chair(1).Target), ("width", "64"), ("place", "Hall")).Sentence.TrimEnd('.');
        AccessFindings F(int proved, int likely)
        {
            var b = Npcs(); for (int i = 1; i <= proved; i++) b.Lost(U(i), R(A)); for (int i = 5; i < 5 + likely; i++) b.Lost(U(i), R(A, B), Likely(A));
            var r = b.Build(); var f = AccessCauses.Findings([r]); LossPlaces.Check(f, r); Assert.Equal(2, f.Findings.Count); return f;
        }
        string See(AccessFindings f, AccessUse at)
        {
            AccessFinding Of(AccessUse u) => f.Findings.Single(x => x.Impacts.Any(i => i.Use.Equals(u)));
            return Assert.Single(at.Equals(U(5)) ? Linked(Of(at), Of(U(1)), ToProved) : Linked(Of(at), Of(U(5)), ToLikely)).Sentence;
        }
        string pair = $"undoing {A.FormKey} and {B.FormKey} opens";
        var one = F(1, 1);
        Assert.Equal($"Undoing {A.FormKey} alone is proved for {S(1)}; for {S(5)} it is only likely, because: {why}; {pair} its way.", See(one, U(5)));
        Assert.Equal($"{S(5)} may also be helped by undoing {A.FormKey} alone; not confirmed.", See(one, U(1)));
        var two = F(2, 2);
        Assert.Equal($"Undoing {A.FormKey} alone is proved for {S(1)} and {S(2)}; for {S(5)} and {S(6)} it is only likely, and why is said beside each; {pair} their way.", See(two, U(5)));
        Assert.Equal($"{S(5)} and {S(6)} may also be helped by undoing {A.FormKey} alone; not confirmed.", See(two, U(1)));
        var many = F(4, 1);
        Assert.Equal($"Undoing {A.FormKey} alone is proved for {S(1)}, {S(2)} and 2 more; for {S(5)} it is only likely, because: {why}; {pair} its way.", See(many, U(5)));
    }

    /// <summary>Two changes that are each proved alone for one chair and each likely for another are one sentence, not one for each.</summary>
    [Fact]
    public void Two_changes_proved_in_one_warning_and_likely_in_another_are_one_cross_reference()
    {
        var f = Of(Npcs().Lost(Chair(1), R(A), R(B)).Lost(Chair(3), R(A, B), Likely(A), Likely(B)).Build());
        Assert.Equal($"Undoing {A.FormKey} or undoing {B.FormKey} alone is proved for sit {Chair(1).Target} by the room's NPCs; for sit {Chair(3).Target} by the room's NPCs it is only likely, and why is said beside each; undoing {A.FormKey} and {B.FormKey} opens its way.",
                     Assert.Single(Linked(At(f, 3), At(f, 1), ToProved)).Sentence);
        Assert.Equal($"sit {Chair(3).Target} by the room's NPCs may also be helped by undoing {A.FormKey} or undoing {B.FormKey} alone; not confirmed.", Assert.Single(Linked(At(f, 1), At(f, 3), ToLikely)).Sentence);
    }

    /// <summary>Two NPCs of one chair, or two packages of one NPC there, whose rechecks differ: no sentence holds an id, and what tells the two apart stands beside each one's own sentence.</summary>
    [Theory]
    [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public void A_recheck_that_differs_for_two_uses_of_one_chair_names_the_npc_and_the_package(bool packages, bool likelyOnly)
    {
        AccessUse x = packages ? By(1, 1) : By(1), y = packages ? By(1, 2) : By(2);
        var rep = likelyOnly ? Likely(A) : R(A);
        var r = AccessRecheck.Of(Join(Npcs().Lost(x, rep).Lost(y, rep).Build()), Npcs().Accessible(x).Lost(y, rep).Build(), null); var w = Assert.Single(r.Warnings);
        // the names say the same of both, so each is told apart by its own NPC, or by its package where that is all that differs; the chair has no name, so its own reference stands there too
        Assert.Equal(packages ? ["reference 00000A01 in Chairs.esp, package 00000E01 in People.esp", "reference 00000A01 in Chairs.esp, package 00000E02 in People.esp"]
                              : new[] { "reference 00000A01 in Chairs.esp, NPC reference 00000D01 in People.esp", "reference 00000A01 in Chairs.esp, NPC reference 00000D02 in People.esp" },
                     new[] { x, y }.Select(u => AccessMemberTests.Beside(Assert.Single(r.Members, m => m.Identity.StartsWith(AccessIdentity.Use(u) + "|", StringComparison.Ordinal)))));
        Assert.All(r.Members.Select(m => m.Words).Append(w.Words), t => Assert.DoesNotMatch(AccessMemberTests.AnId, t));
        const string chair = "an object from Chairs.esp in a room from Chairs.esp for an NPC from People.esp";
        if (likelyOnly) { Assert.Equal($"1 still lost, the likely repair still unconfirmed: {chair}; 1 no longer lost: {chair}.", w.Words); return; }
        Assert.Equal("An object from Mod.esp added by Mod.esp still blocks 1 of these 2 interactions. Of 2 interactions, 1 is clear again and 1 is still blocked. "
                     + $"Still blocked: The walk of an NPC from People.esp to an object from Chairs.esp in a room from Chairs.esp is blocked.", w.Words);
    }

    /// <summary>The pair is still one warning where one of its chairs is known to need both and the other has a likely change beside them; where every chair needs both, it stays two.</summary>
    [Fact]
    public void A_pair_known_to_be_needed_for_one_chair_and_not_for_the_other_is_one_warning()
    {
        ResultBuilder Need(ResultBuilder b) => b.Lost(Chair(2), new Rep([A, B], Needed: [A, B]));
        var f = Of(Need(Npcs().Lost(Chair(1), R(A, B), Likely(A))).Build());
        Assert.Equal(["01", "02"], Assert.Single(f.Findings).Impacts.Select(i => i.Use.Target[4..6]));
        Assert.Equal(2, AccessCauses.Findings([Need(Npcs()).Build()]).Findings.Count);
    }

    /// <summary>A likely change that is in no proved set of its chair has no sentence about the chair for which it is proved: that sentence tells what opens the way with it.</summary>
    [Fact]
    public void A_likely_change_outside_every_proved_set_makes_no_cross_reference()
    {
        var f = Of(Npcs().Lost(Chair(1), R(A), Likely(B)).Lost(Chair(2), R(B)).Build());
        Assert.Equal(2, f.Findings.Count); Assert.All(f.Findings, x => Assert.Null(x.SeeAlso));
    }

    /// <summary>A change proved for a chair keeps its warning when another chair with a likely change beside it joins, and the other way round.</summary>
    [Fact]
    public void A_warning_keeps_its_id_when_a_use_with_a_likely_change_beside_the_proved_one_joins()
    {
        var both = Assert.Single(Of(Npcs().Lost(Chair(1), R(A), Likely(B)).Lost(Chair(2), R(A)).Build()).Findings);
        Assert.Equal(2, both.Impacts.Count);
        Assert.Equal(both.FindingId, Assert.Single(Of(Npcs().Lost(Chair(1), R(A), Likely(B)).Build()).Findings).FindingId);
        Assert.Equal(both.FindingId, Assert.Single(Of(Npcs().Lost(Chair(2), R(A)).Build()).Findings).FindingId);
    }

    /// <summary>Chair 1: A and B proved together, A alone and C alone likely. C is no part of what is proved for it, so another chair for which C is proved changes nothing of its warning and its rows, in
    /// either order of the two.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Another_use_proved_by_a_change_outside_the_proved_set_takes_nothing_from_a_warning(bool otherFirst)
    {
        AccessFindings With(bool other)
        {
            var b = Npcs(); void Other() { if (other) b.Lost(Chair(2), R(C)); }
            if (otherFirst) Other();
            b.Lost(Chair(1), R(A, B), Likely(A), Likely(C));
            if (!otherFirst) Other();
            return Of(b.Build());
        }
        var (alone, both) = (With(false), With(true));
        Assert.Equal(["Alternatives A+B for 01; likely A,C"], Say(alone)); Assert.Equal(["01 A likely proved as A+B", "01 C likely"], Rows(alone));
        Assert.Equal(["Alternatives A+B for 01; likely A,C", "OneUnit C for 02; likely none"], Say(both));
        static string First(AccessFindings f) => Dump(new AccessFindings([.. f.Findings.Where(x => x.Impacts.Any(i => i.Use.Equals(Chair(1))))], [.. f.Rows.Where(r => r.Use.Equals(Chair(1)))]));
        Assert.Equal(First(alone), First(both));
    }

    /// <summary>A alone is likely; A with B and A with C are each proved. Both sets are kept, in the same order whichever was found first, and it is one loss; also beside a chair for which A alone is proved,
    /// where chair 1 keeps the same warning, and keeps it when that chair works again later.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Every_proved_set_round_a_likely_change_is_kept_and_none_is_the_first(bool beside)
    {
        AccessFindings With(params Rep[] reps)
        {
            var b = Npcs().Lost(Chair(1), reps); if (beside) b.Lost(Chair(2), R(A));
            return Of(b.Build());
        }
        var one = With(Likely(A), R(A, B), R(A, C)); var two = With(R(C, A), Likely(A), R(B, A));
        // after ruling (turn 20): beside chair 2 it had no warning
        Assert.Equal(beside ? ["01 A likely proved as A+B or A+C", "02 A"] : ["01 A likely proved as A+B or A+C"], Rows(one));
        Assert.Equal(beside ? ["Alternatives A+B+C for 01; likely A", "OneUnit A for 02; likely none"] : ["Alternatives A+B+C for 01; likely A"], Say(one));
        var id = At(one, 1).FindingId;
        if (beside) Assert.EndsWith($"; undoing {A.FormKey} and {B.FormKey} or undoing {A.FormKey} and {C.FormKey} opens its way.", Assert.Single(Linked(At(one, 1), At(one, 2), ToProved)).Sentence, StringComparison.Ordinal);
        Assert.Equal(id, Assert.Single(Of(Npcs().Lost(Chair(1), Likely(A), R(A, B), R(A, C)).Build()).Findings).FindingId);
        if (beside)
        {
            var was = Npcs().Lost(Chair(1), Likely(A), R(A, B), R(A, C)).Lost(Chair(2), R(A)).Build(); var later = Npcs().Lost(Chair(1), Likely(A), R(A, B), R(A, C)).Accessible(Chair(2)).Build();
            Assert.Equal(new[] { (id, false, 1), (At(one, 2).FindingId, true, 0) }.Order(), AccessRecheck.Of(Join(was), later, null).Warnings.Select(w => (w.FindingId, w.Cleared, w.UsesStillOut)).Order());
            Assert.Equal(id, Assert.Single(Of(later).Findings).FindingId);
        }
        Assert.Equal(Rows(one), Rows(two)); Assert.Equal(Say(one), Say(two));
        Assert.Equal(one.Findings.Select(f => f.FindingId), two.Findings.Select(f => f.FindingId));
    }

    /// <summary>A loss with only likely repairs is a warning: one for the uses with the same likely repairs, that names no change as proved, takes nothing in and is in no other; the order of the uses does not
    /// matter. Beside it a use with no repair at all keeps its row and has no warning. Its id is never that of a warning with the same changes proved.</summary>
    [Fact]
    public void Losses_with_only_likely_repairs_are_one_warning_for_each_set_of_them()
    {
        ResultBuilder With(params int[] order)
        {
            var b = Npcs();
            foreach (int i in order)
                if (i == 1) b.Lost(Chair(1), Likely(A)); else if (i == 2) b.Lost(Chair(2), Likely(A)); else if (i == 3) b.Lost(Chair(3), Likely(B), Likely(A)); else if (i == 4) b.Lost(Chair(4), R(A)); else b.Lost(Chair(5));
            return b;
        }
        var f = Of(With(1, 2, 3, 4, 5).Build());
        Assert.Equal(["LikelyOnly  for 01,02; likely A,A", "LikelyOnly  for 03; likely A,B", "OneUnit A for 04; likely none"], Say(f));
        Assert.Equal(["01 unknown", "02 unknown", "03 unknown", "04 A", "05 unknown in no warning"], Rows(f));
        Assert.Equal(Dump(f), Dump(Of(With(5, 3, 4, 2, 1).Build())));
        // each use keeps its own reason
        var one = f.Findings.Single(x => x.Impacts.Count == 2);
        Assert.Equal(new[] { 1, 2 }.Select(i => (AccessIdentity.Use(Chair(i)), Chair(i).Target)), one.LikelyRepairs!.Select(l => (Assert.Single(l.Uses), l.Why.Parts["target"])).Order());
        Assert.All(f.Findings.Where(x => x.Shape == FindingShape.LikelyOnly), x =>
        {
            Assert.Empty(x.Units); Assert.Empty(x.RefersTo); Assert.Empty(x.LostConnections); Assert.Empty(x.Hosts); Assert.Null(x.HostedBy);
            Assert.All(x.Impacts, i => Assert.Equal(("", 1), (i.RepairedBy, i.ListedUnder)));
        });
        Assert.NotEqual(one.FindingId, Assert.Single(Of(Npcs().Lost(Chair(1), R(A)).Lost(Chair(2), R(A)).Build()).Findings).FindingId);
    }

    /// <summary>Such a loss in a later scan, each outcome in its own words; the use is found by itself, also where its warning has another id now. It is no longer lost only where its way was measured open.</summary>
    [Theory]
    [InlineData("same", "NotMeasured StillOutOfReach", "Still lost; the likely repair is still unconfirmed: undoing {A}; not confirmed, because: {why}")]
    [InlineData("same beside another use", "NotMeasured StillOutOfReach", "Still lost; the likely repair is still unconfirmed: undoing {A}; not confirmed, because: {why}")]
    [InlineData("proved", "Reclassified StillOutOfReach", "Still lost; a repair is now proved: undoing {A} opens its way.")]
    [InlineData("proved with another", "Reclassified StillOutOfReach", "Still lost; a repair is now proved: undoing {A} and {B} opens its way.")]
    [InlineData("proof broken", "NotMeasured StillOutOfReach", "Still lost; undoing {A} was tried; its result could not be used, because no saved measurement with nothing undone.")]
    [InlineData("malformed", "NotMeasured StillOutOfReach", "Still lost; undoing {A} was tried; its result could not be used, because a likely repair names what is unknown.")]
    [InlineData("nothing in it", "NotMeasured StillOutOfReach", "Still lost; a change was tried; its result could not be used, because its saved record could not be read.")]
    [InlineData("none", "NotMeasured StillOutOfReach", "Still lost; this scan found no change that is likely to repair it.")]
    [InlineData("another", "NotMeasured StillOutOfReach", "Still lost; another repair is likely now: undoing {B}; not confirmed, because: {why}")]
    [InlineData("open", "NotMeasured WorksAgain", "No longer lost: its way was measured open. Which change had closed it was never confirmed.")]
    [InlineData("not assessed", "NotMeasured NotMeasured", "Whether it is still lost is not known: {why}")]
    [InlineData("missing", "NotMeasured NotMeasured", "Whether it is still lost is not known: The later scan has no result for this use, which does not show that its way was cleared.")]
    public void A_loss_with_only_a_likely_repair_is_answered_by_its_use_and_never_said_to_be_blocked_still_or_cleared(string later, string status, string words)
    {
        var join = Join(Npcs().Lost(Chair(1), Likely(A)).Build()); var b = Npcs();
        if (later.StartsWith("same", StringComparison.Ordinal)) b.Lost(Chair(1), Likely(A)); else if (later == "proved") b.Lost(Chair(1), R(A)); else if (later == "none") b.Lost(Chair(1)); else if (later == "another") b.Lost(Chair(1), Likely(B));
        else if (later == "open") b.Accessible(Chair(1)); else if (later == "not assessed") b.NotAssessedAt(Chair(1), AccessStep.SweepIntoSeat);
        else if (later == "proved with another") b.Lost(Chair(1), R(A, B), Likely(A)); else if (later == "proof broken") b.Lost(Chair(1), new Rep([A], BrokenProof: true)); else if (later is "malformed" or "nothing in it") b.Lost(Chair(1), Likely(A));
        if (later == "same beside another use") b.Lost(Chair(2), Likely(A));
        var now = b.Build();
        if (later is "malformed" or "nothing in it") now = now with { Uses = [.. now.Uses.Select(u => u with { Repairs = [.. u.Repairs.Select(r => later == "malformed" ? r with { Unknown = null } : r with { Units = null!, Unknown = null })] })] };
        if (later == "same beside another use") Assert.NotEqual(Assert.Single(join.Warnings).FindingId, Assert.Single(AccessCauses.Findings([now]).Findings).FindingId);
        var again = AccessRecheck.Of(join, now, null); var s = Assert.Single(again.Rows).Value;
        string why = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", Chair(1).Target), ("width", "64"), ("place", "Hall")).Sentence;
        Assert.Equal((status, words.Replace("{A}", A.FormKey).Replace("{B}", B.FormKey).Replace("{why}", why)), ($"{s.Cause} {s.Use}", s.CauseWhy));
        Assert.False(Assert.Single(again.Warnings).Cleared);
    }

    /// <summary>What is saved badly is said of its own use before anything is grouped: it is no proved and no likely repair, and its reason is kept. The use beside it keeps its own.</summary>
    [Theory]
    [InlineData("no reason", "A likely repair names what is unknown.")]
    [InlineData("no changes", "Its saved record could not be read.")]
    [InlineData("a change missing", "Its saved record could not be read.")]
    [InlineData("nothing", "Its saved record could not be read.")]
    public void A_badly_saved_repair_is_unusable_for_its_own_use_with_its_reason(string how, string why)
    {
        var good = Npcs().Lost(Chair(1), Likely(A)).Lost(Chair(2), Likely(A)).Build();
        AccessRepair? Bad(AccessRepair r) => how switch { "no reason" => r with { Unknown = null }, "no changes" => r with { Units = null!, Unknown = null }, "a change missing" => r with { Units = [null!] }, _ => null };
        var result = good with { Uses = [.. good.Uses.Select(u => u.Use.Target == Chair(1).Target ? u with { Repairs = [.. u.Repairs.Select(r => Bad(r)!)] } : u)] };
        var check = new AccessRepairCheck(result);
        string Said(int chair) => check.Of(result.Uses.Single(u => u.Use.Target == Chair(chair).Target)) is var f ? $"{f.Proved.Count} proved, {f.Likely.Count} likely, unusable: {string.Join(" ", f.Unusable.Select(x => x.Problem))}" : "";
        Assert.Equal(("0 proved, 0 likely, unusable: " + why, "0 proved, 1 likely, unusable: "), (Said(1), Said(2)));
        Assert.Contains(AccessCauses.Findings([result]).Findings, f => f.Impacts.Any(i => i.Use.Target == Chair(2).Target));
    }

    /// <summary>The second guard, by itself: put among the likely or the proved ones by any caller, such an entry is still only an unusable one, and what the scan shows of the change is answered without it.</summary>
    [Theory]
    [InlineData("no reason", true)] [InlineData("no changes", true)] [InlineData("no changes", false)] [InlineData("nothing", true)] [InlineData("nothing", false)]
    public void A_badly_saved_repair_handed_on_as_a_good_one_is_unusable_all_the_same(string how, bool likely)
    {
        var r = Npcs().Lost(Chair(1), Likely(A)).Build().Uses.Single().Repairs.Single();
        var bad = how switch { "no reason" => r with { Unknown = null }, "no changes" => r with { Units = null!, Strength = likely ? RepairStrength.Likely : RepairStrength.Proved }, _ => null! };
        var f = likely ? new AccessRepairsFound([], [bad, r], []) : new AccessRepairsFound([bad], [r], []);
        Assert.Equal((0, 1, "Its saved record could not be read."), (f.Proved.Count, f.Likely.Count, string.Join("|", f.Unusable.Select(x => x.Problem))));
        Assert.Equal((false, r.Unknown!.Sentence), AccessCauses.Standing(f, Chair(1).Target, null));
    }

    /// <summary>The chairs of one such warning that come out differently later: each outcome once, with its chairs, and the counts of the uses beside them.</summary>
    [Fact]
    public void The_chairs_of_one_likely_warning_that_come_out_differently_are_said_apart()
    {
        var was = Npcs(); for (int i = 1; i <= 7; i++) was.Lost(Chair(i), Likely(A));
        var r = AccessRecheck.Of(Join(was.Build()), Npcs().Lost(Chair(1), Likely(A)).Accessible(Chair(2)).Lost(Chair(3), Likely(A)).Lost(Chair(4), R(A)).Lost(Chair(5)).Lost(Chair(6), Likely(B)).Build(), null); var w = Assert.Single(r.Warnings);
        // the chairs have no names: the warning counts them, and which chair came out how stands beside each one's own sentence
        const string chair = "an object from Chairs.esp in a room from Chairs.esp for NPCs";
        Assert.Equal($"2 still lost, the likely repair still unconfirmed: {chair} (2 interactions); 1 still lost, a repair now proved: {chair}; 1 still lost, no likely repair found now: {chair}; 1 still lost, another repair likely now: {chair}; "
                     + $"1 no longer lost: {chair}; 1 not known whether still lost: {chair}.", w.Words);
        Assert.Equal(["reference 00000A01 in Chairs.esp Still lost; the likely repair is still unconfirmed", "reference 00000A02 in Chairs.esp No longer lost", "reference 00000A03 in Chairs.esp Still lost; the likely repair is still unconfirmed",
                      "reference 00000A04 in Chairs.esp Still lost; a repair is now proved", "reference 00000A05 in Chairs.esp Still lost; this scan found no change that is likely to repair it.",
                      "reference 00000A06 in Chairs.esp Still lost; another repair is likely now", "reference 00000A07 in Chairs.esp Whether it is still lost is not known"],
                     r.Members.Select(m => $"{AccessMemberTests.Beside(m)} {m.Words["An object from Chairs.esp in a room from Chairs.esp: ".Length..].Split(':')[0]}"));
        Assert.Equal((false, 1, 5, 1), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured));
    }

    static AccessSwitchNotRead NotRead(RepairUnit u) => new(u.FormKey, "the crate", "00DEAD:Skyrim.esm, which is placed by no plugin of this load order");
    const string CrateNotKnown = "Whether the crate is there when the room loads is not known: it is switched on and off by 00DEAD:Skyrim.esm, which is placed by no plugin of this load order.";

    /// <summary>A loss whose only likely repair is an object that now hangs on a switch nobody could read is not said to be over because the way was measured open; with every switch read it is.</summary>
    [Theory]
    [InlineData(true, LikelyAgain.NotKnown, UseStatus.NotMeasured)] [InlineData(false, LikelyAgain.Open, UseStatus.WorksAgain)]
    public void A_likely_cause_on_an_unread_switch_leaves_open_whether_the_chair_is_still_lost(bool unread, LikelyAgain likely, UseStatus use)
    {
        var s = Assert.Single(AccessRecheck.Of(Join(Npcs().Lost(Chair(1), Likely(A)).Build()), Npcs().Accessible(Chair(1)).Build() with { SwitchesNotRead = unread ? [NotRead(A)] : [] }, null).Rows).Value;
        Assert.Equal((likely, use, unread), (s.Likely, s.Use, s.CauseWhy!.EndsWith(CrateNotKnown, StringComparison.Ordinal)));
    }

    /// <summary>The chair fails later than before: the change that had closed the way no longer blocks, unless it hangs on a switch nobody could read.</summary>
    [Theory]
    [InlineData(true, CauseStatus.NotMeasured)] [InlineData(false, CauseStatus.Cleared)]
    public void A_cause_on_an_unread_switch_is_not_cleared_by_a_step_passed(bool unread, CauseStatus cause)
    {
        var s = Assert.Single(AccessRecheck.Of(Join(Npcs().Lost(Chair(1), R(A)).Build()), Npcs().Add(Chair(1), LostAt(AccessStep.SweepIntoSeat), []).Build() with { SwitchesNotRead = unread ? [NotRead(A)] : [] }, null).Rows).Value;
        Assert.Equal((cause, UseStatus.StillOutOfReach, unread), (s.Cause, s.Use, s.CauseWhy?.EndsWith(CrateNotKnown, StringComparison.Ordinal) ?? false));
    }

    /// <summary>Two changes that had to go together: with one of them on a switch nobody could read, neither row says that the chair works again.</summary>
    [Theory]
    [InlineData(true, UseStatus.NotMeasured)] [InlineData(false, UseStatus.WorksAgain)]
    public void A_cause_proved_only_with_one_on_an_unread_switch_brings_nothing_back(bool unread, UseStatus use)
    {
        var r = AccessRecheck.Of(Join(Npcs().Lost(Chair(1), R(A, B)).Build()), Npcs().Accessible(Chair(1)).Build() with { SwitchesNotRead = unread ? [NotRead(B)] : [] }, null);
        Assert.Equal((2, 2), (r.Rows.Count, r.Rows.Values.Count(x => x.Use == use)));
    }

    /// <summary>A and B had to go together, and now undoing B alone is proved to clear the way. A is no longer in the way only where this scan read whether A is there: with A's switch not read, or not said to be read, the
    /// way may have been measured without A, so A stays open and the reason is its switch.</summary>
    [Theory]
    [InlineData("read", CauseStatus.Cleared, null)] [InlineData("unread", CauseStatus.NotMeasured, CrateNotKnown)]
    [InlineData("not said", CauseStatus.NotMeasured, "is there when the room loads is not known: that result does not say which switches could not be read. Scan again to find out.")]
    public void A_change_that_may_have_been_left_out_is_not_cleared_by_the_other_one_alone(string switches, CauseStatus cause, string? why)
    {
        var after = Npcs().Lost(Chair(1), R(B)).Build() with { SwitchesNotRead = switches switch { "read" => [], "unread" => [NotRead(A)], _ => null } };
        var r = AccessRecheck.Of(Join(Npcs().Lost(Chair(1), R(A, B)).Build()), after, null);
        var a = r.Rows.Single(x => x.Key.EndsWith("|" + A.Cause, StringComparison.Ordinal)).Value; var b = r.Rows.Single(x => x.Key.EndsWith("|" + B.Cause, StringComparison.Ordinal)).Value;
        Assert.Equal((cause, UseStatus.StillOutOfReach, CauseStatus.StillBlocks), (a.Cause, a.Use, b.Cause));
        if (why is null) Assert.Null(a.CauseWhy); else Assert.EndsWith(why, a.CauseWhy, StringComparison.Ordinal);
    }

    /// <summary>The navmesh edit that closed the way, in a joined file whose row spells its plugin in capitals. A navmesh edit hangs on no switch, so the open way clears it, however the plugin is spelled and whether or not the
    /// later result says which switches were read.</summary>
    [Theory]
    [InlineData(false, true)] [InlineData(true, true)] [InlineData(false, false)] [InlineData(true, false)]
    public void A_cause_is_the_same_one_however_its_plugin_is_spelled(bool capitals, bool said)
    {
        var edit = Nav("000D01"); var join = Join(Npcs().Lost(Chair(1), R(edit)).Build()); var row = Assert.Single(join.Rows);
        if (capitals) join = join with { Rows = [row with { Identity = row.Identity.Replace("Strip.esp", "STRIP.ESP"), Cause = row.Cause.Replace("Strip.esp", "STRIP.ESP") }] };
        Assert.Equal(capitals ? "000D01:STRIP.ESP" : "000D01:Strip.esp", join.Rows[0].Cause);
        var s = Assert.Single(AccessRecheck.Of(join, Npcs().Accessible(Chair(1)).Build() with { SwitchesNotRead = said ? [] : null }, null).Rows).Value;
        Assert.Equal((CauseStatus.Cleared, UseStatus.WorksAgain, null), (s.Cause, s.Use, s.CauseWhy));
    }

    /// <summary>A and B had to go together, and now B alone is proved, with its plugin spelled in capitals: A is no longer in the way.</summary>
    [Theory]
    [InlineData("Mod.esp")] [InlineData("MOD.ESP")]
    public void The_other_change_alone_clears_the_row_however_its_plugin_is_spelled(string plugin)
    {
        var r = AccessRecheck.Of(Join(Npcs().Lost(Chair(1), R(A, B)).Build()), Npcs().Lost(Chair(1), R(Ref("000B02", plugin))).Build(), null);
        Assert.Equal(CauseStatus.Cleared, r.Rows.Single(x => x.Key.EndsWith("|" + A.Cause, StringComparison.Ordinal)).Value.Cause);
    }

    /// <summary>The same change blocks the chair now, or is only likely to, and its plugin is spelled in capitals: it still blocks, also where the chair now stops further on, and it is no other likely repair.</summary>
    [Theory]
    [InlineData("Mod.esp")] [InlineData("MOD.ESP")]
    public void A_change_that_still_blocks_does_so_however_its_plugin_is_spelled(string plugin)
    {
        var a = Ref("000B01", plugin);
        var still = Assert.Single(AccessRecheck.Of(Join(Npcs().Lost(Chair(1), R(A)).Build()), Npcs().Add(Chair(1), LostAt(AccessStep.SweepIntoSeat), [R(a)]).Build(), null).Rows).Value;
        Assert.Equal((CauseStatus.StillBlocks, UseStatus.StillOutOfReach), (still.Cause, still.Use));
        var likely = Assert.Single(AccessRecheck.Of(Join(Npcs().Lost(Chair(1), Likely(A)).Build()), Npcs().Lost(Chair(1), Likely(a)).Build(), null).Rows).Value;
        Assert.Equal(LikelyAgain.StillUnconfirmed, likely.Likely);
    }

    /// <summary>A was proved to block the chair; now nothing is proved for it and A is only likely: said as where another change is proved beside it.</summary>
    [Fact]
    public void A_proved_cause_that_is_the_only_likely_one_now_is_said_to_be_shown_no_longer()
    {
        var join = Join(Npcs().Lost(Chair(1), R(A)).Build());
        var s = Assert.Single(AccessRecheck.Of(join, Npcs().Lost(Chair(1), Likely(A)).Build(), null).Rows).Value;
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.StillOutOfReach, "It is no longer shown to block: " + NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", Chair(1).Target), ("width", "64"), ("place", "Hall")).Sentence), (s.Cause, s.Use, s.CauseWhy));
    }

    /// <summary>A was proved to block the chair; the later scan's own proof of it does not hold: the loss stays, the failed proof is said, and nothing is said to block or to be cleared.</summary>
    [Fact]
    public void A_proved_cause_whose_later_proof_does_not_hold_is_said_with_why()
    {
        var join = Join(Npcs().Lost(Chair(1), R(A)).Build());
        var again = AccessRecheck.Of(join, Npcs().Lost(Chair(1), new Rep([A], BrokenProof: true)).Build(), null); var s = Assert.Single(again.Rows).Value;
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.StillOutOfReach, $"It is no longer shown to block: undoing {A.FormKey} was tried; its result could not be used, because no saved measurement with nothing undone."), (s.Cause, s.Use, s.CauseWhy));
        Assert.False(Assert.Single(again.Warnings).Cleared);
    }

    /// <summary>What is not known of a mod's part in a loss stays with its use where several are in one warning, also in the saved join.</summary>
    [Fact]
    public void The_note_of_one_loss_stays_with_it_in_a_warning_over_several()
    {
        var join = Join(Npcs().Lost(Chair(1), R(A)).Add(Chair(2), LostAt(AccessStep.WalkingGroundAtUsePoint) with { Note = "What is not known." }, [R(A)]).Build());
        Assert.Equal(["01 ", "02 What is not known."], Assert.Single(join.Warnings).Impacts.Select(i => $"{i.Use.Target[4..6]} {i.Outcome.Words(i.Use.Target)}").Order(StringComparer.Ordinal));
    }

    /// <summary>Two likely changes of one use, each open for its own reason: both reasons are on the warning and on the rows.</summary>
    [Fact]
    public void Two_likely_changes_keep_their_own_reasons()
    {
        var r = Npcs().Lost(Chair(1), R(A, B), Likely(A), Likely(B)).Build(); var other = NotAssessedReason.Of(NotAssessedCode.NpcNoneTiedToUse, ("object", "a beam"), ("mod", "Mod.esp"), ("height", "100"), ("target", "a chair"), ("chosen", "OnlyHeadRoom"));
        r = r with { Uses = [.. r.Uses.Select(u => u with { Repairs = [.. u.Repairs.Select(x => x.Strength == RepairStrength.Likely && x.Units[0].Identity == B.Identity ? x with { Unknown = other } : x)] })] };
        var f = Of(r);
        Assert.Equal(["A NpcGapUnmeasured", "B NpcNoneTiedToUse"], Assert.Single(f.Findings).LikelyRepairs!.Select(l => $"{Names(l.Units)} {l.Why.Code}"));
        Assert.Equal(["A NpcGapUnmeasured", "B NpcNoneTiedToUse"], f.Rows.Select(x => $"{Name(x)} {x.Likely!.Code}").Order(StringComparer.Ordinal));
    }

    /// <summary>No recheck takes a likely cause as cleared because the use now fails later; a proved one is, and the warning with it.</summary>
    [Fact]
    public void A_likely_cause_is_not_cleared_by_a_step_passed()
    {
        var join = Join(Npcs().Lost(Chair(1), R(A), Likely(B)).Build());
        var again = AccessRecheck.Of(join, Npcs().Add(Chair(1), LostAt(AccessStep.SweepIntoSeat), []).Build(), null);
        Assert.Equal(["A Cleared", "B NotMeasured"], join.Rows.Select(r => $"{Name(r)} {again.Rows[r.Identity].Cause}").Order(StringComparer.Ordinal));
        Assert.Equal((true, 1), (Assert.Single(again.Warnings).Cleared, again.Warnings[0].UsesStillOut));
        // after ruling (turn 20): withheld there, neither is
        again = AccessRecheck.Of(join, Npcs().NotAssessedAt(Chair(1), AccessStep.SweepIntoSeat).Build(), null);
        Assert.Equal(["A NotMeasured", "B NotMeasured"], join.Rows.Select(r => $"{Name(r)} {again.Rows[r.Identity].Cause}").Order(StringComparer.Ordinal));
        Assert.False(Assert.Single(again.Warnings).Cleared);
    }

    /// <summary>The chair is lost in both scans. A was proved to block it and is only likely to now: it is no longer shown to block, with the reason, and the chair is still out of reach. What this scan
    /// proves still blocks; a cause that was never more than likely is not shown to block.</summary>
    [Fact]
    public void A_cause_that_is_only_likely_now_is_not_said_to_block_still()
    {
        var join = Join(Npcs().Lost(Chair(1), R(A)).Lost(Chair(2), R(B)).Lost(Chair(3), R(B), Likely(A)).Build());
        var again = AccessRecheck.Of(join, Npcs().Lost(Chair(1), R(B), Likely(A)).Lost(Chair(2), R(B), Likely(A)).Lost(Chair(3), R(B), Likely(A)).Build(), null);
        string why = NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", Chair(1).Target), ("width", "64"), ("place", "Hall")).Sentence;
        string Said(int chair, RepairUnit u) => join.Rows.Where(r => r.Use.Equals(Chair(chair)) && r.Cause == u.Cause).Select(r => again.Rows[r.Identity]).Select(s => $"{s.Cause}, {s.Use}, {s.CauseWhy ?? "none"}").Single();
        Assert.Equal("NotMeasured, StillOutOfReach, It is no longer shown to block: " + why, Said(1, A));
        Assert.Equal("StillBlocks, StillOutOfReach, none", Said(2, B));
        Assert.Equal("NotMeasured, StillOutOfReach, It is not shown to block: " + why.Replace(Chair(1).Target, Chair(3).Target), Said(3, A));
        Assert.All(again.Warnings, w => Assert.False(w.Cleared));
        Assert.Equal(join.Warnings.Sum(w => w.Impacts.Count), again.Warnings.Sum(w => w.UsesWorkAgain + w.UsesStillOut + w.UsesNotMeasured));
    }
}
