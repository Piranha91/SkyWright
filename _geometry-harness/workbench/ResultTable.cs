using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Workbench;

/// <summary>Record words a modder reads: a record type in words, and a record by its editor ID or its FormID and plugin,
/// never the four-letter signature or a raw FormKey.</summary>
internal static class RecordWords
{
    internal static string Type(string recordType) => recordType switch
    {
        "REFR" => "placed object",
        "ACHR" => "placed NPC",
        "CELL" => "cell",
        "WRLD" => "worldspace",
        "NAVM" => "navmesh",
        "NAVI" => "navmesh info",
        "LAND" => "landscape",
        "STAT" => "static",
        "NPC_" => "NPC",
        "LIGH" => "light",
        "DOOR" => "door",
        "CONT" => "container",
        "FURN" => "furniture",
        "ACTI" => "activator",
        "TREE" => "tree",
        "FLOR" => "plant",
        "MSTT" => "movable static",
        "QUST" => "quest",
        "LCTN" => "location",
        _ => recordType,
    };

    /// <summary>A base object's type in words: "moveable static" for MoveableStatic.</summary>
    internal static string BaseType(string baseType) =>
        System.Text.RegularExpressions.Regex.Replace(baseType, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    /// <summary>"000891 in Skyrim.esm" for "000891:Skyrim.esm".</summary>
    internal static string Form(string formKey)
    {
        int at = formKey.IndexOf(':');
        return at < 0 ? formKey : $"{formKey[..at]} in {formKey[(at + 1)..]}";
    }

    /// <summary>The plugin a FormKey's record comes from.</summary>
    internal static string Plugin(string formKey) { int at = formKey.IndexOf(':'); return at < 0 ? "" : formKey[(at + 1)..]; }

    /// <summary>A record as named: its editor ID, else its base object's, else its FormID and plugin.</summary>
    internal static string Name(string? editorId, string? baseEditorId, string formKey) =>
        editorId is { Length: > 0 } ? editorId : baseEditorId is { Length: > 0 } ? baseEditorId : Form(formKey);

    /// <summary>A record in a sentence: its type in words, its name, and where its FormID comes from, as
    /// "placed object WRWallStr01Stockades01 (06E9DD in Skyrim.esm)".</summary>
    internal static string Named(string recordType, string? editorId, string? baseEditorId, string formKey)
    {
        var name = Name(editorId, baseEditorId, formKey);
        return $"{Type(recordType)} {name}" + (name == Form(formKey) ? "" : $" ({Form(formKey)})");
    }

    /// <summary>A record field in words: the ones a placed object's rows name most, else the field's own name.</summary>
    internal static string Field(string field) => field switch
    {
        "SkyrimMajorRecordFlags" or "MajorRecordFlagsRaw" => "record flags",
        "Placement" => "position",
        "EnableParent" => "enable parent",
        "LocationReference" => "location reference",
        "Base" => "base object",
        "Scale" => "scale",
        "Ownership" => "owner",
        "Primitive" => "bounds",
        _ => field,
    };

    /// <summary>What a field is, for a modder who has not met it; null for the plain ones.</summary>
    internal static string? FieldMeaning(string field) => field switch
    {
        "SkyrimMajorRecordFlags" or "MajorRecordFlagsRaw" => "Record flags are the record's switches, such as Persistent, Initially Disabled, Visible When Distant and Has Distant LOD.",
        "EnableParent" => "The enable parent is the object whose enabled state this one follows.",
        "LocationReference" => "The location reference ties the object to a location's reference type.",
        "Primitive" => "Bounds are the size of a box, trigger or occlusion primitive.",
        _ => null,
    };

    /// <summary>A change kind in words, as done to the record ("moved", "changed Grid").</summary>
    internal static string Change(string kind) => kind switch
    {
        "MOVE" => "moved", "ROTATE" => "turned", "SCALE" => "rescaled", "DISABLE" => "disabled", "ENABLE" => "enabled", "ADD" => "added",
        "BASE" => "base object swapped", "LOCATION-REF" => "location reference set", "OWNER" => "owner changed",
        "BOUNDS" => "bounds changed", "RECORD-FLAGS" => "record flags changed", "ENABLE-PARENT" => "enable parent changed",
        "OVERLAP" => "overlap",
        _ when kind.StartsWith("FIELD:", StringComparison.Ordinal) => $"changed {Field(kind[6..])}",
        "" => "",
        _ => kind.Replace('-', ' ').ToLowerInvariant(),
    };
}

/// <summary>One results row as the table shows it: a column per thing a modder sorts or reads by. The pair's mods are
/// named, not the pair's id; the result is a colored square (its words in the tooltip).</summary>
internal sealed record ResultTableRow(ResultRow Row, string Line, ResultPair? Pair)
{
    /// <summary>A result's color: green addressed, red not addressed, amber a patch change nothing predicted, grey an overlap not scored.</summary>
    internal static Brush BrushOf(ResultGroup g) => Theme.Brush(g switch
    {
        ResultGroup.Addressed => "#4CAF50",
        ResultGroup.NotAddressed => "#E5534B",
        ResultGroup.PatchChange => "#E0A030",
        _ => "#8A8A8A",
    });

