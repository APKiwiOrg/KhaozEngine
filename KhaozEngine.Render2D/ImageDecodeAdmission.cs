using DemandDiagnostics = KhaozEngine.Diagnostics.CapacityDemandDiagnostics;
using KhaozEngine.Diagnostics;
using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render2D;

public enum ImageDecodeStatus { Invalid, Unsupported, CapacityExceeded, BackendUnavailable }
public sealed class ImageDecodeRefusal(ImageDecodeStatus status, string detail) : Exception(detail)
{
    internal ImageDecodeRefusal(ImageDecodeException refusal) : this(refusal.Status, refusal.Message)
    {
        BackendFailure = refusal.BackendFailure;
        RequiredPeakBytes = refusal.RequiredPeakBytes;
    }

    public ImageDecodeStatus Status { get; } = status;
    public NativeImageBackendFailure? BackendFailure { get; }
    public ulong? RequiredPeakBytes { get; }
}

public readonly record struct ImageDecodeInfo(int Width, int Height, int Channels, int EncodedBytes);

/// <summary>Reads supported image headers without entering the pixel decoder.</summary>
public static class ImageDecodeAdmission
{
    [ThreadStatic] static int _pixelDecodeEntries;
    [ThreadStatic] static int _managedPngCountPasses;
    internal static int ManagedPngCountPasses => _managedPngCountPasses;
    internal static int PixelDecodeEntries => _pixelDecodeEntries;
    internal static void EnterPixelDecode() => _pixelDecodeEntries++;

    public static ImageDecodeInfo Probe(ReadOnlySpan<byte> encoded) => ReadHeader(encoded).Info;

    internal static ImageDecodeHeader ReadHeader(ReadOnlySpan<byte> encoded)
    {
        if (PngChunks.Matches(encoded))
            return PngDecodeLayout.Read(encoded);
        if (encoded.Length >= 4 && encoded[0] == 255 && encoded[1] == 216)
            return JpegDecodeLayout.Read(encoded);
        throw new ImageDecodeRefusal(ImageDecodeStatus.Unsupported, "Bounded image decoding requires a PNG or JPEG header.");
    }

    internal static ImageDecodeDemand Evaluate(ImageDecodeHeader header, ReadOnlySpan<byte> encoded, long allowance) =>
        new(header.Info, header.DecodeBytes, header.WorkspaceBytes, PeakBytesFor(header, encoded, allowance));

    internal static long PeakBytesFor(ImageDecodeHeader header, ReadOnlySpan<byte> encoded, long allowance)
    {
        long declared = header.PeakBytes;
        if (declared > allowance || header.Png.BitDepth == 0 || RuntimeImageCodec.IsNative)
            return declared;

        _managedPngCountPasses++;
        return header.Png.PeakBytes(header.Info, PngInflatedLength.Measure(encoded[..header.DecodeBytes]));
    }

    internal static long Allocation(long bytes) => checked(bytes + KhaozNative.KHAOZ_IMAGE_ALLOCATION_HEADER_BYTES);

    internal static long DivideUp(long value, int divisor) => (value + divisor - 1) / divisor;

    internal static bool CheckPeak(decimal peak, long maxPeakBytes, object? allowanceSource) =>
        DemandDiagnostics.Check(null, "ImageRgba.MaxPeakBytes.1", "MaxPeakBytes", 0, peak, maxPeakBytes,
            peak > maxPeakBytes, CapacityDemandLifetime.Transient, allowanceSource: allowanceSource);

    internal static ImageDecodeRefusal UnsupportedCgbi() =>
        new(ImageDecodeStatus.Unsupported, "CgBI PNG channel order and premultiplied alpha are unsupported.");

    internal static ImageDecodeRefusal Invalid(string detail) => new(ImageDecodeStatus.Invalid, detail);
}


internal readonly record struct ImageDecodeHeader(ImageDecodeInfo Info, PngDecodeLayout Png, JpegDecodeLayout Jpeg)
{
    internal int DecodeBytes => Png.BitDepth == 0 ? Info.EncodedBytes : Png.Compressed.EnvelopeBytes;
    internal long WorkspaceBytes => Png.BitDepth == 0 ? KhaozNative.KHAOZ_IMAGE_JPEG_WORKSPACE_BYTES : 0;
    internal long PeakBytes => Png.BitDepth == 0 ? Jpeg.PeakBytes(Info) : Png.PeakBytes(Info);
}

internal readonly record struct ImageDecodeDemand(ImageDecodeInfo Info, int DecodeBytes, long WorkspaceBytes, long PeakBytes);
