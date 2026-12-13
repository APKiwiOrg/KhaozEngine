using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal enum NativeResourceGap
{
    None,
    ManagedRenderer,
    StaleMesh,
    Texture,
    Prop,
    Skinned,
    Splat,
    TileGround,
    ProgressiveUpload,
}

internal readonly record struct NativeMeshResource(ulong Token, NativeResourceGap Gap);

internal sealed class NativeSceneAssets(NativeRendererHandle renderer)
{
    readonly Dictionary<int, TextureAsset> _textures = new();
    readonly Dictionary<MeshHandle, MeshAsset> _meshes = new();

    sealed class TextureAsset(ulong token)
    {
        internal ulong Token { get; } = token;
        internal int References { get; set; }
        internal bool Unloaded { get; set; }
    }

    readonly record struct MeshAsset(ulong Mesh, ulong Material, TextureAsset?[] Textures, NativeResourceGap Gap);

    internal readonly record struct MeshUpload(GroundUploadStreams Streams, ushort[]? Indices16, GpuIndexFormat Format,
        Scene3D.SurfaceMaps Maps, NativeResourceGap Gap);

    internal void LoadTexture(int slot, byte[] rgba, int width, int height, TextureMipPolicy policy)
    {
        if (policy != TextureMipPolicy.Full && policy != TextureMipPolicy.None) return;
        _textures.EnsureCapacity(_textures.Count + 1);
        ulong token = renderer.CreateTexture(rgba.AsSpan(0, checked(width * height * 4)), width, height, policy);
        try { _textures.Add(slot, new TextureAsset(token)); }
        catch { renderer.ReleaseAsset(token); throw; }
    }

    internal ulong TextureToken(int slot) => _textures.TryGetValue(slot, out var texture) ? texture.Token : 0;

    internal void Publish(MeshHandle handle, in MeshUpload upload, float alphaCutoff, GpuRetireQueue retired)
    {
        _meshes.EnsureCapacity(_meshes.Count + 1);
        _meshes.Add(handle, BuildMesh(handle, in upload, alphaCutoff, retired));
    }

    MeshAsset BuildMesh(MeshHandle handle, in MeshUpload upload, float alphaCutoff, GpuRetireQueue retired)
    {
        if (upload.Gap != NativeResourceGap.None) return new(0, 0, [], upload.Gap);
        var maps = upload.Maps;
        TextureAsset? albedo = null, normal = null, roughness = null, emissive = null;
        if ((maps.Albedo.IsValid && !_textures.TryGetValue(maps.Albedo.ListIndex, out albedo)) ||
            (maps.Normal.IsValid && !_textures.TryGetValue(maps.Normal.ListIndex, out normal)) ||
            (maps.Roughness.IsValid && !_textures.TryGetValue(maps.Roughness.ListIndex, out roughness)) ||
            (maps.Emissive.IsValid && !_textures.TryGetValue(maps.Emissive.ListIndex, out emissive)))
            return new(0, 0, [], NativeResourceGap.Texture);

        TextureAsset?[] textures = (albedo ?? normal ?? roughness ?? emissive) is null
            ? [] : [albedo, normal, roughness, emissive];
        ulong material = renderer.CreateMaterial(albedo?.Token ?? 0, alphaCutoff, normal?.Token ?? 0,
            roughness?.Token ?? 0, emissive?.Token ?? 0, maps.EmissiveFactor);
        try
        {
            ReadOnlySpan<byte> indices = upload.Indices16 is null
                ? MemoryMarshal.AsBytes(upload.Streams.Indices.AsSpan())
                : MemoryMarshal.AsBytes(upload.Indices16.AsSpan());
            ulong key = ((ulong)(uint)handle.Generation << 32) | (uint)handle.Index;
            ulong mesh = renderer.CreateMesh(key, material, upload.Streams.Vertices, upload.Streams.OutlineNormals,
                upload.Format, indices);
            foreach (var texture in textures)
                if (texture is not null) texture.References++;
            return new(mesh, material, textures, NativeResourceGap.None);
        }
        catch
        {
            retired.Retire(new AssetRetirement(renderer, material));
            throw;
        }
    }

