using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Storage;
using static KhaozEngine.MapDoc.Spaces.MapMembershipColumnBands;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipColumnCuts
{
    readonly MapMembershipSpaceTree _tree;
    readonly MapMembershipColumnBands _bands;
    readonly int[] _descendants, _first, _next;
    readonly Dictionary<string, List<int>> _byOwner = new(StringComparer.Ordinal);
    readonly int _permanentNodes;
    (int Row, string Owner)? _active;
    int _target;
    readonly MapMembershipCutRefusals? _refusals;
    readonly List<MapSpaceBoundsPart> _raw;
    int _ordering;

    internal MapMembershipColumnCuts(MapMembershipSpaceTree tree, List<MapSpaceBoundsPart> raw)
    {
        _tree = tree;
        _raw = raw;
        var ranks = Enumerable.Range(0, raw.Count).ToArray();
        Array.Sort(ranks, Compare);
        _bands = new(ranks.Select(index => raw[index]).ToArray());
        int spaces = tree.Ids.Length;
        _descendants = new int[spaces];
        _first = new int[spaces];
        _next = new int[spaces];
        Array.Fill(_descendants, Empty);
        Array.Fill(_first, -1);
        for (int rank = 0; rank < ranks.Length; rank++)
        {
            int index = ranks[rank];
            var part = raw[index];
            int space = tree.Find(part.SpaceId);
            int parent = space < 0 ? MapMembershipSpaceTree.Broken : tree.Parents[space];
            if (parent == MapMembershipSpaceTree.None) continue;
            if (space < 0 || tree.Roots[space] < 0 || tree.Owners[parent] < 0)
            {
                (_refusals ??= new(tree, i => raw[i].Owner)).Add(MapMembershipSpaceTree.None, index);
                continue;
            }
            if (tree.BrokenCuts[parent]) (_refusals ??= new(tree, i => raw[i].Owner)).Add(parent, index);
            _descendants[parent] = _bands.Set(_descendants[parent], rank, true);
            if (!_byOwner.TryGetValue(part.Owner, out var owned)) _byOwner.Add(part.Owner, owned = []);
            owned.Add(rank);
        }
        for (int i = tree.Count - 1; i >= 0; i--)
        {
            int row = tree.Order[i];
            int parent = tree.CutParent(row);
            if (parent >= 0) _descendants[parent] = _bands.Merge(_descendants[parent], _descendants[row]);
        }
        _permanentNodes = _bands.Count;
        var ends = new int[spaces];
        for (int i = 0; i < tree.Count; i++)
        {
            int row = tree.Order[i], owner = tree.Owners[row];
            // An outer alias contributes the cuts of every nested alias with the same owner.
            if (i < ends[owner]) continue;
            ends[owner] = tree.Ends[row];
            if (_descendants[row] == Empty) continue;
            _next[row] = _first[owner];
            _first[owner] = row;
        }
        _refusals?.Finish();

        int Compare(int a, int b)
        {
            _ordering++;
            int lower = raw[a].Lower.CompareTo(raw[b].Lower);
            if (lower != 0) return lower;
            int space = StringComparer.Ordinal.Compare(raw[a].SpaceId, raw[b].SpaceId);
            return space != 0 ? space : a.CompareTo(b);
        }
    }

    internal int Comparisons => _ordering + _bands.Comparisons;
    internal int PeakNodes => _bands.PeakNodes;

    internal void Carve(MapScopedSurfaces view, MapSpaceBoundsPart part, Action<MapSpaceBoundsPart> emit)
    {
        int row = _tree.Find(part.SpaceId);
        int failed = _refusals?.FirstUnmatched(row, part.Owner) ?? -1;
        if (failed >= 0) _ = MapOccupiedPartitions.Ancestor(view, part.SpaceId, _raw[failed].SpaceId);

        var key = (row, part.Owner);
        if (_active != key)
        {
            _bands.Rewind(_permanentNodes);
            _target = Empty;
            for (int source = row >= 0 ? _first[row] : -1; source >= 0; source = _next[source])
                _target = _bands.Merge(_target, _descendants[source]);
            if (_target != Empty && _byOwner.TryGetValue(part.Owner, out var owned))
                foreach (int rank in owned) _target = _bands.Set(_target, rank, false);
            _active = key;
        }
        _bands.Carve(part, _target, emit);
    }
}
