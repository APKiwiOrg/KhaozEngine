using System;
using System.Collections.Generic;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Load welded geometry and maps per source material, in first-use order.</summary>
    public static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterials(string path) =>
        LoadPartsWithMaterials(path, null);

    internal static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterials(string path, string? entryId)
    {
        using var document = NativeGltfDocument.OpenPath(path, entryId);
        return MaterialParts(document);
    }

    internal static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterials(string path, string? entryId,
        Func<GltfExternalFileRequest, string?> allow)
    {
        ArgumentNullException.ThrowIfNull(allow);
        using var document = NativeGltfDocument.OpenPath(path, entryId, allow);
        return MaterialParts(document);
    }

    /// <summary>Load welded geometry per source material without decoding maps.</summary>
    internal static IReadOnlyList<GltfMeshPart> LoadMaterialPartGeometry(string path) =>
        LoadMaterialPartGeometry(path, allow: null);

    internal static IReadOnlyList<GltfMeshPart> LoadMaterialPartGeometry(string path,
        Func<GltfExternalFileRequest, string?>? allow)
    {
        using var document = NativeGltfDocument.OpenPath(path, allow: allow);
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_RIGID_PARTS, releaseDocument: true);
        var parts = new GltfMeshPart[geometry.Parts.Length];
        for (int i = 0; i < parts.Length; i++) parts[i] = new(geometry.Rigid(i), default);
        return parts;
    }

    /// <summary>Load welded geometry and maps per source material from a binary glTF with embedded resources.</summary>
    public static IReadOnlyList<GltfMeshPart> LoadPartsWithMaterials(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        return MaterialParts(document);
    }

    static GltfMeshPart[] MaterialParts(NativeGltfDocument document)
    {
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_RIGID_PARTS);
        var surfaces = document.ReadSurfaces();
        surfaces.AdmitMaps(geometry.Parts);
        var parts = new GltfMeshPart[geometry.Parts.Length];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = new(geometry.Rigid(i), surfaces.Maps(geometry.Parts[i].material));
        return parts;
    }
}
