using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE LOSSES OF AN EARLIER SCAN ANSWERED BY THIS ONE. Whether an object is gone, or a navmesh put back, is looked up in this scan's own records. How the use stands now is AccessUseResult.Now's to say.
sealed partial class NpcAccessScan
{
    /// <summary>A result put together from more than this run's own rooms (rooms whose saved result is used among them), with every row of
    /// <see cref="AccessCheckInput.Base"/> answered from all of it. Whether an object is gone is looked up in this run's own records, never taken from a saved answer.</summary>
    public AccessCheckResult Answered(AccessCheckResult whole) => input.Base is { } earlier ? whole with { BaseAnswers = Answers(earlier, whole) } : whole;

    static string? Refused(AccessCheckResult earlier, AccessCheckResult now, IReadOnlyList<string> fix)
    {
        if (earlier.Configuration is not { } was) return "The earlier result does not name the configuration it ran on.";
        return now.Configuration is { } here ? AccessConfigurationIdentity.RefuseComparison(was, here, fix)?.Text : "This result does not name the configuration it ran on.";
    }

    /// <summary>Every row of an earlier result answered by this run (plan 13.110 ruling 2, <see cref="AccessCheckInput.Base"/>): the
    /// cause still blocks (it is in a proved repair of the use now, or the same loss still has no isolated cause); it no longer
    /// blocks (the use works, or gets past the step it was lost at and the cause alone had repaired it); it is no longer present
    /// (the reference the mod added is not placed any more); or it could not be assessed, with the reason. An absent row is
    /// never read as a repair.</summary>
    IReadOnlyList<AccessRow> Answers(AccessCheckResult earlier, AccessCheckResult done)
    {
        var uses = done.Uses; var check = new AccessRepairCheck(done);
        var found = AccessCauses.Findings([earlier]); var states = new Dictionary<(string Cell, FormKey Navmesh), (AccessNavmeshState? State, string? Why)>();
        var rows = found.Rows.Where(r => r.Use.Kind == AccessCheckKind.NpcAccess).ToList();
        // any difference refuses, the mods compared among them, but for the plugins the caller names as the fix
        var refused = Refused(earlier, done, input.FixPlugins);
        var now = uses.GroupBy(u => AccessIdentity.Use(u.Use), AccessIdentity.Same).ToDictionary(g => g.Key, g => g.First(), AccessIdentity.Same);
        // the change a row names, from the repairs of that very use whose evidence holds, proved or likely: what is saved badly there, or for another use, says nothing of it
        var proof = new AccessRepairCheck(earlier);
        RepairUnit? Named(AccessRow row) => earlier.Uses.Where(u => AccessIdentity.Same.Equals(AccessIdentity.Use(u.Use), AccessIdentity.Use(row.Use))).SelectMany(u => proof.Of(u) is var f ? f.Proved.Concat(f.Likely) : []).SelectMany(r => r.Units).FirstOrDefault(u => AccessIdentity.SameSlot.Equals(u.Cause, row.Cause));
        return rows.Select(r => r with { Status = Status(r) }).ToList();

        RowStatus Status(AccessRow row)
        {
            if (refused is not null) return AccessRecheck.Answer(row, null, null, refused);
            if (!now.TryGetValue(AccessIdentity.Use(row.Use), out var u)) return AccessRecheck.Answer(row, null, null, AccessRecheck.Missing(AccessRecheck.UnderAnotherPackage(row.Use, uses)));
            // with those of the use's other rows: every change of its proved repairs has its own record
            var units = row.ProvedTogether?.SelectMany(x => x).Concat(rows.Where(r => AccessIdentity.Same.Equals(AccessIdentity.Use(r.Use), AccessIdentity.Use(row.Use))).Select(Named).OfType<RepairUnit>()).DistinctBy(x => x.Identity).OrderBy(x => x.Identity, StringComparer.Ordinal).Select(x => Record(row, x)).ToList();
            return AccessRecheck.Answer(row, u, check.Of(u), gone: () => (Named(row) is { } unit ? Gone(row, unit) : default) with { Beside = AccessRecheck.Beside(row).Select(Unknown).FirstOrDefault(x => x is not null) }) with { Units = units };
        }

        // whatever a change did to a placed object, whether it stands there now is not known where its switch could not be read; said in this setup's own spelling of the object, not in the earlier result's
        string? Unknown(RepairUnit unit) => unit.Kind == RepairUnitKind.PlacedReference && FormKey.TryFactory(unit.FormKey, out var k) && Arm(AccessArms.Combined).View is { } view && view.AtLoad(k) == AccessAtLoad.NotDecided
            ? view.SwitchesNotRead?.FirstOrDefault(x => AccessIdentity.SameSlot.Equals(x.Reference, k.ToString()))?.Said ?? new AccessSwitchNotRead(k.ToString(), view.Name(k), view.SwitchUnread(k)?.Said ?? "another object, and that chain could not be read to its end").Said : null;

        // measured absence: the combined setup's own records of the reference the mod had added delete it or switch it off, and the room they give it was read. That the scene of the room holds no such object is
        // no evidence: one whose switch could not be read may be left out of it
        AccessCauseNow Gone(AccessRow row, RepairUnit unit)
        {
            if (Unknown(unit) is { } unknown) return new() { Unknown = unknown };
            if (unit.Kind == RepairUnitKind.NavmeshRecord) return PutBack(row, unit) is var (match, why) && match is not null ? new(AccessNavmeshProof.PutBack, null) { Navmesh = match } : new() { NotShown = why };
            if (unit is not { Kind: RepairUnitKind.PlacedReference, Undo: UndoKind.ReferenceRemoved } || !FormKey.TryFactory(unit.FormKey, out var k) || Arm(AccessArms.Combined).View is not { } view) return default;
            if (view.CellOf(k) is not { } room || view.AtLoad(k) is not { } at) return new(null, "no room is known for it in this scan");
            if (!Read(room)) return new(null, $"{view.Place(room)} could not be read");
            return at switch
            {
                AccessAtLoad.Deleted => new(AccessRecheck.Absent, null), AccessAtLoad.Off => new(AccessRecheck.SwitchedOff, null), _ => default,
            };
        }

        // the same of one change of a set that was proved only together, with its presence where the records give it: what a warning over the whole set rests on
        AccessUnitNow Record(AccessRow row, RepairUnit unit)
        {
            AccessUnitNow NotKnown(string? why) => new(unit.Identity, AccessUnitState.NotKnown) { Why = why };
            if (Unknown(unit) is { } unknown) return NotKnown(unknown);
            if (unit.Kind == RepairUnitKind.NavmeshRecord) return PutBack(row, unit) is var (match, why) && match is not null ? new(unit.Identity, AccessUnitState.PutBack) { Navmesh = match } : NotKnown(why);
            if (unit is not { Kind: RepairUnitKind.PlacedReference, Undo: UndoKind.ReferenceRemoved } || !FormKey.TryFactory(unit.FormKey, out var k) || Arm(AccessArms.Combined).View is not { } view) return NotKnown(null);
            string Open(string why) => $"Whether {view.Name(k)} is still there could not be established: {why}.";
            if (view.CellOf(k) is not { } room || view.AtLoad(k) is not { } at) return NotKnown(Open("no room is known for it in this scan"));
            if (!Read(room)) return NotKnown(Open($"{view.Place(room)} could not be read"));
            return at switch
            {
                AccessAtLoad.Deleted => new(unit.Identity, AccessUnitState.Deleted), AccessAtLoad.Off => new(unit.Identity, AccessUnitState.SwitchedOff),
                AccessAtLoad.On => new(unit.Identity, AccessUnitState.There) { ChangedBy = view.WinnerPlugin(k) is { } by && !AccessIdentity.SameSlot.Equals(by, unit.Plugin) ? by : null },
                _ => NotKnown(null),
            };
        }

        // a navmesh edit put back: this setup's own winning records give the navmesh the state that the proved repairs of that very use walked. Which plugin gives it is not asked
        (AccessNavmeshMatch? Match, string? Why) PutBack(AccessRow row, RepairUnit unit)
        {
            if (!AccessNavmeshProof.IsEdit(unit)) return (null, AccessNavmeshProof.Added);
            if (AccessNavmeshProof.Kept(found.Findings, row, unit.Identity) is var (kept, none) && kept is null) return (null, none);
            if (Arm(AccessArms.Combined).View is not { } view || !Read(kept.Cell) || view.Scene(kept.Cell) is not { } scene || !FormKey.TryFactory(unit.FormKey, out var k)) return (null, AccessNavmeshProof.Unread("its room could not be read"));
            var (now, why) = states.TryGetValue((kept.Cell, k), out var had) ? had : states[(kept.Cell, k)] = AccessNavmeshState.Of(scene, k);
            return now is null ? (null, AccessNavmeshProof.Unread(why!)) : now == kept ? (new(kept, now), null) : (null, AccessNavmeshProof.Differs);
        }

        bool Read(string cell) => Asked(cell) && Arm(AccessArms.Combined).View?.Scene(cell) is not null;
    }
}
