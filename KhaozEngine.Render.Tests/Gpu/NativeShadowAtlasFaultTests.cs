using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Tests.Gpu.AlphaCutoutShadowGpuTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed partial class NativeShadowAtlasFaultTests(ITestOutputHelper output)
{
    private const byte LoseNextSubmit = 0;
    private const byte FailNextImageCreation = 75;
    private const byte FailNextBufferCreation = 76;
    private const byte FailNextDescriptorAllocation = 106;
    private const byte FailThirdImageCreation = 107;
    private const byte FailSecondBufferCreation = 108;
    private const byte FailNextTwoImageCreations = 120;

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
            // A target from 1 MiB asks for own memory first and for a shared block after a refusal.
            RefuseReplacement(FailNextTwoImageCreations, control);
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
    [InlineData(64, false)]
    [InlineData(64, true)]
    public void FaceGrowthRefusalLogsOnceAfterAnotherPassRefuses(int resolution, bool clockFails)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var budget = new PointShadowSettings
        {
            FaceResolution = resolution, MaxShadowedLights = 2, MaxDynamicLightsPerFrame = 0,
        };
        var settings = new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget };
        var logger = new RecordingLogger();
        var clock = new NativeGradeFaultTests.FailingClock();
        using var logs = new LogManager(new LoggerOptions { Clock = clock, Synchronous = true });
        using var scene = new Scene3D(device, target.Outputs, settings,
            clockFails ? logs.GetLogger<Scene3D>() : logger, renderer: RendererKind.Native);
        PointShadowScene.Setup(scene);
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        var fixture = new PointShadowScene.Frame(scene, scene.LoadMesh(MeshPrimitives.Plane(40f, 40f)),
            scene.LoadMesh(MeshPrimitives.Box()));
        Record();
        Record();
        Assert.Equal(1, scene.PointShadowedLights);
        Assert.NotEqual(0, scene.LastShadowPassDiagnostics.PointFaceDrawCalls);
        Assert.Empty(logger.Errors);

        nint library = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(library, "gpu_fixture_control"));
            scene.Post.Background = BackgroundMode.Sky;
            Record(secondStatic: true, faults: () =>
            {
                control(FailNextBufferCreation);
                control(FailNextDescriptorAllocation);
            });
            Assert.Empty(logger.Errors);

            clock.Fails = clockFails;
            Record(secondStatic: true, switchedOff: true);
            clock.Fails = false;
            CheckPublication();
            Record(secondStatic: true, switchedOff: true);
            CheckPublication();
        }
        finally
        {
            NativeLibrary.Free(library);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);

        void CheckPublication()
        {
            Assert.True(scene.ResolvedPointShadows.Degraded);
            Assert.True(scene.ResolvedPointShadows.Enabled);
            Assert.Equal(0, scene.LastShadowPassDiagnostics.PointFaceDrawCalls);
            Assert.Equal(2, scene.PointLightClusters.SubmittedLightCount);
            Assert.Equal(clockFails ? 0 : 1, logger.Errors.Count);
        }

        void Record(bool secondStatic = false, Action? faults = null, bool switchedOff = false)
        {
            scene.Begin();
            fixture.DrawFloor();
            fixture.DrawWall(secondStatic ? 1f : 0f);
            fixture.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity, LightShadow.Static(101));
            if (secondStatic)
                fixture.AddLight(new Vector3(0, 2, -3), Color.White, 12f, PointShadowScene.Intensity, LightShadow.Static(102));
            scene.PrepareFrame(W, H);
            // The atlas was applied at Begin, so this counts from the next one.
            scene.Post.Quality.Shadows.PointShadows.Enabled = !switchedOff;
            using var commands = device.Factory.CreateCommandList();
            using (GpuRecording.Open(device, commands, nameof(FaceGrowthRefusalLogsOnceAfterAnotherPassRefuses)))
            {
                faults?.Invoke();
                bool recorded = scene.TryRecordNativeFrame(commands, W, H, target, out var failure);
                if (faults is not null)
                {
                    Assert.False(recorded);
                    Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
                    return;
                }
                Assert.True(recorded);
            }
            device.Submit(commands);
            scene.Post.Quality.Shadows.PointShadows.Enabled = true;
        }
    }

    [NativeRendererFaultTheory]
    [InlineData(64)]
    public unsafe void PointAtlasReadbackReportsDeviceLossAndPreservesMetadata(int resolution)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.ValidationState.Armed);
        ulong deviceToken = device.Handle;
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var budget = new PointShadowSettings { FaceResolution = resolution, MaxShadowedLights = 2 };
        var settings = new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget };
        using var scene = new Scene3D(device, target.Outputs, settings, renderer: RendererKind.Native);
        PointShadowScene.Setup(scene);
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        var fixture = new PointShadowScene.Frame(scene, scene.LoadMesh(MeshPrimitives.Plane(40f, 40f)),
            scene.LoadMesh(MeshPrimitives.Box()));
        using var commands = device.Factory.CreateCommandList();
        Record();
        Record();
        device.WaitForIdle();
        float[] atlas = scene.ReadNativePointShadowAtlas(transient: false);
        Assert.NotEmpty(atlas);
        uint bytes = (uint)atlas.Length * sizeof(float);
        ulong rendererToken = scene.NativeRendererTokenForTests;

        nint library = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(library, "gpu_fixture_control"));
            control(LoseNextSubmit);
            var loss = Assert.Throws<NativeRendererException>(() => scene.ReadNativePointShadowAtlas(transient: false));
            Assert.Equal(NativeRendererRefusal.DeviceUnavailable, loss.Reason);
            Assert.Equal((uint)KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE, loss.NativeReasonCode);
            Assert.Equal((int)KHAOZ_ERROR_FAULTED, loss.NativeStatus);
            Assert.Equal(deviceToken, loss.DeviceToken);
            Assert.Equal(rendererToken, loss.RendererToken);

            uint size;
            khaoz_render_refusal refusal;
            Assert.Equal((int)KHAOZ_OK, KhaozNative.khaoz_render_copy_point_shadow_atlas(
                rendererToken, null, 0, &size, 0, &refusal));
            Assert.Equal(bytes, size);
            byte destination;
            Assert.Equal((int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KhaozNative.khaoz_render_copy_point_shadow_atlas(
                rendererToken, &destination, 1, &size, 0, &refusal));
            Assert.Equal(bytes, size);
            Assert.Equal((uint)KHAOZ_RENDER_REASON_RECORDED_DIAGNOSTICS_CAPACITY, refusal.reason);
            Assert.Equal((ulong)bytes, refusal.expected);
            Assert.Equal(1ul, refusal.actual);
            Assert.Equal(deviceToken, refusal.device);
            Assert.Equal(rendererToken, refusal.renderer);
        }
        finally
        {
            NativeLibrary.Free(library);
            device.Dispose();
        }

        void Record()
        {
            scene.Begin();
            fixture.DrawFloor();
            fixture.DrawWall();
            fixture.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity, LightShadow.Static(101));
            scene.PrepareFrame(W, H);
            using (GpuRecording.Open(device, commands, nameof(PointAtlasReadbackReportsDeviceLossAndPreservesMetadata)))
                scene.RenderInternal(commands, W, H, target);
            device.Submit(commands);
        }
    }

    [NativeRendererFaultTheory]
    [InlineData("resize_buffer")]
    [InlineData("first_buffer")]
    [InlineData("first_descriptor")]
    [InlineData("layout_reason")]
    [InlineData("default_pair")]
    [InlineData("transient_faces")]
    [InlineData("base_frame_faces")]
    [InlineData("resize_dynamic")]
    [InlineData("resize_warm")]
    [InlineData("resize_static")]
    [InlineData("skipped_disable")]
    [InlineData("shrink_transient")]
    [InlineData("shrink_base")]
    [InlineData("reshape_transient")]
    [InlineData("skipped_reshape")]
    [InlineData("resize_reserve")]
    [InlineData("transient_mixed")]
    public void RefusedPointShadowBoundariesMatchManaged(string scenario)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var reference = new Queue<(ulong Digest, byte[] Pixels)>();
        bool resize = scenario is "resize_dynamic" or "resize_warm" or "resize_static";
        bool skippedReshape = scenario == "skipped_reshape";
        bool threeRows = resize || skippedReshape || scenario is "skipped_disable" or "reshape_transient" or "transient_mixed";
        bool shrink = scenario is "shrink_transient" or "shrink_base";
        bool comparePixels = threeRows || shrink || scenario == "resize_reserve";
        nint library = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = Marshal.GetDelegateForFunctionPointer<Control>(
                NativeLibrary.GetExport(library, "gpu_fixture_control"));
            Assert.Equal(Run(RendererKind.Managed, control), Run(RendererKind.Native, control));
            Assert.Empty(reference);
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
                MaxShadowedLights = threeRows ? 3 : 2,
                MaxDynamicLightsPerFrame = shrink || scenario == "base_frame_faces" ? 0 : 1,
            };
            var settings = new ShadowSettings { Mode = ShadowMode.Off, PointShadows = budget };
            using var scene = new Scene3D(device, target.Outputs, settings, logger, renderer: renderer, keepNativeUploads: true);
            if (comparePixels && renderer == RendererKind.Managed) scene.EnableManagedFrameDigestCapture();
            int frame = 0;
            PointShadowScene.Setup(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            var floor = scene.LoadMesh(MeshPrimitives.Plane(40f, 40f));
            var box = scene.LoadMesh(MeshPrimitives.Box());
            var fixture = new PointShadowScene.Frame(scene, floor, box);
            bool first = scenario is "first_buffer" or "first_descriptor";
            bool dynamic = scenario == "resize_buffer";

            Assert.False(Capture(moving: skippedReshape).Layout.Enabled);
            byte[]? unshadowed = first || scenario == "default_pair"
                ? GpuReadback.ToRgba(device, texture, W, H) : null;
            if (!first)
            {
                bool warmTwoRows = scenario is "default_pair" or "resize_warm";
                Assert.Equal(warmTwoRows ? 2 : 1, Capture(addDynamic: warmTwoRows, moving: skippedReshape).ShadowedLights);
            }

            if (resize)
            {
                bool twoStatics = scenario == "resize_static";
                Request(128);
                var changed = Capture(!twoStatics, secondStatic: twoStatics, recordFault: FailNextBufferCreation);
                Assert.Equal((2, twoStatics ? 2 : 1, 128),
                    (changed.ShadowedLights, changed.StaticRebuilds, changed.Layout.FaceResolution));
                var steady = Capture(!twoStatics, secondStatic: twoStatics);
                Assert.Equal(2, steady.ShadowedLights);
                Assert.Equal(0, steady.StaticRebuilds);
                Assert.Equal(twoStatics ? 0 : 1, steady.DynamicRenders);
                Request(192);
                var success = Capture(!twoStatics, secondStatic: twoStatics, expectedUploadRows: 2);
                Assert.False(success.Layout.Degraded);
                Assert.Equal(2, success.ShadowedLights);
                return [changed, steady, success];
            }

            if (scenario == "skipped_disable")
            {
                var dirty = Capture(secondStatic: true, wallOffset: 1f, recordFault: FailNextBufferCreation);
                Assert.True(dirty.Layout.Degraded);
                Assert.Equal((1, 0), (dirty.ShadowedLights, dirty.FaceDraws));
                Request(64, enabled: false);
                control(FailNextDescriptorAllocation);
                scene.Begin();
                Assert.False(scene.ResolvedPointShadows.Enabled);
                Assert.True(scene.ResolvedPointShadows.Degraded);
                Request(64);
                var restored = Capture(secondStatic: true, wallOffset: 1f);
                Assert.False(restored.Layout.Degraded);
                Assert.Equal((2, 2), (restored.ShadowedLights, restored.StaticRebuilds));
                var steady = Capture(secondStatic: true, wallOffset: 1f);
                Assert.Equal((2, 0), (steady.ShadowedLights, steady.FaceDraws));
                Assert.False(steady.Layout.Degraded);
                Assert.Equal(2, logger.Errors.Count);
                return [dirty, restored, steady];
            }

            if (shrink)
            {
                bool transient = scenario == "shrink_transient";
                if (transient)
                {
                    Capture(moving: true, secondStatic: true);
                    var live = Capture(moving: true);
                    Assert.Equal(2, live.Layout.TransientAtlasRows);
                }
                var smaller = budget.Clone();
                smaller.MaxShadowedLights = 1;
                scene.RequestPointShadowSettings(smaller);
                control(transient ? FailThirdImageCreation : FailNextImageCreation);
                var reduced = Capture(moving: transient);
                Assert.True(reduced.Layout.Degraded);
                Assert.Equal((transient ? 1 : 0, 0),
                    (reduced.Layout.MaxShadowedLights, reduced.Layout.TransientAtlasRows));
                Assert.Equal(reduced.Layout.BaseAtlasBytes, reduced.Layout.TotalAtlasBytes);
                Assert.Equal(transient ? 1 : 0, reduced.ShadowedLights);
                if (transient)
                    Assert.Equal(1, scene.LastShadowPassDiagnostics.PointRigidFallbackRowsRendered);
                var repeat = Capture(moving: transient);
                Assert.Equal(reduced.Layout, repeat.Layout);
                Assert.Equal(reduced.ShadowedLights, repeat.ShadowedLights);
                Assert.Single(logger.Errors);
                if (transient)
                {
                    Capture();
                    Assert.False(Capture(moving: true).Layout.Degraded);
                }
                else
                    Request(128);
                var restored = Capture(moving: transient);
                Assert.False(restored.Layout.Degraded);
                Assert.Equal(transient ? 1 : 0, restored.Layout.TransientAtlasRows);
                Assert.Equal(1, restored.ShadowedLights);
                return [reduced, repeat, restored];
            }

            if (scenario == "reshape_transient" || skippedReshape)
            {
                Capture(moving: true);
                var live = Capture(moving: true);
                Assert.Equal(1, live.Layout.TransientAtlasRows);
                var changed = budget.Clone();
                changed.FaceResolution = 128;
                if (skippedReshape) changed.MaxStaticRebuildsPerFrame = 0;
                scene.RequestPointShadowSettings(changed);
                control(FailThirdImageCreation);
                if (skippedReshape)
                {
                    scene.Begin();
                    var skipped = scene.ResolvedPointShadows;
                    Assert.Equal((64, 3, 1, true), (skipped.FaceResolution, skipped.MaxShadowedLights,
                        skipped.TransientAtlasRows, skipped.Degraded));
                    Assert.Single(logger.Errors);
                }
                var retained = Capture(moving: true);
                Assert.Equal((64, 3, 1, true), (retained.Layout.FaceResolution, retained.Layout.MaxShadowedLights,
                    retained.Layout.TransientAtlasRows, retained.Layout.Degraded));
                Assert.Equal(live.Layout.TotalAtlasBytes, retained.Layout.TotalAtlasBytes);
                Assert.Equal((1, 6), (retained.ShadowedLights, retained.FaceDraws));
                var repeat = Capture(moving: true, atBegin: retained.Layout);
                Assert.Equal(retained, repeat);
                Assert.Equal((1, 6), (repeat.ShadowedLights, repeat.FaceDraws));
                Assert.Single(logger.Errors);
                Capture();
                var reshaped = Capture();
                Assert.False(reshaped.Layout.Degraded);
                Assert.Equal((128, 3, 0), (reshaped.Layout.FaceResolution, reshaped.Layout.MaxShadowedLights,
                    reshaped.Layout.TransientAtlasRows));
                return [retained, reshaped];
            }

            if (scenario == "transient_mixed")
            {
                Capture(moving: true);
                var mixed = Capture(addDynamic: true, moving: true, recordFault: FailNextBufferCreation);
                Assert.Equal((2, 1, 1), (mixed.ShadowedLights, mixed.DynamicRenders, mixed.Layout.TransientAtlasRows));
                Assert.Equal(1, scene.LastShadowPassDiagnostics.PointRigidTransitionRowsRendered);
                Assert.Equal(1, scene.LastShadowPassDiagnostics.PointTransientRowsRendered);
                var steady = Capture(addDynamic: true, moving: true);
                Assert.Equal(2, steady.ShadowedLights);
                return [mixed, steady];
            }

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
                Assert.Single(logger.Errors);

                Request(64);
                Assert.True(Capture(moving: true).Layout.Enabled);
                control(FailNextDescriptorAllocation);
                var transientRefused = Capture(moving: true);
                Assert.True(transientRefused.Layout.Degraded);
                Assert.Equal(0, transientRefused.Layout.TransientAtlasRows);

                Request(64, enabled: false);
                var released = Capture();
                Assert.Equal(default, released.Layout);
                Assert.Equal(0, released.ShadowedLights);
                Assert.Equal(2, logger.Errors.Count);
                return [disabled, transientRefused, released];
            }

            if (scenario == "transient_faces")
            {
                Assert.Equal(0, Capture(moving: true).Layout.TransientAtlasRows);
                control(FailNextBufferCreation);
                var fallback = Capture(moving: true);
                Assert.Equal((64, 2, 0, true, 1), (fallback.Layout.FaceResolution,
                    fallback.Layout.MaxShadowedLights, fallback.Layout.TransientAtlasRows,
                    fallback.Layout.Degraded, fallback.ShadowedLights));
                Assert.True(fallback.FaceDraws > 0);
                Assert.Equal(fallback, Capture(moving: true));
                Assert.Single(logger.Errors);
                Capture();
                Assert.False(Capture().Layout.Degraded);
                Capture(moving: true);
                var recoveredTransient = Capture(moving: true);
                Assert.False(recoveredTransient.Layout.Degraded);
                Assert.Equal(1, recoveredTransient.Layout.TransientAtlasRows);
                return [fallback, recoveredTransient];
            }

            if (scenario == "base_frame_faces")
            {
                Request(128);
                Assert.Equal(128, Capture().Layout.FaceResolution);
                float[] priorAtlas = BaseAtlas();
                Assert.NotEmpty(priorAtlas);
                var cached = Capture(secondStatic: true, wallOffset: 1f, recordFault: FailNextBufferCreation);
                Assert.True(cached.Layout.Degraded);
                Assert.Equal((128, 2, 1, 0),
                    (cached.Layout.FaceResolution, cached.Layout.MaxShadowedLights, cached.ShadowedLights,
                        cached.FaceDraws));
                Assert.Equal(cached, Capture(secondStatic: true, wallOffset: 1f, atBegin: cached.Layout));
                Assert.Equal(priorAtlas, BaseAtlas());
                Assert.Single(logger.Errors);

                Assert.False(Capture().Layout.Degraded);
                var recoveredBase = Capture(secondStatic: true, wallOffset: 1f);
                Assert.Equal(2, recoveredBase.ShadowedLights);
                Assert.False(recoveredBase.Layout.Degraded);
                return [cached, recoveredBase];
            }

            if (!first)
                Request(128);
            control(scenario switch
            {
                "layout_reason" => FailNextImageCreation,
                "resize_reserve" => FailSecondBufferCreation,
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

            float[] BaseAtlas() => renderer == RendererKind.Native
                ? scene.ReadNativePointShadowAtlas(transient: false)
                : scene.DebugReadPointShadowAtlas(out _, out _, transient: false);

            PointFrame Capture(bool addDynamic = false, bool moving = false, bool secondStatic = false,
                float wallOffset = 0f, byte recordFault = 0, PointShadowResolution? atBegin = null,
                int expectedUploadRows = 0)
            {
                scene.Begin();
                if (atBegin is { } expectedLayout) Assert.Equal(expectedLayout, scene.ResolvedPointShadows);
                fixture.DrawFloor();
                fixture.DrawWall(wallOffset);
                if (moving)
                    scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(1f, .5f, 0))
                        { ShadowMobility = ShadowCasterMobility.Dynamic });
                fixture.AddLight(new Vector3(0, 2, 0), Color.White, 12f, PointShadowScene.Intensity,
                    LightShadow.Static(101));
                if (addDynamic)
                    fixture.AddLight(new Vector3(0, 2, 3), Color.White, 12f, PointShadowScene.Intensity,
                        LightShadow.Dynamic);
                if (secondStatic)
                    fixture.AddLight(new Vector3(0, 2, -3), Color.White, 12f, PointShadowScene.Intensity,
                        LightShadow.Static(102));
                scene.PrepareFrame(W, H);
                if (recordFault != 0) control(recordFault);
                using var commands = device.Factory.CreateCommandList();
                var trace = expectedUploadRows > 0 && renderer == RendererKind.Managed
                    ? new RecordingGpuCommandList(commands) : null;
                using (GpuRecording.Open(device, commands, nameof(RefusedPointShadowBoundariesMatchManaged)))
                    scene.RenderInternal(trace ?? commands, W, H, target);
                device.Submit(commands);
                Assert.Equal(renderer, scene.LastFrameRenderer);
                if (trace is not null)
                {
                    var upload = Assert.Single(trace.Uploads, u => ReferenceEquals(u.Buffer, scene.ManagedPointFaceUploadBuffer));
                    Assert.True(upload.IsWholeBuffer);
                    Assert.Equal((uint)(expectedUploadRows * 6 * 256), upload.Bytes);
                }
                else if (expectedUploadRows > 0)
                    Assert.Equal(expectedUploadRows * 6 * 256, scene.CopyNativeRecordedDiagnostics(
                        (uint)KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES, []));
                if (comparePixels)
                {
                    byte[] pixels = GpuReadback.ToRgba(device, texture, W, H);
                    if (renderer == RendererKind.Managed)
                        reference.Enqueue((Assert.IsType<ulong>(scene.LastManagedPacketDigest), pixels));
                    else
                    {
                        var (digest, expected) = reference.Dequeue();
                        PairedPixelComparison.AssertWithinBar(digest, Assert.IsType<ulong>(scene.LastNativePacketDigest),
                            expected, pixels, W, H, $"point_fault_{scenario}_{frame}", GoldenCompare.GoldenBackendToken(device.Backend),
                            GoldenCompare.EvidenceDir(), output);
                    }
                    frame++;
                }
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
