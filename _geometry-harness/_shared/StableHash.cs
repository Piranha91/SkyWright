namespace HarnessShared;

/// <summary>FNV-1a over 32-bit words (offset basis 2166136261, prime 16777619): a hash that is the same in every process and
/// on every machine, unlike <see cref="string.GetHashCode()"/> and <see cref="HashCode"/>, which .NET seeds per process. Not
/// cryptographic. The one owner of the harness's stable hash (moved here from navownprobe's ClobberFindings.GeomHash).</summary>
public struct StableHash
{
    int _h;

    public StableHash() { _h = unchecked((int)2166136261); }

    /// <summary>Mixes one 32-bit word.</summary>
    public void Mix(int v) => _h = unchecked((_h ^ v) * 16777619);

    /// <summary>Mixes each UTF-16 code unit of <paramref name="s"/> as one word.</summary>
    public void Mix(string s) { foreach (char c in s) Mix(c); }

    public readonly int Value => _h;

    /// <summary>Whether the hash falls in a 1-in-<paramref name="n"/> sample, read from its high bits: FNV-1a's low k bits
    /// depend only on its words' low k bits, so a remainder would pick every n-th of a run of ids.</summary>
    public readonly bool InOneIn(int n) => ((ulong)(uint)_h * (ulong)n) >> 32 == 0;
}
