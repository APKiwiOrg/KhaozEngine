using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

/// <summary>Reuses the geometry of successful footprint cells while each authored occurrence retains its own charges.</summary>
internal sealed class MapOccupiedFootprintCells : IDisposable
{
    [ThreadStatic] static long t_refinements;
    internal static long ThreadRefinements => t_refinements;
    internal static void CountRefinement() => t_refinements++;

    internal readonly record struct Key(MapPatchKey Lattice, int Cell, MapRecordRef Space, MapBoundRef Lower, MapBoundRef Upper);
    internal readonly record struct Row(int First, int End, long KernelVertices, long KernelRows);

    readonly MapSceneAdmission? _admission = MapPrismValidationWorkspace.Admission;
    MapPreparationLedger.OptionalWorkspace? _workspace;
    bool _opened;
    Dictionary<Key, Row>? _cells;

    internal bool TryGet(Key key, out Row row)
    {
        row = default;
        return _cells?.TryGetValue(key, out row) == true;
    }

    internal void Remember(Key key, Row row)
    {
        if (!_opened)
        {
            _opened = true;
            _workspace = _admission?.OptionalWorkspace(Discard);
        }
        if (_admission is not null && (_workspace is not { Active: true } workspace ||
            !workspace.TryReserve(384 + (_cells is null ? 128 : 0)))) return;
        (_cells ??= new()).Add(key, row);
    }

    void Discard() => _cells = null;
    public void Dispose()
    {
        _workspace?.Dispose();
        Discard();
    }
}
