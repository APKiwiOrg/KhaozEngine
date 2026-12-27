using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

/// <summary>One frame of a window or of a target in its format, with its pixels in RGBA order.</summary>
internal readonly record struct WindowPixels(ulong Digest, int Width, int Height, byte[] Rgba)
{
    internal GpuPixelFormat? SourceFormat { get; init; }

    internal ReadOnlySpan<byte> At(int x, int y) => Rgba.AsSpan((y * Width + x) * 4, 4);

    /// <summary>Copies padded four byte rows out of a mapping and swaps the channels of a BGRA8 source.</summary>
    internal static byte[] Unpack(in MappedData map, uint width, uint height, uint pitch, GpuPixelFormat format)
    {
        int rowBytes = checked((int)width * 4);
        if (height == 0 || pitch < rowBytes || (ulong)(height - 1) * pitch + (uint)rowBytes > map.SizeInBytes)
            throw new ArgumentException("The mapped staging bytes do not cover the drawable.", nameof(map));
        var rgba = new byte[checked(rowBytes * (int)height)];
        for (int y = 0; y < height; y++)
            Marshal.Copy(checked(map.Data + (nint)(y * pitch)), rgba, y * rowBytes, rowBytes);
        if (format == GpuPixelFormat.B8G8R8A8UNorm)
            for (int i = 0; i < rgba.Length; i += 4)
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        else if (format != GpuPixelFormat.R8G8B8A8UNorm)
            throw new ArgumentOutOfRangeException(nameof(format), format, "Read an RGBA8 or a BGRA8 target.");
        return rgba;
    }

    /// <summary>Reads a rendered target back in RGBA order, which <see cref="GpuReadback"/> does for RGBA8 only.</summary>
    internal static byte[] ReadTarget(IGpuDevice device, IGpuTexture source)
    {
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            source.Width, source.Height, source.Format, GpuTextureUsage.Staging));
        using (var commands = device.Factory.CreateCommandList())
        {
            using (GpuRecording.Open(device, commands, nameof(ReadTarget))) commands.CopyTexture(source, staging);
            device.Submit(commands);
            device.WaitForIdle();
        }
        var map = device.Map(staging, GpuMapMode.Read);
        try { return Unpack(in map, source.Width, source.Height, map.RowPitch, source.Format); }
        finally { device.Unmap(staging); }
    }

    /// <summary>How many different colours the pixels outside the given places have.</summary>
    internal int ColoursOutside(Func<int, int, bool> covered)
    {
        var colours = new HashSet<uint>();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                if (!covered(x, y)) colours.Add(MemoryMarshal.Read<uint>(At(x, y)));
        return colours.Count;
    }
}
