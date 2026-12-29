using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRecordedRows<TItem, TValue, TKey>(Func<TValue, TKey> key, Func<TValue, TValue, bool> same, Func<TItem, TValue> values)
    where TItem : class where TValue : class where TKey : notnull
{
    private readonly record struct Row(TItem Item, TValue Value, RegionCoord Region, int Index);

    private readonly List<Row> _before = [];
    private readonly List<(RegionCoord Region, TileList<TItem> Items, HashSet<TItem>? Skip)> _after = [];
    private int _afterCount;

    internal void Add(RegionCoord region, TileListMark<TItem, TValue> before, TileList<TItem> after,
        HashSet<TItem>? skipBefore, HashSet<TItem>? skipAfter)
    {
        for (int i = 0; i < before.Items.Length; i++)
            if (skipBefore?.Contains(before.Items[i]) != true) _before.Add(new(before.Items[i], before.Values[i], region, i));
        if (after.Count == 0) return;
        _after.Add((region, after, skipAfter));
        _afterCount += after.Count - (skipAfter?.Count ?? 0);
    }

    internal TileItemChange<TValue>[] Finish()
    {
        if (_before.Count == 0)
        {
            if (_afterCount == 0) return [];
            var created = new TileItemChange<TValue>[_afterCount];
            int next = 0;
            foreach (var (region, items, skip) in _after)
                for (int i = 0; i < items.Count; i++)
                    if (skip?.Contains(items[i]) != true) created[next++] = new(null, null, -1, values(items[i]), region, i);
            return created;
        }

        var after = new List<Row>(_afterCount);
        foreach (var (region, items, skip) in _after)
            for (int i = 0; i < items.Count; i++)
                if (skip?.Contains(items[i]) != true) after.Add(new(items[i], values(items[i]), region, i));
        var byInstance = new Dictionary<TItem, int>(after.Count, ReferenceEqualityComparer.Instance);
        var used = new bool[after.Count];
        for (int i = 0; i < after.Count; i++) byInstance.Add(after[i].Item, i);
        List<Row> unmatched = [];
        List<TileItemChange<TValue>> result = [];
        foreach (var before in _before)
        {
            if (!byInstance.TryGetValue(before.Item, out int index))
            {
                unmatched.Add(before);
                continue;
            }
            used[index] = true;
            AddPair(before, after[index], result);
        }

        var byKey = new Dictionary<TKey, Queue<int>>();
        for (int i = 0; i < after.Count; i++)
        {
            if (used[i]) continue;
            var id = key(after[i].Value);
            if (!byKey.TryGetValue(id, out var found)) byKey.Add(id, found = new());
            found.Enqueue(i);
        }
        foreach (var before in unmatched)
        {
            if (!byKey.TryGetValue(key(before.Value), out var found) || !found.TryDequeue(out int index))
            {
                result.Add(Change(before, null) with { RemainingCopies = CountRemaining(before) });
                continue;
            }
            used[index] = true;
            AddPair(before, after[index], result);
        }
        for (int i = 0; i < after.Count; i++)
            if (!used[i]) result.Add(Change(null, after[i]));
        return result.ToArray();
    }

    private void AddPair(Row before, Row after, List<TileItemChange<TValue>> rows)
    {
        if (before.Region != after.Region || !same(before.Value, after.Value)) rows.Add(Change(before, after));
    }

    private int CountRemaining(Row before)
    {
        foreach (var (region, items, _) in _after)
        {
            if (region != before.Region) continue;
            int count = 0;
            foreach (var item in items.Items)
                if (same(values(item), before.Value)) count++;
            return count;
        }
        return 0;
    }

    private static TileItemChange<TValue> Change(Row? before, Row? after) =>
        new(before?.Value, before?.Region, before?.Index ?? -1, after?.Value, after?.Region, after?.Index ?? -1);
}
