using Mutagen.Bethesda.Plugins;

// B29: what the navcut boxes in the target's cells did, each box counted once. A box can reach into several target cells
// (NavcutReach), and what it does can differ from cell to cell; it is counted by what it did anywhere: it cut walkable ground
// in some cell, else it stood over no walkable ground in a cell with a navmesh, else it stood only in cells without one. Not
// present and not modelled are the box's own, the same in every cell. The triangles it removed are summed over every cell.
sealed class NavcutTally
{
    public enum Outcome { NotPresent, NotModelled, NoNavmesh, NoCross, Cut }

    readonly Dictionary<FormKey, Outcome> _best = new();
    readonly Dictionary<FormKey, int> _tris = new();
    readonly List<(string Cell, FormKey Box, int Tris)> _cuts = new();

    /// <summary>What a box did in one cell; for <see cref="Outcome.Cut"/>, how many triangles it removed there.</summary>
    public void Note(string cell, FormKey box, Outcome outcome, int tris = 0)
    {
        if (!_best.TryGetValue(box, out var had) || outcome > had) _best[box] = outcome;
        if (outcome == Outcome.Cut)
        {
            _tris[box] = _tris.GetValueOrDefault(box) + tris;
            _cuts.Add((cell, box, tris));
        }
    }

    /// <summary>Whether a box cut walkable ground in some cell noted so far.</summary>
    public bool Cuts(FormKey box) => _best.TryGetValue(box, out var o) && o == Outcome.Cut;

    /// <summary>How many boxes did this, each counted once by what it did anywhere.</summary>
    public int Count(Outcome outcome) => _best.Values.Count(o => o == outcome);

    public int Boxes => _best.Count;

    /// <summary>Navmesh triangles removed, summed over every cell and box.</summary>
    public int TrianglesRemoved => _tris.Values.Sum();

    /// <summary>Each cell a box cut, with the triangles it removed there.</summary>
    public IReadOnlyList<(string Cell, FormKey Box, int Tris)> Cuts() => _cuts;
}
