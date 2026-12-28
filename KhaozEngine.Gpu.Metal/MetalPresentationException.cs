using System;

namespace KhaozEngine.Gpu.Metal;

internal enum MetalPresentationRefusal
{
    DrawableUnavailable,
    StaleFrame,
    DeviceOwnedFramebuffer,
    QueueBusy,
    OwnerThreadRequired,
    CloseInconclusive,
}

internal sealed class MetalPresentationException(MetalPresentationRefusal reason, string command, string message)
    : InvalidOperationException(message), IGpuCloseOutcome
{
    public MetalPresentationRefusal Reason { get; } = reason;
    public string Command { get; } = command;
    public GpuWindowKind? WindowKind { get; init; } = GpuWindowKind.Cocoa;
    public ulong? SubjectHandle { get; init; }
    public ulong? RecordedSequence { get; init; }
    public ulong? CurrentSequence { get; init; }
    public string? NativeOperation { get; init; }
    public int? DeviceLossCode { get; init; }

    bool IGpuCloseOutcome.CloseInconclusive => Command is nameof(IDisposable.Dispose) or nameof(IGpuCloseDrain.DrainForClose)
        && Reason is MetalPresentationRefusal.CloseInconclusive or MetalPresentationRefusal.QueueBusy;

    // The device reaches these steps only after every submitted frame is done, and a lost device waits for no frame.
    bool IGpuCloseOutcome.MayHideWindow => DeviceLossCode is not null || NativeOperation is "CAMetalDrawable.retirement"
        or "setLayer:" or "setLayerContentsRedrawPolicy:" or "setWantsLayer:" or "detach_device";
}
