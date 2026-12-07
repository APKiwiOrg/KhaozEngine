using System;

namespace KhaozEngine.Gpu.Metal;

public enum MetalPresentationRefusal
{
    DrawableUnavailable,
    StaleFrame,
    DeviceOwnedFramebuffer,
    QueueBusy,
    OwnerThreadRequired,
}

public sealed class MetalPresentationException(MetalPresentationRefusal reason, string command, string message)
    : InvalidOperationException(message)
{
    public MetalPresentationRefusal Reason { get; } = reason;
    public string Command { get; } = command;
    public GpuWindowKind WindowKind => GpuWindowKind.Cocoa;
    public ulong? SubjectHandle { get; init; }
    public ulong? RecordedSequence { get; init; }
    public ulong? CurrentSequence { get; init; }
}
