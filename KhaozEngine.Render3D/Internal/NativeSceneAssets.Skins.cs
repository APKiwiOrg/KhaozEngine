using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    readonly Dictionary<ulong, SkinAsset> _skins = new();

    // A view has no material of its own. Its source owns the material and holds the texture references.
    sealed class SkinAsset(ulong mesh, ulong material, TextureAsset?[] textures, Vector4 sphere, NativeResourceGap gap, bool extendedMaterial)
    {
        internal ulong Mesh { get; } = mesh;
        internal ulong Material { get; } = material;
        internal TextureAsset?[] Textures { get; } = textures;
        internal Vector4 Sphere { get; set; } = sphere;
        internal NativeResourceGap Gap { get; } = gap;
        internal bool ExtendedMaterial { get; } = extendedMaterial;
        internal bool IsView { get; init; }
    }

    internal static ulong MeshKey(MeshHandle handle) => ((ulong)(uint)handle.Generation << 32) | (uint)handle.Index;

    internal static ulong SkinKey(SkinnedMeshHandle handle) =>
        ((ulong)(uint)handle.Generation << 32) | (uint)handle.Index;

    internal void PublishSkin(SkinnedMeshHandle handle, SkinnedGltfMesh mesh, in MeshBounds bounds,
        in Scene3D.SurfaceMaps maps, float alphaCutoff, GpuRetireQueue retired)
    {
        _skins.EnsureCapacity(_skins.Count + 1);
        bool extended = UsesExtendedMaterial(in maps);
        if (!TryResolveMaps(in maps, out var textures))
        {
            _skins.Add(SkinKey(handle), new(0, 0, [], default, NativeResourceGap.Texture, extended));
            return;
        }
        ulong material = CreateMaterial(textures, maps.EmissiveFactor, alphaCutoff);
        try
        {
            var sphere = Sphere(in bounds);
            ulong token = CreateSkin(handle, material, 0, mesh, mesh.Vertices, sphere);
            KeepTextures(textures);
            _skins.Add(SkinKey(handle), new(token, material, textures, sphere, NativeResourceGap.None, extended));
        }
        catch
        {
            retired.Retire(new AssetRetirement(renderer, material));
            throw;
        }
    }

    internal void PublishSkinView(SkinnedMeshHandle handle, SkinnedMeshHandle source, SkinnedGltfMesh view,
        in MeshBounds bounds, bool ownsVertices)
    {
        var shared = _skins[SkinKey(source)];
        _skins.EnsureCapacity(_skins.Count + 1);
        var sphere = Sphere(in bounds);
        ulong token = shared.Mesh == 0 ? 0 : CreateSkin(handle, shared.Material, shared.Mesh, view,
            ownsVertices ? view.Vertices : [], sphere);
        _skins.Add(SkinKey(handle), new(token, shared.Material, shared.Textures, sphere, shared.Gap,
            shared.ExtendedMaterial) { IsView = true });
    }

    ulong CreateSkin(SkinnedMeshHandle handle, ulong material, ulong source, SkinnedGltfMesh mesh,
        ReadOnlySpan<SkinnedVertex> vertices, Vector4 sphere)
    {
        ReadOnlySpan<byte> indices = mesh.IndexFormat == GpuIndexFormat.UInt16
            ? MemoryMarshal.AsBytes(MeshIndices.Narrow(mesh.Indices32).AsSpan())
            : MemoryMarshal.AsBytes(mesh.Indices32.AsSpan());
        return renderer.CreateSkinnedMesh(SkinKey(handle), material, source, vertices, mesh.InverseBind.Length,
            mesh.IndexFormat, indices, sphere);
    }

    static Vector4 Sphere(in MeshBounds bounds) => new(bounds.Center, bounds.Radius);

    internal NativeMeshResource SkinResource(SkinnedMeshHandle handle)
    {
        if (!_skins.TryGetValue(SkinKey(handle), out var skin)) return new(0, NativeResourceGap.StaleMesh);
        return HasUnloadedTexture(skin.Textures)
            ? new(0, NativeResourceGap.Texture, skin.ExtendedMaterial)
            : new(skin.Mesh, skin.Gap, skin.ExtendedMaterial);
    }

    // The unpublish refuses a wrong thread, so it runs before anything changes.
    internal void DetachSkin(SkinnedMeshHandle handle, GpuRetireQueue retire)
    {
        ulong key = SkinKey(handle);
        if (!_skins.TryGetValue(key, out var skin)) return;
        if (skin.Mesh != 0) renderer.UnpublishMesh(skin.Mesh);
        _skins.Remove(key);
        if (skin.Mesh == 0) return;
        retire.Retire(new AssetRetirement(renderer, skin.Mesh, skin.IsView ? 0 : skin.Material));
        if (!skin.IsView) DropTextures(skin.Textures, retire);
    }

    internal void SyncSkinBounds(SkinnedMeshHandle handle, in MeshBounds bounds)
    {
        var sphere = Sphere(in bounds);
        if (!_skins.TryGetValue(SkinKey(handle), out var skin) || skin.Mesh == 0 || skin.Sphere == sphere) return;
        renderer.SetSkinnedBounds(skin.Mesh, sphere);
        skin.Sphere = sphere;
    }
}
