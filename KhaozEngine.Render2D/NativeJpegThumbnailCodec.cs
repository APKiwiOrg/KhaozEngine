using System;
using System.IO;
using KhaozEngine.Imaging;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render2D;

internal static unsafe class NativeJpegThumbnailCodec
{
    private static readonly Lazy<bool> Available = new(() =>
        NativeImageBackend.RequireExports("khaoz_image_jpeg_thumbnail_probe", "khaoz_image_jpeg_thumbnail_decode"));

    internal static JpegThumbnail Decode(ReadOnlySpan<byte> encoded)
    {
        _ = Available.Value;
        khaoz_image_info info = NativeImageBackend.NewInfo();
        try
        {
            fixed (byte* input = encoded)
            {
                Check(KhaozNative.khaoz_image_jpeg_thumbnail_probe(input, (ulong)encoded.Length, &info), info);

                uint width = info.width, height = info.height;
                var pixels = new byte[checked((int)info.rgba_bytes)];
                fixed (byte* output = pixels)
                    Check(KhaozNative.khaoz_image_jpeg_thumbnail_decode(input, (ulong)encoded.Length, output,
                        (ulong)pixels.Length, &info), info);

                if (info.width != width || info.height != height || info.rgba_bytes != (ulong)pixels.Length)
                    throw new InvalidDataException("JPEG thumbnail dimensions changed during decode.");
                return new JpegThumbnail(checked((int)width), checked((int)height), pixels);
            }
        }
        catch (NativeLibraryUnavailableException ex) { throw NativeImageBackend.BackendUnavailable(ex); }
    }

    private static void Check(int status, khaoz_image_info info)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK)
            return;

        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY)
            throw new OutOfMemoryException("Native JPEG thumbnail workspace allocation failed.");
        if (info.reason == (uint)khaoz_image_reason.KHAOZ_IMAGE_REASON_UNSUPPORTED)
            throw new NotSupportedException("The JPEG thumbnail coding process, sample precision or component count is unsupported.");

        throw new InvalidDataException("The JPEG thumbnail input is invalid, incomplete or out of range.");
    }
}
