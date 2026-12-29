using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal sealed class TileReplayRows<TItem, TValue, TWriterKey>(
    Func<TileRegion, TileList<TItem>> list,
    Func<TItem, TValue> values,
    Func<TValue, TWriterKey> key,
    Func<TValue, TValue, bool> same,
    Func<TValue, TItem> create,
    Func<RegionCoord, TValue, TileWorldException> conflict)
    where TItem : class where TValue : class where TWriterKey : notnull
{
    private readonly record struct Placement(RegionCoord Region, int Index, int Rank, TValue Value);
    private readonly record struct Group(TileRegion Region, List<TItem> Slots, TValue[] Values);

    private readonly Dictionary<TileRegion, HashSet<TItem>> _remove = [];
    private readonly List<Placement> _add = [];
    private List<Group>? _groups;
    private HashSet<TItem>? _retainedSlots;
    private Dictionary<TileRegion, Dictionary<TItem, TValue>>? _replace;
    private Dictionary<TileRegion, ILookup<TWriterKey, TItem>>? _candidates;
    private static readonly EqualityComparer<TWriterKey> KeyComparer = EqualityComparer<TWriterKey>.Default;

    internal bool HasChanges => _remove.Count != 0 || _add.Count != 0;

    internal void CheckGroups(TileWorldDocument world, TileItemGroup<TValue>[] groups, bool forward)
    {
        if (groups.Length == 0) return;
        _groups = new(groups.Length);
        _retainedSlots = new(ReferenceEqualityComparer.Instance);
        foreach (var group in groups)
        {
            var region = RequireRegion(world, group.Region);
            var expected = forward ? group.Before : group.After;
            var target = forward ? group.After : group.Before;
            TWriterKey writerKey = key(expected[0]);
            var places = new List<TItem>(expected.Length);
            foreach (var item in list(region).Items)
            {
                TValue row = values(item);
                if (!KeyComparer.Equals(key(row), writerKey)) continue;
                if (places.Count == expected.Length || !same(row, expected[places.Count]))
                    throw conflict(region.Coord, expected[0]);
                places.Add(item);
            }
            if (places.Count != expected.Length) throw conflict(region.Coord, expected[0]);
            var claimed = Claims(region);
            foreach (var item in places)
            {
                claimed.Add(item);
                _retainedSlots.Add(item);
            }
            _groups.Add(new(region, places, target));
        }
    }

    internal void Check(TileWorldDocument world, TileItemChange<TValue>[] changes, bool forward, bool matchesOnly)
    {
        foreach (var change in changes)
        {
            var (expect, oldRegion, index, oldRank) = forward
                ? (change.Before, change.RegionBefore, change.IndexBefore, change.RankBefore)
                : (change.After, change.RegionAfter, change.IndexAfter, change.RankAfter);
            var (target, newRegion, newIndex, rank) = forward
                ? (change.After, change.RegionAfter, change.IndexAfter, change.RankAfter)
                : (change.Before, change.RegionBefore, change.IndexBefore, change.RankBefore);
            TItem? matched = null;
            if (expect is not null)
                matched = Take(RequireRegion(world, oldRegion!.Value), expect, index, oldRank);
            else if (matchesOnly && newRegion is { } coord)
            {
                int count = 0;
                var region = RequireRegion(world, coord);
                foreach (var item in list(region).Items)
                    if (same(values(item), target!)) count++;
                if (count != change.RemainingCopies) throw conflict(coord, target!);
            }
            if (!matchesOnly && target is not null)
            {
                var region = RequireRegion(world, newRegion!.Value);
                if (matched is not null && oldRegion == newRegion && KeyComparer.Equals(key(expect!), key(target)))
                    ReplaceInPlace(region, matched, target);
                else _add.Add(new(newRegion.Value, newIndex, rank, target));
            }
        }
    }

    private static TileRegion RequireRegion(TileWorldDocument world, RegionCoord key) =>
        world.GetRegion(key) ?? throw TileEditConflicts.Region(key);

    private TItem Take(TileRegion region, TValue expected, int index, int rank)
    {
        var claimed = Claims(region);
        var candidates = list(region);
        if ((uint)index < (uint)candidates.Count && same(values(candidates[index]), expected) && claimed.Add(candidates[index]))
            return candidates[index];
        _candidates ??= [];
        if (!_candidates.TryGetValue(region, out var byKey))
            _candidates.Add(region, byKey = candidates.ToLookup(item => key(values(item))));
        TItem? first = null;
        foreach (var item in byKey[key(expected)])
        {
            bool atRank = rank-- == 0;
            if (claimed.Contains(item) || !same(values(item), expected)) continue;
            first ??= item;
            if (atRank)
            {
                claimed.Add(item);
                return item;
            }
        }
        if (first is not null)
        {
            claimed.Add(first);
            return first;
        }
        throw conflict(region.Coord, expected);
    }

    private void ReplaceInPlace(TileRegion region, TItem item, TValue value)
    {
        (_retainedSlots ??= new(ReferenceEqualityComparer.Instance)).Add(item);
        _replace ??= [];
        if (!_replace.TryGetValue(region, out var rows)) _replace.Add(region, rows = new(ReferenceEqualityComparer.Instance));
        rows.Add(item, value);
    }

    private HashSet<TItem> Claims(TileRegion region)
    {
        if (!_remove.TryGetValue(region, out var claimed))
            _remove.Add(region, claimed = new(ReferenceEqualityComparer.Instance));
        return claimed;
    }

    internal void CountIncoming<TKey>(TileReplayKeys<TKey> keys, Func<TValue, TKey> identity) where TKey : notnull
    {
        foreach (var row in _add) keys.Add(identity(row.Value), row.Region);
        if (_replace is not null)
            foreach (var (region, rows) in _replace)
                foreach (var (_, value) in rows) keys.Add(identity(value), region.Coord);
        if (_groups is not null)
            foreach (var group in _groups)
                foreach (var value in group.Values) keys.Add(identity(value), group.Region.Coord);
    }

    internal bool Removes(TileRegion region, TItem row) => _remove.TryGetValue(region, out var claimed) && claimed.Contains(row);

    internal void Remove()
    {
        foreach (var (region, rows) in _remove)
        {
            if (_retainedSlots is null) list(region).RemoveAll(rows.Contains);
            else list(region).RemoveAll(item => rows.Contains(item) && !_retainedSlots.Contains(item));
            region.Dirty = true;
        }
    }

    internal void Insert(TileWorldDocument world)
    {
        if (_replace is not null)
            foreach (var (region, rows) in _replace)
            {
                var items = list(region);
                for (int i = 0; i < items.Count; i++)
                    if (rows.TryGetValue(items[i], out var value)) items[i] = create(value);
            }
        if (_groups is not null)
            foreach (var group in _groups) ReplaceGroup(group);

        foreach (var rows in _add.GroupBy(row => row.Region))
        {
            var region = world.GetRegion(rows.Key)!;
            var items = list(region);
            var present = new HashSet<TWriterKey>();
            foreach (var item in items.Items) present.Add(key(values(item)));
            foreach (var row in rows.OrderBy(row => row.Index))
            {
                var incoming = key(row.Value);
                int index = present.Add(incoming) ? Math.Min(row.Index, items.Count) : InsertionIndex(items, incoming, row.Rank);
                items.Insert(index, create(row.Value));
            }
            region.Dirty = true;
        }
    }

    private int InsertionIndex(TileList<TItem> items, TWriterKey incoming, int rank)
    {
        int afterLast = items.Count;
        for (int i = 0; i < items.Count; i++)
        {
            if (!KeyComparer.Equals(key(values(items[i])), incoming)) continue;
            if (rank-- == 0) return i;
            afterLast = i + 1;
        }
        return afterLast;
    }

    private void ReplaceGroup(Group group)
    {
        var items = list(group.Region);
        int common = Math.Min(group.Slots.Count, group.Values.Length);
        for (int i = 0; i < common; i++)
            items[items.IndexOf(group.Slots[i])] = create(group.Values[i]);
        for (int i = common; i < group.Slots.Count; i++)
            items.Remove(group.Slots[i]);
        for (int i = common; i < group.Values.Length; i++)
            items.Add(create(group.Values[i]));
        group.Region.Dirty = true;
    }
}
