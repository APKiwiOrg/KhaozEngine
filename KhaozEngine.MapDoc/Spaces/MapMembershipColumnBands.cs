using System;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipColumnBands(MapSpaceBoundsPart[] ordered)
{
    internal sealed record Band(Band? Left, Band? Right, int First, int LastEnd, int LastGap);
    internal int Comparisons { get; private set; }

    internal Band? Set(Band? band, int rank, bool present) => Set(band, 0, ordered.Length, rank, present);

    Band? Set(Band? band, int start, int end, int rank, bool present)
    {
        if (band is null && !present) return null;
        if (end - start == 1) return present ? band ?? new(null, null, rank, rank, rank) : null;
        int middle = start + (end - start) / 2;
        return rank < middle ? Join(Set(band?.Left, start, middle, rank, present), band?.Right) :
            Join(band?.Left, Set(band?.Right, middle, end, rank, present));
    }

    internal Band? Merge(Band? a, Band? b)
    {
        if (a is null) return b;
        if (b is null || ReferenceEquals(a, b)) return a;
        if (a.Left is null && a.Right is null) return a;
        return Join(Merge(a.Left, b.Left), Merge(a.Right, b.Right));
    }

    Band? Join(Band? left, Band? right)
    {
        if (left is null && right is null) return null;
        if (left is null || right is null)
        {
            var only = (left ?? right)!;
            return new(left, right, only.First, only.LastEnd, only.LastGap);
        }
        var leftEnd = ordered[left.LastEnd].Upper;
        var rightEnd = ordered[right.LastEnd].Upper;
        Comparisons += 2;
        int end = leftEnd is null || rightEnd is { } upper && leftEnd.Value.CompareTo(upper) >= 0
            ? left.LastEnd : right.LastEnd;
        // A prefix ending at or beyond the last gap covers every earlier gap of the right half.
        int gap = leftEnd is null || leftEnd.Value.CompareTo(ordered[right.LastGap].Lower) >= 0
            ? left.LastGap : right.LastGap;
        return new(left, right, left.First, end, gap);
    }

    internal void Carve(MapSpaceBoundsPart part, Band? band, Action<MapSpaceBoundsPart> emit)
    {
        var cursor = part.Lower;
        var lowerBoundary = part.LowerBoundary!;
        if (Visit(band) && (part.Upper is not { } top || cursor.CompareTo(top) < 0))
            emit(part with { Lower = cursor, LowerBoundaryId = lowerBoundary.OwnerId, LowerBoundary = lowerBoundary });

        bool Visit(Band? cuts)
        {
            if (cuts is null) return true;
            var end = ordered[cuts.LastEnd];
            var first = ordered[cuts.First];
            Comparisons++;
            if (end.Upper is { } last && last.CompareTo(cursor) <= 0) return true;
            Comparisons++;
            if (part.Upper is { } ceiling && first.Lower.CompareTo(ceiling) >= 0) return true;
            Comparisons++;
            if (ordered[cuts.LastGap].Lower.CompareTo(cursor) <= 0) return Advance(end);
            if (cuts.Left is not null || cuts.Right is not null) return Visit(cuts.Left) && Visit(cuts.Right);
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
