using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// npcaccessprobe --end-states: where every NPC use of an evaluation's rooms ends, and why. It judges room by room and lets each
// room go, so what it holds does not grow with the rooms; each finished room is on disk at once, and a run given the same output
// folder goes on with the rooms still missing. A room the check cannot finish is written with what the check said, and the rest
// go on. A test calibration may be named: its answers are then no finding about the load order.
public static class AccessEndStatesRun
{
    public sealed record Input(string ArmOrders, string Instance, string Profile, string Game, string Output, string Calibration, string MarkerTable,
                               IReadOnlySet<string>? Cells, string? Readings, TimeSpan? Budget);

    const string RoomsHead = "room\tplace\tuses\tseconds\tof those, explaining\tstopped";
    const string UsesHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tNPCs it speaks for\tstate\tstep\treason\tsentence\tearlier setup\topen in";
    const string ActorsHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tNPC\tits name\tbody\trace height\town height\tplaced scale\ttied to the use by\twhy not read\thead room for this NPC alone";
    const string WalksHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tstate\tsetup\twalk ended by\tstarts\tstarts on walking ground\tgap\tsolids at the edge (plugin, underside, top)\tthe named NPC starts in\tdoors on its way (left open: not examined)";
    const string StartsHead = "room\tplace\tuse\tstart\tstart reference\tat\tobject\tits plugin\tform\tmodel\twhere\toverlap\tbody radius\tunderside\ttop\tsize x\tsize y\tsize z\tclear with the measured head room";

    const string PlacesHead = "room\tplace\tstart\tkey\tx\ty\tz\tthe check found walking ground\tit looked this far up and down\tnearest triangle straight up or down\tnearest edge in that height range\tnearest edge at any height\tits height over the start\tnavmesh from\tnavmesh to";

