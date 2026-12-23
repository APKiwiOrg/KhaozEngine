using System.Runtime.InteropServices;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly NativeWaterCapture _nativeWater = new();

    NativeWater CaptureNativeWater(in NativeFrameSettings settings) =>
        _nativeWater.Capture(CollectionsMarshal.AsSpan(_waterPlanes), _boundedWater.Count, in _currentFrameView,
            ToRender(ActiveCamera.Eye), Post, in settings.Environment);

    // The managed ocean advances once per Begin, so a second view with water has no state to draw from.
    void RefuseLaterWater(NativeSceneRenderer native)
    {
        if (_waterPlanes.Count > 0 || _boundedWater.Count > 0) throw native.CreateLaterWaterRefusal();
    }
}
