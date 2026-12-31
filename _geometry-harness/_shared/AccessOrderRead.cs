using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace HarnessShared;

// THE ACCESS CHECKS' ORDER WALK (plan 2026-12-21 interaction access, sections 2.2 and 2.3; stage S1 items 3 to 5). One pass over
// a load order keeps what the two views of every interior cell need: each plugin's sightings of the cell (references,
// deletions, navmeshes), each plugin's version of every base record the cells name, the lock records, the enable facts, where
// every actor is placed, and which references packages and quest aliases name. From that it answers, per cell:
//
//   - the COMBINED view (every plugin) and a use's BASELINE view (the plugin that last placed the target and its masters,
//     DetectorModel.MasterClosure; every base-game plugin for a base-game target, BaseGamePlugins.IsBaseGame, as StrandScan
//     does), each the last sighting among its plugins (LastSighting's rule; NavViews for the navmeshes), with the navmesh links
//     across records matched again by border geometry (NavEdit.UseVersionSet's matcher; a refusal is the named not-assessed
//     reason NavmeshBorderMismatch);
//   - the POPULATION: every NPC and player use with why it is in and its evidence class, and every candidate left out with why;
//   - the CELL RULE's units (AccessCellRule): walking ground, present solids, base records of what is present;
//   - each use's saved ORIGINS: the plugin whose record wins in both views for the placement, the base and each navmesh.
//
// Only interior cells are walked in full: this version measures interiors (plan 2.2 "Scope"); a target outdoors is listed with
// that reason. A reference moved out of a cell is followed by its last sighting in the combined order only; a baseline that
// would keep a version the combined order moved elsewhere keeps it only when the mover is outside the baseline.
public sealed partial class AccessOrderRead
{
    public IReadOnlyList<string> Names { get; }
    readonly HashSet<int>[] _closure;
    readonly Dictionary<FormKey, List<(int P, CellPlacements Cp)>> _interior = new();
    readonly Dictionary<FormKey, string?> _cellEdid = new();
    readonly NavViews _nav = new();
    readonly Dictionary<FormKey, List<(int P, AccessBaseRecord B)>> _bases = new();
    /// <summary>Records a reference can name as its base that the scene does not read (sound markers, leveled lists, hazards…).</summary>
    readonly HashSet<FormKey> _otherBases = new();
    readonly Dictionary<(int P, FormKey Ref), AccessLockRecord> _locks = new();
    readonly EnableFactsIndex _enable = new();
    /// <summary>ref -> the last plugin whose version says something else of its state than the version before it.</summary>
    readonly Dictionary<FormKey, int> _switchedBy = new();
    /// <summary>ref -> the plugin and cell of its last sighting in the combined order (interior or not).</summary>
    readonly Dictionary<FormKey, (int P, FormKey Cell, bool Interior)> _last = new();
    // the inputs of named uses keep every plugin's version (in order), so a subset of the plugins (a synthesised arm read
    // from this walk) sees its own winners: placed actors (Removed: that plugin deletes it or places it as something else),
    // NPC package lists, package targets, quest aliases, and the last sighting of each load door
    readonly Dictionary<FormKey, List<(int P, FormKey Cell, bool Interior, PlacedRef? R, bool Removed)>> _actors = new();
    readonly Dictionary<FormKey, List<(int P, IReadOnlyList<FormKey> Packages)>> _npcPackages = new();
    readonly Dictionary<FormKey, List<(int P, string? EditorId, IReadOnlyList<FormKey> Targets)>> _packages = new();
    readonly Dictionary<(FormKey Quest, uint Alias), List<(int P, string? Quest, string Name, FormKey? Forced, FormKey? Unique, IReadOnlyList<FormKey> Packages, IReadOnlyList<FormKey> Factions)>> _aliases = new();
    readonly Dictionary<FormKey, List<(int P, FormKey Cell, bool Interior)>> _doorLast = new();
    // what a placed actor's height is read from (plan 13.55 (3)): every plugin's version of each NPC's traits, race heights
    // and levelled NPC lists, so a subset of the plugins reads its own winners
    readonly Dictionary<FormKey, List<(int P, NpcTraits N)>> _npcTraits = new();
    readonly Dictionary<FormKey, List<(int P, string? EditorId, float Male, float Female, bool Deleted, IReadOnlyList<FormKey> Keywords, bool Child, bool Playable)>> _races = new();
    // whom a use by the room's NPCs speaks for (plan 13.70 (3), (4)): each plugin's owner of each placed object (XOWN), the
    // factions by editor id, and the keywords named ActorTypeNPC (a humanoid's race carries one; stateprobe's humanoid rule)
    readonly Dictionary<(int P, FormKey Ref), (FormKey By, int? Rank)> _owners = new();
    readonly Dictionary<FormKey, string?> _factions = new();
    /// <summary>Each plugin's version of a faction and of a quest, whether that version deletes it: what an earlier plugin's version gave counts only in a setup where that version wins.</summary>
    readonly Dictionary<FormKey, List<(int P, bool Deleted)>> _factionVersions = new(), _questVersions = new();
    readonly Dictionary<FormKey, List<(int P, RaceKeyword Meaning)>> _raceKeywords = new();
    /// <summary>Each plugin's version of a placed reference's links; of a record that names placed references; and who names each of them (AccessOrderUsers.cs).</summary>
    readonly Dictionary<FormKey, List<(int P, FormKey? Base, IReadOnlyList<PlacedLink> Links)>> _links = new();
    readonly Dictionary<FormKey, List<(int P, NpcPackageSource From)>> _npcFrom = new();
    readonly Dictionary<FormKey, List<(int P, RaceBody Body)>> _raceBodies = new();
    readonly Dictionary<FormKey, List<(int P, FormKey? Template, IReadOnlyList<PackageDatum> Data)>> _packageData = new();
    readonly Dictionary<FormKey, List<(int P, IReadOnlyList<FormKey> Items)>> _formLists = new();
    readonly Dictionary<FormKey, List<int>> _naming = new();
    readonly Dictionary<FormKey, List<(int P, FormKey By, bool Package)>> _namedBy = new();
    readonly Dictionary<FormKey, List<(int P, string? EditorId, bool Deleted, IReadOnlyList<FormKey?> Entries)>> _leveledNpcs = new();
    internal sealed record NpcTraits(string? EditorId, FormKey Race, FormKey? Template, bool TemplateTraits, bool Female, float Height, bool Deleted,
                                     bool TemplateFactions, IReadOnlyList<(FormKey Faction, sbyte Rank)> Factions);
    static void Note<K, V>(Dictionary<K, List<V>> d, K k, V v) where K : notnull { if (!d.TryGetValue(k, out var l)) d[k] = l = new(1); l.Add(v); }
    static bool Last<V>(List<V>? versions, Func<V, int> plugin, PluginSet? set, out V v)
    {
        v = default!;
        if (versions is null) return false;
        for (int i = versions.Count - 1; i >= 0; i--) if (set is null || set.Has(plugin(versions[i]))) { v = versions[i]; return true; }
        return false;
    }
    /// <summary>Exterior references by their last sighting (null: deleted there), with the worldspace; stage S1b reads them
    /// for the outdoor window of load doors and the door graph.</summary>
    readonly Dictionary<FormKey, (int P, FormKey World, PlacedRef? R)> _ext = new();
    /// <summary>Exterior navmeshes by their last version (null: deleted), with the worldspace and the cell's grid.</summary>
    readonly Dictionary<FormKey, (int P, FormKey World, (int X, int Y)? Grid, NavmeshGeometry? G)> _extNav = new();
    readonly Dictionary<(FormKey World, int X, int Y), string> _extLand = new();
    readonly Dictionary<int, string> _lockLevelNames = new();

    public int InteriorCells => _interior.Count;
    public IEnumerable<FormKey> Cells => _interior.Keys;
    public string? CellEditorId(FormKey cell) => _cellEdid.GetValueOrDefault(cell);
    public IReadOnlySet<int> PluginsOf(FormKey cell) => _interior.TryGetValue(cell, out var l) ? l.Select(x => x.P).ToHashSet() : new HashSet<int>();

    AccessOrderRead(IReadOnlyList<string> names, HashSet<int>[] closure, RoomsScope? scope) { Names = names; _closure = closure; Scope = scope; }

    /// <summary>A reading for named rooms (stage S3 part a, turn 3): the rooms whose walking ground is read during the walk
    /// (form keys or editor ids of interior cells); <paramref name="ExteriorWhole"/> keeps every exterior reference, navmesh and
    /// terrain square as the whole reading does (the census's outdoor windows read them).</summary>
    public sealed record RoomsScope(IReadOnlySet<string> Rooms, bool ExteriorWhole = false);

    /// <summary>The named-rooms reading this walk was made with (null: the whole reading).</summary>
    public RoomsScope? Scope { get; }

    // a named-rooms reading: each interior cell's sightings whose navmeshes are read when the cell is first viewed
    readonly Dictionary<FormKey, List<(int P, PluginExtract E, int Ordinal)>> _navLater = new();
    readonly object _navGate = new();

    /// <summary>Interior cells whose navmeshes have not been read yet (a named-rooms reading reads them when the cell is first
    /// viewed); 0 for the whole reading.</summary>
    public int CellsWithNavmeshesNotRead { get { lock (_navGate) return _navLater.Count; } }

    /// <summary>Walk <paramref name="mods"/> (in load order; <paramref name="names"/> their file names). Masters are each
    /// plugin's declared masters as found in the order.</summary>
    public static AccessOrderRead Walk(IReadOnlyList<ISkyrimModGetter> mods, IReadOnlyList<string> names) => Walk(mods, names, (RoomsScope?)null);

    /// <summary>Walk <paramref name="mods"/> whole with some plugins' versions of some records left out (<paramref name="skip"/>:
    /// the plugin's place in <paramref name="names"/> and the record's form key): the order as it reads with those changes undone
    /// (plan 2.8, 10R.7; <see cref="PluginExtract.Without"/>).</summary>
    public static AccessOrderRead Walk(IReadOnlyList<ISkyrimModGetter> mods, IReadOnlyList<string> names, IReadOnlySet<(int P, FormKey Record)>? skip) =>
        Walk(names, null, p => skip is { Count: > 0 } ? Extract(mods[p], names[p], null).Without(k => skip.Contains((p, k))) : Extract(mods[p], names[p], null));

    /// <summary>Walk <paramref name="mods"/> for <paramref name="scope"/>'s rooms (null: the whole reading). A named-rooms
    /// reading keeps what the whole reading keeps of base records, NPCs, packages, quests, every reference's last sighting and
    /// enable facts, placed actors, load doors, locks and every interior cell's references; of the outdoors it keeps load doors
    /// and placed actors only (and every later sighting of one), unless the scope keeps the outdoors whole; and it reads a
    /// room's navmeshes during the walk only for the named rooms, any other room's when the room is first viewed. The mods stay
    /// open while the walk is read.</summary>
    public static AccessOrderRead Walk(IReadOnlyList<ISkyrimModGetter> mods, IReadOnlyList<string> names, RoomsScope? scope) =>
        Walk(names, scope, p => Extract(mods[p], names[p], scope));

