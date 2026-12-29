using System;

namespace KhaozEngine.Gpu.Metal;

/// <summary>Why the native Metal queue refused work.</summary>
public enum MetalQueueRefusal
{
    /// <summary>A submission attempted to arm a fence that has a target.</summary>
    CompletionFenceArmed,
    /// <summary>A command buffer failed and the queue can no longer accept driver work.</summary>
    DeviceLost,
    /// <summary>A Metal entry point failed to return a required object.</summary>
    NativeCallFailed,
    /// <summary>Every command-buffer slot is occupied.</summary>
    CommandBufferCapacity,
    /// <summary>The queue could not admit the requested operation.</summary>
    DeviceState,
}

/// <summary>A structured refusal from the native Metal queue.</summary>
public sealed class MetalQueueException : InvalidOperationException, IGpuCloseOutcome
{
    internal MetalQueueException(MetalQueueRefusal reason, string command, string message) : base(message)
        => (Reason, Command) = (reason, command);

    GpuCloseRefusal? IGpuCloseOutcome.CloseRefusal => null;

    /// <summary>The queue refusal.</summary>
    public MetalQueueRefusal Reason { get; }
    /// <summary>The operation that observed the refusal.</summary>
    public string Command { get; }
    /// <summary>The completion fence that could not be armed.</summary>
    public ulong? FenceHandle { get; internal init; }
    /// <summary>The list that could not acquire a command buffer.</summary>
    public ulong? CommandListHandle { get; internal init; }
    /// <summary>The command-buffer capacity of the queue.</summary>
    public ulong? CommandBufferLimit { get; internal init; }
    /// <summary>The Metal entry point that reported the error.</summary>
    public string? DriverCall { get; internal init; }
    /// <summary>The error code reported by the Metal command buffer.</summary>
    public int? DriverErrorCode { get; internal init; }
}
