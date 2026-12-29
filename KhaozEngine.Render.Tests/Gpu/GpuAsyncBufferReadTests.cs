using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>The device-free half of <c>IGpuDevice.TryReadBuffer</c>: the seam default and fence ownership.</summary>
    public sealed class GpuAsyncBufferReadTests
    {
        const uint StagingBytes = 16;

        [Fact]
        public void TheSeamDefault_RefusesRatherThanPretendingToRead()
        {
            IGpuDevice device = new FakeGpuDevice();
            using var staging = new FakeBuffer(StagingBytes);
            var destination = new byte[4];

            Assert.Throws<NotSupportedException>(
                () => device.TryReadBuffer(staging, new RecordedFence(), 0, destination));
        }

        [Fact]
        public void MetalAndVulkanFences_RefuseAForeignOwnerAndADisposedFence()
        {
            var metalOwner = new MetalTimeline(new FakeMetalSharedEvent(), new FakeMetalDeviceLiveness());
            var metalOther = new MetalTimeline(new FakeMetalSharedEvent(), new FakeMetalDeviceLiveness());
            var metal = new MetalGpuFence(metalOwner);
            metal.RequireOwner(metalOwner);
            Assert.Equal("completion", Assert.Throws<GpuResourceOwnershipArgumentException>(
                () => metal.RequireOwner(metalOther)).ParamName);
            metal.Dispose();
            Assert.Throws<ObjectDisposedException>(() => metal.RequireOwner(metalOwner));

            using var vulkanOwner = new VulkanTimeline(new FakeVulkanTimelineSemaphore());
            using var vulkanOther = new VulkanTimeline(new FakeVulkanTimelineSemaphore());
            VulkanGpuFence vulkan = vulkanOwner.CreateFence();
            vulkan.RequireOwner(vulkanOwner);
            Assert.Equal("completion", Assert.Throws<GpuResourceOwnershipArgumentException>(
                () => vulkan.RequireOwner(vulkanOther)).ParamName);
            vulkan.Dispose();
            Assert.Throws<ObjectDisposedException>(() => vulkan.RequireOwner(vulkanOwner));
        }

        // A fence from no backend at all.
        sealed class RecordedFence : IGpuFence
        {
            public bool Signaled => true;

            public void Reset()
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
