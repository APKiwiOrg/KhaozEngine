using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    // Only the native renderer holds the buffers of this mesh, and it never reaches a managed pass or UnloadMesh.
    internal MeshHandle PublishStagedMesh(in SceneUploadPublication source, NativeStagedMesh staged, in SurfaceMaps maps, long meshOrder) =>
        KeepPublished(PublishMesh(source, null!, null!, null!, null, null, alphaCutoff: source.AlphaCutoff, meshOrder: meshOrder,
            nativeUpload: new(default, null, source.IndexFormat, maps, NativeResourceGap.None, Staged: staged)));
}
