using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileRecordedRows<TItem, TValue, TKey, TWriterKey>(
    Func<TValue, TKey> key, Func<TValue, TWriterKey> writerKey, Func<TValue, TValue, bool> same, Func<TItem, TValue> values)
    where TItem : class where TValue : class where TKey : notnull where TWriterKey : notnull
{
    private readonly record struct Row(TItem Item, TValue Value, RegionCoord Region, int Index, int Rank);

    private readonly List<Row> _before = [];
    private readonly List<(RegionCoord Region, TileList<TItem> Items, HashSet<TItem>? Skip)> _after = [];
    private int _afterCount;

    internal void Add(RegionCoord region, TileListMark<TItem, TValue> before, TileList<TItem> after,
        HashSet<TItem>? skipBefore, HashSet<TItem>? skipAfter)
    {
        Dictionary<TWriterKey, int>? ranks = before.Items.Length > 1 ? new(before.Items.Length) : null;
        for (int i = 0; i < before.Items.Length; i++)
            if (skipBefore?.Contains(before.Items[i]) != true)
                _before.Add(new(before.Items[i], before.Values[i], region, i, NextRank(ranks, before.Values[i])));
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
            foreach (var row in AfterRows()) created[next++] = Change(null, row);
            return created;
        }

        var after = new List<Row>(AfterRows());
        var byInstance = new Dictionary<TItem, int>(after.Count, ReferenceEqualityComparer.Instance);
        var byPlace = new Dictionary<(RegionCoord, TWriterKey), List<int>>(after.Count);
        for (int i = 0; i < after.Count; i++)
        {
            var row = after[i];
            byInstance.Add(row.Item, i);
            var place = (row.Region, writerKey(row.Value));
            if (!byPlace.TryGetValue(place, out var choices)) byPlace.Add(place, choices = []);
            choices.Add(i);
        }
        var used = new bool[after.Count];
        List<Row> changed = [];
        foreach (var before in _before)
        {
            if (!byPlace.TryGetValue((before.Region, writerKey(before.Value)), out var choices) ||
                !TakeEqual(before.Value, choices, after, used)) changed.Add(before);
        }

        List<Row> unmatched = [];
        List<TileItemChange<TValue>> result = [];
        foreach (var before in changed)
        {
            if (!byInstance.TryGetValue(before.Item, out int index) || used[index])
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

    private bool TakeEqual(TValue expected, List<int> choices, List<Row> rows, bool[] used)
    {
        foreach (int index in choices)
        {
            if (used[index] || !same(expected, rows[index].Value)) continue;
            used[index] = true;
            return true;
        }
        return false;
    }

    private IEnumerable<Row> AfterRows()
    {
        foreach (var (region, items, skip) in _after)
        {
            Dictionary<TWriterKey, int>? ranks = items.Count > 1 ? new(items.Count) : null;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (skip?.Contains(item) == true) continue;
                var value = values(item);
                yield return new(item, value, region, i, NextRank(ranks, value));
            }
        }
    }

    private int NextRank(Dictionary<TWriterKey, int>? ranks, TValue value)
    {
        if (ranks is null) return 0;
        var position = writerKey(value);
        int rank = ranks.GetValueOrDefault(position);
        ranks[position] = rank + 1;
        return rank;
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
        new(before?.Value, before?.Region, before?.Index ?? -1, after?.Value, after?.Region, after?.Index ?? -1)
        { RankBefore = before?.Rank ?? 0, RankAfter = after?.Rank ?? 0 };
}
