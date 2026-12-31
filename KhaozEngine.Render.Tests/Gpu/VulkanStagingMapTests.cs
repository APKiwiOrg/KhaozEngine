using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// THE STAGING <c>Map</c> AND <c>Unmap</c> PAIR, minus the device: what a mapping answers with, the two
    /// refusals a caller can earn, and the row-by-row write a device-level <c>UpdateTexture</c> on a STAGING
    /// texture is.
    ///
    /// <para><b>THERE IS NO <c>vkMapMemory</c> ANYWHERE ON THIS PATH.</b> Host-visible chunks are mapped once at
    /// chunk creation and never unmapped (V-M3), so a map here is a pointer plus an offset. Anyone porting the
    /// Direct3D 11 backend's map lifecycle across is porting a workaround for a restriction Vulkan does not
    /// have.</para>
    /// </summary>
    public sealed class VulkanStagingMapTests
    {
        static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(30);
        // Bounds a whole contended scenario, so a regression holding the map gate fails rather than hangs the host.
        static readonly TimeSpan ScenarioWatchdog = TimeSpan.FromMinutes(2);

        /// <summary>
        /// A TEXTURE MAPPING ANSWERS WITH THE SOFTWARE LAYOUT'S OWN NUMBERS (V-C7): the base plus the subresource
        /// offset, the row pitch every golden de-strides with, and the subresource's size. Not the buffer's whole
        /// size, which for a mipped or layered staging texture would let a caller read into the next subresource.
        /// </summary>
        [Fact]
        public void ATextureMapping_CarriesTheSubresourcesOwnPitchAndSize()
        {
            var shape = new VulkanStagingShape(16, 16, 5, 2, GpuPixelFormat.R8G8B8A8UNorm);
            VulkanSubresourceLayout layout = VulkanStagingLayout.For(shape, 1, 1);

            MappedData mapped = VulkanStagingMaps.ForTexture(0x1000, layout);

            Assert.Equal((nint)(0x1000 + (long)layout.Offset), mapped.Data);
            Assert.Equal(32u, mapped.RowPitch);
            Assert.Equal(256u, mapped.SizeInBytes);
        }

        /// <summary>
        /// A BUFFER'S ROW PITCH IS ITS SIZE, which is what the seam already documents ("RowPitch is meaningless for
        /// a buffer, it equals the size"). It is answered that way rather than as zero because
        /// <c>GpuReadback.ReadBuffer</c> and the Veldrid path both read it, and a zero would turn a stride into a
        /// division by nothing.
        /// </summary>
        [Fact]
        public void ABufferMapping_ReportsItsSizeAsItsRowPitch()
        {
            MappedData mapped = VulkanStagingMaps.ForBuffer(0x2000, 4096);

            Assert.Equal((nint)0x2000, mapped.Data);
            Assert.Equal(4096u, mapped.RowPitch);
            Assert.Equal(4096u, mapped.SizeInBytes);
        }

        /// <summary>
        /// MAPPING TWICE IS REFUSED BY NAME. Vulkan reports nothing at all here: the second map would hand back the
        /// same pointer and the second reader would see whatever the first left behind, so a readback that quietly
        /// returns the previous frame's pixels is the shape this takes in the field.
        /// </summary>
        [Fact]
        public void MappingTwice_IsRefused()
        {
            var maps = new VulkanStagingMaps();
            var resource = new object();

            maps.Open(resource, GpuMapMode.Read);

            GpuStagingMapStateException ex = Assert.Throws<GpuStagingMapStateException>(
                () => maps.Open(resource, GpuMapMode.Write));
            Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, ex.Reason);
            Assert.Equal(GpuBackendKind.VulkanNative, ex.Backend);
            Assert.Equal(GpuMapMode.Read, ex.ExistingMode);
            Assert.Equal(GpuMapMode.Write, ex.RequestedMode);
            Assert.Equal(1, maps.OpenCount);
        }

        [Fact]
        public void AReadMapCanCloseWhileTheTransientReaderStillOwnsItsCopy()
        {
            var maps = new VulkanStagingMaps();
            var resource = new object();

            Assert.True(maps.TryBeginReadback(resource));
            try
            {
                maps.Open(resource, GpuMapMode.Read);
                Assert.Equal(GpuMapMode.Read, maps.Close(resource));
                Assert.False(maps.TryBeginReadback(resource));
                var error = Assert.Throws<GpuStagingMapStateException>(() => maps.Open(resource, GpuMapMode.Write));
                Assert.Equal(GpuStagingMapRefusal.AlreadyMapped, error.Reason);
                Assert.Equal(GpuBackendKind.VulkanNative, error.Backend);
                Assert.Equal(GpuMapMode.Read, error.ExistingMode);
                Assert.Equal(GpuMapMode.Write, error.RequestedMode);
            }
            finally
            {
                maps.EndReadback(resource);
            }

            maps.Open(resource, GpuMapMode.Write);
            Assert.Equal(GpuMapMode.Write, maps.Close(resource));
        }

        [Fact]
        public void AFailedMapCannotCancelAReplacementLease()
        {
            var maps = new VulkanStagingMaps();
            var resource = new object();
            ulong interrupted = maps.Open(resource, GpuMapMode.Read);
            maps.Close(resource);
            maps.Open(resource, GpuMapMode.Write);

            maps.CancelOpen(resource, interrupted);

            Assert.Equal(GpuMapMode.Write, maps.Close(resource));
        }

        [Fact]
        public Task AReadMapInvalidatesTheWholeNonCoherentBufferAfterTheCopy()
            => DedicatedThread.Run(() => CheckNonCoherentMapDuringReadback(dispose: false)).WaitAsync(ScenarioWatchdog);

        [Fact]
        public Task DisposingTheDeviceCancelsAWaitingReadMapWithoutInvalidating()
            => DedicatedThread.Run(() => CheckNonCoherentMapDuringReadback(dispose: true)).WaitAsync(ScenarioWatchdog);

        static async Task CheckNonCoherentMapDuringReadback(bool dispose)
        {
            using var waitEntered = new ManualResetEventSlim();
            var maps = new VulkanStagingMaps(waitEntered);
            using var fixture = new VulkanDeviceFixture(nonCoherentReadback: true, stagingMaps: maps);
            using var staging = Assert.IsType<VulkanBuffer>(fixture.StagingBuffer());
            IGpuDevice device = fixture.Device;
            var allocation = staging.Allocation;

            Assert.True(maps.TryBeginReadback(staging));
            var entered = DedicatedThread.Run(() => waitEntered.Wait());
            var mapping = DedicatedThread.Run(() => device.Map(staging, GpuMapMode.Read));
            try
            {
                Assert.Same(entered, await Task.WhenAny(entered, mapping).WaitAsync(Watchdog));
                Assert.Empty(fixture.MemoryApi.Invalidates);
                Assert.False(mapping.IsCompleted);

                if (dispose)
                {
                    await DedicatedThread.Run(() => device.Dispose()).WaitAsync(Watchdog);
                    var refusal = await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
                    {
                        _ = await mapping.WaitAsync(Watchdog);
                    });
                    Assert.Equal(device.GetType().FullName, refusal.ObjectName);
                    Assert.Empty(fixture.MemoryApi.Invalidates);
                    return;
                }

                await DedicatedThread.Run(() => maps.EndReadback(staging)).WaitAsync(Watchdog);
                var mapped = await mapping.WaitAsync(Watchdog);
                Assert.Equal(staging.MappedPointer, mapped.Data);
                Assert.Contains(new FakeVulkanMappedRange(allocation.Memory, allocation.Offset, allocation.Size),
                    fixture.MemoryApi.Invalidates);
                device.Unmap(staging);
            }
            finally
            {
                await DedicatedThread.Run(() => maps.EndReadback(staging)).WaitAsync(Watchdog);
                waitEntered.Set();
                await entered;
                _ = await Record.ExceptionAsync(() => mapping.WaitAsync(Watchdog));
            }
        }

        [Fact]
        public void ADisposedStagingBufferIsRefused()
        {
            using var fixture = new VulkanDeviceFixture();
            var staging = fixture.StagingBuffer();
            staging.Dispose();

            Assert.Throws<ObjectDisposedException>(() => fixture.Device.Map(staging, GpuMapMode.Read));
        }

        [Fact]
        public void AStagingBufferFromADifferentVulkanDeviceIsRefused()
        {
            using var owner = new VulkanDeviceFixture();
            using var other = new VulkanDeviceFixture();
            using var staging = owner.StagingBuffer();

            var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(
                () => other.Device.Map(staging, GpuMapMode.Read));
            Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, refusal.Reason);
            Assert.Equal(GpuBackendKind.VulkanNative, refusal.ExpectedBackend);
            Assert.Equal("staging", refusal.ParamName);
            Assert.Equal("buffer", refusal.ResourceKind);
            Assert.Equal(nameof(IGpuDevice.Map), refusal.Context);

            _ = owner.Device.Map(staging, GpuMapMode.Read);
            owner.Device.Unmap(staging);
        }

        /// <summary>
        /// UNMAPPING SOMETHING THAT WAS NEVER MAPPED IS REFUSED, for the same reason: there is no
        /// <c>vkUnmapMemory</c> on this path at all, so the mistake would be entirely silent.
        /// </summary>
        [Fact]
        public void UnmappingWhatWasNeverMapped_IsRefused()
        {
            var maps = new VulkanStagingMaps();

            GpuStagingMapStateException ex = Assert.Throws<GpuStagingMapStateException>(() => maps.Close(new object()));
            Assert.Equal(GpuStagingMapRefusal.NotMapped, ex.Reason);
            Assert.Equal(GpuBackendKind.VulkanNative, ex.Backend);
        }

        /// <summary>
        /// CLOSING ANSWERS WITH THE MODE THE MAP WAS TAKEN IN, which is how the unmap knows whether host writes
        /// have to be made visible to the device. A read map needs no flush, a write map does, and on a coherent
        /// memory type both are free.
        /// </summary>
        [Fact]
        public void Closing_AnswersWithTheModeTheMapWasTakenIn()
        {
            var maps = new VulkanStagingMaps();
            var resource = new object();

            maps.Open(resource, GpuMapMode.ReadWrite);

            Assert.Equal(GpuMapMode.ReadWrite, maps.Close(resource));
            Assert.Equal(0, maps.OpenCount);
        }

        /// <summary>
        /// THE READ AND WRITE PREDICATES COVER ALL THREE MODES, which is what decides the V-C8 drain on the way in
        /// and the flush on the way out. <see cref="GpuMapMode.ReadWrite"/> is both, and getting it into only one
        /// of the two sets is the shape of the mistake here.
        /// </summary>
        [Fact]
        public void TheReadAndWritePredicates_CoverAllThreeModes()
        {
            Assert.True(VulkanStagingMaps.Reads(GpuMapMode.Read));
            Assert.False(VulkanStagingMaps.Reads(GpuMapMode.Write));
            Assert.True(VulkanStagingMaps.Reads(GpuMapMode.ReadWrite));

            Assert.False(VulkanStagingMaps.Writes(GpuMapMode.Read));
            Assert.True(VulkanStagingMaps.Writes(GpuMapMode.Write));
            Assert.True(VulkanStagingMaps.Writes(GpuMapMode.ReadWrite));
        }

        /// <summary>
        /// FORGETTING DROPS EVERY MAPPING WITHOUT CLOSING IT, which is what device teardown does: after the flip
        /// the memory behind one does not exist, so a later Unmap is a call about a resource with nothing under it.
        /// </summary>
        [Fact]
        public void Forgetting_DropsEveryMapping()
        {
            var maps = new VulkanStagingMaps();
            maps.Open(new object(), GpuMapMode.Read);
            maps.Open(new object(), GpuMapMode.Read);

            Assert.Equal(2, maps.Forget());
            Assert.Equal(0, maps.OpenCount);
        }

        /// <summary>
        /// TWO RESOURCES ARE TRACKED SEPARATELY EVEN IF THEY COMPARE EQUAL, because the registry keys on REFERENCE
        /// identity. A resource type that overrode equality (a record, which several types in this backend are)
        /// would otherwise make two live staging buffers look like one mapping.
        /// </summary>
        [Fact]
        public void TwoResourcesThatCompareEqual_AreTrackedSeparately()
        {
            var maps = new VulkanStagingMaps();
            var first = new EqualByValue();
            var second = new EqualByValue();

            Assert.Equal(first, second);

            maps.Open(first, GpuMapMode.Read);
            maps.Open(second, GpuMapMode.Read);

            Assert.Equal(2, maps.OpenCount);
        }

        /// <summary>
        /// THE STAGING-TEXTURE WRITE PLACES EACH SOURCE ROW AT THE DESTINATION'S OWN STRIDE, which is the whole of
        /// what a device-level <c>UpdateTexture</c> on a staging texture is: the source rows are tightly packed and
        /// the destination rows are not. A single memcpy would be right only when the region is the full width with
        /// no padding, and getting it wrong writes each row one stride further along, which is the diagonal smear a
        /// reader recognises instantly and a test has to actually check for.
        /// </summary>
        [Fact]
        public void TheStagingWrite_PlacesEachRowAtTheDestinationStride()
        {
            var shape = new VulkanStagingShape(4, 4, 1, 1, GpuPixelFormat.R8UNorm);
            VulkanSubresourceLayout layout = VulkanStagingLayout.For(shape, 0, 0);

            var destination = new byte[16];
            GCHandle pin = GCHandle.Alloc(destination, GCHandleType.Pinned);
            try
            {
                // A 2x2 rectangle of 1s at (1, 1) of a 4x4 single-channel surface.
                VulkanStagingMaps.WriteRegion(pin.AddrOfPinnedObject(), layout, bytesPerTexel: 1, x: 1, y: 1,
                    width: 2, height: 2, data: [1, 1, 1, 1]);

                Assert.Equal(
                    new byte[]
                    {
                        0, 0, 0, 0,
                        0, 1, 1, 0,
                        0, 1, 1, 0,
                        0, 0, 0, 0,
                    },
                    destination);
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>
        /// THE WRITE LANDS AT THE SUBRESOURCE'S OWN OFFSET, so an upload to mip 1 does not overwrite mip 0. The
        /// offset comes from the same arithmetic the map does, which is what keeps the two agreeing.
        /// </summary>
        [Fact]
        public void TheStagingWrite_LandsAtTheSubresourcesOffset()
        {
            var shape = new VulkanStagingShape(4, 4, 2, 1, GpuPixelFormat.R8UNorm);
            VulkanSubresourceLayout mip1 = VulkanStagingLayout.For(shape, 1, 0);

            Assert.Equal(16UL, mip1.Offset);

            var destination = new byte[20];
            GCHandle pin = GCHandle.Alloc(destination, GCHandleType.Pinned);
            try
            {
                VulkanStagingMaps.WriteRegion(pin.AddrOfPinnedObject(), mip1, 1, 0, 0, 2, 2, [7, 7, 7, 7]);

                // Mip 0's sixteen bytes are untouched and mip 1's four carry the payload.
                for (int i = 0; i < 16; i++) Assert.Equal(0, destination[i]);
                Assert.Equal(new byte[] { 7, 7, 7, 7 }, destination[16..20]);
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>
        /// A SHORT PAYLOAD AND A RECTANGLE THAT LEAVES THE SUBRESOURCE ARE BOTH REFUSED, rather than read past or
        /// written into the next subresource's bytes.
        /// </summary>
        [Fact]
        public void AShortPayloadOrAnOversizedRectangle_IsRefused()
        {
            var shape = new VulkanStagingShape(4, 4, 1, 1, GpuPixelFormat.R8UNorm);
            VulkanSubresourceLayout layout = VulkanStagingLayout.For(shape, 0, 0);

            var destination = new byte[16];
            GCHandle pin = GCHandle.Alloc(destination, GCHandleType.Pinned);
            try
            {
                nint address = pin.AddrOfPinnedObject();

                Assert.Throws<ArgumentException>(() =>
                    VulkanStagingMaps.WriteRegion(address, layout, 1, 0, 0, 2, 2, new byte[3]));

                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    VulkanStagingMaps.WriteRegion(address, layout, 1, 0, 0, 8, 2, new byte[16]));

                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    VulkanStagingMaps.WriteRegion(address, layout, 1, 0, 3, 4, 2, new byte[8]));
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>A write through a null mapping is refused rather than dereferenced, which cannot happen through
        /// the readback ladder and is the one line that would crash the process rather than fail a test.</summary>
        [Fact]
        public void AWriteThroughANullMapping_IsRefused()
        {
            var shape = new VulkanStagingShape(4, 4, 1, 1, GpuPixelFormat.R8UNorm);
            VulkanSubresourceLayout layout = VulkanStagingLayout.For(shape, 0, 0);

            GpuStagingMapStateException ex = Assert.Throws<GpuStagingMapStateException>(() =>
                VulkanStagingMaps.WriteRegion(0, layout, 1, 0, 0, 1, 1, new byte[1]));
            Assert.Equal(GpuStagingMapRefusal.MappingMissing, ex.Reason);
            Assert.Equal(GpuBackendKind.VulkanNative, ex.Backend);
        }

        // Two of these compare equal and are not the same object, which is what the reference-identity registry
        // has to survive.
        sealed record EqualByValue;
    }
}
