using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

/// <summary>A slot in the scene's list of splat materials, or else in its list of tile ground materials.</summary>
internal readonly record struct GroundSlot(int Index, bool Splat)
{
    internal ulong Key => (Splat ? 1ul << 32 : 0ul) | ((uint)Index + 1u);
}

/// <summary>The layers of one texture array of ground, all of one size.</summary>
internal readonly record struct GroundImages(int Width, int Height, IReadOnlyList<byte[]> Layers);

/// <summary>What the native half of a ground material is made from.</summary>
internal readonly record struct GroundSource(khaoz_assets_ground_family Family, GroundImages Albedo, GroundImages? Surface,
    Vector4[] Uniforms, TerrainSamplerConfig Sampler)
{
    internal static GroundSource Tile(GroundImages albedo, GroundImages? surface, Vector4[] uniforms, TerrainSamplerConfig sampler) =>
        new(surface is null ? khaoz_assets_ground_family.KHAOZ_ASSETS_FAMILY_TILE : khaoz_assets_ground_family.KHAOZ_ASSETS_FAMILY_RELIEF,
            albedo, surface, uniforms, sampler);

    internal static GroundSource Splat(int width, int height, IReadOnlyList<SplatLayerImage> layers, in SplatParamsData uniforms,
        TerrainSamplerConfig sampler) =>
        new(khaoz_assets_ground_family.KHAOZ_ASSETS_FAMILY_SPLAT, new(width, height, [.. layers.Select(layer => layer.AlbedoRgba)]),
            new(width, height, [.. layers.Select(layer => layer.NormalRgba)]),
            MemoryMarshal.Cast<SplatParamsData, Vector4>(new ReadOnlySpan<SplatParamsData>(in uniforms)).ToArray(), sampler);
}

internal sealed partial class NativeSceneAssets
{
    readonly Dictionary<GroundSlot, GroundAsset> _grounds = new();

    internal enum GroundPart { Albedo, Surface, Uniforms }

    sealed class GroundAsset(NativeRendererHandle owner) : IDisposable
    {
        internal ulong Material { get; set; }
        internal ulong Albedo { get; set; }
        internal ulong Surface { get; set; }
        internal (int Width, int Height) AlbedoSize { get; init; }
        internal TileGroundProgram[]? LayerPrograms { get; init; }

        public void Dispose()
        {
            owner.ReleaseAsset(Material);
            owner.ReleaseAsset(Surface);
            owner.ReleaseAsset(Albedo);
        }
    }

    internal void LoadGround(GroundSlot slot, in GroundSource source, GpuRetireQueue retired,
        TileGroundProgram[]? layerPrograms = null)
    {
        _grounds.EnsureCapacity(_grounds.Count + 1);
        var ground = new GroundAsset(renderer)
        {
            AlbedoSize = (source.Albedo.Width, source.Albedo.Height),
            LayerPrograms = layerPrograms,
        };
        try
        {
            ground.Albedo = CreateArray(source.Albedo);
            if (source.Surface is { } surface) ground.Surface = CreateArray(in surface);
            ground.Material = renderer.CreateGroundMaterial(slot.Key, source.Family, ground.Albedo, ground.Surface,
                source.Uniforms, source.Sampler);
            _grounds.Add(slot, ground);
        }
        catch
        {
            retired.Retire(ground);
            throw;
        }
    }

    /// <summary>Takes over the written material of an admitted upload under a slot.</summary>
    internal void PublishGround(GroundSlot slot, NativeStagedMesh staged)
    {
        _grounds.EnsureCapacity(_grounds.Count + 1);
        var ground = new GroundAsset(renderer) { Material = staged.Ground.Material, Albedo = staged.Ground.Layers };
        renderer.PublishGroundMaterial(ground.Material, slot.Key, ground.Albedo);
        _grounds.Add(slot, ground);
        staged.ForgetGround();
    }

    ulong CreateArray(in GroundImages images) => renderer.CreateTextureArray(images.Width, images.Height, images.Layers);

    // The unpublish refuses a wrong thread, so it runs before anything changes.
    internal void RetireGround(GroundSlot slot, GpuRetireQueue retire)
    {
        if (!_grounds.TryGetValue(slot, out var ground)) return;
        renderer.UnpublishGroundMaterial(ground.Material);
        _grounds.Remove(slot);
        retire.Retire(ground);
    }

    internal int GroundCount(bool splat) => _grounds.Keys.Count(slot => slot.Splat == splat);

    internal TileGroundProgram[]? GroundLayerPrograms(GroundSlot slot) =>
        _grounds.GetValueOrDefault(slot)?.LayerPrograms;

    internal (int Width, int Height)? GroundAlbedoSize(GroundSlot slot) =>
        _grounds.GetValueOrDefault(slot)?.AlbedoSize;

    internal void ReadGroundAlbedo(GroundSlot slot, int level, int layer, Span<byte> destination) =>
        renderer.ReadTextureArrayLevel(_grounds[slot].Albedo, level, layer, destination);

    internal void ReadGround(GroundSlot slot, GroundPart part, Span<byte> destination)
    {
        var ground = _grounds[slot];
        renderer.ReadGround(part switch
        {
            GroundPart.Albedo => ground.Albedo,
            GroundPart.Surface => ground.Surface,
            _ => ground.Material,
        }, destination);
    }

    // A mesh may name a material that is gone. It then casts shadows and draws nothing else, as managed does.
    MeshAsset BuildGroundMesh(MeshHandle handle, in MeshUpload upload, GroundSlot slot)
    {
        ulong material = _grounds.TryGetValue(slot, out var ground) ? ground.Material : 0;
        if (upload.Staged is { } staged)
        {
            var asset = new MeshAsset(staged.Mesh, 0, [], NativeResourceGap.None);
            renderer.PublishMesh(staged.Mesh, MeshKey(handle), material);
            staged.Forget(material: false);
            return asset;
        }
        ulong mesh = renderer.CreateMesh(MeshKey(handle), material, upload.Streams.Vertices, upload.Streams.OutlineNormals,
            upload.Format, IndexBytes(in upload),
            slot.Splat ? khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT : GroundProgram(upload.Program));
        return new(mesh, 0, [], NativeResourceGap.None);
    }

    static khaoz_assets_program GroundProgram(TileGroundProgram program) => program switch
    {
        TileGroundProgram.Plain => khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_GROUND_TILE,
        TileGroundProgram.Relief => khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF,
        TileGroundProgram.ReliefHex => khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX,
        _ => throw new ArgumentOutOfRangeException(nameof(program), program, null),
    };
}
