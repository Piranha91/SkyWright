namespace Workbench;

/// <summary>What a scan reports (items 61 (a) and 49): only the conflicts with the modder's load order (the default; he
/// trusts the mod's author with the mod itself and its masters), or everything, the mod's own issues too.</summary>
internal enum ReportMode { LoadOrder, Everything }

/// <summary>Where one row stands against the checked mod: a conflict with the load order, the mod's own issue, not
/// evidence about the mod at all, a place the check could not judge, or a row whose second party the row does not record
/// (B1: a blocked-path row of a scan made before the check wrote whose navmesh the path is on), which cannot be sorted
/// and is never taken for the mod's own.</summary>
internal enum RowScope { Conflict, Own, NotAboutMod, NotTested, Unsorted }

/// <summary>The one owner of items 61 (a) and 49's definitions; every list, count and headline asks it.
/// <list type="bullet">
/// <item>Checked plugins: the checked mod's plugins in the scan.</item>
/// <item>Trusted set: the checked plugins and every master of theirs, followed all the way down
/// (<see cref="SkyWright.Core.MadeFrom.Masters"/>, the closure's one owner), and the mod folder that provides each of them
/// (B6: a mesh row's side is a mod folder, and a master's own folder is that master's author's).</item>
/// <item>A row is a conflict with the load order when it is evidence about the checked mod (new with the mod, or naming a
/// checked plugin) and at least one of its parties is outside the trusted set; the mod's own issue when every party is
/// inside; not about the mod when it is neither new with the mod nor names a checked plugin; not tested when the check
/// could not judge the place.</item>
/// <item>A row has no second party by nature when its check is about one plugin's own records (it names every party it
/// has); it has one the row does not record when its kind of issue takes two sides and the row names only one (B1). Such a
/// row is a conflict when a party it does name is outside the trusted set, else it cannot be sorted
/// (<see cref="RowScope.Unsorted"/>), never the mod's own.</item>
/// </list></summary>
internal sealed class ScanScope
{
    internal IReadOnlySet<string> Checked { get; }
    internal IReadOnlySet<string> Trusted { get; }
    /// <summary>A master's header could not be read on the way down: the trusted set may miss plugins, so a row the mod's
    /// own may read as a conflict (shown, never hidden wrongly).</summary>
    internal bool Blind { get; }

    /// <summary>Codex Q30: a plugin whose masters are not known on the way down is one the scan recorded as unread (its header
    /// could not be read): true; false: the scan's record does not say which headers it read (an older scan); null (RP2-1):
    /// the scan recorded which headers it read and none on the way down is among the unread, so why is not known.</summary>
    internal bool? HeaderFailed { get; }

    /// <summary>The results' note when the scope is blind, else null; the one owner of its sentences (Codex Q30): a header
    /// the scan recorded as unread says so, a record that only does not say (an older scan) says the scan did not record
    /// the masters, and a reason not known (RP2-1) says only that.</summary>
    internal string? BlindNote => !Blind ? null : HeaderFailed switch { true => HeaderFailedNote, false => NotRecordedNote, null => NotKnownNote };
    internal const string HeaderFailedNote = HeaderFailedCause + ", so " + OwnListed;
    internal const string NotRecordedNote = NotRecordedCause + ", so " + OwnListed + "; " + SettleIt;
    internal const string NotKnownNote = NotKnownCause + ", so " + OwnListed;
    const string HeaderFailedCause = "a master's header could not be read";
    const string NotRecordedCause = "this scan did not record all of the mod's masters";
    const string NotKnownCause = "not all of the mod's masters are known";
    const string OwnListed = "some rows of the mod's own may be listed as conflicts with the load order";
    const string SettleIt = "scan again to settle it";

    /// <summary>RI1d-1: why the checked mod's masters are not all known, followed by <paramref name="so"/> (what that may make
    /// wrong where the words are shown), in the same two sentences as <see cref="BlindNote"/>: a header the scan recorded as
    /// unread (<paramref name="headerFailed"/> true) says so, an older scan's record that does not say (false) says the scan did
    /// not record them and to scan again. Null: the reason is not known where the words are shown, which says only that.</summary>
    internal static string BlindSaying(bool? headerFailed, string so) => headerFailed switch
    {
        true => $"{HeaderFailedCause}, so {so}",
        false => $"{NotRecordedCause}, so {so}; {SettleIt}",
        null => $"{NotKnownCause}, so {so}",
    };

