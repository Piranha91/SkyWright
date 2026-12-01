using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using SkyWright.Core;

namespace Workbench;

/// <summary>The view's one seam to the core: the plan (<see cref="ParentDelta.Plan"/>, with the modder's takes), whose
/// <see cref="ParentPlan.Rows"/> and <see cref="ParentPlan.MadeFromOf"/> carry every value, outcome and reason the view
/// shows. The app never decides a change, a conflict or a winner: it asks again with new takes.</summary>
internal interface IParentRecordSource
{
    /// <summary>The record's name for the view's title ("Cell WhiterunBanneredMare 000800:Skyrim.esm").</summary>
    string Title { get; }
    /// <summary>The patch the plan builds the record for (the last column).</summary>
    string Destination { get; }
    /// <summary>The plan with these takes applied, or null with the core's one-sentence refusal.</summary>
    ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal);
}

/// <summary>The core's plan through its public read entries: <see cref="ParentDelta.Plan(LoadOrderResolver.IndexView,
/// LoadOrderResolver.OverlaySession, FormKey, string, IReadOnlyList{ParentTake}?, out string?)"/> for a parent the patch does
/// not hold yet, and the held-parent overload when <paramref name="held"/> is the patch's own copy.</summary>
internal sealed class CoreParentRecordSource : IParentRecordSource
{
    readonly LoadOrderResolver.IndexView _view;
    readonly LoadOrderResolver.OverlaySession _session;
    readonly FormKey _record;
    readonly IMajorRecordGetter? _held;
    readonly IReadOnlySet<string>? _heldMasters;

    internal CoreParentRecordSource(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, FormKey record, string destination,
                                    IMajorRecordGetter? held = null, IReadOnlySet<string>? heldMasters = null)
    {
        _view = view; _session = session; _record = record; Destination = destination; _held = held; _heldMasters = heldMasters;
        var body = held ?? view.FetchRecord(session, view.TouchingPlugins(record)?.LastOrDefault() ?? record.ModKey.FileName.String, record);
        string kind = body switch
        {
            Mutagen.Bethesda.Skyrim.ICellGetter => "Cell", Mutagen.Bethesda.Skyrim.IWorldspaceGetter => "Worldspace",
            Mutagen.Bethesda.Skyrim.IDialogTopicGetter => "Dialogue topic", _ => "Record",
        };
        Title = string.Join(' ', new[] { kind, body.EditorID, FormIdToken.Of(record) }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public string Title { get; }
    public string Destination { get; }

    public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal) =>
        _held is null
            ? ParentDelta.Plan(_view, _session, _record, Destination, takes, out refusal)
            : ParentDelta.Plan(_view, _session, _record, Destination, _held, _heldMasters ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase), takes, out refusal);
}

/// <summary>A row's words. The group is the core's subrecord signature where it has one, with the field's modeled name
/// ("XCLL - Lighting"); the row is the element's modeled path below its group, camel case split into words ("Fog Near",
/// "Ambient Colors › Directional X Plus"). No label is made up: SkyWright has no source for SSEEdit's own labels.</summary>
internal static class RecordConflictNames
{
    internal static string Group(ParentRow row) =>
        row.GroupSignature is { Length: > 0 } sig ? $"{sig} - {Words(row.Group)}" : Words(row.Group);

    internal static string Name(string element)
    {
        var parts = element.Split('.');
        return parts.Length == 1 ? Words(parts[0]) : string.Join(" › ", parts.Skip(1).Select(Words));
    }

    /// <summary>"AmbientColor" as "Ambient Color"; "Quad1" as "Quad 1".</summary>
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
