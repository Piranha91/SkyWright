using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Which objects the NPC access check answers for, for whom, and what is left out with its reason.
public class NpcInteractionsTests
{
    const string Room = "000801:Rooms.esm";
    static readonly FormKey Target = FormKey.Factory("000900:Rooms.esm"), Ulf = FormKey.Factory("000A01:Rooms.esm"), Ria = FormKey.Factory("000A02:Rooms.esm");

    static AccessPersonUser Person(FormKey who, string name, AccessAtLoad atLoad = AccessAtLoad.On, string? elsewhere = null) =>
        new(who.ToString(), name, AccessUserTie.Package, AccessUserWay.Object, atLoad) { Elsewhere = elsewhere };

    static (IReadOnlyList<NpcInteraction> Asked, IReadOnlyList<NpcLeftOut> Out) List(AccessTargetKind kind, AccessUsersKind users, AccessPersonUser[]? people = null, AccessUsersGap[]? gaps = null,
        bool marker = false, AccessAtLoad there = AccessAtLoad.On, params AccessUseActor[] actors) =>
        NpcInteractions.Of(Room, [new AccessCandidateUse(new AccessUse(AccessCheckKind.NpcAccess, AccessActions.For(kind, "Sit"), Target.ToString(), AccessActors.NpcsInRoom), Room, kind, "", AccessEvidenceClass.NpcWalkTarget)
            { Users = new AccessObjectUsers(users, []) { People = people ?? [], NotRead = gaps ?? [] }, Actors = actors }], new NpcObjectFacts(_ => there, _ => marker));

    [Fact]
    public void A_seat_nobody_is_named_for_is_asked_for_anyone()
    {
        var one = Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.NotNamed).Asked);
        Assert.Equal((NpcWalkerKind.Anyone, true), (one.Walker, one.IsSeat));
        // what was not read of its users keeps it in
        Assert.Equal([AccessUsersGap.FactionOwner], Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.NotRead, gaps: [AccessUsersGap.FactionOwner]).Asked).UsersNotRead);
    }

    [Fact]
    public void Each_person_the_records_send_is_asked_for_alone_wherever_they_start()
    {
        var (asked, _) = List(AccessTargetKind.Furniture, AccessUsersKind.People, [Person(Ulf, "Ulf"), Person(Ria, "Ria", elsewhere: "000802:Rooms.esm"), Person(FormKey.Factory("000A03:Rooms.esm"), "Late", AccessAtLoad.Off)]);
        Assert.Equal([(NpcWalkerKind.InRoom, (FormKey?)Ulf), (NpcWalkerKind.FromElsewhere, Ria), (NpcWalkerKind.FromElsewhere, FormKey.Factory("000A03:Rooms.esm"))], asked.Select(a => (a.Walker, a.Actor)));
        Assert.Equal([["Ulf"], ["Ria"], ["Late"]], asked.Select(a => a.People));
    }

    // an owner's body is asked room for whoever walks, and what is not known of the owners is no gap in who walks
    [Fact]
    public void Owners_bodies_count_where_nobody_is_named_and_what_is_not_read_of_them_is_kept_apart()
    {
        var tall = new AccessUseActor(Ria, "Ria", 1.1f, 1.2f, 1, AccessActorTie.Named); var faction = new AccessUseActor(default, "Guards", null, null, 1, AccessActorTie.Named) { Faction = true, Members = new([tall], "one member's race could not be read") };
        var one = Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.NotNamed, actors: faction).Asked);
        Assert.Equal((NpcWalkerKind.Anyone, 0, "Ria", "one member's race could not be read"), (one.Walker, one.UsersNotRead.Count, Assert.Single(one.Bodies).Name, Assert.Single(one.OwnersNotRead)));
    }

    [Fact]
    public void The_player_is_no_person_the_records_send()
    {
        Assert.Equal(NpcWalkerKind.Anyone, Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.People, [Person(AccessPlayer.Reference, "Player")]).Asked).Walker);
        Assert.Equal(NpcExclusion.NobodySent, Assert.Single(List(AccessTargetKind.NamedReference, AccessUsersKind.People, [Person(AccessPlayer.Record, "Player")]).Out).Why);
    }

    [Fact]
    public void What_only_a_quest_refers_to_is_left_out_unless_it_marks_a_place_or_a_package_goes_to_it()
    {
        Assert.Equal(NpcExclusion.NobodySent, Assert.Single(List(AccessTargetKind.NamedReference, AccessUsersKind.NotRead, gaps: [AccessUsersGap.NamedOtherwise]).Out).Why);
        Assert.Single(List(AccessTargetKind.NamedReference, AccessUsersKind.NotRead, gaps: [AccessUsersGap.NamedOtherwise], marker: true).Asked);
        Assert.Single(List(AccessTargetKind.NamedReference, AccessUsersKind.NotRead, gaps: [AccessUsersGap.NamedOtherwise, AccessUsersGap.HolderNotKnown]).Asked);
    }

    [Fact]
    public void Creatures_the_dead_and_what_is_not_there_are_left_out_and_never_a_mixed_object()
    {
        Assert.Equal(NpcExclusion.CreaturesOnly, Assert.Single(List(AccessTargetKind.IdleMarker, AccessUsersKind.CreaturesOnly).Out).Why);
        Assert.Equal(NpcExclusion.StartsDead, Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.People, [Person(Ulf, "Ulf")], actors: new AccessUseActor(Ulf, "Ulf", 1, 1, 1, AccessActorTie.Named) { StartsDead = true }).Out).Why);
        Assert.Equal(NpcExclusion.NotThereAtLoad, Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.NotNamed, there: AccessAtLoad.Off).Out).Why);
        Assert.True(Assert.Single(List(AccessTargetKind.Furniture, AccessUsersKind.NotNamed, there: AccessAtLoad.NotDecided).Asked).PresenceUnread);
    }
}
