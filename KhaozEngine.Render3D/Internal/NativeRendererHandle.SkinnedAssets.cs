using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal sealed unsafe partial class NativeRendererHandle
{
    internal ulong CreateSkinnedMesh(ulong key, ulong material, ulong source, ReadOnlySpan<SkinnedVertex> vertices,
        int boneCount, GpuIndexFormat indexFormat, ReadOnlySpan<byte> indices, Vector4 sphere)
    {
        RequireAssetOwner();
        fixed (SkinnedVertex* vertexBytes = vertices)
        fixed (byte* indexBytes = indices)
        {
            var desc = new khaoz_assets_skinned_mesh_desc
            {
                size = (uint)sizeof(khaoz_assets_skinned_mesh_desc),
                version = KhaozNative.KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                material = material,
                source = source,
                caller_key = key,
                vertices = vertexBytes,
                vertex_count = (uint)vertices.Length,
                vertex_stride = vertices.IsEmpty ? 0u : (uint)sizeof(SkinnedVertex),
                vertex_bytes = checked((uint)vertices.Length * (uint)sizeof(SkinnedVertex)),
                bone_count = (uint)boneCount,
                indices = indexBytes,
                index_count = (uint)(indices.Length / (indexFormat == GpuIndexFormat.UInt16 ? sizeof(ushort) : sizeof(uint))),
                index_bytes = (uint)indices.Length,
                index_format = (uint)indexFormat,
            };
            sphere.CopyTo(desc.bounds);
            ulong mesh;
            khaoz_render_refusal refusal;
            CheckAssetCall(KhaozNative.khaoz_assets_skinned_mesh_create(Token, &desc, &mesh, &refusal), refusal);
            return mesh;
        }
    }

    internal void SetSkinnedBounds(ulong mesh, Vector4 sphere)
    {
        RequireAssetOwner();
        khaoz_render_refusal refusal;
        CheckAssetCall(KhaozNative.khaoz_assets_skinned_mesh_set_bounds(Token, mesh, &sphere.X, &refusal), refusal);
    }
}
