using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Render3D;

namespace KhaozEngine.MapDoc.Render3D;

/// <summary>Content-addressed immutable mesh/material pieces. Plans and upload readers retain them independently.</summary>
public sealed class MapRenderAssetCache : IDisposable
{
    readonly object _gate = new();
    readonly Dictionary<string, MapPreparedInputLease> _pieces = new(StringComparer.Ordinal);
    readonly Dictionary<string, MapPreparedInputLease> _inputs = new(StringComparer.Ordinal);
    readonly MapRenderAdmission? _admission;
    long _retained;
    bool _disposed;
    Func<string, bool>? _preparingPiece;
    public long RetainedBytes => Interlocked.Read(ref _retained);
    internal (object Identity, long Bytes)[] InventoryForTests
    {
        get { lock (_gate) return _inputs.Values.Concat(_pieces.Values).SelectMany(input => input.BudgetInventory).ToArray(); }
    }
    public MapRenderAssetCache() { }
    internal MapRenderAssetCache(MapRenderAdmission admission) => _admission = admission;
    public MapPreparedInputResult Acquire(MapAssetClosure closure, IReadOnlyList<string> assetIds,
        IReadOnlyList<string> materialIds, MapAssetExtentProofSet proofs, GltfDecodeBudget budget) =>
        Acquire(closure, assetIds, materialIds, proofs, budget, CancellationToken.None);
    internal MapPreparedInputResult Acquire(MapAssetClosure closure, IReadOnlyList<string> assetIds,
        IReadOnlyList<string> materialIds, MapAssetExtentProofSet proofs, GltfDecodeBudget budget, CancellationToken cancellation, MapRenderAdmission.CpuLease? encoded = null,
        MapRenderAssetLimits? assetLimits = null, MapRenderBuildCharge? buildCharge = null)
    {
        ArgumentNullException.ThrowIfNull(closure); ArgumentNullException.ThrowIfNull(assetIds);
        ArgumentNullException.ThrowIfNull(materialIds); ArgumentNullException.ThrowIfNull(proofs); ArgumentNullException.ThrowIfNull(budget);
        lock (_gate)
        {
            cancellation.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (proofs.ClosureHash != closure.Hash) return new(MapRenderAssetStatus.Stale, null, "Cache proof belongs to another closure.");
            var selected = assetIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var required = materialIds.Concat(selected.SelectMany(id => closure.GetAsset(id).MaterialResourceIds)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            foreach (string id in selected)
                if (!proofs.ByAsset.ContainsKey(id)) return new(MapRenderAssetStatus.Stale, null, "Selected asset lacks an extent proof.");
            var allowance = new MapRenderAssetAllowance(assetLimits);
            string key = allowance.Key(MapPlacementDigest.Hash(w =>
            {
                w.WriteStartArray(); w.WriteStringValue(closure.Hash); w.WriteStringValue(proofs.Digest);
                w.WriteStartArray(); foreach (string id in selected) w.WriteStringValue(id); w.WriteEndArray();
                w.WriteStartArray(); foreach (string id in required) w.WriteStringValue(id); w.WriteEndArray(); w.WriteEndArray();
            }));
            if (_inputs.TryGetValue(key, out var cached))
            {
                try { return new(MapRenderAssetStatus.Complete, Bind(cached, alreadyResident: buildCharge is not null), null); }
                catch (MapSceneCapacityException error)
                { return new(MapRenderAssetStatus.CapacityExceeded, null, error.Message) { Capacity = error.Capacity }; }
            }
            MapSceneCapacity? capacity = null;
            var cpu = buildCharge is null ? _admission?.TryReserveCpu(budget.RemainingBytes, out capacity) : null;
            if (capacity is not null) return new(MapRenderAssetStatus.CapacityExceeded, null, capacity.Message) { Capacity = capacity };
            var added = new List<string>();
            var transfers = buildCharge is null ? null : new List<(MapPreparedInputLease Input, long Bytes)>();
            bool complete = false;
            try
            {
                var assetKeys = selected.ToDictionary(id => id, id => allowance.Key(Fingerprint(closure, id, proofs)), StringComparer.Ordinal);
                var materialKeys = required.ToDictionary(id => id, id => Fingerprint(closure, id, null), StringComparer.Ordinal);
                _preparingPiece = key => assetKeys.ContainsValue(key) || materialKeys.ContainsValue(key);
                using var borrowed = MapPreparedInputBudget.Acquire(assetKeys.Values.Concat(materialKeys.Values)
                    .Where(_pieces.ContainsKey).Select(k => _pieces[k]), alreadyResident: buildCharge is not null);
                using var decoderWorkspace = new MapRenderDecodeWorkspace(budget);
                budget = decoderWorkspace.Budget;
                var pieces = new List<MapPreparedInputLease>();
                foreach (string id in selected)
                {
                    string pieceKey = assetKeys[id];
                    if (!_pieces.TryGetValue(pieceKey, out var piece))
                    {
                        long before = budget.OwnedBytes;
                        cancellation.ThrowIfCancellationRequested();
                        var loaded = MapRenderAssets.LoadSelected(closure, [id], proofs, budget, allowance.Remaining);
                        if (loaded.Capacity is { } refused) throw allowance.Refuse(refused);
                        if (loaded.Assets is not { } assets) throw new MapRenderAssetRefusal(loaded.Status, loaded.Detail ?? "Mesh decode refused.") { BackendFailure = loaded.BackendFailure };
                        try { piece = MapPreparedInputLease.AssetOnly(assets, proofs.Digest, budget); }
                        catch { assets.Dispose(); throw; }
                        TrackOrTransfer(piece, budget.OwnedBytes - before); _pieces.Add(pieceKey, piece); added.Add(pieceKey);
                    }
                    allowance.Record(piece.Assets);
                    pieces.Add(piece);
                }
                foreach (string id in required)
                {
                    string pieceKey = materialKeys[id];
                    if (!_pieces.TryGetValue(pieceKey, out var piece))
                    {
                        long before = budget.OwnedBytes;
                        cancellation.ThrowIfCancellationRequested();
                        var materials = (MapRenderMaterials.MaterialSet)MapRenderMaterials.Load(closure, [id], budget);
                        piece = MapPreparedInputLease.MaterialsOnly(closure, materials, proofs.Digest);
                        TrackOrTransfer(piece, budget.OwnedBytes - before); _pieces.Add(pieceKey, piece); added.Add(pieceKey);
                    }
                    pieces.Add(piece);
                }
                cancellation.ThrowIfCancellationRequested();
                long owned = budget.OwnedBytes;
                var input = MapPreparedInputLease.Compose(closure, proofs.Digest, pieces, budget);
                TrackOrTransfer(input, budget.OwnedBytes - owned);
                decoderWorkspace.Finish();
                MapPreparedInputLease? selectedInput = null;
                try
                {
                    selectedInput = Bind(input, decoderWorkspace.Workspace, buildCharge is not null);
                    if (transfers is not null)
                        foreach (var transfer in transfers) Track(transfer.Input, transfer.Bytes, buildCharge!.Split(transfer.Bytes), encoded);
                }
                catch { selectedInput?.Dispose(); input.Dispose(); throw; }
                _inputs.Add(key, input);
                complete = true;
                return new(MapRenderAssetStatus.Complete, selectedInput, null);
            }
            catch (Exception error) when (error is MapSceneCapacityException or MapRenderAssetRefusal or MapDocumentException or GltfDecodeRefusal or OverflowException)
            {
                return new(MapRenderAssets.Status(error), null, error.Message) { Capacity = MapRenderDecodeCapacity.From(error), BackendFailure = MapRenderAssets.BackendFailure(error) };
            }
            finally
            {
                if (!complete)
                    foreach (string pieceKey in added) { _pieces[pieceKey].Dispose(); _pieces.Remove(pieceKey); }
                _preparingPiece = null;
                cpu?.Dispose();
            }

            void TrackOrTransfer(MapPreparedInputLease input, long owned)
            {
                if (transfers is not null) transfers.Add((input, owned));
                else Track(input, owned, cpu?.Split(owned), encoded);
            }
        }
    }
    static MapPreparedInputLease Bind(MapPreparedInputLease input, MapPreparationReservation? workspace = null, bool alreadyResident = false)
    {
        var selected = input.Retain();
        try { selected.BindBudget(MapPreparedInputBudget.Acquire([input], workspace, alreadyResident)); return selected; }
        catch { selected.Dispose(); throw; }
    }
    void Track(MapPreparedInputLease input, long owned, MapRenderAdmission.CpuLease? retained, MapRenderAdmission.CpuLease? encoded)
    {
        var source = encoded?.Retain(); Interlocked.Add(ref _retained, owned);
        input.OnFinalRelease(() => { retained?.Dispose(); source?.Dispose(); Interlocked.Add(ref _retained, -owned); });
    }
    static string Fingerprint(MapAssetClosure closure, string id, MapAssetExtentProofSet? proofs) => MapPlacementDigest.Hash(w =>
    {
        w.WriteStartArray(); w.WriteStringValue(proofs is null ? "material" : "asset"); w.WriteStringValue(id);
        IEnumerable<string> ids = [id];
        if (proofs is not null)
        {
            var asset = closure.GetAsset(id);
            var options = MapJsonTextOptions.CreateSerializer(false); options.IncludeFields = true;
            JsonSerializer.Serialize(w, asset, options); JsonSerializer.Serialize(w, proofs.ByAsset[id], options);
            ids = new[] { asset.MeshResourceId }.Concat(asset.LodResourceIds);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string resource in ids.Order(StringComparer.Ordinal)) Resource(resource);
        w.WriteEndArray();
        void Resource(string resource)
        {
            if (!seen.Add(resource)) return;
            var row = closure.GetResource(resource); w.WriteStringValue(resource); w.WriteStringValue(row.Reference.Sha256);
            w.WriteNumberValue((int)row.Kind); w.WriteNumberValue(row.Reference.PayloadVersion);
            foreach (string child in row.Dependencies.Order(StringComparer.Ordinal)) Resource(child);
        }
    });
    public void Trim() { lock (_gate) TrimCore(); }
    internal void TryTrim()
    {
        if (!Monitor.TryEnter(_gate)) return;
        try { TrimCore(); }
        finally { Monitor.Exit(_gate); }
    }
    internal bool TryTrimInputsFromOtherClosures(MapAssetClosure closure)
    {
        if (!Monitor.TryEnter(_gate)) return false;
        try { return TrimCore(closure); }
        finally { Monitor.Exit(_gate); }
    }
    bool TrimCore(MapAssetClosure? keepClosure = null)
    {
        return Evict(_inputs, null) | Evict(_pieces, _preparingPiece);
        bool Evict(Dictionary<string, MapPreparedInputLease> entries, Func<string, bool>? preparing)
        {
            // Remove preserves Dictionary enumeration on our .NET target. No frame scratch is needed.
            bool evicted = false;
            foreach (var pair in entries)
                if (pair.Value.OwnerCount == 1 && preparing?.Invoke(pair.Key) != true &&
                    (keepClosure is null || !ReferenceEquals(pair.Value.Assets.Closure, keepClosure)))
                {
                    pair.Value.Dispose();
                    entries.Remove(pair.Key);
                    evicted = true;
                }
            return evicted;
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return; _disposed = true;
            foreach (var input in _inputs.Values) input.Dispose(); _inputs.Clear();
            foreach (var input in _pieces.Values) input.Dispose(); _pieces.Clear();
        }
    }
}
