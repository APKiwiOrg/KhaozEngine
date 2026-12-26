using System.Collections.Generic;
using System.Linq;
using KhaozEngine.MapDoc.Prefabs;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Scene;

internal sealed partial class MapWaterDependencyStore
{
    Resolution? _resolution;
    List<MapPatchKey>? _queried;
    bool _allNativeQueriesKept;

    sealed record Resolution(string[] Owners, MapPatchKey[] Queries, string[] Declared, MapQueryLimits Limits,
        MapEffectiveResolutionProduct Product, long ProductBytes, long Bytes, MapPayloadReadStamps? Stamps);

    internal void BeginNativePass()
    {
        _queried?.Clear();
        _allNativeQueriesKept = _workspace is { Active: true };
    }

    internal void RecordQuery(MapPatchKey key)
    {
        if (!_allNativeQueriesKept) return;
        int capacity = _queried?.Capacity ?? 0;
        if ((_queried?.Count ?? 0) == capacity)
        {
            int next = capacity == 0 ? 4 : checked(2 * capacity);
            if (_workspace?.TryReserve(checked(32L * next + (capacity == 0 ? 128 : 0))) != true)
            {
                _allNativeQueriesKept = false;
                return;
            }
            if (_queried is null) _queried = new(next);
            else _queried.Capacity = next;
            _workspace.Release(32L * capacity);
        }
        _queried!.Add(key);
    }

    internal void ForgetResolution()
    {
        if (_resolution is not { } entry) return;
        _resolution = null;
        entry.Stamps?.Release();
        _workspace!.Release(entry.Bytes);
    }

    internal MapEffectiveResolutionProduct? BorrowResolution(SortedSet<string> owners, HashSet<string> declared,
        MapQueryLimits limits, MapPreparationScope preparation)
    {
        var (product, bytes) = FindVerifiedResolution(owners, declared, limits);
        if (product is null || bytes > _admission.RemainingPreparedBytes) return null;
        // The original receipt belongs to its cell. Give the shared context and the rest of the product fresh ownership.
        var context = product.CapturedContext;
        context.RetainFor(preparation);
        preparation.Reserve(bytes - context.InventoryBytes);
        return product;
    }

    (MapEffectiveResolutionProduct? Product, long Bytes) FindVerifiedResolution(SortedSet<string> owners,
        HashSet<string> declared, MapQueryLimits limits)
    {
        if (_resolution is not { } entry) return default;
        if (!_allNativeQueriesKept || entry.Limits != limits || !owners.SequenceEqual(entry.Owners) ||
            !Queries().SequenceEqual(entry.Queries) || !declared.SequenceEqual(entry.Declared) || entry.Stamps?.Matches() == false)
        {
            ForgetResolution();
            return default;
        }
        return (entry.Product, entry.ProductBytes);
    }

    internal MapPayloadReadStamps? CaptureResolutionPayloads() => _allNativeQueriesKept ? CapturePayloads() : null;

    internal void RememberResolution(SortedSet<string> owners, HashSet<string> declared, MapQueryLimits limits,
        MapEffectiveResolutionProduct product, MapPayloadReadStamps? stamps)
    {
        if (!_allNativeQueriesKept || (_stampPayloads && stamps is not { Valid: true }) ||
            product.PreparationOwnership is not { } ownership) return;
        ForgetResolution();
        long productBytes = ownership.Bytes;
        long bytes = checked(productBytes + 384 + 8L * (owners.Count + declared.Count) + 32L * (_queried?.Count ?? 0));
        if (_workspace?.TryReserve(bytes) != true) return;
        _resolution = new(owners.ToArray(), Queries().ToArray(), declared.ToArray(), limits, product, productBytes, bytes, stamps);
        stamps?.Keep();
    }

    IEnumerable<MapPatchKey> Queries() => _queried is { } queries ? queries : [];
}