    /// <summary>Every use by a named NPC in the rooms in question: where the NPC is placed, and the first room its walk could go through that
    /// has more than one door into the same next room, by the records alone (a door is counted whether or not a walk gets to it).</summary>
    static IEnumerable<string> NamedWays(AccessReadArmView view, IEnumerable<string> rooms)
    {
        yield return "room\tplace\taction\ttarget\tactor\tplaced in\tin the same room\trooms its walk could get into\ta room with two doors into one\tinto";
        var into = view.Cells.SelectMany(c => view.Arrivals(c).Where(a => a.FromCell is not null).Select(a => (From: a.FromCell!, To: c))).ToLookup(x => x.From, x => x.To);
        foreach (var cell in rooms.Order(StringComparer.Ordinal))
            foreach (var u in view.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && !AccessActors.IsToken(u.Use.ActorOrClass)))
            {
                string? home = FormKey.TryFactory(u.Use.ActorOrClass, out var actor) ? view.CellOf(actor) : null;
                var seen = new List<string>(); (string From, string To)? twice = null;
                if (home is not null) seen.Add(home);
                for (int from = 0, depth = 0; depth < AccessLimits.Default.DoorFollowDepth && from < seen.Count; depth++)
                {
                    int to = seen.Count;
                    for (; from < to; from++)
                        foreach (var g in into[seen[from]].GroupBy(x => x))
                        {
                            if (g.Count() > 1) twice ??= (seen[from], g.Key);
                            if (!seen.Contains(g.Key)) seen.Add(g.Key);
                        }
                }
                yield return $"{cell}\t{T(view.Place(cell))}\t{u.Use.Action}\t{u.Use.Target}\t{u.Use.ActorOrClass}\t{(home is null ? "outdoors or unknown" : T(view.Place(home)))}\t{(home == cell ? "yes" : "no")}\t{seen.Count}\t{(twice is { } w ? T(view.Place(w.From)) : "-")}\t{(twice is { } v ? T(view.Place(v.To)) : "-")}";
            }
    }

    /// <summary>The reason a use's row gives when the check stopped in its room, with the check's own message as its sentence.</summary>
    const string RoomStopped = "RoomStopped";

    internal static string N(float? v) => v is { } f ? f.ToString("0.#", CultureInfo.InvariantCulture) : "-";
    /// <summary>A cell of a table: no tab and no line break in it.</summary>
    internal static string T(string? s) => s is null ? "-" : Regex.Replace(s, @"\s+", " ");

    public static (AccessRealScenes Source, AccessReadArmView View, AccessArmBuild Combined, AccessArmOrders Orders, AccessPluginReads Shared) Open(Input input, Action<string> log)
    {
        var orders = AccessArmOrders.Read(Path.GetFullPath(input.ArmOrders));
        var (table, _) = PrimitiveSolidity.ReadFile(input.MarkerTable);
        var lay = AccessArmOpen.Layout.Of(input.Instance, input.Game);
        var shared = new AccessPluginReads(input.Readings is { } st ? new AccessExtractStore(Path.Combine(st, "plugins")) : null);
        // every room's walking ground is left until the room is asked for, as in the evaluation's own check
        var opener = new AccessMo2ArmOpener(input.Profile, input.Game, lay, Path.Combine(input.Output, "synthesised-arms"), log,
                                            new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase), ExteriorWhole: true), shared);
        var source = AccessRealScenes.ForEvaluation(orders, opener, table, input.Cells);
        var comb = source.Build(AccessArms.Combined, []);
        if (comb.View is not AccessReadArmView view)
            throw new InvalidDataException($"The combined setup could not be read ({comb.Failure}); check that every plugin of its candidate file opens.");
        return (source, view, comb, orders, shared);
    }

    public static string Run(Input input, Action<string> log)
    {
        var clock = Stopwatch.StartNew();
        var calibration = AccessCalibration.ReadFile(input.Calibration, allowTest: true);
        var (table, tableSha) = PrimitiveSolidity.ReadFile(input.MarkerTable);
        string rooms = Path.Combine(input.Output, "rooms.tsv"), uses = Path.Combine(input.Output, "uses.tsv"), walks = Path.Combine(input.Output, "walks.tsv"), starts = Path.Combine(input.Output, "starts.tsv"), actors = Path.Combine(input.Output, "actors.tsv"), places = Path.Combine(input.Output, "start-places.tsv");
        // the rooms already in the folder count only when the same check, calibration and load orders made them
        string made = $"check {AccessRunParts.FileDigest(typeof(NpcAccessCheck).Assembly.Location)}\ncalibration {calibration.Sha256} ({calibration.Purpose})\nload orders {AccessRunParts.FileDigest(Path.GetFullPath(input.ArmOrders))}\n";
        string of = Path.Combine(input.Output, "made-by.txt");
        if (File.Exists(of) && File.ReadAllText(of) != made)
            throw new InvalidDataException($"{input.Output} holds rooms judged by another build, calibration or load order; name an empty folder.");
        // every table this run writes room by room, by name: no other file of the folder is read or changed
        var tables = new[] { (rooms, RoomsHead), (uses, UsesHead), (walks, WalksHead), (starts, StartsHead), (places, PlacesHead), (actors, ActorsHead) };
        var done = File.Exists(rooms) ? File.ReadLines(rooms).Skip(1).Select(l => l.Split('\t')[0]).ToHashSet(StringComparer.Ordinal) : [];
        int gone = AccessRoomTables.KeepRooms(tables, done);
        File.WriteAllText(of, made);
        foreach (var (f, head) in tables)
            if (!File.Exists(f)) File.WriteAllText(f, head + "\n");
        if (gone > 0) log($"   {gone:N0} lines of rooms an earlier run did not finish are dropped; those rooms are judged again");

        var (source, view, comb, _, shared) = Open(input, log);
        using var _1 = source; using var _2 = shared;
        IReadOnlySet<string>? named = null;
        if (input.Cells is not null)
        {
            named = view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal);
            if (named.Count == 0) throw new InvalidDataException($"No interior room of the combined setup is named {string.Join(", ", input.Cells)}; give editor ids or form keys of interior rooms.");
        }
        // named rooms are judged as they are asked for; an evaluation's own are those the check's own screen leaves
        var footprint = AccessFootprint.Of(source, calibration, named is null ? AccessScreenRule.Shape : AccessScreenRule.None, AccessLimits.Default.DoorFollowDepth, named, null, log);
        if (named is not null && named.Except(footprint.Judged).ToList() is { Count: > 0 } outside)
            log($"   {outside.Count} of the named rooms are not in question for the NPC check and are left out: {string.Join(", ", outside.Take(5).Select(view.Place))}");
        File.WriteAllLines(Path.Combine(input.Output, "named-ways.tsv"), NamedWays(view, footprint.Judged));
        double opened = clock.Elapsed.TotalSeconds;
        var states = new Dictionary<string, int>(StringComparer.Ordinal);
        int left = 0, judged = 0, stopped = 0, total = 0;
        foreach (var cell in footprint.Judged.Where(c => !done.Contains(c)).OrderBy(c => c, StringComparer.Ordinal))
        {
            var remaining = input.Budget is { } most ? most - clock.Elapsed : (TimeSpan?)null;
            if (remaining is { } r && r <= TimeSpan.Zero) { left++; continue; }
            source.Judge = new HashSet<string>(StringComparer.Ordinal) { cell };
            var was = clock.Elapsed.TotalSeconds;
            string place = view.Place(cell);
            string? problem = null; NpcUseEndsResult? res = null;
            try
            {
                res = NpcAccessUseEnds.Run(new AccessCheckInput(comb.LoadOrder, calibration, comb.Meshes!, table, tableSha, ActiveSetup.OrdinaryStated("not read by the NPC check"), AccessLimits.Default,
                                                                footprint.Rooms.Readable([cell]).Where(view.Cells.Contains).ToHashSet(StringComparer.Ordinal)) { Arms = source.Selection, Scenes = source },
                                           new NpcAccessOptions { Budget = remaining });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
            // a room the budget cut short, while a use was judged or while its end was worked out, is judged whole by the next run: the
            // uses it got to are written, the room is not marked done
            bool cut = res?.Unfinished == true;
            var ofRoom = view.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).ToList();
            var useLines = new List<string>(); var walkLines = new List<string>(); var startLines = new HashSet<string>(StringComparer.Ordinal);
            string Named(string key) => FormKey.TryFactory(key, out var k) ? T(view.Name(k)) : key;
            foreach (var e in (res?.Ends ?? []).Where(e => e.Use.Outcome.Reason?.Code != NotAssessedCode.RunBudgetReached))
            {
                var u = e.Use; var o = u.Outcome;
                string state = e.State.ToString(), id = $"{cell}\t{T(place)}\t{u.Use.Action}\t{Named(u.Use.Target)}\t{Named(u.Use.ActorOrClass)}", by = T(u.OriginName ?? u.Use.OriginOrPackage);
                useLines.Add($"{id}\t{T(u.OriginName ?? u.Use.OriginOrPackage)}\t{u.SpeaksFor?.ToString() ?? "-"}\t{state}\t{o.Step}\t{o.Reason?.Code.ToString() ?? "-"}\t{T(o.Reason?.Sentence)}\t{u.PreviousState?.Key ?? "-"}\t"
                             + T(string.Join(", ", u.Comparisons.Where(c => c.Verdict == AccessComparisonVerdict.Open).Select(c => c.From).Distinct()) is { Length: > 0 } open ? open : null));
                foreach (var w in e.Walks) walkLines.Add($"{id}\t{by}\t{state}\t{w.Setup}\t{w.Kind}\t{w.Starts}\t{w.StartsWithGround}\t{N(w.Gap)}\t{T(w.Solids.Count == 0 ? null : string.Join("; ", w.Solids.Select(x => $"{x.Object} ({x.Plugin}, {N(x.Underside)}, {N(x.Top)})")))}\t{(w.StartsIn is { } h ? T(view.Place(h)) : "-")}\t"
                                                             + T(w.Legs.Count == 0 ? w.Kind == NpcWalkEndKind.NeverCameIn ? "its room has no door out" : null
                                                                 : string.Join("; ", w.Legs.Select(l => $"{view.Place(l.From)} by {view.Name(l.Door)} to {(l.To is { } to ? view.Place(to) : "outdoors")}: {l.End}{(l.Unexamined ? ", left open" : "")}"))));
                if (e.Unexplained is { } missing) walkLines.Add($"{id}\t{by}\t{state}\t-\tNotWorkedOut\t-\t-\t-\t-\t-\t{T(missing)}");
                foreach (var s in e.AtStarts)
                    startLines.Add($"{cell}\t{T(place)}\t{u.Use.Action} {Named(u.Use.Target)} by {Named(u.Use.ActorOrClass)}\t{s.StartKind}\t{T(view.Name(s.Start))}\t{N(s.At.X)} {N(s.At.Y)} {N(s.At.Z)}\t{T(s.Name)}\t{s.Plugin}\t{s.BaseType ?? "-"}\t{T(s.Model)}\t"
                                   + $"{(s.AtStart ? "at the start" : "between the start and the walking ground under it")}\t{N(s.Overlap)}\t{N(s.BodyRadius)}\t{N(s.Underside)}\t{N(s.Top)}\t{N(s.Size.X)}\t{N(s.Size.Y)}\t{N(s.Size.Z)}\t{(s.ClearWithMeasuredHeadRoom is { } clear ? clear ? "yes" : "no" : "-")}");
                string key = o.Reason is { } why ? $"{state}: {why.Code}" : state;
                states[key] = states.GetValueOrDefault(key) + 1; total++;
            }
            // every NPC a judged use speaks for, each with what the head-room row says for it alone: the use's own reason names only the first it does not speak for
            var actorLines = new List<string>();
            var asked = ofRoom.ToLookup(u => u.Use);
            foreach (var e in (res?.Ends ?? []).Where(e => e.Use.Outcome.Reason?.Code != NotAssessedCode.RunBudgetReached))
                foreach (var a in asked[e.Use.Use].SelectMany(c => c.Actors ?? []))
                    actorLines.Add($"{cell}\t{T(place)}\t{e.Use.Use.Action}\t{Named(e.Use.Use.Target)}\t{Named(e.Use.Use.ActorOrClass)}\t{T(e.Use.OriginName ?? e.Use.Use.OriginOrPackage)}\t{a.Actor}\t{T(a.Name)}\t{a.Body}\t{Exact(a.RaceHeight)}\t{Exact(a.OwnHeight)}\t{Exact(a.PlacedScale)}\t{a.Tie}\t{T(a.NotReadWhy)}\t"
                                   + (AccessNpcBody.HeadRoomSpeaksFor(calibration, [a]).Code?.ToString() ?? "this body was measured"));
            static string Exact(float? v) => v?.ToString("R", CultureInfo.InvariantCulture) ?? "-";
            static string P3(Vector3? v) => v is { } p ? $"{N(p.X)} {N(p.Y)} {N(p.Z)}" : "-";
            File.AppendAllLines(places, (res?.Starts ?? []).Select(s => s.Place).Select(s => $"{cell}\t{T(place)}\t{s.Kind}\t{s.Start}\t{N(s.At.X)}\t{N(s.At.Y)}\t{N(s.At.Z)}\t{(s.Found ? "yes" : "no")}\t{N(s.Within)}\t{N(s.Straight)}\t{N(s.Beside)}\t"
                                                                                               + $"{N(s.BesideAnyHeight?.Plan)}\t{N(s.BesideAnyHeight?.Height)}\t{P3(s.Navmesh?.Min)}\t{P3(s.Navmesh?.Max)}"));
            // a room the check stopped in answers none of its uses: each is still a row, open, with what stopped it
            if (problem is not null)
                foreach (var u in ofRoom)
                {
                    useLines.Add($"{cell}\t{T(place)}\t{u.Use.Action}\t{Named(u.Use.Target)}\t{Named(u.Use.ActorOrClass)}\t{T(u.Use.OriginOrPackage)}\t-\t{NpcUseState.NotAssessed}\t-\t{RoomStopped}\t{T(problem)}\t-\t-");
                    string key = $"{NpcUseState.NotAssessed}: {RoomStopped}"; states[key] = states.GetValueOrDefault(key) + 1; total++;
                }
            if (problem is not null) { stopped++; log($"   {place} ({cell}): the check stopped: {problem}"); }
            // the room's own line comes last: a run cut off before it judges the room again, and its lines are dropped first
            File.AppendAllLines(uses, useLines); File.AppendAllLines(walks, walkLines); File.AppendAllLines(starts, startLines); File.AppendAllLines(actors, actorLines);
            if (cut) { left++; source.ForgetRooms(); continue; }
            int listed = res?.Ends.Count ?? ofRoom.Count;
            File.AppendAllLines(rooms, [$"{cell}\t{T(place)}\t{listed}\t{(clock.Elapsed.TotalSeconds - was).ToString("0.0", CultureInfo.InvariantCulture)}\t{(res?.ExplainSeconds ?? 0).ToString("0.0", CultureInfo.InvariantCulture)}\t{T(problem)}"]);
            judged++;
            source.ForgetRooms();
        }
        foreach (var (k, n) in states.OrderByDescending(p => p.Value)) log($"   {n,7:N0}  {k}");
        using var me = Process.GetCurrentProcess();
        return $"{judged:N0} rooms judged now ({stopped} in which the check stopped), {done.Count:N0} before, {left:N0} left at the budget; {total:N0} uses; opened in {opened:0.0} s, whole run {clock.Elapsed.TotalSeconds:0.0} s; "
               + $"peak {me.PeakWorkingSet64 >> 20:N0} MB; calibration {calibration.Purpose}; {uses}";
    }
}

