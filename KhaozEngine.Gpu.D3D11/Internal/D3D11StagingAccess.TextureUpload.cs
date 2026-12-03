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
            D3D11DeviceLossLatch.Notification notification = default;
            try
            {
                lock (_submitLock)
                {
                    Maps.RequireUnmapped(destination, GpuMapMode.Write);
                    WriteMappedTexture(texture.MapTarget, destination.Format, subresource, data, x, y, width,
                        height, out notification);
                }
            }
            finally
            {
                notification.Deliver();
            }
            return;
        }

        lock (_submitLock)
            _memory.UpdateTextureSubresource(texture.MapTarget, subresource, data, x, y, width, height);
    }

    void WriteMappedTexture(object target, GpuPixelFormat format, int subresource, byte[] data, uint x, uint y,
        uint width, uint height, out D3D11DeviceLossLatch.Notification notification)
    {
        uint texelBytes = D3D11UploadBounds.TexelBytes(format);
        int rowBytes = checked((int)((ulong)width * texelBytes));
        if ((ulong)data.Length < (ulong)rowBytes * height)
            throw new ArgumentException("The Direct3D 11 staging upload requires tightly packed rows for the whole region.",
                nameof(data));

        var (mapped, rowPitch) = MapTexture(target, subresource, GpuMapMode.Write, out notification);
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

            _memory.WriteTextureRows(new D3D11MappedTextureRows(mapped, rowPitch, xBytes, y, rowBytes, height),
                data);
        }
        finally
        {
            _memory.UnmapTexture(target, subresource);
        }
    }
}
