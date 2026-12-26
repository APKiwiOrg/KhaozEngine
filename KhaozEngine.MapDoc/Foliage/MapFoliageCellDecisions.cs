using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Spaces;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Support;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Foliage;

/// <summary>Shares the foliage projection of successful exact selections over proven cells.</summary>
internal sealed class MapFoliageCellDecisions(MapFoliageSupportGrid grid, MapFoliageCellProof proof)
{
    internal readonly record struct Decision(MapFoliageCellCheck Check, string? Space);
    internal readonly record struct Probe(MapFoliageSupportGrid? Grid, long X, long Z, MapFoliageSupportCell? Cell, Decision Decision);

    readonly ConcurrentDictionary<MapFoliageSupportCell, Decision> _decisions = new(concurrencyLevel: 1, capacity: grid.Cells.Count);

    internal static MapFoliageCellDecisions? Create(MapPreparedSupport support, MapBoundFaceContext context,
        MapFoliageSupportGrid grid, MapSupportBinding binding, MapExactRect window,
        MapPreparedFoliageMembership? membership, MapFoliageCandidateSupport owner)
    {
        if (CapacityDemandDiagnostics.IsObserved || MapFoliageEvaluationWork.Current is { EveryCellForTests: true }) return null;
        // Covers the index, proof controls and rectangles before any of them are retained under admission.
        long bytes = 2048 + 192L * grid.Cells.Count + 512L * support.Records.Length +
            256L * (support.View.Witness.Present.Count + support.View.Surfaces.Count);
        if (membership is not null && !membership.KeepCells(owner, bytes)) return null;
        var proof = MapFoliageCellProof.Create(support, context, grid, binding, window);
        if (proof is not null) return new(grid, proof);
        membership?.ReleaseCells();
        return null;
    }

    internal Probe Read(MapExactXz point)
    {
        var observed = MapFoliageEvaluationWork.Current;
        if (CapacityDemandDiagnostics.IsObserved || observed is { EveryCellForTests: true }) return default;

        long x = point.X.Floor(), z = grid.Surface.Frame.RowDirection == MapRowDirection.NegativeZ
            ? checked(-point.Z.Ceiling()) : point.Z.Floor();
        if (!grid.Cells.TryGetValue((x, z), out var cell)) return default;
        _decisions.TryGetValue(cell, out var decision);
        if (decision.Check == MapFoliageCellCheck.Constant && observed is not null)
        {
            observed.CellHits++;
            observed.DecidedPoints++;
        }
        return new(grid, x, z, cell, decision);
    }

    internal void Remember(Probe probe, MapSupportResult result)
    {
        if (probe.Cell is not { } cell || probe.Decision.Check != MapFoliageCellCheck.Unchecked) return;
        var check = MapFoliageCellCheck.ExactResult;
        if (result.Status == MapSupportStatus.Supported && result.Face is { } face &&
            face.Patch == cell.Key && face.Primitive == cell.SlotCell && face.OwnerId == cell.Key.SurfaceId)
        {
            try { check = proof.Check(probe.X, probe.Z, cell); }
            catch (Exception error) when (error is MapDocumentException or MapBoundContextException or MapExactOverflowException or OverflowException)
            { check = MapFoliageCellCheck.Faces; }
        }
        if (!_decisions.TryAdd(cell, new(check, check == MapFoliageCellCheck.Constant ? result.SpaceId : null))) return;
        if (MapFoliageEvaluationWork.Current is { } observed)
        {
            observed.CellChecks[check] = observed.CellChecks.GetValueOrDefault(check) + 1;
            if (check == MapFoliageCellCheck.Constant) observed.DecidedPoints++;
        }
    }
}
