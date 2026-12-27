using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    int LoadNativeGround(in GroundSource source, bool splat, TileGroundProgram[]? layerPrograms = null)
    {
        int slot;
        if (splat)
        {
            slot = _splatMaterials.Count;
            _splatMaterials.EnsureCapacity(slot + 1);
            _nativeRenderer!.Assets.LoadGround(new(slot, Splat: true), in source, _retired);
            _splatMaterials.Add(null);
        }
        else
        {
            slot = _tileGroundMaterials.Count;
            _tileGroundMaterials.EnsureCapacity(slot + 1);
            _nativeRenderer!.Assets.LoadGround(new(slot, Splat: false), in source, _retired, layerPrograms);
            _tileGroundMaterials.Add(null);
        }
        return slot;
    }

    TileGroundMaterialHandle LoadNativeTileGround(int width, int height, IReadOnlyList<TileGroundLayerImage> layers,
        int surfaceWidth, int surfaceHeight, TerrainSamplerConfig? sampler, Vector4[] uniforms, TileGroundProgram[]? programs)
    {
        GroundImages? surface = programs is null ? null : TileGroundSurfaceImages(layers, surfaceWidth, surfaceHeight);
        if (TileGroundMaterialConfig.MipLevelCount(width, height) > 1 ||
            surface is { } image && TileGroundMaterialConfig.MipLevelCount(image.Width, image.Height) > 1)
            RefuseNestedUpload("Scene3D.LoadTileGroundMaterial");
        var source = GroundSource.Tile(new(width, height, [.. layers.Select(layer => layer.AlbedoRgba)]),
            surface, uniforms, sampler ?? TerrainSamplerConfig.Default);
        return new(LoadNativeGround(in source, splat: false, programs));
    }

    byte[] ReadNativeSplatAlbedo(NativeSceneAssets assets, SplatMaterialHandle h, int mipLevel, int arrayLayer,
        out int width, out int height)
    {
        var slot = new GroundSlot(h.ListIndex, Splat: true);
        var (baseWidth, baseHeight) = assets.GroundAlbedoSize(slot)
            ?? throw new ArgumentException("splat material is not loaded (already unloaded).", nameof(h));
        ArgumentOutOfRangeException.ThrowIfNegative(mipLevel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(mipLevel, (int)SplatMaterialConfig.MipLevelCount(baseWidth, baseHeight));
        ArgumentOutOfRangeException.ThrowIfNegative(arrayLayer);
        RefuseNestedUpload("Scene3D.DebugReadSplatAlbedoMip");
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(arrayLayer, SplatMaterialConfig.LayerCount);
        width = Math.Max(1, baseWidth >> mipLevel);
        height = Math.Max(1, baseHeight >> mipLevel);
        var pixels = new byte[width * height * 4];
        assets.ReadGroundAlbedo(slot, mipLevel, arrayLayer, pixels);
        return pixels;
    }
}
