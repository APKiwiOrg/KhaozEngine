using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Water;

/// <summary>Shares one piece-bounds index across a body's footprint rectangles.</summary>
internal sealed class MapWaterFootprintOverlap(MapWaterDomain domain) : IDisposable
{
    readonly MapSceneAdmission? _admission = MapSceneAdmission.Current;
    MapBoundsIndex? _index;
    MapPreparationReservation? _workspace;

    internal bool Meets(MapWaterDomain footprint, MapWaterWorkBudget pairs)
    {
        var bounds = footprint.PieceBounds(0);
        if (!domain.Extent.OverlapsOpen(bounds)) return false;
        if (domain.Pieces.Count <= 8) return MapWaterDomain.OverlapsPositively(domain, footprint, pairs);
        _index ??= Build();

        using var preparation = _admission?.BeginPreparation();
        var selected = _index.Overlapping(bounds, pairs, _admission);
        if (selected.Count == 0) return false;
        int total = selected.Count + 1;
        _admission?.ReserveBytes(checked(512L + 256L * total * (1 + BitOperations.Log2((uint)total))));
        var candidates = new List<(MapWaterDomain Domain, int Piece)>(total);
        foreach (int piece in selected) candidates.Add((domain, piece));
        candidates.Add((footprint, 0));
        int split = selected.Count;
        return MapWaterDomain.OverlappingPairs(candidates, (_, b) => b == split, pairs).Any();
    }

    MapBoundsIndex Build()
    {
        _workspace = _admission?.Workspace();
        _workspace?.Reserve(checked(512L + 512L * domain.Pieces.Count));
        return new(domain.PieceBoxes);
    }

    public void Dispose() => _workspace?.Dispose();
}
