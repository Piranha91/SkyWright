using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Mutagen.Bethesda.Plugins;
using Window = System.Windows.Window;

namespace Workbench;

/// <summary>The app shell, alive for the whole process while scenes come and go: the window, the Conflicts tab (the
/// bundle's ranked rows, subject rows by default, a toggle to all rows), the Records tree, and the slot the current
/// scene's 3D view sits in. viewprobe rebuilds the scene for another cell through its worklist cell switch (the host
/// returns with <c>CellSwitch</c> set); the shell keeps the window and the bundle, and lands on the asked-for reference
/// when the next scene arrives.</summary>
internal static class Shell
{
    internal static BundleConflicts? Bundle;
    internal static SeverityTable? Severity;
    internal static IReadOnlyList<RankedRow> Ranked = Array.Empty<RankedRow>();
    internal static IReadOnlyList<RankedFinding> Findings = Array.Empty<RankedFinding>();
    /// <summary>The launcher (manual mode): the Start tab and the state tools drive this one instance.</summary>
    internal static readonly Launcher Launcher = new();
    static Shell() { Workbench.Launcher.NotKeptChanged += RedrawForFact; }   // SC-1: the banner shows the fact as it is now
    internal static TabControl? Tabs;
    /// <summary>The navmesh repair of a Findings row: the open bundle's arm order, the write target, this checkout's navownprobe
    /// (and its navedit, for a plan that carries a set).</summary>
    internal static readonly RepairDesk Repair = new(() =>
    {
        var b = Bundle ?? throw new InvalidOperationException("no bundle is open, so the repair has no order to plan on.");
        var t = WorkbenchHost.TargetFromEnv() ?? throw new InvalidOperationException("no write target is set (the launcher's profile, or WB_INSTANCE, WB_PROFILE and WB_GAME_DATA), so the order cannot be read.");
        return (BundleConflicts.CandidateFile(b.Dir, b.Arm), t, NavRepairLane.ProbeExe(Launcher.Engine.HarnessDir()), RepairWork());
    }, t => Task.FromResult(HousecarlWriters.For(t, Path.Combine(RepairWork(), "skywright-data"), Program.Corpus(), WorkbenchHost.Say)),
       () => NavRepairLane.NaveditExe(Launcher.Engine.HarnessDir()));
    static string RepairWork() => Environment.GetEnvironmentVariable("WB_OUT") is { Length: > 0 } o ? o : Path.Combine(Path.GetTempPath(), "workbench");

    /// <summary>Each view by name: the group tab it sits in, and its tab inside the group (null for Start, a group of its
    /// own). The names are the views' own (Start, Conflicts, Findings, Results, Records, World) and their headers.</summary>
    static readonly Dictionary<string, (TabItem Group, TabItem? Inner, string Says)> Views = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bring a view to the front: its group, and its tab inside the group.</summary>
    internal static string ShowTab(string? header)
    {
        if (Tabs is null) throw new InvalidOperationException("no window is shown, so there is no tab to show.");
        var key = header?.Trim() ?? "";
        if (!Views.TryGetValue(key, out var v))
            throw new InvalidOperationException($"'{header}' is not a tab; show_tab takes one of {string.Join(", ", Views.Keys.Distinct(StringComparer.OrdinalIgnoreCase))}.");
        Tabs.SelectedItem = v.Group;
        if (v.Inner is { Parent: TabControl inner }) inner.SelectedItem = v.Inner;
        return $"the {v.Says} tab is in front";
    }

    /// <summary>A group of views: a tab of the window holding its own row of tabs.</summary>
    static TabItem Group(string header, string tip, params (string Key, string Header, string Tip, object Content)[] views)
    {
        var inner = new TabControl { Margin = new Thickness(0, 4, 0, 0) };
        var group = new TabItem { Header = header, Content = inner, ToolTip = tip };
        Views[header] = (group, null, header);
        foreach (var (key, h, t, content) in views)
        {
            var item = new TabItem { Header = h, Content = content, ToolTip = t };
            inner.Items.Add(item);
            Views[key] = Views[h] = (group, item, $"{header} › {h}");
        }
        // the group's own name brings its first view
        Views[header] = (group, (TabItem)inner.Items[0], $"{header} › {((TabItem)inner.Items[0]).Header}");
        return group;
    }
    internal static IReadOnlyList<string> WorklistCells = Array.Empty<string>();
    /// <summary>The load order the open bundle's rows are shown on, when the session named it in full; null otherwise.</summary>
    internal static LoadOrderSpec? BundleOrder;
    /// <summary>The scene being built or shown takes no edits (opened from the Results or World tab).</summary>
    internal static bool ReadOnlyScene;
    /// <summary>For a scene opened from a list with no conflict row open: the other reference to mark beside the selected one.</summary>
    internal static Func<string, string?>? PartnerFor;

    /// <summary>The other object of the open clash for the selected one: the open conflict row's other object, else the
    /// partner the open issue or Results row names (item 44: a switch row keeps both objects, as an Overlap row does).</summary>
    internal static FormKey? PartnerOf(FormKey selected) => PartnerOf(selected, CurrentRow, PartnerFor);

    /// <summary><see cref="PartnerOf(FormKey)"/> over the open conflict row and the partner a list named.</summary>
    internal static FormKey? PartnerOf(FormKey selected, RankedRow? open, Func<string, string?>? partnerFor)
    {
        string? o = open?.Row.SwitchFinding is { } issue ? PairOf(issue.RefKey, issue.OtherKey)?.Invoke(selected.ToString())
            : open is { } r ? r.Row.OtherKey : partnerFor?.Invoke(selected.ToString());
        return o is not null && FormKey.TryFactory(o, out var k) && k != selected ? k : null;
    }

    /// <summary>Each of a row's two objects the other's partner; null for a row that names fewer than two.</summary>
    internal static Func<string, string?>? PairOf(string? a, string? b) => a is null || b is null ? null
        : sel => string.Equals(sel, a, StringComparison.OrdinalIgnoreCase) ? b : string.Equals(sel, b, StringComparison.OrdinalIgnoreCase) ? a : null;

    /// <summary>Open an issue row (Other issues, or an issue section of the clash list) in the 3D view: on its object, with
    /// the other object it names marked, keyed and kept by Isolate beside it (item 44), as an Overlap row's are.</summary>
    internal static void OpenFindingRow(RankedFinding f)
    {
        if (SwitchWords.Selection(f) is { } pair) { OpenRow(pair); return; }
        var ticket = SceneDirector.BeginOpen();
        CurrentRow = null;
        Current?.RowOpened();
        // item 48: a navmesh row shows its cell with each plugin's version of the navmesh drawn over it
        if (f.Row.IsNavmeshRow && FormKey.TryFactory(f.Row.RefKey!, out var nav))
        {
            PartnerFor = null;
            Current?.NavRowOpened();   // C9: the last row's selection, marks and key entries go
            _ = OpenNavRow(nav, f.Row.A, f.Row.B, f.Row.Cell, ticket: ticket);   // a row naming one plugin draws its version alone (C7)
            return;
        }
        PartnerFor = PairOf(f.Row.RefKey, f.Row.OtherKey);
        OpenRef(f.Row.RefKey!, f.Row.Cell, f.Row.Route, f.Row.RouteClosed, ticket);
    }
    /// <summary>A few words the status line leads with while a read-only scene is shown (which setup it is), or null.</summary>
    internal static string? SceneCaption;
    internal static bool ShowAll;
    /// <summary>The "show decided" toggle: rows decided intentional that still apply are hidden unless it is on.</summary>
    internal static bool ShowDecided;
    static readonly CheckBox DecidedRows = new() { Content = "show clashes marked as intended", Margin = new Thickness(6, 2, 6, 2),
        ToolTip = "clashes you marked as intended stay hidden while the mark still applies" };
    internal static bool ShowFindingsOnly;
    static readonly CheckBox FindingsOnlyRows = new() { Content = "show places with only other issues", Margin = new Thickness(6, 2, 6, 2),
        ToolTip = "places where the checks found other issues (Other issues tab) but no clash between mods" };
    static readonly HashSet<int> ExpandedScenes = new();
    /// <summary>The access warnings whose every interaction is listed (their fold was clicked), by warning.</summary>
    static readonly HashSet<string> ExpandedAccess = new(StringComparer.Ordinal);
    internal static string? PendingLand { get => SceneDirector.CurrentTicket.Land; set => SceneDirector.CurrentTicket.Land = value; }            // a reference to land on when the next scene arrives
    internal static Stopwatch? SwitchClock;         // runs from a cell switch's request to the next scene's arrival
    internal static string? SwitchCell;
    internal static int ExpectFailures;
    internal static bool Closed;
    internal static string? LastLanding;
    static RankedRow? _currentRow;
    internal static RankedRow? CurrentRow
    {
        get => _currentRow;
        set { _currentRow = value; Current?.ShowReviewAvailability(); }
    }

