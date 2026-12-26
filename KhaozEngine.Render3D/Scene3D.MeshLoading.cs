using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D
{
    /// <summary>Rigid mesh upload and the outline-only normal stream built beside the ordinary model stream.</summary>
    public sealed partial class Scene3D
    {
        // cutoutAlbedo is the MASK mesh's albedo texture (issue #15). With a positive alphaCutoff it gets a shadow
        // cutout set, so the depth pass alpha-tests this mesh the way the colour pass does. Without either, none is
        // built and the mesh keeps the depth-only shadow pipeline.
        MeshHandle LoadMeshInternal(GltfMesh mesh, IGpuResourceSet? material,
            IGpuResourceSet? outlineMaterial = null, int splatMaterial = -1,
            float alphaCutoff = 0f, int tileGroundMaterial = -1, Vector3[]? outlineNormals = null,
            IGpuTexture? cutoutAlbedo = null, TileGroundProgram tileGroundProgram = TileGroundProgram.Plain,
            SurfaceMaps nativeMaps = default)
        {
            var f = _gd.Factory;
            IGpuBuffer? vb = null, outlineNormalVb = null, ib = null;
            IGpuResourceSet? shadowCutout = null;
            try
            {
                if (alphaCutoff > 0f && cutoutAlbedo is not null)
                    shadowCutout = LoadModel.ShadowMap.CreateCutoutMaterialSet(cutoutAlbedo);
                outlineNormals ??= OutlineNormalBuilder.Build(mesh.Vertices, mesh.Indices32);
                GroundUploadStreams upload = tileGroundMaterial >= 0
                    ? ExactGroundMeshReuse.Compact(mesh.Vertices, outlineNormals, mesh.Indices32)
                    : new(mesh.Vertices, outlineNormals, mesh.Indices32);
                vb = f.CreateBuffer(new GpuBufferDescription(
                    (uint)(upload.Vertices.Length * ModelVertex.SizeInBytes), GpuBufferUsage.VertexBuffer));
                _gd.UpdateBuffer(vb, 0, upload.Vertices);
                outlineNormalVb = f.CreateBuffer(new GpuBufferDescription(
                    (uint)(upload.OutlineNormals.Length * sizeof(float) * 3), GpuBufferUsage.VertexBuffer));
                _gd.UpdateBuffer(outlineNormalVb, 0, upload.OutlineNormals);
                ib = CreateIndexBuffer(upload.Indices, mesh.IndexFormat, out ushort[]? narrowed);
                GroundSlot? ground = splatMaterial >= 0 ? new(splatMaterial, Splat: true)
                    : tileGroundMaterial >= 0 ? new(tileGroundMaterial, Splat: false) : null;
                var nativeUpload = new NativeSceneAssets.MeshUpload(upload, narrowed, mesh.IndexFormat, nativeMaps,
                    NativeResourceGap.None, ground, tileGroundProgram);

                return PublishMesh(mesh, vb, outlineNormalVb, ib, material, outlineMaterial,
                    splatMaterial, alphaCutoff, tileGroundMaterial, shadowCutout, tileGroundProgram: tileGroundProgram,
                    nativeUpload: nativeUpload);
            }
            catch
            {
                vb?.Dispose();
                outlineNormalVb?.Dispose();
                ib?.Dispose();
                material?.Dispose();
                outlineMaterial?.Dispose();
                shadowCutout?.Dispose();
                throw;
            }
        }

        /// <summary>Create and fill a GPU index buffer at the mesh's chosen index width.</summary>
        IGpuBuffer CreateIndexBuffer(uint[] indices32, GpuIndexFormat format) =>
            CreateIndexBuffer(indices32, format, out _);

        IGpuBuffer CreateIndexBuffer(uint[] indices32, GpuIndexFormat format, out ushort[]? narrowed)
        {
            narrowed = null;
            var f = _gd.Factory;
            if (format == GpuIndexFormat.UInt32)
            {
                var ib = f.CreateBuffer(new GpuBufferDescription(
                    (uint)(indices32.Length * sizeof(uint)), GpuBufferUsage.IndexBuffer));
                _gd.UpdateBuffer(ib, 0, indices32);
                return ib;
            }
            var i16 = new ushort[indices32.Length];
            for (int i = 0; i < i16.Length; i++) i16[i] = (ushort)indices32[i];
            var ib16 = f.CreateBuffer(new GpuBufferDescription(
                (uint)(i16.Length * sizeof(ushort)), GpuBufferUsage.IndexBuffer));
            _gd.UpdateBuffer(ib16, 0, i16);
            narrowed = i16;
            return ib16;
        }
    }
}
