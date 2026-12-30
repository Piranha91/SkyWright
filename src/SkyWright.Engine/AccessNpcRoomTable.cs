using System.Collections;

namespace SkyWright.Engine;

// THE ROOM TABLE (plan 13.167 step 1, 13.168): one room of one setup for one body and one set of rules. Each sample's moves are
// worked out once and kept as an array that keeps their direction. While they are worked out the samples are grouped into
// pieces: two samples are in one piece when each is reached from the other. What a start reaches is then the pieces its own pieces
// lead to, so a use is answered by looking up the pieces its places lie in, for each start apart.
//
// Pieces are found by Tarjan's method (one pass over the moves), from the starts asked for and no farther: ground no start leads
// to is never tested. A piece is numbered after every piece it leads to, and ground already grouped never gains a move, so a
// start asked for later only adds pieces after the ones already there.
//
// Walking ground too thin for the raster is entered and left through one node per strip: every sample that steps into the strip
// leads to that node, and the node to every sample the strip leads out to. The samples reached are those of the direct moves.

/// <summary>The moves and pieces of one room for one body under one set of rules (see the file's head).</summary>
internal sealed class AccessNpcRoomTable(int samples, int strips)
{
    readonly int[]?[] _out = new int[]?[samples + strips];
    readonly int[] _piece = Enumerable.Repeat(-1, samples + strips).ToArray();
    readonly int[] _index = new int[samples + strips], _low = new int[samples + strips];
    readonly List<int[]> _members = new();
    readonly List<int[]> _next = new();
    readonly List<float[]?> _heights = new();
    readonly Dictionary<string, AccessNpcReach> _reaches = new(StringComparer.Ordinal);

    /// <summary>The ground some pieces hold, one object per set of pieces (what is worked out about a reach is kept by it).</summary>
    internal AccessNpcReach Of(bool[] has)
    {
        int end = has.Length; while (end > 0 && !has[end - 1]) end--;
        var key = new char[(end + 15) / 16];
        for (int p = 0; p < end; p++) if (has[p]) key[p / 16] |= (char)(1 << p % 16);
        var name = new string(key);
        return _reaches.TryGetValue(name, out var hit) ? hit : _reaches[name] = new AccessNpcReach(this, has);
    }

    /// <summary>The moves out of one node, worked out by <paramref name="movesOf"/> where they are not known yet; the node is grouped by no one for it.</summary>
    internal int[] MovesFrom(int node, Func<int, int[]> movesOf) => _out[node] ??= movesOf(node);

    public int Samples => samples;
    /// <summary>The pieces that hold a sample (a strip's own node is counted by none).</summary>
    public int Pieces { get; private set; }
    public int SamplesGrouped { get; private set; }
    /// <summary>The moves kept, each in its own direction (into and out of a strip's node counted once each).</summary>
    public long Moves { get; private set; }

    internal long HeldBytes => (samples + strips) * 20L + Moves * 4 + _reaches.Count * (64L + _members.Count) + _members.Count * 96L;
    internal int PieceOf(int sample) => _piece[sample];
    internal int Numbered => _members.Count;
    internal IReadOnlyList<int> MembersOf(int piece) => _members[piece];

    /// <summary>The ground reached from <paramref name="starts"/> (samples the body may stand on), the moves out of a node worked
    /// out by <paramref name="movesOf"/> where they are not known yet.</summary>
    public AccessNpcReach From(IEnumerable<int> starts, Func<int, int[]> movesOf)
    {
        var from = new HashSet<int>();
        foreach (var s in starts) { Group(s, movesOf); from.Add(_piece[s]); }
        var has = new bool[_members.Count];
        foreach (var p in from) has[p] = true;
        // a piece leads only to pieces with a lower number
        for (int p = has.Length - 1; p >= 0; p--) if (has[p]) foreach (var n in _next[p]) has[n] = true;
        return Of(has);
    }

    /// <summary>Of <paramref name="reach"/>, the ground from which one of <paramref name="goal"/> is reached, each move taken in its
    /// own direction.</summary>
    public AccessNpcReach LeadingTo(AccessNpcReach reach, IEnumerable<int> goal)
    {
        var has = new bool[_members.Count];
        foreach (var g in goal) if (reach.Contains(g)) has[_piece[g]] = true;
        for (int p = 0; p < has.Length; p++) has[p] = reach.Holds(p) && (has[p] || _next[p].Any(n => has[n]));
        return Of(has);
    }

    /// <summary>The moves out of a node, worked out by <paramref name="movesOf"/> where they are not known yet.</summary>
    internal int[] Out(int node, Func<int, int[]> movesOf) => _out[node] ??= movesOf(node);