    /// <param name="checkedPlugins">The checked mod's plugins in the scan.</param>
    /// <param name="direct">A plugin's masters as its header declares them, or null when its header cannot be read.</param>
    /// <param name="folderOf">The mod folder (or the game's Data) a plugin was read from, or null when not known or when it is
    /// the overwrite layer, which mixes everything.</param>
    /// <param name="headerFailed">Codex Q30: whether the scan recorded a plugin's header as not read (null: no plugin is).</param>
    /// <param name="readsRecorded">RP2-1: whether the scan recorded which headers it read, so a plugin not known on the way
    /// down that it does not record as unread is not known for a reason not known, rather than an older scan's silence.</param>
    internal ScanScope(IEnumerable<string> checkedPlugins, Func<string, IReadOnlyList<string>?> direct, Func<string, string?>? folderOf = null,
                       Func<string, bool>? headerFailed = null, bool readsRecorded = false)
    {
        var chk = new HashSet<string>(checkedPlugins.Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);
        var trusted = new HashSet<string>(chk, StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // the plugins on the way down whose masters are not known
        IReadOnlyList<string>? Direct(string p) { var m = direct(p); if (m is null) unknown.Add(p); return m; }
        bool blind = false;
        foreach (var p in chk)
        {
            var (closure, b) = SkyWright.Core.MadeFrom.Masters(p, Direct);
            trusted.UnionWith(closure);
            blind |= b;
        }
        if (folderOf is not null)
            foreach (var p in trusted.ToList())
                if (folderOf(p) is { Length: > 0 } folder) trusted.Add(folder);
        Checked = chk; Trusted = trusted; Blind = blind; _folderOf = folderOf;
        HeaderFailed = headerFailed is not null && unknown.Any(headerFailed) ? true : readsRecorded ? null : false;
    }

    readonly Func<string, string?>? _folderOf;

    /// <summary>W1c: the mod folder the scan's own record says provides <paramref name="plugin"/> in the load order the checks
    /// read ("Data" for the game's own), or null when the record does not say (or it is MO2's overwrite folder).</summary>
    internal string? ProviderOf(string plugin) => _folderOf?.Invoke(PluginOf(plugin)) is { Length: > 0 } f ? f : null;

    /// <summary>W1c, rule 1c: a row counted as the checked mods' only because it appears with them in the load order (new
    /// with them) while it names none of their checked plugins or folders.</summary>
    internal bool OnlyAppearsWith(ConflictRow r) =>
        r.NewOnArm == true && !Parties(r).Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => Ticked(p!));

