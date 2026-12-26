using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal ulong NativeRendererTokenForTests => _nativeRenderer?.Token ?? 0;

    internal NativeMeshResource NativeResource(MeshHandle mesh) =>
        _nativeRenderer?.Assets.MeshResource(mesh) ?? new(0, NativeResourceGap.ManagedRenderer);

    internal NativeMeshResource NativeResource(SkinnedMeshHandle mesh) =>
        _nativeRenderer?.Assets.SkinResource(mesh) ?? new(0, NativeResourceGap.ManagedRenderer);

    internal ulong NativeTextureToken(TextureHandle texture) =>
        texture.IsValid ? _nativeRenderer?.Assets.TextureToken(texture.ListIndex) ?? 0 : 0;
}
