using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.TileWorld;

internal sealed class TileReplayRows<TItem, TValue, TKey, TWriterKey>(
    Func<TileRegion, TileList<TItem>> list, Func<TItem, TValue> values, Func<TItem, int> slot,
    Func<TValue, TKey> identity, Func<TValue, TWriterKey> key, Func<TValue, TValue, bool> same, Func<TValue, TItem> create,
    Action<TItem, TValue> assign, Func<RegionCoord, TValue, TileWorldException> conflict)
    where TItem : class where TValue : class where TKey : notnull where TWriterKey : notnull
{
    private readonly record struct Placement(TileRegion Region, int Index, TValue Value, TItem? Anchor, int Order, TItem? Item = null);

    private readonly Dictionary<TileRegion, HashSet<TItem>> _claims = [];
    private readonly Dictionary<TileRegion, List<TItem>> _detach = [];
    private readonly List<Placement> _add = [];
    private HashSet<TileRegion>? _wholeDepartures;
    private static readonly EqualityComparer<TWriterKey> KeyComparer = EqualityComparer<TWriterKey>.Default;

    internal bool HasChanges => _claims.Count != 0 || _add.Count != 0;

    internal void CheckGroups(TileWorldDocument world, TileItemGroup<TValue>[] groups, bool forward)
    {
        if (groups.Length == 0) return;
        if (groups.Length == 1)
        {
            var group = groups[0];
            var region = RequireRegion(world, group.Region);
            var expected = forward ? group.Before : group.After;
            var target = forward ? group.After : group.Before;
            TWriterKey writerKey = GroupKey(expected, target);
            var places = new List<TItem>(expected.Length);
            foreach (var item in list(region).Items)
                if (KeyComparer.Equals(key(values(item)), writerKey)) places.Add(item);
            PlanGroup(region, expected, target, places);
            return;
        }
        foreach (var groupsAt in groups.GroupBy(group => group.Region))
        {
            var region = RequireRegion(world, groupsAt.Key);
            var placesByKey = new Dictionary<TWriterKey, List<TItem>>();
            foreach (var group in groupsAt) placesByKey.Add(GroupKey(group.Before, group.After), []);
            foreach (var item in list(region).Items)
                if (placesByKey.TryGetValue(key(values(item)), out var places)) places.Add(item);
            foreach (var group in groupsAt)
            {
                var expected = forward ? group.Before : group.After;
                var target = forward ? group.After : group.Before;
                PlanGroup(region, expected, target, placesByKey[GroupKey(expected, target)]);
            }
        }
    }

    private TWriterKey GroupKey(TValue[] first, TValue[] second) => key(first.Length == 0 ? second[0] : first[0]);

    private void PlanGroup(TileRegion region, TValue[] expected, TValue[] target, List<TItem> places)
    {
        TValue sample = expected.Length == 0 ? target[0] : expected[0];
        if (places.Count != expected.Length) throw conflict(region.Coord, sample);
        for (int i = 0; i < expected.Length; i++)
            if (!same(values(places[i]), expected[i])) throw conflict(region.Coord, sample);
        var claimed = Claims(region);
        foreach (var item in places) claimed.Add(item);
        for (int i = 0; i < target.Length; i++)
        {
            var anchor = i < places.Count ? places[i] : null;
            _add.Add(new(region, anchor is null ? int.MaxValue : slot(anchor), target[i], anchor, _add.Count));
        }
    }

    internal void ClaimWhole(TileRegion region)
    {
        var rows = list(region);
        if (rows.Count == 0) return;
        (_wholeDepartures ??= []).Add(region);
        var claims = Claims(region);
        foreach (var item in rows.Items) claims.Add(item);
    }

    internal void PlaceWhole(TileRegion region, TileListMark<TItem, TValue> rows)
    {
        for (int i = 0; i < rows.Count; i++) _add.Add(new(region, i, rows[i].Value, null, _add.Count));
    }

    internal void Check(TileWorldDocument world, TileItemChange<TValue>[] changes, bool forward, bool matchesOnly)
    {
        if (!matchesOnly && changes.Length != 0 && (forward ? changes[0].Before is null : changes[0].After is null))
            _add.EnsureCapacity(checked(_add.Count + changes.Length));
        foreach (var change in changes)
        {
            var (expect, oldRegion, index) = forward
                ? (change.Before, change.RegionBefore, change.IndexBefore)
                : (change.After, change.RegionAfter, change.IndexAfter);
            var (target, nextRegion, nextIndex) = forward
                ? (change.After, change.RegionAfter, change.IndexAfter)
                : (change.Before, change.RegionBefore, change.IndexBefore);
            TItem? matched = null;
            TileRegion? source = null;
            if (expect is not null)
            {
                source = RequireRegion(world, oldRegion!.Value);
                matched = Take(source, expect, index);
            }
            else if (matchesOnly && nextRegion is { } coord)
            {
                var region = RequireRegion(world, coord);
                TWriterKey missing = key(target!);
                foreach (var item in list(region).Items)
                    if (KeyComparer.Equals(key(values(item)), missing)) throw conflict(coord, target!);
            }
            if (matchesOnly) continue;
            if (target is not null)
            {
                var anchor = oldRegion == nextRegion ? matched : null;
                _add.Add(new(RequireRegion(world, nextRegion!.Value), anchor is null ? nextIndex : slot(anchor), target, anchor, _add.Count));
            }
        }
    }

    private static TileRegion RequireRegion(TileWorldDocument world, RegionCoord key) =>
        world.GetRegion(key) ?? throw TileEditConflicts.Region(key);

    private TItem Take(TileRegion region, TValue expected, int index)
    {
        var claimed = Claims(region);
        var candidates = list(region);
        if ((uint)index < (uint)candidates.Count && same(values(candidates[index]), expected) && claimed.Add(candidates[index]))
            return candidates[index];
        foreach (var item in candidates.Items)
            if (!claimed.Contains(item) && same(values(item), expected))
            {
                claimed.Add(item);
                return item;
            }
        throw conflict(region.Coord, expected);
    }

    private HashSet<TItem> Claims(TileRegion region)
    {
        if (!_claims.TryGetValue(region, out var claimed))
            _claims.Add(region, claimed = new(ReferenceEqualityComparer.Instance));
        return claimed;
    }

    internal void CountIncoming(TileReplayKeys<TKey> keys)
    {
        foreach (var row in _add) keys.Add(identity(row.Value), row.Region.Coord);
    }

    internal bool Removes(TileRegion region, TItem row) => _claims.TryGetValue(region, out var claimed) && claimed.Contains(row);

    internal void ForEachClaim(Action<TItem> action)
    {
        foreach (var rows in _claims.Values)
            foreach (var row in rows) action(row);
    }

    internal void Remove()
    {
        PreparePlacements();
        foreach (var (region, rows) in _detach)
        {
            var items = list(region);
            if (rows.Count == 1) items.RemoveAt(slot(rows[0]));
            else items.RemoveAll(new HashSet<TItem>(rows, ReferenceEqualityComparer.Instance).Contains);
            region.Dirty = true;
        }
    }

    internal void Insert(Action<TileRegion,TItem>? indexed = null, Action<TileRegion,TItem[]>? indexedBatch = null)
    {
        if (_claims.Count == 0 && _add.Count > 1 && TryAppend(indexedBatch)) return;
        foreach (var row in _add)
        {
            var items = list(row.Region);
            var item = row.Item ?? create(row.Value);
            if (row.Item is not null && !same(values(item), row.Value)) assign(item, row.Value);
            if (row.Anchor is null || !ReferenceEquals(row.Anchor, item))
                items.Insert(Math.Min(row.Index, items.Count), item);
            indexed?.Invoke(row.Region, item);
            row.Region.Dirty = true;
        }
    }

    private bool TryAppend(Action<TileRegion,TItem[]>? indexedBatch)
    {
        var region = _add[0].Region;
        var items = list(region);
        for (int i = 0; i < _add.Count; i++)
        {
            var row = _add[i];
            if (row.Region != region || row.Index < items.Count + i) return false;
        }
        var added = new TItem[_add.Count];
        for (int i = 0; i < added.Length; i++) added[i] = create(_add[i].Value);
        items.AddFreshRows(added);
        indexedBatch?.Invoke(region, added);
        region.Dirty = true;
        return true;
    }

    private void PreparePlacements()
    {
        if (_add.Count == 0)
        {
            foreach (var (region, rows) in _claims)
                if (_wholeDepartures?.Contains(region) != true) _detach.Add(region, [.. rows]);
            return;
        }
        if (_claims.Count == 0)
        {
            SortPlacements();
            return;
        }
        if (_claims.Count == 1 && _add.Count <= 1)
        {
            foreach (var (region, rows) in _claims)
            {
                if (rows.Count != 1) break;
                foreach (var item in rows)
                {
                    if (_add.Count == 1 && EqualityComparer<TKey>.Default.Equals(identity(values(item)), identity(_add[0].Value)))
                        _add[0] = _add[0] with { Item = item };
                    if (_wholeDepartures?.Contains(region) == true
                        ? _add[0].Item is not null
                        : _add[0].Item is null || !ReferenceEquals(_add[0].Anchor, _add[0].Item))
                        _detach.Add(region, [item]);
                    return;
                }
            }
        }

        var stock = new Dictionary<TKey, List<TItem?>>();
        foreach (var rows in _claims.Values)
        {
            var ordered = new List<TItem>(rows);
            ordered.Sort((a, b) => slot(a).CompareTo(slot(b)));
            foreach (var item in ordered)
            {
                TKey id = identity(values(item));
                if (!stock.TryGetValue(id, out var available)) stock.Add(id, available = []);
                available.Add(item);
            }
        }
        TakeFromStock(equal: true);
        TakeFromStock(equal: false);

        var anchors = new HashSet<TItem>(ReferenceEqualityComparer.Instance);
        var staying = new HashSet<TItem>(ReferenceEqualityComparer.Instance);
        HashSet<TItem>? reused = _wholeDepartures is null ? null : new(ReferenceEqualityComparer.Instance);
        foreach (var row in _add)
        {
            if (row.Item is { } item) reused?.Add(item);
            if (row.Anchor is not { } anchor) continue;
            anchors.Add(anchor);
            if (ReferenceEquals(anchor, row.Item)) staying.Add(anchor);
        }
        foreach (var (region, rows) in _claims)
        {
            bool whole = _wholeDepartures?.Contains(region) == true;
            List<int> dropped = [];
            foreach (var item in rows)
            {
                if (whole && !reused!.Contains(item)) continue;
                if (!staying.Contains(item))
                {
                    if (!_detach.TryGetValue(region, out var list)) _detach.Add(region, list = []);
                    list.Add(item);
                }
                if (!whole && !anchors.Contains(item)) dropped.Add(slot(item));
            }
            if (dropped.Count == 0) continue;
            dropped.Sort();
            for (int i = 0; i < _add.Count; i++)
            {
                var row = _add[i];
                if (row.Anchor is null || row.Region != region) continue;
                int preceding = dropped.BinarySearch(row.Index);
                _add[i] = row with { Index = row.Index - ~preceding };
            }
        }
        SortPlacements();

        void TakeFromStock(bool equal)
        {
            for (int i = 0; i < _add.Count; i++)
            {
                var row = _add[i];
                if (row.Item is not null || !stock.TryGetValue(identity(row.Value), out var available)) continue;
                for (int j = 0; j < available.Count; j++)
                {
                    if (available[j] is not { } candidate || (equal && !same(values(candidate), row.Value))) continue;
                    _add[i] = row with { Item = candidate };
                    available[j] = null;
                    break;
                }
            }
        }
    }

    private void SortPlacements()
    {
        for (int i = 1; i < _add.Count; i++)
            if (ComparePlacements(_add[i - 1], _add[i]) > 0)
            {
                _add.Sort(ComparePlacements);
                return;
            }
    }

    private static int ComparePlacements(Placement a, Placement b)
    {
        if ((a.Anchor is null) != (b.Anchor is null)) return a.Anchor is null ? 1 : -1;
        int index = a.Index.CompareTo(b.Index);
        return index != 0 ? index : a.Order.CompareTo(b.Order);
    }
}
