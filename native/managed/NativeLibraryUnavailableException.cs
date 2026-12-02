using System;

namespace KhaozEngine.Native.Interop;

internal enum NativeProbeStatus
{
    Ready,
    UnsupportedRid,
    LoadFailed,
    MissingExport,
    AbiMismatch,
}

internal readonly record struct NativeProbeResult(
    NativeProbeStatus Status, string RuntimeIdentifier, uint ExpectedAbi, uint? ActualAbi);

internal sealed class NativeLibraryUnavailableException(NativeProbeResult result)
    : InvalidOperationException($"Native runtime unavailable ({result.Status}) for {result.RuntimeIdentifier}.")
{
    internal NativeProbeStatus Reason => result.Status;
    internal string RuntimeIdentifier => result.RuntimeIdentifier;
    internal uint ExpectedAbi => result.ExpectedAbi;
    internal uint? ActualAbi => result.ActualAbi;
}
