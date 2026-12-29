using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_gpu_kind;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal static unsafe class CppMetalCall
{
    const GpuBackendKind Backend = GpuBackendKind.MetalNative;

    internal static bool IsLost(in khaoz_gpu_refusal refusal) => refusal.reason == (uint)KHAOZ_GPU_REASON_DEVICE_LOST;

    internal static void Check(int status, in khaoz_gpu_refusal refusal, string command,
        string? parameter = null, string kind = "device")
    {
        if (status == (int)KHAOZ_OK) return;
        throw Refusal(status, in refusal, command, NativeGpuApi.Message(command), parameter, kind);
    }

    internal static void CheckDestroy(int status, in khaoz_gpu_refusal refusal, bool windowed,
        out GpuDeviceCloseState? closeState)
    {
        closeState = null;
        try { Check(status, in refusal, nameof(IDisposable.Dispose)); }
        catch (Exception error) when (error is not IGpuCloseOutcome { CloseRefusal: not null }
            && refusal.reason != (uint)KHAOZ_GPU_REASON_STALE)
        {
            var reason = (khaoz_gpu_reason)refusal.reason is KHAOZ_GPU_REASON_DEVICE_STATE or KHAOZ_GPU_REASON_VALIDATION_REENTRY
                ? GpuCloseRefusal.DeviceBusy : GpuCloseRefusal.WorkPending;
            closeState = new(reason, false, windowed ? GpuWindowKind.Cocoa : null);
            throw;
        }
    }

    internal static Exception Refusal(int status, in khaoz_gpu_refusal refusal, string command, string message,
        string? parameter = null, string kind = "device")
    {
        if (NativeGpuRecordingRefusal.Translate(in refusal, Backend, command, message) is { } recording)
            return recording;

        return (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_OWNER => new GpuResourceOwnershipArgumentException(
                GpuResourceOwnershipRefusal.DifferentDevice, message, parameter)
            {
                ExpectedBackend = Backend,
                ResourceKind = ResourceKind(refusal.actual_kind, kind),
                Context = command,
                ResourceHandle = refusal.subject,
                ExpectedOwner = refusal.expected_owner,
                ActualOwner = refusal.actual_owner,
            },
            KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE or KHAOZ_GPU_REASON_WINDOW_FRAME_STALE
                or KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED or KHAOZ_GPU_REASON_WINDOW_QUEUE_BUSY
                or KHAOZ_GPU_REASON_WINDOW_THREAD or KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE
                => Presentation(in refusal, command, message),
            KHAOZ_GPU_REASON_STALE => Released(command, ResourceKind(refusal.expected_kind, kind), message),
            KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE => new MetalResourceUnsupportedException(
                MetalResourceUnsupportedRefusal.TextureFormatUsage, message)
            {
                Format = (GpuPixelFormat)refusal.invalid_value,
                Usage = (GpuTextureUsage)refusal.required_usage,
            },
            KHAOZ_GPU_REASON_STAGING => StagingRequired(parameter, message),
            KHAOZ_GPU_REASON_ALREADY_MAPPED => new GpuStagingMapStateException(GpuStagingMapRefusal.AlreadyMapped, message)
            {
                Backend = Backend,
                Command = command,
                ExistingMode = (GpuMapMode)refusal.existing_map_mode,
                RequestedMode = (GpuMapMode)refusal.requested_map_mode,
            },
            KHAOZ_GPU_REASON_USED_WHILE_MAPPED => new GpuStagingMapStateException(GpuStagingMapRefusal.UsedWhileMapped, message)
            {
                Backend = Backend,
                Command = command,
                ExistingMode = (GpuMapMode)refusal.existing_map_mode,
            },
            KHAOZ_GPU_REASON_NOT_MAPPED => new GpuStagingMapStateException(GpuStagingMapRefusal.NotMapped, message)
            { Backend = Backend, Command = command },
            KHAOZ_GPU_REASON_FENCE_BUSY => new MetalQueueException(MetalQueueRefusal.CompletionFenceArmed, command, message)
            { FenceHandle = refusal.subject },
            KHAOZ_GPU_REASON_DEVICE_LOST => DriverFailure(MetalQueueRefusal.DeviceLost, command, in refusal, message),
            KHAOZ_GPU_REASON_DRIVER => DriverFailure(MetalQueueRefusal.NativeCallFailed, command, in refusal, message),
            KHAOZ_GPU_REASON_DEVICE_STATE when refusal.expected_kind == (uint)KHAOZ_GPU_KIND_COMMANDS =>
                new MetalQueueException(MetalQueueRefusal.CommandBufferCapacity, command, message)
                { CommandListHandle = refusal.subject, CommandBufferLimit = refusal.limit },
            KHAOZ_GPU_REASON_DEVICE_STATE when refusal.expected_kind == (uint)KHAOZ_GPU_KIND_BUFFER =>
                new MetalFrameAccessException(command == nameof(IGpuDevice.Map) ? MetalFrameAccessFailure.WritableMapping
                    : MetalFrameAccessFailure.OverlappingWrite, refusal.subject, refusal.binding, refusal.invalid_value,
                    refusal.limit),
            KHAOZ_GPU_REASON_OVERLAP => new ArgumentException(message, parameter),
            _ => (khaoz_status_code)status switch
            {
                KHAOZ_ERROR_INVALID_ARGUMENT or KHAOZ_ERROR_WRONG_KIND => new ArgumentException(message, parameter),
                KHAOZ_ERROR_OUT_OF_MEMORY => new OutOfMemoryException(message),
                _ => new MetalQueueException(MetalQueueRefusal.DeviceState, command, message),
            },
        };
    }

    static Exception DriverFailure(MetalQueueRefusal reason, string command, in khaoz_gpu_refusal refusal, string message)
        => DriverFailure(reason, command, message, Marshal.PtrToStringUTF8((nint)refusal.driver_call), refusal.driver_result);

    static MetalPresentationException Presentation(in khaoz_gpu_refusal refusal, string command, string message)
    {
        var reason = (khaoz_gpu_reason)refusal.reason switch
        {
            KHAOZ_GPU_REASON_WINDOW_FRAME_UNAVAILABLE => MetalPresentationRefusal.DrawableUnavailable,
            KHAOZ_GPU_REASON_WINDOW_FRAME_STALE => MetalPresentationRefusal.StaleFrame,
            KHAOZ_GPU_REASON_WINDOW_FRAMEBUFFER_OWNED => MetalPresentationRefusal.DeviceOwnedFramebuffer,
            KHAOZ_GPU_REASON_WINDOW_THREAD => MetalPresentationRefusal.OwnerThreadRequired,
            KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE => MetalPresentationRefusal.CloseInconclusive,
            _ => MetalPresentationRefusal.QueueBusy,
        };
        string? operation = Marshal.PtrToStringUTF8((nint)refusal.driver_call);
        return new(reason, command, message)
        {
            CloseRefusal = command is nameof(IDisposable.Dispose) or nameof(IGpuCloseDrain.DrainForClose) ? reason switch
            {
                MetalPresentationRefusal.OwnerThreadRequired => GpuCloseRefusal.OwnerThreadRequired,
                MetalPresentationRefusal.QueueBusy => GpuCloseRefusal.DeviceBusy,
                MetalPresentationRefusal.CloseInconclusive when operation is "submission_admission" or "device_activity"
                    => GpuCloseRefusal.DeviceBusy,
                MetalPresentationRefusal.CloseInconclusive => GpuCloseRefusal.WorkPending,
                _ => null,
            } : null,
            SubjectHandle = refusal.subject == 0 ? null : refusal.subject,
            WindowKind = reason == MetalPresentationRefusal.CloseInconclusive && refusal.actual_kind == 0
                ? null : GpuWindowKind.Cocoa,
            RecordedSequence = reason == MetalPresentationRefusal.StaleFrame ? refusal.dynamic_offset.ring_base : null,
            CurrentSequence = reason == MetalPresentationRefusal.StaleFrame ? refusal.limit : null,
            NativeOperation = operation,
            DeviceLossCode = reason == MetalPresentationRefusal.CloseInconclusive && refusal.driver_result != 0
                ? refusal.driver_result : null,
        };
    }

    internal static Exception DriverFailure(MetalQueueRefusal reason, string command, string message,
        string? operation, int result)
    {
        const string timestampPrefix = "Timestamp.";
        if (reason == MetalQueueRefusal.NativeCallFailed && operation?.StartsWith(timestampPrefix, StringComparison.Ordinal) == true)
            return new MetalTimestampAdapterStateException(MetalTimestampAdapterRefusal.NativeTimestampResourceUnavailable, message)
            { ResourceKind = operation[timestampPrefix.Length..] };

        return new MetalQueueException(reason, command, message)
        {
            DriverCall = operation,
            DriverErrorCode = result == 0 ? null : result,
        };
    }

    internal static GpuResourceOwnershipDisposedException Released(string command, string kind, string message)
        => new(GpuResourceOwnershipRefusal.NativeHandleReleased, kind, message)
        { Context = command, ResourceKind = kind, NativeHandleKind = kind };

    internal static GpuStagingMapArgumentException StagingRequired(string? parameter, string message)
        => new(GpuStagingMapRefusal.StagingUsageRequired, message, parameter)
        { Backend = Backend, ResourceKind = "buffer", RequiredBufferUsage = GpuBufferUsage.Staging };

    static string ResourceKind(uint kind, string fallback) => (khaoz_gpu_kind)kind switch
    {
        KHAOZ_GPU_KIND_DEVICE => "device",
        KHAOZ_GPU_KIND_BUFFER => "buffer",
        KHAOZ_GPU_KIND_COMMANDS => "command list",
        KHAOZ_GPU_KIND_FENCE => "fence",
        KHAOZ_GPU_KIND_COMPUTE_PROGRAM => "compute shader",
        KHAOZ_GPU_KIND_COMPUTE_PIPELINE => "compute pipeline",
        _ => fallback,
    };
}
