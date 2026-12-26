using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.MapDoc.Water;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Optional membership inventory with the lifetime of a single foliage generation chunk.</summary>
internal sealed class MapPreparedFoliageMembership : IDisposable
{
    readonly MapPreparationLedger.OptionalWorkspace? _workspace;
    MapPreparedPointMembership? _membership;
    MapFoliageCandidateSupport? _cellOwner;
    Dictionary<MapPrismDomain, MapWaterDomain>? _polygons;
    Dictionary<(string Owner, string Role), MapOccupiedBoundary>? _boundaries;

    MapPreparedFoliageMembership(MapSceneAdmission admission) => _workspace = admission.OptionalWorkspace(Drop);

    internal static MapPreparedFoliageMembership? Begin() =>
        MapFoliageEvaluationWork.Current is not { EveryPrismForTests: true } && MapSceneAdmission.Current is { } admission
            ? new(admission) : null;

    internal MapPreparedPointMembership? Get(MapScopedSurfaces view, MapTopologyRecord[] records)
    {
        if (_membership is not null) return _membership;
        if (_workspace is not { Active: true }) return null;
        long controls = 1024 + 128L * records.Length + 1536L * records.Count(r => r is MapPrismDomain);
        return _workspace.TryReserve(controls) ? _membership = new(view, records, this) : null;
    }

    internal bool KeepCells(MapFoliageCandidateSupport owner, long bytes)
    {
        if (_cellOwner is not null || _workspace?.TryReserve(bytes) != true || !_workspace.Active) return false;
        _cellOwner = owner;
        return true;
    }

    internal void ReleaseCells(MapFoliageCandidateSupport owner, long bytes)
    {
        if (!ReferenceEquals(_cellOwner, owner)) return;
        _cellOwner = null;
        _workspace?.Release(bytes);
    }

    internal MapWaterDomain Polygon(MapScopedSurfaces view, MapPrismDomain prism)
    {
        if (_polygons?.TryGetValue(prism, out var existing) == true) return existing;
        long pieces = (long)prism.Footprint.Rects.Count + prism.Footprint.Rings.Count;
        // Covers the wide and narrow vertices, per-piece bounds, arrays and dictionary storage.
        long bytes = 1024 + 1024 * (pieces + MapPrismGeometry.Cost(prism));
        if (_workspace?.TryReserve(bytes) != true) return MapPrismGeometry.CompilePolygon(view, prism);
        try
        {
            var polygon = MapPrismGeometry.CompilePolygon(view, prism);
            if (_membership is not null) (_polygons ??= new(ReferenceEqualityComparer.Instance)).Add(prism, polygon);
            return polygon;
        }
        catch { _workspace.Release(bytes); throw; }
    }

    internal MapOccupiedBoundary Boundary(MapScopedSurfaces view, string owner, string role)
    {
        if (_boundaries?.TryGetValue((owner, role), out var existing) == true) return existing;
        var boundary = MapOccupiedPartitions.Boundary(view, owner, role);
        if (_workspace?.TryReserve(512) == true) (_boundaries ??= new()).Add((owner, role), boundary);
        return boundary;
    }

    void Drop()
    {
        _cellOwner?.DropCells();
        _cellOwner = null;
        _membership?.Detach();
        _membership = null;
        _boundaries = null;
        _polygons = null;
    }

    public void Dispose() => _workspace?.Dispose();
}
