using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    /// <summary>Loads level zero of every layer and lets the GPU generate the smaller levels.</summary>
    internal ulong CreateTextureArray(int width, int height, IReadOnlyList<byte[]> layers)
    {
        RequireAssetOwner();
        // Managed takes a splat layer that brings more bytes than its texels need.
        int bytes = checked(width * height * 4);
        var images = new khaoz_assets_image[layers.Count];
        var pins = new GCHandle[layers.Count];
        try
        {
            for (int i = 0; i < layers.Count; i++)
            {
                pins[i] = GCHandle.Alloc(layers[i], GCHandleType.Pinned);
                images[i] = new() { pixels = (void*)pins[i].AddrOfPinnedObject(), pixel_bytes = (uint)layers[i].AsSpan(0, bytes).Length };
            }
            fixed (khaoz_assets_image* first = images)
            {
                var desc = DescribeArray(width, height, layers.Count);
                desc.supplied_levels = 1;
                desc.images = first;
                desc.image_count = (uint)images.Length;
                ulong array;
                khaoz_render_refusal refusal;
                CheckAssetCall(KhaozNative.khaoz_assets_texture_array_create(Token, &desc, &array, &refusal), refusal);
                return array;
            }
        }
        finally
        {
            foreach (var pin in pins)
                if (pin.IsAllocated) pin.Free();
        }
    }

    static khaoz_assets_texture_array_desc DescribeArray(int width, int height, int layers) => new()
    {
        size = (uint)sizeof(khaoz_assets_texture_array_desc),
        version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
        width = checked((uint)width),
        height = checked((uint)height),
        format = (uint)khaoz_gpu_pixel_format.KHAOZ_GPU_FORMAT_RGBA8_UNORM,
        layer_count = (uint)layers,
        level_count = TileGroundMaterialConfig.MipLevelCount(width, height),
    };

    static khaoz_assets_ground_material_desc DescribeGround(khaoz_assets_ground_family family, uint paramsBytes,
        in TerrainSamplerConfig sampler) => new()
        {
            size = (uint)sizeof(khaoz_assets_ground_material_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            family = (uint)family,
            params_bytes = paramsBytes,
            sampler_filter = (uint)sampler.Filter,
            max_anisotropy = sampler.MaximumAnisotropy,
            mip_lod_bias = sampler.MipLodBias,
        };

    internal ulong CreateGroundMaterial(ulong key, khaoz_assets_ground_family family, ulong albedo, ulong surface,
        ReadOnlySpan<Vector4> uniforms, in TerrainSamplerConfig sampler)
    {
        RequireAssetOwner();
        fixed (Vector4* block = uniforms)
        {
            var desc = DescribeGround(family, checked((uint)uniforms.Length * (uint)sizeof(Vector4)), in sampler);
            desc.caller_key = key;
            desc.albedo = albedo;
            desc.surface = surface;
            desc.@params = block;
            ulong material;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_ground_material_create(Token, &desc, &material, &refusal), refusal);
            return material;
        }
    }

    internal void UnpublishGroundMaterial(ulong material)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_ground_material_unpublish(Token, material, &refusal), refusal);
    }

    /// <summary>Reads back one level of one layer of an array.</summary>
    internal void ReadTextureArrayLevel(ulong array, int level, int layer, Span<byte> destination)
    {
        RequireAssetOwner();
        fixed (byte* pixels = destination)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_texture_array_read_level(Token, array, (uint)level, (uint)layer, pixels,
                (uint)destination.Length, &refusal), refusal);
        }
    }

    /// <summary>Reads back the texels of an array, every level of a layer in turn, or the uniform block of a material.</summary>
    internal void ReadGround(ulong asset, Span<byte> destination)
    {
        RequireAssetOwner();
        fixed (byte* bytes = destination)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_ground_read(Token, asset, bytes, (uint)destination.Length,
                &refusal), refusal);
        }
    }
}