    /// <summary>A small square of a result's color, for the table and the filters.</summary>
    internal static Border Square(ResultGroup g) => new() { Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Background = BrushOf(g), VerticalAlignment = VerticalAlignment.Center };

    public string FormKey => Row.FormKey;
    public string Type => RecordWords.Type(Row.RecordType) + (Row.BaseType is { Length: > 0 } b && Row.RecordType is "REFR" or "ACHR" ? $" ({RecordWords.BaseType(b)})" : "");
    public Brush ResultBrush => BrushOf(Row.Group);
    public string Status => ResultRules.Groups[Row.Group].Words;
    public string Result => Row.Group == ResultGroup.PatchChange
        ? "Other patch edit: " + (Row.Category switch { 3 => "a new value", 4 => "forwards a value", 5 => "not measured", _ => "category " + Row.Category })
        : ResultRules.Groups[Row.Group].Words;
    /// <summary>The mod (or mods) the pair checks, and the one it is checked against, by plugin name.</summary>
    /// <summary>An overlap names the plugins of its own two objects (the selected one's, then the other's), which need not be
    /// the pair's: a pair's mod can clash with a third plugin's object.</summary>
    OverlapWords.Parts? Objects => Row.Lane == "overlap" ? OverlapWords.Parse(Row.Summary) : null;
    public string Mod => Objects is { } o ? o.PluginA : Pair is null ? Row.Pair : string.Join(", ", Pair.Subject);
    public string Against => Objects is { } o ? o.PluginB : Pair is null ? "" : string.Join(", ", Pair.Partner);
    /// <summary>A record row is two mods setting the same field, where only the winner's value is used in game: "record
    /// flags overridden" (the losing mod's value is overridden), not "lost", which read as damage.</summary>
    public string What => Row.Lane == "record" ? $"{RecordWords.Field(Row.Field ?? Row.Kind)} overridden" : RecordWords.Change(Row.Kind);
    /// <summary>The Change cell's tooltip: for a record row, who wins and what the field is.</summary>
    public string WhatTip
    {
        get
        {
            if (Row.Lane != "record") return What;
            var fieldWords = RecordWords.Field(Row.Field ?? Row.Kind);
            var loser = Row.Values.FirstOrDefault(v => v.Label == "losing mod's value")?.Plugin;
            var winner = Row.Values.FirstOrDefault(v => v.Label == "winning mod's value")?.Plugin;
            string who = loser is not null && winner is not null
                ? $"Before the patch, {winner} overrides the {fieldWords} set by {loser}."
                : $"Before the patch, the later plugin supplies this object's {fieldWords}.";
            return who + (RecordWords.FieldMeaning(Row.Field ?? Row.Kind) is { } m ? " " + m : "");
        }
    }
    public string Object => RecordWords.Name(Row.EditorId, Row.BaseEditorId, Row.FormKey);
    /// <summary>The object's FormKey, for its name's tooltip.</summary>
    public string ObjectTip => Row.Place.RefKey ?? Row.FormKey;
    /// <summary>An overlap's other object, after an arrow: " ↔ TreeFallForestShrub01"; empty for other rows.</summary>
    public string OtherObject => Row.Lane == "overlap" && Row.Place.OtherKey is { } o ? " ↔ " + (Row.OtherName is { Length: > 0 } n ? n : RecordWords.Form(o)) : "";
    public string? OtherTip => Row.Lane == "overlap" ? Row.Place.OtherKey : null;
    /// <summary>Both objects, for sorting and the state tools.</summary>
    public string BothObjects => Object + OtherObject;
    public string Where => Row.Where ?? (Row.Place.Cell is { } c ? RecordWords.Form(c) : "");
    /// <summary>Before → after, when both are short enough to read in a cell; else empty (the values pane has them).</summary>
    public string Change
    {
        get
        {
            var before = Row.Values.FirstOrDefault(v => v.Label == "before the patch")?.Text;
            var after = Row.Values.FirstOrDefault(v => v.Label == "the patch sets")?.Text;
            return before is { Length: <= 60 } && after is { Length: <= 60 } && before != after ? $"{before} → {after}" : "";
        }
    }
    public string View => Row.Place.Cell is not null || ResultRules.PlacedOnOpen(Row) ? "" : "no view";
    /// <summary>The row's whole line, for the tooltip.</summary>
    public string Tip => Line;
    public override string ToString() => Line;

