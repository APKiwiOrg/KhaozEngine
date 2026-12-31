using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    [Collection("GraphicsBackendGlobalState")]
    public sealed class Render3DSnapshotBackendGpuTests
    {
        const int Width = 80;
        const int Height = 60;

        [GpuFact]
        public void CaptureWithBackend_reports_metadata_for_the_returned_pixels()
        {
            (Action<Scene3D> setup, Action<Scene3D> drawFrame) richScene = CreateScene();
            Render3DCapture capture = Render3DSnapshot.CaptureWithBackend(
                Width, Height, richScene.setup, richScene.drawFrame, default);

            (Action<Scene3D> setup, Action<Scene3D> drawFrame) legacyScene = CreateScene();
            byte[] legacyRgba = Render3DSnapshot.Capture(
                Width, Height, legacyScene.setup, legacyScene.drawFrame, default);

            Assert.Equal(Width, capture.Width);
            Assert.Equal(Height, capture.Height);
            Assert.Equal(Width * Height * 4, capture.Rgba.Length);
            Assert.True(Enum.IsDefined(capture.Backend));
            Assert.False(GpuBackendSelector.IsRetired(capture.Backend));
            Assert.Equal(legacyRgba, capture.Rgba);
            Assert.Null(capture.GpuTimeMs);
        }

        [GpuTheory]
        [InlineData(null, null)]
        [InlineData("managed", null)]
        [InlineData(null, "1")]
        public void SnapshotsAndPreviewsDrawNativeWithATokenUnlessAskedForManaged(string? renderer, string? bake)
        {
            string? previous = Environment.GetEnvironmentVariable("KE_RENDERER");
            string? previousBake = Environment.GetEnvironmentVariable("KE_UPDATE_GOLDENS");
            try
            {
                Environment.SetEnvironmentVariable("KE_RENDERER", renderer);
                Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", bake);
                using var context = GpuDeviceContext.CreateHeadless();
                RendererKind expected = renderer is null && context.GpuDevice is INativeGpuToken
                    ? RendererKind.Native : RendererKind.Managed;

                var (setup, draw) = CreateScene();
                Assert.Equal(expected, Render3DSnapshot.CaptureWithBackend(Width, Height, setup, draw, default).Renderer);
                using var preview = new Render3DPreview(context.GpuDevice, Width, Height);
                Assert.Equal(expected, preview.Scene.SelectedRenderer);
            }
            finally
            {
                Environment.SetEnvironmentVariable("KE_RENDERER", previous);
                Environment.SetEnvironmentVariable("KE_UPDATE_GOLDENS", previousBake);
            }
        }

        [NativeRendererFaultTheory]
        [InlineData(RendererArm.Managed, false)]
        [InlineData(RendererArm.Managed, true)]
        [InlineData(RendererArm.Native, false)]
        [InlineData(RendererArm.Native, true)]
        public unsafe void CaptureReportsOptInGpuTimeWhenTheDeviceCanSupplyIt(RendererArm renderer, bool disableTimestamps)
        {
            const string setting = "KE_RENDERER";
            const byte disableNextDeviceTimestamps = 79;
            string? previous = Environment.GetEnvironmentVariable(setting);
            nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
            try
            {
                Environment.SetEnvironmentVariable(setting, renderer.ToString());
                if (disableTimestamps)
                {
                    var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
                    control(disableNextDeviceTimestamps);
                }

                var (setup, draw) = CreateScene();
                var capture = Render3DSnapshot.CaptureWithGpuTime(Width, Height, setup, draw, frames: 2);
                Assert.Equal((RendererKind)renderer, capture.Renderer);
                Assert.Equal(!disableTimestamps, capture.GpuTimeMs.HasValue);
            }
            finally
            {
                Environment.SetEnvironmentVariable(setting, previous);
                NativeLibrary.Free(fixture);
            }
        }

        static (Action<Scene3D> Setup, Action<Scene3D> DrawFrame) CreateScene()
        {
            MeshHandle box = default;
            return (
                scene =>
                {
                    box = scene.LoadMesh(MeshPrimitives.Box(0.9f));
                    scene.Camera.Frame(Vector3.Zero, new Vector3(3f, 3f, 3f));
                },
                scene => scene.Draw(
                    box,
                    Matrix4x4.CreateRotationY(0.35f),
                    new Color(0.2f, 0.7f, 0.3f, 1f)));
        }
    }
}
