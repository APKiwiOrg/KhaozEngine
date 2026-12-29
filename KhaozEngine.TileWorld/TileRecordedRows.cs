using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRecordedRows<TItem, TValue, TKey, TWriterKey>(
    Func<TValue, TKey> identity, Func<TValue, TWriterKey> key, Func<TValue, TValue, bool> same)
    where TItem : class where TValue : class where TKey : notnull where TWriterKey : notnull
{
    private readonly record struct Row(TItem Item, TValue Value, RegionCoord Region, int Index);

    private sealed class Sides
    {
        internal readonly List<Row> Before = [];
        internal readonly List<Row> After = [];
    }

    private readonly List<Row> _before = [];
    private readonly List<Row> _after = [];
    private readonly List<TileItemChange<TValue>> _changes = [];
    private readonly List<TileItemGroup<TValue>> _groups = [];

    internal TileItemGroup<TValue>[] Groups() => _groups.ToArray();

    internal void Add(RegionCoord region, TileListMark<TItem, TValue> before, TileListMark<TItem, TValue> after,
        Func<TKey, bool>? unique = null)
    {
        var (first, beforeEnd, afterEnd) = before.Difference(after);
        if (first == beforeEnd && first == afterEnd) return;
        if (unique is not null && beforeEnd - first <= 1 && afterEnd - first <= 1 &&
            (first == beforeEnd || unique(identity(before[first].Value))) &&
            (first == afterEnd || unique(identity(after[first].Value))))
        {
            if (first < beforeEnd && first < afterEnd &&
                EqualityComparer<TWriterKey>.Default.Equals(key(before[first].Value), key(after[first].Value)))
            {
                var old = Read(before, first);
                var next = Read(after, first);
                if (!same(old.Value, next.Value)) _changes.Add(Change(old, next));
            }
            else
            {
                if (first < beforeEnd) _before.Add(Read(before, first));
                if (first < afterEnd) _after.Add(Read(after, first));
            }
            return;
        }
        var affected = new Dictionary<TWriterKey, Sides>();
        var identities = new HashSet<TKey>();
        for (int i = first; i < beforeEnd; i++) Note(before[i].Value);
        for (int i = first; i < afterEnd; i++) Note(after[i].Value);
        Collect(before, before: true);
        Collect(after, before: false);

        foreach (var sides in affected.Values)
        {
            if (sides.Before.Count > 1 || sides.After.Count > 1)
            {
                if (!SameOrder(sides)) _groups.Add(new(region, Values(sides.Before), Values(sides.After)));
            }
            else if (sides.Before.Count == 1 && sides.After.Count == 1)
            {
                var old = sides.Before[0];
                var next = sides.After[0];
                if (!same(old.Value, next.Value)) _changes.Add(Change(old, next));
            }
            else if (sides.Before.Count == 1) _before.Add(sides.Before[0]);
            else _after.Add(sides.After[0]);
        }

        void Note(TValue value)
        {
            TWriterKey position = key(value);
            if (!affected.ContainsKey(position)) affected.Add(position, new());
            identities.Add(identity(value));
        }

        Row Read(TileListMark<TItem, TValue> rows, int index) =>
            new(rows[index].Item, rows[index].Value, region, index);

        void Collect(TileListMark<TItem, TValue> rows, bool before)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                ref readonly var row = ref rows[i];
                if (!identities.Contains(identity(row.Value)) || !affected.TryGetValue(key(row.Value), out var sides)) continue;
                (before ? sides.Before : sides.After).Add(new(row.Item, row.Value, region, i));
            }
        }
    }

    private static TValue[] Values(List<Row> rows)
    {
        var values = new TValue[rows.Count];
        for (int i = 0; i < values.Length; i++) values[i] = rows[i].Value;
        return values;
    }

    private bool SameOrder(Sides sides)
    {
        if (sides.Before.Count != sides.After.Count) return false;
        for (int i = 0; i < sides.Before.Count; i++)
            if (!same(sides.Before[i].Value, sides.After[i].Value)) return false;
        return true;
    }

    internal TileItemChange<TValue>[] Finish()
    {
        if (_before.Count <= 1 && _after.Count <= 1)
        {
            if (_before.Count == 1 && _after.Count == 1 && Matches(_before[0], _after[0]))
                _changes.Add(Change(_before[0], _after[0]));
            else AddUnpaired();
        }
        else if (_before.Count == 0 || _after.Count == 0) AddUnpaired();
        else PairMoves();
        return _changes.ToArray();
    }

    private void AddUnpaired()
    {
        foreach (var row in _before) _changes.Add(Change(row, null));
        foreach (var row in _after) _changes.Add(Change(null, row));
    }

    private void PairMoves()
    {
        var byInstance = new Dictionary<TItem, int>(_after.Count, ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _after.Count; i++) byInstance.Add(_after[i].Item, i);
        var used = new bool[_after.Count];
        List<Row> unmatched = [];
        foreach (var row in _before)
        {
            if (!byInstance.TryGetValue(row.Item, out int index)) unmatched.Add(row);
            else
            {
                used[index] = true;
                _changes.Add(Change(row, _after[index]));
            }
        }
        var byIdentity = new Dictionary<TKey, Queue<int>>();
        for (int i = 0; i < _after.Count; i++)
        {
            if (used[i]) continue;
            TKey id = identity(_after[i].Value);
            if (!byIdentity.TryGetValue(id, out var found)) byIdentity.Add(id, found = new());
            found.Enqueue(i);
        }
        foreach (var row in unmatched)
        {
            if (byIdentity.TryGetValue(identity(row.Value), out var found) && found.TryDequeue(out int index))
            {
                used[index] = true;
                _changes.Add(Change(row, _after[index]));
            }
            else _changes.Add(Change(row, null));
        }
        for (int i = 0; i < _after.Count; i++)
            if (!used[i]) _changes.Add(Change(null, _after[i]));
    }

    private bool Matches(Row before, Row after) => ReferenceEquals(before.Item, after.Item) ||
        EqualityComparer<TKey>.Default.Equals(identity(before.Value), identity(after.Value));

    private static TileItemChange<TValue> Change(Row? before, Row? after) =>
        new(before?.Value, before?.Region, before?.Index ?? -1, after?.Value, after?.Region, after?.Index ?? -1);
}
