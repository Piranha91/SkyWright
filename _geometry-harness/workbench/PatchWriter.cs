using System.Globalization;
using System.Text.Json;

namespace Workbench;

/// <summary>Where the houseCARL server reads and writes: an explicit game Data folder, MO2 mods folder and profile
/// folder (the server's explicit-paths mode), so the profile is never whatever MO2 last had selected; and the Output
/// Folder a new patch's SkyWright folder goes in (null: the instance's mods folder, the server's default lane).</summary>
internal sealed record WriteTarget(string Instance, string Profile, string DataDir, string? Output = null)
{
    /// <summary>A staged profile folder holding the load order the open results were measured on
    /// (<see cref="CandidateProfile"/>), read in place of the profile's own; null reads the profile's.</summary>
    internal string? OrderProfileDir { get; init; }
    /// <summary>The check's plugins in its load order (the arm's candidate file), when the session reads records on it.</summary>
    internal IReadOnlyList<string>? CheckPlugins { get; init; }
    /// <summary>Of <see cref="CheckPlugins"/>, those the check itself added to the profile (the selected mods): the opened
    /// arm's plugins less the bundle's baseline arm's, as the bundle records them (round 3, point 1), never the profile as it
    /// is when the results are opened.</summary>
    internal IReadOnlySet<string>? AddedByCheck { get; init; }
    /// <summary>Item 59: the plugins of a ticked mod the check left out (their boxes unticked), from the check's order file;
    /// the gate names them as such when the profile loads one.</summary>
    internal IReadOnlySet<string>? LeftOutByCheck { get; init; }
    /// <summary>R79: the plugins the check loaded as if checked although MO2 has them off, from the one record of its
    /// plugin choice (SkyWright.Core.ScanPlugins); a write on its results says to check them in MO2.</summary>
    internal IReadOnlySet<string>? SwitchedOnByCheck { get; init; }
    /// <summary>Which file of each of <see cref="CheckPlugins"/> the check's order loads (its mod folder and name), as the
    /// staged order resolves it: two mods can ship the same plugin, and the gate compares the winning file, not the name.</summary>
    internal IReadOnlyDictionary<string, string>? CheckWinners { get; init; }
    /// <summary>Why writes are off for the open results (their load order could not be staged), in one sentence; null when
    /// they are not. Every write is refused with it (<see cref="WriteGate"/>).</summary>
    internal string? WriteRefusal { get; init; }

