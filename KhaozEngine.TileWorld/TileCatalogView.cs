using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

internal sealed class TileCatalogView<TKey, TValue>(Dictionary<TKey, TValue> entries) : IReadOnlyDictionary<TKey, TValue> where TKey : notnull
{
    public int Count => entries.Count;
    public TValue this[TKey key] => entries[key];

    public IEnumerable<TKey> Keys { get; } = new Part<TKey>(entries.Keys);
    public IEnumerable<TValue> Values { get; } = new Part<TValue>(entries.Values);

    public bool ContainsKey(TKey key) => entries.ContainsKey(key);
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value) => entries.TryGetValue(key, out value);
    public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Reads the keys or values like the dictionary's own collection, whose SyncRoot would hand out the dictionary.</summary>
    private sealed class Part<T>(ICollection<T> items) : ICollection<T>, IReadOnlyCollection<T>
    {
        public int Count => items.Count;
        public bool IsReadOnly => true;
        public bool Contains(T item) => items.Contains(item);
        public void CopyTo(T[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Add(T item) => throw new NotSupportedException();
        public bool Remove(T item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
    }
}
