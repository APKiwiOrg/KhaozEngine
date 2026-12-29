using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D;

public static partial class GltfLoader
{
    /// <summary>Decode exact host bytes and validate their explicit coverage topology before GPU allocation.</summary>
    public static IReadOnlyList<GltfSkinnedMeshPart> LoadSkinnedPartsWithMaterials(ReadOnlyMemory<byte> glb,
        string identity, HostCoverageMap hostCoverageMap) =>
        LoadSkinnedCoverageParts(glb, identity, hostCoverageMap, includeMaps: true,
            static (mesh, maps) => new GltfSkinnedMeshPart(mesh, maps));

    /// <summary>Authenticate host geometry and material slice topology without decoding textures.</summary>
    internal static SkinnedGltfMesh[] LoadSkinnedCoverageGeometry(ReadOnlyMemory<byte> glb,
        string identity, HostCoverageMap hostCoverageMap) =>
        LoadSkinnedCoverageParts(glb, identity, hostCoverageMap, includeMaps: false, static (mesh, _) => mesh);

    static T[] LoadSkinnedCoverageParts<T>(ReadOnlyMemory<byte> glb, string identity, HostCoverageMap hostCoverageMap,
        bool includeMaps, Func<SkinnedGltfMesh, GltfMaterialMaps, T> createPart)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(hostCoverageMap);
        var owned = NativeGltfDocument.Snapshot(glb, identity);
        string hash = Convert.ToHexStringLower(SHA256.HashData(owned));
        if (hash != hostCoverageMap.HostSha256) throw new HostCoverageDataException(HostCoverageRefusal.SourceIdentityMismatch,
            $"Coverage asset '{identity}': host GLB identity mismatch.")
        { Identity = identity };

        using var document = NativeGltfDocument.OpenOwned(owned, identity);
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_SKINNED_PARTS | KHAOZ_GLTF_COVERAGE,
            releaseDocument: !includeMaps);
        var source = geometry.Coverage.Topology(geometry, identity, hash, skin: true);
        HostCoveragePart.Validate(hostCoverageMap, source);
        var surfaces = includeMaps ? document.ReadSurfaces() : null;
        surfaces?.AdmitMaps(geometry.Parts);
        var parts = new T[geometry.Parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var mesh = geometry.Skinned(i);
            var covered = new SkinnedGltfMesh(mesh.Vertices, mesh.Indices32, mesh.InverseBind, mesh.RestPose, mesh.Skeleton)
            { Coverage = HostCoveragePart.CreateSlice(hostCoverageMap, source, i, mesh) };
            parts[i] = createPart(covered, surfaces?.Maps(geometry.Parts[i].material) ?? default);
        }
        return parts;
    }

    /// <summary>Read welded geometry for every displayed rigid node occurrence without decoding textures.</summary>
    public static CoverageSourceTopology LoadCoverageSource(ReadOnlyMemory<byte> glb, string identity)
    {
        var owned = NativeGltfDocument.Snapshot(glb, identity);
        using var document = NativeGltfDocument.OpenOwned(owned, identity);
        var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_RIGID_PARTS | KHAOZ_GLTF_COVERAGE,
            releaseDocument: true);
        return geometry.Coverage.Topology(geometry, identity, Convert.ToHexStringLower(SHA256.HashData(owned)), skin: false);
    }
}
