using System;

namespace KhaozEngine.Render2D;

public enum NativeImageBackendStatus { UnsupportedRid, LoadFailed, MissingExport, AbiMismatch }

public readonly record struct NativeImageBackendFailure(
    NativeImageBackendStatus Status, string RuntimeIdentifier, uint ExpectedAbi, uint? ActualAbi);

/// <summary>An image decode refusal from the selected native codec.</summary>
public sealed class ImageDecodeException : InvalidOperationException
{
    internal ImageDecodeException(ImageDecodeStatus status, string detail,
        NativeImageBackendFailure? backendFailure = null, ulong? requiredPeakBytes = null) : base(detail)
    {
        Status = status;
        BackendFailure = backendFailure;
        RequiredPeakBytes = requiredPeakBytes;
    }

    public ImageDecodeStatus Status { get; }
    public NativeImageBackendFailure? BackendFailure { get; }
    public ulong? RequiredPeakBytes { get; }
}
