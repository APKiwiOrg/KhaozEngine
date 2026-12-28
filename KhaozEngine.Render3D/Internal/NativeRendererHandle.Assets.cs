using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong CreateTexture(uint key, ReadOnlySpan<byte> rgba, int width, int height, uint levels)
    {
        RequireAssetOwner();
        fixed (byte* pixels = rgba)
        {
            var desc = new khaoz_assets_texture_desc
            {
                size = (uint)sizeof(khaoz_assets_texture_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                width = checked((uint)width),
                height = checked((uint)height),
                format = (uint)khaoz_gpu_pixel_format.KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                level_count = levels,
                caller_key = key,
                pixels = pixels,
                pixel_bytes = (uint)rgba.Length,
            };
            ulong texture;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_texture_create(Token, &desc, &texture, &refusal), refusal);
            return texture;
        }
    }

    internal void UnpublishTexture(ulong texture)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_texture_unpublish(Token, texture, &refusal), refusal);
    }

    internal ulong CreateGradeLook(ulong key, ReadOnlySpan<byte> atlas)
    {
        RequireAssetOwner();
        fixed (byte* pixels = atlas)
        {
            var desc = new khaoz_assets_grade_look_desc
            {
                size = (uint)sizeof(khaoz_assets_grade_look_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                caller_key = key,
                pixels = pixels,
                pixel_bytes = (uint)atlas.Length,
            };
            ulong token;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_grade_look_create(Token, &desc, &token, &refusal), refusal);
            return token;
        }
    }

    internal void UnpublishGradeLook(ulong look)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_grade_look_unpublish(Token, look, &refusal), refusal);
    }

    internal NativeRendererException? ReadRecordedGradeFailure()
    {
        khaoz_render_grade_failure failure = default;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref failure, 1));
        var kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_COLOR_GRADE_FAILURE;
        int size = CopyRecordedDiagnostics(kind, bytes);
        if (size == 0) return null;
        if (size != bytes.Length)
            throw new InvalidOperationException("The native renderer returned an invalid colour grade diagnostic.");
        var refusal = new khaoz_render_refusal
        {
            renderer = Token,
            device = _deviceToken,
            reason = failure.reason,
            descriptor_value = failure.gpu_reason,
            block_kind = (uint)khaoz_assets_kind.KHAOZ_ASSETS_GRADE_LOOK,
        };
        return new NativeRenderFailure(failure.status, refusal, Backend).ToException(
            programId: PostProgramIds.Tonemap, programVariant: PostProgramIds.TonemapGradeVariant);
    }

    internal void ReadGradeAtlas(ulong look, Span<byte> atlas)
    {
        RequireAssetOwner();
        fixed (byte* pixels = atlas)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_grade_look_read_atlas(Token, look, pixels, (uint)atlas.Length,
                &refusal), refusal);
        }
    }

    internal ulong CreateMaterial(ulong albedo, float alphaCutoff, ulong normal = 0, ulong roughness = 0,
        ulong emissive = 0, Vector3 factor = default)
    {
        RequireAssetOwner();
        var desc = new khaoz_assets_material_desc
        {
            size = (uint)sizeof(khaoz_assets_material_desc),
            version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            albedo = albedo,
            normal = normal,
            roughness = roughness,
            emissive = emissive,
            alpha_cutoff = alphaCutoff,
        };
        MemoryMarshal.Write(MemoryMarshal.AsBytes((Span<float>)desc.emissive_factor), in factor);
        ulong material;
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_material_create(Token, &desc, &material, &refusal), refusal);
        return material;
    }

    internal ulong CreateMesh(ulong key, ulong material, ReadOnlySpan<ModelVertex> vertices, ReadOnlySpan<Vector3> outline,
        GpuIndexFormat indexFormat, ReadOnlySpan<byte> indices,
        khaoz_assets_program program = khaoz_assets_program.KHAOZ_ASSETS_PROGRAM_MODEL)
    {
        RequireAssetOwner();
        fixed (ModelVertex* vertexBytes = vertices)
        fixed (Vector3* outlineBytes = outline)
        fixed (byte* indexBytes = indices)
        {
            var desc = new khaoz_assets_mesh_desc
            {
                size = (uint)sizeof(khaoz_assets_mesh_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                material = material,
                caller_key = key,
                vertices = vertexBytes,
                vertex_count = (uint)vertices.Length,
                vertex_stride = (uint)sizeof(ModelVertex),
                vertex_bytes = checked((uint)vertices.Length * (uint)sizeof(ModelVertex)),
                outline_normals = outlineBytes,
                outline_stride = (uint)sizeof(Vector3),
                outline_bytes = checked((uint)outline.Length * (uint)sizeof(Vector3)),
                indices = indexBytes,
                index_count = (uint)(indices.Length / (indexFormat == GpuIndexFormat.UInt16 ? sizeof(ushort) : sizeof(uint))),
                index_bytes = (uint)indices.Length,
                index_format = (uint)indexFormat,
                program = (uint)program,
            };
            ulong mesh;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_mesh_create(Token, &desc, &mesh, &refusal), refusal);
            return mesh;
        }
    }

    internal void AttachWaterDomain(ulong mesh, ReadOnlySpan<byte> domain)
    {
        RequireAssetOwner();
        fixed (byte* bytes = domain)
        {
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_mesh_attach_water_domain(Token, mesh, bytes, (uint)domain.Length, &refusal), refusal);
        }
    }

    internal ulong SetMaterialAnisotropy(int requested)
    {
        RequireAssetOwner();
        try
        {
            ulong retired;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_set_anisotropy(Token, requested, &retired, &refusal), refusal);
            return retired;
        }
        catch (Exception error) when (error is NativeLibraryUnavailableException or EntryPointNotFoundException)
        {
            throw new NativeRendererException(NativeRendererRefusal.NativeLibraryUnavailable,
                "The loaded native runtime does not provide renderer assets.", error)
            { Backend = Backend, DeviceToken = _deviceToken, RendererToken = Token };
        }
    }

    internal void UnpublishMesh(ulong mesh)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_mesh_unpublish(Token, mesh, &refusal), refusal);
    }

    internal void ReleaseAsset(ulong asset)
    {
        if (asset == 0 || IsClosed) return;
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckReleaseCall(KhaozNative.khaoz_assets_release(Token, asset, &refusal), refusal);
    }

    void RequireAssetOwner()
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        RequireOwnerThread();
    }

    void CheckAssetCall(int status, khaoz_render_refusal refusal)
    {
        GC.KeepAlive(this);
        new NativeRenderFailure(status, refusal, Backend).ThrowIfFailed();
    }
}
