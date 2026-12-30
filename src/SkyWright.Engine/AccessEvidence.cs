namespace SkyWright.Engine;

// Contract surfaces stage S2's red cases need (plan sections 12.7, 13.1 to 13.7): what a use's two comparisons, its starts, its
// walk dependencies, a reuse decision, an assessment outcome, an identity coverage comparison and a mesh comparison look like.
// Shapes only: the checks fill them in stage S2. The function at the end is a stub in the manner of AccessEntryPoints.

/// <summary>Which of the two observations of plan 13.1 a comparison is: the literal one (the previous setup against the
/// combined one) or the viable-version one (a version of the use that an evaluated mod supplies, in the setup that supplies
/// it, against the combined one).</summary>
public enum AccessComparisonKind { Literal, ViableVersion }

/// <summary>What one comparison showed: a loss, no loss, a comparison left open (with its reason), or no previous use.</summary>
public enum AccessComparisonVerdict { Loss, NoLoss, Open, NoPreviousUse }

/// <summary>The three outcomes of "no previous use" (plan 10R.11), kept apart: the use's own inputs (its actor, start or
/// package) are not in the earlier setup; the target is not in it; or the version was measured and failed in its own
/// setup.</summary>
public enum NoPreviousUseKind { MissingInputs, MissingTarget, MeasuredFailure }

/// <summary>One saved observation of a use with its direction (plan 13.1): from <paramref name="From"/> (an
/// <see cref="AccessPreviousState.Key"/>) to <paramref name="To"/> (an arm id, the candidate arm), what it showed, which
/// outcome of "no previous use" when that is the verdict, the step it failed at, and why it stayed open.</summary>
public sealed record AccessComparison(AccessComparisonKind Kind, string From, string To, AccessComparisonVerdict Verdict,
                                      NoPreviousUseKind? NoPreviousUse = null, AccessStep? Step = null, NotAssessedReason? Open = null);

/// <summary>How a start enters a room (plan 13.3): an NPC arriving through a load door, an actor placed in the cell, or a
/// named actor's own place.</summary>
public enum AccessStartKind { DoorArrival, PlacedActor, NamedActor }

/// <summary>One start of a reach search: its kind and the reference it stands for (the door or the actor).</summary>
public sealed record AccessStart(AccessStartKind Kind, string Subject);

/// <summary>Why a start is not among those a clear way was found from. <c>NoPlace</c>: no body has a place to stand there. <c>NoPlaceForSure</c>: one that is given every allowance has, the one a clear way is proved for has none.
/// <c>OnlyWithAllowance</c>: the walk gets there only with every allowance. <c>NoWayFound</c>: not even then. <c>NotAtTheObject</c>: the proved walk comes to the ground around the object, and a later step was not shown from there.
/// <c>InOneDoorPosition</c>: the proved walk gets there with the doors in question in one position that was judged, and not in every one. <c>HangsOnDoor</c>: no position that was judged proves it, and they do not agree on what it falls short by: it is
/// not the same in each, or one of them says nothing of this start. What it falls short by in the same way each time is said by its own kind.</summary>
public enum AccessStartGap { NoPlace, NoPlaceForSure, OnlyWithAllowance, NoWayFound, NotAtTheObject, InOneDoorPosition, HangsOnDoor }

/// <summary>A start that was judged for a use another start gets to, and did not get there itself: that a use is clear from one start says nothing of this one.</summary>
public sealed record AccessStartNotReaching(AccessStartKind Kind, string Subject, AccessStartGap Gap);

/// <summary>What a placed start is, where it is not one known NPC's: a levelled list fills it when the room loads, what stands there was not read, or it is nobody who walks (dead at load, no person).</summary>
public enum AccessStartFill { LevelledList, NotRead, Nobody }

public sealed record AccessStartNotOneNpc(string Subject, AccessStartFill Fill);

