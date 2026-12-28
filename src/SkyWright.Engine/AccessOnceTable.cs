namespace SkyWright.Engine;

/// <summary>A table written out in the code, one entry a key. In a Dictionary's own initializer a second entry of a key takes the place of the first
/// without a word, as when two branches each add one; here it is refused.</summary>
public sealed class AccessOnceTable<TKey, TValue> : Dictionary<TKey, TValue> where TKey : notnull
{
    public new TValue this[TKey key]
    {
        get => base[key];
        set { if (!TryAdd(key, value)) throw new InvalidOperationException($"The table has two entries for {key}; join them into one."); }
    }
}
