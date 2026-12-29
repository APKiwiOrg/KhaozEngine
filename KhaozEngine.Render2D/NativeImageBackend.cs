using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render2D;

internal static unsafe class NativeImageBackend
{
    internal static khaoz_image_info NewInfo() => new()
    {
        struct_size = (uint)sizeof(khaoz_image_info),
        version = KhaozNative.KHAOZ_IMAGE_RECORD_VERSION,
    };

    internal static bool RequireExports(string probe, string decode)
    {
        nint handle;
        try { handle = NativeLibraryGate.Require(); }
        catch (NativeLibraryUnavailableException ex) { throw BackendUnavailable(ex); }

        if (NativeLibrary.TryGetExport(handle, probe, out _) &&
            NativeLibrary.TryGetExport(handle, decode, out _))
            return true;

        throw BackendUnavailable(MissingExport());
    }

    internal static NativeImageBackendFailure MissingExport()
    {
        NativeProbeResult library = NativeLibraryGate.Probe();
        return new(NativeImageBackendStatus.MissingExport, library.RuntimeIdentifier, library.ExpectedAbi, library.ActualAbi);
    }

    internal static ImageDecodeException BackendUnavailable(NativeLibraryUnavailableException ex) =>
        BackendUnavailable(Failure(ex));

    internal static NativeImageBackendFailure Failure(NativeLibraryUnavailableException ex) =>
        new(ex.Reason switch
        {
            NativeProbeStatus.UnsupportedRid => NativeImageBackendStatus.UnsupportedRid,
            NativeProbeStatus.MissingExport => NativeImageBackendStatus.MissingExport,
            NativeProbeStatus.AbiMismatch => NativeImageBackendStatus.AbiMismatch,
            _ => NativeImageBackendStatus.LoadFailed,
        }, ex.RuntimeIdentifier, ex.ExpectedAbi, ex.ActualAbi);

    private static ImageDecodeException BackendUnavailable(NativeImageBackendFailure failure) =>
        new(ImageDecodeStatus.BackendUnavailable, $"Native image decoder unavailable ({failure.Status}) for {failure.RuntimeIdentifier}.", failure);
}