    /// <summary>The table's columns, in order: header, the property shown (null: the result square), the width it starts at, and the header's tooltip.</summary>
    internal static readonly (string Header, string? Path, double Width, string Tip)[] Columns =
    {
        ("Object", nameof(BothObjects), 225, "Object name or FormID. An overlap lists both objects."),
        ("Patch comparison", null, 152, "Whether the patch contains a matching edit for this result."),
        ("Change", nameof(What), 150, "The change reported for this record."),
        ("Mod", nameof(Mod), 190, "the mod the pair checks; for an overlap, the plugin of the row's own object (cyan in the view)"),
        ("Against", nameof(Against), 170, "the mod it is checked against; for an overlap, the plugin of the object it passes into (magenta in the view)"),
        ("Type", nameof(Type), 135, "The kind of record."),
        ("FormID and plugin", nameof(FormKey), 150, "The record's local FormID and the plugin that defines it."),
        ("Where", nameof(Where), 170, "the cell it is in"),
        ("Before → after", nameof(Change), 200, "the value before the patch and the one the patch sets, when short"),
        ("View", nameof(View), 70, "'no view' when the row has no place to show; its tooltip says why"),
    };

    /// <summary>A grid view with the table's columns; the result column draws its square.</summary>
    internal static GridView Grid()
    {
        var g = new GridView { AllowsColumnReorder = true };
        foreach (var (h, path, w, tip) in Columns)
        {
            var col = new GridViewColumn { Header = new TextBlock { Text = h, ToolTip = tip, MinWidth = 14, Background = Brushes.Transparent, Tag = path }, Width = w };
            if (path == nameof(What)) col.CellTemplate = TextCell(nameof(What), nameof(WhatTip));
            else if (path == nameof(BothObjects))
            {
                // each object's name with its own FormKey as the tooltip
                var sp = new FrameworkElementFactory(typeof(StackPanel));
                sp.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                sp.AppendChild(TextPart(nameof(Object), nameof(ObjectTip)));
                sp.AppendChild(TextPart(nameof(OtherObject), nameof(OtherTip)));
                col.CellTemplate = new DataTemplate { VisualTree = sp };
            }
            else if (path is not null) col.DisplayMemberBinding = new Binding(path);
            else
            {
                var sq = new FrameworkElementFactory(typeof(Border));
                sq.SetValue(FrameworkElement.WidthProperty, 11.0); sq.SetValue(FrameworkElement.HeightProperty, 11.0);
                sq.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));
                sq.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 6, 0));
                sq.SetBinding(Border.BackgroundProperty, new Binding(nameof(ResultBrush)));
                sq.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(Result)));
                var status = new FrameworkElementFactory(typeof(StackPanel));
                status.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                status.AppendChild(sq);
                status.AppendChild(TextPart(nameof(Status), nameof(Result)));
                col.CellTemplate = new DataTemplate { VisualTree = status };
            }
            g.Columns.Add(col);
        }
        return g;
    }

    static FrameworkElementFactory TextPart(string text, string tip)
    {
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new Binding(text));
        tb.SetBinding(FrameworkElement.ToolTipProperty, new Binding(tip));
        return tb;
    }

    static DataTemplate TextCell(string text, string tip) => new() { VisualTree = TextPart(text, tip) };
}
