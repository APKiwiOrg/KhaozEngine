using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeDebugEffects CaptureNativeEffects() => new(
        CollectionsMarshal.AsSpan(_fillVerts), CollectionsMarshal.AsSpan(_depthLineVerts));
}