    /// <summary>This target reading records on the check's load order <paramref name="orderFile"/>: the order staged as a
    /// profile folder under <paramref name="workDir"/> (<see cref="CandidateProfile"/>), and what the check added to the
    /// profile's own order noted, so a write can tell whether the profile changed since (<see cref="WriteGate"/>).</summary>
    internal WriteTarget OnCheckOrder(string orderFile, string workDir)
    {
        const string off = "so writes are off for these results";
        HarnessShared.CandidateFile cand;
        try { cand = HarnessShared.CandidateFile.Read(orderFile); }
        // round 3, point 8: a file of another SkyWright's schema is said in the app's words; the reader's sentence is kept as
        // the inner exception, for the log
        catch (InvalidDataException ex) when (SchemaOf(orderFile) is { } v && v != HarnessShared.ConfigurationIdentity.CurrentSchema)
        {
            throw new InvalidOperationException(v < HarnessShared.ConfigurationIdentity.CurrentSchema
                ? $"these results were written by an older SkyWright, {off}; run the check again to write on them."
                : $"these results were written by a newer SkyWright, {off}; open them in that version to write on them.", ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { throw new InvalidOperationException($"the check's load order file {Path.GetFileName(orderFile)} could not be read ({ex.Message.TrimEnd('.')}), {off}; run the check again to write on them."); }
        // the order is staged over the profile's own files (its implicit plugins among them): only the profile the check ran on
        if (!string.Equals(cand.BaseProfile, Profile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"these results were checked on profile '{cand.BaseProfile}', not on the open profile '{Profile}', {off}; open profile '{cand.BaseProfile}' on the Start page to write on them.");
        // round 4, point 5: an order with no mod list (orderprobe's searched orders) would stage the profile's mod list as it
        // is at opening, so the winning files recorded would not be the check's and a priority swap since would go unseen.
        // The app's own scans record their mod list; results without one record no winners, and writes are off.
        if (cand.Mods is null)
            throw new InvalidOperationException($"these results do not record which mod each plugin came from, {off}; run the check again from SkyWright to write on them.");
        var added = AddedInBundle(orderFile, cand, off);
        string staged;
        Dictionary<string, string> winners;
        try
        {
            staged = CandidateProfile.Stage(orderFile, OwnProfileDir, workDir);
            winners = Winners(SkyWright.Core.Mo2LoadOrder.Build(staged, ModsDir, DataDir, Folders.OverwriteDir).OrderedPaths);
        }
        // round 4, point 3: one sentence each, naming what failed; the reader's own words are the inner exception, for the log.
        // Stage's own sentences (the profile has no folder) pass through as they are.
        catch (SkyWright.Core.ProfileUnreadableException ex)
        { throw new InvalidOperationException(HeldWords(ex, off, "open the results again"), ex); }
        // round 5, point 3: a profile file unreadable for another reason is the profile's, not the Work Folder's
        catch (ProfileReadException ex)
        { throw new InvalidOperationException($"the file {Path.GetFileName(ex.ProfilePath)} of profile '{Profile}' could not be read, {off}; check that Windows lets you read the files in MO2's profile folder, then open the results again.", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException($"the check's load order could not be copied into the Work Folder '{workDir}', {off}; choose a Work Folder you can write to, then open the results again.", ex); }
        var record = cand.Provenance?.GetValueOrDefault(SkyWright.Core.ScanPlugins.Key) is { } rec ? SkyWright.Core.ScanPlugins.Read(rec) : null;
        return this with
        {
            OrderProfileDir = staged,
            CheckPlugins = cand.Plugins.ToList(),
            AddedByCheck = added,
            // B-10 (R93): both from the one record the check wrote (ScanPlugins), never the arm's own leftOut list
            LeftOutByCheck = record?.SelectMany(m => m.LeftOut).ToHashSet(StringComparer.OrdinalIgnoreCase)
                             ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            SwitchedOnByCheck = record?.SelectMany(m => m.SwitchedOn).ToHashSet(StringComparer.OrdinalIgnoreCase),
            CheckWinners = winners,
        };
    }

    /// <summary>A profile file another program holds, in one sentence: which file of which profile, what that stopped
    /// (<paramref name="so"/>) and to let MO2 finish, then <paramref name="then"/>.</summary>
    string HeldWords(SkyWright.Core.ProfileUnreadableException ex, string so, string then) =>
        $"the file {Path.GetFileName(ex.ProfilePath)} of profile '{Profile}' is held open by another program, {so}; let MO2 finish with the profile, then {then}.";

    /// <summary>The schema a candidate file says it is written in, or null when it cannot be read.</summary>
    static int? SchemaOf(string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (string.Equals(prop.Name, "SchemaVersion", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt32(out var v)) return v;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return null;
    }

    /// <summary>The plugins the check added to the profile: those of the arm the results opened on (<paramref name="cand"/>)
    /// that the baseline arm, the profile without the selected mods, does not load. The baseline's candidate file sits beside
    /// <paramref name="orderFile"/>, named by the plan one folder up (a bundle's <c>plan.json</c> and <c>candidates\</c>).</summary>
    static HashSet<string> AddedInBundle(string orderFile, HarnessShared.CandidateFile cand, string off)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(orderFile))!;
        var plan = Path.Combine(Path.GetDirectoryName(dir) ?? dir, "plan.json");
        string? baseFile = null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(plan));
            var arms = doc.RootElement.GetProperty("arms").EnumerateArray().ToList();
            var b = arms.FirstOrDefault(a => a.TryGetProperty("kind", out var k) && k.GetString() == "baseline");
            if (b.ValueKind != JsonValueKind.Object) b = arms.FirstOrDefault(a => a.TryGetProperty("armId", out var id) && id.GetString() == "baseline");
            if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("candidateFile", out var cf) && cf.GetString() is { Length: > 0 } name)
                baseFile = Path.Combine(dir, name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        // round 4, point 4: the modder's sentence; which file was missing or unreadable is the inner exception, for the log
        string noRecord = $"these results do not record which mods the check added, {off}; run the check again to write on them.";
        if (baseFile is null || !File.Exists(baseFile))
            throw new InvalidOperationException(noRecord, new FileNotFoundException($"no baseline load order beside {orderFile} (the plan {plan} names none, or its file is missing)"));
        IReadOnlyList<string> baseline;
        try { baseline = HarnessShared.CandidateFile.Read(baseFile).Plugins; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException) { throw new InvalidOperationException(noRecord, ex); }
        var inBase = baseline.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return cand.Plugins.Where(p => !inBase.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Null when a write may go ahead, else the one sentence refusing it (round 2, point 2). A session on the
    /// check's order writes only while the profile's own load order still agrees with it apart from the plugins the check
    /// added: every plugin the profile loads now is in the check's order, in the same order, and every plugin of the
    /// check's order the profile does not load is one the check added. Anything else (a plugin switched on that the check
    /// did not measure, one switched off that it did, plugins moved) would write from a winner the profile no longer has.</summary>
    internal string? WriteGate()
    {
        if (WriteRefusal is { } no) return no;
        if (CheckPlugins is not { } check) return null;
        var inCheck = check.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // a patch SkyWright wrote (its owner-marked folder) that the modder switched on since is no change from the check:
        // enabling it is what the write's answer asks for (round 3, point 2); only a folder in this target's Output Folder,
        // since the mark travels with a copied folder (round 4, point 2)
        List<string> ownPaths;
        try
        {
            ownPaths = OwnLoadOrder().OrderedPaths
                .Where(p => inCheck.Contains(Path.GetFileName(p)) || !OwnPatch(p))
                .ToList();
        }
        // round 3, point 7 and round 4, point 3: a profile file MO2 holds (or cannot be read) refuses the write in one
        // sentence; the reader's own words go to the log
        catch (SkyWright.Core.ProfileUnreadableException ex)
        {
            WorkbenchHost.Say($"write gate: {ex.Message} ({ex.InnerException?.Message})");
            return HeldWords(ex, "so nothing was written", "write again");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WorkbenchHost.Say("write gate: " + ex.Message);
            return $"the load order of profile '{Profile}' could not be read to compare it with the check's, so nothing was written; let MO2 finish with the profile, then write again.";
        }
        var ownList = ownPaths.Select(p => Path.GetFileName(p)).ToList();
        var ownWin = Winners(ownPaths);
        var ownSet = ownList.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var on = ownList.Where(p => !inCheck.Contains(p)).ToList();
        var off = check.Where(p => !ownSet.Contains(p) && !(AddedByCheck?.Contains(p) ?? false)).ToList();
        // the same plugin from another mod folder (two mods ship it; the modder swapped their priority): round 3, point 3
        var elsewhere = CheckWinners is { } was
            ? ownList.Where(n => inCheck.Contains(n) && was.TryGetValue(n, out var c) && !string.Equals(Path.GetFullPath(c), Path.GetFullPath(ownWin[n]), StringComparison.OrdinalIgnoreCase))
                     .Select(n => $"{n} now comes from {FolderWords(ownWin[n])}, not {FolderWords(was[n])}").ToList()
            : new List<string>();
        // order (round 3, point 4): the plugins both orders load keep the check's relative order. When only a plugin the
        // check added, switched on since, is out of place (MO2 put it where it chose), the refusal says where it goes
        var common = check.Where(ownSet.Contains).ToList();
        var ownCommon = ownList.Where(inCheck.Contains).ToList();
        bool moved = false;
        if (on.Count == 0 && off.Count == 0 && elsewhere.Count == 0 && !common.SequenceEqual(ownCommon, StringComparer.OrdinalIgnoreCase))
        {
            var added = AddedByCheck ?? new HashSet<string>();
            if (!common.Where(n => !added.Contains(n)).SequenceEqual(ownCommon.Where(n => !added.Contains(n)), StringComparer.OrdinalIgnoreCase)) moved = true;
            else
            {
                int k = Enumerable.Range(0, common.Count).First(i => !string.Equals(common[i], ownCommon[i], StringComparison.OrdinalIgnoreCase));
                var stray = added.Contains(common[k]) ? common[k] : ownCommon[k];
                int at = common.FindIndex(n => string.Equals(n, stray, StringComparison.OrdinalIgnoreCase));
                string? prev = at > 0 ? common[at - 1] : null, next = at + 1 < common.Count ? common[at + 1] : null;
                var where = prev is null ? $"first, before {next}" : next is null ? $"last, after {prev}" : $"right after {prev} and before {next}";
                return $"{stray} loads at another place in profile '{Profile}' than in the check, so nothing was written; in MO2's Plugins tab put it {where}, where the check measured it, or run the check again, then write.";
            }
        }
        if (on.Count == 0 && off.Count == 0 && elsewhere.Count == 0 && !moved) return null;
        // item 59: a plugin the modder left out of the check (unticked under its mod) that the profile loads was never measured
        var leftOn = on.Where(p => LeftOutByCheck?.Contains(p) ?? false).ToList();
        if (leftOn.Count == on.Count && off.Count == 0 && elsewhere.Count == 0 && !moved)
            return $"profile '{Profile}' loads {Names(leftOn)}, which the check left out ({(leftOn.Count == 1 ? "its box was" : "their boxes were")} unticked under the mod), so nothing was written; "
                   + $"switch {(leftOn.Count == 1 ? "it" : "them")} off in MO2's Plugins tab, or check {(leftOn.Count == 1 ? "it" : "them")} too, then write.";
        var what = new List<string>();
        on = on.Except(leftOn).ToList();
        if (leftOn.Count > 0) what.Add($"{Names(leftOn)} on, which the check left out");
        if (on.Count > 0) what.Add($"{Names(on)} switched on");
        if (off.Count > 0) what.Add($"{Names(off)} switched off");
        if (elsewhere.Count > 0) what.Add(string.Join("; ", elsewhere.Take(3)) + (elsewhere.Count > 3 ? $"; and {elsewhere.Count - 3} more from another mod" : ""));
        if (moved) what.Add("plugins moved");
        return $"the load order of profile '{Profile}' changed since the check ({string.Join("; ", what)}), so nothing was written; run the check again, then write.";
    }

    /// <summary>Is <paramref name="plugin"/> a patch SkyWright wrote for this target: its folder sits directly in the
    /// target's Output Folder and carries SkyWright's owner mark, or it is a navmesh set repair this app noted there with
    /// the bytes it wrote (<see cref="RepairLedger"/>; navedit's folders carry no mark, round 4, point 1).</summary>
    bool OwnPatch(string plugin)
    {
        // Output Folder paths in the one rule that owns them (round 5, point 4)
        var folder = SkyWright.Core.OutputFolderPolicy.Full(Path.GetDirectoryName(Path.GetFullPath(plugin))!);
        var root = SkyWright.Core.OutputFolderPolicy.Full(PatchRoot);
        return string.Equals(SkyWright.Core.OutputFolderPolicy.Full(Path.GetDirectoryName(folder)!), root, StringComparison.OrdinalIgnoreCase)
            && (SkyWright.Core.HousecarlOwnerMeta.MarksOwned(folder) || RepairLedger.Holds(root, plugin));
    }

    /// <summary>Each plugin's file by name: the order's winner of each name, last listed winning.</summary>
    static Dictionary<string, string> Winners(IEnumerable<string> paths)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths) d[Path.GetFileName(p)] = p;
        return d;
    }

    /// <summary>Where a plugin's file sits, in the modder's words: a mod's folder by its name, else the folder it is in.</summary>
    string FolderWords(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (string.Equals(Path.GetDirectoryName(dir), Path.GetFullPath(ModsDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return $"mod '{Path.GetFileName(dir)}'";
        if (string.Equals(dir, Path.GetFullPath(DataDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "the game's Data folder";
        if (string.Equals(dir, Path.GetFullPath(Folders.OverwriteDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return "MO2's overwrite folder";
        return $"'{dir}'";
    }

    static string Names(List<string> l) => l.Count <= 3 ? string.Join(", ", l) : string.Join(", ", l.Take(3)) + $" and {l.Count - 3} more";
    /// <summary>The folder new patches' SkyWright folders are made in.</summary>
    internal string PatchRoot => Output ?? ModsDir;
    internal string Game => Path.GetDirectoryName(Path.GetFullPath(DataDir.TrimEnd('\\', '/')))!;
    internal SkyWright.Core.Mo2FolderPaths Folders { get; } = SkyWright.Core.Mo2Instance.Folders(Instance);
    internal string ModsDir => Folders.ModsDir;
    internal string ProfileDir => OrderProfileDir ?? OwnProfileDir;
    /// <summary>The profile's own folder in the instance, whatever order the session reads.</summary>
    internal string OwnProfileDir => Path.Combine(Folders.ProfilesDir, Profile);

    /// <summary>The target's load order as the in-process houseCARL service reads it: the profile's lists over the game's
    /// Data folder, the mods folder and MO2's overwrite folder, relocated or not. Every read of the target's plugins in
    /// order goes through this one, so none misses a plugin MO2 put in overwrite.</summary>
    internal SkyWright.Core.Mo2OrderResult LoadOrder() => SkyWright.Core.Mo2LoadOrder.Build(ProfileDir, ModsDir, DataDir, Folders.OverwriteDir);
    /// <summary>The profile's own load order as MO2 has it now (<see cref="OwnProfileDir"/>), whatever order the session
    /// reads records on: for the guards that ask what the modder's game will load.</summary>
    internal SkyWright.Core.Mo2OrderResult OwnLoadOrder() => SkyWright.Core.Mo2LoadOrder.Build(OwnProfileDir, ModsDir, DataDir, Folders.OverwriteDir);
    public override string ToString() => $"instance '{Instance}', profile '{Profile}'" + (Output is null ? "" : $", output '{Output}'");
}

/// <summary>Writes the staged edits as placement overrides through houseCARL's own write path (<c>housecarl_apply</c>;
/// <c>housecarl_records</c> to check and read back), its tool code compiled in (<see cref="HousecarlLibrary"/>): no
/// houseCARL program is started. Opened by <see cref="OpenInProcess"/>; the app's callers get one from
/// <see cref="HousecarlWriters"/>.</summary>
internal sealed class PatchWriter : IAsyncDisposable
{
    readonly HousecarlLibrary _library;
    internal WriteTarget Target { get; }
    internal string CodePath { get; }
    internal string ReaderBuild { get; }
    internal Action<string> Log { get; }

    PatchWriter(HousecarlLibrary library, WriteTarget target, string exe, string sha, Action<string> log)
    { _library = library; Target = target; CodePath = exe; ReaderBuild = sha; Log = log; }

    /// <summary>The refusals before anything opens: the Output Folder rule, the rulebook, the profile.</summary>
    static void Preflight(WriteTarget target, string corpusPath)
    {
        if (target.Output is null)
            throw new InvalidOperationException($"writes to {target} are refused: no Output Folder is chosen; choose an Output Folder on the Start page (the instance's mods folder itself is allowed).");
        if (OutputFolderRule.Check(target.PatchRoot, target.Instance, target.Profile, target.Game) is { } why)
            throw new InvalidOperationException($"writes to {target} are refused: {why}");
        if (!File.Exists(corpusPath))
            throw new InvalidOperationException($"the SkyWright rulebook is not at '{corpusPath}'; run scripts\\build.ps1 -Rulebook, or set WB_CORPUS.");
        if (!Directory.Exists(target.OwnProfileDir))
            throw new InvalidOperationException($"the profile folder '{target.OwnProfileDir}' does not exist; name a profile of that instance.");
    }

    /// <summary>houseCARL's code in this process against <paramref name="target"/>, with no program started, after the
    /// refusals of <see cref="Preflight"/>. <paramref name="dataDir"/> holds its store and spilled results.</summary>
    internal static PatchWriter OpenInProcess(WriteTarget target, string dataDir, string corpusPath, Action<string> log)
    {
        Preflight(target, corpusPath);
        var lib = HousecarlLibrary.Open(target, dataDir, corpusPath);
        log($"SkyWright in process: {HousecarlLibrary.AssemblyPath} ({HousecarlLibrary.Identity}); writes go to {target}");
        return new PatchWriter(lib, target, HousecarlLibrary.AssemblyPath, HousecarlLibrary.Identity, log);
    }

    /// <summary>One houseCARL tool call: the tool's own answer, or its refusal as one sentence keeping houseCARL's reason
    /// (<see cref="HousecarlAnswer"/>, the app's one reading of a refusal).</summary>
    internal async Task<string> CallAsync(string tool, Dictionary<string, object?> args, CancellationToken ct = default)
    {
        // a write through the library (a repair's too) goes ahead only on the load order the check measured (round 2, point 2)
        if (tool == "housecarl_apply" && !(args.TryGetValue("dry_run", out var dry) && dry is true) && Target.WriteGate() is { } changed)
            throw new InvalidOperationException(changed);
        return HousecarlAnswer.Checked(tool, await _library.CallAsync(tool, args, ct));
    }

    /// <summary>One houseCARL tool call's answer as the tool gave it, a refusal included (for a json answer whose refusal
    /// carries data, such as a dry run's parent_conflicts). The caller reads it; nothing is checked here.</summary>
    internal Task<string> CallRawAsync(string tool, Dictionary<string, object?> args, CancellationToken ct = default) =>
        _library.CallAsync(tool, args, ct);

    /// <summary>The reads <see cref="DisableRule"/> is asked with at a commit, through this writer's own houseCARL; kept, so
    /// the large-reference lists are read once per load order.</summary>
    internal ServerContextSource Rules => _rules ??= new ServerContextSource(Task.FromResult(this), _ => null);
    ServerContextSource? _rules;

    static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
    static string V(SkyWright.Engine.Vec3 v) => $"{F(v.X)},{F(v.Y)},{F(v.Z)}";

    /// <summary>The ops one commit writes: Placement.Position and Placement.Rotation per moved reference, and per disabled
    /// one the initially-disabled bit ADDED to its record flags (op Add, never a Set: a Set replaces every flag and drops
    /// the persistent bit 0x400, measured at Gate A).</summary>
    internal static List<Dictionary<string, object?>> Ops(IEnumerable<PendingEdit> edits) =>
        edits.SelectMany(e => e.Disable
            ? new[] { DisableOp(e.Ref) }
            : new[]
            {
                new Dictionary<string, object?> { ["formid"] = e.Ref.ToString(), ["field_path"] = "Placement.Position", ["value"] = V(e.After.Position) },
                new Dictionary<string, object?> { ["formid"] = e.Ref.ToString(), ["field_path"] = "Placement.Rotation", ["value"] = V(e.After.Rotation) },
            }).ToList();

    internal static Dictionary<string, object?> DisableOp(Mutagen.Bethesda.Plugins.FormKey key) =>
        new() { ["formid"] = key.ToString(), ["field_path"] = "SkyrimMajorRecordFlags", ["op"] = "Add", ["value"] = "InitiallyDisabled" };

    /// <summary>The winner's Placement as the server reads it: (position, rotation), or a refusal.</summary>
    internal async Task<(SkyWright.Engine.Vec3 Pos, SkyWright.Engine.Vec3 Rot)> ReadPlacementAsync(string formKey, string? source = null, CancellationToken ct = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["formids"] = new[] { formKey },
            ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 },
            ["format"] = "json",
        };
        if (source is not null) args["source"] = source;
        var text = await CallAsync("housecarl_records", args, ct);
        return ParsePlacement(text, formKey);
    }

    /// <summary>Pull Placement.Position and Placement.Rotation out of a records json answer.</summary>
    internal static (SkyWright.Engine.Vec3 Pos, SkyWright.Engine.Vec3 Rot) ParsePlacement(string json, string formKey)
    {
        SkyWright.Engine.Vec3? pos = null, rot = null;
        using var doc = JsonDocument.Parse(json);
        foreach (var el in Walk(doc.RootElement))
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("path", out var p) || !el.TryGetProperty("value", out var v)) continue;
            var path = p.GetString();
            if (path == "Placement.Position") pos = Parse(v);
            else if (path == "Placement.Rotation") rot = Parse(v);
        }
        if (pos is null || rot is null)
            throw new InvalidOperationException($"SkyWright's answer for {formKey} carried no Placement.Position and Placement.Rotation; reopen the scene to read it again.");
        return (pos.Value, rot.Value);

        static SkyWright.Engine.Vec3 Parse(JsonElement v)
        {
            var s = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.GetRawText();
            var parts = s.Trim('[', ']', '(', ')', ' ').Split(',');
            if (parts.Length != 3) throw new InvalidOperationException($"a placement value '{s}' is not three numbers.");
            float P(string x) => float.Parse(x.Trim(), CultureInfo.InvariantCulture);
            return new SkyWright.Engine.Vec3(P(parts[0]), P(parts[1]), P(parts[2]));
        }
        static IEnumerable<JsonElement> Walk(JsonElement e)
        {
            yield return e;
            if (e.ValueKind == JsonValueKind.Object) foreach (var c in e.EnumerateObject()) foreach (var x in Walk(c.Value)) yield return x;
            else if (e.ValueKind == JsonValueKind.Array) foreach (var c in e.EnumerateArray()) foreach (var x in Walk(c)) yield return x;
        }
    }

    /// <summary>Write (or dry-run) the net edits into one new patch, after checking each edit's <c>Before</c> is the
    /// winner the server reads. Returns the tool's own text.</summary>
    internal async Task<string> CommitAsync(IReadOnlyList<PendingEdit> net, string patchName, bool dryRun, string? into = null,
                                            float tolerance = 0.01f, CancellationToken ct = default, string? outPath = null, SentChoices? choices = null)
    {
        if (net.Count == 0) throw new InvalidOperationException("there are no staged edits to write; move, rotate or disable a reference first.");
        // Gate F for a real write into an existing patch (review M1, RM1-4): a nudge the probes have not proven, or rejected, is
        // not written there either, before anything is read, backed up or changed. A trial or proof writes a new patch of its own.
        if (!dryRun && into is not null && NudgeRule.CommitRefusal(net, _ => false) is { } unproven) throw new InvalidOperationException(unproven);
        if (!dryRun && Target.WriteGate() is { } changed) throw new InvalidOperationException(changed);
        foreach (var e in net)
        {
            var (pos, rot) = await ReadPlacementAsync(e.Ref.ToString(), ct: ct);
            if (Mismatch(e.Ref, pos, rot, e.Before, tolerance) is { } why) throw new InvalidOperationException(why);
            // the one rule asked again for every disable, dry run included: the load order may have changed since it was
            // staged (or since the session that staged it was saved), and something may name the object now
            if (e.Disable && DisableRule.Refusal(await DisableRule.ReadAsync(Rules, e.Ref)) is { } no)
                throw new InvalidOperationException(no);
        }
        // the record view's choices for the parents this write carries (a trial's and a proof's as much as the commit's)
        choices ??= await ParentGate.ChoicesForAsync(this, ApplyArgs(net, patchName, dryRun: true, into, outPath, SentChoices.None(Target)), ct);
        var args = ApplyArgs(net, patchName, dryRun, into, outPath, choices);
        Log($"{(dryRun ? "dry run" : "WRITE")} of {net.Count} edit(s) ({net.Count(e => e.Disable)} disable(s)) to {Target}, {(into is not null ? $"into '{into}'" : $"new patch '{patchName}'")}");
        var answer = await CallAsync("housecarl_apply", args, ct);
        if (dryRun) return answer;
        var plugin = patchName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ? patchName : patchName + ".esp";
        // the file the answer says it wrote (round 4, point 6): the asked name may have been taken
        var file = into is not null ? Directory.EnumerateFiles(into, "*.esp").FirstOrDefault() ?? Path.Combine(into, plugin)
                                    : WrittenFile(answer, outPath ?? Target.PatchRoot);
        // the written file's masters, read back, against what the profile loads now (round 2, point 3)
        if ((file is null ? NoWrittenName : PatchMasters.AfterWrite(file, Target)) is { } offMasters) answer += "\n" + offMasters;
        if (net.Any(e => e.Disable))
        {
            if (file is null) throw new InvalidOperationException("the write's answer does not name the plugin it wrote, so its disables could not be read back; see the write's answer in the Log.");
            // the read-back by a reader that is not the writer: Mutagen, against the winner in the target's load order
            var order = Target.LoadOrder().OrderedPaths;
            foreach (var e in net.Where(e => e.Disable)) DisableReadBack.Check(order, file, e.Ref);
            answer += $"\nread back by Mutagen from {file}: {net.Count(e => e.Disable)} disable(s), each the winner's flags with 0x800 added, in the winner's group, every other field equal.";
        }
        return answer;
    }

    /// <summary>The plugin a write's answer says it wrote, under <paramref name="root"/>: its "wrote NAME (" or "extended NAME
    /// (" line and the "mod folder: FOLDER" line after it. The core may take another name than the one asked for (with
    /// "SkyWright - X" standing it writes X_001.esp in "SkyWright - X_001"), so a read-back reads this file, never one found
    /// by the asked name (round 4, point 6). Null when the answer names none.</summary>
    /// The parse is the sentence's owner's (SkyWright.Patch WriteAnswer, beside WriteSentences.NewOrExtendedArtifact).
    internal static string? WrittenFile(string answer, string root) => SkyWright.Patch.WriteAnswer.WrittenFile(answer, root);

    /// <summary>The masters sentence when a write's answer names no plugin to read back.</summary>
    internal const string NoWrittenName = "the write's answer does not name the plugin it wrote, so its masters were not checked; check in MO2 that every plugin it needs is enabled before playing.";

    /// <summary>The <c>housecarl_apply</c> arguments of a commit of <paramref name="net"/>: its ops, into the new patch
    /// <paramref name="patchName"/> (a trial's or proof's own folder, else the Output Folder) or <paramref name="into"/>, with
    /// the modder's choices for the parent records the write carries (<see cref="ParentChoices"/>), whatever the patch is called.</summary>
    internal Dictionary<string, object?> ApplyArgs(IReadOnlyList<PendingEdit> net, string patchName, bool dryRun, string? into, string? outPath, SentChoices choices)
    {
        var args = new Dictionary<string, object?> { ["ops"] = Ops(net), ["dry_run"] = dryRun };
        if (choices.Takes.Count > 0) args["parent_takes"] = ParentChoices.Wire(choices.Takes);
        if (into is not null) args["into"] = into;
        else
        {
            args["patch"] = patchName;
            // a trial patch goes to its own folder (item 8); otherwise manual mode writes under the Output Folder
            if ((outPath ?? Target.Output) is { } o) args["out_path"] = o;
        }
        return args;
    }

    /// <summary>The app's commit of the staged edits (<see cref="WorkbenchHost.CommitAsync"/>): a real write is refused
    /// when a mod folder in the patch root already holds the plugin name, and when a staged nudge is not proven or was
    /// rejected (Gate F, <see cref="NudgeRule.CommitRefusal"/>); then <see cref="CommitAsync"/> writes.</summary>
    internal async Task<string> CommitStagedAsync(IReadOnlyList<PendingEdit> net, string patchName, bool dryRun,
                                                  Func<Mutagen.Bethesda.Plugins.FormKey, bool> proving, SentChoices? choices = null, CancellationToken ct = default)
    {
        var plugin = WorkbenchHost.PluginName(patchName);
        if (!dryRun && Directory.Exists(Target.PatchRoot)
            && Directory.EnumerateDirectories(Target.PatchRoot).FirstOrDefault(d => File.Exists(Path.Combine(d, plugin))) is { } holder)
            throw new InvalidOperationException($"the mod folder '{Path.GetFileName(holder)}' already holds {plugin}; write to a new patch name.");
        // Gate F: a nudge the probes have not proven, or rejected, is not written
        if (!dryRun && NudgeRule.CommitRefusal(net, proving) is { } unproven) throw new InvalidOperationException(unproven);
        return await CommitAsync(net, patchName, dryRun, ct: ct, choices: choices);
    }

    /// <summary>Write (or dry-run) the net edits into the existing plugin <paramref name="plugin"/> itself instead of a new
    /// patch (<see cref="ExistingPlugin"/>: the Allow editing switch and the refusals first, then each edit's
    /// <c>Before</c> checked against the winner as for a patch, then the backup, then houseCARL's in-place write, whose
    /// touched-record verify is always on), and the written plugin read back by Mutagen. What to say, in SkyWright's own
    /// sentences (the core's answer goes to the log), and what undo needs. The switches are read here and again where the
    /// write is made (<see cref="HousecarlLibrary.CallEditingAsync"/>), never taken from a caller.</summary>
    /// <para><paramref name="nameOf"/>: an object's name as the edit list shows it (the refusals name it so);
    /// <paramref name="beforeWrite"/>: told the write once the backup is made, before the first byte can change.</para>
    /// <para>A real write into a plugin other active plugins are built on passes <see cref="ExistingPlugin.MasterGate"/>
    /// here, the one place every write into an existing plugin passes: <paramref name="ask"/> (the window's question) or
    /// <paramref name="confirmed"/> (a script's confirm) lets it go on; plugins whose masters could not be read are said
    /// with what is written.</para>
    internal async Task<(string Said, PluginEditWrite? Done)> CommitIntoAsync(IReadOnlyList<PendingEdit> net, string plugin, bool dryRun,
                                                                             CancellationToken ct = default, DateTime? now = null,
                                                                             Func<Mutagen.Bethesda.Plugins.FormKey, string>? nameOf = null,
                                                                             Action<PluginEditWrite>? beforeWrite = null,
                                                                             bool confirmed = false, Func<string, bool>? ask = null)
    {
        nameOf ??= k => k.ToString();
        if (!dryRun && Target.WriteGate() is { } changed) throw new InvalidOperationException(changed);
        var settings = EditingSettings.Current;
        if (net.Count == 0) throw new InvalidOperationException("there are no staged edits to write; move, rotate or disable a reference first.");
        var (path, no) = ExistingPlugin.Resolve(Target, plugin, settings);
        if (no is not null) throw new InvalidOperationException(no);
        var name = Path.GetFileName(path!);
        foreach (var e in net)
        {
            var (pos, rot) = await ReadPlacementAsync(e.Ref.ToString(), ct: ct);
            if (Mismatch(e.Ref, pos, rot, e.Before) is { } why) throw new InvalidOperationException(why);
            if (e.Disable && DisableRule.Refusal(await DisableRule.ReadAsync(Rules, e.Ref)) is { } off) throw new InvalidOperationException(off);
        }
        // only each object's winner is written into, checked before any byte changes (the backup's included): an edit in a
        // plugin a later one masks changes nothing in game, and one the plugin does not hold is no edit of it at all
        var (winners, _) = await WinnersAsync(net.Select(e => (e.Ref, (ViewProbe.RefPlacementEdit.Pose?)null)).ToList(), ct);
        foreach (var e in net)
            if (!winners.TryGetValue(e.Ref, out var winner) || !string.Equals(winner, name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(ExistingPlugin.NotWinner(nameOf(e.Ref), name, winner is { Length: > 0 } ? winner : null));
        // a plugin other active plugins are built on: the modder confirms or cancels first (a script must say confirm)
        string? notRead = null;
        if (!dryRun)
        {
            var found = await Task.Run(() => ExistingPlugin.ReadBuiltOn(Target, plugin), ct);
            if (ExistingPlugin.MasterGate(name, found, confirmed, ask) is { } stop) throw new InvalidOperationException(stop);
            notRead = found.On is { } d ? ExistingPlugin.MastersNotRead(name, d.Unread) : null;
        }
        Log($"{(dryRun ? "dry run" : "WRITE")} of {net.Count} edit(s) into the existing plugin '{plugin}' of {Target}");
        var masters = MastersOf(path!);
        string? writersPath = null;   // the file the writer named before the backup; the write refuses under its gate if that moved
        string? noNote = null;        // the core's sentence when the plugin's header had no room for the note that SkyWright edited it
        var (said, done) = await ExistingPlugin.WriteAsync(Target, plugin, settings, dryRun, net.Select(e => e.Ref).Distinct().ToList(), async name =>
            {
                string raw;
                try
                {
                    raw = await _library.CallEditingAsync(
                        new Dictionary<string, object?> { ["ops"] = Ops(net), ["dry_run"] = dryRun, ["in_place"] = name, ["acknowledge"] = true }, ct, writersPath);
                }
                catch (SkyWright.Patch.InPlaceTargetMovedException moved)
                {
                    Log("the core refused the write into " + name + ": " + moved.Message);
                    throw new InvalidOperationException(ExistingPlugin.TwoFiles(name, path!, moved.Found));
                }
                // the core's refusal is the log's; the modder hears SkyWright's sentence (ExistingPlugin.WriterRefused)
                if (HousecarlAnswer.Refusal(raw) is { } refused)
                {
                    Log("the core refused the write into " + name + ": " + refused);
                    throw new ExistingPlugin.WriterRefusedException(refused);
                }
                Log("the core's answer to the write into " + name + ":\n" + raw);   // for the log; the modder hears SkyWright's sentences
                // the one line of that answer the modder hears too: the note was not added (SkyWright.Core.PluginEditNote)
                if (!dryRun && SkyWright.Core.PluginEditNote.SaysNoRoom(raw, name)) noNote = SkyWright.Core.PluginEditNote.NoRoom(name);
                return raw;
            }, now,
            check: written => ReadBackInto(written, net) + (MastersNote(name, masters, MastersOf(written)) is { Length: > 0 } m ? "\n" + m : "")
                              + (PatchMasters.AfterWrite(written, Target) is { } offMasters ? "\n" + offMasters : ""),
            writerTarget: async name =>
            {
                var t = await _library.InPlaceTargetAsync(name, ct);
                writersPath = t.Path;
                if (t.Words is not null) Log("the core would refuse the write into " + name + ": " + t.Words);
                return t;
            },
            beforeWrite: beforeWrite);
        if (noNote is not null) said += "\n" + noNote;
        return (notRead is null ? said : said + "\n" + notRead, done);
    }

    /// <summary>The masters a write into <paramref name="plugin"/> added, in the modder's words, or "" when it added none.</summary>
    internal static string MastersNote(string plugin, IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var added = after.Where(m => !before.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (added.Count == 0) return "";
        var list = added.Count == 1 ? added[0] : string.Join(", ", added.Take(added.Count - 1)) + " and " + added[^1];
        return added.Count == 1
            ? $"{plugin} now also lists {list} as a master, so keep {list} enabled and loading before {plugin}."
            : $"{plugin} now also lists {list} as masters, so keep them enabled and loading before {plugin}.";
    }

    /// <summary>The masters a plugin's header lists, read by Mutagen.</summary>
    internal static IReadOnlyList<string> MastersOf(string file)
    {
        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        return mod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
    }

    /// <summary>The written plugin read back by Mutagen, a reader that is not the writer: each edited reference's placement
    /// as staged and, for a disable, the initially-disabled flag set; a difference is refused in one sentence.</summary>
    internal static string ReadBackInto(string file, IReadOnlyList<PendingEdit> net)
    {
        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        var refs = mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>().ToDictionary(r => r.FormKey);
        foreach (var e in net)
        {
            // the words of what failed: the write that calls this puts the plugin back and says so (ExistingPlugin.WriteAsync)
            if (!refs.TryGetValue(e.Ref, out var r) || r.Placement is not { } p)
                throw new InvalidOperationException($"the read-back by Mutagen found no {e.Ref} in {Path.GetFileName(file)}");
            if (e.Disable ? (r.MajorRecordFlagsRaw & 0x800) == 0
                          : !Near(new SkyWright.Engine.Vec3(p.Position.X, p.Position.Y, p.Position.Z), e.After.Position, 0.01f)
                            || !NearAngles(new SkyWright.Engine.Vec3(p.Rotation.X, p.Rotation.Y, p.Rotation.Z), e.After.Rotation, 1e-4f))
                throw new InvalidOperationException($"the read-back by Mutagen found {e.Ref} in {Path.GetFileName(file)} not as staged");
        }
        return $"read back by Mutagen from {file}: {net.Count} edit(s), each as staged.";
    }

    /// <summary>One sentence naming the parent records a write carries with it (stage-2 review L-b), as the core's dry run
    /// names them (<c>parent_records</c>, <see cref="ParentAnswer.Carried"/>): built from each plugin's own changes when the
    /// patch is written, so a patch loaded last masks any later edit to those records. Null when the core names none.</summary>
    internal static string? ParentRecordsSentence(IReadOnlyList<(Mutagen.Bethesda.Plugins.FormKey Record, string RecordType)> carried)
    {
        if (carried.Count == 0) return null;
        var kinds = carried.GroupBy(c => c.RecordType, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Count() == 1 ? g.Key + " " : g.Key + "s ") + string.Join(", ", g.Select(c => c.Record.ToString()).Distinct())).ToList();
        string parents = kinds.Count == 1 ? kinds[0] : string.Join(", ", kinds.Take(kinds.Count - 1)) + " and " + kinds[^1];
        return $"The patch also carries {parents}, built from each plugin's own changes to them, so loaded last it masks any later edit to those records.";
    }

    static bool Near(SkyWright.Engine.Vec3 a, SkyWright.Engine.Vec3 b, float t) =>
        MathF.Abs(a.X - b.X) <= t && MathF.Abs(a.Y - b.Y) <= t && MathF.Abs(a.Z - b.Z) <= t;
    static bool NearAngles(SkyWright.Engine.Vec3 a, SkyWright.Engine.Vec3 b, float t)
    {
        static float D(float x, float y) { var d = MathF.Abs(x - y) % (2 * MathF.PI); return MathF.Min(d, 2 * MathF.PI - d); }
        return D(a.X, b.X) <= t && D(a.Y, b.Y) <= t && D(a.Z, b.Z) <= t;
    }

    /// <summary>The one placement check: null when the server's winning placement <paramref name="pos"/>/<paramref name="rot"/>
    /// is the pose the scene drew, else the one sentence every server answer about that reference is refused with.</summary>
    internal string? Mismatch(Mutagen.Bethesda.Plugins.FormKey key, SkyWright.Engine.Vec3 pos, SkyWright.Engine.Vec3 rot, ViewProbe.RefPlacementEdit.Pose drawn,
                              float tolerance = 0.01f)
        => Near(pos, drawn.Position, tolerance) && NearAngles(rot, drawn.Rotation, 1e-4f) ? null
         : $"{key}'s winning placement in the load order ({V(pos)} / {V(rot)}) is not the one the scene drew "
           + $"({V(drawn.Position)} / {V(drawn.Rotation)}); the scene and {Target} are not the same configuration.";

    /// <summary>Null when the server's winning placement of <paramref name="key"/> is the one the scene drew, else the one
    /// sentence a commit refuses with. Every server answer about a drawn reference goes through it first.</summary>
    internal async Task<string?> PlacementMismatchAsync(Mutagen.Bethesda.Plugins.FormKey key, ViewProbe.RefPlacementEdit.Pose drawn, CancellationToken ct = default)
    {
        var (pos, rot) = await ReadPlacementAsync(key.ToString(), ct: ct);
        return Mismatch(key, pos, rot, drawn);
    }

    /// <summary>One records read of many references, json: each record's winner and its fields, by FormKey.</summary>
    async Task<Dictionary<Mutagen.Bethesda.Plugins.FormKey, (string Winner, List<FieldValue> Fields)>> ReadRecordsAsync(
        IEnumerable<Mutagen.Bethesda.Plugins.FormKey> keys, object project, CancellationToken ct)
    {
        var list = keys.Distinct().ToList();
        var result = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, (string, List<FieldValue>)>();
        // in chunks, so each answer stays under the server's render ceiling; a cut answer is refused below, never read short
        foreach (var chunk in list.Chunk(60))
        {
        var text = await CallAsync("housecarl_records", new Dictionary<string, object?>
        {
            ["formids"] = chunk.Select(k => k.ToString()).ToArray(), ["project"] = project, ["format"] = "json", ["limit"] = chunk.Length + 10,
            ["max_chars"] = 1_000_000,
        }, ct);
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("records", out var recs))
            throw new InvalidOperationException("SkyWright's records answer carried no records; reopen the scene to read it again.");
        if (doc.RootElement.TryGetProperty("truncated", out var cut) && cut.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException($"SkyWright cut its records answer for {chunk.Length} references short; reopen the scene to read it again.");
        foreach (var r in recs.EnumerateArray())
        {
            var fid = r.TryGetProperty("formid", out var f) ? f.GetString() : null;
            if (fid is null || !Mutagen.Bethesda.Plugins.FormKey.TryFactory(fid, out var k)) continue;
            if (r.TryGetProperty("error", out var err))
                throw new InvalidOperationException($"SkyWright could not read {fid}: {err.GetString()}");
            var fields = new List<FieldValue>();
            if (r.TryGetProperty("fields", out var fs))
                foreach (var x in fs.EnumerateArray())
                    if (x.TryGetProperty("path", out var path) && x.TryGetProperty("value", out var value))
                        fields.Add(new FieldValue(path.GetString()!, value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText()));
            result[k] = (r.TryGetProperty("winner", out var w) ? w.GetString() ?? "" : "", fields);
        }
        }
        foreach (var k in list)
            if (!result.ContainsKey(k)) throw new InvalidOperationException($"SkyWright's answer had no row for {k}; reopen the scene to read it again.");
        return result;
    }

    static (SkyWright.Engine.Vec3 Pos, SkyWright.Engine.Vec3 Rot)? PlacementOf(List<FieldValue> fields)
    {
        string? p = fields.FirstOrDefault(f => f.Path == "Placement.Position")?.Value, r = fields.FirstOrDefault(f => f.Path == "Placement.Rotation")?.Value;
        if (p is null || r is null) return null;
        static SkyWright.Engine.Vec3 Parse(string s)
        {
            var parts = s.Trim('[', ']', '(', ')', ' ').Split(',');
            float P(string x) => float.Parse(x.Trim(), CultureInfo.InvariantCulture);
            return new SkyWright.Engine.Vec3(P(parts[0]), P(parts[1]), P(parts[2]));
        }
        return (Parse(p), Parse(r));
    }

    void CheckAll(IReadOnlyList<(Mutagen.Bethesda.Plugins.FormKey Ref, ViewProbe.RefPlacementEdit.Pose Drawn)> refs,
                  Dictionary<Mutagen.Bethesda.Plugins.FormKey, (string Winner, List<FieldValue> Fields)> read)
    {
        foreach (var (k, drawn) in refs)
        {
            if (PlacementOf(read[k].Fields) is not { } pr)
                throw new InvalidOperationException($"SkyWright's answer for {k} carried no Placement.Position and Placement.Rotation; reopen the scene to read it again.");
            if (Mismatch(k, pr.Pos, pr.Rot, drawn) is { } why) throw new InvalidOperationException(why);
        }
    }

    /// <summary>The objects a decision is keyed on, read from the server for references the scene drew at these poses:
    /// each reference's winning record (every field), its base's geometry fields (model, bounds), and the base model's
    /// winning copy with its content hash (<c>housecarl_asset_status hash=true</c>). Each placement is checked first.</summary>
    internal async Task<IReadOnlyList<ObjectState>> ReadObjectsAsync(IReadOnlyList<(Mutagen.Bethesda.Plugins.FormKey Ref, ViewProbe.RefPlacementEdit.Pose Drawn)> refs,
                                                                     CancellationToken ct = default)
    {
        var read = await ReadRecordsAsync(refs.Select(r => r.Ref), new Dictionary<string, object?> { ["form"] = "everything", ["depth"] = 2 }, ct);
        CheckAll(refs, read);
        var bases = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, Mutagen.Bethesda.Plugins.FormKey>();
        foreach (var (k, (_, fields)) in read)
            if (fields.FirstOrDefault(f => f.Path == "Base")?.Value is { } b && Mutagen.Bethesda.Plugins.FormKey.TryFactory(b.Split(' ')[0], out var bk)) bases[k] = bk;
        var baseRead = await ReadRecordsAsync(bases.Values, new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = Decisions.BaseGeometryFields, ["depth"] = 2 }, ct);
        var models = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, string>();
        foreach (var (bk, (_, fields)) in baseRead)
            if (fields.FirstOrDefault(f => f.Path == "Model.File")?.Value is { Length: > 0 } m)
                models[bk] = m.StartsWith("meshes\\", StringComparison.OrdinalIgnoreCase) || m.StartsWith("meshes/", StringComparison.OrdinalIgnoreCase) ? m : "meshes\\" + m;
        var hashes = new Dictionary<string, (string? Winner, string? Sha)>(StringComparer.OrdinalIgnoreCase);
        if (models.Count > 0)
        {
            var text = await CallAsync("housecarl_asset_status", new Dictionary<string, object?>
            {
                ["asset_paths"] = models.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), ["hash"] = true, ["format"] = "json",
            }, ct);
            using var doc = JsonDocument.Parse(text);
            foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                var path = r.GetProperty("path").GetString()!;
                string? win = r.TryGetProperty("winner", out var w) && w.ValueKind == JsonValueKind.Object && w.TryGetProperty("name", out var src) ? src.GetString() : null;
                string? sha = r.TryGetProperty("winner_sha256", out var sh) && sh.ValueKind == JsonValueKind.String ? sh.GetString() : null;
                hashes[path] = (win, sha);
            }
        }
        return refs.Select(r =>
        {
            var (winner, fields) = read[r.Ref];
            bases.TryGetValue(r.Ref, out var bk);
            var bf = bases.ContainsKey(r.Ref) && baseRead.TryGetValue(bk, out var b) ? b.Fields : new List<FieldValue>();
            string? model = bases.ContainsKey(r.Ref) && models.TryGetValue(bk, out var m) ? m : null;
            var h = model is not null && hashes.TryGetValue(model.Replace('/', '\\'), out var hh) ? hh : model is not null && hashes.TryGetValue(model, out var h2) ? h2 : (null, null);
            return new ObjectState(r.Ref.ToString(), winner, fields, bases.ContainsKey(r.Ref) ? bk.ToString() : null, bf, model, h.Winner, h.Sha);
        }).ToList();
    }

    /// <summary>The winning plugin of each reference, read in one call, each checked against the pose the scene drew.</summary>
    internal async Task<(IReadOnlyDictionary<Mutagen.Bethesda.Plugins.FormKey, string> Winners, IReadOnlyList<Mutagen.Bethesda.Plugins.FormKey> Mismatched)> WinnersAsync(
        IReadOnlyList<(Mutagen.Bethesda.Plugins.FormKey Ref, ViewProbe.RefPlacementEdit.Pose? Drawn)> refs, CancellationToken ct = default)
    {
        var read = await ReadRecordsAsync(refs.Select(r => r.Ref), new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Placement" }, ["depth"] = 2 }, ct);
        // the one placement check per reference; a reference drawn elsewhere is left out and listed, not a refusal of all
        var mismatched = new List<Mutagen.Bethesda.Plugins.FormKey>();
        foreach (var (k, drawn) in refs)
        {
            if (drawn is not { } pose) continue;
            if (PlacementOf(read[k].Fields) is not { } pr || Mismatch(k, pr.Pos, pr.Rot, pose) is not null) mismatched.Add(k);
        }
        return (read.Where(kv => !mismatched.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value.Winner), mismatched);
    }

    /// <summary>Undo a written edit: remove the reference's override from the patch in <paramref name="patchFolder"/>
    /// (<c>housecarl_remove into=</c>), never by writing the old pose back, which would leave an override that masks
    /// later edits. The patch file is kept even when it holds no placed reference afterwards.</summary>
    internal async Task<string> RevertWrittenAsync(Mutagen.Bethesda.Plugins.FormKey key, string patchFolder, CancellationToken ct = default)
    {
        // deliberately not gated (WriteGate; CallAsync gates housecarl_apply only): the removal writes nothing read from the
        // load order, only takes this app's own override out of its own patch, so a profile changed since the check cannot make
        // it wrong, and gating it would leave the modder with a write they could no longer take back (round 4, point 7)
        var text = await CallAsync("housecarl_remove", new Dictionary<string, object?> { ["formids"] = new[] { key.ToString() }, ["into"] = patchFolder }, ct);
        var plugin = Directory.EnumerateFiles(patchFolder, "*.esp").FirstOrDefault();
        int left = -1;
        var parents = new List<string>();
        if (plugin is not null)
            using (var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(plugin, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE))
            {
                left = mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.IPlacedGetter>().Count();
                parents.AddRange(mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.ICellGetter>().Select(c => $"cell {c.FormKey}"));
                parents.AddRange(mod.Worldspaces.Select(w => $"worldspace {w.FormKey}"));
            }
        var first = text.Split('\n')[0].Trim();
        // what the undo did with the carried parent records: a parent left with nothing of the patch and no value of its
        // own went too, one that stays kept the masters of what it carries (the remove answer's note says which)
        var parentNote = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("note: ", StringComparison.Ordinal))?[6..].TrimEnd('.');
        // the whole override goes, so nothing else of the reference stays (an object takes one fix, so no move of it was
        // in the patch)
        return $"removed {key}'s override from {Path.GetFileName(plugin) ?? patchFolder} ({first})"
               + (parentNote is not null && parentNote.StartsWith("also removed", StringComparison.Ordinal) ? $"; {parentNote}"
                  : "; nothing else went with it" + (parentNote is null ? "" : $"; {parentNote}"))
               + (left == 0 ? "; the patch now holds no placed reference, and the file is kept (delete it yourself if you no longer want it)" : left > 0 ? $"; {left} placed reference(s) remain in it" : "")
               + (parents.Count > 0 ? $"; it keeps the carried {string.Join(", ", parents.Distinct())}, which mask later edits to them while it loads last." : ".");
    }

    /// <summary>Closes the service, waiting for its calls; never on a window's thread (<see cref="HousecarlLibrary.Dispose"/>).</summary>
    public ValueTask DisposeAsync() { _library.Dispose(); return ValueTask.CompletedTask; }
}

/// <summary>Items 21 and 25: a check's scene may load a plugin the write target's profile leaves switched off (a ticked mod
/// MO2 has disabled). A patch that moves one of that plugin's objects overrides its record, so it lists the plugin as a
/// master, and the game will not load the patch while MO2 keeps the plugin off. This says so before the write.</summary>
internal static class PatchMasters
{
    /// <summary>The plugins of the scene's load order that <paramref name="profile"/> neither enables nor loads by itself.</summary>
    internal static IReadOnlyList<string> OffInProfile(IReadOnlyList<string> scenePlugins, SkyWright.Core.Mo2Composition profile)
    {
        var on = SkyWright.Core.ProfilePlugins.Loads(profile);   // B-11 (R84): the one rule, as the after-write check reads it
        return scenePlugins.Where(p => !on.Contains(p)).ToList();
    }

    /// <summary>After a write: the written plugin's <paramref name="masters"/>, read back from the file, that the target's
    /// own profile neither enables nor loads by itself (round 2, point 3), in one sentence; null when it loads them all. A
    /// master can come from more than the moved object's own plugin: an override's base, a carried parent.</summary>
    internal static string? OffAfterWrite(IReadOnlyList<string> masters, WriteTarget t)
    {
        SkyWright.Core.Mo2Composition comp;
        try { comp = SkyWright.Core.Mo2LoadOrder.ReadComposition(t.OwnProfileDir); }
        catch (IOException ex)
        { return $"profile '{t.Profile}' could not be read to check the patch's masters ({ex.Message.TrimEnd('.')}); check in MO2 that {string.Join(", ", masters)} are enabled before playing."; }
        // R79 (decision iv): a plugin the check loaded as if checked that MO2 still has off is named, with whether the patch
        // needs it as a master
        var loads = SkyWright.Core.ProfilePlugins.Loads(comp);
        var said = new List<string>();
        var masterSet = masters.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in (t.SwitchedOnByCheck ?? new HashSet<string>()).Where(p => !loads.Contains(p)).Order(StringComparer.OrdinalIgnoreCase))
            said.Add($"Check {p} in MO2 before you use this patch: the check loaded it as if checked, and MO2 has it off"
                     + (masterSet.Contains(p) ? "; the patch needs it as a master, so the game will not start without it." : "."));
        var off = OffInProfile(masters, comp).Where(p => !(t.SwitchedOnByCheck?.Contains(p) ?? false)).ToList();
        if (off.Count > 0)
            said.Add($"the patch needs {string.Join(", ", off)}, which profile '{t.Profile}' has switched off: enable {(off.Count == 1 ? "it" : "them")} in MO2 before playing.");
        return said.Count == 0 ? null : string.Join(" ", said);
    }

    /// <summary>After any write (a patch, a write into a plugin, a navmesh repair): the written <paramref name="file"/>'s
    /// masters read back against the profile (<see cref="OffAfterWrite"/>), or, when the file is not where the write put it,
    /// a sentence saying its masters could not be checked (round 3, point 5); null when the profile loads them all.</summary>
    internal static string? AfterWrite(string file, WriteTarget t) => File.Exists(file)
        ? OffAfterWrite(PatchWriter.MastersOf(file), t)
        : $"the written plugin {Path.GetFileName(file)} could not be found at '{file}' to check its masters; check in MO2 that every plugin it needs is enabled before playing.";

    /// <summary>The line the Edits status shows when a staged edit moves an object of a plugin MO2 has switched off; null
    /// when none does.</summary>
    internal static string? Note(IEnumerable<Mutagen.Bethesda.Plugins.FormKey> staged, IReadOnlyList<string> offInProfile, string profile)
    {
        var off = new HashSet<string>(offInProfile, StringComparer.OrdinalIgnoreCase);
        var need = staged.Select(k => k.ModKey.FileName.String).Where(off.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (need.Count == 0) return null;
        string names = string.Join(", ", need);
        return $"the patch needs {names} as a master, and profile '{profile}' has {(need.Count == 1 ? "it" : "them")} switched off: enable {(need.Count == 1 ? "it" : "them")} in MO2 before playing";
    }
}
