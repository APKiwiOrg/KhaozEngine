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

    /// <summary>Mip levels of the texture behind <paramref name="h"/> on either renderer, 0 for an empty slot.</summary>
    internal uint MipLevelsOf(TextureHandle h) => !h.IsValid ? 0u
        : _nativeRenderer is { } native ? native.Assets.TextureLevels(h.ListIndex) : _textures[h.ListIndex]?.MipLevels ?? 0u;

    /// <summary>Number of texture slots with a live GPU texture.</summary>
    internal int LiveTextureCount
    {
        get
        {
            if (_nativeRenderer is { } native) return native.Assets.LiveTextureCount;
            int count = 0;
            foreach (var texture in _textures)
                if (texture is not null) count++;
            return count;
        }
    }
}
