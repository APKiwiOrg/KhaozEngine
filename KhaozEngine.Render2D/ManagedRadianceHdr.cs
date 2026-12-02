using System;
using System.Buffers.Text;

namespace KhaozEngine.Render2D;

internal static class ManagedRadianceHdr
{
    internal static bool HasFlatScanlines(ReadOnlySpan<byte> encoded)
    {
        if (!encoded.StartsWith("#?RADIANCE\n"u8) && !encoded.StartsWith("#?RGBE\n"u8))
            return false;

        TryReadLine(ref encoded, out _);
        bool rgbE = false;
        while (TryReadLine(ref encoded, out var line))
        {
            if (line.IsEmpty)
                return rgbE && TryReadSize(ref encoded, out int width, out int height) &&
                    HasFlatScanlines(encoded, width, height);
            rgbE |= line.SequenceEqual("FORMAT=32-bit_rle_rgbe"u8);
        }

        return false;
    }

    private static bool TryReadSize(ref ReadOnlySpan<byte> encoded, out int width, out int height)
    {
        width = height = 0;
        if (!TryReadLine(ref encoded, out var line) || !line.StartsWith("-Y "u8))
            return false;

        var axes = line[3..].TrimStart((byte)' ');
        if (!Utf8Parser.TryParse(axes, out height, out int heightLength) || height <= 0)
            return false;

        axes = axes[heightLength..].TrimStart((byte)' ');
        return axes.StartsWith("+X "u8) &&
            Utf8Parser.TryParse(axes[3..].TrimStart((byte)' '), out width, out _) && width > 0;
    }

    private static bool HasFlatScanlines(ReadOnlySpan<byte> payload, int width, int height)
    {
        if (width is < 8 or >= 32768)
            return payload.Length / 4 >= (long)width * height;

        for (int row = 0; row < height; row++)
        {
            if (payload.Length < 4)
                return false;
            if (payload[0] != 2 || payload[1] != 2 || (payload[2] & 0x80) != 0)
                return payload.Length / 4 >= (long)width * (height - row);
            if (((payload[2] << 8) | payload[3]) != width)
                return false;

            payload = payload[4..];
            for (int channel = 0; channel < 4; channel++)
            {
                if (!SkipChannel(ref payload, width))
                    return false;
            }
        }

        return false;
    }

    private static bool SkipChannel(ref ReadOnlySpan<byte> payload, int remaining)
    {
        while (remaining > 0 && !payload.IsEmpty)
        {
            int packet = payload[0];
            int count = packet > 128 ? packet - 128 : packet;
            int length = packet > 128 ? 2 : 1 + count;
            if (count == 0 || count > remaining || length > payload.Length)
                return false;

            remaining -= count;
            payload = payload[length..];
        }

        return remaining == 0;
    }

    private static bool TryReadLine(ref ReadOnlySpan<byte> encoded, out ReadOnlySpan<byte> line)
    {
        int newline = encoded.IndexOf((byte)'\n');
        line = newline < 0 ? default : encoded[..newline];
        if (newline < 0)
            return false;

        encoded = encoded[(newline + 1)..];
        return true;
    }
}
