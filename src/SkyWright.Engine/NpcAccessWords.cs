namespace SkyWright.Engine;

/// <summary>What an answer of the NPC access check says, in plain words. Ground that is missing and a solid that stands in the way are never said alike.</summary>
public static class NpcAccessWords
{
    public static string Of(NpcAccessReason why) => why switch
    {
        NpcAccessReason.Clear => "the way is clear",
        NpcAccessReason.WayRound => "something solid stands on the way an NPC would take, and there is room round it",
        NpcAccessReason.UncertainContact => "the way leads over or past something that may or may not stop an NPC",
        NpcAccessReason.NavmeshGap => "the navmesh is broken on the way, with nothing solid found in the break",
        NpcAccessReason.NarrowNavmesh => "the navmesh on the way is a long strip narrower than NPCs were seen to walk",
        NpcAccessReason.LastStretch => "the navmesh ends short of the object, or something stands between its end and the object",
        NpcAccessReason.NoWayRound => "solid objects close every way",
        NpcAccessReason.SeatFront => "a solid object stands before every side the furniture may be used from",
        NpcAccessReason.NoLinkedWay => "the navmesh is broken on the way, and something solid stands in the break",
        NpcAccessReason.OffNavmesh => "there is no walking ground (navmesh) near any side the furniture may be used from; this is missing ground, not an object in the way",
        NpcAccessReason.RoomUnread => "the room could not be read",
        NpcAccessReason.NoNavmesh => "the room has no navmesh",
        NpcAccessReason.NoStart => "there is nobody whose walk could be followed",
        NpcAccessReason.StartOffNavmesh => "a place an NPC sets out from has no navmesh near it",
        NpcAccessReason.LinksUnread => "a link of the navmesh leads to navmesh that could not be read",
        NpcAccessReason.PresenceUnread => "whether an object or a door is there could not be read",
        NpcAccessReason.HeightsUnread => "how tall the playable adults are could not be read",
        NpcAccessReason.SeatEntryUnread => "where the furniture is used from could not be read",
        NpcAccessReason.ShapeUnread => "the shape of an object on the way could not be read",
        _ => throw new ArgumentOutOfRangeException(nameof(why), why, "This reason has no words yet; add them here."),
    };

    /// <summary>For a way that something stands on which may not be there: what it hangs on and what that leaves open. Null: it is no such way.</summary>
    static string? InDoubt(NpcAccessResult r) => r is { State: NpcAccessState.PotentiallyProblematic, By: { Contact: NpcContactWhy.PresenceUnread } by }
        ? (by.InQuestion is { } q ? q.Said : "an object on the way hangs on a switch that could not be read") + ", so whether it stands on the way when the room loads is not known" : null;

    /// <summary>An answer in one line, with what limits it.</summary>
    public static string Of(NpcAccessResult r) => (r.Missing ?? InDoubt(r) ?? Of(r.Reason)) + (r.ResidentsOnly ? "; only people already in the room get there" : "")
        + (r.OwnersNotRead.Count > 0 ? $"; whether every owner has room was not checked: {string.Join("; ", r.OwnersNotRead)}" : "");
}
