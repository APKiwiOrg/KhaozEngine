using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeWaterCapture _nativeWater = new();

    NativeWater CaptureNativeWater(in NativeFrameSettings settings) =>
        _nativeWater.Capture(CollectionsMarshal.AsSpan(_waterPlanes), _boundedWater.Count, in _currentFrameView,
            ToRender(ActiveCamera.Eye), Post, in settings.Environment);
}
