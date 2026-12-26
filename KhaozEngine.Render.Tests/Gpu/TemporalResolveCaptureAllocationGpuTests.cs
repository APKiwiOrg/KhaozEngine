using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// A STEADY RESOLVING FRAME WITH A CAPTURE IN IT ALLOCATES NOTHING. Each frame renders the main view, which resolves
    /// and runs the display chain, then a capture from another camera at the same size, which runs the internal chain on
    /// its own post chain, both with bloom on. Neither chain is rebound, and nothing is added or recreated, once the first
    /// capture has brought the internal chain's targets into being. The display chain runs the default sharpen.
    /// </summary>
    [Collection("AllocSensitive")]
    public sealed class TemporalResolveCaptureAllocationGpuTests(ITestOutputHelper output)
    {
        const int W = 320, H = 180, Warm = 8, Measured = 16;

        [GpuFact]
        public void A_steady_resolving_frame_with_a_capture_every_frame_allocates_nothing()
        {
            using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
            IGpuDevice gd = gpu.GpuDevice;
            using IGpuTexture display = Target(gd), capture = Target(gd);
            using IGpuFramebuffer displayFb = gd.Factory.CreateFramebuffer(null, display);
            using IGpuFramebuffer captureFb = gd.Factory.CreateFramebuffer(null, capture);
            using IGpuCommandList cl = gd.Factory.CreateCommandList();
            using var scene = new Scene3D(gd, displayFb.Outputs, renderer: RendererKind.Managed);
            scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
            scene.Post.UseSmoothPreset();
            scene.Post.Bloom.Enabled = true;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
            scene.Post.Temporal.Upscale = TemporalUpscale.Quality;
            scene.Camera.OrthoSize = 10f;
            MeshHandle box = scene.LoadMesh(MeshPrimitives.Box(1f));
            var other = new FlyCamera3D
            {
                Position = new Vector3(4f, 3f, 6f),
                Yaw = 3.6f,
                Pitch = -0.35f,
                AspectRatio = W / (float)H,
            };
            int n = 0;

            void Frame()
            {
                scene.Begin();
                scene.EffectTimeSeconds = n / 60f;
                scene.Camera.Target = new Vector3(0.05f * n, 0f, 0f);
                scene.Draw(box, Matrix4x4.CreateScale(40f, 0.2f, 40f) * Matrix4x4.CreateTranslation(0f, -0.6f, 0f));
                scene.Draw(box, Matrix4x4.CreateTranslation(0f, 0.5f, 0f), new Color(3f, 2.5f, 1.5f, 1f));
                scene.DrawBeam(new Vector3(-4f, 1f, 0f), new Vector3(4f, 1f, 0f), 0.3f, Color.White);
                scene.PrepareFrame();
                using (GpuRecording.Open(gd, cl, nameof(TemporalResolveCaptureAllocationGpuTests)))
                    scene.RenderInternal(cl, W, H, displayFb);
                gd.Submit(cl);
                scene.CameraOverride = other;
                using (GpuRecording.Open(gd, cl, nameof(TemporalResolveCaptureAllocationGpuTests)))
                    scene.RenderInternal(cl, W, H, captureFb);
                gd.Submit(cl);
                scene.CameraOverride = null;
                gd.WaitForIdle();
                n++;
            }
            void Frames(int count) { for (int i = 0; i < count; i++) Frame(); }

            Frames(Warm);
            Assert.False(scene.ResolvedLastRenderForTests);   // the last render was the capture
            Assert.True(scene.LaterRenderPostCreatedForTests && scene.BloomAllocated && scene.InternalPingsAllocatedForTests);
            Assert.True(scene.TemporalPostTargetsForTests!.BloomAllocated);
            Assert.True(scene.TemporalSharpenBuiltForTests && !scene.LaterRenderSharpenBuiltForTests,
                "the measured frames must run the default sharpen on the display chain and not on the capture's");
            Assert.True(scene.LastTemporalDiagnostics.HistoryValid);

            string what = $"{Measured} steady resolving frames with a capture each";
            long allocated = AllocationMeasurement.Measure(what, () => Frames(Measured));
            output.WriteLine($"{what}: {allocated} bytes");
            Assert.True(allocated == 0, $"{what} allocated {allocated} bytes");
            Assert.True(scene.LastTemporalDiagnostics.HistoryValid, "the captures reset the main view's history");
        }

        static IGpuTexture Target(IGpuDevice gd) => gd.Factory.CreateTexture(GpuTextureDescription.Texture2D(W, H,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
    }
}
