using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Both CopyBuffer offsets are multiples of four, refused alike by every backend, device-free.</summary>
    public sealed class CopyBufferOffsetContractTests : IDisposable
    {
        const uint Unaligned = 3;
        const uint UnalignedDestination = 6;
        const uint SmallestAligned = 4;
        const uint CopyBytes = 16;

        readonly MetalRingHarness _metal = new();
        readonly List<IDisposable> _owned = new();

        /// <inheritdoc/>
        public void Dispose()
        {
            for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
            _metal.Dispose();
        }

        /// <summary>
        /// THE RULE IS FOUR BYTES AND THERE IS ONE OF IT. <c>MetalCopyAlignment</c> keeps its own name because it
        /// also carries the SIZE padding, which is Metal's alone, but its offset half is the seam's constant now.
        /// Two constants that happened to agree is exactly the drift the forward exists to prevent.
        /// </summary>
        [Fact]
        public void TheSeamRule_IsFourBytes_AndMetalReadsTheSameConstant()
        {
            Assert.Equal(4u, GpuCopyAlignment.Bytes);
            Assert.Equal((ulong)GpuCopyAlignment.Bytes, MetalCopyAlignment.Bytes);
            Assert.True(GpuCopyAlignment.IsAligned(0));
            Assert.True(GpuCopyAlignment.IsAligned(SmallestAligned));
            Assert.False(GpuCopyAlignment.IsAligned(Unaligned));
        }

        /// <summary>Every backend refuses an unaligned source offset with the same parameter and value.</summary>
        [Fact]
        public void EveryBackend_RefusesAnUnalignedSourceOffset_InTheSameWords()
        {
            foreach ((string backend, Action<uint, uint> copy) in EveryBackend())
            {
                GpuCopyAlignmentException thrown = Assert.Throws<GpuCopyAlignmentException>(
                    () => copy(Unaligned, 0));

                Assert.Equal("srcOffsetBytes", thrown.ParamName);
                Assert.Equal("source", thrown.Side);
                Assert.Equal((ulong)Unaligned, thrown.ActualValue);

                // The side-naming is the whole point of passing it through: a refusal that named the other end
                // sends the reader to the buffer that was fine.
                Assert.DoesNotContain("destination offset", thrown.Message, StringComparison.Ordinal);
                Assert.Equal(GpuCopyAlignmentRefusal.UnalignedOffset, thrown.Reason);
                Assert.Contains(backend, thrown.Context, StringComparison.Ordinal);
                Assert.Equal(4u, thrown.AlignmentBytes);
            }
        }

        /// <summary>
        /// AND THE DESTINATION END, SEPARATELY, WITH AN ALIGNED SOURCE, so only one of the two offsets can be the
        /// cause. A single row covering both would pass on a backend that checked one of them twice.
        /// </summary>
        [Fact]
        public void EveryBackend_RefusesAnUnalignedDestinationOffset_InTheSameWords()
        {
            foreach ((string backend, Action<uint, uint> copy) in EveryBackend())
            {
                GpuCopyAlignmentException thrown = Assert.Throws<GpuCopyAlignmentException>(
                    () => copy(SmallestAligned, UnalignedDestination));

                Assert.Equal("dstOffsetBytes", thrown.ParamName);
                Assert.Equal("destination", thrown.Side);
                Assert.Equal((ulong)UnalignedDestination, thrown.ActualValue);
                Assert.DoesNotContain("source offset", thrown.Message, StringComparison.Ordinal);
                Assert.Equal(GpuCopyAlignmentRefusal.UnalignedOffset, thrown.Reason);
                Assert.Contains(backend, thrown.Context, StringComparison.Ordinal);
                Assert.Equal(4u, thrown.AlignmentBytes);
            }
        }

        /// <summary>The smallest aligned offset is still taken.</summary>
        [Fact]
        public void TheNativeBackends_RecordACopyAtTheSmallestAlignedOffset()
        {
            MetalCommandList metal = NewMetalList();
            MetalBuffer metalSource = _metal.NewBuffer(256, GpuBufferUsage.StructuredBufferReadWrite);
            MetalBuffer metalDestination = _metal.NewBuffer(256, GpuBufferUsage.Staging);
            metal.Begin();
            metal.CopyBuffer(metalSource, SmallestAligned, metalDestination, SmallestAligned, CopyBytes);
            (_, _, ulong metalFrom, _, ulong metalTo, ulong metalSize) = Assert.Single(_metal.Blit.Copies);
            Assert.Equal(SmallestAligned, (uint)metalFrom);
            Assert.Equal(SmallestAligned, (uint)metalTo);
            Assert.Equal(CopyBytes, (uint)metalSize);

            var vulkan = new VulkanResourceFixture();
            using VulkanCommandList vulkanList = vulkan.CreateList();
            IGpuBuffer vulkanSource = VulkanBuffer(vulkan, GpuBufferUsage.StructuredBufferReadWrite);
            IGpuBuffer vulkanDestination = VulkanBuffer(vulkan, GpuBufferUsage.Staging);
            vulkanList.Begin();
            vulkanList.CopyBuffer(vulkanSource, SmallestAligned, vulkanDestination, SmallestAligned, CopyBytes);
            Assert.Equal(SmallestAligned,
                (uint)Assert.Single(vulkan.TransferSink.BufferCopies).Region.SrcOffset);
        }

        /// <summary>
        /// <see cref="GpuReadback.ReadBuffer{T}"/> IS WHERE THE DIVERGENCE REACHED A CONSUMER, so it refuses on
        /// its own account rather than letting the copy do it three layers down: the caller reads a message
        /// naming the parameter they passed, and no staging buffer, command list, submission or drain happens
        /// first. A null device is what asserts the ordering. Without the check it is a
        /// <see cref="NullReferenceException"/> off <c>gd.Factory</c> instead.
        /// </summary>
        [Fact]
        public void ReadBuffer_RefusesAnUnalignedOffset_BeforeItTouchesTheDevice()
        {
            GpuCopyAlignmentException thrown = Assert.Throws<GpuCopyAlignmentException>(
                () => GpuReadback.ReadBuffer<uint>(null!, null!, 4, Unaligned));

            Assert.Equal("srcOffsetBytes", thrown.ParamName);
            Assert.Equal("source", thrown.Side);
            Assert.Equal(GpuCopyAlignmentRefusal.UnalignedOffset, thrown.Reason);
            Assert.IsAssignableFrom<ArgumentOutOfRangeException>(thrown);
            Assert.Equal("A buffer readback (GpuReadback.ReadBuffer)", thrown.Context);
        }

        /// <summary>
        /// AND THE SAME THROUGH A DEVICE THAT WOULD OTHERWISE HAVE ANSWERED. <see cref="FakeGpuDevice"/> drops
        /// every command and refuses only the map at the very end, so the guard's absence here is a
        /// <see cref="NotSupportedException"/> from the map rather than a success: the point of the row is that
        /// the exception a consumer sees is about their argument, not about the fake three calls later.
        /// </summary>
        [Fact]
        public void ReadBuffer_RefusesAnUnalignedOffset_OnADeviceThatDropsEveryCommand()
        {
            using var device = new FakeGpuDevice();
            using IGpuBuffer buffer = device.Factory.CreateBuffer(
                new GpuBufferDescription(256, GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));

            Assert.Throws<GpuCopyAlignmentException>(
                () => GpuReadback.ReadBuffer<uint>(device, buffer, 4, Unaligned));
        }

        /// <summary>
        /// A ZERO-ELEMENT READ IS STILL AN INVALID OFFSET. The early return for an empty result sits BELOW the
        /// check, deliberately: an argument the seam cannot accept is a caller bug whether or not this particular
        /// call would have copied anything, and a rule that only fires on non-empty reads is one a consumer
        /// discovers late.
        /// </summary>
        [Fact]
        public void ReadBuffer_RefusesAnUnalignedOffset_EvenForZeroElements()
            => Assert.Throws<GpuCopyAlignmentException>(
                () => GpuReadback.ReadBuffer<uint>(null!, null!, 0, Unaligned));

        // The string is a fragment of what that backend names itself with, so a refusal is known to be its own.
        IEnumerable<(string Backend, Action<uint, uint> Copy)> EveryBackend()
        {
            yield return ("Metal", (src, dst) =>
            {
                MetalCommandList list = NewMetalList();
                MetalBuffer source = _metal.NewBuffer(256, GpuBufferUsage.StructuredBufferReadWrite);
                MetalBuffer destination = _metal.NewBuffer(256, GpuBufferUsage.Staging);
                list.Begin();
                list.CopyBuffer(source, src, destination, dst, CopyBytes);
            }
            );

            yield return ("Vulkan", (src, dst) =>
            {
                var fixture = new VulkanResourceFixture();
                using VulkanCommandList list = fixture.CreateList();
                IGpuBuffer source = VulkanBuffer(fixture, GpuBufferUsage.StructuredBufferReadWrite);
                IGpuBuffer destination = VulkanBuffer(fixture, GpuBufferUsage.Staging);
                list.Begin();
                list.CopyBuffer(source, src, destination, dst, CopyBytes);
            }
            );
        }

        MetalCommandList NewMetalList()
        {
            MetalCommandList list = _metal.NewList(new object());
            _owned.Add(list);
            return list;
        }

        IGpuBuffer VulkanBuffer(VulkanResourceFixture fixture, GpuBufferUsage usage)
        {
            IGpuBuffer buffer = fixture.Factory.CreateBuffer(VulkanResourceFixture.Buffer(256, usage));
            _owned.Add(buffer);
            return buffer;
        }
    }
}
