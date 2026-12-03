using System;

namespace KhaozEngine.Audio;

/// <summary>Identifies a refusal from the native audio provider.</summary>
public enum NativeAudioFailureReason
{
    DeviceUnavailable,
    UnsupportedRuntime,
    RuntimeLoadFailed,
    MissingExport,
    AbiMismatch,
    ContextCreationFailed,
}

/// <summary>Reports a native audio startup refusal with its runtime and ABI identifiers.</summary>
public sealed class NativeAudioException : InvalidOperationException
{
    internal NativeAudioException(NativeAudioFailureReason reason, string rid, uint expected, uint? actual,
        string detail, Exception? inner = null)
        : base($"Native audio for {rid} (expected ABI {expected}, found {actual?.ToString() ?? "unknown"}). {detail}", inner)
    {
        Reason = reason;
        RuntimeIdentifier = rid;
        ExpectedAbi = expected;
        ActualAbi = actual;
    }

    public NativeAudioFailureReason Reason { get; }
    public string RuntimeIdentifier { get; }
    public uint ExpectedAbi { get; }
    public uint? ActualAbi { get; }
}
