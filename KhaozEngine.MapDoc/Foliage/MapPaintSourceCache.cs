using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Foliage;

/// <summary>Revocable source geometry for the floor-preparation phase of one captured view.</summary>
internal sealed class MapPaintSourceCache(MapSceneAdmission admission) : IDisposable
{
    MapPreparationLedger.PaintWorkspace? _workspace;
    Dictionary<MapPatchKey, Source>? _sources;

    internal static MapPaintSourceCache? Begin() =>
        MapSceneAdmission.Current is { } admission &&
        MapFoliageEvaluationWork.Current is not { EveryPaintPatchForTests: true } &&
        !CapacityDemandDiagnostics.IsObserved ? new(admission) : null;

    internal MapCompiledPatch? TryRead(MapSurfaceRef surface, MapSurfacePatch patch)
    {
        if (_sources is null || !_sources.TryGetValue(patch.Key, out Source source) ||
            !ReferenceEquals(source.Surface, surface) || !ReferenceEquals(source.Patch, patch) ||
            _workspace is not { } workspace || !ReferenceEquals(admission, MapSceneAdmission.Current) ||
            CapacityDemandDiagnostics.IsObserved)
            return null;

        long scratch = MapSurfaceCompiler.SubdivisionWorkspaceBytes(patch);
        long faces = source.Geometry.Faces.Count;
        long inventory = source.Geometry.InventoryBytes;
        long compilationBytes = checked((long)MapSceneAdmission.CompilationWorkspaceBytes(faces) + scratch);
        if (!workspace.CanReplay(Math.Max(compilationBytes, inventory))) return null;

        using var compilation = admission.BeginPreparation();
        admission.ReserveCompilation(faces);
        using (var counting = admission.Workspace()) counting.Reserve(scratch);
        MapSurfaceCompiler.CheckFaceLimit(surface, patch, faces, MapSurfaceCompiler.MaxFacesPerPatch, patch);
        using (var emission = admission.Workspace()) emission.Reserve(scratch);
        compilation.Complete(inventory);
        return source.Geometry;
    }

    internal void Remember(MapSurfaceRef surface, MapSurfacePatch patch, MapCompiledPatch geometry)
    {
        if (_sources?.ContainsKey(patch.Key) == true) return;
        _workspace ??= admission.BeginPaintWorkspace(Discard);
        if (_workspace?.TryReserve(checked(256L + geometry.InventoryBytes)) != true) return;
        try
        {
            (_sources ??= new()).Add(patch.Key, new(surface, patch, geometry));
        }
        catch (OutOfMemoryException)
        {
            Dispose();
        }
    }

    void Discard() => _sources = null;

    public void Dispose() => _workspace?.Dispose();

    readonly record struct Source(MapSurfaceRef Surface, MapSurfacePatch Patch, MapCompiledPatch Geometry);
}
