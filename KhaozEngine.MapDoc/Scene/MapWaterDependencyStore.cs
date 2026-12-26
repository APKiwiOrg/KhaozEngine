using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

/// <summary>Revocable native queries and resolved inputs for one scoped water compile.</summary>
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

    void Discard()
    {
        if (_workspace is { } workspace) _admission.PayloadReadStamps?.DiscardActive(workspace);
        if (_native is { } native)
            foreach (var entry in native.Values) entry.Stamps?.Discard();
        _resolution?.Stamps?.Discard();
        _native = null;
        _resolution = null;
        _queried = null;
        _allNativeQueriesKept = false;
    }

    internal MapPayloadReadStamps? CapturePayloads() =>
        _stampPayloads && _workspace is { Active: true } workspace ? MapPayloadReadStamps.Begin(_admission, workspace) : null;

    internal MapScopedSurfaces? BorrowNative(MapPatchKey key, MapQueryLimits limits, MapPreparationScope preparation)
    {
        var (view, bytes) = FindVerifiedNative(key, limits);
        if (view is null || bytes > _admission.RemainingPreparedBytes) return null;
        // A required reservation can revoke the store while the query is in use.
        preparation.Reserve(bytes);
        RecordQuery(key);
        return view;
    }

    (MapScopedSurfaces? View, long Bytes) FindVerifiedNative(MapPatchKey key, MapQueryLimits limits)
    {
        if (_native?.TryGetValue((key, limits), out var result) is not true) return default;
        if (result.Stamps?.Matches() == false)
        {
            _native.Remove((key, limits));
            result.Stamps.Release();
            _workspace!.Release(result.Bytes);
            return default;
        }
        return (result.View, result.Bytes);
    }

    internal void RememberNative(MapPatchKey key, MapQueryLimits limits, MapScopedSurfaces view, MapPayloadReadStamps? stamps)
    {
        bool kept = TryRememberNative(key, limits, view, stamps);
        _allNativeQueriesKept &= kept;
        if (kept) RecordQuery(key);
    }

    bool TryRememberNative(MapPatchKey key, MapQueryLimits limits, MapScopedSurfaces view, MapPayloadReadStamps? stamps)
    {
        if ((_stampPayloads && stamps is not { Valid: true }) || view.PreparationOwnership is not { } ownership ||
            _native?.ContainsKey((key, limits)) == true) return false;
        long bytes = ownership.Bytes;
        int count = (_native?.Count ?? 0) + 1;
        if (_workspace?.TryReserve(checked(bytes + (count > _nativeHighWater ? 256 : 0))) != true) return false;
        (_native ??= new()).Add((key, limits), new(view, bytes, stamps));
        _nativeHighWater = Math.Max(_nativeHighWater, count);
        stamps?.Keep();
        return true;
    }

    public void Dispose() => _workspace?.Dispose();
}
