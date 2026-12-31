using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// A LOAD ORDER WITH SOME CHANGES PUT BACK (plan 2.8, 10R.7): the order as it reads when some plugins do not hold some of their
// placed references, navmeshes or base records. Walking the whole order again without those versions (Walk with a skip set)
// gives it; this gives the same reading from the walk already made: the plugins' extractions are replayed through the same
// accumulation for the named records alone, and every other record is read from the walk it came from. A test compares the two.
public sealed partial class AccessOrderRead
{
    /// <summary>What a reading made by <see cref="Undone"/> reads for itself: the versions left out, the records they are of, and
    /// those records' own replay.</summary>
    sealed record Undo(IReadOnlySet<(int P, FormKey Record)> Skip, IReadOnlySet<FormKey> Records, AccessOrderRead Own);
    readonly Undo? _undo;

    /// <summary>The walk that decides <paramref name="record"/>: this reading's own replay of it when its versions were left out.</summary>
    AccessOrderRead Of(FormKey record) => _undo is { } u && u.Records.Contains(record) ? u.Own : this;

    /// <summary>This reading (a walk, not itself an undone one) without the versions <paramref name="skip"/> names of placed
    /// references, navmeshes and base records. <paramref name="extractOf"/> gives the extractions this reading was walked from.</summary>
    public AccessOrderRead Undone(IReadOnlySet<(int P, FormKey Record)> skip, Func<int, PluginExtract> extractOf)
    {
        if (_undo is not null) throw new InvalidOperationException("A load order with changes already put back is not put back further; name every change at once.");
        var records = skip.Select(s => s.Record).ToHashSet();
        var own = new AccessOrderRead(Names, _closure, Scope);
        for (int p = 0; p < Names.Count; p++)
        {
            int at = p;
            own.Replay(p, extractOf(p).Only(records, k => skip.Contains((at, k))));
        }
        return new AccessOrderRead(this, new Undo(skip, records, own));
    }

    AccessOrderRead(AccessOrderRead walk, Undo undo) : this(walk.Names, walk._closure, walk.Scope)
    {
        _undo = undo;
        // read as the walk has them; what the named records change in them is asked of Of(record)
        _cellEdid = walk._cellEdid; _nav = walk._nav; _navLater = walk._navLater; _navGate = walk._navGate;
        _bases = walk._bases; _otherBases = walk._otherBases; _locks = walk._locks; _enable = walk._enable; _switchedBy = walk._switchedBy; _last = walk._last;
        _npcPackages = walk._npcPackages; _packages = walk._packages; _aliases = walk._aliases; _doorLast = walk._doorLast;
        _npcTraits = walk._npcTraits; _races = walk._races; _owners = walk._owners; _factions = walk._factions; _factionVersions = walk._factionVersions; _questVersions = walk._questVersions;
        _raceKeywords = walk._raceKeywords; _raceBodies = walk._raceBodies; _leveledNpcs = walk._leveledNpcs; _extLand = walk._extLand; _lockLevelNames = walk._lockLevelNames;
        // listed whole by their readers, so each holds the named records as replayed
        _links = Replaced(walk._links, undo.Own._links); _naming = Replaced(walk._naming, undo.Own._naming); _namedBy = walk._namedBy; _formLists = Replaced(walk._formLists, undo.Own._formLists);
        _npcFrom = Replaced(walk._npcFrom, undo.Own._npcFrom); _packageData = Replaced(walk._packageData, undo.Own._packageData);
        _actors = Replaced(walk._actors, undo.Own._actors); _ext = Replaced(walk._ext, undo.Own._ext); _extNav = Replaced(walk._extNav, undo.Own._extNav);
        var plugins = undo.Skip.Select(s => s.P).ToHashSet();
        _interior = new(walk._interior);
        foreach (var (cell, sightings) in walk._interior)
            if (sightings.Any(s => plugins.Contains(s.P) && Holds(s.P, s.Cp)))
                _interior[cell] = sightings.Select(s => plugins.Contains(s.P) && Holds(s.P, s.Cp) ? (s.P, PluginExtract.Without(s.Cp, k => undo.Skip.Contains((s.P, k)))) : s).ToList();

        bool Holds(int p, CellPlacements cp) => cp.Refs.Any(r => undo.Skip.Contains((p, r.FormKey))) || cp.DeletedRefs is { } d && d.Any(r => undo.Skip.Contains((p, r.FormKey)));
        Dictionary<FormKey, V> Replaced<V>(Dictionary<FormKey, V> from, Dictionary<FormKey, V> now)
        {
            if (!undo.Records.Any(k => from.ContainsKey(k) || now.ContainsKey(k))) return from;
            var res = new Dictionary<FormKey, V>(from);
            foreach (var k in undo.Records) if (now.TryGetValue(k, out var v)) res[k] = v; else res.Remove(k);
            return res;
        }
    }

    /// <summary>A record's winning version as the checks compare it: the plugin that holds it, and its content with where it stands
    /// (null: no plugin of the order places or defines it). A navmesh is looked for in the rooms <paramref name="rooms"/>.</summary>
    public (string Plugin, string Content)? Winning(RepairUnitKind kind, FormKey record, IEnumerable<FormKey> rooms)
    {
        switch (kind)
        {
            case RepairUnitKind.PlacedReference:
                return RefOf(record) is { } r ? (Names[r.P], $"{LastOf(record)?.Cell} {AccessArmCompare.RefToken(r.R, LockOf(r.P, record))}") : null;
            case RepairUnitKind.BaseRecord:
                return BaseLastOf(record) is { } b ? (Names[b.P], AccessArmCompare.BaseToken(b.B)) : null;
            case RepairUnitKind.NavmeshRecord:
                foreach (var cell in rooms)
                    if (ViewOf(cell, Combined, matchLinks: false).Nav is { } nav && nav.Geo.TryGetValue(record.ToString(), out var g))
                        return (Names[nav.Map[record.ToString()]], $"{cell} {NavToken(g)}");
                return null;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, "a kind of change that is not a record");
        }
    }

    /// <summary>The interior rooms, of those whose navmeshes were read, in which a plugin of this order files <paramref name="navmesh"/>.</summary>
    public IReadOnlyList<FormKey> RoomsOfNavmesh(FormKey navmesh) { lock (_navGate) return _nav.CellsHolding(navmesh); }
}
