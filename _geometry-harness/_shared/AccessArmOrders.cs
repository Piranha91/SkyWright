using System.Text.Json;
using System.Text.Json.Serialization;
using SkyWright.Core;

namespace HarnessShared;

// The arm-orders file of the access checks, apart from the arms themselves (AccessArms.cs) because runcontrol writes it and the
// probe reads it: which two of the evaluation's candidate files are compared, and what the selected mods are.

/// <summary>One selected mod of the evaluation: the plugins of it the candidate arm loads, and its folders.</summary>
public sealed record AccessArmSelectionMod(string Mod, IReadOnlyList<string> Plugins, IReadOnlyList<string> Folders);

/// <summary>One arm named in the arm-orders file: its id and its candidate file.</summary>
public sealed record AccessArmRef(string Arm, string Candidate);

/// <summary>The arm-orders file (`--arm-orders`): the previous arm, the candidate arm, the kind of entry and the selection
/// record. Paths of candidate files may be relative to the arm-orders file's own folder.</summary>
public sealed record AccessArmOrders(int Schema, string EntryKind, AccessArmRef Previous, AccessArmRef Candidate,
                                     IReadOnlyList<AccessArmSelectionMod> Selection)
{
    public const int CurrentSchema = 1;
    public const string InPlace = "in-place", Lab = "lab";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The previous and candidate arm ids the access checks accept for an entry kind (10R.1).</summary>
    public static (string Previous, string Candidate)? Pairing(string entryKind) => entryKind switch
    {
        InPlace => ("without-selection", "combined"),
        Lab => ("dependencies", "combined"),
        _ => null,
    };

    /// <summary>One sentence when the file cannot be used as it is; null when it can. Checks the schema, the entry kind, the
    /// pairing of arm ids, the selection record, and that each candidate file exists and names the same arm.</summary>
    public string? Refusal(string folder)
    {
        if (Schema != CurrentSchema)
            return $"The arm-orders file has schema {Schema}, but this program reads schema {CurrentSchema}; write it again with the current runcontrol.";
        if (Pairing(EntryKind) is not { } want)
            return $"The arm-orders file names the entry kind \"{EntryKind}\", which is neither \"{InPlace}\" nor \"{Lab}\"; name one of those two.";
        if (Previous is null || Candidate is null)
            return "The arm-orders file must name both the previous arm and the candidate arm; add the one that is missing.";
        if (!string.Equals(Previous.Arm, want.Previous, StringComparison.Ordinal) || !string.Equals(Candidate.Arm, want.Candidate, StringComparison.Ordinal))
            return $"The access checks compare {want.Previous} with {want.Candidate} in an {EntryKind} entry, not {Previous.Arm} with {Candidate.Arm}; name those two arms.";
        if (Selection is null || Selection.Count == 0)
            return "The arm-orders file names no selected mod, so there is nothing to evaluate; list the mods the entry selects.";
        foreach (var m in Selection)
            if (string.IsNullOrWhiteSpace(m.Mod) || (m.Plugins?.Count ?? 0) == 0 && (m.Folders?.Count ?? 0) == 0)
                return $"The selected mod \"{m.Mod}\" lists neither a plugin nor a folder, so its changes cannot be told apart; list what it holds.";
        foreach (var (role, arm) in new[] { ("previous", Previous), ("candidate", Candidate) })
        {
            string path = PathOf(folder, arm.Candidate);
            if (!File.Exists(path))
                return $"The {role} arm's candidate file {path} does not exist; write the arm-orders file again from the evaluation's candidates folder.";
            string? named;
            try { named = CandidateArm(CandidateFile.Read(path)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            { return $"The {role} arm's candidate file {path} could not be read ({ex.Message.TrimEnd('.')}); write it again from the evaluation."; }
            if (named is not null && !string.Equals(named, arm.Arm, StringComparison.Ordinal))
                return $"The {role} arm's candidate file {path} is the {named} arm, not {arm.Arm}; point the arm-orders file at the {arm.Arm} candidate.";
        }
        return null;
    }

    /// <summary>The arm id a candidate file's provenance records (runcontrol writes it as `arm`); null when it records none.</summary>
    public static string? CandidateArm(CandidateFile c) =>
        c.Provenance is { } p && p.TryGetValue("arm", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;

    public static string PathOf(string folder, string path) => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(folder, path));

    /// <summary>Read and check an arm-orders file; a refusal is thrown as one sentence.</summary>
    public static AccessArmOrders Read(string path)
    {
        AccessArmOrders? a;
        try { a = JsonSerializer.Deserialize<AccessArmOrders>(File.ReadAllText(path), Json); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { throw new InvalidDataException($"The arm-orders file {path} could not be read ({ex.Message.TrimEnd('.')}); write it again with the current runcontrol."); }
        if (a is null) throw new InvalidDataException($"The arm-orders file {path} is empty; write it again with the current runcontrol.");
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        if (a.Refusal(folder) is { } why) throw new InvalidDataException(why);
        return a with
        {
            Previous = a.Previous with { Candidate = PathOf(folder, a.Previous.Candidate) },
            Candidate = a.Candidate with { Candidate = PathOf(folder, a.Candidate.Candidate) },
        };
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>The arm-orders file of an in-place evaluation already on disk: the entry's selection (`selection.mods`, one
    /// selected mod per folder, as runcontrol's record of the choice keeps it), the two candidate files of its candidates folder
    /// (told apart by the arm their provenance records), and per selected mod the plugins its folder holds that the candidate
    /// arm loads (SkyWright.Core.PluginFile.NamesIn, the rule runcontrol's PluginChoice reads a folder by).</summary>
    public static AccessArmOrders FromInPlaceRun(string entryPath, string candidatesDir, string modsDir)
    {
        using var entry = JsonDocument.Parse(File.ReadAllText(entryPath));
        if (!entry.RootElement.TryGetProperty("inPlace", out _))
            throw new InvalidDataException($"{entryPath} is not an in-place entry; this helper writes the arm-orders file of an in-place run only.");
        var mods = entry.RootElement.GetProperty("selection").GetProperty("mods").EnumerateArray().Select(e => e.GetString()!).ToList();
        string? prev = null, cand = null; CandidateFile? candFile = null;
        foreach (var f in Directory.GetFiles(candidatesDir, "*.json").Order(StringComparer.Ordinal))
        {
            var c = CandidateFile.Read(f);
            switch (CandidateArm(c))
            {
                case "without-selection": prev = f; break;
                case "combined": cand = f; candFile = c; break;
            }
        }
        if (prev is null || cand is null || candFile is null)
            throw new InvalidDataException($"{candidatesDir} does not hold both the without-selection and the combined candidate; point it at the evaluation's candidates folder.");
        return OfInPlace(prev, cand, candFile, mods, modsDir);
    }

    /// <summary>The arm-orders file of an in-place evaluation: its two candidate files, the selected mods (one folder each) and,
    /// per mod, the plugins its folder holds that the candidate arm loads.</summary>
    public static AccessArmOrders OfInPlace(string withoutSelection, string combined, CandidateFile combinedFile, IEnumerable<string> mods, string modsDir)
    {
        var loads = combinedFile.Plugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sel = mods.Select(m => new AccessArmSelectionMod(m,
            PluginFile.NamesIn(Path.Combine(modsDir, m)).Where(loads.Contains).Order(StringComparer.OrdinalIgnoreCase).ToList(), [m])).ToList();
        return new AccessArmOrders(CurrentSchema, InPlace, new AccessArmRef("without-selection", withoutSelection), new AccessArmRef("combined", combined), sel);
    }

    /// <summary>The selected mod a plugin belongs to (null: none).</summary>
    public string? ModOfPlugin(string plugin) =>
        Selection.FirstOrDefault(m => m.Plugins.Contains(plugin, StringComparer.OrdinalIgnoreCase))?.Mod;
}