/// <summary>A user by the records who starts in the object's own room and is not among the starts that got there, though the use is clear from another: the placed reference and name, what the start is where it is not that one NPC's own, and how far
/// the check got from it. It says neither that the walk is blocked nor that anything took it away.</summary>
public sealed record AccessUserNotReaching(string Actor, string Name, AccessStartFill? Fill, AccessStartGap Gap);

/// <summary>What a named use depends on in one setup (plan 13.4), as the check saves it: the actor, every cell and door on its
/// walks, the outdoor squares it crosses ("world:x,y") and each walk that could not be followed. It mirrors the harness's
/// AccessNamedDependency, which the engine cannot reference.</summary>
public sealed record AccessWalkDependency(string Setup, string Actor, IReadOnlyList<string> Cells, IReadOnlyList<string> Doors,
                                          IReadOnlyList<string> OutdoorSquares, IReadOnlyList<string> Withheld);

/// <summary>The kinds of input a saved result's reuse key holds (plan 12.7 (7), 12.9 (4)).</summary>
public enum AccessReuseInputKind { UnitAccessContent, RecordToken, UseInput, Calibration, ModelVersion, MovementSetup }

/// <summary>Whether a cell's saved answer was reused, and when it was refused, which kind of input changed and where
/// (<paramref name="Changed"/>: the cell or the setting that differs).</summary>
public sealed record AccessReuseDecision(string Cell, bool Reused, AccessReuseInputKind? RefusedFor = null, string? Changed = null);

/// <summary>What the stage S2 counts of plan 13.2 hold for one check run: the earlier setups ((i) and (ii)) it built and the
/// cause searches it ran.</summary>
public sealed record AccessWork(int EarlierSetupsBuilt, int CauseSearches)
{
    /// <summary>Undo sets the cause searches measured, each once however many uses it answered (plan 2.8).</summary>
    public int UndoSetsTried { get; init; }

    /// <summary>Undo sets refused because they would leave objects without their switch, each once; rooms holding an object whose presence the records do not decide; and the uses not assessed for one.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int UndoSetsLeavingObjects { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int RoomsUndecided { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int UsesUndecided { get; init; }

    /// <summary>Cause searches that stopped at the measurement budget of their room.</summary>
    public int BudgetStops { get; init; }

    /// <summary>Larger sets tried where only likely repairs were found, over all uses; the combinations looked at for them; and the uses whose search stopped at its bound on them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int UndoSetsPastLikely { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int UndoSetsLookedAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public int PastLikelyStops { get; init; }

    /// <summary>Re-measurements of a room with units undone, per room and pass: how many undo sets were walked there.</summary>
    public IReadOnlyList<AccessRemeasurement> Remeasured { get; init; } = [];
}

/// <summary>How many undo sets a room was walked with in one pass during the cause searches.</summary>
public sealed record AccessRemeasurement(string Cell, AccessPass Pass, int UndoSets);

/// <summary>The reach searches of one pass in one room of one setup (plan 13.51, 13.54 (1)): <paramref name="Requests"/> reaches
/// asked for (a reach already walked for the same starts and rules is served again without a walk), <paramref name="Reaches"/>
/// walked, <paramref name="StartSets"/> distinct sets of start samples among those walked, <paramref name="MovesTested"/> directed
/// moves tested while walking (a step to a neighbouring sample, or the strip crossings or gap crossings out of one sample, each
/// counted once), <paramref name="MovesRepeated"/> of those a test of a move already tested under the same rules in an earlier
/// walk of the same room, <paramref name="UsesServed"/> distinct uses whose measurement asked for a reach here, and
/// <paramref name="Seconds"/> spent walking.</summary>
public sealed record AccessReachWork(string Setup, string Cell, AccessPass Pass, int Requests, int Reaches, int StartSets, int MovesTested,
                                     int MovesRepeated, int UsesServed, double Seconds)
{
    public double UsesPerReach => Reaches == 0 ? 0 : (double)UsesServed / Reaches;
    public double SecondsPerReach => Reaches == 0 ? 0 : Seconds / Reaches;
}

