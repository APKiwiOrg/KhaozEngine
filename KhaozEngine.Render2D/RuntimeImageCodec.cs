using System;
using System.IO;
using KhaozEngine.Imaging;
using KhaozEngine.Native.Interop;
using StbImageSharp;

namespace KhaozEngine.Render2D;

internal static class RuntimeImageCodec
{
    private static readonly Lazy<bool> NativeSelection = new(
        () => Environment.GetEnvironmentVariable("KE_RUNTIME_IMAGE_CODEC") switch
        {
            "native" => true,
            "managed" => false,
            _ => NativeLibraryGate.IsCurrentRuntimeSupported,
        });

    internal static bool IsNative => NativeSelection.Value;

    internal static JpegThumbnail DecodeJpegThumbnail(ReadOnlySpan<byte> encoded) =>
        IsNative ? NativeJpegThumbnailCodec.Decode(encoded) : JpegThumbnailDecoder.DecodeEighthScale(encoded);

    internal static unsafe ulong ProbeRgbaBytes(ReadOnlySpan<byte> encoded)
    {
        if (IsNative)
        {
            try { return (ulong)NativeVisualImageCodec.Probe(encoded).RgbaBytes; }
            catch (ImageDecodeException error) when (error.Status == ImageDecodeStatus.CapacityExceeded)
            {
                // The codec stops before publishing dimensions too large for its RGBA array.
            }
        }
        fixed (byte* bytes = encoded)
        {
            using var stream = new UnmanagedMemoryStream(bytes, encoded.Length);
            if (ImageInfo.FromStream(stream) is not { Width: > 0, Height: > 0 } info)
                throw new ImageDecodeException(ImageDecodeStatus.Invalid, "Visual image header is invalid.");
            return 4UL * (uint)info.Width * (uint)info.Height;
        }
    }

    internal static ImageRgba Decode(ReadOnlySpan<byte> encoded, ImageDecodeInfo? admitted = null,
        long maxPeakBytes = 0, int maxPixels = 0)
    {
        ImageDecodeAdmission.EnterPixelDecode();
        if (IsNative)
            return NativeVisualImageCodec.Decode(encoded, admitted, maxPeakBytes, maxPixels);

        if (!admitted.HasValue && PngChunks.HasCgbi(encoded))
            throw new ImageDecodeException(ImageDecodeStatus.Unsupported, "CgBI PNG channel order and premultiplied alpha are unsupported.");

        if (ManagedRadianceHdr.HasFlatScanlines(encoded))
            throw new ImageDecodeException(ImageDecodeStatus.Unsupported, "The managed image codec does not support flat Radiance HDR scanlines.");

        ImageResult image = ImageResult.FromMemory(encoded.ToArray(), ColorComponents.RedGreenBlueAlpha);
        return new ImageRgba(image.Data, image.Width, image.Height);
    }
}
