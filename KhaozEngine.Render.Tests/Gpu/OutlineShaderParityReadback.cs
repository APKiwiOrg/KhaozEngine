using System.Runtime.InteropServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu;

internal static class OutlineShaderParityReadback
{
    internal static byte[] Read(IGpuDevice device, IGpuTexture source, int pixelBytes)
    {
        int rowBytes = (int)source.Width * pixelBytes;
        var pixels = new byte[rowBytes * (int)source.Height];
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            source.Width, source.Height, source.Format, GpuTextureUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(OutlineShaderParityReadback)))
            commands.CopyTextureSubresource(source, 0, 0, staging, source.Width, source.Height);
        OutlineShaderParityInputs.Submit(device, commands);
        var map = device.Map(staging, GpuMapMode.Read);
        try
        {
            for (int y = 0; y < source.Height; ++y)
                Marshal.Copy(map.Data + (int)(y * map.RowPitch), pixels, y * rowBytes, rowBytes);
            return pixels;
        }
        finally { device.Unmap(staging); }
    }
}
