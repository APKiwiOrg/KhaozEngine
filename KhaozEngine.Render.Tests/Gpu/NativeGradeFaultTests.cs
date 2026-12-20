using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeGradeFaultTests
{
    private const byte FailNextDescriptorAllocation = 106;

    [NativeRendererFaultTheory]
    [InlineData(64)]
    public unsafe void GradeSetRefusalKeepsPlainToneUntilTheLookChanges(int extent)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.ValidationState.Armed);
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D((uint)extent,
            (uint)extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.25f, .25f, .25f, 1);
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        var ungraded = Capture();

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.9f, .1f, .1f));
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            control(FailNextDescriptorAllocation);
            Assert.Equal(ungraded, Record());

            var first = Assert.IsType<NativeRendererException>(scene.ColorGradeFailure);
            Assert.Equal(NativeRendererRefusal.AssetGpuFailure, first.Reason);
            Assert.Equal(NativeRendererAssetKind.GradeLook, first.AssetKind);
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR_ALLOCATE, first.AssetGpuReason);
            Assert.False(scene.ReadNativeGradeAtlas([]));
            Assert.Equal(ungraded, Capture());
            Assert.Same(first, scene.ColorGradeFailure);

            scene.Post.Hdr.Enabled = false;
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            scene.Post.Hdr.Enabled = true;
            Assert.Equal(ungraded, Capture());
            Assert.Same(first, scene.ColorGradeFailure);

            scene.Post.ColorGrade.Look = SolidLook(new Vector3(.1f, .8f, .2f));
            var recovered = Capture();
            Assert.Null(scene.ColorGradeFailure);
            Assert.True(recovered[1] > ungraded[1]);
            Assert.True(recovered[1] > recovered[0]);
            Assert.Equal(0u, device.ValidationState.Errors);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }

        byte[] Capture()
        {
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            return Record();
        }

        byte[] Record()
        {
            using (GpuRecording.Open(device, commands, nameof(GradeSetRefusalKeepsPlainToneUntilTheLookChanges)))
                scene.RenderInternal(commands, extent, extent, target);
            device.Submit(commands);
            Assert.Equal(RendererKind.Native, scene.LastFrameRenderer);
            return GpuReadback.ToRgba(device, texture, extent, extent);
        }
    }

    internal static ColorGradeLut SolidLook(Vector3 color)
    {
        var samples = new Vector3[ColorGradeLut.SampleCount];
        Array.Fill(samples, color);
        return new(samples);
    }
}
