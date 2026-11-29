using System;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    public void SingleSampleAttachmentProfileRejectsMultisampling()
    {
        using var device = Open();
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        Assert.True((device.Capabilities.ColorAttachmentFormatMask.GetValueOrDefault() & (1u << (int)format)) != 0);
        Assert.False(device.Capabilities.SupportsMsaaSampleCount(2));
        var failure = Assert.Throws<ArgumentException>(() =>
            device.Factory.CreateTexture(new(2, 2, format, GpuTextureUsage.RenderTarget, sampleCount: 2)));
        Assert.Equal("d", failure.ParamName);

        using var texture = device.Factory.CreateTexture(new(2, 2, format, GpuTextureUsage.RenderTarget));
        Assert.Equal(1u, texture.SampleCount);
        AssertValidated(device);
    }

    [NativeFact]
    public void ClearOnlyFramebufferProducesReadbackPixels()
    {
        using var device = Open();
        using var target = device.Factory.CreateTexture(new(2, 2, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        using var framebuffer = device.Factory.CreateFramebuffer(null, target);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, Color.FromBytes(255, 0, 255));
        commands.SetFramebuffer(framebuffer);
        commands.End();
        framebuffer.Dispose();
        device.Submit(commands);

        byte[] expected = [255, 0, 255, 255, 255, 0, 255, 255, 255, 0, 255, 255, 255, 0, 255, 255];
        Assert.Equal(expected, GpuReadback.ToRgba(device, target, 2, 2));
        AssertValidated(device);
    }

    [NativeFact]
    public void FramebufferShapeRefusalIdentifiesTheMismatchedAttachment()
    {
        using var device = Open();
        using var first = device.Factory.CreateTexture(new(2, 2, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        using var other = device.Factory.CreateTexture(new(1, 2, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        var refusal = Assert.Throws<GpuFramebufferException>(() => device.Factory.CreateFramebuffer(null, first, other));
        Assert.Equal(GpuFramebufferRefusal.AttachmentShapeMismatch, refusal.Reason);
        Assert.Equal("colour attachment 1", refusal.Attachment);
        Assert.Equal(1u, refusal.Width);
        Assert.Equal(2u, refusal.ExpectedWidth);
        Assert.Equal(2u, refusal.Height);
        Assert.Equal(2u, refusal.ExpectedHeight);
        Assert.Equal(1u, refusal.SampleCount);
        Assert.Equal(1u, refusal.ExpectedSampleCount);

        using var matching = device.Factory.CreateTexture(new(2, 2, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        using var framebuffer = device.Factory.CreateFramebuffer(null, first, matching);
        Assert.Equal(first.Width, framebuffer.Width);
        Assert.Equal(first.Height, framebuffer.Height);
        AssertValidated(device);
    }
}
