namespace Workbench;

/// <summary>SC-1, SC-5: the settings save's one not-kept fact (<see cref="Launcher.NotKept"/>): the settings this session
/// changed that are not in the file, by their place in it (<paramref name="Paths"/>, the first refused first), and the latest
/// refusal's note (<paramref name="Cause"/>: its line gives the cause, its detail what to do). Every place that says a setting
/// is not saved says it from here.</summary>
internal sealed record NotKeptFact(IReadOnlyList<string> Paths, KeptNote Cause)
{
    /// <summary>A path that names a refused change no setting was found to differ for (its words follow).</summary>
    internal const string Unnamed = "?";

    /// <summary>The settings by their controls' labels, each once, the first refused first.</summary>
    internal IReadOnlyList<string> Names => Paths.Select(Label).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The latest refusal's cause, as its line says it after the colon ("another program has the settings file open").</summary>
    internal string Reason
    {
        get
        {
            var l = Cause.Line.Trim().TrimEnd('.');
            int i = l.LastIndexOf(": ", StringComparison.Ordinal);
            return i < 0 ? l : l[(i + 2)..];
        }
    }

    /// <summary>SC-5: the one line: the setting refused first, "and N more", and the latest cause.</summary>
    internal string Line => Names is var n && n.Count > 1 ? $"{n[0]} and {n.Count - 1} more not saved yet: {Reason}." : $"{n[0]} not saved yet: {Reason}.";

    /// <summary>SC-6: what is behind the line's "?", in two labelled parts: what is not saved, and why and what to do.</summary>
    internal string More => $"Not saved yet: {string.Join(", ", Names)}. In use now.\nWhy, and what to do: {Cause.More ?? Callout.Sentence(Cause.Line)}";

    /// <summary>The line beside one setting this fact names (a folder box, Open profile, the Colours and Controls lines).</summary>
    internal KeptNote Local => new($"Not saved yet: {Reason}.", More, Held: true);

    /// <summary>SC-5: a setting's name as its control says it on screen.</summary>
    internal static string Label(string path)
    {
        if (path.StartsWith(Unnamed, StringComparison.Ordinal)) return Callout.Sentence(path[Unnamed.Length..]).TrimEnd('.');
        var parts = path.Split('/', 3);
        string rest = parts.Length > 2 ? parts[2] : "";
        switch (parts[0])
        {
            case "profile": return "The profile";
            case "output": return "Output folder";
            case "workFolder": return "Work folder";
            case "weather": return "Weather";
            case "clouds": return "Clouds";
            case "dragonLanding": return "Dragon landing markers";
            case "report": return "What a scan reports";
            case "navColours": return "Navmesh colours";
            case "colours":
                if (parts.Length < 2) return "Colours";
                if (Enum.TryParse<Palette.Role>(parts[1], out var role))
                {
                    var key = Palette.Info(role).Key;
                    return "The " + (key.StartsWith("the ", StringComparison.Ordinal) ? key[4..] : key) + " colour";
                }
                return "Colours";
            case "controls":
                if (parts.Length < 2) return "Controls";
                return Enum.TryParse<ViewGestures.Act>(parts[1], out var act) ? "The control to " + ViewGestures.Info(act).Does : "Controls";
            case "view":
                return (parts.Length > 1 ? parts[1] : "") switch
                {
                    "farGrid" => "Far grid",
                    "followCamera" => "Follow camera",
                    "preloadCells" => "Preload cells",
                    "frameRate" => "Frame rate",
                    "drawThrough" => "Draw through",
                    "snapGrid" or "snapTurn" => "Snap",
                    "lod" => "LOD",
                    "lodKindsOff" => rest.Length > 0 ? "LOD " + rest : "LOD kinds",
                    "markerKindsOff" => rest.Length > 0 ? rest + " markers" : "Marker kinds",
                    "layers" => rest.Length > 0 ? "The " + rest + " layer" : "Layers",
                    "options" => rest.Length > 0 ? "The " + rest + " option" : "Layer options",
                    _ => "The 3D view's switches",
                };
            default: return Callout.Sentence(path).TrimEnd('.');
        }
    }
}
