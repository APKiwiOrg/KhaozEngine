using System;
using System.Buffers.Binary;

namespace KhaozEngine.Gui.Styles;

/// <summary>Reads the sides of a PNG from its first bytes.</summary>
internal static class PngHeader
{
    internal const int Length = 33;

    private static ReadOnlySpan<byte> Start => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    internal static bool TryRead(ReadOnlySpan<byte> start, out uint width, out uint height)
    {
        width = height = 0;
        if (start.Length < Length || !start.StartsWith(Start)) return false;
        width = BinaryPrimitives.ReadUInt32BigEndian(start[16..]);
        height = BinaryPrimitives.ReadUInt32BigEndian(start[20..]);
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue) return false;
        bool depthFits = (start[25], start[24]) switch
        {
            (0, 1 or 2 or 4 or 8 or 16) or (3, 1 or 2 or 4 or 8) or (2 or 4 or 6, 8 or 16) => true,
            _ => false,
        };
        return depthFits && start[26] == 0 && start[27] == 0 && start[28] <= 1;
    }
}
