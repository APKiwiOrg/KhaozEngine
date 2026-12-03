using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// THE WIRING INSIDE THE NATIVE VULKAN DEVICE, driven through the device's own public seam members for the
    /// first time (https://github.com/APKiwiOrg/KhaozEngine/issues/550). Two claims, six call sites:
    ///
    /// <para><b>V-M10: EVERY DEVICE-LEVEL READ FLUSHES THE SETUP COMMAND BUFFER FIRST.</b> The device records a
    /// texture's creation-time clear and its first-ever layout transition into one device-owned command buffer and
    /// submits nothing, so a render target created and immediately read back would see memory nothing wrote unless
    /// the read flushes first. The flush is one call at each of six sites, and until this file existed all six were
    /// carried by inspection: <c>VulkanSetupBufferTests</c> calls <c>Setup.Flush()</c> itself, which is the
    /// subsystem rather than the device path.</para>
    ///
    /// <para><b>V-C8: <c>Map(staging, Read)</c> THEN WAITS ON THE TIMELINE, COUNTED AS A DRAIN.</b> Direct3D 11's
    /// <c>Map(READ)</c> blocks by definition, so this is where Vulkan has to be explicit about what the other API
    /// did implicitly. Getting it wrong hands back a pointer to bytes the copy has not written, which reads as an
    /// intermittently wrong golden rather than as a failure. A WRITE map deliberately does not wait, and that half
    /// is asserted too, because a drain on every map would be indistinguishable from a correct one on a green
    /// suite and would serialise every write behind the queue.</para>
    ///
    /// <para><b>THE ORDER IS READ OFF THE TIMELINE VALUES, not off a call log.</b> Every submission takes the
    /// timeline's next value inside the lock that orders <c>vkQueueSubmit</c>, so a lower value IS an earlier
    /// submission. The setup batch carrying value 1 and the frame's list carrying value 2 is the flush-first rule
    /// stated in the only currency the queue has.</para>
    /// </summary>
    public sealed class VulkanDeviceWiringTests
    {
        // ---- V-M10, the two submit overloads -------------------------------------------------------------

        /// <summary>
        /// <c>Submit</c> puts the setup batch on the queue BEFORE the frame's list, so the creations and
        /// transitions made since the last flush execute before the frame that reads them.
        /// </summary>
        [Fact]
        public void SubmittingAList_FlushesTheSetupBatchAheadOfIt()
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuTexture target = fixture.OpenSetupWork();
            using VulkanCommandList list = fixture.RecordedList();
            ulong sealedBuffer = list.SealedBuffer;

            Assert.Empty(fixture.CommandApi.Submissions);

            fixture.Device.Submit(list);

            Assert.Equal(2, fixture.CommandApi.Submissions.Count);
            Assert.Equal(sealedBuffer, fixture.CommandApi.Submissions[1].Buffer);
            Assert.NotEqual(sealedBuffer, fixture.CommandApi.Submissions[0].Buffer);
            Assert.True(fixture.CommandApi.Submissions[0].Value < fixture.CommandApi.Submissions[1].Value);
            Assert.Single(fixture.SetupSink.Clears);
        }

        /// <summary>The fenced overload does the same thing in the same order, which is worth its own row: the two
        /// overloads are separate call sites and a flush lost from one of them would leave the other green.
        /// </summary>
        [Fact]
        public void SubmittingAListWithAFence_FlushesTheSetupBatchAheadOfIt()
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuTexture target = fixture.OpenSetupWork();
            using VulkanCommandList list = fixture.RecordedList();
            ulong sealedBuffer = list.SealedBuffer;
            IGpuFence fence = fixture.Device.Factory.CreateFence();

            fixture.Device.Submit(list, fence);

            Assert.Equal(2, fixture.CommandApi.Submissions.Count);
            Assert.Equal(sealedBuffer, fixture.CommandApi.Submissions[1].Buffer);
            Assert.True(fixture.CommandApi.Submissions[0].Value < fixture.CommandApi.Submissions[1].Value);
        }

        // ---- V-M10, the explicit drain -------------------------------------------------------------------

        /// <summary>
        /// <c>WaitForIdle</c> is a device-level read, so it flushes and then waits for what it just queued. The
        /// order is the whole claim: waiting first would return having drained a queue the clear was never on.
        /// </summary>
        [Fact]
        public void WaitingForIdle_FlushesTheSetupBatchAndThenWaitsForIt()
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuTexture target = fixture.OpenSetupWork();

            fixture.Device.WaitForIdle();

            Assert.Single(fixture.CommandApi.Submissions);
            Assert.Equal(1, fixture.Semaphore.WaitCount);
            Assert.Equal(fixture.CommandApi.Submissions[0].Value, fixture.Semaphore.LastWaitValue);
            Assert.Single(fixture.SetupSink.Clears);
        }

        /// <summary>A read with nothing open submits nothing, which is every frame boundary after a load. The
        /// flush costs one field read, which is what lets all six sites afford to ask.</summary>
        [Fact]
        public void WaitingForIdleWithNothingOpen_SubmitsNothingAndWaitsForNothing()
        {
            using var fixture = new VulkanDeviceFixture();

            fixture.Device.WaitForIdle();

            Assert.Empty(fixture.CommandApi.Submissions);
            Assert.Equal(0, fixture.Semaphore.WaitCount);
            Assert.Equal(0, fixture.Device.Counters.DrainCount);
        }

        // ---- V-M10 and V-C8, the two map overloads -------------------------------------------------------

        /// <summary>
        /// Mapping a staging TEXTURE for read flushes the setup batch and then waits on the value that batch was
        /// submitted at. Both halves in one row, because the drain is only correct BECAUSE the flush preceded it:
        /// a wait taken first would cover a queue the clear had not reached.
        /// </summary>
        [Fact]
        public void MappingAStagingTextureForRead_FlushesAndThenDrains()
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuTexture staging = fixture.StagingTexture();
            using IGpuTexture target = fixture.OpenSetupWork();

            Assert.Empty(fixture.CommandApi.Submissions);

            fixture.Device.Map(staging, GpuMapMode.Read);
            fixture.Device.Unmap(staging);

            Assert.Single(fixture.CommandApi.Submissions);
            Assert.Equal(1, fixture.Semaphore.WaitCount);
            Assert.Equal(fixture.CommandApi.Submissions[0].Value, fixture.Semaphore.LastWaitValue);
            Assert.Equal(1, fixture.Device.Counters.DrainCount);
        }

        /// <summary>The buffer overload is a separate call site and gets its own row, for the reason the fenced
        /// submit does.</summary>
        [Fact]
        public void MappingAStagingBufferForRead_FlushesAndThenDrains()
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuBuffer staging = fixture.StagingBuffer();
            using IGpuTexture target = fixture.OpenSetupWork();

            fixture.Device.Map(staging, GpuMapMode.Read);
            fixture.Device.Unmap(staging);

            Assert.Single(fixture.CommandApi.Submissions);
            Assert.Equal(1, fixture.Semaphore.WaitCount);
            Assert.Equal(fixture.CommandApi.Submissions[0].Value, fixture.Semaphore.LastWaitValue);
            Assert.Equal(1, fixture.Device.Counters.DrainCount);
        }

        /// <summary>
        /// A WRITE MAP FLUSHES AND DOES NOT WAIT, which is the half of V-C8 a suite that only checked the read
        /// path could not tell from a device that waits on everything. A write map hands back memory the CALLER is
        /// about to fill, and the seam's contract for an off-timeline write is that it lands when you call it.
        /// </summary>
        [Theory]
        [InlineData(GpuMapMode.Write)]
        [InlineData(GpuMapMode.ReadWrite)]
        public void MappingAStagingTexture_DrainsOnlyWhenTheModeReads(GpuMapMode mode)
        {
            using var fixture = new VulkanDeviceFixture();
            using IGpuTexture staging = fixture.StagingTexture();
            using IGpuTexture target = fixture.OpenSetupWork();

            fixture.Device.Map(staging, mode);
            fixture.Device.Unmap(staging);

            // The flush happens on every mode: the batch reached the queue either way.
            Assert.Single(fixture.CommandApi.Submissions);

            bool reads = mode != GpuMapMode.Write;
            Assert.Equal(reads ? 1 : 0, fixture.Semaphore.WaitCount);
            Assert.Equal(reads ? 1 : 0, fixture.Device.Counters.DrainCount);
        }

        /// <summary>
        /// A MAP ON A LOST DEVICE IS REFUSED RATHER THAN SERVED
        /// (https://github.com/APKiwiOrg/KhaozEngine/issues/551). Both overloads used to guard the DISPOSED flag
        /// alone, which says the consumer let the device go and answers false for a device the driver took: the
        /// pointer a staging resource carries addresses a host-visible chunk that went with it, and the invalidate
        /// on the read path is a native call against memory the driver has released.
        ///
        /// <para><b>WHAT IS PINNED HERE IS THE GUARD, NOT THE SYMPTOM.</b> A dangling pointer read is undefined
        /// rather than failed, so only a real device that really lost itself can show the original behaviour, and
        /// that is the hosted <c>vulkan-native</c> leg's to see rather than any device-free rig's. What a fake
        /// liveness token can prove, and what actually keeps the guard from being deleted, is that a dead device
        /// refuses by name, drains nothing and submits nothing.</para>
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MappingOnALostDevice_IsRefusedAndFlushesNothing(bool latchLoss)
        {
            var liveness = new DeviceLiveness();
            var latch = new VulkanDeviceLossLatch(liveness,
                new VulkanDeviceLossLatchTests.FakeFault("fault address 0x12"));
            using var fixture = new VulkanDeviceFixture(nonCoherentReadback: true, liveness: liveness, loss: latch);
            using IGpuTexture staging = fixture.StagingTexture();
            using IGpuBuffer buffer = fixture.StagingBuffer();
            using IGpuTexture target = fixture.OpenSetupWork();

            if (latchLoss) latch.Check(Silk.NET.Vulkan.Result.ErrorDeviceLost, "vkMapMemory");
            else fixture.Liveness.MarkDead();

            var texture = Assert.Throws<VulkanDeviceMapException>(
                () => fixture.Device.Map(staging, GpuMapMode.Read));
            var written = Assert.Throws<VulkanDeviceMapException>(
                () => fixture.Device.Map(buffer, GpuMapMode.Write));
            var image = Assert.Throws<VulkanDeviceMapException>(
                () => fixture.Device.Map(target, GpuMapMode.Read));

            // The reason travels with the refusal, which is the whole difference between this and a null check.
            foreach (var refusal in new[] { texture, written, image })
            {
                Assert.Equal(latchLoss ? VulkanDeviceMapRefusal.LossLatched : VulkanDeviceMapRefusal.DeadWithoutLossRecord, refusal.Reason);
                Assert.Equal(latchLoss ? "VK_ERROR_DEVICE_LOST at vkMapMemory (fault address 0x12)" : null, refusal.LossReason);
                Assert.Equal(latchLoss ? "vkMapMemory" : null, refusal.LossSite);
                Assert.Equal(latchLoss ? (int)Silk.NET.Vulkan.Result.ErrorDeviceLost : (int?)null, refusal.ResultCode);
                Assert.IsAssignableFrom<InvalidOperationException>(refusal);
            }

            // AND THE REFUSAL IS THE FIRST THING EITHER ONE DOES: no flush, no drain, no native call on a device
            // the driver has already taken.
            Assert.Empty(fixture.CommandApi.Submissions);
            Assert.Empty(fixture.MemoryApi.Flushes);
            Assert.Empty(fixture.MemoryApi.Invalidates);
            Assert.Equal(0, fixture.Semaphore.WaitCount);
            Assert.Equal(0, fixture.Device.Counters.DrainCount);
        }

        /// <summary>A disposed device is refused ahead of a texture's staging usage and an upload's payload.</summary>
        [Fact]
        public void ADisposedDevice_IsRefusedBeforeTextureUsageAndPayload()
        {
            var fixture = new VulkanDeviceFixture();
            IGpuTexture image = fixture.OpenSetupWork();
            IGpuFence fence = fixture.Device.Factory.CreateFence();
            image.Dispose();
            fence.Dispose();
            fixture.Dispose();

            Assert.All(new Action[]
            {
                () => fixture.Device.Map(image, GpuMapMode.Read),
                () => fixture.Device.MapForRead(image, fence),
                () => fixture.Device.Unmap(image),
                () => fixture.Device.UpdateTexture(image, [], 0, 0, image.Width, image.Height),
            }, call => Assert.Throws<ObjectDisposedException>(call));
        }

        [Fact]
        public void UnmappingAfterDeviceLoss_ClosesBothWriteMapsWithoutFlushing()
        {
            var liveness = new DeviceLiveness();
            var semaphore = new FakeVulkanTimelineSemaphore();
            var timeline = new VulkanTimeline(semaphore, liveness);
            var memoryApi = new FakeVulkanDeviceMemoryApi();
            var commandApi = new FakeVulkanCommandApi();
            var resourceApi = new FakeVulkanResourceApi();
            var setupSink = new FakeVulkanSetupSink();
            var descriptorApi = new FakeVulkanDescriptorApi();
            var shaderApi = new FakeVulkanShaderApi();
            var pipelineApi = new FakeVulkanPipelineApi();
            var facts = new VulkanMemoryFacts(
                [
                    new(0, 0, VulkanMemoryTrait.DeviceLocal),
                    new(1, 1, VulkanMemoryTrait.HostVisible),
                    new(2, 1, VulkanMemoryTrait.HostVisible | VulkanMemoryTrait.HostCached),
                ],
                NonCoherentAtomSize: 64,
                MaxAllocationCount: 4096);
            using VulkanGpuDevice device = VulkanGpuDevice.CreateOverSeams(
                liveness, timeline, memoryApi, facts, commandApi, resourceApi, setupSink, descriptorApi,
                shaderApi, pipelineApi, VulkanDeviceFixture.Capabilities);
            using IGpuTexture texture = device.Factory.CreateTexture(new GpuTextureDescription(
                4, 4, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
            using IGpuBuffer buffer = device.Factory.CreateBuffer(
                new GpuBufferDescription(256, GpuBufferUsage.Staging));

            device.Map(texture, GpuMapMode.Write);
            device.Map(buffer, GpuMapMode.Write);
            try
            {
                liveness.MarkDead();
            }
            finally
            {
                device.Unmap(texture);
                device.Unmap(buffer);
            }

            Assert.Empty(memoryApi.Flushes);
            Assert.Equal(GpuStagingMapRefusal.NotMapped,
                Assert.Throws<GpuStagingMapStateException>(() => device.Unmap(texture)).Reason);
            Assert.Equal(GpuStagingMapRefusal.NotMapped,
                Assert.Throws<GpuStagingMapStateException>(() => device.Unmap(buffer)).Reason);
        }

        // ---- The hook's own contract ---------------------------------------------------------------------

        /// <summary>
        /// A DEVICE BUILT OVER FAKE SEAMS REFUSES A COMMAND LIST BY NAME. The five recording seams are loaded
        /// <c>Vk</c> entry points and this device holds no instance, so the refusal is the honest answer and a
        /// <c>NullReferenceException</c> would not be. Asserted so the hook's one documented limitation stays a
        /// contract rather than a comment.
        /// </summary>
        [Fact]
        public void ADeviceBuiltOverSeams_RefusesToCreateACommandList()
        {
            using var fixture = new VulkanDeviceFixture();

            var ex = Assert.Throws<VulkanDeviceWiringException>(
                () => fixture.Device.Factory.CreateCommandList());

            Assert.Equal(VulkanDeviceWiringRefusal.InstanceMissing, ex.Reason);
            Assert.Equal("VkInstance", ex.NativeObjectKind);
            Assert.IsAssignableFrom<InvalidOperationException>(ex);
        }

        /// <summary>
        /// A DEVICE BUILT OVER FAKE SEAMS TEARS ITSELF DOWN, with nothing killed first. Teardown's native path
        /// reads <c>Instance</c> on its first statement, so a device holding no lease has to be routed past it by
        /// the lease rather than by the liveness token, and the failure this row is written against is what
        /// happens otherwise: <c>Dispose</c> throws with the disposed flag already set, the next call returns
        /// silently, and the maps, the setup buffer, the descriptors, the modules, the pipelines and the timeline
        /// are never released. The semaphore is the one release visible from here, because the timeline owns it
        /// and destroys it through the fake this rig handed in.
        /// </summary>
        [Fact]
        public void ADeviceBuiltOverSeams_TearsItselfDownWithNothingKilledFirst()
        {
            using var fixture = new VulkanDeviceFixture();
            using (fixture.OpenSetupWork()) { }

            Assert.False(fixture.Liveness.IsDead);
            Assert.False(fixture.Semaphore.Disposed);

            fixture.Device.Dispose();

            Assert.Equal(1, fixture.Semaphore.DisposeCount);
            Assert.Single(fixture.PipelineApi.DestroyedCaches);
        }
    }
}