    static Application? _app;
    internal static Window? Window;
    internal static readonly ContentControl ViewSlot = new();
    static readonly ContentControl BarSlot = new();
    static readonly TextBlock Banner = new() { Margin = new Thickness(6, 4, 6, 4), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    /// <summary>The room and the check the access warnings are listed for; drawn only where the results give a choice.</summary>
    static readonly ComboBox AccessRoomBox = AccessBox("the room whose access warnings are listed"), AccessCheckBox = AccessBox("whose access warnings are listed");
    static readonly TextBlock AccessFirstWords = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 6, 2) },
                              AccessBetweenWords = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 2, 6, 2) };
    static readonly WrapPanel AccessFilterRow = AccessFilters();

    static ComboBox AccessBox(string tip)
    {
        var box = new ComboBox { Visibility = Visibility.Collapsed, MinWidth = 120, MaxWidth = 300, Margin = new Thickness(0, 2, 6, 2), ToolTip = tip };
        box.SelectionChanged += (_, _) => AccessChosen();
        return box;
    }

    static WrapPanel AccessFilters()
    {
        var row = new WrapPanel { Margin = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };
        row.Children.Add(AccessFirstWords); row.Children.Add(AccessRoomBox); row.Children.Add(AccessBetweenWords); row.Children.Add(AccessCheckBox);
        return row;
    }

    static readonly ListBox ConflictList = new();
    static readonly ListBox FindingList = new();
    static readonly TreeView Records = new();
    /// <summary>P13: the list's box for clashes that do not involve the checked mod, said apart from the report choice's
    /// headline (<see cref="ScanScope.Shown"/>), which is about the mod's own issues.</summary>
    /// W1c (Codex Q7, rule 1b): two plugin names do not show two mods, so the box speaks of plugins.
    internal const string AllRowsWords = "also list clashes between other plugins";
    static readonly CheckBox AllRows = new() { Content = Line(AllRowsWords), Margin = new Thickness(6, 2, 6, 2),
        ToolTip = "off: only the clashes that involve the mods you checked; on: also the clashes this scan judged between other plugins in the "
                  + "cells it checked, found both with and without your mods, listed last and apart; they are not counted in the Start tab's number" };

    /// <summary>A line of the Conflicts tab that wraps at the panel's edge instead of being cut there (W1c, rule 5).</summary>
    static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>RW1-4: the box's words, which say what ticking it found: as written while off; on, how many clashes between other
    /// plugins it lists (last, not counted), or that the scan found none in the cells it checked.</summary>
    /// W1f (Codex Q21): <paramref name="others"/> is what the section draws under "show clashes marked as intended";
    /// <paramref name="hidden"/> those of them marked intended and hidden, said apart so "none" is never said of them.
    internal static string AllRowsLine(bool on, int others, int hidden = 0) =>
        !on ? AllRowsWords
        : others == 0 && hidden == 0 ? $"{AllRowsWords}: none in the cells this scan checked"
        : (others > 0 ? $"{AllRowsWords}: {others}, listed last, not counted" : AllRowsWords + ":")
          + (hidden > 0 ? $"{(others > 0 ? ";" : "")} {hidden} marked as intended, hidden" : "");

    /// <summary>W1f (Codex Q21): the other plugins' rows the box's section draws now, under "show clashes marked as intended"
    /// as the mod's rows are, and how many of them that switch hides; none while the box is off.</summary>
    internal static (IReadOnlyList<ReviewEntry> Listed, int Hidden) OthersNow()
    {
        if (Bundle is null || !ShowAll) return (Array.Empty<ReviewEntry>(), 0);
        var others = Others();
        var listed = ReviewList.For(new LiveSurface(), others, Standings, ShowDecided);
        return (listed, others.Count - listed.Count);
    }

    /// <summary>RW1-4, RW1b-1: the bundle's judged clashes that are not the mod's (<see cref="RowScope.NotAboutMod"/>: neither
    /// new with the mod nor naming a checked plugin), which <see cref="BundleConflicts.In"/> leaves out of the list and of every
    /// count; a row its check could not judge (<see cref="ScanScope.NotTested(ConflictRow)"/>) is no clash and is not listed.
    /// Ranked among themselves and numbered after the mod's rows, so none takes a mod's row's place. The Conflicts list shows
    /// them last, apart, only with the box ticked.</summary>
    internal static IReadOnlyList<RankedRow> Others()
    {
        if (Bundle?.Whole is not { Scope: { } scope } whole) return Array.Empty<RankedRow>();
        // W1d (Codex Q19): only rows the scan found in both load orders (read from the load order without the mods, never
        // from the absence of a credit), judged, and none of whose plugins a ticked mod provides
        var rows = whole.Rows.Concat(whole.PlacedBefore).Where(scope.OtherPlugins).ToList();
        if (rows.Count == 0) return Array.Empty<RankedRow>();
        int after = Ranked.Count == 0 ? 0 : Ranked.Max(r => r.Rank);
        return ConflictRanking.Rank(rows, Severity).Select(r => r with { Rank = after + r.Rank }).ToList();
    }

    /// <summary>W1d (rule 2c): the rows naming no checked plugin that the scan could not compare with the load order without the
    /// mods (<see cref="ScanScope.NotCompared"/>), on a scan that compares the two: never listed as clashes nor counted.</summary>
    internal static IReadOnlyList<ConflictRow> NotCompared() =>
        Bundle?.Whole is { Manual: true } whole ? whole.Rows.Where(ScanScope.NotCompared).ToList() : Array.Empty<ConflictRow>();

    /// <summary>W1d: the one line saying how many rows could not be compared, and why behind its "?" (per check).</summary>
    internal static string NotComparedLine(int n) =>
        $"{n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} more row(s) could not be compared with your load order without the mods";

    /// <summary>How many things those rows stand for: a lighting row can hold several lights of one place and reason
    /// (<see cref="LightRows"/>), so the line, its "?" and the saved state count the lights, never the rows.</summary>
    internal static int NotComparedCount(IEnumerable<ConflictRow> rows) => rows.Sum(r => r.Light?.Lights ?? 1);

    internal static string NotComparedWhy(IReadOnlyList<ConflictRow> rows) =>
        "They name no plugin of the mods you checked, and this scan cannot tell whether your load order without the mods has them too, "
        + "so they are not listed or counted. " + string.Join("; ", rows.GroupBy(r => (r.CheckId, r.NotComparedWhy))
            .Select(g => $"{ProbeNames.Of(g.Key.CheckId)} ({NotComparedCount(g)}): {g.Key.NotComparedWhy}")) + ".";

    /// <summary>W1c (Codex Q7, rule 1b): whose plugins an other plugins' clash is between, by the mod folder the scan's own record
    /// says provides each of its two plugins: " · within U" for one mod, " · between V1 and V2" for two; nothing when the
    /// record does not name a provider for both (never a guess).</summary>
    internal static string OthersWhose(ConflictRow r)
    {
        if (Bundle?.Scope is not { } scope || r.A.Length == 0 || r.B.Length == 0) return "";
        // W1d (rule 5, RW1c-6): "the base game" only for a plugin the app's own list of base-game and Creation Club files
        // names; any other plugin read from the game's Data folder is said to be there (ScanPlugins.WhereWords)
        static string Name(string plugin, string f) => !f.Equals("Data", StringComparison.OrdinalIgnoreCase) ? f
            : HarnessShared.BaseGamePlugins.IsBaseGame(ScanScope.PluginOf(plugin)) || HarnessShared.BaseGamePlugins.IsCreationClub(ScanScope.PluginOf(plugin)) ? "the base game"
            : SkyWright.Core.ScanPlugins.WhereWords(f);
        if (scope.ProviderOf(r.A) is not { } a || scope.ProviderOf(r.B) is not { } b) return "";
        string wa = Name(r.A, a), wb = Name(r.B, b);
        return wa.Equals(wb, StringComparison.OrdinalIgnoreCase) ? $" · within {wa}" : $" · between {wa} and {wb}";
    }

    /// <summary>W1c, rule 1c: a row counted as the mod's only because it is new with it, naming none of its checked plugins:
    /// " · appears with Sel in your load order"; nothing for any other row.</summary>
    internal static string AppearsWith(ConflictRow r) =>
        Bundle?.Scope is not { } scope || !scope.OnlyAppearsWith(r) ? "" : AppearsWithWords();

    /// <summary>W1h (Codex Q23 case 1, Q26): the same words for an other issue counted as a clash of its own that only appears
    /// with the mod, on both tabs that draw it (In the world and Other issues); nothing for any other row.</summary>
    internal static string AppearsWith(RankedFinding f) =>
        Bundle?.Scope is not { } scope || !CountedAlone(f, null) || !scope.OnlyAppearsWith(f.Row) ? "" : AppearsWithWords();

    /// <summary>W1i (rule 2): on a line of the mod's clash with the load order (standing <see cref="RowScope.Conflict"/>), the
    /// plugins outside the mod and its masters that make it one (<see cref="ScanScope.Outside"/>, the test the standing was
    /// stamped by) which <paramref name="line"/> does not already name: " · clashes with Third.esp", put right after what the
    /// line names (before " · also after a switch" or " · appears with …"); nothing for any other line, or when the line names
    /// them all.</summary>
    internal static string ClashWith(RowScope standing, IEnumerable<string?> parties, string line) =>
        Bundle?.Scope is not { } scope ? "" : ClashWithWords(standing, scope.Outside(parties), line);

    static string ClashWithWords(RowScope standing, IReadOnlyList<string> outside, string line)
    {
        if (standing != RowScope.Conflict) return "";
        var unnamed = outside.Where(p => !Names(line, p)).ToList();
        return unnamed.Count == 0 ? "" : " · clashes with " + (unnamed.Count == 1 ? unnamed[0] : string.Join(", ", unnamed.Take(unnamed.Count - 1)) + " and " + unnamed[^1]);
    }

    /// <summary>RW1i-4: <see cref="ClashWith(RowScope, IEnumerable{string?}, string)"/> for an other issue, the one call both
    /// tabs that draw it make (In the world through <see cref="ReviewList.Items"/>, Other issues through <see cref="FindingItem"/>).</summary>
    internal static string ClashWith(RankedFinding f, string line) =>
        Bundle?.Scope is not { } scope ? "" : ClashWithWords(f.Row.Standing, scope.Outside(f.Row), line);

    /// <summary>Whether a line names a plugin (or mod folder): its name, not as part of a longer name.</summary>
    static bool Names(string line, string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(line, $@"(?<![\w.\-]){System.Text.RegularExpressions.Regex.Escape(name)}(?![\w])",
                                                     System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static string AppearsWithWords()
    {
        var mods = Bundle!.Targets.Where(t => !SkyWright.Core.PluginFile.IsPlugin(t)).ToList();
        string who = mods.Count == 0 ? "the mods you checked" : mods.Count == 1 ? mods[0] : string.Join(", ", mods.Take(mods.Count - 1)) + " and " + mods[^1];
        return $" · appears with {who} in your load order";
    }

    /// <summary>W1h (Codex Q26): an other issue the Start tab's count holds on its own: a clash with the load order, counted as
    /// a clash, and not held inside a row (<paramref name="held"/>: the ranks the list's fold holds).</summary>
    internal static bool CountedAlone(RankedFinding f, IReadOnlySet<int>? held) =>
        f.Row.Standing == RowScope.Conflict && f.Row.Role != "counted, not a clash" && held?.Contains(f.Rank) != true;

    /// <summary>RW1-4: with the box ticked, the other plugins' clashes after the mod's, under their own heading, each line
    /// wrapping; the box's words say how many, or none.</summary>
    static void AddOthers(LiveSurface live)
    {
        // W1f (Codex Q21): the box changes only its own section, and that section follows "show clashes marked as intended"
        // as the mod's rows do; its heading's number is the lines drawn under it
        var (others, hidden) = OthersNow();
        var line = AllRowsLine(ShowAll && Bundle is not null, others.Count, hidden);
        AllRows.Content = Line(line);
        System.Windows.Automation.AutomationProperties.SetName(AllRows, line);
        if (Bundle is null) return;
        if (ShowAll && others.Count > 0)
        {
            // W1d, rule 2: every row listed here was found in both load orders (Shell.Others), so the words say so
            ConflictList.Items.Add(SectionItem($"Clashes between other plugins, not counted ({others.Count})",
                "These name no plugin of the mods you checked. This scan found them in the cells it checked with those mods in your load order, "
                + "and without them too. The Start tab does not count them."
                + (hidden > 0 ? $" {hidden} more marked as intended are hidden; tick \"show clashes marked as intended\" to list them." : "")));
            int n = 0;
            foreach (var e in others)
                ConflictList.Items.Add(RowItem(e, $"{++n}. {RowObjects(e.Row)}{OthersWhose(e.Row.Row)}"));
        }
        // rule 2c: rows the scan could not compare are not clashes of other plugins and not dropped silently: one line, with
        // the box ticked or not (RW1d-1; Codex Q19: "one accounted-for row + reason")
        var unknown = NotCompared();
        if (unknown.Count == 0) return;
        var said = new TextBlock { TextWrapping = TextWrapping.Wrap };
        said.Inlines.Add(new System.Windows.Documents.Run(NotComparedLine(NotComparedCount(unknown))));
        said.Inlines.Add(new System.Windows.Documents.InlineUIContainer(ProbeHelpPopup.Why(NotComparedWhy(unknown))) { BaselineAlignment = BaselineAlignment.Center });
        ConflictList.Items.Add(new ListBoxItem { Content = said, Foreground = Brushes.DarkGray, Tag = "not compared", Focusable = false });
    }
    internal static IReadOnlyList<TreeNode> Tree = Array.Empty<TreeNode>();
    internal static WorkbenchHost? Current;

    /// <summary>The list as it is now (the same switches the Conflicts tab uses); null with no grouping data. It is built
    /// when the list changes (the Conflicts tab's rebuild stores it: rows loaded, a filter switched, a decision made) and
    /// read from there, so the Start page's one-second refresh reads stored figures (last corrections, 34 point 5). What it
    /// was built from is kept with it, and anything changed since (another bundle's rows, a switch, the decisions file)
    /// builds it again on the next ask.</summary>
    internal static ScenesView? ViewNow()
    {
        var from = ViewInputs();
        if (_view is { } v && v.From.Equals(from)) return v.View;
        return Store(Bundle is null ? null : ReviewList.ScenesViewFor(new LiveSurface(), Standings, ShowDecided, ShowFindingsOnly), from);
    }

    static (ScenesView? View, ViewFrom From)? _view;

    /// <summary>What the list is built from: the rows (by identity), the switches, and the decisions file as it is on disk.</summary>
    readonly record struct ViewFrom(object? Bundle, object Ranked, object Findings, bool ShowAll, bool ShowDecided, bool ShowFindingsOnly,
                                    DateTime DecisionsWritten, long DecisionsLength);

    static ViewFrom ViewInputs()
    {
        DateTime written = default; long length = -1;
        if (new LiveSurface().WorkFolder is { Length: > 0 } wf)
        {
            var f = new FileInfo(Path.Combine(wf, DecisionStore.FileName));
            if (f.Exists) { written = f.LastWriteTimeUtc; length = f.Length; }
        }
        return new(Bundle, Ranked, Findings, ShowAll, ShowDecided, ShowFindingsOnly, written, length);
    }

    static ScenesView? Store(ScenesView? view, ViewFrom from) { _view = (view, from); return view; }

    /// <summary>W1f (Codex Q21, WC-4): the Start tab's count of what the scan found (<see cref="Found"/>, which no switch
    /// moves) against what the In the world list draws of it now (<see cref="Listed"/>), and, by kind, every one it does not
    /// draw: marked as intended and hidden, other issues folded in their place, other issues in places with only other
    /// issues, other issues tied to no place. Found is Listed plus the four. The mod's own issues and rows that cannot be
    /// sorted (under "Everything"), headings, folds, rows held inside a clash and the not-compared line add nothing.</summary>
    internal sealed record ListAccount(int Found, int Listed, int Intended, int Folded, int PlacesOnly, int Unplaced)
    {
        /// <summary>The access warnings with no interaction in the room and of the check chosen above the list.</summary>
        internal int OutsideFilter { get; init; }
    }

    /// <summary>The list's account now (<see cref="ListAccount"/>), from the same list model the window draws; null with no
    /// results open.</summary>
    internal static ListAccount? AccountNow()
    {
        if (Bundle is null) return null;
        int found = Launcher.ClashCounts(Bundle.Checks, HeldNow(), Bundle.Access, Bundle.Findings).Total;
        // every access warning counted is listed, whatever the switches say, but for the room and the check chosen above the list
        int access = 0, outside = 0;
        if (Bundle.Access is { } av && AccessTally.Of(av) is { } counted)
        {
            var part = AccessTally.Filter(av, AccessShown.Cell, AccessShown.CheckId);
            var alone = AccessTally.CountedAlone(av, Bundle.Findings);
            access = part.Counts!.Warnings + part.Warnings.Count(w => alone.Contains(w.Warning.FindingId));
            outside = counted.Warnings + alone.Count - access;
        }
        static bool Clash(FindingRow f) => f.Standing == RowScope.Conflict && f.Role != "counted, not a clash";
        if (ViewNow() is not { } v)
        {
            var shown = ReviewList.For(new LiveSurface(), Visible, Standings, ShowDecided);
            int rows = shown.Count(e => e.Row.Row.Standing == RowScope.Conflict);
            return new(found, rows + access, Visible.Count(r => r.Row.Standing == RowScope.Conflict) - rows, 0, 0, 0) { OutsideFilter = outside };
        }
        var fByRank = Findings.GroupBy(f => f.Rank).ToDictionary(g => g.Key, g => g.First());
        var byRank = Ranked.GroupBy(r => r.Rank).ToDictionary(g => g.Key, g => g.First());
        int listed = access, intended = 0, folded = 0;
        var inScenes = new HashSet<int>();
        foreach (var sv in v.Scenes)
        {
            var shownRanks = sv.Rows.Select(e => e.Row.Rank).ToHashSet();
            listed += sv.Rows.Count(e => e.Row.Row.Standing == RowScope.Conflict);
            intended += sv.Scene.Clusters.SelectMany(c => c.Ranks).Count(r => !shownRanks.Contains(r) && byRank.TryGetValue(r, out var x) && x.Row.Standing == RowScope.Conflict);
            int show = ExpandedScenes.Contains(sv.Scene.Number) ? sv.Scene.FindingRanks.Count : Math.Min(sv.Scene.FindingRanks.Count, ReviewList.FindingsFoldAt);
            listed += sv.Scene.FindingRanks.Take(show).Count(r => fByRank.TryGetValue(r, out var f) && Clash(f.Row));
            folded += sv.Scene.FindingRanks.Skip(show).Count(r => fByRank.TryGetValue(r, out var f) && Clash(f.Row));
            inScenes.UnionWith(sv.Scene.FindingRanks);
        }
        var held = v.Holding.Values.SelectMany(h => h.Also).Select(a => a.Rank).ToHashSet();
        var rest = Findings.Where(f => !inScenes.Contains(f.Rank) && !held.Contains(f.Rank) && Clash(f.Row)).ToList();
        return new(found, listed, intended, folded, rest.Count(f => f.Row.Clickable), rest.Count(f => !f.Row.Clickable)) { OutsideFilter = outside };
    }

    /// <summary>W1f (Codex Q21): the line above the list when it draws fewer of the clashes found than the Start tab counts:
    /// "2 of the 3 clashes found are listed here"; null when it draws them all.</summary>
    internal static string? ListedLine(ListAccount a) =>
        a.Listed >= a.Found ? null : $"{N(a.Listed)} of the {N(a.Found)} clashes found are listed here";

    /// <summary>Why, behind the line's "?": each kind it does not list, and the switch or click that lists it.</summary>
    internal static string ListedWhy(ListAccount a)
    {
        var parts = new List<string>();
        if (a.Intended > 0) parts.Add($"{N(a.Intended)} marked as intended (tick \"show clashes marked as intended\" to list {(a.Intended == 1 ? "it" : "them")})");
        if (a.Folded > 0) parts.Add($"{N(a.Folded)} other {(a.Folded == 1 ? "issue" : "issues")} folded in {(a.Folded == 1 ? "its" : "their")} place (click its \"more other issues\" line)");
        if (a.PlacesOnly > 0) parts.Add($"{N(a.PlacesOnly)} in places with only other issues (tick \"show places with only other issues\")");
        if (a.Unplaced > 0) parts.Add($"{N(a.Unplaced)} other {(a.Unplaced == 1 ? "issue" : "issues")} not tied to one place (the Other issues tab lists {(a.Unplaced == 1 ? "it" : "them")})");
        if (a.OutsideFilter > 0) parts.Add($"{N(a.OutsideFilter)} access {(a.OutsideFilter == 1 ? "warning" : "warnings")} outside the {(AccessShown.Cell is null ? "check" : AccessShown.CheckId is null ? "room" : "room and check")} chosen above the list "
                                           + $"(choose \"{(AccessShown.Cell is null ? AccessFilter.AllChecks : AccessFilter.AllRooms)}\"{(AccessShown is { Cell: not null, CheckId: not null } ? $" and \"{AccessFilter.AllChecks}\"" : "")} to list {(a.OutsideFilter == 1 ? "it" : "them")})");
        return $"The Start tab counts every clash this scan found; switches here do not change that number. Not listed now: {string.Join("; ", parts)}.";
    }

    static string N(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Per check, the Findings rows held inside a conflict row the list shows now (item 34).</summary>
    internal static IReadOnlyDictionary<string, int> HeldNow() => ViewNow()?.Held ?? new Dictionary<string, int>();

    /// <summary>How many of the mod's own rows the list holds inside another row now (B5).</summary>
    internal static int HeldOwnNow() => ViewNow()?.HeldOwn ?? 0;

    /// <summary>A conflict row with what it holds in the list as it is now (item 34); the row as it is when it holds nothing.</summary>
    internal static RankedRow WithHeld(RankedRow r) => r.Row.SwitchFinding is null
        ? ViewNow()?.Holding.GetValueOrDefault(r.Rank) ?? r : r;

    /// <summary>The mod's rows the Conflicts tab lists: every row the report choice lists (<see cref="BundleConflicts.In"/>,
    /// whose rows are the mod's by <see cref="ScanScope.Mods"/>), box ticked or not. W1f (RW1e-1, WC-2): the box adds only the
    /// other plugins' rows (<see cref="Others"/>), under their own heading; it never changes which of the mod's rows are listed.</summary>
    internal static IReadOnlyList<RankedRow> Visible => Ranked;

    /// <summary>A clash row's tooltip: no number of its own; the list's number (its place in its section) is the only one
    /// the modder reads (correction 7).</summary>
    internal static string RowText(RankedRow r) =>
        $"{r.Row.Kind}  {r.Row.A} / {r.Row.B}{(r.Row.Mesh is not null ? " (its mesh)" : "")}  ref {r.Row.RefKey}{(r.Row.RefBaseEditorId is { } e ? " " + e : "")}"
        + $"  [physical {r.PhysicalLabel}; check's evidence grade {r.EvidenceLabel}; {r.NewLabel}; severity {r.Severity} ({r.SeverityLabel})]"
        + (r.Row.MeshSentence is { } ms ? "\n      " + ms : "")
        + (r.Row.QuestNote is { } qn ? "\n      " + qn : "")
        + string.Concat(r.Row.History.Select(x => "\n      " + x.Detail))
        + (DoorWords.Sentence(r.Row.CheckId, r.Row.Summary) is { } dw ? "\n      " + dw : "");

    /// <summary>A row as the list shows it: rank, what clashes, the two mods and the object; the grades are in its tooltip.</summary>
    internal static string RowLabel(RankedRow r) =>
        $"{r.Rank}. {r.Row.Kind}  {r.Row.A} / {r.Row.B}  ·  {r.Row.RefBaseEditorId ?? r.Row.RefKey}";

    /// <summary>A row under its kind's section (item 26): its rank and the two objects that clash, each by its base's
    /// EditorID and the plugin of its FormKey; the rest is in its tooltip.</summary>
    internal static string RowObjects(RankedRow r) => RowObjects(r, false);
    internal static string RowObjects(RankedRow r, bool withIds) =>
        FindingWords.Object(r.Row.RefKey, r.Row.RefBaseEditorId, withIds)
        + (r.Row.OtherKey is { } o ? $"  ·  {FindingWords.Object(o, r.Row.OtherBaseEditorId, withIds)}" : "");

    // the tabs' width plus a 360-wide view; device-independent units. The window's frame takes about 13 of the 780, so the
    // tabs give way to their 340 minimum there (RS1e-1): 340 + the splitter's 5 + 360 fits the 767 inside
    internal const double MinWidth = 420 + 360, MinHeight = 480;

    internal static Window EnsureWindow(string title)
    {
        if (Window is not null) return Window;
        _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Theme.Apply(_app);                                   // dark by default
        // the rows wrap at the panel's edge instead of being cut there (correction 11)
        ScrollViewer.SetHorizontalScrollBarVisibility(ConflictList, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(Records, true);
        ConflictList.SelectionChanged += (_, _) =>
        {
            switch (ConflictList.SelectedItem)
            {
                case ListBoxItem { Tag: RankedRow r }: OpenRow(r); break;
                case ListBoxItem { Tag: Scene sc } when sc.BestRank is { } best && Visible.FirstOrDefault(x => x.Rank == best) is { } row: OpenRow(row); break;
                case ListBoxItem { Tag: RankedFinding f }: SetBanner(new LiveSurface().OpenFinding(f)); break;
                case ListBoxItem { Tag: FoldTag fold }: ExpandedScenes.Add(fold.Scene); FillConflicts(); break;
                case ListBoxItem { Tag: AccessLine { Kind: AccessLineKind.Fold, Finding: { } warning } }: ExpandedAccess.Add(warning); FillConflicts(); break;
                // the object in its room; no route is drawn, because the result holds none
                case ListBoxItem { Tag: AccessLine { Target: { } target } line }: CurrentRow = null; OpenRef(target, line.Cell); break;
                case ListBoxItem { Tag: ClashEntry c }:
                    try { SetBanner(ClashList.OpenEntry(c)); } catch (InvalidOperationException ex) { SetBanner(ex.Message); }
                    break;
            }
        };
        // a reference picked in Records: the camera goes to it; its cell is the tree's own when no clash row names it (item 57)
        Records.SelectedItemChanged += (_, e) =>
        {
            if (_following || e.NewValue is not TreeViewItem { Tag: TreeNode { Kind: "ref" } n } item) return;
            CurrentRow = null;
            PickRecord(n, (ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem)?.Tag as TreeNode);
        };
        RecordsFind.TextChanged += (_, _) => FillTree(Tree);
        ScrollViewer.SetHorizontalScrollBarVisibility(FindingList, ScrollBarVisibility.Disabled);   // its lines wrap instead
        FindingList.SelectionChanged += (_, _) =>
        {
            if (FindingList.SelectedItem is not ListBoxItem { Tag: RankedFinding f } || _markingFinding) return;
            if (f.Row.Opens) { WorkbenchHost.Say($"open finding {f.Rank}: {f.Row.Identity}"); OpenFindingRow(f); }
            else SetBanner("This issue does not open in the 3D view.", $"{ProbeNames.Of(f.Row.CheckId)}: {f.Row.WhyNot}");
        };
        DecidedRows.Checked += (_, _) => { ShowDecided = true; FillConflicts(); };
        DecidedRows.Unchecked += (_, _) => { ShowDecided = false; FillConflicts(); };
        FindingsOnlyRows.Checked += (_, _) => { ShowFindingsOnly = true; FillConflicts(); };
        FindingsOnlyRows.Unchecked += (_, _) => { ShowFindingsOnly = false; FillConflicts(); };
        ReviewList.Changed += () => Window?.Dispatcher.BeginInvoke(FillConflicts);
        AllRows.Checked += (_, _) => { ShowAll = true; FillConflicts(); };
        AllRows.Unchecked += (_, _) => { ShowAll = false; FillConflicts(); };
        var conflictsTab = new DockPanel();
        DockPanel.SetDock(ConflictsChoice, Dock.Top); conflictsTab.Children.Add(ConflictsChoice);
        DockPanel.SetDock(AllRows, Dock.Top); DockPanel.SetDock(DecidedRows, Dock.Top); DockPanel.SetDock(FindingsOnlyRows, Dock.Top);
        conflictsTab.Children.Add(AllRows); conflictsTab.Children.Add(DecidedRows); conflictsTab.Children.Add(FindingsOnlyRows);
        DockPanel.SetDock(ConflictsNotAgain, Dock.Top); conflictsTab.Children.Add(ConflictsNotAgain);
        DockPanel.SetDock(AccessFilterRow, Dock.Top); conflictsTab.Children.Add(AccessFilterRow); conflictsTab.Children.Add(ConflictList);
        // a navmesh Findings row's repair (RepairDesk): previewed, then written to a new patch, read back and re-checked
        var repairPreview = new Button { Content = "Preview repair", Margin = new Thickness(4), ToolTip = "Preview how the repair would reconnect a navmesh border or follow moved ground." };
        var repairWrite = new Button { Content = "Write repair", Margin = new Thickness(4), ToolTip = "Write the previewed repair to a new patch and check it." };
        RankedFinding? Selected() => FindingList.SelectedItem is ListBoxItem { Tag: RankedFinding f } ? f : null;
        repairPreview.Click += async (_, _) =>
        {
            if (Selected() is not { } f) { SetBanner("select a navmesh row under Other issues first."); return; }
            try { var p = await Repair.PreviewAsync(f); SetBanner("repair preview: " + p.Sentence); foreach (var e in p.Plans) foreach (var i in e.Invariants) WorkbenchHost.Say($"repair preview: {e.Navmesh}: {i}"); }
            catch (Exception ex) { SetBanner("repair preview refused: " + ex.Message); }
        };
        repairWrite.Click += async (_, _) =>
        {
            if (Selected() is not { } f) { SetBanner("select a navmesh row under Other issues first."); return; }
            try { var r = await Repair.WriteAsync(f, "WbNavRepair"); SetBanner((r.NotChecked is null ? "repair: " : "repair written, not checked: ") + r.Sentence); foreach (var (row, kind, verdict) in r.Verdicts) WorkbenchHost.Say($"repair re-check: {kind} {row}: {verdict}"); }
            // a refusal for open parent values is its own whole sentence ("The repair was not written: ..."); others are prefixed
            catch (RepairParentsOpen ex) { SetBanner(ex.Message); }
            catch (Exception ex) { SetBanner("repair write refused: " + ex.Message); }
        };
        // the last written repair, taken back: the file its write made (and the folder, if it made it), unless changed or enabled
        var repairTakeBack = new Button { Content = "Take back repair", Margin = new Thickness(4),
                                          ToolTip = "Remove the last repair patch if it’s unchanged and disabled in MO2." };
        repairTakeBack.Click += async (_, _) =>
        {
            try { SetBanner(await Repair.TakeBackAsync()); }
            catch (Exception ex) { SetBanner("take back refused: " + ex.Message); }
        };
        // the parent values a refused repair left open, in the record conflict view planned in the repair's patch
        var repairParents = new Button { Content = "Parent records", Margin = new Thickness(4),
                                         ToolTip = "Choose cell record values when a repair needs your decision." };
        repairParents.Click += async (_, _) =>
        {
            if (Repair.OpenParents is not { } o) return;
            var path = Path.Combine(o.Target.PatchRoot, "(new patch)", o.Plugin);
            var records = o.Open.Select(x => x.Record).Distinct().ToList();
            if (records.Count == 1) { await RecordConflictWindow.OpenAsync(o.Target, records[0], path); return; }
            var menu = new ContextMenu();
            Dictionary<Mutagen.Bethesda.Plugins.FormKey, string>? titles = null;
            try { titles = await CoreParentRecordSource.TitlesAsync(o.Target, records); }
            catch (Exception ex) { SkyWright.Core.MemoryFailure.ThrowIfOutOfMemory(ex); }   // the FormIDs stand
            foreach (var r in records)
            {
                var mi = new MenuItem { Header = titles?[r] ?? $"{o.Open.First(x => x.Record == r).RecordType} {SkyWright.Core.FormIdToken.Of(r)}" };
                mi.Click += async (_, _) => await RecordConflictWindow.OpenAsync(o.Target, r, path);
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = repairParents; menu.IsOpen = true;
        };
        void UpdateRepairActions()
        {
            var selected = Selected();
            bool eligible = selected is not null && RepairDesk.CanPreview(selected);
            repairPreview.Visibility = repairWrite.Visibility = eligible ? Visibility.Visible : Visibility.Collapsed;
            repairWrite.IsEnabled = eligible && Repair.Preview?.RowId == selected!.Row.Identity;
            repairParents.Visibility = Repair.OpenParents is null ? Visibility.Collapsed : Visibility.Visible;
            repairTakeBack.Visibility = Repair.Made is null ? Visibility.Collapsed : Visibility.Visible;
        }
        ToolTipService.SetShowOnDisabled(repairWrite, true);
        Repair.Changed += () => repairPreview.Dispatcher.BeginInvoke(UpdateRepairActions);
        FindingList.SelectionChanged += (_, _) => UpdateRepairActions();
        UpdateRepairActions();
        var repairBar = new WrapPanel();
        repairBar.Children.Add(repairPreview); repairBar.Children.Add(repairWrite); repairBar.Children.Add(repairParents); repairBar.Children.Add(repairTakeBack);
        var findingsTab = new DockPanel();
        // A reopened bundle can have an undo receipt before the user selects a row.
        findingsTab.IsVisibleChanged += (_, _) => { if (findingsTab.IsVisible) UpdateRepairActions(); };
        ((System.Collections.Specialized.INotifyCollectionChanged)FindingList.Items).CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                findingsTab.Dispatcher.BeginInvoke(UpdateRepairActions);
        };
        DockPanel.SetDock(FindingsChoice, Dock.Top); findingsTab.Children.Add(FindingsChoice);
        DockPanel.SetDock(FindingsNotAgain, Dock.Top); findingsTab.Children.Add(FindingsNotAgain);
        DockPanel.SetDock(repairBar, Dock.Top);
        findingsTab.Children.Add(repairBar); findingsTab.Children.Add(FindingList);
        // Three tabs: Start (load, check), Conflicts (what was found, three ways), Explore (the load order as it is)
        ConflictRecordsOnly.Checked += (_, _) => { if (!OnlyConflictRecords) SetOnlyConflictRecords(true); };
        ConflictRecordsOnly.Unchecked += (_, _) => { if (OnlyConflictRecords) SetOnlyConflictRecords(false); };
        var recordsTab = new DockPanel();
        // Find, as the Start tab's mod list has it (item 57): the tree keeps its height while it filters
        var findRow = new DockPanel { Margin = new Thickness(6, 4, 6, 2) };
        var findLabel = new TextBlock { Text = "Find", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(findLabel, Dock.Left); DockPanel.SetDock(RecordsFindCount, Dock.Right);
        findRow.Children.Add(findLabel); findRow.Children.Add(RecordsFindCount); findRow.Children.Add(RecordsFind);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(RecordsFind, findLabel);
        DockPanel.SetDock(findRow, Dock.Top);
        DockPanel.SetDock(ConflictRecordsOnly, Dock.Top);
        recordsTab.Children.Add(findRow); recordsTab.Children.Add(ConflictRecordsOnly); recordsTab.Children.Add(Records);
        var tabs = Tabs = new TabControl { MinWidth = 340 };
        var start = new TabItem { Header = "Start", Content = LauncherView.Build(), ToolTip = "load a Data folder, a profile or earlier results, and check a mod" };
        Views["Start"] = (start, null, "Start");
        tabs.Items.Add(start);
        tabs.Items.Add(Group("Conflicts", "what the checks found",
            ("Conflicts", "In the world", "clashes between mods at a place in the world; pick one to see it in the view", conflictsTab),
            ("Findings", "Other issues", "what the checks found that is not a clash at one place: missing masters, navmesh, patch advice", findingsTab),
            ("Results", "Patch comparisons", "Compare predicted conflicts with a saved evaluation’s patch edits.", ResultsView.Build())));
        Views["Earlier results"] = Views["Results"];   // scripts may pass the previous tab header
        tabs.Items.Add(Group("Explore", "the load order as it is, without a check",
            ("Records", "Records", "the cells and references of the scene shown, by worldspace", recordsTab),
            ("World", "World", "the map and cells of the loaded Data folder or profile", WorldView.Build())));
        var settingsTab = new TabItem { Header = "Settings", Content = LauncherView.BuildSettings(), ToolTip = "the MO2 instance and profile, where patches and working files go, and the editing switches" };
        Views["Settings"] = (settingsTab, null, "Settings");
        tabs.Items.Add(settingsTab);
        tabs.SelectedIndex = Bundle is null ? 0 : 1;           // the Start tab until a bundle is open
        ViewSlot.Content ??= EmptyView;
        if (Records.Items.Count == 0) Records.Items.Add(new TreeViewItem { Header = "Open a clash or a cell to see its records.", IsEnabled = false, FontStyle = FontStyles.Italic });
        var root = new DockPanel();
        // one Open control for anything the window opens; each kind is a reader (InputReaders)
        InputReaders.Register(new ClashListReader());
        InputReaders.Register(new ResultsInputReader());
        InputReaders.Register(new BundleReader());
        InputReaders.Register(new ProfileReader());
        InputReaders.Register(new DataFolderReader());
        OpenBar.StartInput = DataFolderOrder.StartGame;
        var openBar = OpenBar.Build();
        DockPanel.SetDock(openBar, Dock.Top);
        DockPanel.SetDock(Banner, Dock.Top);
        // the tabs and the 3D view side by side, with a splitter to drag: a long list can be given room, the view keeps its minimum
        // RS1e-1: at a narrow window the tabs give way down to their own minimum, so the view's column keeps its 360 (TabsAndView)
        var top = new TabsAndView();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420), MinWidth = 340 });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 360 });
        var splitter = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch,
                                          Background = Theme.Brush(Theme.Line), ToolTip = "drag to give the lists or the view more room" };
        // the view with its own bar right under it, so a table below never sits between them. RS1e-1: the view keeps its
        // floor (ViewColumn) and a bar taller than the rest scrolls inside its own area
        var viewColumn = new ViewColumn();
        var barScroll = new ScrollViewer { Content = new BarHost { Child = BarSlot }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                           HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        viewColumn.Children.Add(ViewSlot); viewColumn.Children.Add(barScroll);
        Grid.SetColumn(tabs, 0); Grid.SetColumn(splitter, 1); Grid.SetColumn(viewColumn, 2);
        top.Children.Add(tabs); top.Children.Add(splitter); top.Children.Add(viewColumn);
        // Earlier results' table runs across the whole window under the tabs and the view, while that tab is in front
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(4, GridUnitType.Star), MinHeight = 300 });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        var tableSplit = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                                            Background = Theme.Brush(Theme.Line), ToolTip = "drag to give the table or the view more room" };
        var table = ResultsView.Table;
        Grid.SetRow(top, 0); Grid.SetRow(tableSplit, 1); Grid.SetRow(table, 2);
        body.Children.Add(top); body.Children.Add(tableSplit); body.Children.Add(table);
        GridLength tableHeight = body.RowDefinitions[2].Height;
        void PlaceTable()
        {
            bool show = ResultsView.Results is not null && Views.TryGetValue("Results", out var r) && Tabs.SelectedItem == r.Group && r.Inner is { Parent: TabControl inner } && inner.SelectedItem == r.Inner;
            if (show == (table.Visibility == Visibility.Visible)) return;
            if (!show) tableHeight = body.RowDefinitions[2].Height;           // kept for the next time the tab comes to the front
            table.Visibility = tableSplit.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            body.RowDefinitions[2].Height = show ? tableHeight : new GridLength(0);
            body.RowDefinitions[2].MinHeight = show ? 120 : 0;
        }
        // the group tabs and the tabs inside them both raise SelectionChanged here
        tabs.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not TabControl) return;
            PlaceTable();
            if (Views.TryGetValue("Explore", out var ex) && Tabs.SelectedItem == ex.Group) FollowScene();
        }));
        ResultsView.EvaluationOpened += PlaceTable;
        table.Visibility = tableSplit.Visibility = Visibility.Collapsed;
        body.RowDefinitions[2].Height = new GridLength(0); body.RowDefinitions[2].MinHeight = 0;
        PlaceTable();
        root.Children.Add(openBar);
        var strip = Loading.Strip();                           // one bar for whatever is loading now
        DockPanel.SetDock(strip, Dock.Top);
        root.Children.Add(strip);
        root.Children.Add(Banner); root.Children.Add(body);
        // The view keeps room of its own: below this the tabs would take the whole width (a 360x240 window drew the scene
        // into a 1x66 view, stage 3 receipts). A smaller size asked for opens at this minimum and says so.
        Window = new Window { Title = title, Width = 1440, Height = 960, MinWidth = MinWidth, MinHeight = MinHeight, Content = root,
                              Background = Theme.Brush(Theme.Back), Foreground = Theme.Brush(Theme.Text),
                              Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/SkyWright;component/SkyWright.ico")) };
        // a closed window ends the scene's frame loop, or the idle wait when no scene is open (Program's loop then ends)
        Window.Closed += (_, _) => { ResultsView.EvaluationOpened -= PlaceTable; Closed = true; Current?.StopFrame(); SceneDirector.Wake(); };
        // a close while a scan runs asks first, after any other question on the same close (a write's comes first)
        Window.Closing += ScanClosing;
        FillConflicts();
        FillFindings();
        StartServer(Window.Dispatcher);
        return Window;
    }

    // ---- closing the window during a scan (the owner's "Yes, both", decisions row 197) ----

    /// <summary>What a close request does about a running scan: close as before (no scan), keep the window open (the
    /// default, "Keep scanning"), or stop the scan and close once it has ended.</summary>
    internal enum ScanCloseChoice { Close, Keep, Stop }

    /// <summary>After the deferred scan question (outside the Closing event): Close closes the window now, Keep leaves
    /// it open, Stop goes on to stop the scan (true).</summary>
    internal static bool StopAfterAsk(ScanCloseChoice choice, Action close)
    {
        if (choice == ScanCloseChoice.Close) close();
        return choice == ScanCloseChoice.Stop;
    }

    /// <summary>The rule, apart from the window: no scan, unchanged; else the modder is asked (<paramref name="ask"/>: true
    /// for "Stop the scan and close").</summary>
    internal static ScanCloseChoice ScanClose(bool scanRunning, Func<bool> ask) =>
        !scanRunning ? ScanCloseChoice.Close : ask() ? ScanCloseChoice.Stop : ScanCloseChoice.Keep;

    /// <summary>The owner of a scene's close (WorkbenchHost's WriteCloser), when that owner sets it: while it says yes that owner
    /// asks the write's question and then this scan's itself, so this handler stands aside.</summary>
    internal static Func<bool>? OtherCloseQuestion;

    static bool _scanStopping, _scanAsked;

    /// <summary>A close request while a scan runs is held, and asked after the event (so a write's question on the same close
    /// comes first); "Stop the scan and close" stops it through the Stop button's owner and closes when it has ended.</summary>
    static void ScanClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (OtherCloseQuestion?.Invoke() == true || _scanStopping || Launcher.RunTask is not { IsCompleted: false } || e.Cancel) return;
        e.Cancel = true;
        if (_scanAsked) return;
        _scanAsked = true;
        Window!.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            try
            {
                if (OtherCloseQuestion?.Invoke() == true) return;
                // Keep scanning keeps the window open, even when the scan ended while it was asked (as WriteCloser decides);
                // a scan that ended before this deferred question: nothing to ask, the close the modder asked for goes on
                if (!StopAfterAsk(ScanClose(Launcher.RunTask is { IsCompleted: false }, AskStopScan), () => Window.Close())) return;
                _scanStopping = true;
                SetBanner("Stopping the scan and every check it started, then closing…");
                WorkbenchHost.Say("closing: " + await Launcher.StopForClose());
                Window.Close();
            }
            finally { _scanAsked = false; }
        }));
    }

    /// <summary>The window's question on a close during a scan: "Keep scanning" is the default (Enter and Esc).</summary>
    internal static bool AskStopScan()
    {
        var dlg = new Window { Title = "A scan is running", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                               Owner = Window, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var keep = new Button { Content = "Keep scanning", IsDefault = true, IsCancel = true, Margin = new Thickness(4), Padding = new Thickness(10, 3, 10, 3) };
        var stop = new Button { Content = "Stop the scan and close", Margin = new Thickness(4), Padding = new Thickness(10, 3, 10, 3) };
        bool stopped = false;
        keep.Click += (_, _) => dlg.Close();
        stop.Click += (_, _) => { stopped = true; dlg.Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(keep); buttons.Children.Add(stop);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = ScanCloseQuestion(Launcher.RunFolder, Launcher.Untied is not null), TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(buttons);
        dlg.Content = panel;
        // the scan ending while this is asked makes the question untrue: it closes as "Keep scanning", so the window stays
        // open showing the finished scan (review of round 8, must-fix 3)
        if (Launcher.RunTask is { } scan)
            dlg.Loaded += (_, _) => scan.ContinueWith(_ => dlg.Dispatcher.BeginInvoke(() => { if (dlg.IsVisible && !stopped) dlg.Close(); }), TaskScheduler.Default);
        dlg.ShowDialog();
        return stopped;
    }

    /// <summary>The question's words. <paramref name="untied"/>: the scan is not in SkyWright's job (Launcher.Launch could not
    /// put it there), so a check still running when the window closes is not sure to end with it, and the question does not
    /// promise that it is.</summary>
    internal static string ScanCloseQuestion(string? folder, bool untied = false) =>
        (untied
            ? $"Closing now asks the scan and its checks to stop. A check still running after {Launcher.CloseWait.TotalSeconds:0} seconds may continue after SkyWright closes. You won't get a final result. Files already written stay"
            : "Closing now stops the scan and its checks. You won't get a final result. Files already written stay")
        + (folder is null ? "." : $" in {folder}.");

    /// <summary>Each decided row's standing as last compared, shared by the window's decision buttons and the state tools.</summary>
    internal static readonly Dictionary<string, DecisionMatch> Standings = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>M5d (RM5-2): each row's last re-check outcome, for the session; every host writes and reads it here.</summary>
    internal static readonly RecheckOutcomes Rechecks = new();

    /// <summary>M5d: a landing ended on <paramref name="h"/>: when it is the landing of a row's own open, say that row's
    /// re-check outcome the banner has not shown (<see cref="RecheckOutcomes.Sentence"/>) on the banner, over the landing's.
    /// M5e (RM5d-2): the row is the one the open's own <paramref name="ticket"/> names (T1, RCT-2: carried from the click
    /// through any scene rebuild), not <see cref="CurrentRow"/>, which a scene rebuild (a row in another cell) empties; its
    /// number is the one the list shows now. T5-1: the sentence is said once the reads it rests on have ended, and the
    /// window's thread is not held while they run (<see cref="LandingSaid"/>); the banner shows the landing's own words
    /// until then.</summary>
    internal static void Landed(WorkbenchHost h, OpenTicket ticket)
    {
        if (ticket.Row is not { } row) return;
        ticket.Row = null;
        if (!ticket.IsCurrent) return;
        // M5e: the evidence is read (the patch, the mod list, the order's plugin files) only for an outcome not yet said,
        // so a landing of a row said before reads nothing
        if (Rechecks.Of(row) is not { Shown: false } o) return;
        int? rank = Ranked.FirstOrDefault(r => r.Row.Identity == row)?.Rank
                    ?? (CurrentRow is { } cr && cr.Row.Identity == row ? cr.Rank : null);
        var of = rank is { } n ? $"conflict {n}" : o.Of ?? "this conflict";
        LandingSaid = SayOnceRead(RecheckOutcomes.Sentence(o, of, h.RecheckStampNow(o.Plugin)));

        async Task SayOnceRead(Task<string> sentence)
        {
            var said = await sentence;
            // T5-1: the window's thread ran other work while the reads were awaited, so the open's own ticket is asked
            // again before anything is said: a newer open keeps the banner, and so does another scene shown since. Only
            // a sentence that is said counts the outcome as shown; one not said stays for the row's next opening.
            if (ticket.IsCurrent && ReferenceEquals(Current, h) && Rechecks.Said(o)) SetBanner(said);
        }
    }

    /// <summary>T5-1: the last landing's re-check words (<see cref="Landed"/>): ended once that landing has said them on
    /// the banner or has been dropped for a newer open. Nothing in the window waits for it; a test awaits it before it
    /// reads the banner.</summary>
    internal static Task LandingSaid { get; private set; } = Task.CompletedTask;

    /// <summary>The MCP state tools' server, when <c>WB_MCP_PORT</c> asks for one (DESIGN.md section 7).</summary>
    internal static StateServer? Server;

    static void StartServer(Dispatcher ui)
    {
        if (Environment.GetEnvironmentVariable("WB_MCP_PORT") is not { Length: > 0 } ps) return;
        if (!int.TryParse(ps, out var port) || port is < 1 or > 65535)
        { WorkbenchHost.Say($"MCP state tools not started: WB_MCP_PORT '{ps}' is not a port number."); return; }
        try
        {
            // Started off the UI thread so no continuation waits for the dispatcher this thread is about to run.
            Server = Task.Run(() => StateServer.StartAsync(port, new StateHub(ui, new LiveSurface()) { Launcher = Launcher, Standings = Standings })).GetAwaiter().GetResult();
            WorkbenchHost.Say($"MCP state tools ({StateTools.StateName}, {StateTools.ActName}) served at {Server.Url}/ (Streamable HTTP)");
        }
        catch (Exception ex) { WorkbenchHost.Say($"MCP state tools not started on port {port}: {ex.GetBaseException().Message}"); }
    }

    internal static void StopServer()
    {
        if (Server is null) return;
        Task.Run(async () => await Server.DisposeAsync()).GetAwaiter().GetResult();
        Server = null;
    }

    /// <summary>One short line on the banner; <paramref name="more"/>, the reason or the detail, is behind a "?" in its
    /// tooltip (Piranha's wording rule, feedback item 18).</summary>
    /// <remarks>SC-1: every text the banner shows passes through here, and here alone the settings save's one not-kept fact
    /// (<see cref="Launcher.NotKept"/>) is added to it: no caller supplies the line, so no writer can lose it. SC-6: the order is
    /// the message of the moment first, the not-kept line after it; both wrap whole.</remarks>
    internal static void SetBanner(string text, string? more = null)
    {
        _bannerTurn++;
        _bannerOwn = (text, more is { Length: > 0 } ? more : null);
        // SC-4: in houseCARL mode a change's note goes on with every later banner of the work it started, the last one too
        if (_carried is { } c)
        {
            if (Launcher.Saves != c.Saves) _carried = null;           // saved since: the line is no longer true
            else
            {
                text = Launcher.AndKept(text, c.Note).Line;
                more = string.Join(" ", new[] { more is { Length: > 0 } own ? Callout.Sentence(own) : null, c.Said.Length > 0 ? Callout.Sentence(c.Said) : null, c.Note.More }.OfType<string>());
                if (!c.Working()) _carried = null;
            }
        }
        _bannerMessage = (text, more is { Length: > 0 } ? more : null);
        DrawBanner();
    }

    /// <summary>SC-1: the banner drawn from the message of the moment and the settings save's not-kept fact as it is now; the
    /// fact changing (set, renamed, cleared by a write) draws it again, so the line is there exactly while the fact is.</summary>
    static void DrawBanner()
    {
        var (text, more) = _bannerMessage;
        var fact = Launcher.NotKept;
        if (fact is not null)
        {
            text = text.Trim().Length == 0 ? fact.Line : Callout.Sentence(text) + " " + fact.Line;     // SC-6: message first
            more = more is null ? fact.More : Callout.Sentence(more) + "\n\n" + fact.More;
        }
        _bannerSaid = text; _bannerMore = more;
        Banner.Inlines.Clear();
        Banner.Inlines.Add(new System.Windows.Documents.Run(text.Length > 0 && char.IsLower(text[0]) ? char.ToUpperInvariant(text[0]) + text[1..] : text));
        if (_bannerMore is not null)
            Banner.Inlines.Add(new System.Windows.Documents.Run("  ?") { Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Theme.Dim)) });
        Banner.ToolTip = _bannerMore is { } m ? char.ToUpperInvariant(m[0]) + m[1..] : null;
        WorkbenchHost.Say("banner: " + text + (_bannerMore is { } said ? " | " + said.Replace('\n', ' ') : ""));
    }

    /// <summary>SC-1: the fact changed: the banner is drawn again with the message it shows (on the banner's own thread).</summary>
    static void RedrawForFact()
    {
        if (Banner.Dispatcher.CheckAccess()) DrawBanner();
        else Banner.Dispatcher.BeginInvoke(DrawBanner);
    }

    static string _bannerSaid = "";
    static string? _bannerMore;
    static (string Text, string? More) _bannerMessage = ("", null);

    /// <summary>RS1b-1: the one owner of what the banner says after a change of the modder's (a 3D-view switch, a key, a
    /// button): the change's words (<paramref name="said"/>, may be empty), then, when it was not kept as usual, what keeping
    /// it said (<paramref name="kept"/>), in one line, its detail behind the "?". A not-kept line is then carried by every
    /// later banner while <paramref name="working"/> says the work the change started (cells built or prepared) is under
    /// way, and by the first banner after it ends; the next change said, or a write of the settings, ends it.</summary>
    /// <remarks>SC-1: a free-mode refusal (<see cref="KeptNote.Held"/>) is not carried here: the banner adds the settings save's
    /// fact to every text while it is outstanding. What is carried is a note that is no such fact: houseCARL mode's (SC-4).</remarks>
    internal static void SayChange(string said, string? more, KeptNote? kept, Func<bool> working)
    {
        _carried = null;
        if (kept is { Held: true }) kept = null;
        var line = said.Length == 0 && kept is not null ? new KeptNote(Callout.Sentence(kept.Line), kept.More) : Launcher.AndKept(said, kept);
        SetBanner(line.Line, line.More ?? more);
        if (kept is { Back: false } && working()) _carried = new Carried(said, kept, working, Launcher.Saves);
    }
    sealed record Carried(string Said, KeptNote Note, Func<bool> Working, int Saves);
    /// <summary>Q24 (B3): the work a change started ended without a banner of its own (Follow camera's frame had nothing to
    /// move): a carried notice ends with it, so the next, unrelated banner carries only its own words.</summary>
    internal static void WorkEnded() { if (_carried is { } c && !c.Working()) _carried = null; }
    static Carried? _carried;
    static int _bannerTurn;
    static (string Text, string? More) _bannerOwn = ("", null);
    /// <summary>How many banners have been set: a change can tell whether its own handler said something after it.</summary>
    internal static int BannerTurn => _bannerTurn;
    /// <summary>The last banner's own words and detail, without a carried line.</summary>
    internal static (string Text, string? More) BannerOwn => _bannerOwn;
    /// <summary>The banner's tooltip text (its reason or detail), or null.</summary>
    internal static string? BannerMore => _bannerMore;

    static bool _markingFinding;

    /// <summary>Mark a Findings row in its tab for a repair (the state tools' and the script's repair steps): selected, so the
    /// repair buttons follow it, and scrolled into view; a row that opens no viewer does not say so on the banner here, as a
    /// repair of it is under way.</summary>
    internal static void SelectFinding(RankedFinding f)
    {
        foreach (var it in FindingList.Items)
            if (it is ListBoxItem { Tag: RankedFinding g } li && g.Rank == f.Rank)
            {
                _markingFinding = true;
                try { FindingList.SelectedItem = li; } finally { _markingFinding = false; }
                FindingList.ScrollIntoView(li);
                // wrapped rows are tall and the list scrolls by whole rows, so ScrollIntoView can leave the row cut at the
                // list's lower edge; once the list is laid out, put the row at the top, where it shows whole
                int at = FindingList.Items.IndexOf(li);
                FindingList.Dispatcher.BeginInvoke(() =>
                {
                    if (ListScroller(FindingList) is { CanContentScroll: true } sv) sv.ScrollToVerticalOffset(at);
                    else li.BringIntoView();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
                return;
            }
    }
    /// <summary>The banner as the state tools read it: its line, and its tooltip's reason in brackets.</summary>
    internal static string BannerText => _bannerMore is { } m ? $"{_bannerSaid} ({m})" : _bannerSaid;

    /// <summary>The scroll viewer inside a list's template, or null before the list is laid out.</summary>
    static ScrollViewer? ListScroller(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (ListScroller(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    /// <summary>Put a scene's view and bar into the window (replacing the last scene's).</summary>
    internal static void Mount(UIElement view, UIElement bar) { ViewSlot.Content = view; BarSlot.Content = bar; }
    internal static void Unmount() { ViewSlot.Content = EmptyView; BarSlot.Content = null; }

    /// <summary>What the 3D view shows before any scene: its name only (a sentence about clashes read as an error before
    /// anything was loaded); how to fill it is in the tooltip.</summary>
    static readonly UIElement EmptyView = new TextBlock
    {
        Text = "3D view",
        ToolTip = "Pick a clash under Conflicts › In the world, or a place under Explore › World, to see it here.",
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, FontSize = 14,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim),
    };

    static ListBoxItem EmptyItem(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Focusable = false, IsHitTestVisible = false, Foreground = Theme.Brush(Theme.Dim), Padding = new Thickness(6, 8, 6, 8),
    };

    /// <summary>Let WPF draw what was just set (the loading banner) before the thread goes to rebuild the scene.</summary>
    internal static void Flush()
    {
        var f = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => f.Continue = false);
        Dispatcher.PushFrame(f);
    }

    /// <summary>SkyWright's grouping data the scenes are built from, or why it is not there.</summary>
    internal static SceneKeyPolicy? ScenePolicy => _scenePolicy.Value.Policy;
    internal static string? ScenePolicyRefusal => _scenePolicy.Value.Refusal;
    static readonly Lazy<(SceneKeyPolicy? Policy, string? Refusal)> _scenePolicy = new(() =>
    {
        // WB_SCENE_POLICY, else the build's Data\\scene-policy.json, copied from SkyWright's data\\scene-policy.json
        string? path;
        try { path = Program.Piece(HarnessShared.CheckoutLayout.Piece.ScenePolicy, "grouping data (scene-policy.json)"); }
        catch (InvalidOperationException ex) { return (null, ex.Message); }
        if (!File.Exists(path)) return (null, $"the grouping data is not at '{path}', so rows are listed without scenes; build SkyWright again.");
        try { return (SceneKeyPolicy.Load(path), null); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Text.Json.JsonException) { return (null, ex.Message); }
    });

    /// <summary>B4: the line above each results list saying which choice it is listed in, whichever scan made it.</summary>
    static readonly TextBlock ConflictsChoice = ChoiceLine(), FindingsChoice = ChoiceLine();
    /// <summary>Under it, for results that nothing can be checked again in: why, and what to try (<see cref="BundleConflicts.NotAgain"/>).</summary>
    static readonly TextBlock ConflictsNotAgain = ChoiceLine(), FindingsNotAgain = ChoiceLine();
    static void ShowNotAgain(TextBlock line)
    {
        line.Text = Bundle?.NotAgain ?? "";
        line.Visibility = line.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static TextBlock ChoiceLine() => new() { Margin = new Thickness(6, 4, 6, 2), TextWrapping = TextWrapping.Wrap, Foreground = Theme.Brush(Theme.Dim) };
    static void ShowChoice(TextBlock line, bool others = false)
    {
        // item 59: and, for a scan that checked only some plugins of a mod, which ones. B0c: the line shows which plugins were
        // checked; why a plugin was not (V1-2) is long, so the whole headline is the line's tooltip
        var (shown, full) = Bundle is { } b0 ? ReportChoice.PluginsCheckedParts(b0.Dir) : (null, null);
        line.Text = Bundle is { Mode: { } m } b
            ? ReportChoice.Heading(m, b.ModeRecorded, others) + (shown is not null ? " " + shown + (full != shown ? " (hover for why)" : "") : "") : "";
        line.ToolTip = full != shown ? full : null;
        line.Visibility = line.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static void FillConflicts()
    {
        ConflictList.Items.Clear();
        FillAccessFilter();
        // RW1c-10: with the box ticked the line says the other plugins' clashes are listed too
        ShowChoice(ConflictsChoice, ShowAll && Bundle is not null);
        ShowNotAgain(ConflictsNotAgain);
        // the switches sort a check's rows: with no check open they have nothing to sort
        AllRows.Visibility = DecidedRows.Visibility = FindingsOnlyRows.Visibility = Bundle is null ? Visibility.Collapsed : Visibility.Visible;
        // a clash list loaded with no check open: its clashes, as written
        if (Bundle is null && ClashList.Current is { } cl)
        {
            ConflictList.Items.Add(new ListBoxItem { Content = $"{cl.Title ?? Path.GetFileName(cl.File)}: {cl.Clashes.Count} clash(es)", FontWeight = FontWeights.Bold,
                                                     Foreground = Brushes.LightSkyBlue, ToolTip = cl.File, IsEnabled = false });
            foreach (var c in cl.Clashes) ConflictList.Items.Add(new ListBoxItem { Content = ClashList.Label(c), Tag = c, ToolTip = ClashList.Tip(c) });
            ConflictsEmpty();
            return;
        }
        var live = new LiveSurface();
        // the one list model the conflicts and scenes state parts render: scenes by cell, decision order inside each,
        // intentional rows behind the toggle; stored, so the counts read elsewhere are the list's as drawn (ViewNow)
        var from = ViewInputs();
        var built = ReviewList.ScenesViewFor(live, Standings, ShowDecided, ShowFindingsOnly);
        Store(Bundle is null ? null : built, from);
        // W1f (Codex Q21): when the list draws fewer of the clashes found than the Start tab counts, one line says how many it
        // draws, and why the rest are not listed behind its "?"
        if (AccountNow() is { } account && ListedLine(account) is { } listedLine)
        {
            var said = new TextBlock { TextWrapping = TextWrapping.Wrap };
            said.Inlines.Add(new System.Windows.Documents.Run(listedLine));
            said.Inlines.Add(new System.Windows.Documents.InlineUIContainer(ProbeHelpPopup.Why(ListedWhy(account))) { BaselineAlignment = BaselineAlignment.Center });
            ConflictList.Items.Add(new ListBoxItem { Content = said, Foreground = Brushes.DarkGray, Tag = "listed here", Focusable = false });
        }
        if (Bundle?.Access is { } access)
            foreach (var line in AccessLinesNow(access)) ConflictList.Items.Add(AccessItem(line, access));
        if (built is { } view)
        {
            // Findings indexed by rank once; long runs folded; findings-only cells counted unless the toggle lists them
            var byRank = Findings.GroupBy(f => f.Rank).ToDictionary(g => g.Key, g => g.First());
            foreach (var it in ReviewList.Items(view, byRank, ReviewList.FindingsFoldAt, ExpandedScenes, Bundle?.Manual == true, ScenePolicy))
                ConflictList.Items.Add(it.Kind switch
                {
                    "header" => new ListBoxItem { Content = Heading(it), Tag = it.Tag, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, ToolTip = it.Tip },
                    "section" => SectionItem(it.Text, it.Tip),
                    "row" => RowItem((ReviewEntry)it.Tag!, it.Text + (it.Tag is ReviewEntry re ? AppearsWith(re.Row.Row) : ""), it.Tip),
                    "finding" => WorldFindingItem((RankedFinding)it.Tag!, it.Text.TrimStart() + AppearsWith((RankedFinding)it.Tag!), it.Tip),
                    "fold" => new ListBoxItem { Content = Line(it.Text), Tag = it.Tag, FontStyle = FontStyles.Italic, Foreground = Brushes.LightSkyBlue },
                    _ => new ListBoxItem { Content = Line(it.Text), FontStyle = FontStyles.Italic, Foreground = Brushes.DarkGray, ToolTip = it.Tip },
                });
            AddOthers(live);
            ConflictsEmpty();
            return;
        }
        foreach (var e in ReviewList.For(live, Visible, Standings, ShowDecided)) ConflictList.Items.Add(RowItem(e));
        AddOthers(live);
        ConflictsEmpty();
    }

    /// <summary>A line of the access section; one that opens an object or a fold answers a click, the others do not.</summary>
    static ListBoxItem AccessItem(AccessLine l, AccessView view)
    {
        if (l.Kind == AccessLineKind.Heading) return SectionItem(l.Text);
        bool opens = l.Kind is AccessLineKind.Fold or AccessLineKind.Warning || l.Target is not null;
        var text = Wrapped(l.Text);
        text.Margin = new Thickness(l.Kind switch { AccessLineKind.View => 0, AccessLineKind.Decision => 28, AccessLineKind.Warning or AccessLineKind.NotSettled or AccessLineKind.Current => 14, AccessLineKind.Detail when l.Finding is null => 14, _ => 28 }, 0, 0, 0);
        return new ListBoxItem
        {
            Content = text, Tag = l, Focusable = opens, IsHitTestVisible = opens,
            ContextMenu = l.Kind == AccessLineKind.Warning && AllWarnings(view).FirstOrDefault(w => w.FindingId == l.Finding) is { } warning ? AccessMenu(warning, view) : null,
            FontWeight = l.Kind is AccessLineKind.Warning or AccessLineKind.Current ? FontWeights.SemiBold : FontWeights.Normal,
            FontStyle = l.Kind == AccessLineKind.Fold ? FontStyles.Italic : FontStyles.Normal,
            Foreground = l.Kind switch { AccessLineKind.View or AccessLineKind.Detail => Brushes.DarkGray, AccessLineKind.NotSettled => Theme.Brush(Theme.NotSettled), _ => Theme.Brush(Theme.Text) },
            // a bar beside it too, so it is told apart without its colour
            BorderBrush = l.Kind == AccessLineKind.NotSettled ? Theme.Brush(Theme.NotSettled) : null, BorderThickness = new Thickness(l.Kind == AccessLineKind.NotSettled ? 3 : 0, 0, 0, 0),
        };
    }

    internal static IEnumerable<AccessWarningRow> AllWarnings(AccessView v) => v.All.Concat(v.CheckViews.SelectMany(x => x.All));

    /// <summary>The access section's lines now, each decided warning with the modder's decision under it.</summary>
    static IReadOnlyList<AccessLine> AccessLinesNow(AccessView access)
    {
        var live = new LiveSurface();
        Func<AccessFilteredWarning, string?>? decided = DecisionStore.For(live.WorkFolder) is { } store && live.Binding is { } b
            ? w => AccessWarningDecisions.Words(AccessWarningDecisions.StandingOf(store, b.Instance, b.Profile, w)) : null;
        return AccessLines.Of(access, ExpandedAccess, decided, AccessShown);
    }

    static bool _fillingAccess;

    /// <summary>Fills the two boxes from the open results and keeps the choice only where they still offer it.</summary>
    static void FillAccessFilter()
    {
        _fillingAccess = true;
        try
        {
            string? Fill(ComboBox box, IReadOnlyList<AccessChoice> choices, string? chosen)
            {
                box.Items.Clear();
                foreach (var c in choices) box.Items.Add(new ComboBoxItem { Content = c.Words, Tag = c.Key });
                box.Visibility = choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                int at = Math.Max(0, choices.ToList().FindIndex(c => string.Equals(c.Key, chosen, StringComparison.OrdinalIgnoreCase)));
                if (choices.Count == 0) return null;
                box.SelectedIndex = at;
                return choices[at].Key;
            }
            var access = Bundle?.Access;
            AccessShown = new(Fill(AccessRoomBox, access is null ? [] : AccessTally.Rooms(access), AccessShown.Cell),
                              Fill(AccessCheckBox, access is null ? [] : AccessTally.Checks(access), AccessShown.CheckId));
            (AccessFirstWords.Text, AccessBetweenWords.Text) = AccessFilter.BoxWords(AccessRoomBox.Items.Count > 0, AccessCheckBox.Items.Count > 0);
            AccessBetweenWords.Visibility = AccessBetweenWords.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AccessFilterRow.Visibility = AccessRoomBox.Items.Count + AccessCheckBox.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _fillingAccess = false; }
    }

    static void AccessChosen()
    {
        if (_fillingAccess) return;
        AccessShown = new((AccessRoomBox.SelectedItem as ComboBoxItem)?.Tag as string, (AccessCheckBox.SelectedItem as ComboBoxItem)?.Tag as string);
        FillConflicts();
    }

    /// <summary>The room and the check the access warnings are listed for now; a choice the open results do not hold is let go
    /// (<see cref="FillAccessFilter"/>).</summary>
    internal static AccessFilter AccessShown { get; private set; } = AccessFilter.None;

    /// <summary>A warning's right-click: decide it for every interaction it lists, or undo that.</summary>
    static ContextMenu AccessMenu(AccessWarningRow w, AccessView view)
    {
        var menu = new ContextMenu();
        // a decision is on the whole warning: said while the boxes hide some of its interactions
        string all = AccessShown.Any && AccessTally.Filter(view, AccessShown.Cell, AccessShown.CheckId).Warnings.FirstOrDefault(x => x.Warning.FindingId == w.FindingId) is { OutsideFilter: > 0 }
            ? $" (all {w.Impacts.Count} interactions of this warning)" : "";
        void Add(string header, Action<DecisionStore, string, string> act)
        {
            var item = new MenuItem { Header = header + all };
            item.Click += (_, _) =>
            {
                var live = new LiveSurface();
                if (DecisionStore.For(live.WorkFolder) is not { } store) { SetBanner("No Work Folder is set, so a decision cannot be kept; set one on Start."); return; }
                if (live.Binding is not { } b) { SetBanner("No instance and profile are open, so a decision cannot say which load order it is about; open one on Start."); return; }
                try { act(store, b.Instance, b.Profile); }
                catch (IOException ex) { SetBanner($"The decisions file could not be written ({ex.Message.TrimEnd('.')}); close what holds it and try again."); return; }
                FillConflicts();
            };
            menu.Items.Add(item);
        }
        foreach (var v in Decisions.Verdicts)
            Add(char.ToUpperInvariant(v[0]) + v[1..], (store, instance, profile) => AccessWarningDecisions.Decide(store, instance, profile, w, v, "", DateTimeOffset.UtcNow));
        menu.Items.Add(new Separator());
        Add("Undo decision", (store, instance, profile) => AccessWarningDecisions.Undo(store, instance, profile, w));
        return menu;
    }

    /// <summary>A place's heading, with its note (W1i-3: why nothing is drawn under it) beside it in the list's grey note style.</summary>
    static TextBlock Heading(ListItem it)
    {
        var t = Line(it.Text);
        if (it.Note is { } note)
            t.Inlines.Add(new System.Windows.Documents.Run(" · " + note) { FontWeight = FontWeights.Normal, FontStyle = FontStyles.Italic, Foreground = Brushes.DarkGray });
        return t;
    }

    static void ConflictsEmpty()
    {
        if (ConflictList.Items.Count > 0) return;
        ConflictList.Items.Add(EmptyItem(Bundle is null ? "Check a mod on Start or open Load › Previous results."
                                                         : "No clash to list with these switches. Turn one on above to see more."));
    }

    /// <summary>A section's line: one kind of clash, one check or one kind of issue, with its count; it is not a row to open.</summary>
    /// <summary>A section's line; one with a tooltip (a held-back check's "not validated", item 33) is in orange and answers the
    /// mouse so its tooltip shows, still not selectable.</summary>
    internal static ListBoxItem SectionItem(string text, string? tip = null) =>
        new() { Content = Line(text), FontWeight = FontWeights.SemiBold, Foreground = Theme.Brush(tip is null ? Theme.Text : Theme.HeldBack), Focusable = false,
                IsHitTestVisible = tip is not null, ToolTip = tip, Margin = new Thickness(0, 4, 0, 0) };

    /// <summary>A row's words under its section: indented, and wrapped at the panel's edge, every line under the first
    /// (correction 11).</summary>
    static TextBlock Wrapped(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 0, 0) };

    /// <summary>A clash row: under its kind's section, the list's own words for it (<paramref name="inSection"/>, its number
    /// within the section and its objects); else its whole label. Its tooltip is the list's (<paramref name="tip"/>: a merged
    /// row's carries each held row's own sentence), else the row's grades.</summary>
    static ListBoxItem RowItem(ReviewEntry e, string? inSection = null, string? tip = null)
    {
        var r = e.Row;
        string decided = e.Decision is { } d ? $"\n   {d.Verdict}: {d.Reason} — {e.Standing.Sentence}" : "";
        // W1i (rule 2): a whole label names the plugin its clash rests on after what it names (a line under its section has
        // the words from ReviewList.Items)
        string shown = inSection ?? RowLabel(r) + ClashWith(r.Row.Standing, ScanScope.Parties(r.Row), RowLabel(r)) + AppearsWith(r.Row);
        if (r.Row.ObserverViews.Count > 1)
            shown += $"\n   Right-click to choose from {r.Row.ObserverViews.Count} saved viewpoints.";
        var item = new ListBoxItem { Content = inSection is not null ? Wrapped(shown + decided) : Line(shown + decided), Tag = r, ToolTip = tip ?? RowText(r) };
        if (r.Row.ObserverViews.Count > 1)
            item.ContextMenu = OcclusionRows.ViewMenu(r.Row.ObserverViews, view => OpenRowAt(r, view));
        if (r.InvolvesTarget) item.FontWeight = FontWeights.SemiBold;
        if (e.Standing.Standing == Standing.Reconsider) item.Foreground = Brushes.Salmon;
        else if (e.Decision is not null) item.Foreground = Brushes.DarkGray;
        return item;
    }

    /// <summary>W1i (rule 1): an other issue's line In the world, in the weight the Other issues tab draws the same row
    /// (<see cref="Weigh"/>); one that is not the mod's stays grey.</summary>
    static ListBoxItem WorldFindingItem(RankedFinding f, string text, string? tip)
    {
        var item = new ListBoxItem { Content = Wrapped(text), Tag = f, ToolTip = tip };
        Weigh(item, f);
        if (!f.InvolvesTarget) item.Foreground = Brushes.DarkGray;
        return item;
    }

    /// <summary>W1i (rule 1): an other issue's weight, the same on both tabs: semi-bold when it is the mod's (its ranking's
    /// <see cref="RankedFinding.InvolvesTarget"/>, the row's stamped standing the counts read), as a clash row is.</summary>
    static void Weigh(ListBoxItem item, RankedFinding f)
    {
        if (f.InvolvesTarget) item.FontWeight = FontWeights.SemiBold;
    }

    /// <summary>The Findings tab: read-only, ranked; a clickable row opens the viewer, any other says why in the banner.</summary>
    internal static void FillFindings()
    {
        FindingList.Items.Clear();
        ShowChoice(FindingsChoice);
        ShowNotAgain(FindingsNotAgain);
        // each ticked check first: ran with its rows, or why not, so a check that failed never reads as one that found nothing
        // and right under its line, that check's rows, one section per kind of issue (items 27, 28)
        bool manual = Bundle?.Manual == true;
        // a row held inside a clash In the world lists (item 34) is listed there, and here only counted in its check's tooltip
        var view = ViewNow();
        var heldRanks = (view?.Holding.Values ?? Enumerable.Empty<RankedRow>()).SelectMany(r => r.Also).Select(a => a.Rank).ToHashSet();
        var byCheck = Findings.Where(f => !heldRanks.Contains(f.Rank)).GroupBy(f => f.Row.CheckId).ToDictionary(g => g.Key, g => g.ToList());
        if (Bundle is { } opened)
        {
            foreach (var group in opened.Coverage.Where(c => c.Status != "measured").GroupBy(c => c.Status))
                FindingList.Items.Add(new ListBoxItem { Content = Wrapped($"Physical checks {group.Key} ({group.Count()}) · "
                    + string.Join(", ", group.Select(c => ProbeNames.Of(c.Check)))), ToolTip = string.Join("\n", group.Select(c => c.Check + " · " + c.Why)) });
            if (opened.Coverage.Count > 0)
            {
                var details = new Expander { Header = $"Physical coverage · {opened.Arm}" };
                details.Expanded += (_, _) => details.Content ??= new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Text = string.Join("\n", opened.Coverage.SelectMany(c => new[] { $"{ProbeNames.Of(c.Check)} · {c.Status} · {c.Why}" }
                        .Concat(c.Subjects.Select(p => $"  {p.FormKey} {p.Other} · {p.Physical} · {p.Detail}")))) };
                FindingList.Items.Add(new ListBoxItem { Content = details });
            }
            if (opened.PlacementHistory.Count > 0)
            {
                var details = new Expander { Header = $"{opened.PlacementHistory.Count} placement and scale differences · record details" };
                details.Expanded += (_, _) => details.Content ??= new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 270, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Text = string.Join("\n", opened.PlacementHistory.Select(x => x.Detail + "   " + x.Source)) };
                FindingList.Items.Add(new ListBoxItem { Content = details });
            }
        }
        foreach (var c in Bundle?.Checks ?? Array.Empty<CheckStatus>())
        {
            FindingList.Items.Add(CheckItem(c, view?.Held));
            // the places it could not judge are not issues: under "Everything", one line with the reason behind its "?"
            if (Bundle?.Mode == ReportMode.Everything && NotTestedItem(c) is { } nt) FindingList.Items.Add(nt);
            // rows that cannot be sorted (B1) are never taken for the mod's own: in the default choice, one line says them
            if (Bundle?.Mode == ReportMode.LoadOrder && UnsortedItem(c) is { } us) FindingList.Items.Add(us);
            if (byCheck.Remove(c.CheckId, out var own)) AddIssueSections(own, manual);
        }
        if (Bundle is null) FindingList.Items.Add(EmptyItem("Check a mod on Start or open Load › Previous results."));
        // rows of a check the list has no line for: under their check's name
        foreach (var rest in byCheck.Values.OrderBy(l => l[0].Rank))
        {
            FindingList.Items.Add(SectionItem(ProbeNames.Of(rest[0].Row.CheckId)));
            AddIssueSections(rest, manual);
        }
    }

    static void AddIssueSections(IReadOnlyList<RankedFinding> rows, bool manual)
    {
        foreach (var g in rows.GroupBy(f => FindingWords.KindTitle(f.Row.Kind)))
        {
            var check = g.First().Row.CheckId;
            var head = SectionItem($"{g.Key} ({g.Count()}){ReviewList.NotValidated(check)}", PipelineView.HeldNote(check));
            head.Margin = new Thickness(14, 2, 0, 0);
            FindingList.Items.Add(head);
            // B8: under "Everything", a section's conflicts first; the mod's own rows, and rows that cannot be sorted, each
            // under a collapsed line of their own
            var (clashes, own, unsorted) = BySide(g.ToList());
            var fs = clashes.Concat(own).Concat(unsorted).ToList();
            var lines = FindingWords.Lines(fs, (f, ids) => FindingWords.Participants(f.Row, ids));
            for (int i = 0; i < clashes.Count; i++) FindingList.Items.Add(FindingItem(fs[i], manual, i + 1, lines[i]));
            AddFolded(ScanScope.OwnFoldLine(own.Count), fs, lines, clashes.Count, own.Count, manual);
            AddFolded(ScanScope.UnsortedFoldLine(unsorted.Count), fs, lines, clashes.Count + own.Count, unsorted.Count, manual);
        }
    }

    /// <summary>B8: a section's rows by where they stand: conflicts with the load order (and any other row the choice lists),
    /// the mod's own, and rows that cannot be sorted, each in rank order.</summary>
    internal static (List<RankedFinding> Clashes, List<RankedFinding> Own, List<RankedFinding> Unsorted) BySide(IReadOnlyList<RankedFinding> rows) =>
        (rows.Where(f => f.Row.Standing is not (RowScope.Own or RowScope.Unsorted)).ToList(),
         rows.Where(f => f.Row.Standing == RowScope.Own).ToList(),
         rows.Where(f => f.Row.Standing == RowScope.Unsorted).ToList());

    /// <summary>A collapsed line, "In the mod itself (18)", with its rows under it, shown when the line is opened.</summary>
    static void AddFolded(string text, IReadOnlyList<RankedFinding> fs, IReadOnlyList<string> lines, int from, int count, bool manual)
    {
        if (count == 0) return;
        var items = Enumerable.Range(from, count).Select(i => FindingItem(fs[i], manual, i + 1, lines[i])).ToList();
        foreach (var it in items) it.Visibility = Visibility.Collapsed;
        var toggle = new Button { Content = "▸ " + text, Padding = new Thickness(2, 0, 2, 0), Margin = new Thickness(28, 2, 0, 2),
                                  HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                                  Foreground = Theme.Brush(Theme.Dim), ToolTip = "show these rows" };
        toggle.Click += (_, _) =>
        {
            bool open = items[0].Visibility != Visibility.Visible;
            foreach (var it in items) it.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = (open ? "▾ " : "▸ ") + text;
            toggle.ToolTip = open ? "hide these rows" : "show these rows";
        };
        System.Windows.Automation.AutomationProperties.SetName(toggle, text);
        FindingList.Items.Add(new ListBoxItem { Content = toggle, Focusable = false, Tag = "fold" });
        foreach (var it in items) FindingList.Items.Add(it);
    }

    /// <summary>A Findings row's line on the Other issues tab; <paramref name="number"/> is its place in its section.</summary>
    internal static ListBoxItem FindingItem(RankedFinding f, bool manual, int number, string? shown = null)
    {
        // the row names only what takes part; its toggle shows the whole sentence under it (item 28). Both wrap at the list's
        // width (the list scrolls only up and down). The toggle is a button, so a click on it does not open the row.
        // RW1i-4: the plugin the clash rests on, when the line does not name it, as In the world says it
        var names = shown ?? FindingWords.Participants(f.Row);
        var label = new TextBlock { Text = $"{number}. {names}{ClashWith(f, names)}{AppearsWith(f)}", TextWrapping = TextWrapping.Wrap };
        var detail = new TextBlock { Text = FindingWords.Line(f, manual), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
                                     Margin = new Thickness(22, 2, 0, 4), Foreground = Theme.Brush(Theme.Dim), FontWeight = FontWeights.Normal };
        var toggle = new Button { Content = "\u25B8", Width = 20, Padding = new Thickness(0), Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Top,
                                  Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "show the details" };
        toggle.Click += (_, _) =>
        {
            bool open = detail.Visibility != Visibility.Visible;
            detail.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = open ? "\u25BE" : "\u25B8";
            toggle.ToolTip = open ? "hide the details" : "show the details";
        };
        // a screen reader (and UI Automation) tells the toggles apart by their row's words
        System.Windows.Automation.AutomationProperties.SetName(toggle, "details of " + label.Text);
        var head = new DockPanel();
        DockPanel.SetDock(toggle, Dock.Left);
        head.Children.Add(toggle); head.Children.Add(label);
        var body = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        body.Children.Add(head); body.Children.Add(detail);
        var item = new ListBoxItem { Content = body, Tag = f };
        Weigh(item, f);
        if (f.Row.Role == "incomplete") item.Foreground = Brushes.DarkOrange;
        return item;
    }

    /// <summary>A check state in plain words, and whether it is something the modder must act on: a check that was asked for
    /// and did not give its result (refused, blocked, no result, failed). A check that does not apply, is not built yet or is
    /// a step done by hand is not, any more than one that ran. Red (salmon) is the window's colour for something to act on.
    /// A check that ended without a result says what happened and what to try in the page's own sentence for the scan's
    /// reason (<see cref="CheckEnds"/>), as the Start page does; only a refusal by design keeps runcontrol's sentence.</summary>
    internal static (string Words, bool ActOn) CheckStateWords(CheckStatus c)
    {
        (string, bool) Ended(bool actOn)
        {
            // a receipt that states no execution is read as an error
            var e = CheckEnds.For(c.Execution.Length > 0 ? c.Execution : "failed", ProbeNames.Of(c.CheckId));
            return ($"{e.Word}: {e.Sentence}", actOn);
        }
        return c.State switch
        {
            "ran" when c.Warning is { } warning => (string.Join(" ", new[] { warning }.Concat(c.Lines.Select(Callout.Sentence))), true),
            "ran" => ($"ran, {CheckStatusWords.Rows(c)}", false),
            "rejected" when c.ExclusionReason is { } reason => (reason, true),
            "not-applicable" => ($"does not apply here: {c.Why}", false),
            "unsupported" => ($"cannot be checked yet: {c.Why}", false),
            "manual" => ($"a step done by hand: {c.Why}", false),
            "blocked" when ScanPipeline.RefusedByDesign(c.Execution) && CheckEnds.UnreadableHeader(c.Why) is null => ($"could not run here: {c.Why}", true),
            "blocked" when CheckEnds.UnreadableHeader(c.Why) is { } plugin
                => ($"could not read a plugin: {CheckEnds.For(c.Execution, ProbeNames.Of(c.CheckId), plugin).Sentence}", true),
            _ => Ended(true),
        };
    }

    /// <summary>A check's places it could not judge, as one line (items 61 (a) and 49): "Not tested (N)" with why behind a
    /// "?"; null when it judged every place it read.</summary>
    internal static ListBoxItem? NotTestedItem(CheckStatus c)
    {
        if (c.NotTested <= 0) return null;
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 0, 0) };
        line.Inlines.Add(new System.Windows.Documents.Run($"Not tested ({c.NotTested.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})"));
        line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(ProbeHelpPopup.Why(c.NotTestedWhy ?? "the check could not judge these places")) { BaselineAlignment = BaselineAlignment.Center });
        return new ListBoxItem { Content = line, Foreground = Brushes.DarkGray, Tag = "not tested" };
    }

    /// <summary>A check's rows that cannot be sorted, as one line in the default choice (B1): "N row(s) could not be sorted;
    /// scan again", why behind a "?"; null when it has none.</summary>
    internal static ListBoxItem? UnsortedItem(CheckStatus c)
    {
        if (c.Unsorted <= 0 || c.UnsortedListed) return null;
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 0, 0) };
        line.Inlines.Add(new System.Windows.Documents.Run(ScanScope.UnsortedLine(c.Unsorted)));
        line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(ProbeHelpPopup.Why(ScanScope.UnsortedWhy)) { BaselineAlignment = BaselineAlignment.Center });
        return new ListBoxItem { Content = line, Tag = "not sorted" };
    }

    /// <summary>List the open results in <paramref name="mode"/> (items 61 (a) and 49), from the rows as read, without a new
    /// scan; the row the view is on stays selected when the choice still lists it. Says what it did, or why not.</summary>
    internal static string ApplyReport(ReportMode mode)
    {
        if (Bundle is not { } b) return "no results are open; the choice applies to the next scan.";
        if (b.Mode == mode) return $"the results already list {ReportChoice.Words(mode).ToLowerInvariant()}.";
        var at = CurrentRow?.Row.Identity;
        Bundle = (b.Whole ?? b).In(mode);
        Ranked = ConflictRanking.Rank(Bundle.Rows, Severity);
        Findings = FindingRanking.Rank(Bundle.Findings, Severity);
        if (at is not null) CurrentRow = CurrentRow?.Row.SwitchFinding is null
            ? Ranked.FirstOrDefault(r => r.Row.Identity == at)
            : SwitchWords.Selection(Findings.FirstOrDefault(r => r.Row.Identity == at));
        if (Window is not null) { FillConflicts(); FillFindings(); }
        return $"the results now list {ReportChoice.Words(mode).ToLowerInvariant()}: {Ranked.Count} on In the world, {Findings.Count} on Other issues.";
    }

    /// <summary>A ticked check's line on the Findings tab: the check in words (<see cref="ProbeNames"/>), with the probe's
    /// "?" help after its name when the check is a probe, then its state in plain words; it wraps at the list's width.</summary>
    internal static ListBoxItem CheckItem(CheckStatus c, IReadOnlyDictionary<string, int>? heldNow = null)
    {
        // rows held by a clash on In the world (item 34) are counted there, not here
        int folded = (heldNow ?? HeldNow()).GetValueOrDefault(c.CheckId);
        if (folded > 0 && c.Rows is int all) { folded = Math.Min(folded, all); c = c with { Rows = all - folded }; }
        var (words, actOn) = CheckStateWords(c);
        // a line that needs nothing done says its state in a word or two, the rest in its tooltip (item 27); a line to act on
        // keeps its whole sentence: what went wrong and what to try
        string? more = null;
        if (!actOn)
        {
            if (c.State == "ran") { more = CheckStatusWords.Rows(c); words = CheckStatusWords.Short(c, folded); }
            else if (words.IndexOf(": ", StringComparison.Ordinal) is var cut and > 0) { more = words[(cut + 2)..]; words = words[..cut]; }
        }
        if (folded > 0) more = (more is { Length: > 0 } ? more.TrimEnd('.') + ". " : "") + $"{folded} more are the same clashes as rows on In the world, and are listed there.";
        // a held-back check that ran says so on its line, its reason first in the tooltip (item 33); one that did not run (it
        // cannot be checked yet, does not apply, or is a step done by hand) has nothing not validated to say (B22)
        bool attempted = c.State is not ("unsupported" or "not-applicable" or "manual");
        var rest = ": " + words + (attempted ? ReviewList.NotValidated(c.CheckId) : "");
        if (attempted && PipelineView.HeldNote(c.CheckId) is { } held) more = more is { Length: > 0 } ? held + " " + char.ToUpperInvariant(more[0]) + more[1..] : held;
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (ProbeHelp.Of(c.CheckId) is not null)
        {
            // the "?" ends the line, so the name and its state read as one phrase (correction 15)
            line.Inlines.Add(new System.Windows.Documents.Run(ProbeNames.Of(c.CheckId) + rest));
            var help = ProbeHelpPopup.Button(c.CheckId);
            help.Margin = new Thickness(8, help.Margin.Top, help.Margin.Right, help.Margin.Bottom);
            line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(help) { BaselineAlignment = BaselineAlignment.Center });
        }
        else line.Text = ProbeNames.Of(c.CheckId) + rest;
        return new ListBoxItem { Content = line, Foreground = actOn ? Brushes.Salmon : Brushes.DarkGray,
                                 ToolTip = more is { Length: > 0 } ? char.ToUpperInvariant(more[0]) + more[1..] : null };
    }

    /// <summary>The Records tree shows only the records a conflict involves (on by default); off, it shows every record and
    /// highlights those. Applies only when the tree comes from a check with conflicts.</summary>
    internal static bool OnlyConflictRecords { get; set; } = true;
    static readonly CheckBox ConflictRecordsOnly = new() { Content = "show only records in a conflict", IsChecked = true, Margin = new Thickness(6, 2, 6, 2),
        ToolTip = "on: the tree lists only the references a clash involves, and their cells; off: every record of the scene, with those highlighted",
        Visibility = Visibility.Collapsed };
    static readonly Brush ConflictBack = new SolidColorBrush(Color.FromArgb(0x40, 0xFA, 0x80, 0x72));   // salmon, translucent

    /// <summary>Whether the tree now shows only conflict records: the toggle is on and the tree has conflicts to keep.</summary>
    internal static bool RecordsFiltered => OnlyConflictRecords && RecordsTree.HasConflicts(Tree);

    internal static void SetOnlyConflictRecords(bool on)
    {
        OnlyConflictRecords = on;
        if (ConflictRecordsOnly.IsChecked != on) ConflictRecordsOnly.IsChecked = on;
        FillTree(Tree);
        // back to the scene's cell and selected record once the new items are laid out (before, there is nothing to scroll to)
        if (Window is not null) Window.Dispatcher.BeginInvoke(FollowScene, System.Windows.Threading.DispatcherPriority.Loaded);
        else FollowScene();
    }

    // Find on the Records tab (item 57) and how many references it keeps
    static readonly TextBox RecordsFind = new() { ToolTip = "find a record by form ID, editor ID or plugin" };
    static readonly TextBlock RecordsFindCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Theme.Brush(Theme.Dim) };
    /// <summary>At most this many found references open their cells by themselves; more stay folded under their cells.</summary>
    const int FindOpensUpTo = 300;

    /// <summary>What Find's count line says now, link words included (the state tools and tests read it).</summary>
    internal static string FindCountText => string.Concat(RecordsFindCount.Inlines.Select(i => i switch
        { System.Windows.Documents.Run r => r.Text, System.Windows.Documents.Hyperlink h => string.Concat(h.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)), _ => "" }));

    /// <summary>Press the "more outside conflicts" link beside Find's count, as a click does (tests and the state tools).</summary>
    internal static bool ShowFindOutsideConflicts()
    {
        if (RecordsFindCount.Inlines.OfType<System.Windows.Documents.Hyperlink>().FirstOrDefault() is not { } h) return false;
        h.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent, h));
        return true;
    }

    /// <summary>Type into the Records tab's Find (the state tools' search_records): how many references it keeps.</summary>
    internal static string SearchRecords(string? text, bool pick = false)
    {
        RecordsFind.Text = text ?? "";
        FillTree(Tree);
        var said = RecordsFind.Text.Trim().Length == 0 ? "Records lists every record" : FindCountText;
        if (!pick) return said;
        // the first matching reference picked as a click picks it (its cell's entries made first when the cell is shut)
        foreach (var cell in Records.Items.OfType<TreeViewItem>().SelectMany(Within).ToList())
        {
            if (cell.Tag is not TreeNode { Kind: "cell" } c) continue;
            cell.IsExpanded = true;
            if (cell.Items.OfType<TreeViewItem>().FirstOrDefault(i => i.Tag is TreeNode { Kind: "ref" }) is not { Tag: TreeNode r } hit) continue;
            _following = true;
            try { hit.IsSelected = true; hit.BringIntoView(); } finally { _following = false; }
            PickRecord(r, c);
            return $"{said}; picked {r.Label}";
        }
        throw new InvalidOperationException($"no reference in Records matches '{text}'.");
        static IEnumerable<TreeViewItem> Within(TreeViewItem t) => new[] { t }.Concat(t.Items.OfType<TreeViewItem>().SelectMany(Within));
    }

    /// <summary>A reference picked in Records: the camera goes to it, in the cell a clash row names for it or else its own
    /// cell in the tree (item 57).</summary>
    static void PickRecord(TreeNode n, TreeNode? cellNode)
    {
        CurrentRow = null; PartnerFor = null;
        var treeCell = cellNode is { Kind: "cell", Key.Length: > 0 } ? cellNode.Key : null;
        OpenRef(n.Key, CellOfRef(n.Key) ?? treeCell);
    }

    internal static void FillTree(IReadOnlyList<TreeNode> tree)
    {
        Tree = tree;
        bool hasConflicts = RecordsTree.HasConflicts(tree);
        ConflictRecordsOnly.Visibility = hasConflicts ? Visibility.Visible : Visibility.Collapsed;
        bool filtered = OnlyConflictRecords && hasConflicts;
        Records.Items.Clear();
        var shown = RecordsTree.Filter(filtered ? RecordsTree.OnlyConflicts(tree) : tree, RecordsFind.Text);
        bool finding = RecordsFind.Text.Trim().Length > 0;
        int found = RecordsTree.Walk(shown).Count(n => n.Kind == "ref");
        // matches the conflict tick hides are counted beside, with one click to see them (correction A6)
        int hidden = finding && filtered ? RecordsTree.Walk(RecordsTree.Filter(tree, RecordsFind.Text)).Count(n => n.Kind == "ref") - found : 0;
        RecordsFindCount.Inlines.Clear();
        if (finding)
        {
            var (count, more) = RecordsTree.FindCount(found, hidden);
            RecordsFindCount.Inlines.Add(new System.Windows.Documents.Run(count));
            if (more is not null)
            {
                RecordsFindCount.Inlines.Add(new System.Windows.Documents.Run(" · "));
                var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(more)) { Foreground = Theme.Brush(Theme.Accent), ToolTip = "show every record, not only those in a conflict" };
                link.Click += (_, _) => SetOnlyConflictRecords(false);
                RecordsFindCount.Inlines.Add(link);
            }
        }
        bool open = finding && found <= FindOpensUpTo;
        foreach (var n in shown) Records.Items.Add(Item(n, !filtered, open));
        static TreeViewItem Item(TreeNode n, bool highlight, bool open)
        {
            var t = new TreeViewItem { Header = n.Label + (n.Conflict && n.Kind == "ref" ? "   (conflict)" : ""), Tag = n, IsExpanded = n.Kind == "worldspace" || open && n.Kind is "cell" or "group" };
            if (n.Conflict) { t.Foreground = Brushes.Salmon; if (n.Kind == "ref") t.FontWeight = FontWeights.Bold; }
            // every record listed: a conflict reference stands out by its background too (a header, so its children keep their own)
            if (highlight && n.Conflict && n.Kind == "ref") t.Header = new TextBlock { Text = (string)t.Header, Background = ConflictBack, Padding = new Thickness(2, 0, 2, 0) };
            if (!n.Loaded) t.FontStyle = FontStyles.Italic;
            // A cell's references are made when the cell is first expanded: a city scene draws thousands.
            if (n.Kind == "cell" && n.Children.Count > 0)
            {
                bool filled = false;
                void Fill() { if (filled) return; filled = true; t.Items.Clear(); foreach (var c in n.Children) t.Items.Add(Item(c, highlight, open)); }
                if (t.IsExpanded) Fill();
                else { t.Items.Add(new TreeViewItem { Header = $"{n.Children.Count} reference(s)" }); t.Expanded += (_, _) => Fill(); }
            }
            else foreach (var c in n.Children) t.Items.Add(Item(c, highlight, open));
            return t;
        }
    }

    /// <summary>Explore follows the scene shown: Records opens at the scene's cell (and its selected object), and World,
    /// when it is the tab in front, opens the scene's load order at that cell.</summary>
    static bool _following;   // the tree is being opened to the scene: its selection lands on nothing
    internal static void FollowScene()
    {
        if (Current is not { } h || h.SceneCell is not { } cell) return;
        _following = true;
        try { FollowRecords(cell, h.Session.Selected?.ToString()); } finally { _following = false; }
        if (Views.TryGetValue("World", out var w) && w.Inner is { Parent: TabControl inner } && inner.SelectedItem == w.Inner && SceneDirector.Order is { } order)
            WorldView.Follow(order, cell);
    }

    static void FollowRecords(string cell, string? selected)
    {
        foreach (var top in Records.Items.OfType<TreeViewItem>())
            foreach (var c in top.Items.OfType<TreeViewItem>())
            {
                if (c.Tag is not TreeNode { Kind: "cell" } n || !string.Equals(n.Key, cell, StringComparison.OrdinalIgnoreCase)) continue;
                top.IsExpanded = true; c.IsExpanded = true;
                var target = selected is null ? null : c.Items.OfType<TreeViewItem>().FirstOrDefault(r => r.Tag is TreeNode { Kind: "ref" } rn && string.Equals(rn.Key, selected, StringComparison.OrdinalIgnoreCase));
                (target ?? c).IsSelected = true;
                if (target is null) c.BringIntoView(); else ScrollTo(c, target);
            }
    }

    /// <summary>Scroll the tree to <paramref name="target"/> under <paramref name="parent"/>. The tree virtualizes: a row it
    /// has not laid out has no place to scroll to, so the parent's panel is asked to lay out that index first.</summary>
    static void ScrollTo(TreeViewItem parent, TreeViewItem target)
    {
        parent.BringIntoView();
        Records.UpdateLayout();
        if (FindPanel(parent) is { } panel) panel.BringIndexIntoViewPublic(parent.Items.IndexOf(target));
        target.BringIntoView();
        VirtualizingStackPanel? FindPanel(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var child = VisualTreeHelper.GetChild(d, i);
                if (child is VirtualizingStackPanel p && ItemsControl.GetItemsOwner(p) == parent) return p;
                if (FindPanel(child) is { } found) return found;
            }
            return null;
        }
    }

    internal static string? CellOfRef(string refKey) =>
        Ranked.Select(r => r.Row).FirstOrDefault(r => string.Equals(r.RefKey, refKey, StringComparison.OrdinalIgnoreCase))?.Cell;

    /// <summary>A click on a Conflicts row: land on the row's reference (its Necessary record, the one a fix touches).</summary>
    internal static void OpenRow(RankedRow r) => OpenRowAt(r, r.Row.Occlusion);

    static void OpenRowAt(RankedRow r, HarnessShared.OcclusionWitness? camera)
    {
        var ticket = SceneDirector.BeginOpen();
        WorkbenchHost.Say($"open conflict {r.Rank}: {r.Row.Identity}"); CurrentRow = r; PartnerFor = null;
        Current?.RowOpened();                    // item 44: the key's eyes last until another row is opened
        if (r.Row.SwitchFinding is { Switch.Appears: true } arrival)
        {
            if (BundleOrder is not { } load || r.Row.Cell is not { } cell || SwitchWords.DrawState(arrival) is not { Length: > 0 } state)
            {
                ticket.Drop();
                SetBanner("This result lacks the load order, cell or switches needed to draw the change.");
                return;
            }
            ticket.Row = r.Row.Identity;
            PartnerFor = PairOf(r.Row.RefKey, r.Row.OtherKey);
            try
            {
                SceneDirector.Request(new SceneRequest(load with { DrawState = state }, cell, r.Row.RefKey,
                    $"to show the objects after switching {state}", ReadOnly: false), ticket: ticket);
            }
            catch (InvalidOperationException ex) { ticket.Drop(); if (ticket.IsCurrent) SetBanner(ex.Message); }
            return;
        }
        if (camera is { } witness)
        {
            if (BundleOrder is not { } order)
            { SetBanner("This check's load order is not available.", "reopen the check's results with their MO2 instance and game folders"); return; }
            try
            {
                SceneDirector.Request(OcclusionRows.Request(witness, order,
                    () => { CurrentRow = r; SetBanner("Saved observer camera.", "SkyWright's own drawing of the view from the camera the search saved; whether the game hides this object here is not confirmed in the game"); }), ticket: ticket);
            }
            catch (InvalidOperationException ex) { ticket.Drop(); if (ticket.IsCurrent) { SetBanner(ex.Message); LastLanding = "refused: " + ex.Message; } }
            return;
        }
        if (r.Row.Light is not null)
        {
            // a lighting row: land on the light (or fixture) in its cell, and mark where a gone fixture stood (LightRows.Target)
            var t = LightRows.Target(r.Row);
            if (t.WhyNot is { } why) { SetBanner(why); LastLanding = "refused: " + why; return; }
            ticket.Point = t.FixtureAt is { } fa ? (fa, $"the magenta diamond marks where {r.Row.Light.FixtureEdid ?? r.Row.OtherKey ?? "the fixture"} stood in its own setup") : null;
            // a light has no model, so the scene never draws it and the click planner would refuse it; when the scene already shows the
            // row's cell, land here (its stand-in or its record's place) instead
            if (Current is { } h && !h.ReadOnly && !SceneDirector.Waiting && t.Cell is not null && string.Equals(h.SceneCell, t.Cell, StringComparison.OrdinalIgnoreCase)
                && FormKey.TryFactory(t.RefKey!, out var fk))
            { ticket.Row = r.Row.Identity; h.Land(fk, ticket); return; }
            OpenRef(t.RefKey!, t.Cell, ticket: ticket, row: r.Row.Identity);
            return;
        }
        OpenRef(r.Row.RefKey, r.Row.Cell, ticket: ticket, row: r.Row.Identity);
    }

    /// <summary>A second place to mark when the next landing happens (a lighting row's gone fixture), and what it marks.</summary>
    internal static (System.Numerics.Vector3 At, string What)? PendingPoint { get => SceneDirector.CurrentTicket.Point; set => SceneDirector.CurrentTicket.Point = value; }
    /// <summary>Item 48: a navmesh comparison asked for, and the scene request it was asked with (RU1-1, Codex Q9): it is
    /// drawn only in the scene that answers that very request. <paramref name="Second"/> null or the first: one version.
    /// The action identity is carried from before the lookup, never predicted from a future request.</summary>
    internal sealed record NavAsk(FormKey Nav, string First, string? Second, bool StandIn, SceneRequest? For, OpenTicket? Ticket = null);
    /// <summary>Item 48: the comparison the next scene draws, when a navmesh row asked for another cell.</summary>
    internal static NavAsk? PendingNav { get => SceneDirector.CurrentTicket.Nav; set => SceneDirector.CurrentTicket.Nav = value; }

    /// <summary>RU1-1, Codex Q9: the comparison the scene answering <paramref name="showing"/> draws, or null. A landing ends
    /// any pending comparison: one asked with another request was superseded (another cell was opened before it landed).</summary>
    internal static NavAsk? TakeNav(SceneRequest? showing)
    {
        var owner = showing?.Ticket;
        var pn = owner?.Nav;
        if (owner is null || !owner.IsCurrent || pn is null || !ReferenceEquals(pn.For, showing)) return null;
        owner.Nav = null;
        return pn;
    }

    /// <summary>Item 48, RU1-1: the one way a navmesh comparison starts (a navmesh row, and the state tools' nav_compare): open
    /// the navmesh's cell, then draw each plugin's version over it. The navmesh check records no cell for its rows, so the
    /// cell is the one the first plugin files the navmesh under, read from that plugin's file in the check's load order
    /// (<see cref="NavmeshCellIn"/>). Never drawn into another scene: without the check's load order, or with no cell found,
    /// it is refused in one sentence and nothing is drawn. Returns what it said.</summary>
    internal static async Task<string> OpenNavRow(FormKey nav, string first, string? second, string? cell, bool standIn = false, OpenTicket? ticket = null)
    {
        var mine = ticket ?? SceneDirector.BeginOpen();
        string Refuse(string why) { mine.Drop(); if (mine.IsCurrent) { SetBanner(why); LastLanding = "refused: " + why; } return why; }
        if (BundleOrder is not { } bo)
        {
            if (!SceneDirector.Waiting && cell is not null && Current is { } h0 && string.Equals(h0.SceneCell, cell, StringComparison.OrdinalIgnoreCase))
                return await ShowNav(h0, new NavAsk(nav, first, second, standIn, SceneDirector.Showing, mine));
            // RC1-2: the load order is known only when the results were opened with a profile (Program.OpenBundle: the Start
            // tab's profile, or a check run there), so that is the remedy; the modder has just opened the row itself
            const string Why = "the load order these results were checked on is not known; open the check's profile on the Start tab, then open these results again.";
            return Refuse(cell is null ? $"Navmesh {nav} was not drawn: {Why}" : $"Navmesh {nav} is in cell {cell}, which cannot be opened: {Why}");
        }
        if (cell is null)
        {
            string? failed = null;
            try { cell = await Task.Run(() => NavmeshCellIn(LoadOrderIndexes.PathsOf(bo), nav, first)); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { failed = ex.Message; }
            // RC1-3: another row or cell was asked for while the cell was looked up: that one stands, and its banner stays
            if (!mine.IsCurrent) return $"Navmesh {nav} was not opened: another row or cell was opened while its cell was looked up.";
            if (failed is not null) return Refuse(failed);
            if (cell is null)
                return Refuse($"{first} has no version of navmesh {nav} in this load order, so its cell cannot be found; check that {first} is still enabled.");
        }
        if (!SceneDirector.Waiting && Current is { } h && !h.ReadOnly && SceneDirector.Order?.Key == bo.Key && string.Equals(h.SceneCell, cell, StringComparison.OrdinalIgnoreCase))
            return await ShowNav(h, new NavAsk(nav, first, second, standIn, SceneDirector.Showing, mine));
        var req = new SceneRequest(bo, cell, null, $"to show navmesh {nav}", ReadOnly: false);
        mine.Nav = new NavAsk(nav, first, second, standIn, req, mine);
        string said;
        try { said = SceneDirector.Request(req, ticket: mine); }
        catch (InvalidOperationException ex) { return Refuse($"Navmesh {nav} is in cell {cell}, which was not opened: {ex.Message}"); }
        // the open scene answered the request itself (the cell drawn beside it, or recentred on): draw here, now
        if (ReferenceEquals(SceneDirector.Showing, req) && Current is { } hr && TakeNav(req) is { } here) return await ShowNav(hr, here);
        return said;
    }

    /// <summary>The cell (as a FormKey) that <paramref name="plugin"/>, found among a load order's plugin files, files a
    /// navmesh under; null when the order has no such plugin or the plugin no version of the navmesh.</summary>
    internal static string? NavmeshCellIn(IEnumerable<string> orderPaths, FormKey nav, string plugin)
    {
        if (PluginFileIn(orderPaths, plugin) is not { } file) return null;
        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        return SkyWright.Engine.PlacementExtract.NavmeshCell(mod, nav)?.ToString();
    }

    /// <summary>A plugin's file among a load order's plugin files (winner last), by its file name; null when it is not there.</summary>
    internal static string? PluginFileIn(IEnumerable<string> orderPaths, string plugin) =>
        orderPaths.LastOrDefault(p => string.Equals(Path.GetFileName(p), plugin, StringComparison.OrdinalIgnoreCase));

    /// <summary>Draw a navmesh's versions in the shown scene and say what was drawn. Codex Q9: drawn only while
    /// <paramref name="h"/> is the scene shown and it still answers the request the comparison was asked with, so a late
    /// read never draws over, or re-words the banner of, a cell opened meanwhile; RC1-4: nor of a cell asked for that has
    /// not landed yet ("Loading cell B." stays).</summary>
    internal static async Task<string> ShowNav(WorkbenchHost h, NavAsk ask)
    {
        // RC1c-2: a draw in the scene shown also stops when anything was opened after it (a row landing in this same scene)
        bool Wanted() => ReferenceEquals(Current, h) && ReferenceEquals(SceneDirector.Showing, ask.For) && !SceneDirector.Waiting
                         && (ask.Ticket ?? ask.For?.Ticket)?.IsCurrent != false;
        try { return await h.ShowNavVersionsAsync(ask.Nav, ask.First, ask.Second, ask.StandIn, Wanted); }   // the banner and the landing line are set where they are drawn
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // Codex Q33: a read that fails after another cell was opened says nothing over that cell's banner either
            if (!Wanted()) return WorkbenchHost.NavSuperseded(ask.Nav);
            SetBanner(ex.Message); LastLanding = "refused: " + ex.Message; return ex.Message;
        }
    }
    /// <summary>The route the next landing draws (a blocked-path row's path line, item 29) and the object it was opened
    /// for: every open replaces it, a refused open clears it, and a landing on any other object draws none of it.</summary>
    internal static (string Ref, IReadOnlyList<System.Numerics.Vector3> Points, IReadOnlyList<System.Numerics.Vector3>? Closed)? PendingRoute { get => SceneDirector.CurrentTicket.Route; set => SceneDirector.CurrentTicket.Route = value; }

    /// <summary>Land on a reference: here if this scene draws it, else rebuild the scene for its cell. A blocked-path
    /// row passes its <paramref name="route"/>, which the landing on <paramref name="refKey"/> draws. M5d: a Conflicts row
    /// passes its identity as <paramref name="row"/>, so its landing says the row's re-check outcome not yet shown.</summary>
    internal static void OpenRef(string refKey, string? cell, IReadOnlyList<System.Numerics.Vector3>? route = null, IReadOnlyList<System.Numerics.Vector3>? closed = null, OpenTicket? ticket = null,
                                 string? row = null)
    {
        ticket ??= SceneDirector.BeginOpen();
        ticket.Row = row;
        ticket.Route = route is null ? null : (refKey, route, closed);
        var h = Current;
        // the bundle's load order is known: any of its cells can be asked for, whatever the window shows now
        if (BundleOrder is { } bo)
        {
            bool here = h is not null && !h.ReadOnly && !SceneDirector.Waiting && SceneDirector.Order?.Key == bo.Key;
            var p = ClickThrough.Plan(refKey, cell, here ? h!.SceneCell : null, cell is null ? Array.Empty<string>() : new[] { cell },
                                      here ? h!.Session.Pending.Count : 0, k => here && h!.Session.IsDrawn(k), here ? h!.Session.WriteRunning : null);
            switch (p)
            {
                case ClickPlan.Land l: h!.Land(l.Ref, ticket); break;
                case ClickPlan.Refuse f: ticket.Drop(); SetBanner(f.Sentence); LastLanding = "refused: " + f.Sentence; break;
                case ClickPlan.Switch s:
                    try { SceneDirector.Request(new SceneRequest(bo, s.Cell, s.Ref.ToString(), $"to show {s.Ref}", ReadOnly: false), ticket: ticket); }
                    catch (InvalidOperationException ex) { ticket.Drop(); if (ticket.IsCurrent) { SetBanner(ex.Message); LastLanding = "refused: " + ex.Message; } }
                    break;
            }
            return;
        }
        if (h is null) { ticket.Drop(); return; }
        if (SceneDirector.Order is not null)
        { ticket.Drop(); SetBanner("Restart SkyWright with this check's results to open its rows.", "this window has moved to another load order, and the results do not name their own in full"); return; }
        var plan = ClickThrough.Plan(refKey, cell, h.SceneCell, WorklistCells, h.Session.Pending.Count, k => h.Session.IsDrawn(k), h.Session.WriteRunning);
        switch (plan)
        {
            case ClickPlan.Land l: h.Land(l.Ref, ticket); break;
            case ClickPlan.Refuse f: ticket.Drop(); SetBanner(f.Sentence); LastLanding = "refused: " + f.Sentence; break;
            case ClickPlan.Switch s:
                ticket.Land = s.Ref.ToString(); SwitchCell = s.Cell; SwitchClock = Stopwatch.StartNew();
                SetBanner($"loading cell {s.Cell} to show {s.Ref}: the scene is being rebuilt.");
                h.RequestCell(s.CellIndex);
                break;
        }
    }

    /// <summary>The structured state a test asserts (WB_DUMP, the script's <c>state</c> step).</summary>
    internal static object State(WorkbenchHost? h) => new
    {
        bundle = Bundle is null ? null : new
        {
            dir = Bundle.Dir, planId = Bundle.PlanId, arm = Bundle.Arm, targets = Bundle.Targets, verify = Bundle.VerifyPath,
            verifySummary = Bundle.VerifySummary, notes = Bundle.Notes, placementHistory = Bundle.PlacementHistory, physicalCoverage = Bundle.Coverage,
            emitsRead = Bundle.EmitsRead.Select(e => new { receipt = e.Receipt, path = e.Path }),
            severityTable = Severity?.Source, severityStatus = Severity?.Status,
        },
        conflicts = ConflictsState(),
        worklistCells = WorklistCells,
        director = SceneDirector.State(),
        scene = h?.SceneState(),
        tree = Tree,
        records = new { onlyConflicts = OnlyConflictRecords, filtered = RecordsFiltered,
                        listed = RecordsTree.Walk(RecordsFiltered ? RecordsTree.OnlyConflicts(Tree) : Tree).Count(n => n.Kind == "ref") },
        lastLanding = LastLanding,
        loading = Loading.State(),
        recheck = h is null ? null : new
        {
            running = h.Rechecking,
            refused = h.RecheckRefusal,
            row = h.LastRecheck?.Row,
            created = h.LastRecheck?.New,
            verdict = h.LastRecheck?.Verdict,
            build = h.LastRecheck?.BuildSentence,
            wallSeconds = h.LastRecheck?.WallSeconds,
        },
    };

    /// <summary>The Conflicts list's part of <see cref="State"/>. W1f (WC-6, RW1e-3): from the same list model the window
    /// draws: what the scan found and what the list draws of it (<see cref="AccountNow"/>), with the line and "?" words the
    /// list shows; the mod's rows drawn, by identity; the box's words and the other plugins' rows it draws; the not-compared
    /// count and its words, box ticked or not.</summary>
    internal static object ConflictsState()
    {
        var account = AccountNow();
        var (others, othersHidden) = OthersNow();
        var unknown = NotCompared();
        var view = ViewNow();
        var drawn = view is { } v ? v.Scenes.SelectMany(s => s.Rows).Select(e => e.Row.Row.Identity).ToList()
                                  : ReviewList.For(new LiveSurface(), Visible, Standings, ShowDecided).Select(e => e.Row.Row.Identity).ToList();
        // W1g (Codex Q23, RW1f-2): the other issues drawn on their own lines under their place (a fold opened or not), by check
        // and identity, as the list draws them (ReviewList.Items)
        var fByRank = Findings.GroupBy(f => f.Rank).ToDictionary(g => g.Key, g => g.First());
        var drawnFindings = (view?.Scenes ?? Array.Empty<SceneView>())
            .SelectMany(s => s.Scene.FindingRanks.Take(ExpandedScenes.Contains(s.Scene.Number) ? s.Scene.FindingRanks.Count : Math.Min(s.Scene.FindingRanks.Count, ReviewList.FindingsFoldAt)))
            .Where(fByRank.ContainsKey).Select(r => new { check = fByRank[r].Row.CheckId, identity = fByRank[r].Row.Identity }).ToList();
        return new
        {
            showAll = ShowAll, showDecided = ShowDecided, showFindingsOnly = ShowFindingsOnly,
            total = Ranked.Count, subject = Ranked.Count(r => r.InvolvesTarget), listed = Visible.Count,
            found = account?.Found, listedHere = account?.Listed, account,
            listedLine = account is null ? null : ListedLine(account), listedWhy = account is null || ListedLine(account) is null ? null : ListedWhy(account),
            // W1g (RW1f-2, WC-6): the Start tab's finished line, its "?" and N in total and per check, as the page draws them
            start = Launcher.FinishedNow(),
            drawn, drawnFindings, access = Bundle?.Access is { } av ? AccessLinesNow(av) : null,
            // RW1-4: the box's words and the other plugins' clashes it lists last (none while it is off)
            box = AllRowsLine(ShowAll && Bundle is not null, others.Count, othersHidden),
            others = others.Select(e => new { rank = e.Row.Rank, identity = e.Row.Row.Identity, check = e.Row.Row.CheckId, a = e.Row.Row.A, b = e.Row.Row.B, cell = e.Row.Row.Cell }).ToList(),
            notCompared = NotComparedCount(unknown), notComparedWhy = unknown.Count == 0 ? null : NotComparedWhy(unknown),
            rows = Visible.Select(r => new
            {
                rank = r.Rank, identity = r.Row.Identity, check = r.Row.CheckId, kind = r.Row.Kind, a = r.Row.A, b = r.Row.B,
                refKey = r.Row.RefKey, other = r.Row.OtherKey, cell = r.Row.Cell, refBase = r.Row.RefBaseEditorId, refType = r.Row.RefBaseType,
                otherType = r.Row.OtherBaseType,
                keys = new { involvesTarget = r.InvolvesTarget, physical = r.PhysicalGrade, physicalLabel = r.PhysicalLabel,
                             evidenceGrade = r.EvidenceGrade, evidenceLabel = r.EvidenceLabel, newGrade = r.NewGrade, newLabel = r.NewLabel,
                             severity = r.Severity, severityLabel = r.SeverityLabel },
            }),
        };
    }

    internal static string Dump(WorkbenchHost? h, string path)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(State(h), new JsonSerializerOptions { WriteIndented = true }));
        WorkbenchHost.Say($"state dumped to {path}");
        return path;
    }
}
