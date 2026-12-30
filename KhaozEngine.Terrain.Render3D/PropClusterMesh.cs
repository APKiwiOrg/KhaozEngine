using System.Threading;
using KhaozEngine.Render3D;

namespace KhaozEngine.Terrain;

/// <summary>One cluster's merged mesh as its build finished it: the streams that an upload only copies.</summary>
internal sealed class PropClusterMesh(PreparedMeshUpload upload)
{
    GltfMesh? _mesh;

    /// <summary>Prepares a mesh that was merged elsewhere.</summary>
    internal PropClusterMesh(GltfMesh mesh) : this(PreparedMeshUpload.From(mesh)) => _mesh = mesh;

    internal PreparedMeshUpload Upload { get; } = upload;
    internal int TriangleCount => Upload.Publication.IndexCount / 3;

    /// <summary>The size of the merged mesh with the 32-bit indices of <see cref="GltfMesh"/>.</summary>
    internal long Bytes => (long)Upload.Streams.Vertices.Length * ModelVertex.SizeInBytes
        + (long)Upload.Publication.IndexCount * sizeof(uint);

    /// <summary>The mesh of the streams, made when it is first read.</summary>
    internal GltfMesh Mesh => LazyInitializer.EnsureInitialized(ref _mesh, () => Upload.Indices16 is { } narrow
        ? new GltfMesh(Upload.Streams.Vertices, narrow)
        : new GltfMesh(Upload.Streams.Vertices, Upload.Streams.Indices));
}
