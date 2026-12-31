using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.Windowing;
using KhaozEngine.Windowing;
using KhaozEngine.Windowing.Rumble;
using Silk.NET.Input;
using Silk.NET.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
[Trait("Category", "MetalWindowQualification")]
public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    public Task FirstWriteAcquiresAndPresentKeepsTheBorrowedFramebuffer() => Run("first-write");

    [MetalWindowFixtureFact]
    public Task CandidateConfiguresBothDrawablePoolDepthsAndVsyncModes() => Run("configuration");

    [MetalWindowFixtureFact]
    public Task PresentReceiptsFollowTheLastWriterAndRejectAnEarlierFrame() => Run("last-writer");

    [MetalWindowFixtureFact]
    public Task SplitAndUnsplitDrawableBytesAgreeWithTheSharedRingProtected() => Run("split");

    [MetalWindowFixtureFact]
    public Task WorkerDisposeCannotWithdrawTheOwnersWindow() => Run("dispose");

    [MetalWindowFixtureFact]
    public Task ResizeAndVsyncCoalesceAfterThePreviousPresentIsScheduled() => Run("resize");

    [MetalWindowFixtureFact]
    public Task VsyncReenableAppliesAtTheOwnerBoundary() => Run("vsync-reenable");

    [MetalWindowFixtureFact]
    public Task AppWindowRetainsTheHostUntilNativeCloseFinishes() => Run("appwindow-close");

    [MetalWindowFixtureFact]
    [Trait("Issue", "2151")]
    public Task AppWindowOfALostDeviceReportsOnlyItsCleanupFailure() => Run("appwindow-close-cleanup");

    [MetalWindowFixtureFact]
    public Task CloseDrainCanRetryAWindowedDevice() => Run("close-drain-windowed");

    [MetalWindowFixtureFact]
    public Task HeadlessCloseDrainCanRetry() => Run("close-drain-headless");

    [MetalWindowFixtureFact]
    public Task DeviceLossIsQuietAndSaysWhyOnce() => Run("close-drain-loss");

    [MetalWindowFixtureFact]
    public Task WindowedDeviceLossIsQuietAndLetsTheWindowClose() => Run("windowed-loss");

    internal static Task Run(string scenario) => Run(scenario, MetalWindowFixtureFactAttribute.Fixture);

    static Task<string> Run(string scenario, string? nativeLibrary, bool sdlHost = false, bool hidden = true)
    {
        var environment = new Dictionary<string, string?>
        {
            ["KE_METAL_FRAMES_IN_FLIGHT"] = "2",
            ["KE_WINDOW_PROVIDER"] = sdlHost ? "native" : "silk",
        };
        if (sdlHost)
        {
            environment["SDL_VIDEO_DRIVER"] = "cocoa";
            if (hidden) environment["SDL_MAC_BACKGROUND_APP"] = "1";
        }
        return NativeTestProcess.Run(typeof(MetalCandidateWindowFrameGpuTests).Assembly, environment, nativeLibrary,
            "metal-window-frame", scenario);
    }

    internal static int MainScenario(string scenario)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        using var pool = ObjCAutoreleasePool.Enter();
        if (scenario == "public-cocoa")
        {
            VerifyPublicCocoa();
            return 0;
        }
        using var host = new MetalWindowFrameFixture();
        switch (scenario)
        {
            case "first-write":
                using (var device = host.Open()) VerifyFirstWrite(device);
                break;
            case "configuration": VerifyConfiguration(host); break;
            case "last-writer": VerifyLastWriter(host); break;
            case "dispose": VerifyOwnerDispose(host); break;
            case "resize": VerifyResize(host); break;
            case "vsync-reenable": VerifyVsyncReenable(host); break;
            case "appwindow-resize": VerifyAppWindowResize(host); break;
            case "appwindow-resize-sdl": VerifySdlAppWindowResize(host); break;
            case "appwindow-close-sdl": VerifySdlAppWindowClose(host); break;
            case "appwindow-close": VerifyAppWindowClose(host); break;
            case "appwindow-close-cleanup": VerifyAppWindowClose(host, cleanupFails: true); break;
            case "close-drain-windowed": VerifyCloseDrain(host, windowed: true); break;
            case "close-drain-headless": VerifyCloseDrain(host, windowed: false); break;
            case "close-drain-loss": VerifyDeviceLoss(host, windowed: false); break;
            case "windowed-loss": VerifyDeviceLoss(host, windowed: true); break;
            case "counters": VerifyCounters(host); break;
            case "steady-present": VerifySteadyPresent(host, bloom: false); break;
            case "steady-present-bloom": VerifySteadyPresent(host, bloom: true); break;
            case "recorder": VerifyRecorder(host); break;
            case "canvas-split-rows": VerifyCanvasSplitRows(host); break;
            case "canvas-split-frames": VerifyCanvasSplitFrames(host); break;
            case "split":
                byte[][] unsplit = Render(host, split: false);
                byte[][] split = Render(host, split: true);
                for (int i = 0; i < unsplit.Length; i++) Assert.Equal(unsplit[i], split[i]);
                break;
            default:
                if (scenario.Contains(':')) return RunScene(host, scenario.Split(':'));
                MetalWindowCaptureGpuTests.RunScenario(host, scenario);
                break;
        }
        return 0;
    }

    [SupportedOSPlatform("macos")]
    static void VerifyCloseDrain(MetalWindowFrameFixture host, bool windowed)
    {
        using var device = windowed ? host.Open() : (CppMetalDevice)new CppMetalProvider().CreateHeadless().Device;
        var drain = Assert.IsAssignableFrom<IGpuCloseDrain>(device);
        device.DrainForClose(0);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        commands.Begin();
        using (host.HoldCommands(device, commands))
        {
            commands.End();
            device.Submit(commands, fence);
            var pending = Assert.Throws<MetalPresentationException>(() => device.DrainForClose(0));
            Assert.Equal(MetalPresentationRefusal.CloseInconclusive, pending.Reason);
            Assert.True(((IGpuCloseOutcome)pending) is { CloseRefusal: GpuCloseRefusal.WorkPending, MayHideWindow: false });
            Assert.Equal(device.Identity, pending.SubjectHandle);
            Assert.Equal(windowed ? GpuWindowKind.Cocoa : (GpuWindowKind?)null, pending.WindowKind);
            Assert.Equal("MTLCommandBuffer.renderCompletion", pending.NativeOperation);
        }

        drain.DrainForClose();
        Assert.True(fence.Signaled);
        commands.Begin();
        if (!windowed)
        {
            commands.End();
            device.Submit(commands);
            device.WaitForIdle();
            return;
        }

        using var held = host.HoldCommands(device, commands);
        commands.End();
        device.Submit(commands);
        var closing = Assert.Throws<MetalPresentationException>(device.Dispose);
        Assert.Equal(MetalPresentationRefusal.CloseInconclusive, closing.Reason);
        GpuMemoryTotals.AssertInvalid(device);
        Assert.True(device.Counters.HasValue);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyDeviceLoss(MetalWindowFrameFixture host, bool windowed)
    {
        const string site = "addCompletedHandler (a submitted command buffer)";
        const string reason = "MTLCommandBufferErrorNotPermitted at " + site;
        using var log = new LogCapture();
        using var device = windowed ? host.Open() : (CppMetalDevice)new CppMetalProvider().CreateHeadless().Device;
        var factory = device.Factory;
        using var source = factory.CreateBuffer(new(16, GpuBufferUsage.VertexBuffer));
        using var staging = factory.CreateBuffer(new(16, GpuBufferUsage.Staging));
        using var fence = factory.CreateFence();
        using var commands = factory.CreateCommandList();
        commands.Begin();
        host.Fault(device, 7);

        for (int frame = 0; frame < 2; frame++)
        {
            if (device.SwapchainFramebuffer is { } framebuffer)
            {
                commands.SetFramebuffer(framebuffer);
                commands.ClearColorTarget(0, Color.White);
            }
            commands.CopyBuffer(source, 0, staging, 0, sizeof(uint));
            commands.End();
            device.Submit(commands, fence);
            Assert.True(fence.Signaled);
            fence.Reset();
            device.UpdateBuffer(source, 0, 1u);
            device.Present();
            device.WaitForIdle();
            if (windowed)
            {
                device.ResizeSwapchain(MetalWindowFrameFixture.Width + 1, MetalWindowFrameFixture.Height);
                device.SyncToVerticalBlank = !device.SyncToVerticalBlank;
            }
            commands.Begin();
        }
        Assert.NotEqual(0, device.Map(staging, GpuMapMode.Read).Data);
        device.Unmap(staging);
        Assert.IsAssignableFrom<IGpuCloseDrain>(device).DrainForClose();

        // The quiet calls report the loss themselves, before anybody reads the diagnostics.
        Assert.Contains(site, LoggedError().Message, StringComparison.Ordinal);
        Assert.Equal(reason, device.Diagnostics.DeviceLossReason);
        GpuMemoryTotals.AssertInvalid(device);
        device.Dispose();
        Assert.Equal(reason, device.Diagnostics.DeviceLossReason);
        LoggedError();

        LogEntry LoggedError() => Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyFirstWrite(CppMetalDevice device)
    {
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        Assert.Equal(MetalWindowFrameFixture.Width, framebuffer.Width);
        Assert.Equal(MetalWindowFrameFixture.Height, framebuffer.Height);
        Assert.Null(framebuffer.Outputs.Depth);
        Assert.Equal(GpuPixelFormat.B8G8R8A8UNorm, Assert.Single(framebuffer.Outputs.Colour));
        Assert.Equal(1, framebuffer.Outputs.SampleCount);
        Assert.True(device.SyncToVerticalBlank);
        framebuffer.Dispose();

        device.Present();
        using var writer = device.Factory.CreateCommandList();
        writer.Begin();
        writer.SetFramebuffer(framebuffer);
        Assert.Equal(0ul, device.ReadPresentation().acquisitions);
        writer.ClearColorTarget(0, new Color(1, 0, 1));
        var active = device.ReadPresentation();
        Assert.Equal(1ul, active.acquisitions);
        writer.End();
        device.Submit(writer);
        device.Present();
        device.WaitForIdle();

        var after = device.ReadPresentation();
        Assert.Same(framebuffer, device.SwapchainFramebuffer);
        Assert.Equal(1ul, after.acquisitions);
        Assert.Equal(1ul, after.image_submissions);
        Assert.Equal(1ul, after.presents);
        Assert.True(after.sequence > active.sequence);

        using var next = device.Factory.CreateCommandList();
        next.Begin();
        next.SetFramebuffer(framebuffer);
        next.ClearColorTarget(0, Color.Black);
        next.End();
        device.Submit(next);
        device.Present();
        Assert.Equal(2ul, device.ReadPresentation().presents);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyConfiguration(MetalWindowFrameFixture host)
    {
        foreach (int depth in new[] { 2, 3 })
        {
            Environment.SetEnvironmentVariable("KE_METAL_FRAMES_IN_FLIGHT", depth.ToString(System.Globalization.CultureInfo.InvariantCulture));
            bool vsync = depth == 3;
            using var device = host.Open(vsync: vsync);
            var layer = host.Layer;
            Assert.NotEqual(nint.Zero, layer.Device());
            if (Environment.GetEnvironmentVariable("MTL_DEBUG_LAYER") == "1")
                Assert.Contains("Debug", ObjCRuntime.ClassNameOf(layer.Device()), StringComparison.Ordinal);
            Assert.Equal(MTLPixelFormat.BGRA8Unorm, layer.PixelFormat());
            Assert.True(layer.FramebufferOnly());
            Assert.Equal((double)MetalWindowFrameFixture.Width, layer.DrawableSize().Width);
            Assert.Equal((double)MetalWindowFrameFixture.Height, layer.DrawableSize().Height);
            Assert.Equal(depth, layer.MaximumDrawableCount());
            Assert.Equal(vsync, layer.DisplaySyncEnabled());
            Assert.Equal(vsync, device.SyncToVerticalBlank);
            Assert.Equal(0ul, device.ReadPresentation().acquisitions);
        }
    }

    [SupportedOSPlatform("macos")]
    static void VerifyLastWriter(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        using var first = device.Factory.CreateCommandList();
        using var last = device.Factory.CreateCommandList();
        using var stale = device.Factory.CreateCommandList();
        using var completion = device.Factory.CreateFence();
        using var readDrawable = device.Factory.CreateBuffer(
            new(MetalWindowFrameFixture.ReadbackPitch * framebuffer.Height, GpuBufferUsage.Staging));
        first.Begin();
        first.SetFramebuffer(framebuffer);
        first.ClearColorTarget(0, Color.Black);
        first.End();
        device.Submit(first);
        device.WaitForIdle();
        Assert.Equal(0ul, host.Receipt(device).Frame);

        last.Begin();
        using var hold = host.HoldCommands(device, last);
        last.SetFramebuffer(framebuffer);
        last.ClearColorTarget(0, Color.White);
        host.CopyDrawable(device, last, readDrawable);
        var recorded = host.RecordedDrawable(device, last);
        Assert.NotEqual((nuint)0, recorded.Queue);
        ulong frame = device.ReadPresentation().sequence;
        last.End();
        stale.Begin();
        stale.SetFramebuffer(framebuffer);
        stale.ClearColorTarget(0, Color.Black);
        stale.End();
        using var presentHold = host.HoldPresent();
        device.Submit(last, completion);
        Assert.Equal(default, host.ScheduledPresent());
        device.Present();

        var scheduled = host.ScheduledPresent();
        Assert.Equal(recorded.Drawable, scheduled.Drawable);
        Assert.Equal(recorded.Queue, scheduled.Queue);
        var pending = host.Receipt(device);
        Assert.Equal(frame, pending.Frame);
        Assert.Equal(recorded.Drawable, pending.Drawable);
        Assert.Equal(host.FenceValue(device, completion), pending.Writer);
        Assert.Equal(0u, pending.RenderCompleted);
        Assert.Equal(0u, pending.PresentBufferCompleted);
        Assert.False(completion.Signaled);

        var refusal = Assert.Throws<MetalPresentationException>(() => device.Submit(stale));
        Assert.Equal(MetalPresentationRefusal.StaleFrame, refusal.Reason);
        Assert.Equal(MetalWindowFrameFixture.CommandToken(stale), refusal.SubjectHandle);
        Assert.Equal(frame, refusal.RecordedSequence);
        Assert.Equal(device.ReadPresentation().sequence, refusal.CurrentSequence);

        hold.Dispose();
        host.WaitForWriter(device);
        Assert.True(completion.Signaled);
        var writerComplete = host.Receipt(device);
        Assert.Equal(1u, writerComplete.RenderCompleted);
        Assert.Equal(0u, writerComplete.PresentBufferCompleted);

        presentHold.Dispose();
        host.WaitForPresentBuffer(device);
        var completed = host.Receipt(device);
        Assert.True(completion.Signaled);
        Assert.Equal(1u, completed.RenderCompleted);
        Assert.Equal(1u, completed.PresentBufferCompleted);
        if (completed.PresentedCallback != 0)
            Assert.Equal(recorded.Drawable, completed.ReportedDrawable);
        Assert.Equal(2ul, device.ReadPresentation().image_submissions);
        Assert.All(ReadDrawable(device, framebuffer, readDrawable), b => Assert.Equal(byte.MaxValue, b));
    }

    [SupportedOSPlatform("macos")]
    static void VerifyResize(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        using var writer = device.Factory.CreateCommandList();
        writer.Begin();
        writer.SetFramebuffer(framebuffer);
        writer.ClearColorTarget(0, Color.Black);
        var previous = host.RecordedDrawable(device, writer);
        var initial = device.ReadPresentation();
        writer.End();
        device.Submit(writer);
        using var hold = host.HoldPresent();

        device.ResizeSwapchain(60, 40);
        device.ResizeSwapchain(48, 32);
        device.SyncToVerticalBlank = false;
        bool requestedVsync = device.SyncToVerticalBlank;
        Assert.True(host.Layer.DisplaySyncEnabled());
        Assert.Equal((double)initial.width, host.Layer.DrawableSize().Width);
        device.Present();

        Assert.Equal(previous, host.ScheduledPresent());
        Assert.Equal(0u, host.Receipt(device).PresentBufferCompleted);
        Assert.Equal(initial.sequence, host.Receipt(device).Frame);
        Assert.Same(framebuffer, device.SwapchainFramebuffer);
        using var resizedWriter = device.Factory.CreateCommandList();
        resizedWriter.Begin();
        resizedWriter.SetFramebuffer(framebuffer);
        resizedWriter.ClearColorTarget(0, new Color(1, 0, 0));
        var resized = host.RecordedDrawable(device, resizedWriter);
        Assert.NotEqual(previous.Drawable, resized.Drawable);
        Assert.Equal(previous.Queue, resized.Queue);
        var held = host.Receipt(device);
        Assert.Equal((previous.Drawable, 48u, 32u), (held.Drawable, framebuffer.Width, framebuffer.Height));
        Assert.Equal(0u, held.PresentBufferCompleted);
        Assert.True(device.ReadPresentation().generation > initial.generation);
        Assert.Equal(48d, host.Layer.DrawableSize().Width);
        Assert.Equal(32d, host.Layer.DrawableSize().Height);
        Assert.False(requestedVsync);
        Assert.False(host.Layer.DisplaySyncEnabled());
        using var readback = device.Factory.CreateBuffer(
            new(MetalWindowFrameFixture.ReadbackPitch * framebuffer.Height, GpuBufferUsage.Staging));
        host.CopyDrawable(device, resizedWriter, readback);
        resizedWriter.End();
        device.Submit(resizedWriter);
        Assert.Equal(0u, host.Receipt(device).PresentBufferCompleted);

        hold.Dispose();
        device.WaitForIdle();
        host.WaitForPresentBuffer(device);
        Assert.Equal(previous.Drawable, host.Receipt(device).Drawable);
        Assert.Equal(1u, host.Receipt(device).PresentBufferCompleted);
        Assert.All(ReadDrawable(device, framebuffer, readback).Chunk(4),
            pixel => Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixel));
        device.Present();
        Assert.Equal(resized, host.ScheduledPresent());
    }

    [SupportedOSPlatform("macos")]
    static void VerifyVsyncReenable(MetalWindowFrameFixture host)
    {
        using var device = host.Open(vsync: false);
        Assert.False(device.SyncToVerticalBlank);
        Assert.False(host.Layer.DisplaySyncEnabled());
        device.SyncToVerticalBlank = true;
        Assert.False(host.Layer.DisplaySyncEnabled());

        device.Present();
        Assert.True(host.Layer.DisplaySyncEnabled());
        Assert.True(device.SyncToVerticalBlank);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyAppWindowClose(MetalWindowFrameFixture fixture, bool cleanupFails = false)
    {
        using var device = fixture.Open();
        var silk = DispatchProxy.Create<IWindow, CloseHost>();
        var host = (CloseHost)(object)silk;
        bool cleanupReached = false;
        var cleanup = new InvalidOperationException("Injected submission cleanup failure.");
        var app = cleanupFails ? CreateWindowWithSubmission(silk, device, () =>
        {
            cleanupReached = true;
            throw cleanup;
        }) : new AppWindow(silk, device);
        app.CloseRetry = new() { LimitMilliseconds = 0 };
        const int deviceFailure = 7;
        fixture.Fault(device, deviceFailure);
        fixture.RefuseRegistryDetach();

        var pending = Assert.Throws<MetalPresentationException>(app.Dispose);
        Assert.Equal(MetalPresentationRefusal.CloseInconclusive, pending.Reason);
        Assert.Equal(nameof(IDisposable.Dispose), pending.Command);
        Assert.Equal(device.Identity, pending.SubjectHandle);
        Assert.Equal(GpuWindowKind.Cocoa, pending.WindowKind);
        Assert.Equal("detach_device", pending.NativeOperation);
        Assert.Equal(deviceFailure, pending.DeviceLossCode);
        Assert.True(host.Alive);
        Assert.False(host.Visible);
        if (cleanupFails) Assert.True(cleanupReached);

        var terminal = Record.Exception(app.Dispose);
        Assert.False(host.Alive);
        Assert.Equal(khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, NativePresentationStatus(device.Identity));
        using var reopened = fixture.Open();
        if (cleanupFails)
            Assert.Same(cleanup, Assert.Single(Assert.IsType<GpuDiagnosticFailureException>(terminal).Failures).Error);
        else
            Assert.Null(terminal);
        app.Dispose();
    }

    static AppWindow CreateWindowWithSubmission(IWindow host, CppMetalDevice device, Action release)
    {
        var context = new GpuDeviceContext(device,
            new GpuBackendSelection(device.Backend, GpuBackendSource.OsProbe, null), ownsDevice: true);
        var commands = device.Factory.CreateCommandList();
        var frame = new Frame { Commands = commands };
        frame.BeginSubmission(device);
        Assert.True(frame.Submission.TryRetain(new AppWindowDisposalTests.ThrowingConsumer(release, () => false), out _));
        commands.Begin();
        commands.End();
        frame.Submission.Submit(commands);
        return AppWindow.CreateForTests(frame, context, commands, NoopRumble.Instance,
            AppWindowDisposalTests.DisposalProxy.Create<IInputContext>(() => { }), host);
    }

    public class CloseHost : DispatchProxy
    {
        internal bool Alive { get; private set; } = true;
        internal bool Visible { get; private set; } = true;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method?.Name)
            {
                case "add_FramebufferResize": return null;
                case "get_WindowState": return WindowState.Normal;
                case "set_IsVisible": Visible = (bool)args![0]!; return null;
                case nameof(IDisposable.Dispose): Alive = false; return null;
                default: throw new InvalidOperationException(method?.Name);
            }
        }
    }

    [SupportedOSPlatform("macos")]
    static void VerifyOwnerDispose(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Run(() => Record.Exception(() => device.Dispose(() =>
        {
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
        })));

        try
        {
            Task.WhenAny(entered.Task, worker).GetAwaiter().GetResult();
            device.Dispose(() =>
            {
                var nested = Assert.Throws<MetalPresentationException>(device.Dispose);
                Assert.Equal(MetalPresentationRefusal.QueueBusy, nested.Reason);
                Assert.Equal(device.Identity, nested.SubjectHandle);
            });
            Assert.Equal(khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, NativePresentationStatus(device.Identity));
        }
        finally
        {
            release.SetResult();
            worker.GetAwaiter().GetResult();
        }

        var refusal = Assert.IsType<MetalPresentationException>(worker.Result);
        Assert.Equal(MetalPresentationRefusal.OwnerThreadRequired, refusal.Reason);
        Assert.Equal(nameof(device.Dispose), refusal.Command);
        Assert.Equal(GpuWindowKind.Cocoa, refusal.WindowKind);
        Assert.False(entered.Task.IsCompleted);
    }

    static unsafe khaoz_status_code NativePresentationStatus(ulong token)
    {
        var snapshot = new khaoz_gpu_presentation_snapshot
        {
            size = (uint)sizeof(khaoz_gpu_presentation_snapshot),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        return (khaoz_status_code)KhaozNative.khaoz_gpu_device_read_presentation(token, &snapshot, null);
    }

    [SupportedOSPlatform("macos")]
    static byte[][] Render(MetalWindowFrameFixture host, bool split)
    {
        using var device = host.Open(split);
        var framebuffer = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        using var shared = device.Factory.CreateBuffer(new(128, GpuBufferUsage.Staging));
        using var readPrefix = device.Factory.CreateBuffer(new(64, GpuBufferUsage.Staging));
        using var readTail = device.Factory.CreateBuffer(new(64, GpuBufferUsage.Staging));
        using var staging = device.Factory.CreateTexture(new(framebuffer.Width, framebuffer.Height,
            GpuPixelFormat.B8G8R8A8UNorm, GpuTextureUsage.Staging, mipLevels: 2));
        using var offscreen = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(framebuffer.Width,
            framebuffer.Height, GpuPixelFormat.B8G8R8A8UNorm, GpuTextureUsage.RenderTarget));
        using var uniform = device.Factory.CreateBuffer(new(64, GpuBufferUsage.UniformBuffer));
        using var readUniform = device.Factory.CreateBuffer(new(64, GpuBufferUsage.Staging));
        uint pixelBytes = MetalWindowFrameFixture.ReadbackPitch * framebuffer.Height;
        using var readDrawable = device.Factory.CreateBuffer(new(pixelBytes, GpuBufferUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        device.UpdateBuffer(shared, 0, Enumerable.Repeat((byte)17, 128).ToArray());
        device.UpdateBuffer(uniform, 0, Enumerable.Repeat((byte)43, 64).ToArray());
        device.UpdateTexture(staging, new byte[framebuffer.Width * framebuffer.Height * 4],
            0, 0, framebuffer.Width, framebuffer.Height);
        commands.Begin();
        using var hold = split ? host.HoldCommands(device, commands) : null;
        commands.CopyBuffer(shared, 0, readPrefix, 0, 64);
        commands.CopyTextureSubresource(staging, 0, 0, offscreen, framebuffer.Width, framebuffer.Height);
        commands.SetFramebuffer(framebuffer);
        Assert.Equal(0ul, device.ReadPresentation().acquisitions);
        commands.ClearColorTarget(0, new Color(1, 0, 0));

        if (split)
            AssertPrefixProtected(device, shared, staging, checkTextureMap: false);

        device.UpdateBuffer(shared, 64, Enumerable.Repeat((byte)93, 64).ToArray());
        device.UpdateTexture(staging, new byte[4], 0, 0, 1, 1, 1, 0);
        commands.CopyBuffer(shared, 64, readTail, 0, 64);
        commands.CopyBuffer(uniform, 0, readUniform, 0, 64);
        host.CopyDrawable(device, commands, readDrawable);
        hold?.Dispose();
        if (split)
        {
            VerifySegmentReservation(device, uniform);
            AssertPrefixProtected(device, shared, staging);
        }
        using var holdTail = split ? host.HoldCommands(device, commands) : null;
        commands.End();
        device.Submit(commands);
        if (split)
            AssertPrefixProtected(device, shared, staging);
        holdTail?.Dispose();
        device.Present();
        device.WaitForIdle();
        device.UpdateBuffer(shared, 0, new byte[4]);
        device.UpdateTexture(staging, new byte[4], 0, 0, 1, 1);

        byte[] prefix = ReadBuffer(device, readPrefix);
        byte[] tail = ReadBuffer(device, readTail);
        byte[] uniformBytes = ReadBuffer(device, readUniform);
        byte[] pixels = ReadDrawable(device, framebuffer, readDrawable);
        Assert.All(prefix, b => Assert.Equal((byte)17, b));
        Assert.All(tail, b => Assert.Equal((byte)93, b));
        // A device write reaches every recording that is not submitted yet, here the split tail.
        Assert.All(uniformBytes, b => Assert.Equal(split ? (byte)99 : (byte)43, b));
        Assert.All(pixels.Chunk(4), p => Assert.Equal(new byte[] { 0, 0, 255, 255 }, p));
        return [prefix, tail, pixels];
    }

    static void AssertPrefixProtected(IGpuDevice device, IGpuBuffer shared, IGpuTexture staging, bool checkTextureMap = true)
    {
        Assert.Equal(MetalFrameAccessFailure.OverlappingWrite,
            Assert.Throws<MetalFrameAccessException>(() => device.UpdateBuffer(shared, 0, new byte[4])).Reason);
        Assert.Equal(MetalFrameAccessFailure.WritableMapping,
            Assert.Throws<MetalFrameAccessException>(() => device.Map(shared, GpuMapMode.Write)).Reason);
        Assert.Equal(MetalFrameAccessFailure.OverlappingWrite,
            Assert.Throws<MetalFrameAccessException>(() => device.UpdateTexture(staging, new byte[4], 0, 0, 1, 1)).Reason);
        if (checkTextureMap)
            Assert.Equal(MetalFrameAccessFailure.WritableMapping,
                Assert.Throws<MetalFrameAccessException>(() => device.Map(staging, GpuMapMode.ReadWrite)).Reason);
    }

    static void VerifySegmentReservation(CppMetalDevice device, IGpuBuffer uniform)
    {
        device.WaitForIdle();
        using var other = device.Factory.CreateCommandList();
        using var wrapped = device.Factory.CreateCommandList();
        other.Begin();
        device.UpdateBuffer(uniform, 0, Enumerable.Repeat((byte)99, 64).ToArray());
        var refusal = Assert.Throws<MetalPresentationException>(wrapped.Begin);
        Assert.Equal(MetalPresentationRefusal.QueueBusy, refusal.Reason);
        Assert.Equal(device.Identity, refusal.SubjectHandle);
        other.End();
        device.Submit(other);
        wrapped.Begin();
        wrapped.End();
        device.Submit(wrapped);
    }

    [SupportedOSPlatform("macos")]
    static byte[] ReadDrawable(IGpuDevice device, IGpuFramebuffer framebuffer, IGpuBuffer buffer)
    {
        int rowBytes = checked((int)(framebuffer.Width * 4));
        byte[] pixels = ReadBuffer(device, buffer).Chunk((int)MetalWindowFrameFixture.ReadbackPitch)
            .SelectMany(row => row.Take(rowBytes)).ToArray();
        Assert.Equal(checked(rowBytes * (int)framebuffer.Height), pixels.Length);
        return pixels;
    }

    static byte[] ReadBuffer(IGpuDevice device, IGpuBuffer buffer)
    {
        var mapped = device.Map(buffer, GpuMapMode.Read);
        try
        {
            var bytes = new byte[buffer.SizeInBytes];
            Marshal.Copy(mapped.Data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { device.Unmap(buffer); }
    }
}

internal sealed class MetalWindowFixtureFactAttribute : FactAttribute
{
    internal static string? Fixture => Environment.GetEnvironmentVariable("KE_METAL_WINDOW_FIXTURE_LIBRARY");

    public MetalWindowFixtureFactAttribute()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("KE_GPU_TESTS") != "1" || Fixture is null)
            Skip = "Requires the Apple Metal window fixture build and KE_GPU_TESTS=1.";
    }
}

internal sealed class MetalWindowTraceFactAttribute : FactAttribute
{
    public MetalWindowTraceFactAttribute()
        => Skip = new MetalWindowFixtureFactAttribute().Skip
            ?? (Environment.GetEnvironmentVariable("MTL_CAPTURE_ENABLED") == "1" ? null
                : "Requires MTL_CAPTURE_ENABLED=1 at launch. The hosted Metal full suite runs it.");
}