/// <summary>One room's table in one setup and pass (plan 13.168): its samples, the places whose samples were found
/// (<paramref name="Starts"/>), the pieces and moves of the pass's own rules with the samples grouped into them, the searches of a
/// body's space, the seconds working the table out, how often a question went over every sample, and, where the room was
/// released before the end of the run, roughly the bytes let go.</summary>
public sealed record AccessRoomTableWork(string Setup, string Cell, AccessPass Pass, int Samples, int Starts, int Pieces, int SamplesGrouped, long Moves, long BodyTests,
                                         double TableSeconds, int SampleScans, long BytesReleased)
{
    /// <summary>Of <see cref="BodyTests"/>, those of bodies with the head room set aside.</summary>
    public long BodyTestsHeadRoomAside { get; init; }
}

/// <summary>What the uses of one judged room cost: all their seconds, of these the seconds reading rooms and setups, working
/// tables out and naming reasons, and the seconds of the slowest use after the first.</summary>
public sealed record AccessRoomCost(string Cell, int Uses, double Seconds, double ReadingSeconds, double TableSeconds, double NamingSeconds, double SlowestLaterUse)
{
    /// <summary>Of <see cref="TableSeconds"/>, what telling a narrow opening beside a seat from a closed side took.</summary>
    public double NarrowOpeningSeconds { get; init; }
    /// <summary>The walk made once more with the head room set aside, beside the reading, tables and naming done during it.</summary>
    public double SecondWalkSeconds { get; init; }
    /// <summary>That walk with the reading, tables and naming done during it: part of the other figures, never added to them.</summary>
    public double SecondWalkWholeSeconds { get; init; }
    /// <summary>How many uses were walked once more with the head room set aside (AccessCheckInput.PastHeadRoom).</summary>
    public int SecondWalks { get; init; }
    /// <summary>Judging uses again with a door that starts open in another of its positions, everything done during it included, the invisible boxes judged in those positions too.</summary>
    public double DoorPositionSeconds { get; init; }
    /// <summary>How many such judgings were made, and how many uses were asked for more than one other position or combination.</summary>
    public int DoorPositionJudgings { get; init; }
    public int UsesWithDoorCombinations { get; init; }
    /// <summary>Uses of the room judged once more with the invisible boxes standing that no measured rule settles, and what that took, with the doors as first taken alone. No part of <see cref="PhaseSeconds"/>. The boxes judged in another
    /// position of a door are counted in neither: their time is in <see cref="DoorPositionSeconds"/>, so the two times do not overlap and this one is not all the time boxes took.</summary>
    public int UsesJudgedWithBoxes { get; init; }
    public double BoxSeconds { get; init; }

    /// <summary>Reading, tables, naming and the second walk: every second is counted in one of them, so together they never pass
    /// <see cref="Seconds"/>.</summary>
    public double PhaseSeconds => ReadingSeconds + TableSeconds + NamingSeconds + SecondWalkSeconds + DoorPositionSeconds;
    /// <summary>Seconds per use beside those phases. Below zero would mean that time was counted twice, and is not hidden.</summary>
    public double SecondsPerUse => Uses == 0 ? 0 : (Seconds - PhaseSeconds) / Uses;
}

/// <summary>The NPC check's progress as it goes (coordinator, turn 10): <paramref name="UsesDone"/> of <paramref name="UsesTotal"/>
/// uses finished (judged, or left open at the run's budget), the room in progress and the use; <paramref name="Judged"/> false
/// before the use is measured and when it was left open at the budget.</summary>
public sealed record AccessCheckProgress(int UsesDone, int UsesTotal, string Cell, string Use, bool Judged)
{
    /// <summary>What this use alone cost, told when it is finished (null before).</summary>
    public AccessUseCost? Cost { get; init; }
}

