using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed class TileOrderedGroups<TItem, TValue, TWriterKey>(
    Func<TValue, TWriterKey> key, Func<TItem, TValue> values, Func<TValue, TValue, bool> same)
    where TItem : class where TValue : class where TWriterKey : notnull
{
    private readonly record struct Row(TItem Item, TValue Value);

    private sealed class Group(Row first)
    {
        internal readonly List<Row> Before = [first];
        internal readonly List<Row> After = [];
    }

    private readonly List<TileItemGroup<TValue>> _ordered = [];

    internal TileItemGroup<TValue>[] Finish() => _ordered.ToArray();

    internal (HashSet<TItem>? Before, HashSet<TItem>? After) Find(RegionCoord region, TileListMark<TItem, TValue> before, TileList<TItem> after)
    {
        var first = new Dictionary<TWriterKey, int>(before.Items.Length);
        Dictionary<TWriterKey, Group>? ties = null;
        for (int i = 0; i < before.Items.Length; i++)
        {
            var row = before.Values[i];
            TWriterKey writerKey = key(row);
            if (first.TryAdd(writerKey, i)) continue;
            ties ??= [];
            if (!ties.TryGetValue(writerKey, out var found))
            {
                int index = first[writerKey];
                ties.Add(writerKey, found = new(new(before.Items[index], before.Values[index])));
            }
            found.Before.Add(new(before.Items[i], row));
        }
        if (ties is null) return default;

        foreach (var item in after.Items)
        {
            TValue row = values(item);
            if (ties.TryGetValue(key(row), out var group)) group.After.Add(new(item, row));
        }
        HashSet<TItem>? ignoredBefore = null, ignoredAfter = null;
        foreach (var group in ties.Values)
        {
            if (group.After.Count < 2 || SameOrder(group) || !ReorderedSurvivors(group)) continue;
            ignoredBefore ??= new(ReferenceEqualityComparer.Instance);
            ignoredAfter ??= new(ReferenceEqualityComparer.Instance);
            _ordered.Add(new(region, Extract(group.Before, ignoredBefore), Extract(group.After, ignoredAfter)));
        }
        return (ignoredBefore, ignoredAfter);
    }

    private bool SameOrder(Group group)
    {
        if (group.Before.Count != group.After.Count) return false;
        for (int i = 0; i < group.Before.Count; i++)
            if (!same(group.Before[i].Value, group.After[i].Value)) return false;
        return true;
    }

    private bool ReorderedSurvivors(Group group)
    {
        int previous = -1;
        var used = new bool[group.After.Count];
        foreach (var row in group.Before)
        {
            int index = group.After.FindIndex(other => ReferenceEquals(row.Item, other.Item));
            if (index < 0)
            {
                for (int i = 0; i < group.After.Count; i++)
                    if (!used[i] && same(row.Value, group.After[i].Value) &&
                        !group.Before.Exists(old => ReferenceEquals(old.Item, group.After[i].Item)))
                    {
                        index = i;
                        break;
                    }
            }
            if (index < 0) continue;
            used[index] = true;
            if (index < previous) return true;
            previous = index;
        }
        return false;
    }

    private static TValue[] Extract(List<Row> rows, HashSet<TItem> skip)
    {
        var result = new TValue[rows.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = rows[i].Value;
            skip.Add(rows[i].Item);
        }
        return result;
    }
}
