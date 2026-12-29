using System;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Load flattened, directly indexed skinned geometry and its rig without decoding material maps.</summary>
    public static SkinnedGltfMesh LoadSkinned(string path)
    {
        using var document = NativeGltfDocument.OpenPath(path);
        return new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_FLAT, releaseDocument: true).Skinned(0);
    }

    /// <summary>Load flattened skinned geometry from a binary glTF with embedded resources.</summary>
    public static SkinnedGltfMesh LoadSkinned(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity);
        return new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_FLAT, releaseDocument: true).Skinned(0);
    }

    /// <summary>Load flattened skinned geometry and maps from the first textured material.</summary>
    public static (SkinnedGltfMesh Mesh, GltfMaterialMaps Maps) LoadSkinnedWithMaterial(string path)
    {
        using var document = NativeGltfDocument.OpenPath(path);
        return SkinnedWithMaterial(document);
    }

    /// <summary>Load flattened skinned geometry and its first textured material from a binary glTF with embedded resources.</summary>
    public static (SkinnedGltfMesh Mesh, GltfMaterialMaps Maps) LoadSkinnedWithMaterial(ReadOnlyMemory<byte> glb, string identity)
    {
        using var document = NativeGltfDocument.OpenBytes(glb, identity, requireEmbeddedImages: true);
        return SkinnedWithMaterial(document);
    }

    static (SkinnedGltfMesh Mesh, GltfMaterialMaps Maps) SkinnedWithMaterial(NativeGltfDocument document)
    {
        var mesh = new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_FLAT).Skinned(0);
        var surfaces = document.ReadSurfaces();
        surfaces.AdmitMaps(surfaces.SingleMaterial);
        return (mesh, surfaces.Maps(surfaces.SingleMaterial));
    }
}
