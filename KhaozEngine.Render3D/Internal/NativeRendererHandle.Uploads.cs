using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong BeginTexture(int width, int height)
    {
        var texture = new khaoz_assets_texture_desc
        {
            size = (uint)sizeof(khaoz_assets_texture_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            width = checked((uint)width),
            height = checked((uint)height),
            format = (uint)khaoz_gpu_pixel_format.KHAOZ_GPU_FORMAT_RGBA8_UNORM,
            mip_policy = (uint)khaoz_assets_mip_policy.KHAOZ_ASSETS_MIPS_FULL,
            pixel_bytes = checked((uint)width * (uint)height * 4),
        };
        return BeginStaged(khaoz_assets_kind.KHAOZ_ASSETS_TEXTURE, texture: &texture);
    }

    internal ulong BeginMaterial(Vector3 glow, float alphaCutoff)
    {
        var material = new khaoz_assets_material_desc
        {
            size = (uint)sizeof(khaoz_assets_material_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            alpha_cutoff = alphaCutoff,
        };
        MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)material.emissive_factor), in glow);
        return BeginStaged(khaoz_assets_kind.KHAOZ_ASSETS_MATERIAL, material: &material);
    }

    internal ulong BeginMesh(in NativeMeshShape shape)
    {
        var mesh = new khaoz_assets_mesh_desc
        {
            size = (uint)sizeof(khaoz_assets_mesh_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            vertex_count = (uint)shape.Vertices,
            vertex_stride = (uint)sizeof(ModelVertex),
            vertex_bytes = checked((uint)shape.Vertices * (uint)sizeof(ModelVertex)),
            outline_stride = (uint)sizeof(Vector3),
            outline_bytes = checked((uint)shape.Vertices * (uint)sizeof(Vector3)),
            index_count = (uint)shape.Indices,
            index_bytes = checked((uint)shape.Indices * (shape.Format == GpuIndexFormat.UInt16 ? sizeof(ushort) : (uint)sizeof(uint))),
            index_format = (uint)shape.Format,
        };
        return BeginStaged(khaoz_assets_kind.KHAOZ_ASSETS_MESH, mesh: &mesh, waterDomainBytes: shape.WaterDomainBytes);
    }

    internal ulong BeginTransfer() => BeginStaged(khaoz_assets_kind.KHAOZ_ASSETS_TRANSFER);

    ulong BeginStaged(khaoz_assets_kind kind, khaoz_assets_texture_desc* texture = null, khaoz_assets_material_desc* material = null,
        khaoz_assets_mesh_desc* mesh = null, int waterDomainBytes = 0)
    {
        RequireAssetOwner();
        var desc = new khaoz_assets_staged_desc
        {
            size = (uint)sizeof(khaoz_assets_staged_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            kind = (uint)kind,
            water_domain_bytes = (uint)waterDomainBytes,
            texture = texture,
            material = material,
            mesh = mesh,
        };
        ulong asset;
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_staged_begin(Token, &desc, &asset, &refusal), refusal);
        return asset;
    }

    internal void WriteStaged(ulong asset, khaoz_assets_stream stream, int offset, ReadOnlySpan<byte> bytes)
    {
        RequireAssetOwner();
        fixed (byte* source = bytes)
        {
            var range = new khaoz_assets_write_desc
            {
                size = (uint)sizeof(khaoz_assets_write_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                stream = (uint)stream,
                offset = (uint)offset,
                byte_count = (uint)bytes.Length,
                bytes = source,
            };
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_staged_write(Token, asset, &range, &refusal), refusal);
        }
    }

    internal void SubmitTransfer(ulong transfer, ReadOnlySpan<ulong> textures)
    {
        RequireAssetOwner();
        fixed (ulong* tokens = textures)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_staged_submit(Token, transfer, tokens, (uint)textures.Length, &refusal), refusal);
        }
    }

    internal bool TransferReady(ulong transfer)
    {
        RequireAssetOwner();
        uint ready;
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_staged_ready(Token, transfer, &ready, &refusal), refusal);
        return ready != 0;
    }

    internal void PublishMesh(ulong mesh, ulong key, ulong material) => PublishStaged(mesh, key, [material]);

    /// <summary>Publishes a material over its albedo, normal, roughness and emissive textures.</summary>
    internal void PublishMaterial(ulong material, ReadOnlySpan<ulong> textures) => PublishStaged(material, 0, textures);

    void PublishStaged(ulong asset, ulong key, ReadOnlySpan<ulong> references)
    {
        RequireAssetOwner();
        var desc = new khaoz_assets_publish_desc
        {
            size = (uint)sizeof(khaoz_assets_publish_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            caller_key = key,
        };
        references.CopyTo(desc.references);
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_staged_publish(Token, asset, &desc, &refusal), refusal);
    }

    internal void ReadStream(ulong asset, khaoz_assets_stream stream, Span<byte> destination)
    {
        RequireAssetOwner();
        fixed (byte* bytes = destination)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_stream_read(Token, asset, (uint)stream, bytes, (uint)destination.Length, &refusal), refusal);
        }
    }
}
