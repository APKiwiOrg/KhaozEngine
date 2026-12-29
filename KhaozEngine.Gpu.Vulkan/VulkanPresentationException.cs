using System;

namespace KhaozEngine.Gpu.Vulkan;

public enum VulkanPresentationRefusal
{
    FrameUnavailable,
    StaleFrame,
    DeviceOwnedFramebuffer,
    WindowCallInProgress,
    WindowOwnerThreadRequired,
}

public sealed class VulkanPresentationException(VulkanPresentationRefusal reason, string message)
    : InvalidOperationException(message), IGpuCloseOutcome
{
    internal GpuCloseRefusal? CloseRefusal { get; init; }

    GpuCloseRefusal? IGpuCloseOutcome.CloseRefusal => CloseRefusal;

    public VulkanPresentationRefusal Reason { get; } = reason;
    public string? Command { get; init; }
    public ulong? SubjectHandle { get; init; }
    public ulong? RecordedSequence { get; init; }
    public ulong? CurrentSequence { get; init; }
    public GpuWindowKind? WindowKind { get; init; }
}
