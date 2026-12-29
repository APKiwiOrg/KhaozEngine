using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Storage;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipColumnCuts
{
    readonly MapMembershipSpaceTree _tree;
    readonly MapMembershipColumnBands _bands;
    readonly MapMembershipColumnBands.Band?[] _targets;
    readonly Dictionary<string, List<int>> _byOwner = new(StringComparer.Ordinal);
    readonly Dictionary<(int, string), MapMembershipColumnBands.Band?> _carving = [];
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
        _targets = new MapMembershipColumnBands.Band?[tree.Ids.Length];
        var descendants = new MapMembershipColumnBands.Band?[tree.Ids.Length];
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
            descendants[parent] = _bands.Set(descendants[parent], rank, true);
            if (!_byOwner.TryGetValue(part.Owner, out var owned)) _byOwner.Add(part.Owner, owned = []);
            owned.Add(rank);
        }
        for (int i = tree.Count - 1; i >= 0; i--)
        {
            int row = tree.Order[i];
            int owner = tree.Owners[row];
            _targets[owner] = _bands.Merge(_targets[owner], descendants[row]);
            int parent = tree.CutParent(row);
            if (parent >= 0) descendants[parent] = _bands.Merge(descendants[parent], descendants[row]);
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

    internal void Carve(MapScopedSurfaces view, MapSpaceBoundsPart part, Action<MapSpaceBoundsPart> emit)
    {
        int row = _tree.Find(part.SpaceId);
        int failed = _refusals?.FirstUnmatched(row, part.Owner) ?? -1;
        if (failed >= 0) _ = MapOccupiedPartitions.Ancestor(view, part.SpaceId, _raw[failed].SpaceId);

        var key = (row, part.Owner);
        if (!_carving.TryGetValue(key, out var cuts))
        {
            cuts = row >= 0 ? _targets[row] : null;
            if (cuts is not null && _byOwner.TryGetValue(part.Owner, out var owned))
                foreach (int rank in owned) cuts = _bands.Set(cuts, rank, false);
            _carving.Add(key, cuts);
        }
        _bands.Carve(part, cuts, emit);
    }
}
