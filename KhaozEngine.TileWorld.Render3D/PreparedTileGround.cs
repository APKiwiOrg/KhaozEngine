using System.Numerics;
using System.Runtime.CompilerServices;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

/// <summary>One region-plane's ground as a build finished it: the mesh, and for the shipped scene the upload streams
/// made with it, so that the scene thread only copies.</summary>
public sealed class PreparedTileGround
{
    internal PreparedTileGround(GltfMesh mesh, PreparedGroundUpload upload)
    {
        Mesh = mesh;
        Upload = upload;
    }

    /// <summary>The ground mesh in region-local coordinates. A scene of the host's own uploads it with
    /// <see cref="ITileWorldScene.LoadMesh(GltfMesh, Scene3D.TileGroundMaterialHandle)"/>.</summary>
    public GltfMesh Mesh { get; }

    internal PreparedGroundUpload Upload { get; }

    internal long UploadBytes => Upload.Streams.Vertices.Length * (long)Unsafe.SizeOf<ModelVertex>()
        + Upload.Streams.OutlineNormals.Length * (long)Unsafe.SizeOf<Vector3>()
        + Upload.Streams.Indices.Length * (Upload.Indices16 is null ? 4L : 2L);
}