    /// <summary>Walk an order from each plugin's extraction (<paramref name="extractOf"/>, by place in the order): every
    /// plugin's extraction is replayed in this order, with this order's masters, through the same accumulation as a walk that
    /// reads each plugin itself, so two orders that share a plugin file may share its extraction (plan 13.70 (1)).</summary>
    public static AccessOrderRead Walk(IReadOnlyList<string> names, RoomsScope? scope, Func<int, PluginExtract> extractOf)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = new List<PluginExtract>(names.Count);
        for (int p = 0; p < names.Count; p++)
        {
            var e = extractOf(p);
            if (!string.Equals(e.Name, names[p], StringComparison.OrdinalIgnoreCase) || !Equals(e.Scope, scope))
                throw new ArgumentException($"The extraction given for {names[p]} is of {e.Name} read for another reading; read the plugin for this order.", nameof(extractOf));
            ex.Add(e);
        }
        double extract = sw.Elapsed.TotalSeconds; sw.Restart();
        var index = names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.OrdinalIgnoreCase);
        var direct = ex.Select((e, p) => (IReadOnlySet<int>)e.Masters
            .Select(m => index.TryGetValue(m, out var i) ? i : -1).Where(i => i >= 0 && i < p).ToHashSet()).ToList();
        var w = new AccessOrderRead(names, DetectorModel.MasterClosure(direct), scope);
        for (int p = 0; p < ex.Count; p++) w.Replay(p, ex[p]);
        if (scope is not null)
            foreach (var cell in w._navLater.Keys.ToList())
                if (scope.Rooms.Contains(cell.ToString()) || w.CellEditorId(cell) is { } e && scope.Rooms.Contains(e)) w.ReadNavmeshes(cell);
        w.ExtractSeconds = extract; w.ReplaySeconds = sw.Elapsed.TotalSeconds;
        return w;
    }

    /// <summary>Seconds this walk spent waiting for the plugins' extractions (reading them, or 0 for one shared and already
    /// read) and replaying them in its order.</summary>
    public double ExtractSeconds { get; private set; }
    public double ReplaySeconds { get; private set; }

    /// <summary>Everything a walk reads from one plugin (plan 13.70 (1)), in the order it reads it, independent of where the
    /// plugin stands in an order: its masters by name, each base record and every other record a reference may name, the NPC,
    /// race, faction, keyword, levelled NPC, package and quest records the populations and heights read, each cell's sighting
    /// (with the cell kept when its navmeshes are read later), the terrain of each exterior square, and each placed object's
    /// lock and owner. The plugin stays open while a walk that keeps a cell for later is read.</summary>
    public sealed class PluginExtract
    {
        public required string Name { get; init; }
        public required RoomsScope? Scope { get; init; }
        public required IReadOnlyList<string> Masters { get; init; }
        internal readonly List<AccessBaseRecord> Bases = new();
        internal readonly List<FormKey> OtherBases = new();
        internal readonly List<object> Records = new();
        /// <summary>Each cell's sighting, with the place of its cell record in the plugin (PlacementExtract.CellRecords' order)
        /// when its navmeshes are read later (-1: read now, or never).</summary>
        internal readonly List<(CellPlacements Cp, int Later)> Cells = new();
        /// <summary>The cell records kept for their navmeshes, by place, while the plugin this was read from is open (null: an
        /// extraction loaded from a saved file, which reopens the plugin through <see cref="Reopen"/>).</summary>
        internal Dictionary<int, ICellGetter>? LaterCells;
        /// <summary>For a loaded extraction: the plugin's cell record at a place, from the plugin file the extraction was saved for.</summary>
        internal Func<int, ICellGetter>? Reopen;
        internal ICellGetter LaterCell(int ordinal) =>
            LaterCells is { } kept && kept.TryGetValue(ordinal, out var c) ? c
            : Reopen?.Invoke(ordinal) ?? throw new InvalidOperationException($"The extraction of {Name} keeps no cell record at place {ordinal}.");
        internal bool WholeExterior;
        internal readonly List<((FormKey World, int X, int Y) Square, string Token)> Terrain = new();
        internal readonly List<(FormKey Ref, AccessLockRecord Lock, string LevelName)> Locks = new();
        internal readonly List<(FormKey Ref, FormKey Owner, int? Rank)> Owners = new();
        Func<FormKey, bool>? _without;

        /// <summary>This extraction without the plugin's versions of the records <paramref name="skip"/> names: as if the plugin
        /// did not hold them, so a record's winner is the version before it, and a record only this plugin holds is gone.</summary>
        public PluginExtract Without(Func<FormKey, bool> skip)
        {
            var was = _without;
            var e = new PluginExtract { Name = Name, Scope = Scope, Masters = Masters, WholeExterior = WholeExterior, LaterCells = LaterCells, Reopen = Reopen,
                                        _without = was is null ? skip : k => was(k) || skip(k) };
            e.Bases.AddRange(Bases.Where(b => !skip(b.Key)));
            e.OtherBases.AddRange(OtherBases.Where(k => !skip(k)));
            e.Records.AddRange(Records.Where(r => !skip(KeyOf(r))));
            e.Cells.AddRange(Cells.Select(c => (Without(c.Cp, skip), c.Later)));
            e.Terrain.AddRange(Terrain);
            e.Locks.AddRange(Locks.Where(l => !skip(l.Ref)));
            e.Owners.AddRange(Owners.Where(o => !skip(o.Ref)));
            return e;
        }

        /// <summary>The plugin's versions of <paramref name="records"/> among its placed references, navmeshes and base records
        /// (navmeshes read later left out), without those <paramref name="skip"/> names: what decides these records in an order.</summary>
        internal PluginExtract Only(IReadOnlySet<FormKey> records, Func<FormKey, bool> skip)
        {
            bool Not(FormKey k) => !records.Contains(k) || skip(k);
            var e = new PluginExtract { Name = Name, Scope = Scope, Masters = Masters, WholeExterior = WholeExterior };
            e.Bases.AddRange(Bases.Where(b => !Not(b.Key)));
            foreach (var (cp, _) in Cells)
                if (cp.Refs.Any(r => !Not(r.FormKey)) || cp.Navmeshes.Any(n => !Not(n.FormKey))
                    || cp.DeletedRefs is { } dr && dr.Any(d => !Not(d.FormKey)) || cp.DeletedNavmeshes is { } dn && dn.Any(d => !Not(d.FormKey)))
                    e.Cells.Add((Without(cp, Not), -1));
            return e;
        }

        /// <summary>The cell at a place read for its navmeshes, as this extraction holds it.</summary>
        internal CellPlacements LaterPlacements(int ordinal)
        {
            var cp = PlacementExtract.FromCell(LaterCell(ordinal), FormKey.Null);
            return _without is { } skip ? Without(cp, skip) : cp;
        }

        internal static CellPlacements Without(CellPlacements cp, Func<FormKey, bool> skip) => cp with
        {
            Refs = cp.Refs.Where(r => !skip(r.FormKey)).ToList(), Navmeshes = cp.Navmeshes.Where(n => !skip(n.FormKey)).ToList(),
            DeletedRefs = cp.DeletedRefs?.Where(d => !skip(d.FormKey)).ToList(), DeletedNavmeshes = cp.DeletedNavmeshes?.Where(d => !skip(d.FormKey)).ToList(),
        };

        static FormKey KeyOf(object record) => record switch
        {
            NpcRecord n => n.Key, RaceRecord r => r.Key, FactionRecord f => f.Key, NpcKeywordRecord k => k.Key, LeveledNpcRecord l => l.Key,
            PackageRecord p => p.Key, AliasRecord a => a.Quest, QuestRecord q => q.Key, NamingRecord n => n.Key, FormListRecord l => l.Key,
            _ => throw new ArgumentOutOfRangeException(nameof(record), record.GetType().Name, "a kind of record the reading does not keep"),
        };
    }

    internal sealed record NpcRecord(FormKey Key, IReadOnlyList<FormKey> Packages, NpcTraits Traits, NpcPackageSource From);
    /// <summary>Whether an NPC record takes its packages, and its default package list, from its template (two flags), and the default package list it names itself.</summary>
    internal sealed record NpcPackageSource(bool PackagesFromTemplate, bool ListFromTemplate, FormKey? List);
    /// <summary>One value of a package's data at the index it is written at: a target that is one reference, or the actor's linked reference and of which keyword (null: the link without one), or neither.</summary>
    internal sealed record PackageDatum(sbyte Index, bool Linked, FormKey? Keyword, FormKey? Reference = null);
    internal sealed record FormListRecord(FormKey Key, IReadOnlyList<FormKey> Items);
    internal sealed record RaceRecord(FormKey Key, string? EditorId, float Male, float Female, bool Deleted, IReadOnlyList<FormKey> Keywords, bool Child, bool Playable, RaceBody Body);
    /// <summary>The files the body of one sex of a race moves by, as paths in lower case (null: the record names none).</summary>
    internal sealed record SexBody(string? Graph, string? Skeleton);
    internal sealed record RaceBody(SexBody Male, SexBody Female);
    /// <summary>One plugin's version of a levelled list of NPCs: whether that version deletes it, and what its entries name, each once (null: an entry that names nothing). No entry at all is a list known to be empty.</summary>
    internal sealed record LeveledNpcRecord(FormKey Key, string? EditorId, bool Deleted, IReadOnlyList<FormKey?> Entries);
    internal sealed record PackageRecord(FormKey Key, string? EditorId, IReadOnlyList<FormKey> Targets, FormKey? Template, IReadOnlyList<PackageDatum> Data);
    internal sealed record AliasRecord(FormKey Quest, uint Id, string? QuestEditorId, string Name, FormKey? Forced, FormKey? Unique, IReadOnlyList<FormKey> Packages, IReadOnlyList<FormKey> Factions);
    internal sealed record FactionRecord(FormKey Key, string? EditorId, bool Deleted);
    internal sealed record QuestRecord(FormKey Key, bool Deleted);
    /// <summary>What a keyword on a race says its actors are.</summary>
    internal enum RaceKeyword { Other, Person, Animal }

    /// <summary>The keywords by which the game's own races are told apart. A keyword record holds nothing but its editor id, so what it means can be read from nothing else: these four names are the one place where this reader goes by
    /// a name. Persons carry ActorTypeNPC. ActorTypeAnimal, ActorTypeCreature and ActorTypeDwarven (the Dwarven machines) are carried by none of the game's playable races; a keyword that says undead or Daedra is left out, since persons
    /// can be either.</summary>
    static RaceKeyword MeaningOf(string? editorId) => editorId?.ToLowerInvariant() switch
    {
        "actortypenpc" => RaceKeyword.Person,
        "actortypeanimal" or "actortypecreature" or "actortypedwarven" => RaceKeyword.Animal,
        _ => RaceKeyword.Other,
    };

    /// <summary>One plugin's version of a keyword. One that means nothing here is kept where an earlier plugin's may have, so that the winning one decides.</summary>
    internal sealed record NpcKeywordRecord(FormKey Key, RaceKeyword Meaning);
    /// <summary>One plugin's version of a record that names placed references, or packages, anywhere in it but in the parts read by themselves (a placed reference's links, an NPC's packages, a quest
    /// alias's). A version that names none is kept where an earlier plugin may have named some, so that the winning one decides.</summary>
    internal sealed record NamingRecord(FormKey Key, bool Package, IReadOnlyList<FormKey> Names);

    /// <summary>Read one plugin for <paramref name="scope"/>'s reading (null: whole).</summary>
    public static PluginExtract Extract(ISkyrimModGetter mod, string name, RoomsScope? scope)
    {
        var e = new PluginExtract { Name = name, Scope = scope, Masters = mod.ModHeader.MasterReferences.Select(r => r.Master.FileName.String).ToList() };
        ExtractRecords(e, mod);
        if (scope is null)
        {
            e.WholeExterior = true;
            foreach (var cp in LastSighting.Cells(mod)) e.Cells.Add((cp, -1));
            ExtractTerrain(e, mod);
            // lock records (XLOC) and owners (XOWN) are not part of PlacementExtract's reference: read them off every placed
            // object here, interior and exterior (the exterior side of a load door carries the lock that keeps the player out)
            foreach (var r in mod.EnumerateMajorRecords<IPlacedObjectGetter>()) ExtractRefRecord(e, r);
            foreach (var r in mod.EnumerateMajorRecords<IPlacedGetter>()) ExtractNames(e, r);
            return e;
        }
        // a named-rooms reading: the same cells in the same order as LastSighting.Cells (PlacementExtract.CellRecords, which
        // FromMod walks), each read for its references only unless the outdoors is kept whole, an interior cell kept for its
        // navmeshes later; locks and owners read off each cell's placed objects in the same pass
        e.WholeExterior = scope.ExteriorWhole;
        e.LaterCells = new();
        int place = 0;
        foreach (var (cell, world) in PlacementExtract.CellRecords(mod))
        {
            bool interior = cell.Flags.HasFlag(Cell.Flag.IsInteriorCell);
            var cp = PlacementExtract.FromCell(cell, world, referencesOnly: ReferencesOnly(scope, interior));
            if (cp.Interior) e.LaterCells[place] = cell;
            e.Cells.Add((cp, cp.Interior ? place : -1));
            place++;
            foreach (var r in cell.Persistent.Concat(cell.Temporary)) { if (r is IPlacedObjectGetter o) ExtractRefRecord(e, o); ExtractNames(e, r); }
        }
        if (scope.ExteriorWhole) ExtractTerrain(e, mod);
        return e;
    }

    /// <summary>Whether <paramref name="scope"/>'s reading reads a cell for its references only: in a named-rooms reading an interior
    /// one, whose navmeshes are read when its room is looked into, and an outdoor one unless the outdoors is kept whole.</summary>
    internal static bool ReferencesOnly(RoomsScope? scope, bool interior) => scope is not null && (interior || !scope.ExteriorWhole);

    static void ExtractRefRecord(PluginExtract e, IPlacedObjectGetter r)
    {
        if (r.Owner.FormKeyNullable is { IsNull: false } owner) e.Owners.Add((r.FormKey, owner, r.FactionRank));
        if (r.Lock is { } lk) e.Locks.Add((r.FormKey, Lock(lk), lk.Level.ToString()));
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> CanNamePlaced = new();

    /// <summary>What a record names that may be a placed reference: every link whose field can hold one (a script property's can) but a load door's other door and an enable parent, and for a record that is neither an NPC nor a quest the packages it names.</summary>
    static void ExtractNames(PluginExtract e, Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter rec)
    {
        if (rec is not Mutagen.Bethesda.Plugins.Records.IFormLinkContainerGetter c) return;
        // a placed reference's links are read by themselves (PlacedRef.LinkedReferences)
        var linked = rec switch { IPlacedNpcGetter n => n.LinkedReferences, IPlacedObjectGetter o => o.LinkedReferences, _ => null };
        // one occurrence for each of its links: another field that names the same reference is another record of it
        var links = new Dictionary<FormKey, int>(); foreach (var x in linked ?? []) links[x.Reference.FormKey] = links.GetValueOrDefault(x.Reference.FormKey) + 1;
        // the door a load door leads to and the switch a reference hangs on are read as what they are, and send nobody to either
        foreach (var x in new[] { (rec as IPlacedObjectGetter)?.TeleportDestination?.Door.FormKey, (rec as IPlacedGetter)?.EnableParent?.Reference.FormKey }) if (x is { } k) links[k] = links.GetValueOrDefault(k) + 1;
        List<FormKey>? names = null;
        if (!rec.IsDeleted) foreach (var l in c.EnumerateFormLinks())
        {
            if (l.FormKey.IsNull || l.FormKey == rec.FormKey) continue;
            if (!CanNamePlaced.GetOrAdd(l.Type, static t => typeof(IPlacedGetter).IsAssignableFrom(t) || t.IsAssignableFrom(typeof(IPlacedObjectGetter)) || t.IsAssignableFrom(typeof(IPlacedNpcGetter)))
                && !(l.Type == typeof(IPackageGetter) && rec is not (INpcGetter or IQuestGetter))) continue;
            if (links.TryGetValue(l.FormKey, out int left) && left > 0) { links[l.FormKey] = left - 1; continue; }
            if (names?.Contains(l.FormKey) != true) (names ??= new()).Add(l.FormKey);
        }
        if (names is not null || !rec.FormKey.ModKey.FileName.String.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) e.Records.Add(new NamingRecord(rec.FormKey, rec is IPackageGetter, names ?? []));
    }

    /// <summary>Only a target sends an actor to a thing. A location, of one reference or of the actor's linked one, keeps it near and says nothing of what it uses there.</summary>
    static PackageDatum Datum(sbyte index, IAPackageDataGetter d) => d switch
    {
        IPackageDataTargetGetter { Target: IPackageTargetLinkedReferenceGetter t } => new(index, true, t.Keyword.IsNull ? null : t.Keyword.FormKey),
        IPackageDataTargetGetter { Target: IPackageTargetSpecificReferenceGetter { Reference.IsNull: false } t } => new(index, false, null, t.Reference.FormKey),
        _ => new(index, false, null),
    };

    static string? Path(string? file) => string.IsNullOrWhiteSpace(file) ? null : file.Replace('/', '\\').ToLowerInvariant();

    static void ExtractRecords(PluginExtract e, ISkyrimModGetter mod)
    {
        foreach (var rec in mod.EnumerateMajorRecords())
        {
            if (Base(rec, e.Name) is { } b) e.Bases.Add(b);
            else if (rec is not (IPlacedGetter or ICellGetter or INavigationMeshGetter or IWorldspaceGetter or IDialogResponsesGetter)) e.OtherBases.Add(rec.FormKey);
            if (rec is not (IPlacedGetter or ICellGetter or INavigationMeshGetter or INavigationMeshInfoMapGetter or IWorldspaceGetter)) ExtractNames(e, rec);
            switch (rec)
            {
                case INpcGetter npc:
                    e.Records.Add(new NpcRecord(npc.FormKey, npc.Packages.Select(k => k.FormKey).ToList(),
                        new NpcTraits(npc.EditorID, npc.Race.FormKey, npc.Template.FormKeyNullable is { IsNull: false } t ? t : null,
                            npc.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.Traits), npc.Configuration.Flags.HasFlag(NpcConfiguration.Flag.Female),
                            npc.Height, npc.IsDeleted, npc.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.Factions),
                            npc.Factions.Where(f => !f.Faction.IsNull).Select(f => (f.Faction.FormKey, f.Rank)).ToList()),
                        new NpcPackageSource(npc.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.AIPackages), npc.Configuration.TemplateFlags.HasFlag(NpcConfiguration.TemplateFlag.DefPackList),
                                             npc.DefaultPackageList.FormKeyNullable is { IsNull: false } list ? list : null)));
                    break;
                case IRaceGetter race:
                    e.Records.Add(new RaceRecord(race.FormKey, race.EditorID, race.Height.Male, race.Height.Female, race.IsDeleted,
                                                 race.Keywords?.Select(k => k.FormKey).ToList() ?? [], race.Flags.HasFlag(Race.Flag.Child), race.Flags.HasFlag(Race.Flag.Playable),
                                                 new RaceBody(new(Path(race.BehaviorGraph.Male?.File.ToString()), Path(race.SkeletalModel?.Male?.File.ToString())), new(Path(race.BehaviorGraph.Female?.File.ToString()), Path(race.SkeletalModel?.Female?.File.ToString())))));
                    break;
                case IFactionGetter fac: e.Records.Add(new FactionRecord(fac.FormKey, fac.EditorID, fac.IsDeleted)); break;
                case IKeywordGetter kw:
                    var meaning = kw.IsDeleted ? RaceKeyword.Other : MeaningOf(kw.EditorID);
                    if (meaning != RaceKeyword.Other || !kw.FormKey.ModKey.FileName.String.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) e.Records.Add(new NpcKeywordRecord(kw.FormKey, meaning));
                    break;
                case ILeveledNpcGetter lvl: e.Records.Add(new LeveledNpcRecord(lvl.FormKey, lvl.EditorID, lvl.IsDeleted,
                    lvl.Entries?.Select(x => x.Data?.Reference.FormKey is { IsNull: false } k ? k : (FormKey?)null).Distinct().ToList() ?? [])); break;
                case IPackageGetter pk:
                    e.Records.Add(new PackageRecord(pk.FormKey, pk.EditorID, pk.Data.Values.OfType<IPackageDataTargetGetter>().Select(d => d.Target)
                        .OfType<IPackageTargetSpecificReferenceGetter>().Select(t => t.Reference.FormKey).Where(k => !k.IsNull).ToList(),
                        pk.IsDeleted || pk.PackageTemplate.IsNull || pk.PackageTemplate.FormKey == pk.FormKey ? null : pk.PackageTemplate.FormKey, pk.IsDeleted ? [] : pk.Data.Select(d => Datum(d.Key, d.Value)).ToList()));   // a deleted package sends nobody, whatever it still holds
                    break;
                case IFormListGetter fl: e.Records.Add(new FormListRecord(fl.FormKey, fl.IsDeleted ? [] : fl.Items.Where(i => !i.IsNull).Select(i => i.FormKey).ToList())); break;
                case IQuestGetter q:
                    e.Records.Add(new QuestRecord(q.FormKey, q.IsDeleted));
                    foreach (var a in q.Aliases)
                        e.Records.Add(new AliasRecord(q.FormKey, a.ID, q.EditorID, a.Name ?? a.ID.ToString(), a.ForcedReference.FormKeyNullable, a.UniqueActor.FormKeyNullable,
                                                      a.PackageData.Select(k => k.FormKey).ToList(), a.Factions.Where(k => !k.IsNull).Select(k => k.FormKey).ToList()));
                    break;
            }
        }
    }

    static void ExtractTerrain(PluginExtract e, ISkyrimModGetter mod)
    {
        // terrain: the last plugin that carries a cell's landscape decides its heights (an override of the cell without one keeps them)
        foreach (var w in mod.Worldspaces.Records)
            foreach (var block in w.SubCells)
                foreach (var sub in block.Items)
                    foreach (var cell in sub.Items)
                        if (cell.Grid is { } g && cell.Landscape is { } land)
                            e.Terrain.Add(((w.FormKey, g.Point.X, g.Point.Y), LandToken(land)));
    }

    /// <summary>Apply one plugin's extraction at place <paramref name="p"/> of this order.</summary>
    void Replay(int p, PluginExtract e)
    {
        foreach (var b in e.Bases) (_bases.TryGetValue(b.Key, out var l) ? l : _bases[b.Key] = new()).Add((p, b));
        foreach (var k in e.OtherBases) _otherBases.Add(k);
        foreach (var rec in e.Records)
            switch (rec)
            {
                case NpcRecord n: Note(_npcPackages, n.Key, (p, n.Packages)); Note(_npcTraits, n.Key, (p, n.Traits)); Note(_npcFrom, n.Key, (p, n.From)); break;
                case RaceRecord r: Note(_races, r.Key, (p, r.EditorId, r.Male, r.Female, r.Deleted, r.Keywords, r.Child, r.Playable)); Note(_raceBodies, r.Key, (p, r.Body)); break;
                case FactionRecord f: _factions[f.Key] = f.EditorId ?? _factions.GetValueOrDefault(f.Key); Note(_factionVersions, f.Key, (p, f.Deleted)); break;
                case QuestRecord q: Note(_questVersions, q.Key, (p, q.Deleted)); break;
                case NpcKeywordRecord k: Note(_raceKeywords, k.Key, (p, k.Meaning)); break;
                case NamingRecord n: Note(_naming, n.Key, p); foreach (var t in n.Names) Note(_namedBy, t, (p, n.Key, n.Package)); break;
                case LeveledNpcRecord l: Note(_leveledNpcs, l.Key, (p, l.EditorId, l.Deleted, l.Entries)); break;
                case PackageRecord pk: Note(_packages, pk.Key, (p, pk.EditorId, pk.Targets)); Note(_packageData, pk.Key, (p, pk.Template, pk.Data)); break;
                case FormListRecord l: Note(_formLists, l.Key, (p, l.Items)); break;
                case AliasRecord a: Note(_aliases, (a.Quest, a.Id), (p, a.QuestEditorId, a.Name, a.Forced, a.Unique, a.Packages, a.Factions)); break;
            }
        foreach (var (cp, later) in e.Cells)
        {
            ObserveCell(p, cp, e.WholeExterior);
            if (later >= 0) Note(_navLater, cp.Cell, (p, e, later));
        }
        foreach (var (sq, token) in e.Terrain) _extLand[sq] = token;
        foreach (var (r, owner, rank) in e.Owners) _owners[(p, r)] = (owner, rank);
        foreach (var (r, rec, level) in e.Locks) { _locks[(p, r)] = rec; _lockLevelNames.TryAdd(rec.Level, level); }
    }

    /// <summary>Read the navmeshes of a cell whose sightings a named-rooms reading kept for later (the caller holds the gate,
    /// or the walk is still running).</summary>
    void ReadNavmeshes(FormKey cell)
    {
        if (!_navLater.Remove(cell, out var sightings)) return;
        foreach (var (p, e, place) in sightings) _nav.Note(p, e.LaterPlacements(place));
    }

    void NoteState(int p, FormKey reference, Action note)
    {
        bool known = _last.ContainsKey(reference); var was = known ? _enable.Facts(reference) : null;
        note();
        if (known && !EnableFacts.Same(was, _enable.Facts(reference))) _switchedBy[reference] = p;
    }

    void ObserveCell(int p, CellPlacements cp, bool wholeExterior)
    {
        foreach (var r in cp.Refs)
        {
            NoteState(p, r.FormKey, () => _enable.Note(r)); _last[r.FormKey] = (p, cp.Cell, cp.Interior);
            if (r.LinkedReferences is { Count: > 0 } || _links.ContainsKey(r.FormKey)) Note(_links, r.FormKey, (p, r.Base, r.Deleted ? [] : r.LinkedReferences ?? []));
            if (r.RecordType == "PlacedNpc") Note(_actors, r.FormKey, (p, cp.Cell, cp.Interior, r, r.Deleted));
            else if (_actors.ContainsKey(r.FormKey)) Note(_actors, r.FormKey, (p, cp.Cell, cp.Interior, (PlacedRef?)null, true));
            if (r.Teleport is not null || _doorLast.ContainsKey(r.FormKey)) Note(_doorLast, r.FormKey, (p, cp.Cell, cp.Interior));
        }
        if (cp.DeletedRefs is { } dels) foreach (var d in dels) { if (_links.ContainsKey(d.FormKey)) Note(_links, d.FormKey, (p, (FormKey?)null, (IReadOnlyList<PlacedLink>)[])); NoteState(p, d.FormKey, () => _enable.NoteDeleted(d.FormKey)); _last[d.FormKey] = (p, cp.Cell, cp.Interior); if (_actors.ContainsKey(d.FormKey)) Note(_actors, d.FormKey, (p, cp.Cell, cp.Interior, (PlacedRef?)null, true)); }
        if (!cp.Interior)
        {
            if (wholeExterior)
            {
                foreach (var r in cp.Refs) _ext[r.FormKey] = (p, cp.Worldspace, r.Deleted ? null : r);
                if (cp.DeletedRefs is { } xd) foreach (var d in xd) _ext[d.FormKey] = (p, cp.Worldspace, null);
                foreach (var g in cp.Navmeshes) _extNav[g.FormKey] = (p, cp.Worldspace, cp.Grid, g);
                if (cp.DeletedNavmeshes is { } dn) foreach (var d in dn) _extNav[d.FormKey] = (p, cp.Worldspace, cp.Grid, null);
            }
            else
            {
                // a named-rooms reading keeps of the outdoors the load doors and placed actors, and every later sighting
                // of a reference it keeps (an override that drops the teleport, a deletion), so each kept entry is the
                // whole reading's
                foreach (var r in cp.Refs)
                    if (r.Teleport is not null || r.RecordType == "PlacedNpc" || _ext.ContainsKey(r.FormKey)) _ext[r.FormKey] = (p, cp.Worldspace, r.Deleted ? null : r);
                if (cp.DeletedRefs is { } xd) foreach (var d in xd) if (_ext.ContainsKey(d.FormKey)) _ext[d.FormKey] = (p, cp.Worldspace, null);
            }
            return;
        }
        foreach (var r in cp.Refs) _ext.Remove(r.FormKey);       // moved indoors by a later plugin
        (_interior.TryGetValue(cp.Cell, out var l) ? l : _interior[cp.Cell] = new()).Add((p, cp));
        _cellEdid[cp.Cell] = cp.CellEditorId ?? _cellEdid.GetValueOrDefault(cp.Cell);
        _nav.Note(p, cp);
    }


    /// <summary>The lock levels met in the walk, by stored value, with Mutagen's name for each (LockLevel).</summary>
    public IReadOnlyDictionary<int, string> LockLevelNames => _lockLevelNames;

    /// <summary>The lock record a plugin's version of a reference carries (null: none).</summary>
    public AccessLockRecord? LockOf(int p, FormKey reference) => _locks.GetValueOrDefault((p, reference));

    /// <summary>Where a reference's last sighting in this order stands (null: no plugin places it).</summary>
    public (int P, FormKey Cell, bool Interior)? LastOf(FormKey reference) => Of(reference)._last.TryGetValue(reference, out var l) ? l : null;

    /// <summary>What the records say of a reference placed in a room when that room loads (<see cref="IAccessArmView.AtLoad"/>).</summary>
    public AccessAtLoad? AtLoad(FormKey reference) => LastOf(reference) is not { Interior: true } ? null : EnableFactsOf(reference) is null ? AccessAtLoad.Deleted
        : EnableState.Resolve(reference, EnableFactsOf) is var r && !r.Resolved ? AccessAtLoad.NotDecided : r.Enabled ? AccessAtLoad.On : AccessAtLoad.Off;

    /// <summary>The switches (enable parents) <paramref name="reference"/> rests on, one after the other, up to the one that cannot be read, and why it cannot be read (null: they are read to the end, or no plugin
    /// places the reference).</summary>
    public AccessUnreadSwitch? SwitchUnread(FormKey reference)
    {
        if (EnableFactsOf(reference) is not { Parent: { } at } own || PresenceOf(reference).Resolved) return null;
        var chain = SwitchesFrom(at, own.Opposite, reference);
        var end = FormKey.Factory(chain[^1].Switch);
        var why = EnableFactsOf(end) is not null ? AccessSwitchUnread.Circle
            : Of(end)._enable.Deleted(end) ? AccessSwitchUnread.Deleted
            : !Names.Contains(end.ModKey.FileName.String, StringComparer.OrdinalIgnoreCase) ? AccessSwitchUnread.PluginNotLoaded : AccessSwitchUnread.NotPlaced;
        return new AccessUnreadSwitch(chain, why);
    }

    /// <summary>Every reference in a room whose switches cannot be read to the end (<see cref="IAccessArmView.SwitchesNotRead"/>), in the order of their form keys. It reads records only.</summary>
    public IReadOnlyList<AccessSwitchNotRead> SwitchesNotRead(Func<FormKey, string> name) =>
        [.. _enable.Hanging.Concat(_undo?.Own._enable.Hanging ?? []).Distinct().Where(k => AtLoad(k) == AccessAtLoad.NotDecided).OrderBy(k => k.ToString(), StringComparer.Ordinal)
            .Select(k => new AccessSwitchNotRead(k.ToString(), name(k), SwitchUnread(k)!.Said))];

    /// <summary>Every switch from <paramref name="at"/> on, each with the plugin that places it and whether what hangs on it takes the opposite state; the last hangs on nothing, is not placed, or was met before.</summary>
    List<AccessSwitchLink> SwitchesFrom(FormKey at, bool opposite, FormKey? from = null)
    {
        var chain = new List<AccessSwitchLink>(); var seen = new HashSet<FormKey>();
        if (from is { } f) seen.Add(f);
        while (true)
        {
            var own = at.ID == EnableState.PlayerRefId ? null : EnableFactsOf(at);
            chain.Add(new(at.ToString(), own is not null && LastOf(at) is { } l ? Names[l.P] : null, opposite));
            if (own is not { Parent: { } next } it || !seen.Add(at)) return chain;
            (at, opposite) = (next, it.Opposite);
        }
    }

    /// <summary>For each version of a reference a plugin places in the room, where it hangs on another switch than the winning one does: that switch and those behind it as this order holds them, and whether it is on.
    /// Undoing the later change would hang the reference there again, so whether that can be done, and what it gives, rests on them.</summary>
    public IReadOnlyList<string> EarlierSwitches(FormKey cell) =>
        [.. (_interior.GetValueOrDefault(cell) ?? new()).SelectMany(x => x.Cp.Refs).Where(r => !r.Deleted && r.EnableParent is { } p && (EnableFactsOf(r.FormKey) is not { } now || now.Parent != p || now.Opposite != r.EnableParentOpposite))
            .Select(r => $"{r.FormKey} on {string.Join(" on ", SwitchesFrom(r.EnableParent!.Value, r.EnableParentOpposite).Select(l => $"{l.Switch}/{l.Plugin ?? "-"}{(l.Opposite ? "/opposite" : "")}"))} "
                         + (PresenceOf(r.EnableParent!.Value) is var e && !e.Resolved ? "not read" : e.Enabled ? "on" : "off")).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>The references, in any room or outdoors, that hang on <paramref name="parent"/> in this order.</summary>
    public IReadOnlyList<string> HangingOn(FormKey parent) =>
        [.. _enable.ChildrenOf(parent).Concat(_undo?.Own._enable.ChildrenOf(parent) ?? []).Distinct().Where(c => EnableParentOf(c) == parent).Select(c => c.ToString()).Order(StringComparer.Ordinal)];

    /// <summary>Of the references <paramref name="undone"/> names, those whose undo breaks a chain of enable parents: the reference is gone and others still hang on it, or its earlier version hangs on a chain
    /// that does not end, because a switch of it is gone or because the switches hang on each other. Each with what a set must undo besides it to be another matter. Such a setup is not one a modder can make by undoing
    /// the change, and what the game does with the objects left is not known.</summary>
    public IReadOnlyDictionary<string, AccessLeftObjects> LeftWithoutSwitch(IEnumerable<FormKey> undone)
    {
        var res = new Dictionary<string, AccessLeftObjects>(StringComparer.Ordinal);
        foreach (var k in undone.Distinct())
            if (EnableFactsOf(k) is null) { if (HangingOn(k) is { Count: > 0 } left) res[k.ToString()] = new(left, [], left.Count, []); }
            else if (SwitchUnread(k) is { } broken)
            {
                string own = k.ToString(); var chain = broken.Chain.Select(l => l.Switch).ToList();
                List<string> round = [];
                if (broken.Why == AccessSwitchUnread.Circle) { round = [own, .. chain.SkipLast(1)]; round = round[round.IndexOf(chain[^1])..]; }
                res[own] = new([], [.. chain.Where(x => x != own).Distinct()], 1, round);
            }
        return res;
    }

    /// <summary>A reference's winning record in the combined order, interior or exterior, with its plugin (null: no plugin
    /// places it, or it is deleted).</summary>
    public (int P, PlacedRef R)? RefOf(FormKey reference)
    {
        if (_ext.TryGetValue(reference, out var e)) return e.R is null ? null : (e.P, e.R);
        if (LastOf(reference) is not { Interior: true } l) return null;
        return ViewOf(l.Cell, Combined, matchLinks: false, only: r => r.FormKey == reference).Of(reference) is { } v ? (v.P, v.Ref) : null;
    }

    /// <summary>Every version of every reference any plugin places in an interior cell, in load order (deletions left out).</summary>
    public IEnumerable<PlacedRef> SightingsIn(FormKey cell) =>
        (_interior.GetValueOrDefault(cell) ?? new()).SelectMany(x => x.Cp.Refs).Where(r => !r.Deleted);

    /// <summary>A base record's last version in this order, with its plugin (null: none the scene reads).</summary>
    public (int P, AccessBaseRecord B)? BaseLastOf(FormKey baseKey) => Of(baseKey)._bases.TryGetValue(baseKey, out var l) ? l[^1] : null;

    /// <summary>The enable parent a reference's last version names (null: none, or no plugin places the reference).</summary>
    public FormKey? EnableParentOf(FormKey reference) => EnableFactsOf(reference)?.Parent;
    EnableFacts? EnableFactsOf(FormKey reference) => Of(reference)._enable.Facts(reference);
    /// <summary>What the last version of a reference says of its state (<see cref="IAccessArmView.EnableOf"/>).</summary>
    public EnableFacts? EnableOf(FormKey reference) => EnableFactsOf(reference);
    /// <summary>The last plugin that changed what the records say of a reference's state (<see cref="IAccessArmView.EnableChangedBy"/>).</summary>
    public int? EnableChangedBy(FormKey reference) => Of(reference)._switchedBy.TryGetValue(reference, out int p) ? p : null;

    /// <summary>What decides the state of each object any plugin places in the room, where a plugin changed it: the object and the switches it hangs on, each with what its record says and the plugin that last changed that.</summary>
    public IReadOnlyList<string> StatesChanged(FormKey cell) =>
        [.. SightingsIn(cell).Select(r => r.FormKey).Distinct().Select(k => new[] { k }.Concat(EnableFactsOf(k) is { Parent: { } at } own ? SwitchesFrom(at, own.Opposite, k).Select(l => FormKey.Factory(l.Switch)) : []).ToList())
            .Where(chain => chain.Any(k => EnableChangedBy(k) is not null))
            .Select(chain => string.Join(" on ", chain.Select(k => $"{k}/{(EnableFactsOf(k) is not { } f ? "gone" : f.Parent is null ? f.InitiallyDisabled ? "off" : "on" : f.Opposite ? "opposite" : "same")}/{(EnableChangedBy(k) is { } p ? Names[p] : "-")}")))
            .Order(StringComparer.Ordinal)];

    /// <summary>Exterior references by their last sighting (R null: deleted).</summary>
    public IReadOnlyDictionary<FormKey, (int P, FormKey World, PlacedRef? R)> ExteriorRefs => _ext;

    /// <summary>Exterior navmeshes by their last version (G null: deleted).</summary>
    public IReadOnlyDictionary<FormKey, (int P, FormKey World, (int X, int Y)? Grid, NavmeshGeometry? G)> ExteriorNavmeshes => _extNav;
    /// <summary>Each exterior square's terrain heights as content (the winning landscape's decoded heights, to 0.01 u).</summary>
    public IReadOnlyDictionary<(FormKey World, int X, int Y), string> ExteriorTerrain => _extLand;

    static string LandToken(ILandscapeGetter land)
    {
        float[,]? h;
        try { h = LandHeight.Decode(land.VertexHeightMap); } catch (Exception ex) { return "undecodable: " + ex.GetType().Name; }
        if (h is null) return "no height map";
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buf = new byte[4];
        foreach (var v in h) { BitConverter.TryWriteBytes(buf, MathF.Round(v, 2)); hash.AppendData(buf); }
        return Convert.ToHexString(hash.GetHashAndReset())[..32];
    }

    /// <summary>Whether an exterior reference is there at load, by its enable chain in this order (Resolved false: the chain is
    /// not read to the end).</summary>
    public EnableResolution PresenceOf(FormKey reference) => EnableState.Resolve(reference, EnableFactsOf);

    /// <summary>A lock record as stored: Mutagen's LockLevel carries the level byte (255 when it needs a key).</summary>
    public static AccessLockRecord Lock(ILockDataGetter l) =>
        new((int)l.Level == -1 ? 255 : (int)l.Level, l.Key.FormKeyNullable is { IsNull: false } k ? k : null, l.Flags.HasFlag(LockData.Flag.LeveledLock));

    /// <summary>A base record as the scene reads it, for the record types a reference can stand on; null for the rest.</summary>
    public static AccessBaseRecord? Base(Mutagen.Bethesda.Plugins.Records.IMajorRecordGetter rec, string plugin)
    {
        string? type = rec switch
        {
            IStaticGetter => "Static", IMoveableStaticGetter => "MoveableStatic", IFurnitureGetter => "Furniture", IDoorGetter => "Door",
            IContainerGetter => "Container", IActivatorGetter => "Activator", IFloraGetter => "Flora", ITreeGetter => "Tree",
            IMiscItemGetter => "MiscItem", IBookGetter => "Book", IIngestibleGetter => "Ingestible", IIngredientGetter => "Ingredient",
            IWeaponGetter => "Weapon", IArmorGetter => "Armor", IAmmunitionGetter => "Ammunition", ISoulGemGetter => "SoulGem",
            IKeyGetter => "Key", IScrollGetter => "Scroll", ILightGetter => "Light", IIdleMarkerGetter => "IdleMarker",
            ITalkingActivatorGetter => "TalkingActivator", IAcousticSpaceGetter => "AcousticSpace", _ => null,
        };
        if (type is null) return null;
        string? model = rec is IModeledGetter m ? m.Model?.File.ToString() : null;
        (Vector3, Vector3)? bounds = rec is IObjectBoundedGetter ob && ob.ObjectBounds is { } bb
            ? (new Vector3(bb.First.X, bb.First.Y, bb.First.Z), new Vector3(bb.Second.X, bb.Second.Y, bb.Second.Z)) : null;
        var markers = rec is IFurnitureGetter f ? Markers(f) : [];
        bool markerFlag = ((uint)rec.MajorRecordFlagsRaw & EnableState.IsMarkerFlag) != 0;
        return new AccessBaseRecord(rec.FormKey, type, rec.EditorID, string.IsNullOrEmpty(model) ? null : model, markerFlag, markers, bounds, plugin)
        { Deleted = rec.IsDeleted, Scripts = rec is IDoorGetter { VirtualMachineAdapter: { } vm } ? vm.Scripts.Select(s => s.Name).ToList() : [] };
    }

    /// <summary>A furniture record's markers (Mutagen's Furniture.Markers, one per marker index the record states).</summary>
    public static IReadOnlyList<AccessFurnitureMarkerRecord> Markers(IFurnitureGetter f)
    {
        var list = new List<AccessFurnitureMarkerRecord>();
        if (f.Markers is null) return list;                                   // a furniture record that states no markers
        for (int i = 0; i < f.Markers.Count; i++)
        {
            var m = f.Markers[i];
            list.Add(new AccessFurnitureMarkerRecord(i, m.Enabled, m.EntryPoints?.Type.ToString() ?? "unknown",
                                                     m.EntryPoints is { } entry ? (AccessEntrySides)(int)entry.Points : null,
                                                     (AccessEntrySides)(int)(m.DisabledEntryPoints?.Points ?? 0)));
        }
        return list;
    }

    // ---- views -----------------------------------------------------------------------------------------------------------

    /// <summary>A set of plugins: the combined order, or a use's baseline.</summary>
    public sealed record PluginSet(string Name, IReadOnlySet<int> Plugins)
    {
        public bool Has(int p) => Plugins.Contains(p);
        public string Key => string.Join(",", Plugins.Order());
    }

    public PluginSet Combined => new("combined", Enumerable.Range(0, Names.Count).ToHashSet());

    /// <summary>The baseline of a target the plugin <paramref name="placer"/> last placed (plan 2.3).</summary>
    public PluginSet BaselineOf(int placer)
    {
        if (BaseGamePlugins.IsBaseGame(Names[placer]))
        {
            var bg = Enumerable.Range(0, Names.Count).Where(p => BaseGamePlugins.IsBaseGame(Names[p])).ToHashSet();
            foreach (var p in bg.ToList()) bg.UnionWith(_closure[p]);
            return new PluginSet("base game", bg);
        }
        var s = new HashSet<int>(_closure[placer]) { placer };
        return new PluginSet(Names[placer], s);
    }

    /// <summary>One placed reference in a view: its winning record, plugin, base as the view takes it, presence and lock.</summary>
    public sealed record ViewRef(PlacedRef Ref, int P, AccessBaseRecord? Base, EnableResolution Presence, AccessLockRecord? Lock);

    public sealed record View(FormKey Cell, PluginSet Set, IReadOnlyList<ViewRef> Refs, NavView Nav, IReadOnlyList<AccessViewNavmesh> Navmeshes,
                              IReadOnlyList<string> BorderMismatch)
    {
        public ViewRef? Of(FormKey k) => Refs.FirstOrDefault(r => r.Ref.FormKey == k);
    }

    public AccessBaseRecord? BaseIn(FormKey baseKey, PluginSet set)
    {
        AccessBaseRecord? b = null;
        if (Of(baseKey)._bases.TryGetValue(baseKey, out var l)) foreach (var (p, rec) in l) if (set.Has(p)) b = rec;
        return b;
    }

    static readonly NavView NoNav = new(new(), new(), new(), new());

    /// <summary>The cell as <paramref name="set"/> leaves it. With <paramref name="only"/>, the references it admits and no walking
    /// ground: a question about references (names, doors, one record) reads no navmesh.</summary>
    public View ViewOf(FormKey cell, PluginSet set, bool matchLinks = true, Func<PlacedRef, bool>? only = null)
    {
        var refs = new Dictionary<FormKey, (int P, PlacedRef? R)>();
        foreach (var (p, cp) in _interior.GetValueOrDefault(cell) ?? new())
        {
            if (!set.Has(p)) continue;
            foreach (var r in cp.Refs) refs[r.FormKey] = (p, r.Deleted ? null : r);
            if (cp.DeletedRefs is { } d) foreach (var x in d) refs[x.FormKey] = (p, null);
        }
        // a later plugin of the set that moved the reference to another cell takes it out here
        foreach (var k in refs.Keys.ToList())
            if (LastOf(k) is { } last && last.Cell != cell && set.Has(last.P) && last.P > refs[k].P) refs[k] = (last.P, null);

        var memo = new Dictionary<FormKey, EnableResolution>();
        EnableFacts? Facts(FormKey k)
        {
            if (refs.TryGetValue(k, out var v)) return v.R is { } r ? new EnableFacts(r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite) : null;
            return EnableFactsOf(k);
        }
        var list = new List<ViewRef>();
        foreach (var (k, (p, r)) in refs.Where(x => x.Value.R is { } w && (only is null || only(w))).OrderBy(x => x.Key.ToString(), StringComparer.Ordinal))
        {
            if (r is null) continue;
            var pres = EnableState.Resolve(k, Facts, memo);
            // a chain through a parent the set does not decide (its winning version is outside the set) is not settled
            if (pres.ViaParent && r.EnableParent is { } parent && !refs.ContainsKey(parent) && LastOf(parent) is { } lp && !set.Has(lp.P))
                pres = pres with { Resolved = false };
            list.Add(new ViewRef(r, p, r.Base is { } bk ? BaseIn(bk, set) : null, pres, _locks.GetValueOrDefault((p, k))));
        }
        if (only is not null) return new View(cell, set, list, NoNav, [], []);
        NavView nav;
        Func<int, FormKey, bool>? without = _undo is { } u ? (p, k) => u.Skip.Contains((p, k)) : null;
        if (Scope is null) nav = _nav.Make(cell, set.Has, without);
        else lock (_navGate) { ReadNavmeshes(cell); nav = _nav.Make(cell, set.Has, without); }
        var (navs, why) = matchLinks ? MatchLinks(nav, set)
            : (nav.Geo.Values.Select(g => new AccessViewNavmesh(g, Names[nav.Map[g.FormKey.ToString()]])).ToList(), (IReadOnlyList<string>)[]);
        return new View(cell, set, list, nav, navs, why);
    }

    /// <summary>Every navmesh the set leaves in an interior room, as its records have it, with those of the outdoors where this reading keeps them.</summary>
    public IEnumerable<NavmeshGeometry> NavmeshesOf(PluginSet set)
    {
        foreach (var cell in Cells)
        {
            NavView nav; Func<int, FormKey, bool>? without = _undo is { } u ? (p, k) => u.Skip.Contains((p, k)) : null;
            lock (_navGate) { ReadNavmeshes(cell); nav = _nav.Make(cell, set.Has, without); }
            foreach (var g in nav.Geo.Values) yield return g;
        }
        foreach (var (_, _, _, g) in _extNav.Values) if (g is not null) yield return g;
    }

    (IReadOnlyList<AccessViewNavmesh>, IReadOnlyList<string>) MatchLinks(NavView nav, PluginSet set) =>
        MatchLinks(nav.Geo.Values.Select(g => new AccessViewNavmesh(g, Names[nav.Map[g.FormKey.ToString()]])).ToList(), set.Name);

    /// <summary>A view's navmesh records with their cross-record links matched again by border geometry
    /// (NavEdit.UseVersionSet's matcher, each record carried as its own version, NavRuleDefaults.Edge): planned, the records
    /// with the matched links; refused, the records as read and the matcher's reasons (the NavmeshBorderMismatch reason).</summary>
    public static (IReadOnlyList<AccessViewNavmesh> Navmeshes, IReadOnlyList<string> Mismatch) MatchLinks(IReadOnlyList<AccessViewNavmesh> navs, string setName)
    {
        if (navs.Count < 2 || navs.All(g => g.Geometry.EdgeLinks is not { Count: > 0 })) return (navs, []);
        var members = navs.Select(g => new SetMember(g.Geometry, g.Geometry)).ToList();
        var res = NavEdit.UseVersionSet(members, setName, new Dictionary<FormKey, NavmeshGeometry>(), NavRuleDefaults.Edge);
        if (res.Status != "planned") return (navs, res.Why.ToList());
        return (res.Members.Select((m, i) => new AccessViewNavmesh(m.After ?? navs[i].Geometry, navs[i].Plugin)).ToList(), []);
    }

    // ---- populations ------------------------------------------------------------------------------------------------------

    static readonly HashSet<string> Items = new(StringComparer.Ordinal)
    { "MiscItem", "Book", "Ingestible", "Ingredient", "Weapon", "Armor", "Ammunition", "SoulGem", "Key", "Scroll" };

    /// <summary>Whether a reference of this base can be a use's target (the record types Population makes uses of); a load
    /// door is a target whatever its base.</summary>
    public static bool CanBeUseTarget(AccessBaseRecord b) => b.RecordType switch
    {
        "Furniture" or "IdleMarker" or "Door" or "Container" or "Flora" or "Tree" => true,
        "Activator" => b.Model is not null,
        var t => Items.Contains(t),
    };

    /// <summary>Who names each reference: (actor or null for a class use, origin, actor's cell), from the winning versions of
    /// <paramref name="set"/>'s plugins (null: the whole order).</summary>
    public IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> NamedTargets(PluginSet? set = null)
    {
        var actors = new Dictionary<FormKey, (FormKey Cell, bool Interior, FormKey? Npc)>();
        foreach (var (k, l) in _actors)
            if (Last(l, x => x.P, set, out var v) && !v.Removed) actors[k] = (v.Cell, v.Interior, v.R?.Base);
        IReadOnlyList<FormKey>? PackagesOf(FormKey npc) => Last(_npcPackages.GetValueOrDefault(npc), x => x.P, set, out var v) ? v.Packages : null;
        (string? EditorId, IReadOnlyList<FormKey> Targets)? Package(FormKey k) => Last(_packages.GetValueOrDefault(k), x => x.P, set, out var v) ? (v.EditorId, v.Targets) : null;
        var named = new Dictionary<FormKey, List<(FormKey?, string, FormKey?, bool, FormKey?)>>();
        // the package's form key goes with its name: two packages may share an editor id (plan 13.7 keys are form keys)
        void Add(FormKey t, FormKey? actor, string origin, FormKey? package = null)
        {
            (FormKey? cell, bool interior) = actor is { } a && actors.TryGetValue(a, out var ac) ? (ac.Cell, ac.Interior) : ((FormKey?)null, false);
            (named.TryGetValue(t, out var l) ? l : named[t] = new()).Add((actor, origin, cell, interior, package));
        }
        string PackageName(FormKey k) => Package(k) is { EditorId: { Length: > 0 } e } ? e : k.ToString();
        foreach (var (actor, (cell, _, npc)) in actors)
            if (npc is { } n && PackagesOf(n) is { } np)
                foreach (var pk in np)
                    if (Package(pk) is { } pkg) foreach (var t in pkg.Targets) Add(t, actor, PackageName(pk), pk);
        var uniquePlacement = actors.Where(a => a.Value.Npc is not null).GroupBy(a => a.Value.Npc!.Value).Where(g => g.Count() == 1)
                                    .ToDictionary(g => g.Key, g => g.Single().Key);
        foreach (var al in WinningAliases(set))
        {
            string origin = $"{al.Quest ?? "quest"} alias {al.Name}";
            FormKey? actor = al.Forced is { } f && actors.ContainsKey(f) ? f
                           : al.Unique is { } u && uniquePlacement.TryGetValue(u, out var up) ? up : null;
            if (al.Forced is { } forced && !actors.ContainsKey(forced)) Add(forced, null, origin);
            if (actor is { } act) foreach (var pk in al.Packages) if (Package(pk) is { } pkg) foreach (var t in pkg.Targets) Add(t, act, $"{origin} {PackageName(pk)}", pk);
        }
        return named;
    }

    /// <summary>Where a load door's last sighting among <paramref name="set"/>'s plugins stands (null: none of them places it).</summary>
    public (int P, FormKey Cell, bool Interior)? DoorLastOf(FormKey door, PluginSet? set) =>
        set is null ? LastOf(door) : Last(Of(door)._doorLast.GetValueOrDefault(door), x => x.P, set, out var v) ? v : null;

    /// <summary>The population of one cell in the combined view: every use with why it is in, every candidate left out.</summary>
    public (List<AccessCandidateUse> Uses, List<AccessExcludedCandidate> Out) Population(View combined,
        IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> named,
        Func<ViewRef, string?>? stateChangedBy = null, Func<string, AccessMeshFacts?>? model = null)
    {
        var uses = new List<AccessCandidateUse>(); var outs = new List<AccessExcludedCandidate>();
        string cell = combined.Cell.ToString();
        bool actorsHere = combined.Refs.Any(r => r.Ref.RecordType == "PlacedNpc" && (r.Presence.Enabled || !r.Presence.Resolved));
        foreach (var v in combined.Refs)
        {
            var r = v.Ref; string target = r.FormKey.ToString();
            if (r.RecordType == "PlacedNpc") continue;
            named.TryGetValue(r.FormKey, out var names);
            void Out(AccessCheckKind k, AccessExclusionReason why, string detail) => outs.Add(new AccessExcludedCandidate(k, target, cell, why, detail));
            if (v.Base is not { } b)
            {
                // a base of a type no use is made of (a sound marker, a leveled list) is not a candidate at all
                if (r.Base is { } rb && !_otherBases.Contains(rb)) Out(AccessCheckKind.NpcAccess, AccessExclusionReason.NoBaseRecord, $"no plugin of the order defines its base {rb}");
                continue;
            }
            bool marker = DetectorModel.ClassifyHost(b.RecordType, b.EditorId, b.MarkerFlag) == HostClass.Marker && b.RecordType != "IdleMarker";
            var kinds = new List<(AccessCheckKind Check, AccessTargetKind Kind, AccessEvidenceClass Ev, string Why)>();
            if (r.Teleport is not null)
            {
                kinds.Add((AccessCheckKind.NpcAccess, AccessTargetKind.LoadDoor, AccessEvidenceClass.NpcWalkTarget, "a load door NPCs walk to"));
                kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.LoadDoor, AccessEvidenceClass.PlayerUse, "a load door the player opens"));
            }
            else switch (b.RecordType)
            {
                case "Furniture" when !marker || b.Markers.Count > 0:
                    var ev = names is not null ? AccessEvidenceClass.NamedByPackageOrAlias : actorsHere ? AccessEvidenceClass.FurnitureInCellWithActors : AccessEvidenceClass.FurnitureNpcsCouldUse;
                    kinds.Add((AccessCheckKind.NpcAccess, AccessTargetKind.Furniture, ev,
                               ev switch { AccessEvidenceClass.NamedByPackageOrAlias => "furniture a package or alias names", AccessEvidenceClass.FurnitureInCellWithActors => "furniture in a cell with placed actors", _ => "furniture NPCs could use" }));
                    kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Furniture, AccessEvidenceClass.PlayerUse, "furniture the player uses"));
                    break;
                case "IdleMarker":
                    kinds.Add((AccessCheckKind.NpcAccess, AccessTargetKind.IdleMarker, AccessEvidenceClass.NpcWalkTarget, "an idle marker NPCs stand at"));
                    break;
                case "Door": kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Door, AccessEvidenceClass.PlayerUse, "a door the player opens")); break;
                case "Container": kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Container, AccessEvidenceClass.PlayerUse, "a container the player opens")); break;
                case "Activator" when b.Model is not null: kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Activator, AccessEvidenceClass.PlayerUse, "an activator the player activates")); break;
                case "Flora": kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Flora, AccessEvidenceClass.PlayerUse, "flora the player harvests")); break;
                case "Tree": kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Tree, AccessEvidenceClass.PlayerUse, "a tree the player harvests")); break;
                case var t when Items.Contains(t): kinds.Add((AccessCheckKind.PlayerAccess, AccessTargetKind.Item, AccessEvidenceClass.PlayerUse, "a loose item the player takes")); break;
            }
            if (names is not null && !kinds.Any(k => k.Check == AccessCheckKind.NpcAccess))
                kinds.Add((AccessCheckKind.NpcAccess, AccessTargetKind.NamedReference, AccessEvidenceClass.NamedByPackageOrAlias, "a reference a package or alias names"));
            if (kinds.Count == 0)
            {
                if (marker) Out(AccessCheckKind.PlayerAccess, AccessExclusionReason.EditorMarker, $"{b.EditorId ?? b.Key.ToString()} is an editor marker");
                continue;
            }
            if (marker && names is null)
            {
                foreach (var k in kinds.Select(k => k.Check).Distinct()) Out(k, AccessExclusionReason.EditorMarker, $"{b.EditorId ?? b.Key.ToString()} is an editor marker");
                continue;
            }
            if ((stateChangedBy is not null ? stateChangedBy(v) : StateChangedBy(combined, v)) is { } mod)
            {
                foreach (var k in kinds.Select(k => k.Check).Distinct())
                    Out(k, AccessExclusionReason.StateChangedByMod, $"state changed by {mod}");
                continue;
            }
            if (!v.Presence.Enabled)
            {
                foreach (var k in kinds.Select(k => k.Check).Distinct().Where(k => v.Presence.Resolved || k != AccessCheckKind.NpcAccess))
                    Out(k, AccessExclusionReason.NotThereAtLoad, v.Presence.ViaParent ? "not there when the cell loads (its enable parent)" : "not there when the cell loads (initially disabled)");
                // nothing decides whether it is there, so leaving it out would say that it is not: an NPC's use of it is listed, and the check says what is not known
                if (v.Presence.Resolved || !kinds.Any(k => k.Check == AccessCheckKind.NpcAccess)) continue;
                kinds.RemoveAll(k => k.Check != AccessCheckKind.NpcAccess);
            }
            // Only NPC furniture needs the model here. Counts and the deferred player check keep their record-only read.
            var recordAnimation = b.Markers.FirstOrDefault(m => m.Allowed != AccessEntrySides.None)?.Animation ?? "Sit";
            AccessSpeaksFor? whom = null; AccessObjectUsers? users = null;
            foreach (var (check, kind, ev, why) in kinds)
            {
                var furniture = check == AccessCheckKind.NpcAccess && kind == AccessTargetKind.Furniture && model is not null
                    ? AccessSeatRead.Of(b, b.Model is { } file ? model(file) : null) : null;
                string action = AccessActions.For(kind, furniture is null ? recordAnimation : furniture.FirstAnimation);
                if (check == AccessCheckKind.PlayerAccess)
                    uses.Add(new AccessCandidateUse(new AccessUse(check, action, target, AccessActors.Player), cell, kind, why, ev));
                else
                {
                    whom ??= SpeaksFor(combined, v, names);
                    uses.Add(new AccessCandidateUse(new AccessUse(check, action, target, AccessActors.NpcsInRoom), cell, kind,
                                                    why + (v.Presence.Resolved ? "" : "; its presence rests on an enable chain not read to the end"), ev)
                             {
                                 Furniture = furniture, SpeaksFor = whom, Users = users ??= UsersOf(v.Ref.FormKey),
                                 Actors = ForCheck(whom),
                                 CreaturesNotJudged = whom.Actors.Count(a => a.Kind == AccessSpokenForKind.Creature),
                                 MannequinsNotJudged = whom.Actors.Count(a => a.Kind == AccessSpokenForKind.Mannequin),
                                 DeadNotJudged = whom.Actors.Count(a => a.Kind == AccessSpokenForKind.StartsDead),
                             });
                    // one use for one NPC's one package, whatever names it: a package the NPC has itself and through a quest alias, or through
                    // two aliases, is one walk to one place, and every name stays with it as evidence
                    foreach (var same in (names ?? []).Where(n => n.Actor is not null).GroupBy(n => (n.Actor, n.Package)))
                        if (same.First() is { Actor: { } a } n && same.Select(x => x.Origin).Distinct(StringComparer.Ordinal).ToList() is var origins && string.Join(" and ", origins) is var origin)
                            uses.Add(new AccessCandidateUse(new AccessUse(check, action, target, a.ToString(), n.Package?.ToString()), cell, kind,
                                                            $"{origin} {(origins.Count == 1 ? "names" : "name")} it for {a}", AccessEvidenceClass.NamedByPackageOrAlias,
                                                            n.ActorCell is { } ac ? (n.ActorInterior ? ac.ToString() : $"outdoors ({ac})") : "not placed")
                                     { Furniture = furniture, ActorOutdoors = n is { ActorCell: not null, ActorInterior: false }, Package = n.Package, OriginName = origin, Actors = [NamedActor(a, origin, combined.Set)] });
                }
            }
        }
        return (uses, outs);
    }

    /// <summary>The plugin that changed a target's state at load (plan 2.2 "a target the combined order disables or re-parents"):
    /// the winning record comes from a plugin outside the first placer's baseline and states another initially-disabled flag
    /// or enable parent than the first placer's version. Null when the state is the placer's own.</summary>
    string? StateChangedBy(View combined, ViewRef v)
    {
        var sightings = _interior.GetValueOrDefault(combined.Cell);
        if (sightings is null) return null;
        int first = -1; PlacedRef? original = null;
        foreach (var (p, cp) in sightings)
        {
            var hit = cp.Refs.FirstOrDefault(x => x.FormKey == v.Ref.FormKey);
            if (hit is not null) { first = p; original = hit; break; }
        }
        if (original is null || first == v.P) return null;
        var placerSet = BaselineOf(first);
        if (placerSet.Has(v.P)) return null;
        bool changed = original.InitiallyDisabled != v.Ref.InitiallyDisabled || original.EnableParent != v.Ref.EnableParent
                    || original.EnableParentOpposite != v.Ref.EnableParentOpposite;
        return changed ? Names[v.P] : null;
    }

    /// <summary>Which plugin last placed a reference in this cell in the combined order.</summary>
    public int PlacerOf(View combined, FormKey target) => combined.Of(target)?.P ?? -1;

    /// <summary>The named targets placed outdoors, listed apart (plan 2.2 "Scope").</summary>
    public IEnumerable<AccessExcludedCandidate> OutdoorNamed(IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> named)
    {
        foreach (var (t, _) in named)
            if (LastOf(t) is { } l && !l.Interior)
                yield return new AccessExcludedCandidate(AccessCheckKind.NpcAccess, t.ToString(), l.Cell.ToString(), AccessExclusionReason.OutdoorTarget, "the named reference is outdoors");
            else if (LastOf(t) is null)
                yield return new AccessExcludedCandidate(AccessCheckKind.NpcAccess, t.ToString(), "-", AccessExclusionReason.NamedTargetNotPlaced, "no plugin of the order places the named reference");
    }

    // ---- baselines, origins and the cell rule ----------------------------------------------------------------------------

    /// <summary>A use's baseline facts in its view: the target present at load, a start in the cell (a load door there at load,
    /// or the use's own actor placed in the cell), and the saved origins.</summary>
    public AccessBaseline Baseline(AccessCandidateUse use, View combined, View baseline)
    {
        var t = FormKey.Factory(use.Use.Target);
        var bv = baseline.Of(t); var cv = combined.Of(t);
        bool present = bv is { } x && x.Presence.Enabled;
        bool start = baseline.Refs.Any(r => r.Ref.Teleport is not null && r.Presence.Enabled)
                  || (use.Use.ActorOrClass is not (AccessActors.Player or AccessActors.NpcsInRoom) && baseline.Refs.Any(r => r.Ref.FormKey.ToString() == use.Use.ActorOrClass && r.Presence.Enabled));
        var origins = new List<AccessOrigin>
        {
            new("placement", bv is null ? null : Names[bv.P], cv is null ? null : Names[cv.P]),
            new("base", bv?.Base?.Plugin, cv?.Base?.Plugin),
            new("model", bv?.Base?.Model, cv?.Base?.Model),
        };
        foreach (var key in baseline.Nav.Map.Keys.Union(combined.Nav.Map.Keys).Order(StringComparer.Ordinal))
            origins.Add(new AccessOrigin($"navmesh {key}", baseline.Nav.Map.TryGetValue(key, out var bp) ? Names[bp] : null,
                                         combined.Nav.Map.TryGetValue(key, out var cp) ? Names[cp] : null));
        return new AccessBaseline(baseline.Set.Name, baseline.Set.Plugins.Order().Select(p => Names[p]).ToList(), present, start, origins);
    }

    /// <summary>A view's units for the cell rule: each navmesh by content, each present solid by base, placement and shape
    /// (<paramref name="shape"/> names the file a model path reads as in this view: its provider, or that it is unknown
    /// here under the mesh rule), each present reference's base record by content.</summary>
    public static Dictionary<(AccessUnitKind Kind, string Key), string> Units(View v, Func<string, string>? shape = null)
    {
        var u = new Dictionary<(AccessUnitKind, string), string>();
        foreach (var (key, g) in v.Nav.Geo) u[(AccessUnitKind.WalkingGround, key)] = NavToken(g);
        foreach (var r in v.Refs)
        {
            if (!r.Presence.Enabled || r.Ref.RecordType == "PlacedNpc") continue;
            string k = r.Ref.FormKey.ToString();
            if (r.Base is { Model: not null } || r.Ref.Primitive is not null)
                u[(AccessUnitKind.Solid, k)] = FormattableString.Invariant($"{r.Ref.Base} {r.Ref.Position} {r.Ref.Rotation} {r.Ref.Scale:0.###} {r.Ref.Primitive} {r.Ref.CollisionLayerIndex}{AccessArmCompare.StartsOpen(r.Ref)} {(r.Base?.Model is { } m && shape is not null ? shape(m) : "")}");
            if (r.Base is { } b) u[(AccessUnitKind.BaseRecord, b.Key.ToString())] = BaseToken(b);
        }
        return u;
    }

    static string BaseToken(AccessBaseRecord b) => AccessArmCompare.BaseToken(b);

    /// <summary>What <see cref="NavToken"/> leaves out of a navmesh and the check goes by: the corners as they are stored (the token rounds them, and so does a <see cref="Vec3"/>'s own text), digested, and the triangle each door belongs to.
    /// A place to stand can lie on a corner, and an NPC reaches a load door from its own triangle.</summary>
    public static string NavExact(NavmeshGeometry g) =>
        " corners " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";", g.Vertices.Select(v => FormattableString.Invariant($"{v.X:R},{v.Y:R},{v.Z:R}"))))))[..16].ToLowerInvariant()
        + " doors " + string.Join(" ", (g.DoorTriangles ?? []).Select(d => $"{d.Door}:{d.TriangleBeforeDoor}").Order(StringComparer.Ordinal));

    public static string NavToken(NavmeshGeometry g)
    {
        var sb = new StringBuilder();
        foreach (var v in g.Vertices) sb.Append(FormattableString.Invariant($"{v.X:0.##},{v.Y:0.##},{v.Z:0.##};"));
        foreach (var t in g.Triangles) sb.Append($"{t.A},{t.B},{t.C},{t.Flags},{t.EdgeLink01},{t.EdgeLink12},{t.EdgeLink20};");
        foreach (var l in g.EdgeLinks ?? []) sb.Append($"{l.Mesh}:{l.TriangleIndex}:{l.Type};");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16].ToLowerInvariant();
    }

    /// <summary>The scene inputs of a view: every reference with its base, presence and lock, and each placed actor's heights
    /// (<see cref="ActorHeightOf"/>).</summary>
    public IReadOnlyList<AccessSceneInputRef> SceneInputs(View v) =>
        v.Refs.Select(r =>
        {
            // NoBody, UNMEASURED ASSUMPTION: a sound's box or sphere is the range it is heard in and stops nobody. No sound was tried in the game; it is taken from the record type alone
            var input = new AccessSceneInputRef(r.Ref, Names[r.P], r.Base, r.Presence.Enabled, r.Presence.Resolved, r.Lock)
            { Switch = r.Presence.Resolved ? null : SwitchUnread(r.Ref.FormKey), NoBody = r.Base is null && r.Ref.Base is { } none && _otherBases.Contains(none),
              Owner = _owners.TryGetValue((r.P, r.Ref.FormKey), out var owned) ? owned.By : null, OwnerRead = true,
              Scripts = r.Base is { RecordType: "Door" } door ? [.. r.Ref.Scripts ?? [], .. door.Scripts] : [] };
            if (r.Ref.RecordType != "PlacedNpc") return input;
            var h = ActorHeightOf(r.Ref, v.Set);
            return input with { ActorHeight = h, ActorHeightFactor = h.Factor };
        }).ToList();

    /// <summary>A placed actor's heights in <paramref name="set"/>'s winning records (plan 13.55 (3)): the race's height for the
    /// NPC's sex and the NPC record's own height, each named by its record and plugin; where the NPC record's template flags say
    /// it takes its traits (race, sex, height) from its template, the template's, followed to the NPC that states them. The
    /// placed reference's scale is kept apart. A levelled list on the way (the game picks the NPC when it loads), a template
    /// that names nothing or no plugin defines, a circle of templates, and a race no plugin defines or whose height is not a
    /// positive number leave the heights not read, with the reason.</summary>
    public AccessActorHeight ActorHeightOf(PlacedRef actor, PluginSet set)
    {
        var (n, np, k, why, list) = TraitsOf(actor, set);
        if (list is not null) return new(null, null, null, null, actor.Scale, why + ", so its height is not read.") { Possible = PossibleToken(actor, list.Value, set) };
        return why is not null ? new(null, null, null, null, actor.Scale, why + ", so its height is not read.") : HeightOf(n!, np, k, actor.Scale, set);
    }

    /// <summary>The heights of an NPC record that states its own traits.</summary>
    AccessActorHeight HeightOf(NpcTraits n, int np, FormKey k, float scale, PluginSet set)
    {
        string npc = $"{n.EditorId ?? k.ToString()} ({k}) from {Names[np]}";
        if (!Last(_races.GetValueOrDefault(n.Race), x => x.P, set, out var race) || race.Deleted)
            return new(null, null, null, null, scale, $"No plugin of this load order defines the race {n.Race} of the NPC {npc}, so its height is not read.");
        float rh = n.Female ? race.Female : race.Male;
        string raceName = $"{race.EditorId ?? n.Race.ToString()} ({n.Race}) from {Names[race.P]}, {(n.Female ? "female" : "male")} height";
        if (!(rh > 0 && float.IsFinite(rh))) return new(null, null, null, null, scale, $"The race {raceName} is {rh.ToString(System.Globalization.CultureInfo.InvariantCulture)}, not a height, so the height of the NPC {npc} is not read.");
        if (!(n.Height > 0 && float.IsFinite(n.Height))) return new(null, null, null, null, scale, $"The NPC {npc} has the height {n.Height.ToString(System.Globalization.CultureInfo.InvariantCulture)}, not a height, so its height is not read.");
        return new AccessActorHeight(rh, raceName, n.Height, npc, scale, null)
        { Race = n.Race, RaceName = race.EditorId, Sex = n.Female ? AccessNpcSex.Female : AccessNpcSex.Male };
    }

    string NpcName(FormKey k, PluginSet set) => Last(_npcTraits.GetValueOrDefault(k), x => x.P, set, out var v) && v.N.EditorId is { } e ? $"{e} ({k})" : k.ToString();

    /// <summary>The NPC record that states a placed actor's traits (race, sex, height) in <paramref name="set"/>'s winning
    /// records: its own, or where its template flags say it takes its traits from its template, the template's, followed to the
    /// NPC that states them. Why (the start of one sentence) when a levelled list is on the way, a template names nothing or no
    /// plugin defines it, or the templates go in a circle.</summary>
    (NpcTraits? N, int P, FormKey Key, string? Why, FormKey? List) TraitsOf(PlacedRef actor, PluginSet set) =>
        actor.Base is not { } start ? (null, -1, FormKey.Null, $"The actor {actor.FormKey} names no NPC record", null) : TraitsFrom(start, $"that the actor {actor.FormKey} places", set);

    /// <summary>The same from an NPC record or a levelled list, <paramref name="named"/> saying what names it; List: the levelled list its traits are left to.</summary>
    (NpcTraits? N, int P, FormKey Key, string? Why, FormKey? List) TraitsFrom(FormKey start, string named, PluginSet set)
    {
        var seen = new List<FormKey>();
        var k = start;
        while (true)
        {
            if (seen.Contains(k)) return (null, -1, k, $"The templates of the NPC {NpcName(start, set)} lead back to {NpcName(k, set)} in a circle", null);
            seen.Add(k);
            if (Last(_leveledNpcs.GetValueOrDefault(k), x => x.P, set, out var list))
                return (null, -1, k, $"The NPC {NpcName(start, set)} takes its race and height from the levelled list {list.EditorId ?? k.ToString()} ({k}), and the game picks the NPC from that list when it loads", k);
            if (!Last(_npcTraits.GetValueOrDefault(k), x => x.P, set, out var n) || n.N.Deleted)
                return (null, -1, k, k == start ? $"No plugin of this load order defines the NPC {k} {named}"
                                                : $"The NPC {NpcName(start, set)} takes its race and height from the template {k}, which no plugin of this load order defines", null);
            if (n.N.TemplateTraits)
            {
                if (n.N.Template is not { } t) return (null, -1, k, $"The NPC {NpcName(k, set)} takes its race and height from a template but names none", null);
                k = t; continue;
            }
            return (n.N, n.P, k, null, null);
        }
    }

    /// <summary>How many different NPCs a levelled list is followed to, how many records are looked at on the way to them and their bodies, and how many lists deep; past any of them what it can place is said not to
    /// have been read, each for its own reason.</summary>
    public const int MostPossibleNpcs = 500, MostPossibleSteps = 5_000, MostListsDeep = 100;

    string ListName(FormKey k, PluginSet set) => Last(_leveledNpcs.GetValueOrDefault(k), x => x.P, set, out var l) && l.EditorId is { } e ? $"{e} ({k})" : k.ToString();

    /// <summary>Every NPC the levelled list <paramref name="list"/> can put where <paramref name="actor"/> stands, through the lists it names: the different bodies among them, each with the NPCs that have
    /// it, and the NPCs that can have the body of a creature or mannequin. Why (one sentence) where one of them was not read: then nothing is said of the others either, since the game may pick that one.</summary>
    (AccessPossibleNpcs? Npcs, bool AnyCreature, string? Why) PossibleFrom(PlacedRef actor, FormKey list, AccessActorTie tie, PluginSet set, ICollection<NpcTraits>? met = null)
    {
        string first = ListName(list, set); int steps = 0;
        string? Step(int deep) => ++steps > MostPossibleSteps ? $"The NPCs the levelled list {first} can place are reached through more than {MostPossibleSteps:N0} records, more than this check looks through"
            : deep > MostListsDeep ? $"The levelled list {first} names lists more than {MostListsDeep} deep, deeper than this check looks" : null;
        string Circle(FormKey l) => $"The levelled list {first} leads through {ListName(l, set)} back to {ListName(l, set)} in a circle, so what it can place there is not known";
        // the NPC records a list names, through its lists, in form key order. A list met again on the way down from itself is a circle, whose NPCs are not known; one two lists name is looked through once
        string? Flat(FormKey l, SortedDictionary<string, FormKey> npcs, HashSet<FormKey> path, HashSet<FormKey> done)
        {
            if (path.Contains(l)) return Circle(l);
            if (!done.Add(l)) return null;
            if (!Last(_leveledNpcs.GetValueOrDefault(l), x => x.P, set, out var v)) return $"The levelled list {first} names the list {l}, which no plugin of this load order defines";
            if (v.Deleted) return $"The levelled list {ListName(l, set)} is deleted by {Names[v.P]}, so what the game takes from it is not known";
            path.Add(l);
            foreach (var entry in v.Entries)
            {
                if (Step(path.Count) is { } far) return far;
                if (entry is not { } k) return $"The levelled list {ListName(l, set)} has an entry that names no NPC, so what the game takes from it is not known";
                if (Last(_leveledNpcs.GetValueOrDefault(k), x => x.P, set, out _)) { if (Flat(k, npcs, path, done) is { } why) return why; continue; }
                if (!Last(_npcTraits.GetValueOrDefault(k), x => x.P, set, out var n) || n.N.Deleted) return $"The levelled list {ListName(l, set)} can place {k}, which no plugin of this load order defines";
                npcs[k.ToString()] = k;
                if (npcs.Count > MostPossibleNpcs) return $"The levelled list {first} can place more than {MostPossibleNpcs:N0} NPCs, more than this check looks through";
            }
            path.Remove(l);
            return null;
        }
        // the records that state the body of one of them: its own, its template's, or each of a list's
        string? Stated(FormKey npc, HashSet<FormKey> path, HashSet<FormKey> done, Dictionary<FormKey, (NpcTraits N, int P)> into)
        {
            if (Step(path.Count) is { } far) return far;
            var (n, p, k, why, next) = TraitsFrom(npc, $"that the levelled list {first} can place", set);
            if (next is not { } l) { if (why is null) into[k] = (n!, p); return why; }
            if (path.Contains(l)) return Circle(l);
            if (!done.Add(l)) return null;
            var more = new SortedDictionary<string, FormKey>(StringComparer.Ordinal);
            if (Flat(l, more, [], []) is { } gap) return gap;
            if (more.Count == 0) return $"The NPC {NpcName(npc, set)} takes its race and height from the levelled list {ListName(l, set)}, which names no NPC";
            path.Add(l);
            foreach (var m in more.Values) if (Stated(m, path, done, into) is { } w) return w;
            path.Remove(l);
            return null;
        }
        var all = new SortedDictionary<string, FormKey>(StringComparer.Ordinal);
        if (Flat(list, all, [], []) is { } not) return (null, false, not);
        var bodies = new SortedDictionary<string, (AccessUseActor Body, List<int> Of)>(StringComparer.Ordinal); var apart = new List<AccessPossibleLeftOut>(); int i = -1;
        foreach (var npc in all.Values)
        {
            i++;
            var states = new Dictionary<FormKey, (NpcTraits N, int P)>();
            if (Stated(npc, [], [], states) is { } why) return (null, false, why);
            foreach (var (k, (n, p)) in states)
            {
                met?.Add(n);
                var (kind, unread) = KindOf(n, p, k, set);
                if (kind == AccessSpokenForKind.NotRead) return (null, false, unread!.TrimEnd('.'));
                if (kind != AccessSpokenForKind.Npc) { if (new AccessPossibleLeftOut(NpcName(npc, set), kind, i) is var left && !apart.Contains(left)) apart.Add(left); continue; }
                var h = HeightOf(n, p, k, actor.Scale, set);
                if (h.NotReadWhy is { } none) return (null, false, none.TrimEnd('.'));
                var body = new AccessUseActor(actor.FormKey, $"{h.RaceName ?? h.Race!.ToString()} {(n.Female ? "female" : "male")}", h.RaceHeight, h.OwnHeight, actor.Scale, tie)
                { KnownNpc = false, Body = IsChild(n, set) ? AccessNpcBodyKind.Child : AccessNpcBodyKind.Adult, Race = h.Race, RaceName = h.RaceName, Sex = h.Sex };
                string key = FormattableString.Invariant($"{h.Race} {h.Sex} {h.RaceHeight:R} {h.OwnHeight:R} {body.Body}");
                if (!bodies.TryGetValue(key, out var b)) bodies[key] = b = (body, []);
                if (!b.Of.Contains(i)) b.Of.Add(i);
            }
        }
        return (new AccessPossibleNpcs(first, all.Count, [.. bodies.Values.Select(b => new AccessPossibleBody(b.Body, b.Of))], [.. apart.OrderBy(x => x.Of).ThenBy(x => x.Kind)]), apart.Any(x => x.Kind == AccessSpokenForKind.Creature), null);
    }

    /// <summary>The least and greatest default height of <paramref name="set"/>'s playable adult races, by their winning records, or why they are not known.</summary>
    public AccessPlayableHeights PlayableHeights(PluginSet set) => AccessPlayableHeights.Of(_races.SelectMany(r => Last(r.Value, x => x.P, set, out var v) ? new[] { (r.Key, v.EditorId, Names[v.P], v.Playable, v.Child, v.Deleted, v.Male, v.Female) } : []));

    bool IsChild(NpcTraits n, PluginSet set) => Last(_races.GetValueOrDefault(n.Race), x => x.P, set, out var race) && race.Child;

    string PossibleToken(PlacedRef actor, FormKey list, PluginSet set)
    {
        var (p, _, why) = PossibleFrom(actor, list, AccessActorTie.Placed, set);
        string text = why ?? FormattableString.Invariant($"{p!.List} {p.Npcs} {string.Join(";", p.Bodies.Select(b => FormattableString.Invariant($"{b.Body.Race} {b.Body.Sex} {b.Body.RaceHeight:R} {b.Body.OwnHeight:R} {b.Body.Body} {string.Join(",", b.Of)}")))} {string.Join(";", p.LeftOut.Select(x => FormattableString.Invariant($"{x.Kind} {x.Of} {x.Name}")))}");
        return "list " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>What kind of actor a placed actor is, from its race in <paramref name="set"/>'s winning records (plan 13.70 (4)):
    /// a mannequin when the race is ManakinRace (the race Skyrim.esm gives its mannequins), a creature when the race carries no
    /// keyword named ActorTypeNPC (stateprobe's humanoid rule: a humanoid's race carries one), else an NPC. Not read, with one
    /// sentence, when the traits cannot be followed or no plugin defines the race.</summary>
    public (AccessSpokenForKind Kind, string? Why) KindOf(PlacedRef actor, PluginSet set)
    {
        var (n, np, k, why, _) = TraitsOf(actor, set);
        return why is not null ? (AccessSpokenForKind.NotRead, why + KindOpen) : KindOf(n!, np, k, set);
    }

    const string KindOpen = ", so whether it is an NPC, a creature or a mannequin is not read.";

    RaceKeyword MeaningOf(FormKey keyword, PluginSet set) => Last(_raceKeywords.GetValueOrDefault(keyword), x => x.P, set, out var v) ? v.Meaning : RaceKeyword.Other;

    (AccessSpokenForKind Kind, string? Why) KindOf(NpcTraits n, int np, FormKey k, PluginSet set)
    {
        const string end = KindOpen;
        if (n.Race.IsNull) return (AccessSpokenForKind.NotRead, $"The NPC {n.EditorId ?? k.ToString()} ({k}) from {Names[np]} names no race{end}");
        if (!Last(_races.GetValueOrDefault(n.Race), x => x.P, set, out var race) || race.Deleted)
            return (AccessSpokenForKind.NotRead, $"No plugin of this load order defines the race {n.Race} of the NPC {n.EditorId ?? k.ToString()} ({k}) from {Names[np]}{end}");
        if (string.Equals(race.EditorId, "ManakinRace", StringComparison.OrdinalIgnoreCase)) return (AccessSpokenForKind.Mannequin, null);
        return (race.Keywords.Any(x => MeaningOf(x, set) == RaceKeyword.Person) ? AccessSpokenForKind.Npc : AccessSpokenForKind.Creature, null);
    }

    /// <summary>The placed NPC record's own flag "starts dead" (Mutagen's PlacedNpc.MajorFlag.StartsDead).</summary>
    const uint StartsDeadFlag = (uint)PlacedNpc.MajorFlag.StartsDead;

    /// <summary>One placed actor a use speaks for, with its kind, its heights and its body (<paramref name="why"/>: what keeps
    /// it from being read whatever its records say).</summary>
    public AccessSpokenFor Spoken(PlacedRef r, string tie, AccessActorTie by, PluginSet set, string? why = null)
    {
        var (kind, kwhy) = KindOf(r, set);
        if (why is not null) (kind, kwhy) = (AccessSpokenForKind.NotRead, why);
        // a placed body that starts dead uses nothing, whatever else its records say or leave open
        if ((r.RecordFlags & StartsDeadFlag) != 0) (kind, kwhy) = (AccessSpokenForKind.StartsDead, null);
        var (n, _, _, _, list) = TraitsOf(r, set);
        bool child = n is not null && IsChild(n, set);
        // the game picks its NPC from a list: every NPC it can pick is asked about, and one nothing but animals and monsters is on is an animal or monster
        AccessPossibleNpcs? possible = null; string? listWhy = null; bool orMannequin = false;
        if (list is { } from && kind == AccessSpokenForKind.NotRead && why is null)
        {
            (possible, bool creature, listWhy) = PossibleFrom(r, from, by, set);
            if (possible is { Bodies.Count: 0, Npcs: > 0 }) (orMannequin, kind, kwhy, possible) = (creature && possible.LeftOut.Any(x => x.Kind == AccessSpokenForKind.Mannequin), creature ? AccessSpokenForKind.Creature : AccessSpokenForKind.Mannequin, null, null);
            else if (possible is not null) (kind, kwhy) = (AccessSpokenForKind.Possible, null);
            else kwhy = listWhy + KindOpen;
        }
        return new AccessSpokenFor(r.FormKey.ToString(), r.Base is { } b ? NpcName(b, set) : r.FormKey.ToString(), tie, kind, kwhy, ActorHeightOf(r, set))
        { Possible = possible, OrMannequin = orMannequin, ListNotRead = listWhy is null ? null : listWhy + ".", TiedBy = by, Body = kind == AccessSpokenForKind.Creature ? AccessNpcBodyKind.Creature : child ? AccessNpcBodyKind.Child : AccessNpcBodyKind.Adult };
    }

    /// <summary>The actors of <paramref name="whom"/> a verdict speaks for: its NPCs, and those not read.</summary>
    static IReadOnlyList<AccessUseActor> ForCheck(AccessSpeaksFor whom) =>
        whom.Actors.Where(a => a.Kind is AccessSpokenForKind.Npc or AccessSpokenForKind.NotRead or AccessSpokenForKind.Possible).Select(a => a.ForCheck()).ToList();

    /// <summary>The actors <paramref name="use"/> speaks for in this order, read as <see cref="Population"/> reads them for a use it
    /// lists itself; <paramref name="view"/> is the room its target stands in here (null: the target is not in it).</summary>
    public IReadOnlyList<AccessUseActor>? ActorsOf(AccessCandidateUse use, View view,
        IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> named)
    {
        if (use.Use.Kind != AccessCheckKind.NpcAccess || !FormKey.TryFactory(use.Use.Target, out var target) || view.Of(target) is not { } at) return null;
        if (use.Use.ActorOrClass == AccessActors.NpcsInRoom) return ForCheck(SpeaksFor(view, at, named.GetValueOrDefault(target)));
        return FormKey.TryFactory(use.Use.ActorOrClass, out var actor) ? [NamedActor(actor, use.OriginName ?? "the use", view.Set)] : null;
    }

    /// <summary>The rooms whose uses speak for an NPC that has another body here than in <paramref name="other"/> (its race's or its own
    /// height, its scale, a child or an adult, an NPC or not): the room it stands in, and the rooms of what its NPC or a faction with other bodies in it owns. An actor
    /// only one of the two orders places is no change of a body.</summary>
    public IReadOnlySet<FormKey> RoomsWhereBodiesDiffer(AccessOrderRead other)
    {
        var res = new HashSet<FormKey>(); var npcs = new HashSet<FormKey>();
        var theirs = other.PlacedActors(other.Combined);
        foreach (var (k, r) in PlacedActors(Combined))
        {
            if (!theirs.TryGetValue(k, out var t)) continue;
            var (a, b0) = (Body(r), other.Body(t));
            if (a == b0 || NotJudged(a.Item1) && NotJudged(b0.Item1)) continue;
            if (LastOf(k) is { Interior: true } l && PresenceOf(k) is var e && (e.Enabled || !e.Resolved)) res.Add(l.Cell);
            if (r.Base is { } b) npcs.Add(b);
        }
        ILookup<FormKey, PlacedRef> ByNpc(AccessOrderRead o) => o.PlacedActors(o.Combined).Values.Where(r => r.Base is not null).OrderBy(r => r.FormKey.ToString(), StringComparer.Ordinal).ToLookup(r => r.Base!.Value);
        var (here, there) = (ByNpc(this), ByNpc(other)); var asks = new Dictionary<FormKey, bool>();
        // an NPC that owns something asks for its room by its own body, placed or not
        bool AsksOtherwise(FormKey owner) => asks.TryGetValue(owner, out var known) ? known
            : asks[owner] = _npcTraits.ContainsKey(owner) && other._npcTraits.ContainsKey(owner) && OwnerKey(owner, here) != other.OwnerKey(owner, there);
        foreach (var ((p, reference), (owner, rank)) in _owners)
            if (LastOf(reference) is { Interior: true } l && l.P == p && !res.Contains(l.Cell)
                && (npcs.Contains(owner) || AsksOtherwise(owner) || (_factions.ContainsKey(owner) || other._factions.ContainsKey(owner)) && FactionMembers(owner, rank, Combined).BodiesKey != other.FactionMembers(owner, rank, other.Combined).BodiesKey)) res.Add(l.Cell);
        return res;

        static bool NotJudged(AccessSpokenForKind kind) => kind is AccessSpokenForKind.Creature or AccessSpokenForKind.Mannequin;
    }

    /// <summary>A placed actor's body as a use's verdict takes it: its kind, its race's and its own height, its scale.</summary>
    (AccessSpokenForKind, AccessNpcBodyKind, float?, float?, float, bool, string?) Body(PlacedRef r)
    {
        var a = Spoken(r, "", AccessActorTie.Placed, Combined); var c = a.ForCheck();
        return (a.Kind, c.Body, c.RaceHeight, c.OwnHeight, c.PlacedScale, c.NotReadWhy is null, a.Height?.Possible);
    }

    /// <summary>The one actor a named use speaks for, wherever it is placed.</summary>
    AccessUseActor NamedActor(FormKey actor, string origin, PluginSet set) =>
        PlacedActors(set).TryGetValue(actor, out var r) ? Spoken(r, origin, AccessActorTie.Named, set).ForCheck() with { PresenceUnread = !PresenceOf(actor).Resolved }
            : new AccessUseActor(actor, actor.ToString(), null, null, 1, AccessActorTie.Named)
              { NotReadWhy = $"No plugin of this load order places the actor {actor} that {origin} names, so its height is not read." };

    /// <summary>Whom a use by the room's NPCs of <paramref name="target"/> speaks for in <paramref name="view"/> (plan 13.70 (3),
    /// (4)): the actors placed in the room and there when it loads, the actors of the NPC that owns the target (its own owner
    /// record), and every actor a package or quest alias names for it (<paramref name="names"/>), each read from its own
    /// records wherever it is placed, with its kind and heights. A faction that owns the target is one entry, with its members' bodies
    /// (<see cref="FactionMembers"/>). An owner no plugin defines and an actor whose
    /// presence rests on an enable chain not read to the end are listed as not read, each with one sentence.</summary>
    public AccessSpeaksFor SpeaksFor(View view, ViewRef target, IEnumerable<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>? names)
    {
        var set = view.Set;
        var found = new SortedDictionary<string, (PlacedRef? R, List<string> Ties, string? Why, string? Name)>(StringComparer.Ordinal);
        void Tie(string key, PlacedRef? r, string tie, string? why = null, string? name = null)
        {
            if (!found.TryGetValue(key, out var e)) found[key] = e = (r, new List<string>(), why, name);
            if (!e.Ties.Contains(tie)) e.Ties.Add(tie);
        }
        foreach (var a in view.Refs.Where(r => r.Ref.RecordType == "PlacedNpc"))
        {
            if (!a.Presence.Resolved)
                Tie(a.Ref.FormKey.ToString(), a.Ref, "placed in the room",
                    $"Whether {(a.Ref.Base is { } b ? NpcName(b, set) : a.Ref.FormKey.ToString())} ({a.Ref.FormKey}) is in the room when it loads rests on an enable chain not read to the end, so whether this use speaks for it is not read.");
            else if (a.Presence.Enabled) Tie(a.Ref.FormKey.ToString(), a.Ref, "placed in the room");
        }
        var placed = PlacedActors(set);
        string targetName = $"{target.Base?.EditorId ?? target.Ref.FormKey.ToString()} ({target.Ref.FormKey})"; AccessSpokenFor? unplaced = null;
        AccessFactionMembers? members = null;
        if (_owners.TryGetValue((target.P, target.Ref.FormKey), out var owned))
        {
            var owner = owned.By;
            if (Last(_npcTraits.GetValueOrDefault(owner), x => x.P, set, out _))
            {
                var stands = placed.Values.Where(r => r.Base == owner).ToList();
                foreach (var r in stands) Tie(r.FormKey.ToString(), r, "owner of the target");
                // an owner no plugin places has no start: it is listed by its own record, which says what room it asks for
                if (stands.Count == 0) unplaced = new AccessSpokenFor(owner.ToString(), NpcName(owner, set), "owner of the target", AccessSpokenForKind.Npc, null, null) { TiedBy = AccessActorTie.Named, Owner = true, AsOwner = OwnerBody(Unplaced(owner), targetName, set) };
            }
            else if (_factions.TryGetValue(owner, out var fe))
            {
                members = FactionMembers(owner, owned.Rank, set);
                Tie("faction " + owner, null, "owner of the target", members.Gap is { } gap ? $"{targetName} is owned by the faction {fe ?? owner.ToString()} ({owner}): {gap}." : null, FactionName(owner));
            }
            else
                Tie("owner " + owner, null, "owner of the target",
                    $"{targetName} is owned by {owner}, which no plugin of this load order defines as an NPC or a faction, so whom this use speaks for as its owner is not read.",
                    $"the owner {owner}");
        }
        foreach (var n in names ?? [])
            if (n.Actor is { } act && placed.TryGetValue(act, out var r)) Tie(act.ToString(), r, n.Origin);
        var list = new List<AccessSpokenFor>();
        foreach (var (key, (r, ties, why, label)) in found)
        {
            string tie = string.Join("; ", ties);
            if (r is null) { list.Add(new AccessSpokenFor("-", label ?? key, tie, AccessSpokenForKind.NotRead, why, null) { TiedBy = AccessActorTie.Named, Faction = key.StartsWith("faction ", StringComparison.Ordinal), Members = key.StartsWith("faction ", StringComparison.Ordinal) ? members : null }); continue; }
            var namedBy = ties.Where(t => t is not ("placed in the room" or "owner of the target")).ToList();
            list.Add(Spoken(r, tie, ties.Contains("placed in the room") ? AccessActorTie.Placed : AccessActorTie.Named, set, why) with
            {
                Owner = ties.Contains("owner of the target"), AsOwner = ties.Contains("owner of the target") ? OwnerBody(r, targetName, set) : null, NamedBy = namedBy.Count == 0 ? null : string.Join(" and ", namedBy),
                StartsIn = LastOf(r.FormKey) is not { } at ? null : at.Interior ? $"{CellEditorId(at.Cell) ?? at.Cell.ToString()} ({at.Cell})" : "the outdoors",
                OutdoorCell = LastOf(r.FormKey) is { Interior: false } outside ? outside.Cell.ToString() : null,
            });
        }
        if (unplaced is not null) list.Add(unplaced);
        return new AccessSpeaksFor(list);
    }

    /// <summary>A placed actor's heights in this order (null: no plugin places it, or its last version is removed).</summary>
    public AccessActorHeight? PlacedActorHeight(FormKey actor) => PlacedActors(Combined).TryGetValue(actor, out var r) ? ActorHeightOf(r, Combined) : null;

    readonly Dictionary<string, Dictionary<FormKey, PlacedRef>> _placedBySet = new(StringComparer.Ordinal);

    /// <summary>Every placed actor's winning record in <paramref name="set"/> (wherever it stands; removed ones left out).</summary>
    Dictionary<FormKey, PlacedRef> PlacedActors(PluginSet set)
    {
        lock (_placedBySet)
        {
            if (_placedBySet.TryGetValue(set.Key, out var d)) return d;
            d = new();
            foreach (var (k, l) in _actors)
                if (Last(l, x => x.P, set, out var v) && !v.Removed && v.R is { } r) d[k] = r;
            return _placedBySet[set.Key] = d;
        }
    }

    /// <summary>What the scene reads of a model's bytes: every collision body's triangles on its layer (phantoms left out: they
    /// stop nothing), the furniture entries (MeshAnchor), whether every solid body was read in full (NifGeometry), and the
    /// sha-256 of the bytes. Null facts with the reason when NifGeometry cannot read the file.</summary>
    public static AccessShapeRead ReadShape(string path, byte[]? bytes, string? provider)
    {
        if (bytes is null) return new AccessShapeRead(path, provider, null, null, "no file of this path is in the load order");
        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var outcome = NifGeometry.Measure(bytes, includeTriangles: true);
        if (outcome.Model is not { } m) return new AccessShapeRead(path, provider, sha, null, $"the model could not be read ({outcome.Error ?? outcome.FailureKind.ToString()})");
        var tris = new List<AccessTriangle>();
        if (m.CollisionSoup is { } soup && m.CollisionBodies is { } bodies)
            foreach (var b in bodies)
            {
                if (!b.Solid) continue;
                for (int k = b.IndexStart; k + 2 < b.IndexStart + b.IndexCount; k += 3)
                    tris.Add(new AccessTriangle(soup.Vertices[soup.Indices[k]], soup.Vertices[soup.Indices[k + 1]], soup.Vertices[soup.Indices[k + 2]], b.Layer));
            }
        IReadOnlyList<FurnitureEntry> entries;
        try { entries = MeshAnchor.FurnitureEntries(bytes); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return new AccessShapeRead(path, provider, sha, null, $"the furniture markers could not be read ({ex.Message})"); }
        bool complete = m.CollisionBodies is null ? !m.HasCollision : m.CollisionComplete; // no collision at all is complete: nothing solid
        return new AccessShapeRead(path, provider, sha, new AccessMeshFacts([], tris, entries, complete, provider ?? "unknown")
            { BodyFilters = m.CollisionBodies?.Any(b => b is { Solid: true, Filter: > 0 }) == true ? [.. m.CollisionBodies.Where(b => b.Solid).Select(b => $"{b.Layer} {b.Filter:X8}")] : null }, null);
    }
}
