using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The layers of one texture array of ground, all of one size.</summary>
internal readonly record struct GroundImages(int Width, int Height, IReadOnlyList<byte[]> Layers);

/// <summary>What the native half of a ground material is made from.</summary>
internal readonly record struct GroundSource(khaoz_assets_ground_family Family, GroundImages Albedo, GroundImages? Surface,
    Vector4[] Uniforms, TerrainSamplerConfig Sampler)
{
    internal static GroundSource Tile(GroundImages albedo, GroundImages? surface, Vector4[] uniforms, TerrainSamplerConfig sampler) =>
        new(surface is null ? khaoz_assets_ground_family.KHAOZ_ASSETS_FAMILY_TILE : khaoz_assets_ground_family.KHAOZ_ASSETS_FAMILY_RELIEF,
            albedo, surface, uniforms, sampler);
}

internal sealed partial class NativeSceneAssets
{
    readonly Dictionary<int, GroundAsset> _grounds = new();

    internal enum GroundPart { Albedo, Surface, Uniforms }

    sealed class GroundAsset(NativeRendererHandle owner) : IDisposable
    {
        internal ulong Material { get; set; }
        internal ulong Albedo { get; set; }
        internal ulong Surface { get; set; }

        public void Dispose()
        {
            owner.ReleaseAsset(Material);
            owner.ReleaseAsset(Surface);
            owner.ReleaseAsset(Albedo);
        }
    }

    internal void LoadGround(int slot, in GroundSource source, GpuRetireQueue retired)
    {
        _grounds.EnsureCapacity(_grounds.Count + 1);
        var ground = new GroundAsset(renderer);
        try
        {
            ground.Albedo = CreateArray(source.Albedo);
            if (source.Surface is { } surface) ground.Surface = CreateArray(in surface);
            ground.Material = renderer.CreateGroundMaterial((ulong)slot + 1, source.Family, ground.Albedo, ground.Surface,
                source.Uniforms, source.Sampler);
            _grounds.Add(slot, ground);
        }
        catch
        {
            retired.Retire(ground);
            throw;
        }
    }

    ulong CreateArray(in GroundImages images) => renderer.CreateTextureArray(images.Width, images.Height, images.Layers);

    // The unpublish refuses a wrong thread, so it runs before anything changes.
    internal void RetireGround(int slot, GpuRetireQueue retire)
    {
        if (!_grounds.TryGetValue(slot, out var ground)) return;
        renderer.UnpublishGroundMaterial(ground.Material);
        _grounds.Remove(slot);
        retire.Retire(ground);
    }

    internal void ReadGround(int slot, GroundPart part, Span<byte> destination)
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
    MeshAsset BuildGroundMesh(MeshHandle handle, in MeshUpload upload)
    {
        ulong material = _grounds.TryGetValue(upload.Ground, out var ground) ? ground.Material : 0;
        ulong mesh = renderer.CreateMesh(MeshKey(handle), material, upload.Streams.Vertices, upload.Streams.OutlineNormals,
            upload.Format, IndexBytes(in upload), GroundProgram(upload.Program));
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
