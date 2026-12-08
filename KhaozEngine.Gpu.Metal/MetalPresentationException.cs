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
    public GpuWindowKind WindowKind => GpuWindowKind.Cocoa;
    public ulong? SubjectHandle { get; init; }
    public ulong? RecordedSequence { get; init; }
    public ulong? CurrentSequence { get; init; }
    public string? NativeOperation { get; init; }
    public int? DeviceLossCode { get; init; }

    bool IGpuCloseOutcome.CloseInconclusive => Command == nameof(IDisposable.Dispose)
        && Reason is MetalPresentationRefusal.CloseInconclusive or MetalPresentationRefusal.QueueBusy;
}
