using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D
{
    /// <summary>What one mesh upload copies and publishes, worked out ahead of the scene thread.</summary>
    internal class PreparedMeshUpload
    {
        internal PreparedMeshUpload(GroundUploadStreams streams, ushort[]? indices16,
            in SceneUploadPublication publication)
        {
            Streams = streams;
            Indices16 = indices16;
            Publication = publication;
        }

        /// <summary>The streams. Their indices may be empty when <see cref="Indices16"/> is there.</summary>
        internal GroundUploadStreams Streams { get; }
        internal ushort[]? Indices16 { get; }
        internal SceneUploadPublication Publication { get; }

        /// <summary>Prepares a mesh as it stands, with outline normals of the caller's or its own.</summary>
        internal static PreparedMeshUpload From(GltfMesh mesh, Vector3[]? outlineNormals = null) => new(
            new GroundUploadStreams(mesh.Vertices, outlineNormals ?? OutlineNormalBuilder.Build(mesh.Vertices, mesh.Indices32),
                mesh.Indices32), Narrow(mesh.Indices32, mesh.IndexFormat), SceneUploadPublication.From(mesh));

        /// <summary>Takes streams that a producer finished, with the facts it found while it made them.</summary>
        internal static PreparedMeshUpload Finished(ModelVertex[] vertices, Vector3[] outlineNormals, ushort[]? indices16,
            uint[]? indices32, in MeshBounds bounds, bool finiteAttributes, bool untangented)
        {
            string fingerprint = indices16 is null
                ? CoverageUploadEvidence.Hash(vertices, indices32) : CoverageUploadEvidence.Hash(vertices, indices16);
            return new PreparedMeshUpload(new GroundUploadStreams(vertices, outlineNormals, indices32 ?? []), indices16,
                new SceneUploadPublication(bounds, indices16?.Length ?? indices32!.Length,
                    indices16 is null ? GpuIndexFormat.UInt32 : GpuIndexFormat.UInt16,
                    new CoverageUploadEvidence(fingerprint, bounds, finiteAttributes), OpaqueFoliage: untangented));
        }

        internal static ushort[]? Narrow(uint[] indices, GpuIndexFormat format) =>
            format == GpuIndexFormat.UInt32 ? null : MeshIndices.Narrow(indices);
    }

    public sealed partial class Scene3D
    {
        /// <summary><see cref="LoadMesh(GltfMesh)"/> with the work on the mesh already done.</summary>
        internal MeshHandle LoadPreparedMesh(PreparedMeshUpload prepared) =>
            LoadMeshInternal(null, null, prepared: prepared);
    }
}
