using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings()
        => RunWindowFrameFixture("window-frame-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowClosePreservesTheDeviceForContextRetry()
        => RunWindowFrameFixture("window-close-fixture");

    static async Task RunWindowFrameFixture(string scenario)
    {
        var probe = Directory.CreateTempSubdirectory("ke-gpu-window-frame-");
        try
        {
            string native = NativeFileName("khaoz_native");
            foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
            {
                string name = Path.GetFileName(source);
                if (name != native)
                    File.Copy(source, Path.Combine(probe.FullName, name));
            }

            string assetFolder = probe.CreateSubdirectory(
                Path.Combine("runtimes", RuntimeInformation.RuntimeIdentifier, "native")).FullName;
            File.Copy(FixturePath("KE_GPU_WINDOW_FIXTURE_LIBRARY"), Path.Combine(assetFolder, native));
            await VerifyLoaderProbe(ProbeStartInfo(probe, scenario));
        }
        finally
        {
            probe.Delete(recursive: true);
        }
    }

    static unsafe int VerifyWindowFrameFixture(bool closeHeld)
    {
        nint fixture = NativeLibraryGate.Require();
        var begin = (delegate* unmanaged[Cdecl]<uint, void>)
            NativeLibrary.GetExport(fixture, "khaoz_test_begin_window_admission");
        var open = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
            NativeLibrary.GetExport(fixture, "khaoz_test_create_windowed");
        var end = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(fixture, "khaoz_test_end_window_admission");
        begin(closeHeld ? 5u : 4u);
        try
        {
            var provider = new CppVulkanProvider(createWindow: (request, device, refusal) => open(request, device, refusal));
            var request = new GpuWindowHostRequest(WindowRequest());
            using var device = Assert.IsType<CppGpuDevice>(provider.OpenWindowFixture(in request).Device);
            if (closeHeld)
            {
                VerifyWindowCloseRetry(device, fixture);
                return 0;
            }
            var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
            var initial = device.ReadPresentation();
            Assert.True(device.SyncToVerticalBlank);
            Assert.Equal(640u, framebuffer.Width);
            Assert.Equal(480u, framebuffer.Height);
            Assert.Null(framebuffer.Outputs.Depth);
            Assert.Equal(1, framebuffer.Outputs.SampleCount);
            Assert.Equal(GpuPixelFormat.B8G8R8A8UNorm, Assert.Single(framebuffer.Outputs.Colour));

            framebuffer.Dispose();
            using var writer = RecordClear(device, framebuffer);
            using var stale = RecordClear(device, framebuffer);
            device.Submit(writer);
            device.Present();
            var current = device.ReadPresentation();
            Assert.Same(framebuffer, device.SwapchainFramebuffer);
            Assert.Equal(1ul, current.presents);
            var refusal = Assert.Throws<VulkanPresentationException>(() => device.Submit(stale));
            Assert.Equal(VulkanPresentationRefusal.StaleFrame, refusal.Reason);
            Assert.Equal(nameof(IGpuDevice.Submit), refusal.Command);
            Assert.Equal(Assert.IsType<CppGpuCommands>(stale).Handle, refusal.SubjectHandle);
            Assert.Equal(initial.sequence, refusal.RecordedSequence);
            Assert.Equal(current.sequence, refusal.CurrentSequence);

            device.ResizeSwapchain(0, 0);
            device.SyncToVerticalBlank = false;
            device.Present();
            Assert.Same(framebuffer, device.SwapchainFramebuffer);
            var minimized = device.ReadPresentation();
            Assert.Equal(0u, minimized.flags & (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE);
            using var orphanWriter = RecordClear(device, framebuffer);
            device.Submit(orphanWriter);
            device.ResizeSwapchain(initial.width, initial.height);
            device.Present();
            var restored = device.ReadPresentation();
            Assert.True(restored.generation > current.generation);
            Assert.Equal(0u, restored.flags & (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_VSYNC);
            Assert.NotEqual(0u, restored.flags & (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE);
            Assert.Equal(initial.width, framebuffer.Width);
            Assert.Equal(initial.height, framebuffer.Height);
            return 0;
        }
        finally
        {
            end();
        }
    }

    static unsafe void VerifyWindowCloseRetry(CppGpuDevice device, nint fixture)
    {
        var complete = (delegate* unmanaged[Cdecl]<void>)
            NativeLibrary.GetExport(fixture, "khaoz_test_complete_window_acquire");
        var context = new GpuDeviceContext(device, null, null,
            new GpuBackendSelection(device.Backend, GpuBackendSource.UserPreference, null), ownsDevice: true);
        try
        {
            ulong handle = device.Handle;
            var failure = Assert.Throws<GpuDiagnosticFailureException>(context.Dispose);
            var close = Assert.IsType<VulkanResultException>(Assert.Single(failure.Failures).Error);
            Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, close.Reason);
            Assert.Equal(GpuWindowKind.X11, close.WindowKind);
            Assert.Equal(handle, close.DeviceHandle);
            Assert.Equal(2, close.ResultCode);
            Assert.Equal(handle, device.Handle);
        }
        finally
        {
            complete();
            context.Dispose();
        }
        Assert.True(device.IsDisposed);
    }

    static IGpuCommandList RecordClear(IGpuDevice device, IGpuFramebuffer framebuffer)
    {
        var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new Color(0.5f, 0.25f, 1f, 1f));
        commands.End();
        return commands;
    }
}
