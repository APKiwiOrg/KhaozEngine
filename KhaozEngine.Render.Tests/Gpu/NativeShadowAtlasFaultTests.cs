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
    private const byte FailNextDescriptorAllocation = 106;

    [NativeShadowFaultTheory]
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

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Control(byte command);
}

internal sealed class NativeShadowFaultTheoryAttribute : TheoryAttribute
{
    public NativeShadowFaultTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("KE_NATIVE_SHADOW_FAULT_TESTS") != "1")
            Skip = "Set KE_NATIVE_SHADOW_FAULT_TESTS=1 with the Vulkan fault fixture loader.";
    }
}
