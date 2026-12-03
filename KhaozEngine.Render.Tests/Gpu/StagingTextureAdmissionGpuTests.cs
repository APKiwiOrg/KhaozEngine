using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class StagingTextureAdmissionGpuTests
{
    [GpuFact(RequiresCompletionFences = true)]
    public void FencedReadRefusesAnOpenWriteMap() => CheckExclusiveMaps(GpuMapMode.Write);

    [GpuFact(RequiresCompletionFences = true)]
    public void WriteMapRefusesAnOpenFencedRead() => CheckExclusiveMaps(GpuMapMode.Read);

    static void CheckExclusiveMaps(GpuMapMode first)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        var fenced = Assert.IsAssignableFrom<IGpuFencedReadback>(device);
        using var source = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled));
        using var staging = device.Factory.CreateTexture(
            GpuTextureDescription.Texture2D(1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();

        byte[] pixel = [12, 23, 34, 45];
        device.UpdateTexture(source, pixel, 0, 0, 1, 1);
        using (GpuRecording.Open(device, commands, nameof(StagingTextureAdmissionGpuTests)))
            commands.CopyTexture(source, staging);
        device.Submit(commands, fence);
        device.WaitForIdle();

        MappedData Open(GpuMapMode mode) => mode == GpuMapMode.Read
            ? fenced.MapForRead(staging, fence)
            : device.Map(staging, mode);

        var second = first == GpuMapMode.Read ? GpuMapMode.Write : GpuMapMode.Read;
        _ = Open(first);
        try
        {
            var error = Assert.Throws<GpuStagingMapStateException>(() =>
            {
                _ = Open(second);
                device.Unmap(staging);
            });
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, error.Reason);
            Assert.Equal(device.Backend, error.Backend);
            Assert.Equal(first, error.ExistingMode);
            Assert.Equal(second, error.RequestedMode);
        }
        finally
        {
            device.Unmap(staging);
        }

        var mapped = Open(second);
        try
        {
            if (second == GpuMapMode.Read)
            {
                var bytes = new byte[pixel.Length];
                Marshal.Copy(mapped.Data, bytes, 0, bytes.Length);
                Assert.Equal(pixel, bytes);
            }
            else Assert.NotEqual(IntPtr.Zero, mapped.Data);
        }
        finally
        {
            device.Unmap(staging);
        }
    }
}
