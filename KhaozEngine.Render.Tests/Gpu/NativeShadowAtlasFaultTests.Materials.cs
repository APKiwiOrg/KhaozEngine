using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Tests.Gpu.AlphaCutoutShadowGpuTests;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class NativeShadowAtlasFaultTests
{
    const byte FailFourthDescriptorAllocation = 109;

    [NativeRendererFaultTheory]
    [InlineData(4)]
    public unsafe void RefusedMaterialSamplerKeepsBothReceiverSetsUntilRequestChanges(int requested)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.Capabilities.SamplerAnisotropy);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        delegate* unmanaged[Cdecl]<uint, void> watch = null;
        try
        {
            watch = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_watch_material_samplers");
            var take = (delegate* unmanaged[Cdecl]<float*, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_take_material_samplers");
            watch(1);
            var logger = new RecordingLogger();
            using var scene = new Scene3D(device, target.Outputs, shadowReconfigureLogger: logger, renderer: RendererKind.Native);
            scene.Post.UseSmoothPreset();
            scene.Post.RenderScale = RenderScale.MatchViewport;
            scene.Camera.Frame(Vector3.Zero, new Vector3(3, 2, 2));
            var maps = new Scene3D.SurfaceMaps(default, normal: scene.LoadTexture([160, 120, 245, 255], 1, 1));
            var first = scene.LoadMesh(MeshPrimitives.Box(), maps);
            var second = scene.LoadMesh(MeshPrimitives.Box(), maps);
            byte[] before = Capture(16);
            var old = scene.MeshMaterialSetForTests(first);
            Assert.Equal(16, scene.EffectiveMaterialAnisotropy);
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.Quality.MaterialAnisotropy = requested;
            // Two managed candidate sets precede the two native sets in the same transaction.
            control(FailFourthDescriptorAllocation);
            Assert.Equal(before, Capture(16));
            var failure = Assert.IsType<NativeRendererException>(scene.MaterialAnisotropyFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure, failure.Reason);
            Assert.Equal(NativeRendererAssetKind.SamplingRetirement, failure.AssetKind);
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE, failure.AssetGpuReason);
            Assert.Equal(16, scene.EffectiveMaterialAnisotropy);
            Assert.Same(old, scene.MeshMaterialSetForTests(first));
            Assert.Single(logger.Errors);
            Assert.Equal(before, Capture(16));
            Assert.Same(failure, scene.MaterialAnisotropyFailure);
            Assert.Same(old, scene.MeshMaterialSetForTests(first));
            Assert.Single(logger.Errors);
            scene.Post.Quality.MaterialAnisotropy = 16;
            Assert.Equal(before, Capture(16));
            Assert.Null(scene.MaterialAnisotropyFailure);
            scene.Post.Quality.MaterialAnisotropy = requested;
            Capture(requested);
            Assert.Equal(requested, scene.EffectiveMaterialAnisotropy);
            Assert.NotSame(old, scene.MeshMaterialSetForTests(first));
            Assert.Null(scene.MaterialAnisotropyFailure);
            Assert.Single(logger.Errors);

            byte[] Capture(int expected)
            {
                scene.Begin();
                scene.Draw(first, Matrix4x4.CreateTranslation(-.6f, 0, 0), Color.White);
                scene.Draw(second, Matrix4x4.CreateTranslation(.6f, 0, 0), Color.White);
                scene.PrepareFrame(W, H);
                using var commands = device.Factory.CreateCommandList();
                using (GpuRecording.Open(device, commands, nameof(RefusedMaterialSamplerKeepsBothReceiverSetsUntilRequestChanges)))
                    scene.RenderInternal(commands, W, H, target);
                float* observed = stackalloc float[2];
                take(observed);
                Assert.Equal(new Vector2(expected), new Vector2(observed[0], observed[1]));
                device.Submit(commands);
                return GpuReadback.ToRgba(device, texture, W, H);
            }
        }
        finally
        {
            if (watch != null) watch(0);
            NativeLibrary.Free(fixture);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);
    }

    [NativeRendererFaultTheory]
    [InlineData(false)]
    [InlineData(true)]
    public unsafe void DisablingShadowsReleasesMaskedAlbedoAfterCompletion(bool discardRecord)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        using var texture = device.Factory.CreateTexture(NativeShadowAssetAbiTests.TargetDescription);
        using var target = device.Factory.CreateFramebuffer(null, texture);
        var settings = new ShadowSettings { Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256 };
        using var scene = new Scene3D(device, target.Outputs, settings, renderer: RendererKind.Native);
        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.LightDirection = Light;
        FrameProbeCamera(scene.Camera);
        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var live = (delegate* unmanaged[Cdecl]<uint, uint>)NativeLibrary.GetExport(fixture, "gpu_fixture_watch_image_uploads");
            live(1);
            var albedo = scene.LoadTexture(CenterBandAlbedo(), TexN, TexN);
            Assert.Equal(2u, live(0));
            var mesh = scene.LoadMesh(MeshPrimitives.Box(), new Scene3D.SurfaceMaps(albedo, alphaCutoff: .5f));
            scene.Begin();
            scene.Draw(mesh, BoxXform);
            scene.PrepareFrame(W, H);
            using (var commands = device.Factory.CreateCommandList())
            {
                using (GpuRecording.Open(device, commands, nameof(DisablingShadowsReleasesMaskedAlbedoAfterCompletion)))
                {
                    if (discardRecord)
                    {
                        khaoz_render_record_results result;
                        khaoz_render_refusal refusal;
                        int status = KhaozNative.khaoz_render_record(scene.NativeRendererTokenForTests,
                            ((INativeGpuToken)commands).NativeToken, 0, &result, &refusal);
                        (commands as IGpuCommandListNativeRecording)?.AfterNativeRecording();
                        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_FAULTED, status);
                        Assert.Equal((uint)khaoz_render_reason.KHAOZ_RENDER_REASON_RECORD_GPU_FAILURE, refusal.reason);
                    }
                    else
                    {
                        scene.RenderInternal(commands, W, H, target);
                        Assert.True(scene.LastShadowPassDiagnostics.RigidDrawCalls > 0);
                    }
                }
                if (!discardRecord) device.Submit(commands);
            }

            settings.Mode = ShadowMode.Off;
            scene.UnloadMesh(mesh);
            scene.UnloadTexture(albedo);
            scene.Begin();
            device.WaitForIdle();
            scene.Begin();
            Assert.Equal(0, scene.RetiredResourceCount);
            Assert.Equal(0u, live(0));
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }
        NativeShadowAssetAbiTests.CheckValidation(device);
    }
}
