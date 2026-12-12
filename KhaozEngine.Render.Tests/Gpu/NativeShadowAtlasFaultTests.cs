using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.AlphaCutoutShadowGpuTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeShadowAtlasFaultTests
{
    private const byte FailNextImageCreation = 75;
    private const byte FailNextBufferCreation = 76;
    private const byte FailNextDescriptorAllocation = 106;

    [NativeRendererFaultTheory]
    [InlineData(512, 2)]
    public void FailedAtlasReplacementKeepsTheLiveProfileAndReceiverImage(int resolution, int cascades)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var settings = new ShadowSettings { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256 };
        using var scene = new Scene3D(device, target.Outputs, settings, renderer: RendererKind.Native);
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.LightDirection = Light;
        FrameProbeCamera(scene.Camera);
        var floor = scene.LoadMesh(MeshPrimitives.Tile(60f, 0.1f));
        var box = scene.LoadMesh(MeshPrimitives.Box(1f));

        var oldLayout = (settings.ShadowMapResolution, settings.ShadowCascadeCount);
        byte[] expected = Capture();
        Assert.True(scene.LastShadowPassDiagnostics.Rendered);

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(fixture, "gpu_fixture_control"));
            RefuseReplacement(FailNextImageCreation, control);
            RefuseReplacement(FailNextDescriptorAllocation, control);

            scene.RequestShadowMapLayout(resolution, cascades);
            Capture();
            Assert.Equal((resolution, cascades), (settings.ShadowMapResolution, settings.ShadowCascadeCount));
            Assert.Equal(cascades, scene.LastShadowPassDiagnostics.CascadeCount);
            Assert.True(scene.LastShadowPassDiagnostics.Rendered);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);

        void RefuseReplacement(byte failure, Control control)
        {
            scene.RequestShadowMapLayout(resolution, cascades);
            control(failure);
            RequireOldAtlas();
            RequireOldAtlas();
        }

        void RequireOldAtlas()
        {
            byte[] actual = Capture();
            Assert.Equal(oldLayout, (settings.ShadowMapResolution, settings.ShadowCascadeCount));
            Assert.True(scene.LastShadowPassDiagnostics.Skipped);
            Assert.Equal(expected, actual);
        }

        byte[] Capture()
        {
            scene.Begin();
            scene.Draw(floor, Matrix4x4.Identity);
            scene.Draw(box, BoxXform);
            scene.PrepareFrame(W, H);
            using var commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(NativeShadowAtlasFaultTests)))
                scene.RenderInternal(commands, W, H, target);
            device.Submit(commands);
            return GpuReadback.ToRgba(device, texture, W, H);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(96)]
    public void FailedPointAtlasReplacementKeepsTheLiveRowsAndPixels(int resolution)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var budget = new PointShadowSettings { FaceResolution = 64, MaxShadowedLights = 2 };
        var settings = new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget };
        using var scene = new Scene3D(device, target.Outputs, settings, renderer: RendererKind.Native);
        PointShadowScene.Setup(scene);
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        var floor = scene.LoadMesh(MeshPrimitives.Plane(40f, 40f));
        var box = scene.LoadMesh(MeshPrimitives.Box());
        var fixture = new PointShadowScene.Frame(scene, floor, box);
        Capture();
        Assert.False(scene.ResolvedPointShadows.Enabled);
        byte[] expected = Capture();
        Assert.Equal(1, scene.PointShadowedLights);
        var live = scene.ResolvedPointShadows;
        float[] atlas = scene.ReadNativePointShadowAtlas(transient: false);
        Assert.NotEmpty(atlas);

        nint library = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(library, "gpu_fixture_control"));
            RefuseReplacement(resolution, FailNextImageCreation, control);
            RefuseReplacement(resolution + 32, FailNextDescriptorAllocation, control);

            Request(resolution);
            Capture();
            Assert.Equal(resolution, scene.ResolvedPointShadows.FaceResolution);
            Assert.False(scene.ResolvedPointShadows.Degraded);
            Assert.Equal(1, scene.LastShadowPassDiagnostics.PointStaticRebuilds);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);

        void Request(int face)
        {
            var changed = budget.Clone();
            changed.FaceResolution = face;
            scene.RequestPointShadowSettings(changed);
        }

        void RefuseReplacement(int face, byte failure, Control control)
        {
            Request(face);
            control(failure);
            CheckRetained();
            CheckRetained();
        }

        void CheckRetained()
        {
            Assert.Equal(expected, Capture());
            var current = scene.ResolvedPointShadows;
            Assert.True(current.Degraded);
            Assert.Equal((live.FaceResolution, live.MaxShadowedLights),
                (current.FaceResolution, current.MaxShadowedLights));
            Assert.Equal(0, scene.LastShadowPassDiagnostics.PointFaceDrawCalls);
            Assert.Equal(atlas, scene.ReadNativePointShadowAtlas(transient: false));
        }

        byte[] Capture()
        {
            scene.Begin();
            fixture.DrawFloor();
            fixture.DrawWall();
            fixture.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity, LightShadow.Static(101));
            scene.PrepareFrame(W, H);
            using var commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(FailedPointAtlasReplacementKeepsTheLiveRowsAndPixels)))
                scene.RenderInternal(commands, W, H, target);
            device.Submit(commands);
            return GpuReadback.ToRgba(device, texture, W, H);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("resize_buffer")]
    [InlineData("first_buffer")]
    [InlineData("first_descriptor")]
    [InlineData("layout_reason")]
    [InlineData("default_pair")]
    public void RefusedPointShadowBoundariesMatchManaged(string scenario)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        nint library = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(library, "gpu_fixture_control"));
            Assert.Equal(Run(RendererKind.Managed, control), Run(RendererKind.Native, control));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);

        PointFrame[] Run(RendererKind renderer, Control control)
        {
            var logger = new RecordingLogger();
            var budget = new PointShadowSettings
            {
                FaceResolution = 64,
                MaxShadowedLights = 2,
                MaxDynamicLightsPerFrame = 1,
            };
            var settings = new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget };
            using var scene = new Scene3D(device, target.Outputs, settings, logger, renderer: renderer);
            PointShadowScene.Setup(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var floor = scene.LoadMesh(MeshPrimitives.Plane(40f, 40f));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            var fixture = new PointShadowScene.Frame(scene, floor, box);
            bool first = scenario is "first_buffer" or "first_descriptor";
            bool dynamic = scenario == "resize_buffer";

            Assert.False(Capture().Layout.Enabled);
            byte[]? unshadowed = first || scenario == "default_pair"
                ? GpuReadback.ToRgba(device, texture, W, H) : null;
            if (!first)
                Assert.Equal(1, Capture().ShadowedLights);

            if (scenario == "default_pair")
            {
                Request(128, enabled: false);
                control(FailNextDescriptorAllocation);
                var disabled = Capture();
                Assert.Equal((false, 64, 2, true, 0),
                    (disabled.Layout.Enabled, disabled.Layout.FaceResolution, disabled.Layout.MaxShadowedLights,
                        disabled.Layout.Degraded, disabled.ShadowedLights));
                Assert.Equal(disabled, Capture());
                Assert.Equal(unshadowed, GpuReadback.ToRgba(device, texture, W, H));
                return [disabled];
            }

            if (!first)
                Request(128);
            control(scenario switch
            {
                "layout_reason" => FailNextImageCreation,
                "first_descriptor" => FailNextDescriptorAllocation,
                _ => FailNextBufferCreation,
            });
            var refused = Capture(dynamic);
            Assert.True(refused.Layout.Degraded);
            Assert.Equal((!first, first ? 0 : 64, first ? 0 : 2),
                (refused.Layout.Enabled, refused.Layout.FaceResolution, refused.Layout.MaxShadowedLights));
            Assert.Equal(first ? 0 : dynamic ? 2 : 1, refused.ShadowedLights);
            Assert.Equal(dynamic ? 1 : 0, refused.DynamicRenders);
            Assert.Equal(refused, Capture(dynamic));
            if (unshadowed is not null)
                Assert.Equal(unshadowed, GpuReadback.ToRgba(device, texture, W, H));
            Assert.Single(logger.Errors);

            Request(192);
            var recovered = Capture();
            Assert.True(recovered.Layout.Enabled);
            Assert.False(recovered.Layout.Degraded);
            Assert.Equal(192, recovered.Layout.FaceResolution);
            return [refused, recovered];

            void Request(int face, bool enabled = true)
            {
                var changed = budget.Clone();
                changed.FaceResolution = face;
                changed.Enabled = enabled;
                scene.RequestPointShadowSettings(changed);
            }

            PointFrame Capture(bool addDynamic = false)
            {
                scene.Begin();
                fixture.DrawFloor();
                fixture.DrawWall();
                fixture.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity,
                    LightShadow.Static(101));
                if (addDynamic)
                    fixture.AddLight(new Vector3(0, 2, 3), Color.White, 12f, PointShadowScene.Intensity,
                        LightShadow.Dynamic);
                scene.PrepareFrame(W, H);
                using var commands = device.Factory.CreateCommandList();
                using (GpuRecording.Open(device, commands, nameof(RefusedPointShadowBoundariesMatchManaged)))
                    scene.RenderInternal(commands, W, H, target);
                device.Submit(commands);
                Assert.Equal(renderer, scene.LastFrameRenderer);
                var diagnostics = scene.LastShadowPassDiagnostics;
                return new(scene.ResolvedPointShadows, scene.PointShadowedLights, diagnostics.PointDynamicRenders,
                    diagnostics.PointStaticRebuilds, diagnostics.PointFaceDrawCalls);
            }
        }
    }

    private readonly record struct PointFrame(PointShadowResolution Layout, int ShadowedLights, int DynamicRenders,
        int StaticRebuilds, int FaceDraws);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Control(byte command);
}
