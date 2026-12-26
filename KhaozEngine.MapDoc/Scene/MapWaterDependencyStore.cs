using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Revocable native query results for one scoped water compile on one scene generation.</summary>
internal sealed partial class MapWaterDependencyStore : IDisposable
{
    readonly MapSceneAdmission _admission;
    readonly MapPreparationLedger.OptionalWorkspace? _workspace;
    readonly bool _stampPayloads;
    Dictionary<(MapPatchKey Key, MapQueryLimits Limits), NativeQuery>? _native;
    int _nativeHighWater;

    sealed record NativeQuery(MapScopedSurfaces View, long Bytes, MapPayloadReadStamps? Stamps);

    MapWaterDependencyStore(MapSceneAdmission admission, bool stampPayloads)
    {
        _admission = admission;
        _stampPayloads = stampPayloads;
        _workspace = admission.OptionalWorkspace(Discard);
    }

    internal static MapWaterDependencyStore? Begin(IMapSurfaceSource source, MapSceneAdmission admission)
    {
        if (source is not IMapReusablePatchSource reusable) return null;
        var store = new MapWaterDependencyStore(admission, reusable.RequiresPayloadStamps);
        if (store._workspace?.TryReserve(256) == true) return store;
        store.Dispose();
        return null;
    }

    void Discard() => _native = null;

    internal MapPayloadReadStamps? CapturePayloads() =>
        _stampPayloads && _workspace is { Active: true } workspace ? MapPayloadReadStamps.Begin(_admission, workspace) : null;

    internal MapScopedSurfaces? BorrowNative(MapPatchKey key, MapQueryLimits limits, MapPreparationScope preparation)
    {
        if (_native?.TryGetValue((key, limits), out var result) is not true) return null;
        if (result.Stamps?.Matches() == false)
        {
            _native.Remove((key, limits));
            result.Stamps.Release();
            _workspace!.Release(result.Bytes);
            return null;
        }
        if (result.Bytes > _admission.RemainingPreparedBytes) return null;
        // A required reservation can revoke the store while the query is in use.
        preparation.Reserve(result.Bytes);
        return result.View;
    }

    internal void RememberNative(MapPatchKey key, MapQueryLimits limits, MapScopedSurfaces view, MapPayloadReadStamps? stamps)
    {
        if ((_stampPayloads && stamps is not { Valid: true }) || view.PreparationOwnership is not { } ownership ||
            _native?.ContainsKey((key, limits)) == true) return;
        long bytes = ownership.Bytes;
        int count = (_native?.Count ?? 0) + 1;
        if (_workspace?.TryReserve(checked(bytes + (count > _nativeHighWater ? 256 : 0))) != true) return;
        (_native ??= new()).Add((key, limits), new(view, bytes, stamps));
        _nativeHighWater = Math.Max(_nativeHighWater, count);
        stamps?.Keep();
    }

    public void Dispose() => _workspace?.Dispose();
}
