using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_assets_stream;

namespace KhaozEngine.Render3D.Internal;

/// <summary>What a native mesh is begun with, taken from its admitted upload before any byte of it. Ground has the sampling of its material.</summary>
internal readonly record struct NativeMeshShape(int Vertices, int Indices, GpuIndexFormat Format, int WaterDomainBytes,
    Vector3 Glow, float AlphaCutoff, TerrainSamplerConfig? Ground)
{
    internal static NativeMeshShape Of(SceneUploadData data)
    {
        if (data.BorrowMesh is not { } mesh) return default;
        GltfMaterialMaps maps = data.BorrowMaps ?? default;
        return new(mesh.Vertices.Length, mesh.Indices32.Length, mesh.IndexFormat, data.BorrowClipData.Length,
            maps.EmissiveFactor, maps.AlphaCutoff, data.GroundMaterial is { } ground ? ground.Sampler ?? TerrainSamplerConfig.Default : null);
    }
}

/// <summary>The native mesh of an admitted upload, with the material of its glow and its ground, until the scene publishes them.</summary>
internal sealed class NativeStagedMesh(NativeRendererHandle renderer, NativeMeshShape shape) : IDisposable
{
    int _width, _height;
    long _texels;

    internal ulong Mesh { get; private set; }

    /// <summary>The material of a mesh that glows, or zero.</summary>
    internal ulong Material { get; private set; }

    /// <summary>The material of ground and the array of its layers, or zero.</summary>
    internal (ulong Material, ulong Layers) Ground { get; private set; }
    internal bool HasWaterDomain => shape.WaterDomainBytes > 0;

    // The first stream begins the mesh with every buffer it has.
    internal SceneUploadTarget Open(SceneUploadStream stream)
    {
        if (stream == SceneUploadStream.Glow)
        {
            Material = renderer.BeginMaterial(shape.Glow, shape.AlphaCutoff);
            return new NativeStreamTarget(renderer, Material, KHAOZ_ASSETS_STREAM_PARAMS);
        }
        if (stream == SceneUploadStream.GroundParams)
        {
            Ground = Ground with { Material = renderer.BeginGroundMaterial(shape.Ground!.Value) };
            return new NativeStreamTarget(renderer, Ground.Material, KHAOZ_ASSETS_STREAM_PARAMS);
        }
        if (Mesh == 0) Mesh = renderer.BeginMesh(in shape);
        return new NativeStreamTarget(renderer, Mesh, stream switch
        {
            SceneUploadStream.Vertices => KHAOZ_ASSETS_STREAM_VERTICES,
            SceneUploadStream.OutlineNormals => KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS,
            SceneUploadStream.Indices => KHAOZ_ASSETS_STREAM_INDICES,
            SceneUploadStream.WaterDomain => KHAOZ_ASSETS_STREAM_WATER_DOMAIN,
            _ => throw new ArgumentOutOfRangeException(nameof(stream), stream, null),
        });
    }

    internal void OpenLayers(int width, int height, int layers)
    {
        Ground = Ground with { Layers = renderer.BeginTextureArray(width, height, layers) };
        (_width, _height, _texels) = (width, height, 0);
    }

    /// <summary>The texels of a level, behind the ones of every level opened before.</summary>
    internal SceneUploadTarget OpenLevel(uint level)
    {
        var target = new NativeStreamTarget(renderer, Ground.Layers, KHAOZ_ASSETS_STREAM_TEXELS, _texels);
        _texels += 4L * Math.Max(1, _width >> (int)level) * Math.Max(1, _height >> (int)level);
        return target;
    }

    /// <summary>The scene owns the ground from here on.</summary>
    internal void ForgetGround() => Ground = default;

    /// <summary>The scene owns the mesh from here on, and its material where it took one.</summary>
    internal void Forget(bool material)
    {
        Mesh = 0;
        if (material) Material = 0;
    }

    public void Dispose()
    {
        renderer.ReleaseAsset(Mesh);
        renderer.ReleaseAsset(Material);
        renderer.ReleaseAsset(Ground.Material);
        renderer.ReleaseAsset(Ground.Layers);
        (Mesh, Material, Ground) = (0, 0, default);
    }
}

internal sealed class NativeStreamTarget(NativeRendererHandle renderer, ulong asset, khaoz_assets_stream stream, long start = 0) : SceneUploadTarget
{
    internal override void Write(byte[] bytes, int offset, int count) =>
        renderer.WriteStaged(asset, stream, start + offset, bytes.AsSpan(offset, count));
}

