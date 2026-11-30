using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>A finite geometric read before graph traversal. Prepared vertex bounds select nearby navmesh
/// records even when filed far away; unread bounds stay in the work inventory. Only the selected cell blobs
/// are decoded, and global holders then resolve moves, deletions and duplicates. This is not an access proof.</summary>
sealed class OcclNavScope
{
    readonly WorldRead _read;
    readonly (int Plugin, int Row)[] _sections;
    readonly HashSet<FormKey> _seeds = new();
    int _next;
    internal OcclusionNavClosure Closure { get; }
    internal int SelectedSections => _sections.Length;
    internal int SectionsRead => _next;
    internal int PendingSections => _sections.Length - _next;
    internal int SeedCount => _seeds.Count;

    internal OcclNavScope(WorldRead read, FormKey world, IReadOnlySet<(int X, int Y)> squares)
        : this(new OcclusionNavDirectory(read), world, squares) { }

    internal OcclNavScope(OcclusionNavDirectory directory, FormKey world, IReadOnlySet<(int X, int Y)> squares)
    {
        if (world.IsNull || squares.Count == 0) throw new ArgumentException("A navmesh scope needs a worldspace and station squares.");
        _read = directory.Read;
        // One neighbouring grid preserves the route reader's 1-unit Near query at a cell boundary.
        // It is deliberately a conservative geometric filter, not a new walkability or reach criterion.
        var near = new HashSet<(int X, int Y)>();
        foreach (var (x, y) in squares)
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++) near.Add((checked(x + dx), checked(y + dy)));
        _sections = directory.Exterior(world)
            .Where(c => !c.Cell.NavmeshBoundsComplete || (c.Cell.NavmeshSquares is { } b
                && near.Any(g => g.X >= b.MinX && g.X <= b.MaxX && g.Y >= b.MinY && g.Y <= b.MaxY)))
            .Select(c => (c.Plugin, c.Row)).ToArray();
        Closure = new(directory, Array.Empty<FormKey>(), world, null);
    }

    internal int ReadSections(int maximum, CancellationToken cancel = default)
    {
        if (maximum <= 0) throw new ArgumentOutOfRangeException(nameof(maximum));
        int done = 0;
        while (_next < _sections.Length && done < maximum)
        {
            cancel.ThrowIfCancellationRequested();
            var (plugin, row) = _sections[_next];
            var cp = _read.PluginCellAt(plugin, row);
            var keys = cp.Navmeshes.Select(n => n.FormKey)
                .Concat(cp.DeletedNavmeshes?.Select(n => n.FormKey) ?? Array.Empty<FormKey>()).ToArray();
            Closure.AddSeeds(keys); _seeds.UnionWith(keys);
            _next++; done++;
        }
        return done;
    }

    internal int ResolveLocal(int maximum, CancellationToken cancel = default)
    {
        if (maximum <= 0) throw new ArgumentOutOfRangeException(nameof(maximum));
        int count = Math.Min(maximum, Closure.PendingRequested);
        return count == 0 ? 0 : Closure.Expand(count, cancel, preferRequested: true);
    }

    /// <summary>Completeness of the local covering-mesh population, not of every outgoing graph component.
    /// A remote unresolved branch cannot establish access; a different known branch may still prove a door path.</summary>
    internal string? LocalRefusal
    {
        get
        {
            if (PendingSections > 0) return "nearby navmesh cell sections remain unread";
            foreach (var key in _seeds.OrderBy(k => k.ToString(), StringComparer.Ordinal))
            {
                if (!Closure.Facts.TryGetValue(key, out var fact)) return $"nearby navmesh {key} has not been resolved";
                if (fact.Status is OcclusionNavStatus.Deleted or OcclusionNavStatus.OtherWorld) continue;
                if (fact.Status != OcclusionNavStatus.Known) return $"nearby navmesh {key}: {fact.Detail}";
                if (fact.Location is not { NavmeshBoundsComplete: true })
                    return $"the winning cell of navmesh {key} contains incomplete geometry bounds";
            }
            return null;
        }
    }

    /// <summary>Only complete winning geometry can participate in a demonstrated path. Unread local facts
    /// refuse the local population above; unread remote facts supply no graph node or boundary exit.</summary>
    internal IReadOnlyList<RouteNavmesh> KnownMeshes()
        => Closure.Facts.Values.Where(f => f is { Status: OcclusionNavStatus.Known, Mesh: not null,
                Location.NavmeshBoundsComplete: true })
            .OrderBy(f => f.Key.ToString(), StringComparer.Ordinal)
            .Select(f => new RouteNavmesh(f.Mesh!, f.Chain, f.Location!.Grid)).ToArray();

    internal IReadOnlySet<FormKey> KnownLocalKeys()
        => KnownMeshes().Select(n => n.Mesh.FormKey).Where(_seeds.Contains).ToHashSet();
}
