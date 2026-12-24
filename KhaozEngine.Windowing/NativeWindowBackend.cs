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
        }, error.RuntimeIdentifier, error.ExpectedAbi, error.ActualAbi),
            $"{error.Message} {(error.Reason == NativeProbeStatus.UnsupportedRid
                ? "No khaoz_native ships for this platform."
                : "The window needs khaoz_native from the same engine version.")}", error);
}