internal sealed partial class NativeSceneAssets
{
    readonly List<SceneUploadLease> _unsettledLeases = new();

    internal SceneUploadTarget BeginTexture(int slot, int width, int height, uint levels)
    {
        _textures.EnsureCapacity(_textures.Count + 1);
        ulong token = renderer.BeginTexture(TextureKey(slot), width, height, levels);
        try
        {
            var target = new NativeStreamTarget(renderer, token, KHAOZ_ASSETS_STREAM_TEXELS);
            _textures.Add(slot, new TextureAsset(token, levels));
            return target;
        }
        catch { renderer.ReleaseAsset(token); throw; }
    }

    internal NativeStagedMesh StageMesh(in NativeMeshShape shape) => new(renderer, shape);

    internal ulong BeginTransfer() => renderer.BeginTransfer();
    internal bool TransferReady(ulong transfer) => renderer.TransferReady(transfer);
    internal void ReleaseTransfer(ulong transfer) => renderer.ReleaseAsset(transfer);
    internal void RetireTransfer(ulong transfer, GpuRetireQueue retire) => retire.Retire(new AssetRetirement(renderer, transfer));

    internal void SubmitTransfer(ulong transfer, List<MaterialTextureFill> chains)
    {
        var textures = new ulong[chains.Count];
        for (int i = 0; i < textures.Length; i++) textures[i] = TextureToken(chains[i].Texture.ListIndex);
        renderer.SubmitTransfer(transfer, textures);
    }

    MeshAsset PublishStaged(NativeStagedMesh staged, ulong key, TextureAsset?[] textures, Vector3 glow, float alphaCutoff,
        GpuRetireQueue retired)
    {
        // Only a glow has bytes of its own. Any other material is made here, as a plain load makes it.
        ulong made = staged.Material == 0 ? CreateMaterial(textures, glow, alphaCutoff) : 0;
        try
        {
            if (made == 0) renderer.PublishMaterial(staged.Material, Array.ConvertAll(textures, texture => texture?.Token ?? 0));
            ulong material = made == 0 ? staged.Material : made;
            renderer.PublishMesh(staged.Mesh, key, material);
            KeepTextures(textures);
            var asset = new MeshAsset(staged.Mesh, material, textures, NativeResourceGap.None, WaterDomain: staged.HasWaterDomain);
            staged.Forget(material: true);
            return asset;
        }
        catch
        {
            retired.Retire(new AssetRetirement(renderer, made));
            throw;
        }
    }

    // A texture that was unloaded under its mesh goes with the renderer, and nobody else knows its lease.
    void TakeUnsettledLeases()
    {
        foreach (var mesh in _meshes.Values) Take(mesh.Textures);
        foreach (var skin in _skins.Values) Take(skin.Textures);

        void Take(TextureAsset?[] textures)
        {
            foreach (var texture in textures)
            {
                if (texture?.Lease is not { } lease) continue;
                texture.Lease = null;
                _unsettledLeases.Add(lease);
            }
        }
    }

    /// <summary>Settles behind the queue the leases of textures that went with the renderer.</summary>
    internal void RetireLeases(GpuRetireQueue retire)
    {
        foreach (var lease in _unsettledLeases) retire.Retire(new LeaseRetirement(lease));
        _unsettledLeases.Clear();
    }

    sealed class LeaseRetirement(SceneUploadLease lease) : IDisposable
    {
        public void Dispose() => lease.Settle();
    }

    sealed class TextureRetirement(NativeRendererHandle owner, TextureAsset texture) : IDisposable
    {
        public void Dispose()
        {
            try { owner.ReleaseAsset(texture.Token); }
            finally
            {
                var lease = texture.Lease;
                texture.Lease = null;
                lease?.Settle();
            }
        }
    }

    /// <summary>Reads back one stream of a mesh.</summary>
    internal void ReadMesh(MeshHandle mesh, khaoz_assets_stream stream, Span<byte> destination) =>
        renderer.ReadStream(_meshes[mesh].Mesh, stream, destination);

    /// <summary>Reads back the texture of a slot from its base level down.</summary>
    internal void ReadTexture(int slot, Span<byte> destination) =>
        renderer.ReadStream(_textures[slot].Token, KHAOZ_ASSETS_STREAM_TEXELS, destination);
}
