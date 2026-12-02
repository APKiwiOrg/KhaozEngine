using System;

namespace KhaozEngine.Gpu.D3D11.Internal;

internal sealed partial class D3D11StagingAccess
{
    internal void UpdateTexture(IGpuTexture destination, byte[] data, uint x, uint y, uint width, uint height,
        uint mipLevel, uint arrayLayer)
    {
        var texture = RequireTexture(destination);
        int subresource = (int)(mipLevel + arrayLayer * destination.MipLevels);
        if (texture.IsMappable)
        {
            WriteMappedTexture(destination, subresource, data, x, y, width, height);
            return;
        }

        lock (_submitLock)
            _memory.UpdateTextureSubresource(texture.MapTarget, subresource, data, x, y, width, height);
    }

    unsafe void WriteMappedTexture(IGpuTexture destination, int subresource, byte[] data, uint x, uint y,
        uint width, uint height)
    {
        Maps.RequireUnmapped(destination, GpuMapMode.Write);
        uint texelBytes = D3D11UploadBounds.TexelBytes(destination.Format);
        int rowBytes = checked((int)((ulong)width * texelBytes));
        if ((ulong)data.Length < (ulong)rowBytes * height)
            throw new ArgumentException("The Direct3D 11 staging upload requires tightly packed rows for the whole region.",
                nameof(data));

        var (mapped, rowPitch) = MapTexture(destination, GpuMapMode.Write, subresource);
        try
        {
            if (mapped == IntPtr.Zero)
                throw new GpuStagingMapStateException(GpuStagingMapRefusal.MappingMissing,
                    "The Direct3D 11 staging texture map returned no pointer.")
                {
                    Backend = GpuBackendKind.Direct3D11Native,
                };

            ulong xBytes = (ulong)x * texelBytes;
            if (xBytes + (ulong)rowBytes > rowPitch)
                throw new ArgumentOutOfRangeException(nameof(width), width,
                    "The mapped Direct3D 11 row cannot hold the upload region.");

            for (int row = 0; row < height; row++)
            {
                nint offset = checked((nint)(((ulong)y + (uint)row) * rowPitch + xBytes));
                data.AsSpan(row * rowBytes, rowBytes).CopyTo(new Span<byte>((void*)(mapped + offset), rowBytes));
            }
        }
        finally
        {
            UnmapTexture(destination, subresource);
        }
    }
}
