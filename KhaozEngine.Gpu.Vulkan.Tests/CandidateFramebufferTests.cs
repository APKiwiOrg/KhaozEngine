using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void AttachmentSampleMaskFallsBackToTheCommonCount()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AttachmentProfile);
        using var device = Open();
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        Assert.Contains(GpuTextureUsage.RenderTarget, device.Capabilities.GetAttachmentUsages(format)!);
        Assert.Equal(GpuSampleCounts.One, device.Capabilities.SupportedMsaaSampleCounts);
        var failure = Assert.Throws<ArgumentException>(() =>
            device.Factory.CreateTexture(new(2, 2, format, GpuTextureUsage.RenderTarget, sampleCount: 4)));
        Assert.Equal("d", failure.ParamName);

        using var texture = device.Factory.CreateTexture(new(2, 2, format, GpuTextureUsage.RenderTarget));
        Assert.Equal(1u, texture.SampleCount);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void AttachmentUsageProfileDistinguishesSamplingAndUnreportedSupport()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AttachmentProfile);
        using var device = Open();
        const GpuTextureUsage color = GpuTextureUsage.RenderTarget;
        const GpuTextureUsage sampled = GpuTextureUsage.Sampled | color;
        const GpuPixelFormat attachmentOnly = GpuPixelFormat.B8G8R8A8UNorm;
        const GpuPixelFormat sampleable = GpuPixelFormat.R8G8B8A8UNorm;
        const GpuPixelFormat unsupported = GpuPixelFormat.R8UNorm;

        Assert.Null(default(GpuCapabilities).GetAttachmentUsages(sampleable));
        Assert.Empty(device.Capabilities.GetAttachmentUsages((GpuPixelFormat)32)!);
        Assert.Empty(device.Capabilities.GetAttachmentUsages(unsupported)!);
        var unsupportedAttachment = Assert.Throws<VulkanFeatureException>(() =>
            device.Factory.CreateTexture(new(2, 2, unsupported, color)));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, unsupportedAttachment.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTexture), unsupportedAttachment.FeatureName);
        Assert.Equal([color], device.Capabilities.GetAttachmentUsages(attachmentOnly)!);
        Assert.Contains(sampled, device.Capabilities.GetAttachmentUsages(sampleable)!);
        var depthUsages = device.Capabilities.GetAttachmentUsages(GpuPixelFormat.R32Float)!;
        Assert.Contains(GpuTextureUsage.DepthStencil, depthUsages);
        Assert.DoesNotContain(GpuTextureUsage.DepthStencil | GpuTextureUsage.Sampled, depthUsages);
        using var texture = device.Factory.CreateTexture(new(2, 2, attachmentOnly, color));
        using var sampledTexture = device.Factory.CreateTexture(new(2, 2, sampleable, sampled));
        var failure = Assert.Throws<VulkanFeatureException>(() =>
            device.Factory.CreateTexture(new(2, 2, attachmentOnly, sampled)));
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, failure.Reason);
        Assert.Equal(nameof(IGpuResourceFactory.CreateTexture), failure.FeatureName);
        AssertValidated(device);
    }

    [NativeFact]
    public void NewColorAttachmentReadsAsTransparentBlack()
    {
        using var device = Open();
        using var target = device.Factory.CreateTexture(new(2, 2, GpuPixelFormat.R8G8B8A8UNorm,
            GpuTextureUsage.RenderTarget));
        Assert.Equal(new byte[16], GpuReadback.ToRgba(device, target, 2, 2));
        AssertValidated(device);
    }

    [NativeFact]
    public void FramebufferBindChecksRecordingAndDisposalBeforeTheArgument()
    {
        using var device = Open();
        using var commands = device.Factory.CreateCommandList();
        var outside = Assert.Throws<GpuRecordingStateException>(() => commands.SetFramebuffer(null!));
        Assert.Equal(GpuRecordingStateRefusal.CommandOutsideRecording, outside.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, outside.Backend);
        Assert.Equal("Binding a framebuffer", outside.Command);

        commands.Begin();
        var missing = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.SetFramebuffer(null!));
        Assert.Equal(GpuResourceOwnershipRefusal.MissingResource, missing.Reason);
        Assert.Equal("framebuffer", missing.ParamName);
        commands.End();

        commands.Dispose();
        Assert.ThrowsAny<ObjectDisposedException>(() => commands.SetFramebuffer(null!));
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void FramebufferBoundsIdentifyRequestedCountAndExtent()
    {
        using var fixture = new CandidateFixture();
        fixture.Invoke(CandidateFixture.Command.AttachmentProfile);
        using var device = Open();
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        const GpuTextureUsage usage = GpuTextureUsage.RenderTarget;
        using var first = device.Factory.CreateTexture(new(2, 2, format, usage));
        using var second = device.Factory.CreateTexture(new(2, 2, format, usage));
        using var third = device.Factory.CreateTexture(new(2, 2, format, usage));
        using var wide = device.Factory.CreateTexture(new(3, 2, format, usage));
        using var atLimit = device.Factory.CreateFramebuffer(null, first, second);

        var count = Assert.Throws<GpuFramebufferException>(() =>
            device.Factory.CreateFramebuffer(null, first, second, third));
        Assert.Equal(GpuFramebufferRefusal.ColourAttachmentCountExceeded, count.Reason);
        Assert.Equal("colour", count.ParamName);
        Assert.Equal(3, count.ColourAttachmentCount);
        Assert.Equal(2u, count.MaxColourAttachmentCount);

        var width = Assert.Throws<GpuFramebufferException>(() =>
            device.Factory.CreateFramebuffer(null, wide));
        Assert.Equal(GpuFramebufferRefusal.ExtentExceeded, width.Reason);
        Assert.Equal("colour", width.ParamName);
        Assert.Equal(3u, width.Width);
        Assert.Equal(2u, width.Height);
        Assert.Equal(2u, width.MaxWidth);
        Assert.Null(width.MaxHeight);

        using var depth = device.Factory.CreateTexture(new(2, 4, GpuPixelFormat.R32Float, GpuTextureUsage.DepthStencil));
        var height = Assert.Throws<GpuFramebufferException>(() =>
            device.Factory.CreateFramebuffer(depth));
        Assert.Equal(GpuFramebufferRefusal.ExtentExceeded, height.Reason);
        Assert.Equal("depth", height.ParamName);
        Assert.Equal(2u, height.Width);
        Assert.Equal(4u, height.Height);
        Assert.Null(height.MaxWidth);
        Assert.Equal(3u, height.MaxHeight);
        AssertValidated(device);
    }

    [NativeFact]
    public void FramebufferDuplicateIdentifiesSlotAndTextureToken()
    {
        using var device = Open();
        const GpuPixelFormat format = GpuPixelFormat.R8G8B8A8UNorm;
        const GpuTextureUsage usage = GpuTextureUsage.RenderTarget;
        using var texture = device.Factory.CreateTexture(new(2, 2, format, usage));
        using var other = device.Factory.CreateTexture(new(2, 2, format, usage));
        using var framebuffer = device.Factory.CreateFramebuffer(null, texture, other);
        var duplicate = Assert.Throws<GpuFramebufferException>(() =>
            device.Factory.CreateFramebuffer(null, texture, texture));
        Assert.Equal(GpuFramebufferRefusal.DuplicateAttachment, duplicate.Reason);
        Assert.Equal("colour", duplicate.ParamName);
        Assert.Equal(1u, duplicate.AttachmentIndex);
        Assert.Equal(((CppGpuTexture)texture).Handle, duplicate.AttachmentToken);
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
