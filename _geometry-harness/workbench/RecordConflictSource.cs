using Mutagen.Bethesda.Plugins;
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

    /// <summary>What the plans are made over now (the load order's build); a new value when it changed. Null: never changes.</summary>
    object? Stamp => null;
}

/// <summary>The core's plan through its one read entry, <see cref="ParentDelta.Plan(LoadOrderResolver, FormKey, string,
/// IReadOnlyList{ParentTake}?, out string?)"/>: the core decides whether the patch at <see cref="DestinationPath"/> already
/// holds the record (its own copy is then the top provider) and refuses with the write's own sentence.</summary>
internal sealed class CoreParentRecordSource : IParentRecordSource
{
    readonly Func<(LoadOrderResolver Resolver, IDisposable? Held)> _resolver;
    readonly ProfileView? _profile;

    internal CoreParentRecordSource(LoadOrderResolver resolver, FormKey record, string destinationPath) : this(() => (resolver, null), record, destinationPath) { }

    /// <summary>Over the app's one index of the target's load order (<see cref="ProfileViews"/>): each plan reads the load order
    /// as it is on disk then, so an open view is never planned on an old one, and holds that index while it plans.</summary>
    internal CoreParentRecordSource(ProfileView profile, FormKey record, string destinationPath) : this(() => { var r = profile.Read(); return (r.Resolver, r); }, record, destinationPath) => _profile = profile;

    CoreParentRecordSource(Func<(LoadOrderResolver, IDisposable?)> resolver, FormKey record, string destinationPath)
    {
        _resolver = resolver; Record = record; DestinationPath = destinationPath;
        Destination = Path.GetFileName(destinationPath);
        var (r, held) = resolver();
        using (held) Title = TitleOf(r, record);
    }

    /// <summary>A parent record's name as a modder reads it, its kind, EditorID and FormID ("Cell WhiterunBanneredMare
    /// 000800:Skyrim.esm"), from the winning copy in the index (display only); the FormID alone where it cannot be read.</summary>
    internal static string TitleOf(LoadOrderResolver resolver, FormKey record)
    {
        try
        {
            var view = resolver.Capture();
            using var session = resolver.OpenSession();
            var touching = view.TouchingPlugins(record);
            var body = touching is { Count: > 0 } ? view.FetchRecord(session, touching[^1], record) : null;
            string kind = body switch
            {
                Mutagen.Bethesda.Skyrim.ICellGetter => "Cell", Mutagen.Bethesda.Skyrim.IWorldspaceGetter => "Worldspace",
                Mutagen.Bethesda.Skyrim.IDialogTopicGetter => "Dialogue topic", _ => "Record",
            };
            return string.Join(' ', new[] { kind, body?.EditorID, FormIdToken.Of(record) }.Where(s => !string.IsNullOrEmpty(s)));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { return "Record " + FormIdToken.Of(record); }
    }

    /// <summary><see cref="TitleOf"/> for several records of a target, off the window's thread, for a menu.</summary>
    internal static Task<Dictionary<FormKey, string>> TitlesAsync(WriteTarget target, IEnumerable<FormKey> records) => Task.Run(() =>
    {
        using var held = ProfileViews.For(target).Read();
        return records.Distinct().ToDictionary(r => r, r => TitleOf(held.Resolver, r));
    });

    internal FormKey Record { get; }
    internal string DestinationPath { get; }
    public string Title { get; }
    public string Destination { get; }

    public ParentPlan? Plan(IReadOnlyList<ParentTake> takes, out string? refusal)
    {
        var (resolver, held) = _resolver();
        using (held) return ParentDelta.Plan(resolver, Record, DestinationPath, takes, out refusal);
    }

    /// <summary>The index's build now (read again from disk), when the source plans over the app's one index.</summary>
    public object? Stamp { get { if (_profile is null) return null; using (_profile.Read()) return _profile.Stamp; } }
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
        return parts.Length == 1 ? Words(parts[0]) : string.Join(" › ", parts.Skip(1).Select(Segment));
    }

    /// <summary>A flag bit the editor gives no name (the core names it by its hex value, "0x00000010") reads as its bit number,
    /// said to have no name; no meaning is made up for it.</summary>
    static string Segment(string part)
    {
        if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ulong.TryParse(part[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var v)
            && v != 0 && (v & (v - 1)) == 0)
            return $"bit {System.Numerics.BitOperations.Log2(v)} (no name in the editor)";
        return Words(part);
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
