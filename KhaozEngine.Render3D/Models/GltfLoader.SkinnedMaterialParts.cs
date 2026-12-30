using System;
using System.Collections.Generic;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Load indexed skinned geometry and maps per source material, sharing a single rig.</summary>
    public static IReadOnlyList<GltfSkinnedMeshPart> LoadSkinnedPartsWithMaterials(string path)
    {
        using var document = NativeGltfDocument.OpenPath(path);
        return SkinnedMaterialParts(document);
    }

    /// <summary>Load skinned material parts from binary glTF bytes with embedded resources.</summary>
    public static IReadOnlyList<GltfSkinnedMeshPart> LoadSkinnedPartsWithMaterials(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        return SkinnedMaterialParts(document);
    }

    internal static SkinnedGltfMesh[] LoadSkinnedPartGeometry(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_PARTS, releaseDocument: true);
        var parts = new SkinnedGltfMesh[geometry.Parts.Length];
        for (int i = 0; i < parts.Length; i++) parts[i] = geometry.Skinned(i);
        return parts;
    }

    internal static ReadOnlyMemory<uint>[] LoadSkinnedPartIndices(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_PART_INDICES, releaseDocument: true);
        var indices = new ReadOnlyMemory<uint>[geometry.Parts.Length];
        for (int i = 0; i < indices.Length; i++) indices[i] = geometry.Indices(i);
        return indices;
    }

    internal static Skeleton LoadAttachmentSkeleton(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        return new NativeGltfGeometry(document, KHAOZ_GLTF_SKELETON, releaseDocument: true).Skeleton;
    }

    static GltfSkinnedMeshPart[] SkinnedMaterialParts(NativeGltfDocument document)
    {
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_PARTS);
        var surfaces = document.ReadSurfaces();
        surfaces.AdmitMaps(geometry.Parts);
        var parts = new GltfSkinnedMeshPart[geometry.Parts.Length];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = new(geometry.Skinned(i), surfaces.Maps(geometry.Parts[i].material));
        return parts;
    }
}
