using System.Collections.ObjectModel;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

public enum OcclusionNavStatus { Known, Deleted, OtherWorld, Missing, Unread, Duplicate }

/// <summary>A current navmesh fact, not a reachability verdict. Missing/unread records are not graph boundaries.</summary>
public sealed record OcclusionNavFact(FormKey Key, OcclusionNavStatus Status, NavmeshGeometry? Mesh,
    IReadOnlyList<string> Chain, WorldPluginCell? Location, string Detail);

/// <summary>Incremental winning-navmesh closure. A caller may stop after the graph owner demonstrates the
/// requested door connection; it need not finish the entire connected world. Exhaustion without a door is
/// still not a proof of global inaccessibility. Traversability remains NavGraph's decision.</summary>
public sealed class OcclusionNavClosure
{
    readonly Func<FormKey, OcclusionNavFact> _lookup;
    readonly Action? _confirm;
    static readonly IComparer<FormKey> KeyOrder = Comparer<FormKey>.Create((a, b) => StringComparer.Ordinal.Compare(a.ToString(), b.ToString()));
    readonly SortedSet<FormKey> _pending = new(KeyOrder), _requested = new(KeyOrder);
    readonly Dictionary<FormKey, OcclusionNavFact> _facts = new();
    readonly ReadOnlyDictionary<FormKey, OcclusionNavFact> _view;
    public IReadOnlyDictionary<FormKey, OcclusionNavFact> Facts => _view;
    public int Pending => _pending.Count;
    public int PendingRequested => _requested.Count;
    public int Lookups { get; private set; }
    public int CellSections { get; private set; }
    public string Identity { get; }

    /// <summary>A finite request over a fixed source. The source identity must describe the actual snapshot;
    /// seeds and camera policy are separate parts of any run/resume identity.</summary>
    public OcclusionNavClosure(string identity, IEnumerable<FormKey> seeds, Func<FormKey, OcclusionNavFact> lookup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        Identity = identity; _lookup = lookup ?? throw new ArgumentNullException(nameof(lookup));
        _view = new(_facts);
        AddSeeds(seeds);
    }

    /// <summary>Read only the cells holding requested winning records. Global holders preserve moves,
    /// header deletions and the complete plugin chain, including winners outside the requested world.</summary>
    public OcclusionNavClosure(WorldRead read, FormKey worldspace, IEnumerable<FormKey> seeds)
        : this(read, seeds, worldspace, null) { }

    /// <summary>Resolve within exactly one exterior worldspace or one interior cell. A caller's
    /// own/combined plugin view is the WorldRead supplied here; holders and source identity are
    /// therefore resolved by the same reader as every other fact in that view.</summary>
    public OcclusionNavClosure(WorldRead read, IEnumerable<FormKey> seeds, FormKey? worldspace, FormKey? interiorCell)
        : this(new OcclusionNavDirectory(read), seeds, worldspace, interiorCell) { }

