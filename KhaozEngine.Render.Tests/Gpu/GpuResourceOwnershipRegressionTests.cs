using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class GpuResourceOwnershipRegressionTests
{
    [Fact]
    public void VulkanReadbackRefusesAnotherDevicesStagingBuffer()
    {
        using var fixture = new VulkanDeviceFixture();
        using var other = new VulkanDeviceFixture();
        using IGpuBuffer foreign = other.StagingBuffer();
        using IGpuBuffer own = fixture.StagingBuffer();
        using IGpuFence completion = fixture.Device.Factory.CreateFence();
        using VulkanCommandList commands = fixture.RecordedList();
        fixture.Device.Submit(commands, completion);
        fixture.Semaphore.Completed = fixture.CommandApi.Submissions[^1].Value;

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => fixture.Device.TryReadBuffer(foreign, completion, 0, Span<byte>.Empty));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, refusal.Reason);
        Assert.Equal("staging", refusal.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
        Assert.Equal("buffer", refusal.ResourceKind);
        Assert.Equal("TryReadBuffer", refusal.Context);
        Assert.True(fixture.Device.TryReadBuffer(own, completion, 0, Span<byte>.Empty));
    }

    [Fact]
    public void VulkanPipelineLayoutRefusesAMissingSlot()
    {
        var api = new FakeVulkanDescriptorApi();
        var setLayouts = new VulkanDescriptorSetLayoutCache(api);
        var cache = new VulkanPipelineLayoutCache(api, maxDynamicUniformBuffers: 0);
        using var layout = new VulkanResourceLayout(setLayouts, new GpuResourceLayoutDescription());

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => cache.GetOrCreate(new VulkanResourceLayout[] { layout, null! }));
        Assert.Equal(GpuResourceOwnershipRefusal.MissingResource, refusal.Reason);
        Assert.Equal("layouts", refusal.ParamName);
        Assert.Equal("resource layout", refusal.ResourceKind);
        Assert.Equal("pipeline layout", refusal.Context);
        Assert.Equal(1, refusal.ResourceIndex);
        Assert.NotEqual(0UL, cache.GetOrCreate(new[] { layout, layout }));
    }

    [Fact]
    public void VulkanSwapchainCopyRefusesAForeignCommandListOnAValidRequest()
    {
        var window = new VulkanWindowedParts(new FakeVulkanSurfaceApi(), new FakeVulkanSwapchainApi(),
            FakeVulkanSurfaceApi.Handle, new VulkanExtent(1280, 720), true, VulkanAcquireMode.Semaphore);
        using var fixture = new VulkanDeviceFixture(windowed: window);
        fixture.Device.SwapchainCopySourceRequested = true;
        fixture.Device.Present();
        Assert.True(fixture.Device.SwapchainCopyable);
        IGpuFramebuffer framebuffer = fixture.Device.SwapchainFramebuffer!;
        using IGpuTexture destination = fixture.Device.Factory.CreateTexture(new GpuTextureDescription(
            framebuffer.Width, framebuffer.Height, framebuffer.Outputs.Colour[0], GpuTextureUsage.Sampled));
        using var foreign = new NullGpuCommandList();

        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
            () => fixture.Device.CopySwapchainColor(foreign, destination));
        Assert.Equal(GpuResourceOwnershipRefusal.ForeignBackend, refusal.Reason);
        Assert.Equal("commands", refusal.ParamName);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
        Assert.Equal(typeof(NullGpuCommandList), refusal.ActualType);
        Assert.Equal("command list", refusal.ResourceKind);
        Assert.Equal("CopySwapchainColor", refusal.Context);

        var resources = new VulkanResourceFixture();
        using var own = new VulkanCommandList(
            new VulkanCommandPoolRing(fixture.CommandApi, fixture.FramesInFlight, fixture.Timeline,
                fixture.Device.Backpressure), fixture.Device.Retired, render: resources.RenderApi,
            layouts: new VulkanLayoutTracker(resources.Barriers), transfers: resources.TransferSink);
        own.Begin();
        own.SetFramebuffer(framebuffer);
        fixture.Device.CopySwapchainColor(own, destination);
        own.End();
        Assert.Equal(((VulkanTexture)destination).Image,
            Assert.Single(resources.TransferSink.ImageCopies).Destination);
    }
}
