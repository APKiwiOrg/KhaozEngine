using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipPointCuts
{
    internal const int DirectParts = 4;
    enum Kind { Active, Below, Above }

    struct Pair
    {
        internal int First, Second;
    }

    struct Summary
    {
        internal Pair Active, Below, Above;
    }

    readonly MapMembershipSpaceTree _tree;
    readonly MapMembershipPointScratch _scratch;
    readonly Summary[] _targets;
    readonly Summary[] _descendants;
    readonly int[] _targetsSeen, _rowsSeen, _pending, _visited;
    int _generation, _visitCount;
    MapMembershipCutRefusals? _refusals;
    Dictionary<(int, string), int>? _unmatched;
    MapMembershipPart[] Parts => _scratch.Raw;

    internal MapMembershipPointCuts(MapMembershipSpaceTree tree, MapMembershipPointScratch scratch)
    {
        _tree = tree;
        _scratch = scratch;
        _targets = new Summary[tree.Ids.Length];
        _descendants = new Summary[tree.Ids.Length];
        _targetsSeen = new int[tree.Ids.Length];
        _rowsSeen = new int[tree.Ids.Length];
        _pending = new int[tree.Ids.Length];
        _visited = new int[tree.Ids.Length];
    }

    internal void Build(MapExactValue height)
    {
        _generation = unchecked(_generation + 1);
        if (_generation == 0)
        {
            Array.Clear(_targetsSeen);
            Array.Clear(_rowsSeen);
            _generation = 1;
        }
        _visitCount = 0;
        _refusals = null;
        _unmatched = null;
        var tree = _tree;
        string? activeOwner = null;
        bool differentActiveOwners = false;
        for (int i = 0; i < _scratch.RawCount; i++)
        {
            var part = Parts[i];
            if (!MapMembershipPointKernel.Contains(part, height)) continue;
            activeOwner ??= part.Owner;
            differentActiveOwners |= part.Owner != activeOwner;
            int target = tree.Find(Occupied(part));
            if (target < 0 || _targetsSeen[target] == _generation) continue;
            _targetsSeen[target] = _generation;
            _targets[target] = default;
        }
        if (activeOwner is null) return;

        for (int i = 0; i < _scratch.RawCount; i++)
        {
            var part = Parts[i];
            if (!differentActiveOwners && part.Owner == activeOwner) continue;
            int space = tree.Find(Occupied(part));
            int parent = space < 0 ? MapMembershipSpaceTree.Broken : tree.Parents[space];
            if (parent == MapMembershipSpaceTree.None) continue;
            if (space < 0 || tree.Roots[space] < 0 || tree.Owners[parent] < 0)
            {
                (_refusals ??= new(tree, index => Parts[index].Owner)).Add(MapMembershipSpaceTree.None, i);
                continue;
            }
            if (tree.BrokenCuts[parent]) (_refusals ??= new(tree, index => Parts[index].Owner)).Add(parent, i);
            Link(parent);
            Kind kind = part.Lower.CompareTo(height) > 0 ? Kind.Above :
                part.Upper is { } end && end.CompareTo(height) <= 0 ? Kind.Below : Kind.Active;
            Offer(ref Cuts(ref _descendants[parent], kind), kind, i + 1);
        }

        for (int i = 0; i < _visitCount; i++)
            for (int row = _visited[i]; row >= 0 && _pending[row] == 0;)
            {
                _pending[row] = -1;
                var selected = _descendants[row];
                int owner = tree.Owners[row];
                if (_targetsSeen[owner] == _generation) Merge(ref _targets[owner], selected);
                int parent = tree.CutParent(row);
                if (parent >= 0)
                {
                    Merge(ref _descendants[parent], selected);
                    _pending[parent]--;
                }
                row = parent;
            }
        if (_refusals is not null)
        {
            _refusals.Finish();
            _unmatched = [];
        }
    }

    void Link(int row)
    {
        bool hasChild = false;
        for (; row >= 0; row = _tree.CutParent(row))
        {
            if (_rowsSeen[row] == _generation)
            {
                if (hasChild) _pending[row]++;
                return;
            }
            _rowsSeen[row] = _generation;
            _pending[row] = hasChild ? 1 : 0;
            _descendants[row] = default;
            _visited[_visitCount++] = row;
            hasChild = true;
        }
    }

    internal bool TryCarve(IMapMembershipPointInput input, MapMembershipPart part, out MapMembershipPart selected)
    {
        selected = default;
        string occupied = Occupied(part);
        int row = _tree.Find(occupied);
        if (_refusals is not null)
        {
            var key = (row, part.Owner);
            if (!_unmatched!.TryGetValue(key, out int unmatched))
                _unmatched[key] = unmatched = _refusals.FirstUnmatched(row, part.Owner);
            if (unmatched >= 0) _ = input.Ancestor(occupied, Occupied(Parts[unmatched]));
        }
        var cuts = row >= 0 && _targetsSeen[row] == _generation ? _targets[row] : default;
        if (Choose(cuts.Active, part.Owner) is not null) return false;
        var low = Choose(cuts.Below, part.Owner);
        var high = Choose(cuts.Above, part.Owner);
        if (low is { } below && below.Upper!.Value.CompareTo(part.Lower) <= 0) low = null;
        if (high is { } above && part.Upper is { } top && above.Lower.CompareTo(top) >= 0) high = null;
        selected = input.Carve(part, low?.Upper ?? part.Lower, high?.Lower ?? part.Upper, low, high);
        return true;
    }

    internal static string Occupied(MapMembershipPart part) => part.Cold?.SpaceId ?? part.OccupiedSpaceId ?? part.Space.Id;

    static ref Pair Cuts(ref Summary summary, Kind kind)
    {
        if (kind == Kind.Active) return ref summary.Active;
        if (kind == Kind.Below) return ref summary.Below;
        return ref summary.Above;
    }

    void Merge(ref Summary into, Summary from)
    {
        MergePair(ref into.Active, Kind.Active, from.Active);
        MergePair(ref into.Below, Kind.Below, from.Below);
        MergePair(ref into.Above, Kind.Above, from.Above);
    }

    void MergePair(ref Pair into, Kind kind, Pair from)
    {
        Offer(ref into, kind, from.First);
        Offer(ref into, kind, from.Second);
    }

    // Two distinct owners suffice when a target filters out cuts from its own owner.
    void Offer(ref Pair pair, Kind kind, int candidate)
    {
        if (candidate == 0) return;
        if (pair.First == 0) pair.First = candidate;
        else if (Parts[pair.First - 1].Owner == Parts[candidate - 1].Owner)
        {
            if (Before(kind, candidate, pair.First)) pair.First = candidate;
        }
        else if (Before(kind, candidate, pair.First))
        {
            pair.Second = pair.First;
            pair.First = candidate;
        }
        else if (pair.Second == 0 || Before(kind, candidate, pair.Second)) pair.Second = candidate;
    }

    bool Before(Kind kind, int left, int right)
    {
        _scratch.CutComparisons++;
        var a = Parts[left - 1];
        var b = Parts[right - 1];
        if (kind == Kind.Below && a.Upper != b.Upper) return a.Upper!.Value.CompareTo(b.Upper!.Value) > 0;
        int lower = a.Lower.CompareTo(b.Lower);
        if (lower != 0) return lower < 0;
        int space = StringComparer.Ordinal.Compare(Occupied(a), Occupied(b));
        return space < 0 || space == 0 && left < right;
    }

    MapMembershipPart? Choose(Pair pair, string owner)
    {
        int candidate = pair.First;
        if (candidate != 0 && Parts[candidate - 1].Owner == owner) candidate = pair.Second;
        return candidate == 0 ? null : Parts[candidate - 1];
    }
}