    internal NativeMeshResource MeshResource(MeshHandle handle)
    {
        if (!_meshes.TryGetValue(handle, out var resource)) return new(0, NativeResourceGap.StaleMesh);
        foreach (var texture in resource.Textures)
            if (texture is { Unloaded: true }) return new(0, NativeResourceGap.Texture);
        return new(resource.Mesh, resource.Gap);
    }

    internal void UnpublishMesh(MeshHandle handle)
    {
        if (_meshes.TryGetValue(handle, out var asset) && asset.Mesh != 0)
            renderer.UnpublishMesh(asset.Mesh);
    }

    internal void RetireMesh(MeshHandle handle, GpuRetireQueue retire)
    {
        if (!_meshes.Remove(handle, out var asset) || asset.Mesh == 0) return;
        retire.Retire(new AssetRetirement(renderer, asset.Mesh, asset.Material));
        foreach (var texture in asset.Textures)
            if (texture is not null && --texture.References == 0 && texture.Unloaded)
                retire.Retire(new AssetRetirement(renderer, texture.Token));
    }

    internal void RetireTexture(int slot, GpuRetireQueue retire)
    {
        if (!_textures.Remove(slot, out var texture)) return;
        texture.Unloaded = true;
        if (texture.References == 0)
            retire.Retire(new AssetRetirement(renderer, texture.Token));
    }

    internal void ApplyAnisotropy(int effective, GpuRetireQueue retire)
    {
        if (effective == _anisotropy) return;
        ulong old = renderer.SetMaterialAnisotropy(effective);
        if (old != 0) retire.Retire(new AssetRetirement(renderer, old));
        _anisotropy = effective;
    }

    ulong _gradeKey;
    ulong _gradeToken;

    internal Exception? ColorGradeFailure { get; private set; }

    internal void PrepareGradeLook(ulong key, ColorGradeLut? look, GpuRetireQueue retire)
    {
        if (key == _gradeKey) return;
        RetireGradeLook(retire);
        _gradeKey = key;
        ColorGradeFailure = null;
        if (look is null) return;
        try
        {
            _gradeToken = renderer.CreateGradeLook(key, ColorGradeTonemap.PackAtlas(look.Samples));
        }
        catch (Exception error)
        {
            LatchGradeFailure(error);
        }
    }

    internal void ObserveGradeFailure(GpuRetireQueue retire)
    {
        if (_gradeToken == 0 || renderer.ReadRecordedGradeFailure() is not { } failure) return;
        RetireGradeLook(retire);
        LatchGradeFailure(failure);
    }

    void RetireGradeLook(GpuRetireQueue retire)
    {
        if (_gradeToken == 0) return;
        renderer.UnpublishGradeLook(_gradeToken);
        retire.Retire(new AssetRetirement(renderer, _gradeToken));
        _gradeToken = 0;
    }

    void LatchGradeFailure(Exception failure)
    {
        ColorGradeFailure = failure;
        Log.For<NativeSceneAssets>().Error($"Could not prepare the colour grade. {failure.Message}");
    }

    internal bool ReadGradeAtlas(Span<byte> destination)
    {
        if (_gradeToken == 0) return false;
        renderer.ReadGradeAtlas(_gradeToken, destination);
        return true;
    }

    internal void Clear()
    {
        _meshes.Clear();
        _textures.Clear();
        _gradeToken = 0;
        _gradeKey = 0;
        ColorGradeFailure = null;
    }

    int _anisotropy;

    sealed class AssetRetirement(NativeRendererHandle owner, ulong token, ulong material = 0) : IDisposable
    {
        public void Dispose()
        {
            owner.ReleaseAsset(token);
            owner.ReleaseAsset(material);
        }
    }
}
