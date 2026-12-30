using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipColumnBands(MapSpaceBoundsPart[] ordered)
{
    internal const int Empty = -1;
    readonly record struct Band(int Left, int Right, int First, int LastEnd, int LastGap);
    readonly List<Band> _nodes = [];
    internal int Comparisons { get; private set; }
    internal int PeakNodes { get; private set; }
    internal int Count => _nodes.Count;

    internal void Rewind(int count) => _nodes.RemoveRange(count, _nodes.Count - count);

    int Add(int left, int right, int first, int end, int gap)
    {
        int index = _nodes.Count;
        _nodes.Add(new(left, right, first, end, gap));
        PeakNodes = Math.Max(PeakNodes, _nodes.Count);
        return index;
    }

    internal int Set(int root, int rank, bool present) => Set(root, 0, ordered.Length, rank, present);

    int Set(int root, int start, int end, int rank, bool present)
    {
        if (root == Empty && !present) return Empty;
        if (end - start == 1) return present ? root != Empty ? root : Add(Empty, Empty, rank, rank, rank) : Empty;
        int middle = start + (end - start) / 2;
        int left = root != Empty ? _nodes[root].Left : Empty;
        int right = root != Empty ? _nodes[root].Right : Empty;
        if (rank < middle)
        {
            int updated = Set(left, start, middle, rank, present);
            return updated == left ? root : Join(updated, right);
        }
        int next = Set(right, middle, end, rank, present);
        return next == right ? root : Join(left, next);
    }

    internal int Merge(int a, int b)
    {
        if (a == Empty) return b;
        if (b == Empty || a == b) return a;
        var lhs = _nodes[a];
        var rhs = _nodes[b];
        if (lhs.Left == Empty && lhs.Right == Empty) return a;
        return Join(Merge(lhs.Left, rhs.Left), Merge(lhs.Right, rhs.Right));
    }

    int Join(int left, int right)
    {
        if (left == Empty && right == Empty) return Empty;
        if (left == Empty || right == Empty)
        {
            var only = _nodes[left == Empty ? right : left];
            return Add(left, right, only.First, only.LastEnd, only.LastGap);
        }
        var a = _nodes[left];
        var b = _nodes[right];
        var leftEnd = ordered[a.LastEnd].Upper;
        var rightEnd = ordered[b.LastEnd].Upper;
        Comparisons += 2;
        int end = leftEnd is null || rightEnd is { } upper && leftEnd.Value.CompareTo(upper) >= 0 ? a.LastEnd : b.LastEnd;
        // A prefix ending at or beyond the last gap covers every earlier gap of the right half.
        int gap = leftEnd is null || leftEnd.Value.CompareTo(ordered[b.LastGap].Lower) >= 0 ? a.LastGap : b.LastGap;
        return Add(left, right, a.First, end, gap);
    }

    internal void Carve(MapSpaceBoundsPart part, int band, Action<MapSpaceBoundsPart> emit)
    {
        var cursor = part.Lower;
        var lowerBoundary = part.LowerBoundary!;
        if (Visit(band) && (part.Upper is not { } top || cursor.CompareTo(top) < 0))
            emit(part with { Lower = cursor, LowerBoundaryId = lowerBoundary.OwnerId, LowerBoundary = lowerBoundary });

        bool Visit(int index)
        {
            if (index == Empty) return true;
            var cuts = _nodes[index];
            var end = ordered[cuts.LastEnd];
            var first = ordered[cuts.First];
            Comparisons++;
            if (end.Upper is { } last && last.CompareTo(cursor) <= 0) return true;
            Comparisons++;
            if (part.Upper is { } ceiling && first.Lower.CompareTo(ceiling) >= 0) return true;
            Comparisons++;
            if (ordered[cuts.LastGap].Lower.CompareTo(cursor) <= 0) return Advance(end);
            if (cuts.Left != Empty || cuts.Right != Empty) return Visit(cuts.Left) && Visit(cuts.Right);
            emit(part with
            {
                Lower = cursor,
                LowerBoundaryId = lowerBoundary.OwnerId,
                LowerBoundary = lowerBoundary,
                Upper = first.Lower,
                UpperBoundaryId = first.LowerBoundaryId,
                UpperBoundary = first.LowerBoundary
            });
            return Advance(first);
        }

        bool Advance(MapSpaceBoundsPart cut)
        {
            if (cut.Upper is not { } upper) return false;
            cursor = upper;
            lowerBoundary = cut.UpperBoundary!;
            return true;
        }
    }
}
