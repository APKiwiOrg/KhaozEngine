using System;
using System.Collections.Generic;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipCutRefusals
{
    readonly record struct Pair(int First, int Second);
    readonly record struct Range(int Start, int End);

    readonly MapMembershipSpaceTree _tree;
    readonly MapMembershipPart[] _parts;
    readonly Pair[] _ranks;
    readonly List<Range>?[] _ranges;
    readonly int _leaves;
    int _count;

    internal MapMembershipCutRefusals(MapMembershipSpaceTree tree, MapMembershipPart[] parts)
    {
        _tree = tree;
        _parts = parts;
        _leaves = tree.Count + 1;
        _ranks = new Pair[2 * _leaves];
        _ranges = new List<Range>?[tree.Ids.Length];
    }

    internal void Add(int row, int part)
    {
        int position = row >= 0 ? _tree.Starts[row] : _tree.Count;
        ref var candidates = ref _ranks[_leaves + position];
        candidates = Offer(candidates, part + 1);
        _count++;
    }

    internal void Finish()
    {
        if (_count == 0) return;
        for (int i = _leaves - 1; i > 0; i--)
        {
            var right = _ranks[2 * i + 1];
            _ranks[i] = Offer(Offer(_ranks[2 * i], right.First), right.Second);
        }
        // A matching alias covers its whole subtree. Nested aliases of that owner add no coverage.
        for (int i = 0; i < _tree.Count; i++)
        {
            int row = _tree.Order[i];
            if (!_tree.BrokenCuts[row]) continue;
            var ranges = _ranges[_tree.Owners[row]] ??= [];
            if (ranges.Count == 0 || i >= ranges[^1].End) ranges.Add(new(i, _tree.Ends[row]));
        }
    }

    internal int FirstUnmatched(int target, string exceptOwner)
    {
        int first = 0, start = 0;
        if (target >= 0 && _ranges[target] is { } ranges)
            foreach (var range in ranges)
            {
                Find(start, range.Start);
                start = range.End;
            }
        Find(start, _leaves);
        return first - 1;

        void Find(int from, int to)
        {
            int end = _leaves + to;
            for (int i = _leaves + from; i < end; i /= 2, end /= 2)
            {
                if ((i & 1) != 0) Consider(_ranks[i++]);
                if ((end & 1) != 0) Consider(_ranks[--end]);
            }
        }
        void Consider(Pair pair)
        {
            int candidate = pair.First;
            if (candidate != 0 && _parts[candidate - 1].Owner == exceptOwner) candidate = pair.Second;
            if (candidate != 0 && (first == 0 || candidate < first)) first = candidate;
        }
    }

    Pair Offer(Pair pair, int candidate)
    {
        if (candidate == 0) return pair;
        if (pair.First == 0) return new(candidate, 0);
        string owner = _parts[candidate - 1].Owner;
        if (owner == _parts[pair.First - 1].Owner) return pair with { First = Math.Min(candidate, pair.First) };
        if (candidate < pair.First) return new(candidate, pair.First);
        return pair with { Second = pair.Second == 0 ? candidate : Math.Min(candidate, pair.Second) };
    }
}
