using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    enum WindowFrameFixture : uint
    {
        Rendering = 4,
        HeldAcquire = 5,
        DetachAllocationFailure = 6,
        MixedSoftwareAdapters = 7,
        WithoutPresentFences = 8,
        SurfaceLostAtPresent = 9,
        DeviceLostAtPresent = 10,
    }

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowPresentRoutesTheBorrowedFramebufferAndRejectsStaleRecordings()
        => RunWindowFrameFixture("window-frame-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowClosePreservesTheDeviceForContextRetry()
        => RunWindowFrameFixture("window-close-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowDetachAllocationFailureRetainsDeviceForRetry()
        => RunWindowFrameFixture("window-detach-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowCaptureSeparatesRequestedSupportAndCurrentImage()
        => RunWindowFrameFixture("window-capture-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowCopyReportsTheRefusingRuleAndIdentifiers()
        => RunWindowFrameFixture("window-copy-refusals-fixture");

    [NativeFact]
    [Trait("VulkanFixture", "Window")]
    public Task ManagedWindowWithoutPresentFencesWarnsOnceAndReportsItsRoute()
        => RunWindowFrameFixture("window-present-idle-fixture");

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

    static unsafe int VerifyWindowFrameFixture(WindowFrameFixture scenario, Action<IGpuDevice>? verify = null)
    {
        nint fixture = NativeLibraryGate.Require();
        var begin = (delegate* unmanaged[Cdecl]<uint, void>)
            NativeLibrary.GetExport(fixture, "khaoz_test_begin_window_admission");
        var open = (delegate* unmanaged[Cdecl]<khaoz_gpu_device_windowed_desc*, ulong*, khaoz_gpu_refusal*, int>)
            NativeLibrary.GetExport(fixture, "khaoz_test_create_windowed");
        var end = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(fixture, "khaoz_test_end_window_admission");
        begin((uint)scenario);
        try
        {
            var provider = new CppVulkanProvider(createWindow: (request, device, refusal) => open(request, device, refusal));
            using var device = Assert.IsAssignableFrom<CppGpuDevice>(provider.CreateForWindow(WindowRequest()).Device);
            if (verify is not null)
            {
                verify(device);
                return 0;
            }
            if (scenario != WindowFrameFixture.Rendering)
            {
                VerifyWindowCloseRetry(device, fixture, scenario == WindowFrameFixture.HeldAcquire);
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
            VerifyHostResume(device, framebuffer);
            return 0;
        }
        finally
        {
            end();
        }
    }

    static int VerifyPresentCompletionRoute()
    {
        var recent = new RecentLogSink(capacity: 64);
        var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Warn };
        options.Sinks.Add(recent);
        Log.Configure(options);

        const uint queueIdle = (uint)khaoz_gpu_window_device_feature.KHAOZ_GPU_WINDOW_DEVICE_PRESENT_QUEUE_IDLE;
        const uint fence = (uint)khaoz_gpu_window_device_feature.KHAOZ_GPU_WINDOW_DEVICE_KHR_PRESENT_FENCE;
        VerifyWindowFrameFixture(WindowFrameFixture.Rendering, device => AssertRoute(device, fence, warnings: 0));
        return VerifyWindowFrameFixture(WindowFrameFixture.WithoutPresentFences,
            device => AssertRoute(device, queueIdle, warnings: 1));

        void AssertRoute(IGpuDevice device, uint route, int warnings)
        {
            var window = Assert.IsType<CppGpuWindowDevice>(device);
            var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(window.SwapchainFramebuffer);
            using var writer = RecordClear(window, framebuffer);
            window.Submit(writer);
            window.Present();
            var observed = window.ReadPresentationObservation();
            Assert.Equal(1ul, observed.legacy.presents);
            Assert.Equal(route, observed.device_features & (queueIdle | fence));
            Assert.Equal(warnings, recent.Snapshot().Count(line => line.Contains(CppGpuWindowDevice.PresentFenceWarning)));
        }
    }

    static void VerifyHostResume(CppGpuDevice device, IGpuFramebuffer framebuffer)
    {
        const uint drawable = (uint)khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE;
        var (width, height) = (framebuffer.Width, framebuffer.Height);
        device.ResizeSwapchain(0, 0);
        device.Present();
        var suspended = device.ReadPresentation();
        Assert.Equal(0u, suspended.flags & drawable);

        device.ResizeSwapchain(width, height);
        Assert.IsAssignableFrom<IGpuWindowHostResume>(device).ResumePresentation();
        var resumed = device.ReadPresentation();
        Assert.Equal(drawable, resumed.flags & drawable);
        Assert.Equal((suspended.generation + 1, suspended.presents), (resumed.generation, resumed.presents));

        using var first = RecordClear(device, framebuffer);
        device.Submit(first);
        device.Present();
        Assert.Equal(resumed.presents + 1, device.ReadPresentation().presents);
    }

    static void VerifyWindowCapture(IGpuDevice device)
    {
        var capture = Assert.IsAssignableFrom<IGpuSwapchainCapture>(device);
        Assert.True(capture.SwapchainCopySupported);
        Assert.False(capture.SwapchainCopySourceRequested);
        Assert.False(capture.SwapchainCopyable);
        capture.SwapchainCopySourceRequested = true;
        Assert.True(capture.SwapchainCopySourceRequested);
        Assert.False(capture.SwapchainCopyable);
        device.Present();
        Assert.True(capture.SwapchainCopyable);

        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        uint width = framebuffer.Width;
        uint height = framebuffer.Height;
        device.ResizeSwapchain(0, 0);
        device.Present();
        Assert.True(capture.SwapchainCopySupported);
        Assert.True(capture.SwapchainCopySourceRequested);
        Assert.False(capture.SwapchainCopyable);

        device.ResizeSwapchain(width, height);
        device.Present();
        Assert.True(capture.SwapchainCopyable);
        capture.SwapchainCopySourceRequested = false;
        Assert.False(capture.SwapchainCopySourceRequested);
        Assert.True(capture.SwapchainCopyable);
        device.Present();
        Assert.False(capture.SwapchainCopyable);
    }

    static void VerifyWindowCopyRefusals(IGpuDevice device)
    {
        var capture = Assert.IsAssignableFrom<IGpuSwapchainCapture>(device);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        GpuPixelFormat format = Assert.Single(framebuffer.Outputs.Colour);
        var description = new GpuTextureDescription(framebuffer.Width, framebuffer.Height, format,
            GpuTextureUsage.RenderTarget);
        using var destination = device.Factory.CreateTexture(description);
        using var narrower = device.Factory.CreateTexture(new GpuTextureDescription(
            description.Width - 1, description.Height, format, GpuTextureUsage.RenderTarget));
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        AssertCopyState(GpuSwapchainCopyRefusal.SwapchainNotCopyable, capture, commands, destination);
        commands.End();

        capture.SwapchainCopySourceRequested = true;
        device.Present();
        commands.Begin();
        AssertCopyState(GpuSwapchainCopyRefusal.SwapchainNotBound, capture, commands, destination);
        commands.SetFramebuffer(framebuffer);
        var shape = Assert.Throws<GpuSwapchainCopyArgumentException>(() => capture.CopySwapchainColor(commands, narrower));
        Assert.Equal(GpuSwapchainCopyRefusal.DestinationShapeMismatch, shape.Reason);
        Assert.Equal("destination", shape.ParamName);
        Assert.Equal(description.Width, shape.SourceWidth);
        Assert.Equal(description.Height, shape.SourceHeight);
        Assert.Equal(format, shape.SourceFormat);
        Assert.Equal(narrower.Width, shape.DestinationWidth);
        Assert.Equal(description.Height, shape.DestinationHeight);
        Assert.Equal(format, shape.DestinationFormat);
        Assert.Equal(1u, shape.DestinationMipLevels);
        Assert.Equal(1u, shape.DestinationSampleCount);
        using IGpuCommandList foreign = DispatchProxy.Create<IGpuCommandList, ForeignCommandList>();
        var ownership = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => capture.CopySwapchainColor(foreign, destination));
        Assert.Equal(GpuResourceOwnershipRefusal.ForeignBackend, ownership.Reason);
        Assert.Equal("commands", ownership.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, ownership.ExpectedBackend);
        Assert.Equal(foreign.GetType(), ownership.ActualType);
        Assert.Equal("command list", ownership.ResourceKind);
        Assert.Equal(nameof(IGpuSwapchainCapture.CopySwapchainColor), ownership.Context);
        capture.CopySwapchainColor(commands, destination);
        commands.End();
    }

    class ForeignCommandList : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => null;
    }

    static void AssertCopyState(GpuSwapchainCopyRefusal reason, IGpuSwapchainCapture capture,
        IGpuCommandList commands, IGpuTexture destination)
    {
        var refusal = Assert.Throws<GpuSwapchainCopyStateException>(() => capture.CopySwapchainColor(commands, destination));
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(nameof(IGpuSwapchainCapture.CopySwapchainColor), refusal.Command);
    }

    static unsafe void VerifyWindowCloseRetry(CppGpuDevice device, nint fixture, bool heldAcquire)
    {
        var complete = (delegate* unmanaged[Cdecl]<void>)
            NativeLibrary.GetExport(fixture, "khaoz_test_complete_window_acquire");
        var released = (delegate* unmanaged[Cdecl]<uint>)
            NativeLibrary.GetExport(fixture, "khaoz_test_window_admission_released");
        var context = new GpuDeviceContext(device, null, null,
            new GpuBackendSelection(device.Backend, GpuBackendSource.UserPreference, null), ownsDevice: true);
        try
        {
            ulong handle = device.Handle;
            var memory = device.ReadMemorySnapshot();
            Assert.NotNull(memory.LiveResourceCount.Value);
            var failure = Assert.Throws<GpuCloseException>(context.Dispose);
            Assert.Equal(GpuCloseRefusal.WorkPending, failure.Reason);
            Assert.True(failure.MayHideWindow);
            Assert.Equal(GpuWindowKind.X11, failure.WindowKind);
            var closeFailure = Assert.Single(failure.Failures);
            Assert.Equal("gpu.context.dispose.native", closeFailure.Stage);
            var close = Assert.IsType<VulkanResultException>(closeFailure.Error);
            Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, close.Reason);
            Assert.Equal(GpuWindowKind.X11, close.WindowKind);
            Assert.Equal(handle, close.DeviceHandle);
            Assert.Equal(heldAcquire ? "vkWaitSemaphores" : "detach_device", close.Call);
            Assert.Equal(heldAcquire ? 2 : (int?)null, close.ResultCode);
            Assert.Equal(heldAcquire ? "Timeout" : null, close.ResultToken);
            Assert.Equal(handle, device.Handle);
            Assert.Equal(0u, released());
            Assert.Equal(memory, device.ReadMemorySnapshot());
        }
        finally
        {
            complete();
            context.Dispose();
        }
        Assert.True(device.IsDisposed);
        Assert.Equal(1u, released());
    }

    static IGpuCommandList RecordClear(IGpuDevice device, IGpuFramebuffer framebuffer)
    {
        var commands = device.Factory.CreateCommandList();
        RecordClear(commands, framebuffer);
        return commands;
    }

    static void RecordClear(IGpuCommandList commands, IGpuFramebuffer framebuffer)
    {
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new Color(0.5f, 0.25f, 1f, 1f));
        commands.End();
    }
}
