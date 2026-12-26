using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal ulong NativeRendererTokenForTests => _nativeRenderer?.Token ?? 0;

    internal NativeMeshResource NativeResource(MeshHandle mesh) =>
        _nativeRenderer?.Assets.MeshResource(mesh) ?? new(0, NativeResourceGap.ManagedRenderer);

    internal NativeMeshResource NativeResource(SkinnedMeshHandle mesh) =>
        _nativeRenderer?.Assets.SkinResource(mesh) ?? new(0, NativeResourceGap.ManagedRenderer);

    // The sets of a managed mesh tell. An admitted mesh of the native renderer has none.
    bool UsesExtendedMaterial(in NativeMeshResource resource, IGpuResourceSet? managed) =>
        _nativeRenderer is null ? _model.UsesExtendedMaterial(managed) : resource.ExtendedMaterial;

    // An admitted upload can have made this texture, and then only the native renderer holds it.
    bool IsNativeOnly(TextureHandle texture) => _textures[texture.ListIndex] is null && NativeTextureToken(texture) != 0;

    internal ulong NativeTextureToken(TextureHandle texture) =>
        texture.IsValid ? _nativeRenderer?.Assets.TextureToken(texture.ListIndex) ?? 0 : 0;
}
