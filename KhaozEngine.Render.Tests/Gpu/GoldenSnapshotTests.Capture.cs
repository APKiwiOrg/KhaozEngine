using System;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class GoldenSnapshotTests
{
    internal Action<int, int, Action<Scene3D>, Action<Scene3D, int>, ShadowSettings?>? VerifyFirstRecord { get; init; }
    internal Action<int, int, Action<Scene3D>, Action<Scene3D, int>, int, ShadowSettings?>? VerifyCapture { get; init; }

    internal byte[] CaptureAtmosphereOffScene(bool explicitlyDisabled) => explicitlyDisabled
        ? CaptureScene3dScene(scene => scene.Post.Atmosphere.Enabled = false)
        : CaptureScene3dScene(scene => Xunit.Assert.False(scene.Post.Atmosphere.Enabled));

    byte[] Capture3D(int width, int height, Action<Scene3D> setup, Action<Scene3D> drawFrame,
        int frames = 1, ShadowSettings? shadows = null)
    {
        VerifyFirstRecord?.Invoke(width, height, setup, (scene, _) => drawFrame(scene), shadows);
        VerifyCapture?.Invoke(width, height, setup, (scene, _) => drawFrame(scene), frames, shadows);
        return Render3DSnapshot.Capture(width, height, setup, drawFrame, frames, shadows);
    }

    void Capture3DSequence(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> drawFrame,
        int frames, Action<int, Render3DCapture> onFrame, int warmupFrames = 0, ShadowSettings? shadows = null)
    {
        VerifyFirstRecord?.Invoke(width, height, setup, drawFrame, shadows);
        Render3DSnapshot.CaptureSequence(width, height, setup, drawFrame, frames, onFrame, warmupFrames, shadows);
    }
}
