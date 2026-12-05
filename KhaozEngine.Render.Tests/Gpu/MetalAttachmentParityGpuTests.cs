using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class MetalAttachmentParityGpuTests
{
    [GpuFact]
    public void HeadlessPresentationKeepsVsyncWithoutCreatingADrawable()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;
        using IGpuDevice device = MetalTestProvider.CreateHeadless();

        Assert.False(device.SyncToVerticalBlank);
        device.SyncToVerticalBlank = true;
        device.ResizeSwapchain(0, 0);
        device.Present();
        Assert.True(device.SyncToVerticalBlank);
        Assert.Null(device.SwapchainFramebuffer);

        device.Dispose();
        device.ResizeSwapchain(10, 10);
        device.SyncToVerticalBlank = false;
        Assert.False(device.SyncToVerticalBlank);
        Assert.Throws<ObjectDisposedException>(device.Present);
    }

    [GpuFact]
    public void RegionalCopyRejectsAnIncompatibleNativePixelFormatBeforeBlitting()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        const GpuPixelFormat rgba = GpuPixelFormat.R8G8B8A8UNorm;
        const GpuPixelFormat rg = GpuPixelFormat.R16G16Float;
        var color = GpuTextureDescription.Texture2D(1, 1, rgba, GpuTextureUsage.Sampled);
        using var source = factory.CreateTexture(color);
        using var destination = factory.CreateTexture(color);
        using var different = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, rg, GpuTextureUsage.Sampled));
        using var staging = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, rgba, GpuTextureUsage.Staging));
        using var commands = factory.CreateCommandList();
        byte[] expected = [64, 105, 160, 255];
        device.UpdateTexture(source, expected, 0, 0, 1, 1);

        commands.Begin();
        var refusal = Assert.Throws<GpuTextureTransferArgumentException>(
            () => commands.CopyTextureSubresource(source, 0, 0, different, 1, 1));
        Assert.Equal(GpuTextureTransferRefusal.TextureShapeMismatch, refusal.Reason);
        Assert.Equal("destination", refusal.ParamName);
        Assert.Equal(rgba, refusal.SourceFormat);
        Assert.Equal(rg, refusal.DestinationFormat);
        commands.CopyTextureSubresource(source, 0, 0, destination, 1, 1);
        commands.CopyTexture(destination, staging);
        commands.End();
        device.Submit(commands);

        var map = device.Map(staging, GpuMapMode.Read);
        try
        {
            var actual = new byte[expected.Length];
            Marshal.Copy(map.Data, actual, 0, actual.Length);
            Assert.Equal(expected, actual);
        }
        finally { device.Unmap(staging); }
    }

    [GpuTheory]
    [InlineData(1u)]
    [InlineData(2u)]
    public void WholeCubeCopyMovesAllFacesAndChecksThePhysicalSliceRange(uint cubes)
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;
        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        var factory = device.Factory;
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        uint faces = cubes * 6;
        var cube = new GpuTextureDescription(1, 1, format, GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap,
            arrayLayers: cubes);
        using var source = factory.CreateTexture(cube);
        using var copied = factory.CreateTexture(cube);
        using var staging = factory.CreateTexture(new GpuTextureDescription(1, 1, format, GpuTextureUsage.Staging,
            arrayLayers: faces));
        using var oneLayer = factory.CreateTexture(GpuTextureDescription.Texture2D(1, 1, format, GpuTextureUsage.Staging));
        using var commands = factory.CreateCommandList();
        var expected = new byte[4 * faces];

        for (uint face = 0; face < faces; face++)
        {
            byte[] value = [(byte)(face + 1), (byte)(face + 20), (byte)(face + 63), 255];
            value.CopyTo(expected, (int)(face * 4));
            device.UpdateTexture(source, value, 0, 0, 1, 1, 0, face);
        }

        commands.Begin();
        var shape = Assert.Throws<GpuTextureTransferArgumentException>(() => commands.CopyTexture(source, oneLayer));
        Assert.Equal(GpuTextureTransferRefusal.TextureShapeMismatch, shape.Reason);
        Assert.Equal(faces, shape.SourceArrayLayers);
        Assert.Equal(1u, shape.DestinationArrayLayers);
        var sourceRange = Assert.Throws<GpuTextureTransferRangeException>(
            () => commands.CopyTextureSubresource(source, 0, faces, oneLayer, 1, 1));
        Assert.Equal(GpuTextureTransferRefusal.SubresourceOutOfRange, sourceRange.Reason);
        Assert.Equal("source", sourceRange.Side);
        Assert.Equal("arrayLayer", sourceRange.ParamName);
        Assert.Equal(faces, sourceRange.ArrayLayer);
        Assert.Equal(faces, sourceRange.ArrayLayers);
        var destinationRange = Assert.Throws<GpuTextureTransferRangeException>(
            () => commands.CopyTextureSubresource(source, 0, 0, copied, 0, faces, 1, 1));
        Assert.Equal("destination", destinationRange.Side);
        Assert.Equal(faces, destinationRange.ArrayLayer);
        Assert.Equal(faces, destinationRange.ArrayLayers);
        commands.CopyTexture(source, copied);
        commands.CopyTexture(copied, staging);
        commands.CopyTextureSubresource(copied, 0, faces - 1, oneLayer, 1, 1);
        commands.End();
        device.Submit(commands);

        AssertPackedReadback(device, staging, expected);
        AssertPackedReadback(device, oneLayer, expected[^4..]);
    }

    static void AssertPackedReadback(IGpuDevice device, IGpuTexture staging, byte[] expected)
    {
        var map = device.Map(staging, GpuMapMode.Read);
        try
        {
            var actual = new byte[expected.Length];
            Marshal.Copy(map.Data, actual, 0, actual.Length);
            Assert.Equal(expected, actual);
        }
        finally { device.Unmap(staging); }
    }
}
