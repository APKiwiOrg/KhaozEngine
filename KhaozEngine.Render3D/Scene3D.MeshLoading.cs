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
            SurfaceMaps nativeMaps = default, PreparedGroundUpload? prepared = null)
        {
            var f = _gd.Factory;
            IGpuBuffer? vb = null, outlineNormalVb = null, ib = null;
            IGpuResourceSet? shadowCutout = null;
            try
            {
                if (alphaCutoff > 0f && cutoutAlbedo is not null)
                    shadowCutout = _model.ShadowMap.CreateCutoutMaterialSet(cutoutAlbedo);
                GroundUploadStreams upload = prepared?.Streams ?? PrepareStreams(mesh, tileGroundMaterial >= 0, outlineNormals);
                var narrowed = prepared is null ? NarrowIndices(upload.Indices, mesh.IndexFormat) : prepared.Indices16;
                if (_nativeRenderer is null)
                {
                    vb = f.CreateBuffer(new GpuBufferDescription(
                        (uint)(upload.Vertices.Length * ModelVertex.SizeInBytes), GpuBufferUsage.VertexBuffer));
                    _gd.UpdateBuffer(vb, 0, upload.Vertices);
                    outlineNormalVb = f.CreateBuffer(new GpuBufferDescription(
                        (uint)(upload.OutlineNormals.Length * sizeof(float) * 3), GpuBufferUsage.VertexBuffer));
                    _gd.UpdateBuffer(outlineNormalVb, 0, upload.OutlineNormals);
                    ib = CreateIndexBuffer(upload.Indices, narrowed);
                }
                GroundSlot? ground = splatMaterial >= 0 ? new(splatMaterial, Splat: true)
                    : tileGroundMaterial >= 0 ? new(tileGroundMaterial, Splat: false) : null;
                var nativeUpload = new NativeSceneAssets.MeshUpload(upload, narrowed, mesh.IndexFormat, nativeMaps,
                    NativeResourceGap.None, ground, tileGroundProgram);

                return PublishMesh(prepared?.Publication ?? SceneUploadPublication.From(mesh), vb, outlineNormalVb, ib, material, outlineMaterial,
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

        static GroundUploadStreams PrepareStreams(GltfMesh mesh, bool tileGround, Vector3[]? outlineNormals)
        {
            outlineNormals ??= OutlineNormalBuilder.Build(mesh.Vertices, mesh.Indices32);
            return tileGround
                ? ExactGroundMeshReuse.Compact(mesh.Vertices, outlineNormals, mesh.Indices32)
                : new(mesh.Vertices, outlineNormals, mesh.Indices32);
        }

        static ushort[]? NarrowIndices(uint[] indices, GpuIndexFormat format) =>
            format == GpuIndexFormat.UInt32 ? null : MeshIndices.Narrow(indices);

        IGpuBuffer CreateIndexBuffer(uint[] indices, GpuIndexFormat format) =>
            CreateIndexBuffer(indices, NarrowIndices(indices, format));

        IGpuBuffer CreateIndexBuffer(uint[] indices, ushort[]? narrowed) => narrowed is null
            ? UploadGeometryBuffer(indices, sizeof(uint), GpuBufferUsage.IndexBuffer)
            : UploadGeometryBuffer(narrowed, sizeof(ushort), GpuBufferUsage.IndexBuffer);

        IGpuBuffer UploadGeometryBuffer<T>(T[] data, uint stride, GpuBufferUsage usage) where T : unmanaged
        {
            IGpuBuffer buffer = _gd.Factory.CreateBuffer(new GpuBufferDescription(checked((uint)data.Length * stride), usage));
            try
            {
                _gd.UpdateBuffer(buffer, 0, data);
                return buffer;
            }
            catch
            {
                // The refused upload can already be queued on the device.
                _retired.Retire(buffer);
                throw;
            }
        }
    }
}