    /// <summary>Share only immutable addresses. Each closure owns its requested keys, decoded sections and traversal.</summary>
    public OcclusionNavClosure(OcclusionNavDirectory directory, IEnumerable<FormKey> seeds, FormKey? worldspace, FormKey? interiorCell)
        : this(directory.Read.Identity + "; nav domain " + (interiorCell is { } cell ? "interior " + cell : "world " + worldspace),
            seeds, _ => throw new InvalidOperationException())
    {
        if ((worldspace is null) == (interiorCell is null) || worldspace is { IsNull: true } || interiorCell is { IsNull: true })
            throw new ArgumentException("A navmesh closure needs exactly one non-null worldspace or interior cell.");
        var read = directory.Read;
        var sections = new Dictionary<(int Plugin, int Row), CellPlacements>();
        CellPlacements Section(int plugin, int row)
        {
            if (sections.TryGetValue((plugin, row), out var cp)) return cp;
            cp = read.PluginCellAt(plugin, row);
            sections.Add((plugin, row), cp); CellSections++;
            return cp;
        }
        _lookup = key =>
        {
            var holders = read.NavmeshHolders(key);
            var chain = holders.Select(h => read.PluginNames[h.Plugin]).ToArray();
            OcclusionNavFact No(OcclusionNavStatus status, string detail, WorldPluginCell? location = null)
                => new(key, status, null, chain, location, detail);
            if (holders.Count == 0) return No(OcclusionNavStatus.Missing, "no plugin holds this navmesh");
            var winner = holders[^1];
            if (winner.Duplicate) return No(OcclusionNavStatus.Duplicate, "the winning plugin holds duplicate navmesh records");
            var candidates = directory.Rows(winner.Plugin, winner.Cell);
            if (candidates.Count != 1)
                return No(OcclusionNavStatus.Unread, "the winning navmesh has no unique cell section");
            int row = candidates[0];
            var location = directory.Cell(winner.Plugin, row);
            var cp = Section(winner.Plugin, row);
            var meshes = cp.Navmeshes.Where(n => n.FormKey == key).ToArray();
            var headers = cp.DeletedNavmeshes?.Where(n => n.FormKey == key).ToArray() ?? Array.Empty<DeletedNavmesh>();
            if (meshes.Length + headers.Length != 1)
                return No(meshes.Length + headers.Length > 1 ? OcclusionNavStatus.Duplicate : OcclusionNavStatus.Unread,
                    "the winning section does not contain exactly one navmesh record", location);
            if (winner.Deleted || (meshes.Length == 1 && meshes[0].Deleted) || (headers.Length == 1 && headers[0].FlaggedDeleted))
                return No(OcclusionNavStatus.Deleted, "the winning record is deleted", location);
            if (headers.Length > 0) return No(OcclusionNavStatus.Unread, "the undeleted winning record has no geometry", location);
            bool inDomain = interiorCell is { } inside ? location.Interior && location.Cell == inside
                : !location.Interior && location.Worldspace == worldspace;
            if (!inDomain)
                return No(OcclusionNavStatus.OtherWorld, interiorCell is not null
                    ? "the winner is outside the requested interior cell" : "the winner is outside the requested exterior worldspace", location);
            var mesh = meshes[0];
            if (mesh.EdgeLinks is null || mesh.DoorTriangles is null)
                return No(OcclusionNavStatus.Unread, "the winning geometry lacks its link or door inventory", location);
            return new(key, OcclusionNavStatus.Known, mesh, chain, location, "winning record read");
        };
        _confirm = read.ConfirmUnchanged;
    }

    public void AddSeeds(IEnumerable<FormKey> seeds)
    {
        foreach (var key in seeds)
        {
            if (key.IsNull) throw new ArgumentException("A navmesh seed cannot be Null.", nameof(seeds));
            if (!_facts.ContainsKey(key)) { _pending.Add(key); _requested.Add(key); }
        }
    }

    /// <summary>Resolve at most maxRecords keys. Cancellation or a source exception leaves the current key
    /// pending, never committed as an empty graph. Each known record adds its stated outgoing mesh links;
    /// missing targets are retained, and cycles/duplicate links resolve only once. preferRequested resolves
    /// explicit local seeds before chasing remote links, so a long remote branch cannot starve local coverage.
    /// Pass at most PendingRequested to finish only that population, without starting remote traversal.</summary>
    public int Expand(int maxRecords, CancellationToken cancel = default, bool preferRequested = false)
    {
        if (maxRecords <= 0) throw new ArgumentOutOfRangeException(nameof(maxRecords));
        int done = 0;
        while (done < maxRecords && _pending.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            var key = preferRequested && _requested.Count > 0 ? _requested.Min : _pending.Min;
            var fact = _lookup(key);
            if (fact.Key != key || (fact.Status == OcclusionNavStatus.Known && (fact.Mesh is null || fact.Mesh.FormKey != key || fact.Mesh.Deleted)))
                throw new InvalidDataException("The navmesh source returned facts for another key or invalid winning geometry.");
            // Detach even an in-memory source's mutable arrays. A retained graph must not change below its caller.
            if (fact.Mesh is { } m) fact = fact with { Mesh = m with {
                Vertices = Array.AsReadOnly(m.Vertices.ToArray()), Triangles = Array.AsReadOnly(m.Triangles.ToArray()),
                EdgeLinks = m.EdgeLinks is null ? null : Array.AsReadOnly(m.EdgeLinks.ToArray()),
                DoorTriangles = m.DoorTriangles is null ? null : Array.AsReadOnly(m.DoorTriangles.ToArray()) } };
            fact = fact with { Chain = Array.AsReadOnly(fact.Chain.ToArray()) };
            _facts.Add(key, fact); _pending.Remove(key); _requested.Remove(key); Lookups++; done++;
            if (fact.Status == OcclusionNavStatus.Known && fact.Mesh?.EdgeLinks is { } links)
                foreach (var link in links)
                    if (!link.Mesh.IsNull && !_facts.ContainsKey(link.Mesh)) _pending.Add(link.Mesh);
        }
        return done;
    }

    /// <summary>Before publishing/reusing proof from a WorldRead source, confirm that its plugin bytes
    /// still match. A synthetic source has no disk identity to recheck.</summary>
    public void ConfirmUnchanged() => _confirm?.Invoke();
}