    void Group(int root, Func<int, int[]> movesOf)
    {
        if (_piece[root] >= 0) return;
        var open = new Stack<int>(); var path = new Stack<(int Node, int At)>(); int count = 0;
        void Open(int v) { _index[v] = _low[v] = ++count; open.Push(v); _out[v] ??= movesOf(v); path.Push((v, 0)); }
        try
        {
            Open(root);
            while (path.Count > 0)
            {
                var (v, at) = path.Pop();
                var to = _out[v]!;
                for (; at < to.Length; at++)
                {
                    int w = to[at];
                    if (_piece[w] >= 0) continue;
                    if (_index[w] == 0) break;
                    _low[v] = Math.Min(_low[v], _low[w]);
                }
                if (at < to.Length) { path.Push((v, at)); Open(to[at]); continue; }
                if (_low[v] != _index[v]) continue;
                var nodes = new List<int>();
                int x; do { x = open.Pop(); nodes.Add(x); _piece[x] = _members.Count; } while (x != v);
                var next = new HashSet<int>();
                foreach (var n in nodes) { Moves += _out[n]!.Length; foreach (var w in _out[n]!) if (_piece[w] != _members.Count) next.Add(_piece[w]); }
                var here = nodes.Where(n => n < samples).Order().ToArray();
                if (here.Length > 0) Pieces++;
                SamplesGrouped += here.Length;
                _members.Add(here); _next.Add([.. next]); _heights.Add(null);
            }
        }
        finally
        {
            // a walk the run's budget stopped leaves nothing half grouped behind
            foreach (var v in open) { _index[v] = _low[v] = 0; }
        }
    }

    /// <summary>Whether a piece holds a sample within <paramref name="window"/> of height <paramref name="z"/>.</summary>
    internal bool AtHeight(int piece, float z, float window, IReadOnlyList<AccessGroundSample> at)
    {
        var h = _heights[piece] ??= [.. _members[piece].Select(k => at[k].P.Z).Order()];
        if (h.Length == 0) return false;
        int lo = Array.BinarySearch(h, z); if (lo < 0) lo = ~lo;
        return lo < h.Length && MathF.Abs(h[lo] - z) <= window || lo > 0 && MathF.Abs(h[lo - 1] - z) <= window;
    }
}

/// <summary>The walking ground one start (or several) reaches: the samples of some pieces of a room table. Whether it holds a sample
/// is a look-up of the sample's piece.</summary>
internal sealed class AccessNpcReach : IReadOnlySet<int>
{
    readonly bool[] _has;
    internal AccessNpcRoomTable Table { get; }

    internal AccessNpcReach(AccessNpcRoomTable table, bool[] has)
    {
        Table = table; _has = has;
        for (int p = 0; p < has.Length; p++) if (has[p]) Count += table.MembersOf(p).Count;
    }

    internal bool Holds(int piece) => piece >= 0 && piece < _has.Length && _has[piece];
    public int Count { get; }
    public bool Contains(int sample) => Holds(Table.PieceOf(sample));

    /// <summary>Whether it holds a sample within <paramref name="window"/> of height <paramref name="z"/>, anywhere in the room.</summary>
    internal bool AtHeight(float z, float window, IReadOnlyList<AccessGroundSample> at)
    {
        for (int p = 0; p < _has.Length; p++) if (_has[p] && Table.AtHeight(p, z, window, at)) return true;
        return false;
    }

    /// <summary>The ground any of <paramref name="reaches"/> holds; null when they are not all of one table.</summary>
    internal static AccessNpcReach? Union(IReadOnlyCollection<IReadOnlySet<int>> reaches)
    {
        AccessNpcRoomTable? table = null; int longest = 0;
        foreach (var r in reaches)
        {
            if (r is not AccessNpcReach x || table is not null && !ReferenceEquals(table, x.Table)) return null;
            table = x.Table; longest = Math.Max(longest, x._has.Length);
        }
        if (table is null) return null;
        var has = new bool[longest];
        foreach (var r in reaches) { var h = ((AccessNpcReach)r)._has; for (int p = 0; p < h.Length; p++) has[p] |= h[p]; }
        return table.Of(has);
    }

    public IEnumerator<int> GetEnumerator()
    {
        for (int p = 0; p < _has.Length; p++) if (_has[p]) foreach (var k in Table.MembersOf(p)) yield return k;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public bool IsSubsetOf(IEnumerable<int> other) => this.ToHashSet().IsSubsetOf(other);
    public bool IsSupersetOf(IEnumerable<int> other) => other.All(Contains);
    public bool IsProperSubsetOf(IEnumerable<int> other) => this.ToHashSet().IsProperSubsetOf(other);
    public bool IsProperSupersetOf(IEnumerable<int> other) => this.ToHashSet().IsProperSupersetOf(other);
    public bool Overlaps(IEnumerable<int> other) => other.Any(Contains);
    public bool SetEquals(IEnumerable<int> other) => this.ToHashSet().SetEquals(other);
}
