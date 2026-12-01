using System;
using System.Runtime.InteropServices;
using KhaozEngine.Imaging;
using StbImageSharp;

namespace KhaozEngine.Render2D;

internal static class RuntimeImageCodec
{
    private static readonly Lazy<bool> NativeSelection = new(
        () => Environment.GetEnvironmentVariable("KE_RUNTIME_IMAGE_CODEC") switch
        {
            "native" => true,
            "managed" => false,
            _ => RuntimeInformation.RuntimeIdentifier is "osx-arm64" or "win-x64" or "linux-x64" or "linux-arm64",
        });

    internal static bool IsNative => NativeSelection.Value;

    internal static JpegThumbnail DecodeJpegThumbnail(ReadOnlySpan<byte> encoded) =>
        IsNative ? NativeJpegThumbnailCodec.Decode(encoded) : JpegThumbnailDecoder.DecodeEighthScale(encoded);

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
