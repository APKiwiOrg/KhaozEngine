using System;
using System.Collections.Generic;
using KhaozEngine.Render2D;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Decode a binary glTF with a shared reservation for model data, welding, images and copies.</summary>
    public static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterialsStrict(ReadOnlyMemory<byte> glb, string identity,
        GltfDecodeBudget budget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        var admission = GltfDecodeAdmission.MeasureSnapshot(glb, budget, identity, out var owned);
        return StrictMaterialParts(glb, identity, budget, admission, owned);
    }

    internal static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterialsStrict(ReadOnlyMemory<byte> glb, string identity,
        GltfDecodeBudget budget, GltfDecodeAdmission admission) =>
        StrictMaterialParts(glb, identity, budget, admission, owned: null);

    static IReadOnlyList<GltfMeshPart> StrictMaterialParts(ReadOnlyMemory<byte> glb, string identity,
        GltfDecodeBudget budget, GltfDecodeAdmission admission, byte[]? owned)
    {
        var capacity = admission.Capacity;
        long temporary = admission.PeakBytes - admission.OwnedBytes;
        if (!admission.Allowed || !budget.TryReserve(admission.OwnedBytes, temporary, out capacity))
            throw new GltfDecodeRefusal(GltfDecodeStatus.CapacityExceeded, capacity?.Message ?? "glTF decode allowance exceeded for " + identity) { Capacity = capacity };
        bool success = false;
        try
        {
            using var document = NativeGltfDocument.OpenOwned(owned ?? NativeGltfDocument.Snapshot(glb, identity), identity);
            GltfDecodeAdmission.EnterLargeAllocation();
            var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_RIGID_PARTS);
            var surfaces = document.ReadSurfaces();
            var parts = new GltfMeshPart[geometry.Parts.Length];
            for (int i = 0; i < parts.Length; i++)
                parts[i] = new(geometry.Rigid(i), surfaces.StrictMaps(geometry.Parts[i].material, budget, admission));
            success = true;
            return parts;
        }
        catch (ImageDecodeException ex) when (ex.Status == ImageDecodeStatus.BackendUnavailable)
        {
            throw new GltfDecodeRefusal(ex);
        }
        finally
        {
            budget.ReleaseTemporary(temporary);
            if (!success) budget.ReleaseOwned(admission.OwnedBytes);
        }
    }
}
