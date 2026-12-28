using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeDeviceLossFaultTests
{
    private const byte LoseNextSubmit = 0;
    private const byte LoseNextCommandPool = 116;
    private const int Small = 64, Extent = 96;

    [NativeRendererFaultTheory]
    [InlineData("before the frame")]
    [InlineData("before preparation")]
    [InlineData("before recording")]
    [InlineData("during recording")]
    [InlineData("before a later view")]
    [InlineData("released instead")]
    [InlineData("released after the loss")]
    public unsafe void ALostDeviceSkipsTheNativeFrame(string moment)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Extent, Extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var otherTexture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            Extent, Extent, GpuPixelFormat.B8G8R8A8UNorm, GpuTextureUsage.RenderTarget));
        using var otherTarget = device.Factory.CreateFramebuffer(null, otherTexture);
        var log = new InMemorySink();
        using var logs = new LogManager(new LoggerOptions { Synchronous = true, Sinks = { log } });
        using var logScope = Log.Use(logs);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.AmbientOcclusion.Enabled = true;
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        scene.Post.Quality.Shadows.PointShadows.Enabled = true;
        scene.EnableTiming = true;
        scene.Camera.Frame(Vector3.Zero, new Vector3(6f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var spare = scene.LoadMesh(MeshPrimitives.Box(.5f));
        var texel = scene.LoadTexture([255, 255, 255, 255], 1, 1);
        var tube = SkinnedMeshBuilder.BuildTube(.25f, 1.4f, 8, 4, 2, Axis.Y);
        var skin = scene.LoadSkinnedMesh(tube);
        var plants = scene.CreateFoliageBatch([new(box, Matrix4x4.CreateTranslation(1.5f, 0f, 0f), 0f)]);

        // A host fence is made before the loss, and a released device could not dispose it.
        using var host = moment.StartsWith("released", StringComparison.Ordinal) ? null : new GpuFrameSubmission(device);
        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
        try
        {
            for (int frame = 0; frame < 2; frame++)
            {
                Prepare(Small);
                Record(Small);
            }
            Assert.True(scene.LastFrameStats.DrawCalls > 0);
            Assert.Equal(1, scene.DrawnInstances);
            Assert.Equal(1, scene.DrawnSkinnedInstances);
            Assert.Equal(1, scene.LastFoliageStats.CandidateInstances);
            Assert.Equal(1, scene.PointShadowedLights);
            Assert.Equal(1, scene.PointLightClusters.SubmittedLightCount);
            Assert.True(scene.LastShadowPassDiagnostics.Active);
            Assert.Equal(AmbientOcclusionStatus.Active, scene.EffectiveAmbientOcclusion);

            switch (moment)
            {
                case "released instead":
                    device.Dispose();
                    Assert.Equal(NativeRendererRefusal.DeviceTokenStale, Refused(scene.Begin));
                    return;
                case "released after the loss":
                    Lose();
                    Prepare(Extent);
                    Record(Extent);
                    device.Dispose();
                    Assert.Equal(NativeRendererRefusal.DeviceTokenStale, Refused(scene.PrepareFrame));
                    Assert.Equal(NativeRendererRefusal.DeviceTokenStale, Refused(() => scene.PrepareFrame(Extent, Extent)));
                    Assert.Equal(NativeRendererRefusal.DeviceTokenStale,
                        Refused(() => scene.RenderInternal(commands, Extent, Extent, target)));
                    Assert.Equal(NativeRendererRefusal.DeviceTokenStale, Refused(scene.Begin));
                    return;
                case "before the frame":
                    Lose();
                    Prepare(Extent);
                    Record(Extent);
                    break;
                case "before preparation":
                    scene.Begin();
                    Lose();
                    Queue();
                    scene.PrepareFrame(Extent, Extent);
                    Record(Extent);
                    break;
                case "before recording":
                    Prepare(Extent);
                    Lose();
                    Record(Extent);
                    break;
                case "during recording":
                    // Another size makes recording create its targets, which is where this fixture loses the device.
                    Prepare(Extent);
                    using (GpuRecording.Open(device, commands, nameof(ALostDeviceSkipsTheNativeFrame)))
                    {
                        control(LoseNextCommandPool);
                        Assert.False(device.Diagnostics.IsDeviceLost);
                        scene.RenderInternal(commands, Extent, Extent, target);
                        Assert.True(device.Diagnostics.IsDeviceLost);
                    }
                    device.Submit(commands);
                    break;
                default:
                    Prepare(Small);
                    Record(Small);
                    Lose();
                    scene.PrepareFrame(Extent, Extent);
                    Record(Extent);
                    break;
            }
            AssertNothingDrawn();

            int errors = Errors();
            byte[] captured = scene.LastNativeFramePacket.ToArray();
            for (int frame = 0; frame < 4; frame++)
            {
                // Each way to begin a frame meets an unload of its own.
                if (frame == 0) scene.UnloadMesh(spare);
                if (frame == 1) scene.UnloadTexture(texel);
                scene.RequestShadowMapLayout(frame % 2 == 0 ? 1024 : 2048, 2);
                scene.Post.Quality.MaterialAnisotropy = frame % 2 == 0 ? 8 : 4;
                if (frame % 2 == 0)
                {
                    Prepare(Extent);
                    Record(Extent);
                }
                else
                {
                    host!.Begin();
                    scene.BeginFrame(host);
                    Queue();
                    scene.PrepareFrame(Extent, Extent);
                    using (GpuRecording.Open(device, commands, nameof(ALostDeviceSkipsTheNativeFrame)))
                        scene.RenderInternal(commands, Extent, Extent, target);
                    host.Submit(commands);
                }
                AssertNothingDrawn();
            }
            Assert.Equal(0, scene.RetiredResourceCount);
            Assert.Equal(captured, scene.LastNativeFramePacket.ToArray());
            Assert.Equal(errors, Errors());

            Assert.Equal(NativeRendererRefusal.DeviceUnavailable, Refused(() => scene.LoadMesh(MeshPrimitives.Box())));

            Prepare(Extent);
            Assert.Equal(NativeRendererRefusal.FrameNotPrepared, Refused(() => Record(Small)));
            Assert.Equal(NativeRendererRefusal.HostTargetMismatch, Refused(() => Record(Extent, otherTarget)));
            Exception? offThread = null;
            var worker = new Thread(() => offThread = Xunit.Record.Exception(() => scene.PrepareFrame(Extent, Extent)));
            worker.Start();
            worker.Join();
            Assert.Equal(NativeRendererRefusal.WrongThread, Assert.IsType<NativeRendererException>(offThread).Reason);
            scene.Begin();
            Queue();
            scene.DrawWater(new WaterPlane(0f, -.1f, 4f, 3f));
            using (GpuRecording.Open(device, commands, nameof(ALostDeviceSkipsTheNativeFrame)))
                Assert.Throws<GpuNestedRecordingException>(() => scene.PrepareFrame(Extent, Extent));
            scene.PrepareFrame(Extent, Extent);
            Record(Extent);
            Assert.Equal(NativeRendererRefusal.LaterWaterView, Refused(() => Record(Extent)));
            scene.Dispose();
            Assert.Throws<ObjectDisposedException>(scene.Begin);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }

        void Queue()
        {
            scene.Draw(box, Matrix4x4.Identity);
            scene.AddLight(new Vector3(0f, 3f, 0f), Color.White, 8f, 1f, LightShadow.Dynamic);
            scene.DrawSkinned(skin, tube.RestPose, Matrix4x4.Identity, Color.White);
            scene.DrawFoliage(plants, Vector3.Zero, new FoliageRenderSettings { DrawRadius = 20f });
        }

        void Prepare(int extent)
        {
            scene.Begin();
            Queue();
            scene.PrepareFrame(extent, extent);
        }

        void Record(int extent, IGpuFramebuffer? host = null)
        {
            using (GpuRecording.Open(device, commands, nameof(ALostDeviceSkipsTheNativeFrame)))
                scene.RenderInternal(commands, extent, extent, host ?? target);
            device.Submit(commands);
        }

        void Lose()
        {
            using (GpuRecording.Open(device, commands, nameof(ALostDeviceSkipsTheNativeFrame))) { }
            control(LoseNextSubmit);
            device.Submit(commands);
            Assert.True(device.Diagnostics.IsDeviceLost);
        }

        void AssertNothingDrawn()
        {
            Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
            Assert.Equal(default, scene.LastFrameStats);
            Assert.Equal((0, 0, 0), (scene.DrawnInstances, scene.CulledInstances, scene.ShadowOnlyInstances));
            Assert.Equal(default, scene.PassTimingsMs);
            Assert.Equal((0, 0), (scene.DrawnSkinnedInstances, scene.CulledSkinnedInstances));
            Assert.Equal(default, scene.LastFoliageStats);
            Assert.False(scene.LastShadowPassDiagnostics.Active);
            Assert.Equal(0, scene.ShadowCasterCandidateCount);
            Assert.Equal(0, scene.PointShadowedLights);
            Assert.Equal(default, scene.PointLightClusters);
            Assert.Equal(AmbientOcclusionStatus.Disabled, scene.EffectiveAmbientOcclusion);
            Assert.Equal(0, scene.AmbientOcclusionTextureBytes);
        }

        int Errors() => log.Entries.Count(entry => entry.Level >= LogLevel.Error);

        static NativeRendererRefusal Refused(Action call) => Assert.Throws<NativeRendererException>(call).Reason;
    }
}
