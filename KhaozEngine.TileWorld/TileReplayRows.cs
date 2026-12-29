using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal sealed class TileReplayRows<TItem, TValue>(
    Func<TileRegion, TileList<TItem>> list,
    Func<TItem, TValue> values,
    Func<TValue, TValue, bool> same,
    Func<TValue, TItem> create,
    Func<RegionCoord, TValue, TileWorldException> conflict)
    where TItem : class where TValue : class
{
    private readonly record struct Placement(RegionCoord Region, int Index, TValue Value);
    private readonly record struct Group(TileRegion Region, List<TItem> Slots, TValue[] Values);

    private readonly Dictionary<TileRegion, HashSet<TItem>> _remove = [];
    private readonly List<Placement> _add = [];
    private List<Group>? _groups;
    private HashSet<TItem>? _groupSlots;

    internal bool HasChanges => _remove.Count != 0 || _add.Count != 0;

    internal void CheckGroups<TKey>(TileWorldDocument world, TileItemGroup<TValue>[] groups,
        Func<TValue, TKey> key, bool forward) where TKey : notnull
    {
        if (groups.Length == 0) return;
        _groups = new(groups.Length);
        _groupSlots = new(ReferenceEqualityComparer.Instance);
        var comparer = EqualityComparer<TKey>.Default;
        foreach (var group in groups)
        {
            var region = RequireRegion(world, group.Region);
            var expected = forward ? group.Before : group.After;
            var target = forward ? group.After : group.Before;
            TKey writerKey = key(expected[0]);
            var places = new List<TItem>(expected.Length);
            foreach (var item in list(region).Items)
            {
                TValue row = values(item);
                if (!comparer.Equals(key(row), writerKey)) continue;
                if (places.Count == expected.Length || !same(row, expected[places.Count]))
                    throw conflict(region.Coord, expected[0]);
                places.Add(item);
            }
            if (places.Count != expected.Length) throw conflict(region.Coord, expected[0]);
            var claimed = Claims(region);
            foreach (var item in places)
            {
                claimed.Add(item);
                _groupSlots.Add(item);
            }
            _groups.Add(new(region, places, target));
        }
    }

    internal void Check(TileWorldDocument world, TileItemChange<TValue>[] changes, bool forward, bool matchesOnly)
    {
        foreach (var change in changes)
        {
            var (expect, oldRegion, index) = forward
                ? (change.Before, change.RegionBefore, change.IndexBefore)
                : (change.After, change.RegionAfter, change.IndexAfter);
            var (target, newRegion, newIndex) = forward
                ? (change.After, change.RegionAfter, change.IndexAfter)
                : (change.Before, change.RegionBefore, change.IndexBefore);
            if (expect is not null)
                Take(RequireRegion(world, oldRegion!.Value), expect, index);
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
                RequireRegion(world, newRegion!.Value);
                _add.Add(new(newRegion.Value, newIndex, target));
            }
        }
    }

    private static TileRegion RequireRegion(TileWorldDocument world, RegionCoord key) =>
        world.GetRegion(key) ?? throw TileEditConflicts.Region(key);

    private void Take(TileRegion region, TValue expected, int index)
    {
        var claimed = Claims(region);
        var candidates = list(region);
        if ((uint)index < (uint)candidates.Count && same(values(candidates[index]), expected) && claimed.Add(candidates[index]))
            return;
        foreach (var item in candidates.Items)
            if (!claimed.Contains(item) && same(values(item), expected))
            {
                claimed.Add(item);
                return;
            }
        throw conflict(region.Coord, expected);
    }

    private HashSet<TItem> Claims(TileRegion region)
    {
        if (!_remove.TryGetValue(region, out var claimed))
            _remove.Add(region, claimed = new(ReferenceEqualityComparer.Instance));
        return claimed;
    }

    internal void CountIncoming<TKey>(TileReplayKeys<TKey> keys, Func<TValue, TKey> key) where TKey : notnull
    {
        foreach (var row in _add) keys.Add(key(row.Value), row.Region);
        if (_groups is not null)
            foreach (var group in _groups)
                foreach (var value in group.Values) keys.Add(key(value), group.Region.Coord);
    }

    internal bool Removes(TileRegion region, TItem row) => _remove.TryGetValue(region, out var claimed) && claimed.Contains(row);

    internal void Remove()
    {
        foreach (var (region, rows) in _remove)
        {
            if (_groupSlots is null) list(region).RemoveAll(rows.Contains);
            else list(region).RemoveAll(item => rows.Contains(item) && !_groupSlots.Contains(item));
            region.Dirty = true;
        }
    }

    internal void Insert(TileWorldDocument world)
    {
        if (_groups is not null)
            foreach (var group in _groups) ReplaceGroup(group);
        foreach (var row in _add.OrderBy(row => row.Index))
        {
            var region = world.GetRegion(row.Region)!;
            var items = list(region);
            items.Insert(Math.Min(row.Index, items.Count), create(row.Value));
            region.Dirty = true;
        }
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
