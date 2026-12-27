using System.Diagnostics;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererTimingTests
{
    [NativeRendererCandidateTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeTimingMeasuresActiveGroupsAndPublishesOnlySuccessfulTimedViews(bool shadows)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        var factory = device.Factory;
        const int width = 64, height = 48;
        using var texture = factory.CreateTexture(GpuTextureDescription.Texture2D(width, height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = factory.CreateFramebuffer(null, texture);
        using var commands = factory.CreateCommandList();

        using var control = MakeScene(out var controlMesh);
        using var timed = MakeScene(out var timedMesh);
        Queue(control, controlMesh);
        Record(control);
        Assert.Equal(default, control.PassTimingsMs);
        byte[] pixels = GpuReadback.ToRgba(device, texture, width, height);

        Queue(timed, timedMesh);
        timed.EnableTiming = true;
        double recordMs = Record(timed);
        var previous = timed.PassTimingsMs;
        Assert.Equal(control.LastNativePacketDigest, timed.LastNativePacketDigest);
        Assert.Equal(pixels, GpuReadback.ToRgba(device, texture, width, height));
        Assert.Equal(shadows, previous.ShadowDepthMs > 0);
        if (!shadows) Assert.Equal(0, previous.ShadowDepthMs);
        Assert.True(previous.ModelMs > 0);
        Assert.True(previous.TransparentsMs > 0);
        Assert.True(previous.PostMs > 0);
        Assert.Equal((float)timed.LastWaterStats.OceanStallMs, previous.WaterSyncMs);
        Assert.True((double)previous.ShadowDepthMs + previous.ModelMs + previous.TransparentsMs + previous.PostMs <= recordMs);

        RefusedNativeView.Request(timed);
        RefusedNativeView.Refuse(device, timed, RendererKind.Native, width, height);
        Assert.Equal(previous, timed.PassTimingsMs);

        timed.Post.Quality.Shadows.Mode = ShadowMode.Off;
        timed.EnableTiming = false;
        Record(timed);
        Assert.Equal(previous, timed.PassTimingsMs);

        timed.EnableTiming = true;
        Record(timed);
        Assert.Equal(0, timed.PassTimingsMs.ShadowDepthMs);
        Assert.True(timed.PassTimingsMs.ModelMs > 0);

        Scene3D MakeScene(out MeshHandle mesh)
        {
            var scene = new Scene3D(device, target.Outputs,
                new ShadowSettings { Mode = shadows ? ShadowMode.ShadowMap : ShadowMode.Off, ShadowMapResolution = 256 },
                renderer: RendererKind.Native);
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Post.Quality.Shadows.Mode = shadows ? ShadowMode.ShadowMap : ShadowMode.Off;
            scene.Post.LightDirection = new Vector3(-.5f, -.8f, -.3f);
            scene.Camera.Frame(Vector3.Zero, new Vector3(3f));
            mesh = scene.LoadMesh(MeshPrimitives.Box());
            return scene;
        }

        static void Queue(Scene3D scene, MeshHandle mesh)
        {
            scene.Begin();
            scene.Draw(mesh, Matrix4x4.Identity);
            scene.DebugLine(Vector3.Zero, Vector3.One, Color.White);
        }

        double Record(Scene3D scene)
        {
            scene.PrepareFrame(width, height);
            double elapsed;
            using (GpuRecording.Open(device, commands, nameof(NativeTimingMeasuresActiveGroupsAndPublishesOnlySuccessfulTimedViews)))
            {
                long start = Stopwatch.GetTimestamp();
                scene.RenderInternal(commands, width, height, target);
                elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            device.Submit(commands);
            device.WaitForIdle();
            return elapsed;
        }
    }
}