/// <summary>npcaccessprobe --one-way-links: the navmesh links with no return link in the rooms an evaluation puts in question, in the
/// combined setup and in the setup without the evaluated mods, by the plugin whose navmesh holds them, and how many of them a
/// use of the room could need, with every start and place that found no walking ground and why. It reads navmeshes and placements and
/// walks no NPC.</summary>
public static class AccessOneWayLinksRun
{
    public static string Run(AccessEndStatesRun.Input input, Action<string> log)
    {
        var clock = Stopwatch.StartNew();
        var calibration = AccessCalibration.ReadFile(input.Calibration, allowTest: true);
        var (source, view, _, _, shared) = AccessEndStatesRun.Open(input, log);
        using var _1 = source; using var _2 = shared;
        var named = input.Cells is null ? null : view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal);
        var footprint = AccessFootprint.Of(source, calibration, AccessScreenRule.Shape, AccessLimits.Default.DoorFollowDepth, named, null, log);
        var cells = footprint.Rooms.Closure.Cells.Keys.Where(c => named is null || named.Contains(c)).Order(StringComparer.Ordinal).ToList();
        source.Judge = cells.ToHashSet(StringComparer.Ordinal);
        var lines = new List<string> { "setup\troom\tplace\tplugin\tlinks one way\tof those, drops\tof those, between navmeshes\tof those (not drops), on a way from a start to a use\tlinks stored in the room\texamples" };
        var rooms = new List<string> { "setup\troom\tplace\tstarts\tstarts with no walking ground\ttargets\ttargets with a place that found no walking ground\tuses at the targets\ta one-way link divides the room\ttargets that need one from a start\ttargets at most, from the starts listed\ttargets at most, from anywhere\tpairs of start and target not asked\tof those, could need one" };
        var places = new List<string> { "setup\troom\tplace\tkind\treference\tx\ty\tz\ttriangle\tdistance to its edge\twhy none" };
        var needs = new List<string> { "setup\troom\tplace\tstart\ttarget\tlink taken\tat every place in reach" };
        var sums = new List<string>();
        foreach (var arm in new[] { AccessArms.Combined, AccessArms.WithoutSelection })
        {
            if (source.Build(arm, []).View is not AccessReadArmView v) throw new InvalidDataException($"The setup {arm} could not be read, so its navmesh links cannot be counted; check that every plugin of its candidate file opens.");
            int all = 0, level = 0, way = 0, between = 0, stored = 0, roomsWith = 0, dividing = 0, targets = 0, starts = 0, lostStarts = 0, lostTargets = 0, need = 0, most = 0, anywhere = 0, missed = 0, missedCould = 0;
            foreach (var cell in cells.Where(v.Cells.Contains))
            {
                var room = v.Read.ViewOf(FormKey.Factory(cell), v.Read.Combined);
                if (AccessOneWayLinks.Of(room.Navmeshes, [], []) is var bare && bare.Links.Count == 0) { stored += bare.LinksStored; continue; }
                // every start and every target is asked or listed with why not; a target by its own place and by each entry of a seat
                var from = v.Arrivals(cell).Select(a => (Start: $"door {a.Door}", a.Point)).Concat(room.Refs.Where(r => r.Ref.RecordType == "PlacedNpc").Select(r => (Start: $"NPC {r.Ref.FormKey}", Point: V(r.Ref.Position)))).ToList();
                var scene = v.Scene(cell);
                var seats = scene?.Seats.ToDictionary(s => scene.Refs[s.Ref].Key, s => s.Entries.Select(e => e.Point).ToList()) ?? [];
                var uses = v.Uses(cell).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess).GroupBy(u => u.Use.Target).ToList();
                var at = uses.Select(g => (g.Key, Places: (IReadOnlyList<Vector3>)(room.Of(FormKey.Factory(g.Key))?.Ref.Position is { } p ? [V(p), .. seats.GetValueOrDefault(FormKey.Factory(g.Key)) ?? []] : []))).ToList();
                var one = AccessOneWayLinks.Of(room.Navmeshes, from, at);
                string head = $"{arm}\t{cell}\t{v.Place(cell)}\t";
                var noStart = one.Starts.Where(s => s.Triangle is null).ToList(); var noPlace = one.Places.Where(s => s.Triangle is null).Select(s => s.Name).Distinct().ToList();
                var needed = one.Needs.Select(n => n.Use).Distinct().ToList();
                roomsWith++; if (one.Divides) dividing++;
                stored += one.LinksStored; all += one.Links.Count; level += one.Links.Count(l => !l.Ledge); between += one.Links.Count(l => l.BetweenNavmeshes); way += one.Links.Count(l => l.OnAWay && !l.Ledge);
                starts += one.Starts.Count; lostStarts += noStart.Count; targets += uses.Count; lostTargets += noPlace.Count; need += needed.Count;
                most += one.UsesAtMost.Count; anywhere += one.UsesAtMostFromAnywhere.Count; missed += one.PairsNotAsked; missedCould += one.PairsNotAskedThatCouldNeedOne;
                rooms.Add(head + $"{one.Starts.Count}\t{noStart.Count}\t{uses.Count}\t{noPlace.Count}\t{uses.Sum(g => g.Count())}\t{(one.Divides ? "yes" : "no")}\t{string.Join(" ", needed)}\t{string.Join(" ", one.UsesAtMost)}\t{string.Join(" ", one.UsesAtMostFromAnywhere)}\t{one.PairsNotAsked}\t{one.PairsNotAskedThatCouldNeedOne}");
                foreach (var (kind, list) in new[] { ("start", one.Starts), ("target", one.Places) })
                    places.AddRange(list.Select(s => head + $"{kind}\t{s.Name}\t" + (s.Why == AccessNoGround.NotPlaced ? "-\t-\t-" : $"{AccessEndStatesRun.N(s.At.X)}\t{AccessEndStatesRun.N(s.At.Y)}\t{AccessEndStatesRun.N(s.At.Z)}") + $"\t{(s.Triangle is { } t ? $"{t.Mesh} {t.Index}" : "-")}\t{AccessEndStatesRun.N(s.Distance)}\t{s.Why?.ToString() ?? "-"}"));
                needs.AddRange(one.Needs.Select(n => head + $"{n.Start}\t{n.Use}\t{(n.Backwards ? "against its direction" : "along")}\t{(n.Everywhere ? "yes" : "no, some places only")}"));
                foreach (var g in one.Links.GroupBy(l => l.Plugin))
                    lines.Add(head + $"{g.Key}\t{g.Count()}\t{g.Count(l => l.Ledge)}\t{g.Count(l => l.BetweenNavmeshes)}\t{g.Count(l => l.OnAWay && !l.Ledge)}\t{one.LinksStored}\t"
                              + string.Join("; ", g.Where(l => !l.Ledge).Take(3).Select(l => $"{l.From.Mesh} {l.From.Index} to {l.To.Mesh} {l.To.Index}")));
            }
            sums.Add($"{arm}: {cells.Count(v.Cells.Contains):N0} rooms, {stored:N0} links, {all:N0} with no return in {roomsWith:N0} rooms ({all - level:N0} drops, {level:N0} others; {between:N0} between navmeshes); {way:N0} of the others on a way from a start to a use. "
                     + $"In those rooms: {starts:N0} starts, {lostStarts:N0} with no walking ground; {targets:N0} targets, {lostTargets:N0} with a place that found none; a one-way link divides {dividing:N0} rooms; {need:N0} targets need one from a start listed, "
                     + $"{most:N0} at most from the starts listed, {anywhere:N0} at most from anywhere; {missed:N0} pairs not asked, {missedCould:N0} of them could need one");
            log("   " + sums[^1]);
            v.ForgetRooms();
        }
        foreach (var (name, list) in new[] { ("one-way-links.tsv", lines), ("one-way-rooms.tsv", rooms), ("one-way-places.tsv", places), ("one-way-needs.tsv", needs), ("one-way-links.txt", sums) })
            File.WriteAllLines(Path.Combine(input.Output, name), list);
        return $"{cells.Count:N0} rooms; {clock.Elapsed.TotalSeconds:0.0} s; {Path.Combine(input.Output, "one-way-links.tsv")}";
        static Vector3 V(Vec3 p) => new(p.X, p.Y, p.Z);
    }
}
