using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class GoldenSnapshotTests
{
    internal Action<int, int, Action<Scene3D>, Action<Scene3D, int>, ShadowSettings?>? VerifyFirstRecord { get; init; }
    internal Action<int, int, Action<Scene3D>, Action<Scene3D, int>, int, ShadowSettings?>? VerifyCapture { get; init; }
    internal RendererKind? ExpectedSnapshotRenderer { get; init; }

    internal byte[] CaptureAtmosphereOffScene(bool explicitlyDisabled) => explicitlyDisabled
        ? CaptureScene3dScene(scene => scene.Post.Atmosphere.Enabled = false)
        : CaptureScene3dScene(scene => Xunit.Assert.False(scene.Post.Atmosphere.Enabled));

    byte[] Capture3D(int width, int height, Action<Scene3D> setup, Action<Scene3D> drawFrame,
        int frames = 1, ShadowSettings? shadows = null)
    {
        VerifyFirstRecord?.Invoke(width, height, setup, (scene, _) => drawFrame(scene), shadows);
        VerifyCapture?.Invoke(width, height, setup, (scene, _) => drawFrame(scene), frames, shadows);
        using var recording = ExpectedSnapshotRenderer is { } expected
            ? new SnapshotRecorderCheck(expected, Math.Max(expected == RendererKind.Native ? 2 : 1, frames))
            : null;
        byte[] pixels = SkinnedFixturePreview.Snapshot(width, height, setup, drawFrame, frames, shadows);
        recording?.RequireComplete();
        return pixels;
    }

    void Capture3DSequence(int width, int height, Action<Scene3D> setup, Action<Scene3D, int> drawFrame,
        int frames, Action<int, Render3DCapture> onFrame, int warmupFrames = 0, ShadowSettings? shadows = null)
    {
        VerifyFirstRecord?.Invoke(width, height, setup, drawFrame, shadows);
        VerifyCapture?.Invoke(width, height, setup, drawFrame, frames + warmupFrames, shadows);
        using var recording = ExpectedSnapshotRenderer is { } expected ? new SnapshotRecorderCheck(expected, frames) : null;
        Render3DSnapshot.CaptureSequence(width, height, setup, drawFrame, frames, onFrame, warmupFrames, shadows);
        recording?.RequireComplete();
    }

    sealed class SnapshotRecorderCheck : IDisposable
    {
        readonly Action<RendererKind?>? _previous = Render3DSnapshotRunner.FrameRecorded;
        readonly int _expectedFrames;
        int _observedFrames;

        internal SnapshotRecorderCheck(RendererKind expected, int expectedFrames)
        {
            _expectedFrames = expectedFrames;
            Render3DSnapshotRunner.FrameRecorded = actual =>
            {
                Assert.Equal(expected, actual);
                _observedFrames++;
            };
        }

        internal void RequireComplete() => Assert.Equal(_expectedFrames, _observedFrames);

        public void Dispose() => Render3DSnapshotRunner.FrameRecorded = _previous;
    }
}
