using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// WHETHER AN NPC GETS THERE IN THE FINISHED SETUP, as it is saved with a use (rescue plan 2026-12-30, section 3 E, layer 1). It says nothing of what was so before or of which mod did it: that is the use's outcome
// (AccessOutcome) and its repairs, and neither is ever read from here.

/// <summary>An object on the way. <paramref name="Alone"/>: the way is there once this one object is taken away. Otherwise it is only the first thing met.</summary>
public sealed record NpcObstacleNow([property: JsonRequired] string Reference, [property: JsonRequired] string Name, string? Plugin, [property: JsonRequired] NpcContactWhy Contact, [property: JsonRequired] bool Alone);

/// <summary>How a way stands with some changes undone.</summary>
public sealed record NpcUndoneNow([property: JsonRequired] IReadOnlyList<RepairUnit> Units, [property: JsonRequired] NpcAccessState State, [property: JsonRequired] NpcAccessReason Reason);

/// <summary>One use's state in the finished setup. A saved one that leaves out its state, reason or words is damaged and is not read: a state left out would otherwise read as the first of its list, a clear way.</summary>
public sealed record NpcAccessNow([property: JsonRequired] NpcAccessState State, [property: JsonRequired] NpcAccessReason Reason, [property: JsonRequired] string Words)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NpcObstacleNow? Obstacle { get; init; }
    /// <summary>Where the walk that gave the answer sets out: the kind of start and its reference.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NpcStartKind? From { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FromReference { get; init; }
    /// <summary>Where on the way the answer was decided, as x, y, z.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<float>? Where { get; init; }
    /// <summary>Only people already in the room get there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ResidentsOnly { get; init; }
    /// <summary>What of the owners' bodies was not read: the answer stands for the bodies that are known.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? OwnersNotRead { get; init; }

    /// <summary>Whether a modder is warned of it.</summary>
    [JsonIgnore] public bool Warns => State is NpcAccessState.PotentiallyProblematic or NpcAccessState.Blocked;

    /// <summary>The state an answer belongs to. An answer saved under another state is damaged.</summary>
    public static NpcAccessState StateOf(NpcAccessReason why) => why switch
    {
        NpcAccessReason.Clear => NpcAccessState.Accessible,
        NpcAccessReason.WayRound or NpcAccessReason.UncertainContact or NpcAccessReason.NavmeshGap or NpcAccessReason.NarrowNavmesh or NpcAccessReason.LastStretch => NpcAccessState.PotentiallyProblematic,
        NpcAccessReason.NoWayRound or NpcAccessReason.SeatFront or NpcAccessReason.NoLinkedWay or NpcAccessReason.OffNavmesh => NpcAccessState.Blocked,
        NpcAccessReason.RoomUnread or NpcAccessReason.NoNavmesh or NpcAccessReason.NoStart or NpcAccessReason.StartOffNavmesh or NpcAccessReason.LinksUnread or NpcAccessReason.PresenceUnread
            or NpcAccessReason.HeightsUnread or NpcAccessReason.SeatEntryUnread or NpcAccessReason.ShapeUnread => NpcAccessState.NotAssessed,
        _ => throw new ArgumentOutOfRangeException(nameof(why), why, "This reason belongs to no state yet; add it here."),
    };

    /// <summary>What is wrong with a saved state, or null.</summary>
    public string? Problem() =>
        !Enum.IsDefined(State) || !Enum.IsDefined(Reason) ? "names a state or a reason that does not exist"
        : StateOf(Reason) != State ? $"says {State} for the reason {Reason}"
        : string.IsNullOrWhiteSpace(Words) ? "says nothing in words"
        : State == NpcAccessState.Accessible && Obstacle is not null ? "names an obstacle on a clear way"
        : Obstacle is { } o && (string.IsNullOrWhiteSpace(o.Reference) || string.IsNullOrWhiteSpace(o.Name)) ? "names an obstacle without its reference"
        : null;

    /// <summary>Whether a saved state shows the way clear: the one thing that clears an earlier warning. No state, a damaged one and any other state show nothing of the kind.</summary>
    public static bool ProvesClear(NpcAccessNow? now) => now is { State: NpcAccessState.Accessible } && now.Problem() is null;

    /// <summary>The evaluator's answer with the names of the view it was asked in.</summary>
    public static NpcAccessNow Of(NpcAccessResult r, AccessScene? scene, Func<FormKey, string> name)
    {
        NpcObstacleNow? obstacle = null;
        if (r.State != NpcAccessState.Accessible && scene is not null && r.By is { } by && (by.Blocker ?? by.Owner) is var index && index >= 0 && index < scene.Refs.Count)
            obstacle = new(scene.Refs[index].Key.ToString(), name(scene.Refs[index].Key), scene.Refs[index].Plugin, by.Contact, by.Blocker is not null);
        return new(r.State, r.Reason, NpcAccessWords.Of(r))
        {
            Obstacle = obstacle, From = r.By?.Start.Kind, FromReference = r.By?.Start.Of.ToString(), Where = r.By?.Where is { } p ? [p.X, p.Y, p.Z] : null,
            ResidentsOnly = r.ResidentsOnly, OwnersNotRead = r.OwnersNotRead.Count > 0 ? r.OwnersNotRead : null,
        };
    }
}