    /// <summary>W1h (Codex Q23 case 1, Q26): the same for an Other issues row, over its parties (<see cref="Parties(FindingRow)"/>).</summary>
    internal bool OnlyAppearsWith(FindingRow f) =>
        f.NewOnArm == true && !Parties(f).Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => Ticked(p!));

    /// <summary>W1d (rule 3, Codex Q19): whether a party is the ticked mods': a checked plugin or ticked folder, or a plugin
    /// whose winning copy in the measured load order (<see cref="ProviderOf"/>, the scan's own record) a ticked folder
    /// provides, checked or not. A ticked folder's copy that another mod overrides is not the ticked mod's.</summary>
    internal bool Ticked(string party) => Checked.Contains(PluginOf(party)) || ProviderOf(party) is { } f && Checked.Contains(f);

    /// <summary>A party as a plugin name: a form key's plugin ("036228:SkyrimSewers.esp" is SkyrimSewers.esp), or the
    /// name as given.</summary>
    internal static string PluginOf(string party)
    {
        var p = party.Trim();
        int i = p.IndexOf(':');
        return i >= 0 && i < p.Length - 1 ? p[(i + 1)..] : p;
    }

    /// <summary>Where a row stands: <paramref name="parties"/> are the plugins (or form keys) of everything the row names
    /// as taking part; <paramref name="newWithMod"/> whether the row is new with the mod (null when the scan did not
    /// compare); <paramref name="notTested"/> when the check could not judge the place.</summary>
    /// <paramref name="secondPartyUnknown"/> when the row's kind of issue has a second party the row does not record.</summary>
    internal RowScope Of(IEnumerable<string?> parties, bool? newWithMod, bool notTested = false, bool secondPartyUnknown = false)
    {
        var ps = parties.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => PluginOf(p!)).ToList();
        bool about = About(ps, newWithMod);
        // a place is about the checked mod before it is anything else: one the check could not judge counts as not tested
        // only when it is about the mod (B3)
        if (!about) return RowScope.NotAboutMod;
        if (notTested) return RowScope.NotTested;
        return Standing(Outside(ps), secondPartyUnknown);
    }

    static RowScope Standing(IReadOnlyList<string> outside, bool secondPartyUnknown) =>
        outside.Count > 0 ? RowScope.Conflict : secondPartyUnknown ? RowScope.Unsorted : RowScope.Own;

    /// <summary>W1i (rule 2): a row's parties outside the trusted set, as plugin (or mod folder) names, each once, in the order
    /// the row names them: what makes a row about the mod a conflict with the load order (<see cref="Of(IEnumerable{string?}, bool?, bool, bool)"/>).</summary>
    internal IReadOnlyList<string> Outside(IEnumerable<string?> parties) =>
        parties.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => PluginOf(p!)).Where(p => !Trusted.Contains(p))
               .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>RB3-1: whether a row is about the checked mod (the mod's clash, not one between other mods): new with the
    /// mod, or naming a plugin of the mod. It makes the row's standing (<see cref="Of(IEnumerable{string?}, bool?, bool, bool)"/>),
    /// which the counts and the lists both read (<see cref="Mods"/>).</summary>
    // RW1d-2 (rule 3, Codex Q19): "naming a plugin of the mod" asks Ticked, the one owner, for every row whatever its
    // membership: a plugin whose winning copy in the measured load order a ticked folder provides is the mod's
    bool About(IEnumerable<string> plugins, bool? newWithMod) => newWithMod == true || plugins.Any(Ticked);

    internal bool About(ConflictRow r) => About(Parties(r).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => PluginOf(p!)), r.NewOnArm);
    internal bool About(FindingRow r) => About(Parties(r).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => PluginOf(p!)), r.NewOnArm);

    /// <summary>W1f (RW1e-1, WC-1): whether a row is the mod's, the one answer every list, heading, count and state reads: the
    /// row's standing as the bundle's own scope stamped it when the bundle was read (<see cref="Of(ConflictRow)"/> on
    /// <see cref="BundleConflicts.Scope"/>, which knows which mod provides each plugin), any standing but
    /// <see cref="RowScope.NotAboutMod"/>. Another plugin's is <see cref="OtherPlugins"/>, not established is
    /// <see cref="NotCompared"/>, and only appearing with the mod is <see cref="OnlyAppearsWith"/>; all four read that one
    /// stamped standing and that one scope. No list builds a second scope from the checked plugins alone. A row made by hand
    /// in a test stands as the standing it is given.</summary>
    internal static bool Mods(RowScope standing) => standing != RowScope.NotAboutMod;

    /// <summary>Where a placed-object row stands: its parties are the two sides its check names (the plugins whose versions
    /// clash) and the plugins of the two objects.</summary>
    internal RowScope Of(ConflictRow r) => Of(Parties(r), r.NewOnArm, NotTested(r));

    /// <summary>A placed-object row the check could not judge: a lighting row whose verdict is "not judged", or (W1d, Codex
    /// Q19; RW1d-3) any other row whose own physical measure does not hold (gone, unmeasured, or not recorded, which the
    /// record's contract reads as unmeasured: ConflictRecord.Physical), whether or not the scan compared it with the load
    /// order without the mods. Whether it was compared and whether it was judged are two facts; neither is read from the
    /// other. Lighting and occlusion rows carry no physical measure: their judgment is their own (the light's verdict, the
    /// occlusion witness).</summary>
    internal static bool NotTested(ConflictRow r) => r.Light is not null ? r.Light.Verdict == "not judged"
        : r.Occlusion is null && r.Physical != HarnessShared.PhysicalState.Holds;

    /// <summary>W1d (Codex Q19, rules 2 and 3): a row the Conflicts tab's box lists as a clash between other plugins: found in
    /// both load orders (<see cref="ConflictRow.NewOnArm"/> false, from the baseline emit), judged
    /// (<see cref="NotTested(ConflictRow)"/> false), naming no checked plugin, and none of whose plugins is provided in the
    /// measured load order by a ticked mod folder (<see cref="Ticked"/>: the winning source by <see cref="ProviderOf"/>,
    /// not a copy a ticked folder ships that another mod overrides).</summary>
    internal bool OtherPlugins(ConflictRow r) =>
        r.NewOnArm == false && r.Standing == RowScope.NotAboutMod && !NotTested(r)
        && !Parties(r).Where(p => !string.IsNullOrWhiteSpace(p)).Any(p => Ticked(p!));

    /// <summary>W1d (rule 2c): a row naming no checked plugin whose presence in the load order without the mods the scan
    /// cannot establish: never listed behind the box nor counted; the Conflicts tab says how many in one line.</summary>
    internal static bool NotCompared(ConflictRow r) => r.NewOnArm is null && r.NotComparedWhy is not null && r.Standing == RowScope.NotAboutMod;

    /// <summary>Why a not-tested placed-object row was not judged.</summary>
    internal static string NotTestedWhy(ConflictRow r) => r.Light is not null
        ? r.Light.Reason is { Length: > 0 } why ? why : "the check could not judge this light"
        : r.Physical == HarnessShared.PhysicalState.Gone ? "the check found it but its own measure says the objects do not clash there"
        : "the check found it but could not measure whether the objects clash there";

    /// <summary>Where an Other issues row stands: its parties as <see cref="Parties(FindingRow)"/> names them; a row the
    /// check could not judge (<see cref="FindingRow.NotJudged"/>, or a statement that part of what it reads went unread) is
    /// not tested.</summary>
    internal RowScope Of(FindingRow r) =>
        Of(Parties(r), r.NewOnArm, NotTested(r), r.SecondPartyUnknown) is var s && s is RowScope.NotAboutMod or RowScope.NotTested ? s
            : Standing(Outside(r), r.SecondPartyUnknown);

    /// <summary>An Other issues row's parties outside the checked mod (<see cref="Outside(IEnumerable{string?})"/>). The record
    /// check lists a lost edit only when the winner was not made with the loser, so a side of one that is not ticked is
    /// another mod's even when a different ticked mod has it as a master: an unofficial patch's edit that a ticked room mod
    /// undoes is a clash, whether or not the town mod ticked beside it was made with that patch.</summary>
    internal IReadOnlyList<string> Outside(FindingRow r) =>
        (r.Kind != "LOST-EDIT" ? [] : new[] { r.A, r.B }.Where(p => !string.IsNullOrWhiteSpace(p) && !Ticked(p)).Select(PluginOf))
            .Concat(Outside(Parties(r))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A placed-object row's parties: its two sides and its two objects' plugins (a mesh row's mod folder is its side).</summary>
    internal static IEnumerable<string?> Parties(ConflictRow r) => new[] { r.A, r.B, r.RefKey, r.OtherKey, r.Mesh?.Folder };

    /// <summary>An Other issues row's parties: its two sides (a conflict file's A and B), its objects' plugins
    /// (never a key that only tells two rows apart: <see cref="FindingRow.OtherObject"/>), and any party
    /// its check's reader names besides (<see cref="FindingRow.Parties"/>: a blocked path's "placed by" plugins; and
    /// <see cref="FindingRow.GroundParties"/>: the plugin that wins the navmesh the path is on, B1, B30).</summary>
    internal static IEnumerable<string?> Parties(FindingRow r) =>
        new[] { r.A, r.B, r.RefKey, r.OtherObject }.Concat(r.Parties ?? Array.Empty<string>()).Concat(r.GroundParties ?? Array.Empty<string>());

    /// <summary>A row the check could not judge: the reader says why (<see cref="FindingRow.NotJudged"/>), or its role says part
    /// of what the check reads went unread.</summary>
    internal static bool NotTested(FindingRow r) => r.NotJudged is not null || r.Role == "incomplete";

    /// <summary>Why a not-tested row was not judged, for the "?" behind its check's one line.</summary>
    internal static string NotTestedWhy(FindingRow r) => r.NotJudged ?? r.WhyNot ?? "the check could not read or measure it";

    /// <summary>Whether a row of this standing is listed and counted in <paramref name="mode"/>.
    /// A row that cannot be sorted is listed under "Everything"; in the default choice its check says it in one line
    /// (<see cref="UnsortedLine"/>).</summary>
    internal static bool Listed(RowScope s, ReportMode mode) => s == RowScope.Conflict || s is RowScope.Own or RowScope.Unsorted && mode == ReportMode.Everything;

    /// <summary>B8: under "Everything", the collapsed line a section's own rows sit under, after its conflicts.</summary>
    internal static string OwnFoldLine(int n) => $"In the mod itself ({n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})";

    /// <summary>B8: the collapsed line a section's rows that cannot be sorted sit under, last.</summary>
    internal static string UnsortedFoldLine(int n) => $"Could not be sorted ({n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})";

    /// <summary>The one line a check says in the default choice for its rows that cannot be sorted (B1).</summary>
    internal static string UnsortedLine(int n) => $"{n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} row(s) could not be sorted; scan again";

    /// <summary>Why, behind the line's "?".</summary>
    internal const string UnsortedWhy = "These rows come from a scan made before SkyWright recorded whose navmesh each tested path is on, so it cannot tell whether they are conflicts with your load order or the mod's own issues. Scan again to sort them.";
}

/// <summary>The choice of what a scan reports, as the modder reads it and as a run records it (items 61 (a) and 49): the
/// scan's folder holds <see cref="FileName"/>, written when the scan starts, and its results open in that choice.</summary>
internal static class ReportChoice
{
    internal const string FileName = "report-choice.json";

    /// <summary>The two words in front of the choice box (B9): "Results show: Only conflicts with my load order".</summary>
    internal const string Label = "Results show";

    /// <summary>The choice's own words, as the scan page offers it.</summary>
    internal static string Words(ReportMode m) => m == ReportMode.Everything ? "Everything, including the mod's own issues" : "Only conflicts with my load order";

    /// <summary>The tooltip of each choice, in the modder's sense.</summary>
    internal static string Tip(ReportMode m) => m == ReportMode.Everything
        ? "Include issues within the checked mod and its masters. These have their own count."
        : "Show conflicts between the checked mod and the rest of your load order.";

    /// <summary>A few words near the results' headline saying which choice they were made with.</summary>
    /// P13: it names its own axis (the mod's own issues), apart from the list's box for other mods' clashes (Shell.AllRowsWords).
    /// RW1c-10: with the Conflicts tab's box ticked (<paramref name="others"/>), the clashes between other plugins listed last
    /// are said too, never "only".
    internal static string Shown(ReportMode m, bool others = false) => (m, others) switch
    {
        (ReportMode.Everything, false) => "Listing the mod's own issues too, beside its clashes with your load order",
        (ReportMode.Everything, true) => "Listing the mod's own issues too, beside its clashes with your load order, then clashes between other plugins",
        (_, false) => "Listing only the mod's clashes with your load order",
        (_, true) => "Listing the mod's clashes with your load order, then clashes between other plugins",
    };

    /// <summary>B4: the line above open results, whichever scan made them: the choice they are listed in, and, for a scan that
    /// did not record its choice, that it did not and that today's is shown.</summary>
    internal static string Heading(ReportMode m, bool recorded, bool others = false) => recorded ? Shown(m, others) + "."
        : $"This scan did not record what it reports. {Shown(m, others)}.";

    /// <summary>The results at <paramref name="dir"/> listed in the choice their scan recorded, or in <paramref name="today"/>
    /// for a scan that recorded none, marked so (<see cref="BundleConflicts.ModeRecorded"/>).</summary>
    internal static BundleConflicts ListIn(BundleConflicts whole, string dir, ReportMode today) =>
        Of(dir) is { } chosen ? whole.In(chosen) : whole.In(today, recorded: false);

    /// <summary>The word a file holds: "everything", or "load-order".</summary>
    internal static string Word(ReportMode m) => m == ReportMode.Everything ? "everything" : "load-order";
    internal static ReportMode? Parse(string? w) => w switch { "everything" => ReportMode.Everything, "load-order" => ReportMode.LoadOrder, _ => null };

    /// <summary>Record the choice in a scan's folder as the scan starts.</summary>
    internal static void Write(string scanFolder, ReportMode m) =>
        File.WriteAllText(Path.Combine(scanFolder, FileName), System.Text.Json.JsonSerializer.Serialize(new { schema = 1, report = Word(m) }));

    /// <summary>The choice the scan whose results are at <paramref name="resultsDir"/> was made with: its folder is the results'
    /// folder or one of the two above it (the scan's folder holds run\bundle); null for a scan made before the choice existed
    /// or a folder without it.</summary>
    internal static ReportMode? Of(string resultsDir)
    {
        if (Up(resultsDir, FileName) is not { } f) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            return doc.RootElement.TryGetProperty("report", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.String ? Parse(r.GetString()) : null;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A file of the scan whose results are at <paramref name="resultsDir"/>: in the results' folder or up to three above.</summary>
    static string? Up(string resultsDir, string name)
    {
        var d = new DirectoryInfo(Path.GetFullPath(resultsDir));
        for (int up = 0; up < 4 && d is not null; up++, d = d.Parent)
            if (Path.Combine(d.FullName, name) is var f && File.Exists(f)) return f;
        return null;
    }

    /// <summary>Item 59, R93: which plugins the scan checked where they differ from what the profile loads, from the one
    /// record of the choice in the bundle's combined candidate (SkyWright.Core.ScanPlugins): "Checked only Main.esp of
    /// Multi.", "Checked Multi with Extra.esp, which MO2 has off."; null for a scan of mods as the profile has them, or a
    /// bundle with no combined arm. A candidate that cannot be read says so.</summary>
    internal static string? PluginsChecked(string resultsDir) => PluginsCheckedParts(resultsDir).Full;

    /// <summary>The bundle's candidate file of the arm runcontrol made as the profile with the ticked mods (its provenance's
    /// "arm" is "combined"), whatever the plan calls that arm; null when no arm's candidate says so (a lab bundle).</summary>
    static string? CombinedCandidate(string bundle)
    {
        using var p = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle, "plan.json")));
        foreach (var a in p.RootElement.GetProperty("arms").EnumerateArray())
        {
            if (!a.TryGetProperty("armId", out var id) || id.GetString() is not { } arm) continue;
            string file = BundleConflicts.CandidateFile(bundle, arm);
            System.Text.Json.JsonDocument c;
            try { c = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)); }
            catch (System.Text.Json.JsonException) { return file; }   // a candidate that cannot be read: the caller says so
            using var _ = c;
            if (c.RootElement.TryGetProperty("Provenance", out var prov) && prov.ValueKind == System.Text.Json.JsonValueKind.Object
                && prov.TryGetProperty("arm", out var which) && which.ValueKind == System.Text.Json.JsonValueKind.String && which.GetString() == "combined")
                return file;
        }
        return null;
    }

    /// <summary><see cref="PluginsChecked"/> with the part a narrow line shows: its first sentence, which plugins were checked
    /// (SkyWright.Core.ScanPlugins.HeadlineLead), the whole of it going behind the line's tooltip. Both null as there.</summary>
    internal static (string? Shown, string? Full) PluginsCheckedParts(string resultsDir) => ScanRecord(resultsDir) switch
    {
        { Unreadable: { } said } => (said, said),
        { Record: var record } => (SkyWright.Core.ScanPlugins.HeadlineLead(record), SkyWright.Core.ScanPlugins.Headline(record)),
    };

    /// <summary>RB0c-2: the record of the scan's plugin choice (SkyWright.Core.ScanPlugins) in the bundle's combined candidate,
    /// empty for a scan of mods as the profile has them or a bundle with no combined arm; or the sentence saying it cannot
    /// be read. The results' line and the Start tab's finished line both read it here.</summary>
    internal static (List<SkyWright.Core.ScanPluginsMod> Record, string? Unreadable) ScanRecord(string resultsDir)
    {
        if (Up(resultsDir, "plan.json") is not { } plan) return (new(), null);
        string bundle = Path.GetDirectoryName(plan)!, cand;
        // B0c: a scan's plan names its arms baseline and candidate-01, never "combined"; the combined arm is the candidate
        // whose provenance says so (runcontrol's Candidates.Files writes "arm": "combined" there)
        try { if (CombinedCandidate(bundle) is { } c) cand = c; else return (new(), null); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Text.Json.JsonException or KeyNotFoundException) { return (new(), null); }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(cand));
            var prov = doc.RootElement.TryGetProperty("Provenance", out var p) ? p : default;
            return (SkyWright.Core.ScanPlugins.Read(prov), null);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return (new(), $"Which plugins this scan checked cannot be read from {cand} ({ex.Message.TrimEnd('.')}).");
        }
    }
}
