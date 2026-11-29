using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render2D;

internal readonly record struct NativeVisualImageInfo(int Width, int Height, int RgbaBytes);
internal readonly record struct NativeVisualImagePeak(ulong NativeBytes, ulong CombinedBytes);

internal static unsafe class NativeVisualImageCodec
{
    private static readonly Lazy<bool> Available = new(RequireExports);

    internal static ImageRgba Decode(ReadOnlySpan<byte> encoded, ImageDecodeInfo? admitted, long maxPeakBytes, int maxPixels)
    {
        NativeVisualImageInfo info = admitted is { } header
            ? new(header.Width, header.Height, checked(header.Width * header.Height * 4))
            : Probe(encoded);
        var pixels = new byte[info.RgbaBytes];
        DecodeInto(encoded, pixels, info.Width, info.Height, admitted.HasValue ? maxPeakBytes : null, maxPixels);
        return new ImageRgba(pixels, info.Width, info.Height);
    }

    internal static NativeVisualImageInfo Probe(ReadOnlySpan<byte> encoded)
    {
        _ = Available.Value;
        khaoz_image_info info = NewInfo();
        try
        {
            int status;
            fixed (byte* input = encoded)
                status = KhaozNative.khaoz_image_visual_probe(input, (ulong)encoded.Length, &info);
            Check(status, info);
        }
        catch (NativeLibraryUnavailableException ex) { throw BackendUnavailable(ex); }

        if (info.rgba_bytes > (ulong)Array.MaxLength)
            throw new ImageDecodeException(ImageDecodeStatus.CapacityExceeded, "Visual image exceeds the managed RGBA array limit.");
        return new(checked((int)info.width), checked((int)info.height), checked((int)info.rgba_bytes));
    }

    internal static NativeVisualImagePeak DecodeInto(ReadOnlySpan<byte> encoded, Span<byte> rgba,
        int width, int height, long? maxPeakBytes = null, int maxPixels = 0)
    {
        _ = Available.Value;
        khaoz_image_info info = NewInfo();
        khaoz_image_limits limits = new()
        {
            struct_size = (uint)sizeof(khaoz_image_limits),
            version = KhaozNative.KHAOZ_IMAGE_RECORD_VERSION,
            admission = (uint)(maxPeakBytes.HasValue
                ? khaoz_image_admission.KHAOZ_IMAGE_CALLER_BOUNDED : khaoz_image_admission.KHAOZ_IMAGE_LEGACY_UNRESTRICTED),
            expected_width = checked((uint)width),
            expected_height = checked((uint)height),
            max_pixels = checked((ulong)maxPixels),
            max_peak_bytes = checked((ulong)maxPeakBytes.GetValueOrDefault()),
        };
        try
        {
            int status;
            fixed (byte* input = encoded)
            fixed (byte* output = rgba)
                status = KhaozNative.khaoz_image_visual_decode(input, (ulong)encoded.Length, &limits, output,
                    (ulong)rgba.Length, &info);
            Check(status, info);
        }
        catch (NativeLibraryUnavailableException ex) { throw BackendUnavailable(ex); }
        return new(info.native_peak_bytes, info.combined_peak_bytes);
    }

    private static khaoz_image_info NewInfo() => new()
    {
        struct_size = (uint)sizeof(khaoz_image_info),
        version = KhaozNative.KHAOZ_IMAGE_RECORD_VERSION,
    };

    private static void Check(int status, khaoz_image_info info)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK)
            return;

        string detail = status switch
        {
            (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY => "Native visual image workspace allocation failed.",
            (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY => "Native visual image exceeds the decode allowance.",
            (int)khaoz_status_code.KHAOZ_ERROR_UNSUPPORTED => "Native visual image format is unsupported.",
            _ => "Native visual image cannot be decoded.",
        };
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY)
            throw new OutOfMemoryException(detail);

        var reason = (khaoz_image_reason)info.reason;
        ImageDecodeStatus refusal = reason switch
        {
            khaoz_image_reason.KHAOZ_IMAGE_REASON_UNSUPPORTED => ImageDecodeStatus.Unsupported,
            khaoz_image_reason.KHAOZ_IMAGE_REASON_CAPACITY or khaoz_image_reason.KHAOZ_IMAGE_REASON_BUDGET
                => ImageDecodeStatus.CapacityExceeded,
            _ => ImageDecodeStatus.Invalid,
        };
        throw new ImageDecodeException(refusal, detail, requiredPeakBytes: info.required_peak_bytes == 0 ? null : info.required_peak_bytes);
    }

    private static bool RequireExports()
    {
        nint handle;
        try { handle = NativeLibraryGate.Require(); }
        catch (NativeLibraryUnavailableException ex) { throw BackendUnavailable(ex); }

        if (NativeLibrary.TryGetExport(handle, "khaoz_image_visual_probe", out _) &&
            NativeLibrary.TryGetExport(handle, "khaoz_image_visual_decode", out _))
            return true;

        NativeProbeResult library = NativeLibraryGate.Probe();
        throw BackendUnavailable(new NativeImageBackendFailure(NativeImageBackendStatus.MissingExport,
            library.RuntimeIdentifier, library.ExpectedAbi, library.ActualAbi));
    }

    private static ImageDecodeException BackendUnavailable(NativeLibraryUnavailableException ex) =>
        BackendUnavailable(new NativeImageBackendFailure(ex.Reason switch
        {
            NativeProbeStatus.UnsupportedRid => NativeImageBackendStatus.UnsupportedRid,
            NativeProbeStatus.MissingExport => NativeImageBackendStatus.MissingExport,
            NativeProbeStatus.AbiMismatch => NativeImageBackendStatus.AbiMismatch,
            _ => NativeImageBackendStatus.LoadFailed,
        }, ex.RuntimeIdentifier, ex.ExpectedAbi, ex.ActualAbi));

    private static ImageDecodeException BackendUnavailable(NativeImageBackendFailure failure) =>
        new(ImageDecodeStatus.BackendUnavailable, $"Native visual image decoder unavailable ({failure.Status}) for {failure.RuntimeIdentifier}.", failure);
}
