using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

internal sealed class TileCatalogView<TKey, TValue>(Dictionary<TKey, TValue> entries) : IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    public int Count => entries.Count;
    public TValue this[TKey key] => entries[key];

    // Dictionary key and value collections can expose the original dictionary through ICollection.SyncRoot.
    public IEnumerable<TKey> Keys { get; } = EnumerateKeys(entries);
    public IEnumerable<TValue> Values { get; } = EnumerateValues(entries);

    public bool ContainsKey(TKey key) => entries.ContainsKey(key);
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value) => entries.TryGetValue(key, out value);
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerable<TKey> EnumerateKeys(Dictionary<TKey, TValue> dictionary)
    {
        foreach (TKey key in dictionary.Keys) yield return key;
    }

    private static IEnumerable<TValue> EnumerateValues(Dictionary<TKey, TValue> dictionary)
    {
        foreach (TValue value in dictionary.Values) yield return value;
    }
}
