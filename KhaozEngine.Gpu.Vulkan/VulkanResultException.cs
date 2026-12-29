using System;

namespace KhaozEngine.Gpu.Vulkan;

/// <summary>A structured VulkanResult refusal.</summary>
public sealed class VulkanResultException : InvalidOperationException, IGpuCloseOutcome
{
    /// <summary>Creates a refusal with its required reason and existing diagnostic data.</summary>
    public VulkanResultException(VulkanResultRefusal reason, string message) : this(reason, message, null)
    {
    }

    internal VulkanResultException(VulkanResultRefusal reason, string message, Exception? cause) : base(message, cause)
    {
        Reason = reason;
    }

    /// <summary>The rule that refused the operation.</summary>
    public VulkanResultRefusal Reason { get; }

    internal GpuCloseRefusal? CloseRefusal { get; init; }

    GpuCloseRefusal? IGpuCloseOutcome.CloseRefusal => CloseRefusal;

    /// <summary>Call associated with the refused operation, when applicable.</summary>
    public string? Call { get; init; }

    /// <summary>ResultCode associated with the refused operation, when applicable.</summary>
    public int? ResultCode { get; init; }

    /// <summary>ResultToken associated with the refused operation, when applicable.</summary>
    public string? ResultToken { get; init; }

    /// <summary>The completion fence handle associated with a fence reuse refusal.</summary>
    public ulong? FenceHandle { get; init; }

    /// <summary>The device handle when it may still be live after an inconclusive presentation close.</summary>
    public ulong? DeviceHandle { get; init; }

    /// <summary>The window system still held after an inconclusive presentation close.</summary>
    public GpuWindowKind? WindowKind { get; init; }
}
