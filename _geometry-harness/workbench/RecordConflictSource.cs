using System.Collections;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SkyWright.Core;

namespace Workbench;

/// <summary>One element row of a parent record as the conflict view lists it: the element's path id as the core names it
/// ("Lighting.AmbientColor"), the group it is shown under and its name in the row, and each plugin's value.</summary>
internal sealed record RecordGridRow(string Property, string Group, string Name, IReadOnlyDictionary<string, ParentValue> Values);

/// <summary>Everything the view shows for one plan beside the plan itself: each plugin's made-from (null for the plugin that
/// defines the record) and every element's row, in the core's element order.</summary>
internal sealed record RecordGrid(IReadOnlyDictionary<string, string?> MadeFrom, IReadOnlyList<RecordGridRow> Rows);

/// <summary>The view's one seam to the core: the plan (<see cref="ParentDelta.Plan"/>, with the modder's takes) and the
/// grid of values it was made over. The app never decides a change, a conflict or a winner: it asks again with new takes.</summary>
internal interface IParentRecordSource
{
    /// <summary>The record's name for the view's title ("cell DeltaCell 000801:Skyrim.esm").</summary>
    string Title { get; }
    /// <summary>The patch the plan builds the record for (the last column).</summary>
    string Destination { get; }
    /// <summary>The plan with these takes applied, or null with the core's one-sentence refusal.</summary>
    ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal);
    /// <summary>Every plugin's value of every element of <paramref name="plan"/>, and what each plugin was made from.</summary>
    RecordGrid Grid(ParentPlan plan);
}

/// <summary>The core's plan through its public read entry, <see cref="ParentDelta.Plan"/>. <see cref="Grid"/> is a STUB until
/// the core lane publishes the values (board request 2026-11-30T16:38:44): it calls the core's own reader, its element list
/// and its made-from closure through reflection, so nothing is recomputed here; when the core makes them public this class
/// calls them directly and the reflection goes.</summary>
internal sealed class CoreParentRecordSource : IParentRecordSource
{
    readonly LoadOrderResolver.IndexView _view;
    readonly LoadOrderResolver.OverlaySession _session;
    readonly FormKey _record;

    internal CoreParentRecordSource(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, FormKey record, string destination)
    {
        _view = view; _session = session; _record = record; Destination = destination;
        var body = view.FetchRecord(session, view.TouchingPlugins(record)?.LastOrDefault() ?? record.ModKey.FileName.String, record);
        string kind = body switch
        {
            Mutagen.Bethesda.Skyrim.ICellGetter => "Cell", Mutagen.Bethesda.Skyrim.IWorldspaceGetter => "Worldspace",
            Mutagen.Bethesda.Skyrim.IDialogTopicGetter => "Dialogue topic", _ => "Record",
        };
        Title = $"{kind} {body.EditorID ?? ""} {FormIdToken.Of(record)}".Replace("  ", " ");
    }

    public string Title { get; }
    public string Destination { get; }

    public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal) =>
        ParentDelta.Plan(_view, _session, _record, Destination, takes, out refusal);

    // ---- the stub: the core's own members, reached by reflection until they are public ----
    static readonly MethodInfo PlanCore = typeof(ParentDelta).GetMethod("PlanCore", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo Read = typeof(ParentDelta).GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly MethodInfo ValueOf = typeof(ParentDelta).GetMethod("Value", BindingFlags.NonPublic | BindingFlags.Static)!;
    static readonly PropertyInfo Units = typeof(ParentPlan).GetProperty("Units", BindingFlags.NonPublic | BindingFlags.Instance)!;
    static readonly MethodInfo Closure = typeof(MadeFrom).GetMethod("Closure", BindingFlags.NonPublic | BindingFlags.Static)!;

    public RecordGrid Grid(ParentPlan plan)
    {
        if (PlanCore is null || Read is null || ValueOf is null || Units is null || Closure is null)
            throw new InvalidOperationException("this build of SkyWright's core does not offer the values the record view reads; rebuild SkyWright from one checkout.");
        // the same plan again, for the provider bodies the core read (the takes do not change them)
        var args = new object?[] { _view, _session, _record, Destination, Array.Empty<ParentTake>(), null, null };
        var again = (ParentPlan?)PlanCore.Invoke(null, args)
            ?? throw new InvalidOperationException((string?)args[6] ?? "the core could not plan this record again; reopen the view.");
        var bodies = (IReadOnlyDictionary<string, IMajorRecordGetter>)args[5]!;
        var units = ((IEnumerable)Units.GetValue(again)!).Cast<object>().ToList();
        var rows = new List<RecordGridRow>();
        foreach (var unit in units)
        {
            string id = (string)unit.GetType().GetProperty("Id")!.GetValue(unit)!;
            var values = new Dictionary<string, ParentValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in plan.Providers)
                if (bodies.TryGetValue(p, out var body))
                    values[p] = (ParentValue)ValueOf.Invoke(null, new[] { Read.Invoke(null, new object[] { body, unit }) })!;
            var (group, name) = RecordConflictNames.Of(id);
            rows.Add(new RecordGridRow(id, group, name, values));
        }
        var made = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string definer = _record.ModKey.FileName.String;
        foreach (var p in plan.Providers)
            made[p] = string.Equals(p, definer, StringComparison.OrdinalIgnoreCase) ? null
                : MadeFrom.Pole(plan.Providers, p, (IReadOnlySet<string>)Closure.Invoke(null, new object[] { _view, p })!);
        return new RecordGrid(made, rows);
    }
}

/// <summary>SSEEdit's names for a parent record's groups and elements. A STUB for the core's display table (board request
/// item 4): the group is the element's head with its SSEEdit signature where it is one of the well-known CELL/WRLD ones,
/// and the name is the last part of the path in words ("FogNear" reads "Fog Near").</summary>
internal static class RecordConflictNames
{
    static readonly Dictionary<string, string> Signatures = new(StringComparer.Ordinal)
    {
        ["RecordFlags"] = "Record Header - Record Flags", ["EditorID"] = "EDID - Editor ID", ["Name"] = "FULL - Name",
        ["Flags"] = "DATA - Flags", ["Grid"] = "XCLC - Grid", ["Lighting"] = "XCLL - Lighting", ["WaterHeight"] = "XCLW - Water Height",
        ["Regions"] = "XCLR - Regions", ["Location"] = "XLCN - Location", ["Water"] = "XCWT - Water", ["Owner"] = "XOWN - Owner",
        ["ImageSpace"] = "XCIM - Image Space", ["EncounterZone"] = "XEZN - Encounter Zone", ["Music"] = "XCMO - Music",
        ["AcousticSpace"] = "XCAS - Acoustic Space", ["LightingTemplate"] = "LTMP - Lighting Template",
    };

    /// <summary>The group a row is listed under and the row's own name.</summary>
    internal static (string Group, string Name) Of(string property)
    {
        var parts = property.Split('.');
        string head = parts[0];
        string group = Signatures.TryGetValue(head, out var sig) ? sig : Words(head);
        string name = parts.Length == 1 ? Words(head) : string.Join(" › ", parts.Skip(1).Select(Words));
        return (group, name);
    }

    /// <summary>"AmbientColor" as "Ambient Color"; "DirectionalXPlus" as "Directional X Plus".</summary>
    internal static string Words(string id)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < id.Length; i++)
        {
            char c = id[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(id[i - 1]) || i + 1 < id.Length && char.IsLower(id[i + 1]) && char.IsUpper(id[i - 1]))) sb.Append(' ');
            else if (i > 0 && char.IsDigit(c) && !char.IsDigit(id[i - 1])) sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
