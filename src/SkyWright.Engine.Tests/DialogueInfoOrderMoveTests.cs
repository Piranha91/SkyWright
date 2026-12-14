using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

/// <summary>A5-1: which dialogue lines <see cref="DialogueInfoOrder.Compute"/> reports as moved. Every case enters through
/// Compute: the defining plugin lists the lines in origin order, a second plugin lists the same lines (no PNAM) in another
/// order, so the effective order is the second plugin's order and the move analysis compares the two. Nothing stands in.</summary>
[Trait("tier", "unit")]
public class DialogueInfoOrderMoveTests(ITestOutputHelper output)
{
    static readonly ModKey Defining = ModKey.FromNameAndExtension("Audit.esm");

    static FormKey Line(int k) => new(Defining, (uint)(0x800 + k));

    /// <summary>The moved lines Compute reports when the defining plugin lists lines 0..n-1 and a patch lists them in
    /// <paramref name="effective"/>'s order (indices into those lines).</summary>
    static InfoOrderView View(int n, IReadOnlyList<int> effective)
    {
        var origin = Enumerable.Range(0, n).Select(k => new InfoLine(Line(k), null, false)).ToList();
        var patched = effective.Select(k => new InfoLine(Line(k), null, false)).ToList();
        return DialogueInfoOrder.Compute([("Audit.esm", origin), ("Patch.esp", patched)], _ => null);
    }

    /// <summary>The OLD move analysis, kept here as the test-only oracle: the O(n·m) longest-common-subsequence table and its
    /// backtrack from (0, 0), whose tie rule (dp[i+1, j] &gt;= dp[i, j+1] advances i) decides which subsequence is kept.
    /// The moved lines are the effective order's lines outside it.</summary>
    static HashSet<int> OracleMoved(int n, IReadOnlyList<int> b)
    {
        var a = Enumerable.Range(0, n).ToList();
        int m = b.Count;
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                dp[i, j] = a[i] == b[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        var kept = new HashSet<int>();
        for (int i = 0, j = 0; i < n && j < m; )
        {
            if (a[i] == b[j]) { kept.Add(a[i]); i++; j++; }
            else if (dp[i + 1, j] >= dp[i, j + 1]) i++;
            else j++;
        }
        return b.Where(x => !kept.Contains(x)).ToHashSet();
    }

    static HashSet<int> Reported(InfoOrderView v) => v.Moved.Select(e => (int)(e.Info.ID - 0x800)).ToHashSet();

    static string? Differs(int n, int[] perm)
    {
        var v = View(n, perm);
        // with no lines no plugin contributes, so there is no baseline and nothing to compute
        if (n > 0 && !v.MovesComputed) return $"[{string.Join(",", perm)}]: moves not computed";
        var want = OracleMoved(n, perm);
        var got = Reported(v);
        return want.SetEquals(got) ? null
            : $"[{string.Join(",", perm)}]: the old table moves {{{string.Join(",", want.Order())}}}, Compute reports {{{string.Join(",", got.Order())}}}";
    }

    static IEnumerable<int[]> Permutations(int n)
    {
        var p = Enumerable.Range(0, n).ToArray();
        var c = new int[n];
        yield return (int[])p.Clone();
        for (int i = 0; i < n; )                                 // Heap's algorithm
        {
            if (c[i] < i)
            {
                if (i % 2 == 0) (p[0], p[i]) = (p[i], p[0]); else (p[c[i]], p[i]) = (p[i], p[c[i]]);
                yield return (int[])p.Clone();
                c[i]++; i = 0;
            }
            else { c[i] = 0; i++; }
        }
    }

    /// <summary>(a) Control by construction (green before and after): every permutation of 0 to 8 lines, and 2,000 seeded
    /// random permutations of 9 to 400 lines, report exactly the moved set the old table chooses.</summary>
    [Fact]
    public void A5_1a_the_moved_lines_are_the_old_tables_on_every_small_and_2000_random_orders()
    {
        int compared = 0;
        for (int n = 0; n <= 8; n++)
            foreach (var perm in Permutations(n))
            {
                var d = Differs(n, perm);
                Assert.True(d is null, d);
                compared++;
            }
        Assert.Equal(46234, compared);                            // 0! + 1! + ... + 8!
        var rng = new Random(20261211);
        for (int t = 0; t < 2000; t++)
        {
            int n = rng.Next(9, 401);
            var perm = Enumerable.Range(0, n).ToArray();
            rng.Shuffle(perm);
            var d = Differs(n, perm);
            Assert.True(d is null, d);
        }
        output.WriteLine($"compared {compared} small permutations and 2000 random ones");
    }

    /// <summary>The lines 0..n-1 with line 0 moved to the end.</summary>
    static int[] FirstToLast(int n) => Enumerable.Range(1, n - 1).Append(0).ToArray();

    /// <summary>(b) Red before (MovesComputed false past 400 lines): a 401-line topic whose first line a patch moved to the
    /// end reports that one line as moved, from origin index 0 to index 400.</summary>
    [Fact]
    public void A5_1b_a_401_line_topic_reports_its_one_moved_line()
    {
        var v = View(401, FirstToLast(401));
        Assert.True(v.MovesComputed);
        var moved = Assert.Single(v.Moved);
        Assert.Equal((0x800u, 400, 0), (moved.Info.ID, moved.Index, moved.OriginIndex!.Value));
        Assert.Null(v.Note);
    }

    /// <summary>(b, c) Red before: a 5,000-line topic, line 0 moved to the end: one moved line, from 0 to 4999. Its time is
    /// written to the test output (kept in the run's trx).</summary>
    [Fact]
    public void A5_1b_a_5000_line_topic_reports_its_one_moved_line_and_its_time()
    {
        var perm = FirstToLast(5000);
        var sw = Stopwatch.StartNew();
        var v = View(5000, perm);
        sw.Stop();
        output.WriteLine($"Compute on 5,000 lines (two plugins, line 0 moved to the end): {sw.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.True(v.MovesComputed);
        var moved = Assert.Single(v.Moved);
        Assert.Equal((0x800u, 4999, 0), (moved.Info.ID, moved.Index, moved.OriginIndex!.Value));
    }
}
