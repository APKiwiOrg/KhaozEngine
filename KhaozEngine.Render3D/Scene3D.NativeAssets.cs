using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal NativeRendererHandle? NativeRendererForTests => _nativeRenderer?.Handle;

    internal NativeMeshResource NativeResource(MeshHandle mesh) =>
        _nativeRenderer?.Assets.MeshResource(mesh) ?? new(0, NativeResourceGap.ManagedRenderer);

    internal NativeMeshResource NativeResource(SkinnedMeshHandle mesh) =>
        new(0, _nativeRenderer is null ? NativeResourceGap.ManagedRenderer
            : _skinnedSlots.IsValid(mesh.Index, mesh.Generation) ? NativeResourceGap.Skinned : NativeResourceGap.StaleMesh);

    internal ulong NativeTextureToken(TextureHandle texture) =>
        texture.IsValid ? _nativeRenderer?.Assets.TextureToken(texture.ListIndex) ?? 0 : 0;
}
