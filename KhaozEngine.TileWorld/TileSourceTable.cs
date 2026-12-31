using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace KhaozEngine.TileWorld;

internal sealed class TileSourceTable<TKey, TValue> where TKey : notnull
{
    private readonly record struct Entry(TValue Value, ulong Order);

    private readonly ImmutableDictionary<TKey, Entry> _entries;
    private readonly ImmutableSortedDictionary<ulong, TKey> _order;
    private readonly ImmutableStack<ulong> _free;
    private readonly ulong _last;

    private TileSourceTable(ImmutableDictionary<TKey, Entry> entries, ImmutableSortedDictionary<ulong, TKey> order,
        ImmutableStack<ulong> free, ulong last)
    {
        (_entries, _order, _free, _last) = (entries, order, free, last);
    }

    internal static TileSourceTable<TKey, TValue> From(Dictionary<TKey, TValue> rows)
    {
        var entries = ImmutableDictionary.CreateBuilder<TKey, Entry>(rows.Comparer);
        var order = ImmutableSortedDictionary.CreateBuilder<ulong, TKey>();
        ulong last = 0;
        foreach (var (key, value) in rows)
        {
            entries.Add(key, new(value, ++last));
            order.Add(last, key);
        }
        return new(entries.ToImmutable(), order.ToImmutable(), ImmutableStack<ulong>.Empty, last);
    }

    internal int Count => _entries.Count;
    internal IEnumerable<TKey> Keys => _order.Values;

    internal IEnumerable<TValue> Values
    {
        get
        {
            foreach (var key in Keys) yield return _entries[key].Value;
        }
    }

    internal ulong Position(TKey key) => _entries[key].Order;
    internal bool ContainsKey(TKey key) => _entries.ContainsKey(key);
    internal TValue this[TKey key] => _entries[key].Value;

    internal bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        bool found = _entries.TryGetValue(key, out var entry);
        value = found ? entry.Value : default!;
        return found;
    }

    internal TileSourceTable<TKey, TValue> Fork() =>
        _free.IsEmpty ? this : new(_entries, _order, ImmutableStack<ulong>.Empty, _last);

    internal TileSourceTable<TKey, TValue> Set(TKey key, TValue value)
    {
        if (_entries.TryGetValue(key, out var entry))
            return new(_entries.SetItem(key, entry with { Value = value }), _order, _free, _last);
        ulong order = _free.IsEmpty ? checked(_last + 1) : _free.Peek();
        return new(_entries.Add(key, new(value, order)), _order.Add(order, key),
            _free.IsEmpty ? _free : _free.Pop(), Math.Max(_last, order));
    }

    internal TileSourceTable<TKey, TValue> Remove(TKey key) => !_entries.TryGetValue(key, out var entry) ? this :
        new(_entries.Remove(key), _order.Remove(entry.Order), _free.Push(entry.Order), _last);
}
