using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class MetalWindowCaptureGpuTests
{
    [MetalWindowFixtureFact]
    public Task ControlCopiesThePresentedFrame() => MetalCandidateWindowFrameGpuTests.Run("capture-control");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateCopiesThePresentedFrame() => MetalCandidateWindowFrameGpuTests.Run("capture-candidate");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateRejectsThePreviousRecordingWhenTheNextDrawableIsCopyable()
        => MetalCandidateWindowFrameGpuTests.Run("capture-stale");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateRetainsAnUnpresentedCaptureThroughClose()
        => MetalCandidateWindowFrameGpuTests.Run("capture-close");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateObservesRecycledDrawableUsageAcrossCaptureRequests()
        => MetalCandidateWindowFrameGpuTests.Run("capture-recycle");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceStartsAndStopsAfterPresent()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceConsumesAnArmSetDuringPresent()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-reentrant-arm");

    [MetalWindowTraceFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceIncludesTheSplitRecordingBegunDuringPresent()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-worker");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceAllowsOffscreenRecordingWithoutAnArm()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-unarmed");

    [MetalWindowTraceFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceAdmitsAWorkerBufferAfterCaptureStarts()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-admission");

    [MetalWindowFixtureFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceRejectsAMalformedArmBeforePresent()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-header");

    [MetalWindowTraceFact]
    [Trait("Category", "MetalWindowQualification")]
    public Task CandidateTraceDefersAnArmWhileAnEncodedBufferIsUnsubmitted()
        => MetalCandidateWindowFrameGpuTests.Run("capture-trace-encoded");

    [SupportedOSPlatform("macos")]
    internal static void RunScenario(MetalWindowFrameFixture host, string scenario)
    {
        switch (scenario)
        {
            case "capture-control":
                host.Layer.Retain();
                var size = new MetalDrawableSize(MetalWindowFrameFixture.Width, MetalWindowFrameFixture.Height);
                using (var device = MetalGpuDevice.CreateForHost(new MetalSwapchainHost(host.Layer, size),
                    syncToVerticalBlank: false).Device)
                    VerifyCopy(device, host);
                break;
            case "capture-candidate":
                using (var device = host.Open(vsync: false))
                    VerifyCopy(device, host);
                break;
            case "capture-stale": VerifyStale(host); break;
            case "capture-close": VerifyClose(host); break;
            case "capture-recycle": VerifyRecycled(host); break;
            case "capture-trace": VerifyTrace(host); break;
            case "capture-trace-reentrant-arm": VerifyReentrantArm(host); break;
            case "capture-trace-worker": VerifyOverlappingTrace(host); break;
            case "capture-trace-unarmed": VerifyUnarmedTrace(host); break;
            case "capture-trace-admission": VerifyTraceAdmission(host); break;
            case "capture-trace-header": VerifyTraceArmHeader(host); break;
            case "capture-trace-encoded": VerifyUnsubmittedTrace(host); break;
            default: throw new ArgumentException("Unknown Metal frame fixture scenario.", nameof(scenario));
        }
    }

    [SupportedOSPlatform("macos")]
    static void VerifyRecycled(MetalWindowFrameFixture host)
    {
        VerifyRecycledDirection(host, originallyCopyable: false);
        using var readableHost = new MetalWindowFrameFixture();
        VerifyRecycledDirection(readableHost, originallyCopyable: true);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyRecycledDirection(MetalWindowFrameFixture host, bool originallyCopyable)
    {
        using var device = originallyCopyable ? host.Open(split: true) : host.Open();
        var initial = device.ReadPresentation();
        var frame = device.SwapchainFramebuffer!;
        using var commands = device.Factory.CreateCommandList();
        host.HoldDrawableForReuse();

        bool requestedCopyable = !originallyCopyable;
        RequestCopySource(device, requestedCopyable);
        var requested = device.ReadPresentation();
        Assert.Equal(initial.generation, requested.generation);
        Assert.Equal(initial.acquisitions, requested.acquisitions);
        Assert.Equal(!originallyCopyable, host.Layer.FramebufferOnly());
        Assert.Equal(requestedCopyable,
            HasFlag(requested, khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_CAPTURE_REQUESTED));
        device.Present();
        Assert.Equal(!requestedCopyable, host.Layer.FramebufferOnly());
        Assert.NotEqual(initial.generation, device.ReadPresentation().generation);

        BeginClear(commands, frame, new Color(0, 0, 1));
        var recycled = device.ReadPresentation();
        Assert.True(HasFlag(recycled, khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_DRAWABLE));
        Assert.Equal(originallyCopyable,
            HasFlag(recycled, khaoz_gpu_presentation_flag.KHAOZ_GPU_PRESENTATION_CAPTURE_ENABLED));
        commands.End();
        device.Submit(commands);
        device.Present();
        host.WaitForPresentBuffer(device);
    }

    static bool HasFlag(khaoz_gpu_presentation_snapshot snapshot, khaoz_gpu_presentation_flag flag)
        => (snapshot.flags & (uint)flag) != 0;

    static unsafe void RequestCopySource(CppMetalDevice device, bool requested)
    {
        var config = new khaoz_gpu_presentation_config
        {
            size = (uint)sizeof(khaoz_gpu_presentation_config),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
            fields = (uint)khaoz_gpu_presentation_field.KHAOZ_GPU_PRESENTATION_FIELD_CAPTURE,
            capture = requested ? 1u : 0u,
        };
        khaoz_gpu_refusal refusal;
        CppMetalCall.Check(KhaozNative.khaoz_gpu_device_configure_presentation(device.Identity, &config, &refusal),
            in refusal, nameof(IGpuSwapchainCapture.SwapchainCopySourceRequested));
    }

    [SupportedOSPlatform("macos")]
    static void VerifyCopy(IGpuDevice device, MetalWindowFrameFixture host)
    {
        var layer = host.Layer;
        var candidate = device as CppMetalDevice;
        var capture = Assert.IsAssignableFrom<IGpuSwapchainCapture>(device);
        var frame = Assert.IsAssignableFrom<IGpuFramebuffer>(device.SwapchainFramebuffer);
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        Assert.True(capture.SwapchainCopySupported);
        Assert.False(capture.SwapchainCopySourceRequested);
        Assert.False(capture.SwapchainCopyable);
        BeginClear(commands, frame, new Color(0, 0, 1));
        nuint previousDrawable = host.AcquiredDrawableTexture();
        Assert.NotEqual(0u, previousDrawable);
        capture.SwapchainCopySourceRequested = true;
        Assert.True(capture.SwapchainCopySourceRequested);
        Assert.True(layer.FramebufferOnly());
        Assert.Equal(GpuSwapchainCopyRefusal.SwapchainNotCopyable,
            Assert.Throws<GpuSwapchainCopyStateException>(() => capture.CopySwapchainColor(commands, target)).Reason);
        host.SupplyReadableDrawable();
        commands.End();
        device.Submit(commands);
        device.Present();
        Assert.False(layer.FramebufferOnly());
        Assert.False(capture.SwapchainCopyable);

        BeginClear(commands, frame, new Color(1, 0, 0));
        Assert.NotEqual(previousDrawable, host.AcquiredDrawableTexture());
        Assert.True(capture.SwapchainCopyable);
        VerifyRefusals(device, capture, commands, target);
        capture.CopySwapchainColor(commands, target);
        var recorded = candidate is null ? default : host.RecordedDrawable(candidate, commands);
        using var hold = candidate is null ? null : host.HoldCommands(candidate, commands);
        commands.End();
        device.Submit(commands, fence);
        device.ResizeSwapchain(48, 36);
        device.Present();
        if (candidate is not null)
        {
            Assert.Equal(recorded, host.ScheduledPresent());
            Assert.False(fence.Signaled);
        }
        hold?.Dispose();
        device.WaitForIdle();
        Assert.True(fence.Signaled);
        Assert.Equal(48u, frame.Width);
        Assert.False(capture.SwapchainCopyable);
        AssertPixels(device, target);
    }

    static void VerifyRefusals(IGpuDevice device, IGpuSwapchainCapture capture,
        IGpuCommandList bound, IGpuTexture target)
    {
        using var unbound = device.Factory.CreateCommandList();
        unbound.Begin();
        var missing = Assert.Throws<GpuSwapchainCopyStateException>(() => capture.CopySwapchainColor(unbound, target));
        Assert.Equal(GpuSwapchainCopyRefusal.SwapchainNotBound, missing.Reason);
        Assert.Equal(nameof(IGpuSwapchainCapture.CopySwapchainColor), missing.Command);
        unbound.End();

        using var wrong = Staging(device, target.Width - 1);
        var mismatch = Assert.Throws<GpuSwapchainCopyArgumentException>(() => capture.CopySwapchainColor(bound, wrong));
        Assert.Equal(GpuSwapchainCopyRefusal.DestinationShapeMismatch, mismatch.Reason);
        Assert.Equal(target.Width, mismatch.SourceWidth);
        Assert.Equal(target.Height, mismatch.SourceHeight);
        Assert.Equal(target.Format, mismatch.SourceFormat);
        Assert.Equal(wrong.Width, mismatch.DestinationWidth);
        Assert.Equal(wrong.Height, mismatch.DestinationHeight);
        Assert.Equal(wrong.Format, mismatch.DestinationFormat);
        Assert.Equal(wrong.MipLevels, mismatch.DestinationMipLevels);
        Assert.Equal(wrong.SampleCount, mismatch.DestinationSampleCount);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyStale(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true);
        var capture = Assert.IsAssignableFrom<IGpuSwapchainCapture>(device);
        var frame = device.SwapchainFramebuffer!;
        using var target = Staging(device);
        using var stale = device.Factory.CreateCommandList();
        using var writer = device.Factory.CreateCommandList();
        using var copy = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        BeginClear(writer, frame, new Color(0, 0, 1));
        BeginClear(stale, frame, new Color(0, 1, 0));
        writer.End();
        device.Submit(writer);
        device.Present();
        host.WaitForPresentBuffer(device);

        BeginClear(writer, frame, new Color(1, 0, 0));
        Assert.True(capture.SwapchainCopyable);
        Assert.Equal(GpuSwapchainCopyRefusal.SwapchainNotBound,
            Assert.Throws<GpuSwapchainCopyStateException>(() => capture.CopySwapchainColor(stale, target)).Reason);
        writer.End();
        device.Submit(writer);
        copy.Begin();
        copy.SetFramebuffer(frame);
        capture.CopySwapchainColor(copy, target);
        copy.End();
        device.Submit(copy, fence);
        device.Present();
        Assert.Equal(host.FenceValue(device, fence), host.Receipt(device).Writer);
        device.WaitForIdle();
        AssertPixels(device, target);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyClose(MetalWindowFrameFixture host)
    {
        using var device = host.Open(split: true);
        var capture = Assert.IsAssignableFrom<IGpuSwapchainCapture>(device);
        using var target = Staging(device);
        using var commands = device.Factory.CreateCommandList();
        BeginClear(commands, device.SwapchainFramebuffer!, new Color(1, 0, 0));
        capture.CopySwapchainColor(commands, target);
        using var hold = host.HoldCommands(device, commands);
        commands.End();
        device.Submit(commands);
        var pending = Assert.Throws<MetalPresentationException>(device.Dispose);
        Assert.Equal(MetalPresentationRefusal.CloseInconclusive, pending.Reason);
        Assert.Equal(device.Identity, pending.SubjectHandle);
        Assert.Equal("MTLCommandBuffer.renderCompletion", pending.NativeOperation);
        hold.Dispose();
        device.Dispose();
        using var reopened = host.Open();
        Assert.True(host.Layer.FramebufferOnly());
        Assert.NotNull(reopened.SwapchainFramebuffer);
    }

    [SupportedOSPlatform("macos")]
    static void VerifyTrace(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        using var staging = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        using var destination = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        RunTraceCase((path, enabled) =>
        {
            GpuFrameCapture.ArmNext(path);
            BeginClear(commands, device.SwapchainFramebuffer!, new Color(0, 0, 1));
            commands.End();
            device.Submit(commands);
            Assert.True(GpuFrameCapture.IsArmed);
            device.Present();
            Assert.False(GpuFrameCapture.IsArmed);
            Assert.False(host.TraceActiveAtPresent());
            Assert.Equal(enabled, TraceActive());
            device.Present();
            Assert.Equal(enabled, TraceActive());

            commands.Begin();
            commands.CopyBuffer(staging, 0, destination, 0, 16);
            commands.SetFramebuffer(device.SwapchainFramebuffer!);
            commands.ClearColorTarget(0, new Color(1, 0, 0));
            commands.End();
            device.Submit(commands);
            Assert.Equal(enabled, TraceActive());
            string next = path + ".next.gputrace";
            if (enabled) GpuFrameCapture.ArmNext(next);
            device.Present();
            Assert.Equal(enabled, host.TraceActiveAtPresent());
            Assert.False(TraceActive());
            Assert.Equal(enabled, Directory.Exists(path) || File.Exists(path));
            if (enabled)
            {
                Assert.True(GpuFrameCapture.TryConsume(out string remaining));
                Assert.Equal(next, remaining);
            }
        });
        RunTraceCase((path, enabled) =>
        {
            GpuFrameCapture.ArmNext(path);
            device.Present();
            device.Present();
            Assert.Equal(enabled, TraceActive());
            device.Dispose();
            Assert.False(TraceActive());
        });
    }

    [SupportedOSPlatform("macos")]
    static void VerifyReentrantArm(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        RunTraceCase((path, enabled) =>
        {
            BeginClear(commands, device.SwapchainFramebuffer!, new Color(0, 0, 1));
            commands.End();
            device.Submit(commands);
            host.PresentWithCallback(device, () =>
            {
                GpuFrameCapture.ArmNext(path);
                var busy = Assert.Throws<MetalPresentationException>(device.Present);
                Assert.Equal(MetalPresentationRefusal.QueueBusy, busy.Reason);
                Assert.Equal(device.Identity, busy.SubjectHandle);
                Assert.True(GpuFrameCapture.IsArmed);
            });
            Assert.False(host.TraceActiveAtPresent());
            Assert.False(GpuFrameCapture.IsArmed);
            Assert.Equal(enabled, TraceActive());

            BeginClear(commands, device.SwapchainFramebuffer!, new Color(1, 0, 0));
            commands.End();
            device.Submit(commands);
            device.Present();
            Assert.Equal(enabled, host.TraceActiveAtPresent());
            Assert.False(TraceActive());
            Assert.Equal(enabled, Directory.Exists(path) || File.Exists(path));
        });
    }

    [SupportedOSPlatform("macos")]
    static void VerifyOverlappingTrace(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var first = device.Factory.CreateCommandList();
        using var next = device.Factory.CreateCommandList();
        using var source = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        using var destination = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        RunTraceCase((path, _) =>
        {
            GpuFrameCapture.ArmNext(path);
            BeginClear(first, device.SwapchainFramebuffer!, new Color(0, 0, 1));
            first.End();
            device.Submit(first);
            nuint beforeTrace = 0;
            host.PresentWithCallback(device, () => beforeTrace = Task.Run(() =>
            {
                next.Begin();
                return host.RecordingBuffer(device, next);
            }).GetAwaiter().GetResult());
            Assert.True(TraceActive());

            next.CopyBuffer(source, 0, destination, 0, 16);
            nuint prefix = host.RecordingBuffer(device, next);
            Assert.NotEqual(0u, prefix);
            next.SetFramebuffer(device.SwapchainFramebuffer!);
            next.ClearColorTarget(0, new Color(1, 0, 0));
            nuint tail = host.RecordingBuffer(device, next);
            Assert.NotEqual(0u, tail);
            Assert.NotEqual(prefix, tail);
            next.End();
            device.Submit(next);
            device.Present();
            Assert.True(host.TraceActiveAtPresent());
            Assert.False(TraceActive());
            Assert.True(Directory.Exists(path) || File.Exists(path));
            Assert.NotEqual(beforeTrace, prefix);
            Assert.NotEqual(beforeTrace, tail);
        });
    }

    [SupportedOSPlatform("macos")]
    static void VerifyUnarmedTrace(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        using var source = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        using var destination = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        commands.Begin();

        Exception? workerFailure = null;
        bool HasArm()
        {
            workerFailure = TryWorkerCopy(commands, source, destination);
            return false;
        }
        var (status, refusal) = PresentTrace(device, HasArm, static () => 0);
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, status);
        Assert.Equal(0u, refusal.reason);
        Assert.Null(workerFailure);
        Assert.NotEqual(0u, host.RecordingBuffer(device, commands));
        commands.End();
        using var fence = device.Factory.CreateFence();
        device.Submit(commands, fence);
        device.WaitForIdle();
        Assert.True(fence.Signaled);
        Assert.False(TraceActive());
    }

    [SupportedOSPlatform("macos")]
    static void VerifyTraceAdmission(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        using var source = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        using var destination = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        RunTraceCase((path, _) =>
        {
            commands.Begin();
            Exception? workerFailure = null;
            nint utf8 = Marshal.StringToCoTaskMemUTF8(path);
            nint TakeArm()
            {
                workerFailure = TryWorkerCopy(commands, source, destination);
                return utf8;
            }
            try
            {
                var (status, refusal) = PresentTrace(device, static () => true, TakeArm);
                Assert.Equal((int)khaoz_status_code.KHAOZ_OK, status);
                Assert.Equal(0u, refusal.reason);
            }
            finally { Marshal.FreeCoTaskMem(utf8); }

            var busy = Assert.IsType<MetalPresentationException>(workerFailure);
            Assert.Equal(MetalPresentationRefusal.QueueBusy, busy.Reason);
            Assert.Equal(device.Identity, busy.SubjectHandle);
            Assert.Equal(0u, host.RecordingBuffer(device, commands));

            var (capturing, buffer) = Task.Run(() =>
            {
                commands.CopyBuffer(source, 0, destination, 0, 16);
                return (TraceActive(), host.RecordingBuffer(device, commands));
            }).GetAwaiter().GetResult();
            Assert.True(capturing);
            Assert.NotEqual(0u, buffer);

            commands.End();
            using var fence = device.Factory.CreateFence();
            device.Submit(commands, fence);
            device.Present();
            Assert.True(fence.Signaled);
            Assert.False(TraceActive());
            Assert.True(Directory.Exists(path) || File.Exists(path));
        });
    }

    [SupportedOSPlatform("macos")]
    static void VerifyTraceArmHeader(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        BeginClear(commands, device.SwapchainFramebuffer!, new Color(0, 0, 1));
        commands.End();
        device.Submit(commands);
        var before = host.ScheduledPresent();
        bool touched = false;
        bool HasArm()
        {
            touched = true;
            return true;
        }
        nint TakeArm()
        {
            touched = true;
            return 0;
        }
        (uint? Size, uint Version)[] badHeaders =
        [
            (sizeof(uint), KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION),
            (null, uint.MaxValue),
        ];
        foreach (var (size, version) in badHeaders)
        {
            var (status, refusal) = PresentTrace(device, HasArm, TakeArm, size, version);
            Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT, status);
            Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DESCRIPTOR, refusal.reason);
            Assert.Equal(device.Identity, refusal.subject);
        }
        var missingClaim = PresentTrace(device, HasArm, null);
        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT, missingClaim.Status);
        Assert.Equal((uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_INVALID_ARGUMENT, missingClaim.Refusal.reason);
        Assert.Equal(device.Identity, missingClaim.Refusal.subject);
        Assert.False(touched);
        Assert.Equal(before, host.ScheduledPresent());

        var valid = PresentTrace(device, HasArm, TakeArm);
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, valid.Status);
        Assert.NotEqual(before, host.ScheduledPresent());
        Assert.True(touched);
    }

    static Exception? TryWorkerCopy(IGpuCommandList commands, IGpuBuffer source, IGpuBuffer destination)
        => Task.Run(() => Record.Exception(() => commands.CopyBuffer(source, 0, destination, 0, 16)))
            .GetAwaiter().GetResult();

    static unsafe (int Status, khaoz_gpu_refusal Refusal) PresentTrace(CppMetalDevice device, Func<bool> hasArm,
        Func<nint>? takeArm, uint? size = null, uint version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION)
    {
        var callbacks = GCHandle.Alloc((hasArm, takeArm));
        try
        {
            khaoz_gpu_trace_arm_desc arm = new()
            {
                size = size ?? (uint)sizeof(khaoz_gpu_trace_arm_desc),
                version = version,
                has_arm = &HasTestTraceArm,
                take_arm = takeArm is not null ? &TakeTestTraceArm : null,
                context = (void*)GCHandle.ToIntPtr(callbacks),
            };
            khaoz_gpu_refusal refusal;
            int status = KhaozNative.khaoz_gpu_device_frame_boundary_with_trace(device.Identity, &arm, &refusal);
            return (status, refusal);
        }
        finally { callbacks.Free(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static unsafe uint HasTestTraceArm(void* context)
        => ((ValueTuple<Func<bool>, Func<nint>?>)GCHandle.FromIntPtr((nint)context).Target!).Item1() ? 1u : 0u;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static unsafe sbyte* TakeTestTraceArm(void* context)
        => (sbyte*)((ValueTuple<Func<bool>, Func<nint>?>)GCHandle.FromIntPtr((nint)context).Target!).Item2!();

    [SupportedOSPlatform("macos")]
    static void VerifyUnsubmittedTrace(MetalWindowFrameFixture host)
    {
        using var device = host.Open();
        using var commands = device.Factory.CreateCommandList();
        using var unsubmitted = device.Factory.CreateCommandList();
        using var source = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        using var destination = device.Factory.CreateBuffer(new GpuBufferDescription(16, GpuBufferUsage.Staging));
        RunTraceCase((path, _) =>
        {
            BeginClear(commands, device.SwapchainFramebuffer!, new Color(0, 0, 1));
            commands.End();
            device.Submit(commands);
            unsubmitted.Begin();
            unsubmitted.CopyBuffer(source, 0, destination, 0, 16);
            GpuFrameCapture.ArmNext(path);
            device.Present();
            Assert.True(GpuFrameCapture.IsArmed);
            Assert.False(TraceActive());

            unsubmitted.SetFramebuffer(device.SwapchainFramebuffer!);
            unsubmitted.ClearColorTarget(0, new Color(0, 1, 0));
            unsubmitted.End();
            device.Submit(unsubmitted);
            device.Present();
            Assert.False(GpuFrameCapture.IsArmed);
            Assert.True(TraceActive());
            BeginClear(commands, device.SwapchainFramebuffer!, new Color(1, 0, 0));
            commands.End();
            device.Submit(commands);
            device.Present();
            Assert.False(TraceActive());
            Assert.True(Directory.Exists(path) || File.Exists(path));
        });
    }

    [SupportedOSPlatform("macos")]
    static void RunTraceCase(Action<string, bool> verify)
    {
        string path = Path.Combine(Path.GetTempPath(), $"ke-candidate-{Guid.NewGuid():N}.gputrace");
        try
        {
            bool enabled = MetalFrameCapture.CaptureIsEnabledForThisProcess();
            if (Environment.GetEnvironmentVariable("MTL_CAPTURE_ENABLED") == "1") Assert.True(enabled);
            verify(path, enabled);
        }
        finally
        {
            GpuFrameCapture.TryConsume(out _);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
    }

    [SupportedOSPlatform("macos")]
    static bool TraceActive()
    {
        nint manager = ObjCMsgSend.Send(ObjCRuntime.ClassNamed("MTLCaptureManager"),
            ObjCRuntime.Sel("sharedCaptureManager"));
        return ObjCMsgSend.SendBool(manager, ObjCRuntime.Sel("isCapturing")) != 0;
    }

    static void BeginClear(IGpuCommandList commands, IGpuFramebuffer frame, Color color)
    {
        commands.Begin();
        commands.SetFramebuffer(frame);
        commands.ClearColorTarget(0, color);
    }

    static IGpuTexture Staging(IGpuDevice device, uint? width = null)
    {
        var frame = device.SwapchainFramebuffer!;
        return device.Factory.CreateTexture(GpuTextureDescription.Texture2D(width ?? frame.Width, frame.Height,
            frame.Outputs.Colour[0], GpuTextureUsage.Staging));
    }

    static void AssertPixels(IGpuDevice device, IGpuTexture target)
    {
        byte[] red = target.Format == GpuPixelFormat.B8G8R8A8UNorm ? [0, 0, 255, 255] : [255, 0, 0, 255];
        int rowBytes = checked((int)target.Width * 4);
        Assert.True(rowBytes > 0 && target.Height > 0);
        var mapped = device.Map(target, GpuMapMode.Read);
        try
        {
            var row = new byte[rowBytes];
            for (int y = 0; y < target.Height; y++)
            {
                Marshal.Copy(mapped.Data + checked(y * (int)mapped.RowPitch), row, 0, row.Length);
                Assert.All(row.Chunk(4), pixel => Assert.Equal(red, pixel));
            }
        }
        finally { device.Unmap(target); }
    }
}
