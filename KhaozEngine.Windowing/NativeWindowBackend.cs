using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Windowing;

internal static class NativeWindowBackend
{
    internal static NativeWindowException Unavailable(NativeLibraryUnavailableException error) =>
        new(new NativeWindowBackendFailure(error.Reason switch
        {
            NativeProbeStatus.UnsupportedRid => NativeWindowBackendStatus.UnsupportedRid,
            NativeProbeStatus.MissingExport => NativeWindowBackendStatus.MissingExport,
            NativeProbeStatus.AbiMismatch => NativeWindowBackendStatus.AbiMismatch,
            _ => NativeWindowBackendStatus.LoadFailed,
        }, error.RuntimeIdentifier, error.ExpectedAbi, error.ActualAbi), error.Message, error);

    internal static NativeWindowException MissingExport(EntryPointNotFoundException error, string message)
    {
        NativeProbeResult library = NativeLibraryGate.Probe();
        return new(new NativeWindowBackendFailure(NativeWindowBackendStatus.MissingExport,
            library.RuntimeIdentifier, library.ExpectedAbi, library.ActualAbi), message, error);
    }
}
