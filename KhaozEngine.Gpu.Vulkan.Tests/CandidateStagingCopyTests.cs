using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    static void VerifyMultisampledStagingCopies(IGpuDevice device)
    {
        uint samples = (uint)device.Capabilities.MaxMsaaSampleCount;
        if (samples == 1)
        {
            Assert.Equal("d", Assert.Throws<ArgumentException>(() => device.Factory.CreateTexture(
                new(2, 2, MipFormat, GpuTextureUsage.RenderTarget, sampleCount: 2))).ParamName);
            return;
        }
        using var image = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.RenderTarget, sampleCount: samples));
        using var staging = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging, sampleCount: samples));
        using var single = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Sampled));
        using var readback = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging, sampleCount: samples));
        using var plain = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging));
        using var relayed = device.Factory.CreateTexture(new(2, 2, MipFormat, GpuTextureUsage.Staging, sampleCount: samples));
        byte[] pixels = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        device.UpdateTexture(staging, pixels, 0, 0, 2, 2);
        var upload = Assert.Throws<GpuTextureTransferArgumentException>(() => device.UpdateTexture(image, pixels, 0, 0, 2, 2));
        Assert.Equal(GpuTextureTransferRefusal.MultisampledTransferImage, upload.Reason);
        Assert.Equal("texture", upload.ParamName);
        Assert.Equal(1u, upload.SourceSampleCount);
        Assert.Equal(samples, upload.DestinationSampleCount);

        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(VerifyMultisampledStagingCopies)))
        {
            Assert.All(new[] { (true, true), (true, false), (false, true), (false, false) }, row =>
            {
                var (toImage, whole) = row;
                var source = toImage ? staging : image;
                var target = toImage ? image : staging;
                var refusal = Assert.Throws<GpuTextureTransferArgumentException>(() =>
                {
                    if (whole) commands.CopyTexture(source, target);
                    else commands.CopyTextureSubresource(source, 0, 0, target, 0, 0, 2, 2);
                });
                Assert.Equal(GpuTextureTransferRefusal.MultisampledTransferImage, refusal.Reason);
                Assert.Equal(toImage ? "dst" : "src", refusal.ParamName);
                Assert.Equal(samples, refusal.SourceSampleCount);
                Assert.Equal(samples, refusal.DestinationSampleCount);
            });
            commands.CopyTexture(staging, single);
            commands.CopyTextureSubresource(single, 0, 0, readback, 2, 2);
            commands.CopyTexture(staging, plain);
            commands.CopyTextureSubresource(plain, 0, 0, relayed, 0, 0, 2, 2);
        }
        device.Submit(commands);
        // Staging textures hold one texel stream whatever sample count they declare.
        Assert.All(new[] { readback, plain, relayed }, texture =>
        {
            var map = device.Map(texture, GpuMapMode.Read);
            try
            {
                var observed = new byte[pixels.Length];
                Marshal.Copy(map.Data, observed, 0, observed.Length);
                Assert.Equal(pixels, observed);
            }
            finally
            {
                device.Unmap(texture);
            }
        });
        AssertTextureParityValidated(device);
    }
}
