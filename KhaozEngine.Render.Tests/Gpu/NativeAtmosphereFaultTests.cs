using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("VulkanFixture", "Required")]
public sealed class NativeAtmosphereFaultTests
{
    private const byte LoseNextSubmit = 0;
    private const byte FailNextDescriptorAllocation = 106;

    [NativeRendererFaultTheory]
    [InlineData(true)]
    [InlineData(false)]
    public unsafe void LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable(bool loseDevice)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = Assert.IsType<CppGpuDevice>(gpu.GpuDevice);
        Assert.True(device.ValidationState.Armed);
        ulong deviceToken = device.Handle;
        const int extent = 32;
        const uint sky = (uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_SKY_VIEW;
        const uint counters = (uint)KHAOZ_RENDER_DIAGNOSTIC_ATMOSPHERE_COUNTS;
        using var texture = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            extent, extent, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
        using var target = device.Factory.CreateFramebuffer(null, texture);
        using var scene = new Scene3D(device, target.Outputs, renderer: RendererKind.Native);
        using var commands = device.Factory.CreateCommandList();
        scene.Post.UseSmoothPreset();
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Atmosphere.Enabled = true;
        scene.Begin();
        scene.PrepareFrame(extent, extent);
        using (GpuRecording.Open(device, commands, nameof(LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable)))
            scene.RenderInternal(commands, extent, extent, target);
        device.Submit(commands);
        device.WaitForIdle();

        int size = scene.CopyNativeRecordedDiagnostics(sky, []);
        Assert.True(size > 0);
        var pixels = new byte[size];
        Assert.Equal(size, scene.CopyNativeRecordedDiagnostics(sky, pixels));
        var counts = new byte[scene.CopyNativeRecordedDiagnostics(counters, [])];
        Assert.True(counts.Length > 0);
        Assert.Equal(counts.Length, scene.CopyNativeRecordedDiagnostics(counters, counts));

        nint fixture = NativeLibrary.Load(Environment.GetEnvironmentVariable("KHAOZ_NATIVE_VULKAN_LOADER")!);
        try
        {
            var control = (delegate* unmanaged[Cdecl]<byte, void>)NativeLibrary.GetExport(fixture, "gpu_fixture_control");
            scene.Post.Background = BackgroundMode.Solid;
            scene.Post.Hdr.Enabled = false;
            scene.Begin();
            scene.PrepareFrame(extent, extent);
            control(FailNextDescriptorAllocation);
            using (GpuRecording.Open(device, commands, nameof(LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable)))
            {
                Assert.False(scene.TryRecordNativeFrame(commands, extent, extent, target, out var failure));
                Assert.Equal(NativeRendererRefusal.RecordGpuFailure, failure.ToException().Reason);
            }
            Assert.Equal(size, scene.CopyNativeRecordedDiagnostics(sky, []));

            if (loseDevice)
            {
                using (GpuRecording.Open(device, commands, nameof(LutCopiesKeepDeviceRefusalsAndLeaveMetadataAvailable))) { }
                control(LoseNextSubmit);
                Assert.Equal(VulkanResultRefusal.CandidateDeviceLost,
                    Assert.Throws<VulkanResultException>(() => device.Submit(commands)).Reason);
            }
            else device.Dispose();

            Assert.Equal(size, scene.CopyNativeRecordedDiagnostics(sky, []));
            var shortCopy = Assert.Throws<NativeRendererException>(() => scene.CopyNativeRecordedDiagnostics(sky, pixels.AsSpan(1)));
            Assert.Equal(NativeRendererRefusal.RecordedDiagnosticsCapacity, shortCopy.Reason);
            Assert.Equal((ulong)size, shortCopy.Expected);
            Assert.Equal((ulong)(size - 1), shortCopy.Actual);
            var cached = new byte[counts.Length];
            Assert.Equal(cached.Length, scene.CopyNativeRecordedDiagnostics(counters, cached));
            Assert.Equal(counts, cached);

            var refusal = Assert.Throws<NativeRendererException>(() => scene.CopyNativeRecordedDiagnostics(sky, pixels));
            Assert.Equal(loseDevice ? NativeRendererRefusal.DeviceUnavailable : NativeRendererRefusal.DeviceTokenStale, refusal.Reason);
            Assert.Equal((uint)(loseDevice ? KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE : KHAOZ_RENDER_REASON_DEVICE_STALE), refusal.NativeReasonCode);
            Assert.Equal((int)(loseDevice ? KHAOZ_ERROR_FAULTED : KHAOZ_ERROR_STALE_HANDLE), refusal.NativeStatus);
            Assert.Equal(deviceToken, refusal.DeviceToken);
            Assert.Equal(scene.NativeRendererTokenForTests, refusal.RendererToken);
        }
        finally
        {
            NativeLibrary.Free(fixture);
            device.Dispose();
        }
    }
}