/// <summary>What one use cost beside what earlier uses had already worked out: its seconds and the part of them spent naming why
/// a pass stopped, the reaches it asked for and those walked for it (the others were an earlier walk's, served again), the
/// samples taken and moves worked out in its walks, and the rooms whose walking ground was built for it.</summary>
public sealed record AccessUseCost(double Seconds, double NamingSeconds, int ReachesAsked, int ReachesWalked, long Samples, long Moves, int GroundsBuilt)
{
    /// <summary>What its looks for short ways cost (no look: all zero).</summary>
    public AccessWayWork Ways { get; init; } = new();
}

/// <summary>The NPC check's heartbeat (coordinator, turn 10): sent at a fixed interval while the check runs, whatever step it is
/// in, so a long step is never silent: the step (<c>building a setup</c>, <c>reading a room</c>, <c>measuring a use</c>,
/// <c>reach</c>, <c>way outdoors</c>, <c>naming why</c>), its setup, room and use, and the
/// counts so far: samples taken from reach queues, moves tested, rooms read, seconds since the check began.</summary>
public sealed record AccessCheckHeartbeat(string Step, string Setup, string Cell, string Use, long SamplesExpanded, long MovesTested, int RoomsRead, double Seconds);

/// <summary>A room whose scene a setup's check read although the run did not ask for it (not among
/// <see cref="AccessCheckInput.Cells"/>).</summary>
public sealed record AccessRoomRead(string Setup, string Cell);

/// <summary>The search work of one check run (plan 13.51 (4), 13.54 (1)): the reaches per setup, room and pass, the rooms read
/// beyond those asked for, and the seconds spent naming why a pass stopped (the evidence a finding states, apart from the
/// reaches that decide it and from the reading and table work done on the way).</summary>
public sealed record AccessSearchWork(IReadOnlyList<AccessReachWork> Reaches, IReadOnlyList<AccessRoomRead> RoomsReadBeyond, double EvidenceSeconds)
{
    public static readonly AccessSearchWork None = new([], [], 0);

    /// <summary>What each room's table cost and held, per setup and pass.</summary>
    public IReadOnlyList<AccessRoomTableWork> Tables { get; init; } = [];
    /// <summary>What the uses of each judged room cost.</summary>
    public IReadOnlyList<AccessRoomCost> Rooms { get; init; } = [];
    /// <summary>Per judged room, the share of samples whose surroundings differ between the setups (only when asked for).</summary>
    public IReadOnlyList<AccessInputShare> Shares { get; init; } = [];
    /// <summary>Rooms read again after they had been released (a cost, never another answer).</summary>
    public int RoomsReadAgain { get; init; }
}

/// <summary>The three outcomes of plan 13.7, kept apart: not assessed, assessed with the same result in both setups, assessed
/// with a change.</summary>
public enum AccessAssessment { Unassessed, Unchanged, Changed }

/// <summary>Coverage by identity for one setup (plan 13.7): the inventory's keys missing from the saved results, saved keys
/// the inventory does not hold, and keys saved more than once.</summary>
public sealed record AccessIdentityCoverageResult(string Setup, IReadOnlyList<string> Missing, IReadOnlyList<string> Unexpected,
                                                  IReadOnlyList<string> Duplicates);

/// <summary>What the mesh comparison of plan 12.7 decided for one file that differs between the arms: identical access content
/// (no unit), collision changed only away from any way or use (screened out, its numbers kept), or passed on to the checks.</summary>
public enum AccessMeshVerdict { NoAccessChange, AwayFromAnyWayOrUse, PassedOn }

/// <summary>One mesh file compared between the arms: the file, the mod that replaces it, the verdict and its numbers.</summary>
public sealed record AccessMeshComparison(string File, string Mod, AccessMeshVerdict Verdict, string Numbers);

/// <summary>Plan 13.7's comparison of keys. STATUS: stub (stage S2 implements it).</summary>
public static class AccessIdentityCoverage
{
    public static AccessIdentityCoverageResult Compare(string setup, IReadOnlyList<string> inventory, IReadOnlyList<string> saved) =>
        new(setup, [], [], []);
}
