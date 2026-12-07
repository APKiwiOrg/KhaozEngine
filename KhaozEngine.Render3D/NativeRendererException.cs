using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

/// <summary>Why a native renderer operation was refused.</summary>
public enum NativeRendererRefusal
{
    FeatureUnported = 1,
    ProviderNotNative,
    PacketMalformed,
    DeviceUnavailable,
    DescriptorSize,
    DescriptorVersion,
    DeviceTokenStale,
    DeviceTokenKind,
    RendererTokenStale,
    RendererTokenKind,
    WrongThread,
    OutputRequired,
    OutOfMemory,
    NativeFailure,
    NativeLibraryUnavailable,
    HostTokenUnavailable,
    FrameNotPrepared,
    GoldenBakeRequiresManaged,
    DescriptorBackend,
    ResourceRetirement,
    ProgramMalformed,
    ProgramDuplicate,
    ProgramUnknown,
    ProgramCreation,
    ProgramBackendMismatch,
    ProgramHostAllocation,
}

/// <summary>A feature identified by a native renderer refusal.</summary>
public enum NativeRendererFeature : uint
{
    FrameRecording = 1,
    RigidDraws,
    Background,
    PostChain,
}

/// <summary>A native renderer operation whose refusal can be inspected without parsing its message.</summary>
public sealed class NativeRendererException : InvalidOperationException
{
    internal NativeRendererException(NativeRendererRefusal reason, string message, Exception? inner = null)
        : base(message, inner) => Reason = reason;

    public NativeRendererRefusal Reason { get; }
    public GpuBackendKind? Backend { get; internal init; }
    public NativeRendererFeature? Feature { get; internal init; }
    public ulong DeviceToken { get; internal init; }
    public ulong RendererToken { get; internal init; }
    public uint? DescriptorValue { get; internal init; }
    public int? NativeStatus { get; internal init; }
    public uint? NativeReasonCode { get; internal init; }
    public uint? PacketBlockIndex { get; internal init; }
    public uint? PacketBlockKind { get; internal init; }
    public ulong? Expected { get; internal init; }
    public ulong? Actual { get; internal init; }
    public string? HostParameter { get; internal init; }
    public uint? ProgramIndex { get; internal init; }
    public string? ProgramId { get; internal init; }
    public string? ProgramVariant { get; internal init; }
}
