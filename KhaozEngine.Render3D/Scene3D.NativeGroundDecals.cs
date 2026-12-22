using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeGroundDecals CaptureGroundDecals()
    {
        bool drawsBlobs = Post.Quality.Shadows.ResolveFor(_gd.Capabilities).Effective == ShadowMode.Blob;
        return new(drawsBlobs ? CollectionsMarshal.AsSpan(_shadowBlobs) : default, CollectionsMarshal.AsSpan(_decals),
            _currentFrameView.JitteredViewProjection, DecalQuality);
    }
}
