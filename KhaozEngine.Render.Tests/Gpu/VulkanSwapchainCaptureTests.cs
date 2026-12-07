using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Primitives;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>
    /// THE VULKAN SWAPCHAIN CAPTURE, device-free. A swapchain image is a copy source only when it was created with
    /// <c>TRANSFER_SRC</c>, so a capture request is a swapchain recreation, and only when the surface's
    /// <c>supportedUsageFlags</c> allow it. The policy, the boundary's recreate and its copyability reading, and
    /// the command list's copy of the bound swapchain attachment are asserted here over the present and resource
    /// fakes. The real recreation and the real layout transitions need a Vulkan leg with a window.
    /// </summary>
    public sealed class VulkanSwapchainCaptureTests
    {
        sealed class Rig : IDisposable
        {
            internal Rig(VulkanSurfaceReport? report = null)
            {
                if (report is { } given) Surfaces.Report = given;

                Boundary = new VulkanPresentBoundary(
                    Surfaces, Swapchains, FakeVulkanSurfaceApi.Handle, new VulkanExtent(1280, 720),
                    syncToVerticalBlank: true, VulkanAcquireMode.Semaphore, framesInFlight: 3, new object(),
                    () => { }, Orphan, new WaitAccumulator());
            }

            internal FakeVulkanSurfaceApi Surfaces { get; } = new();
            internal FakeVulkanSwapchainApi Swapchains { get; } = new();
            internal FakeVulkanOrphanTarget Orphan { get; } = new();
            internal VulkanPresentBoundary Boundary { get; }

            internal void Frame()
            {
                Boundary.TakeFrameSemaphores(boundSwapchainFramebuffer: true);
                Boundary.Present();
            }

            public void Dispose() => Boundary.Dispose();
        }

        // ---- the policy ----

        [Theory]
        [InlineData(false, true, true)]
        [InlineData(true, true, false)]
        [InlineData(true, false, true)]
        public void Capture_usage_and_clipping_follow_the_granted_transfer_source(
            bool requested, bool supported, bool clipped)
        {
            VulkanSurfaceReport surface = FakeVulkanSurfaceApi.Desktop() with
            {
                SupportedUsage = supported
                    ? VulkanSwapchainSpec.ColourTransferDstAndSrc
                    : VulkanSwapchainSpec.ColourAndTransferDst,
            };

            VulkanSwapchainSpec spec = VulkanSwapchainPolicy.Decide(
                surface, new VulkanExtent(1280, 720), syncToVerticalBlank: true,
                srgb: false, copySource: requested, out string? warning);

            ImageUsageFlags expectedUsage = VulkanSwapchainSpec.ColourAndTransferDst;
            if (requested && supported) expectedUsage |= ImageUsageFlags.TransferSrcBit;
            Assert.Equal(expectedUsage, spec.Usage);
            Assert.Equal(clipped, spec.Clipped);
            if (requested && !supported)
                Assert.Contains("TRANSFER_SRC", warning, StringComparison.Ordinal);
            else
                Assert.Null(warning);
        }

        // ---- the boundary ----

        [Fact]
        public void Changing_the_request_queues_one_recreate()
        {
            using var rig = new Rig();
            Assert.Single(rig.Swapchains.Created);
            Assert.False(rig.Boundary.HasPendingRecreate);

            rig.Boundary.CopySourceRequested = true;
            Assert.True(rig.Boundary.HasPendingRecreate);

            rig.Boundary.Present();

            Assert.Equal(2, rig.Swapchains.Created.Count);
            Assert.Equal(ImageUsageFlags.None, rig.Swapchains.Created[0].Usage & ImageUsageFlags.TransferSrcBit);
            Assert.Equal(ImageUsageFlags.TransferSrcBit,
                rig.Swapchains.Created[1].Usage & ImageUsageFlags.TransferSrcBit);
            Assert.False(rig.Boundary.HasPendingRecreate);
        }

        [Fact]
        public void Setting_the_same_request_twice_queues_nothing()
        {
            using var rig = new Rig();

            // The default is no request, so asking for none changes nothing.
            rig.Boundary.CopySourceRequested = false;
            Assert.False(rig.Boundary.HasPendingRecreate);

            rig.Boundary.CopySourceRequested = true;
            rig.Frame();
            Assert.Equal(2, rig.Swapchains.Created.Count);

            rig.Boundary.CopySourceRequested = true;
            Assert.False(rig.Boundary.HasPendingRecreate);

            rig.Frame();
            Assert.Equal(2, rig.Swapchains.Created.Count);
        }

        [Fact]
        public void The_current_generation_is_copyable_only_when_its_usage_has_TRANSFER_SRC()
        {
            using var rig = new Rig();
            Assert.False(rig.Boundary.CurrentGenerationCopyable);

            // REQUESTED BUT NOT YET APPLIED: the frame still renders into an image of the old usage.
            rig.Boundary.CopySourceRequested = true;
            Assert.False(rig.Boundary.CurrentGenerationCopyable);

            rig.Frame();
            Assert.True(rig.Boundary.CurrentGenerationCopyable);

            rig.Boundary.CopySourceRequested = false;
            Assert.True(rig.Boundary.CurrentGenerationCopyable);

            rig.Frame();
            Assert.False(rig.Boundary.CurrentGenerationCopyable);
            Assert.Equal(3, rig.Swapchains.Created.Count);
        }

        [Fact]
        public void A_surface_without_TRANSFER_SRC_never_makes_a_copyable_generation()
        {
            using var rig = new Rig(FakeVulkanSurfaceApi.Desktop() with
            {
                SupportedUsage = VulkanSwapchainSpec.ColourAndTransferDst,
            });

            rig.Boundary.CopySourceRequested = true;
            rig.Frame();

            Assert.Equal(2, rig.Swapchains.Created.Count);
            Assert.Equal(VulkanSwapchainSpec.ColourAndTransferDst, rig.Swapchains.Created[1].Usage);
            Assert.False(rig.Boundary.CurrentGenerationCopyable);
        }

        /// <summary>
        /// A SURFACE WITHOUT <c>TRANSFER_SRC</c> CAN NEVER BE COPIED, so the device says so up front rather than
        /// leaving a caller to wait on a copyable frame that never comes. The answer is the surface's, read again
        /// on every recreate, so it holds through a request and follows the surface when its usage mask changes.
        /// </summary>
        [Fact]
        public void A_surface_without_TRANSFER_SRC_reports_copy_unsupported()
        {
            using var rig = new Rig(FakeVulkanSurfaceApi.Desktop() with
            {
                SupportedUsage = VulkanSwapchainSpec.ColourAndTransferDst,
            });
            Assert.False(rig.Boundary.SurfaceSupportsCopySource);

            rig.Boundary.CopySourceRequested = true;
            rig.Frame();
            Assert.False(rig.Boundary.SurfaceSupportsCopySource);

            rig.Surfaces.Report = FakeVulkanSurfaceApi.Desktop();
            rig.Boundary.QueueResize(1280, 720);
            rig.Frame();
            Assert.True(rig.Boundary.SurfaceSupportsCopySource);
            Assert.True(rig.Boundary.CurrentGenerationCopyable);

            using var supported = new Rig();
            Assert.True(supported.Boundary.SurfaceSupportsCopySource);
        }

        [Fact]
        public void The_orphan_target_is_never_copyable()
        {
            using var rig = new Rig();
            rig.Boundary.CopySourceRequested = true;
            rig.Frame();
            Assert.True(rig.Boundary.CurrentGenerationCopyable);

            rig.Surfaces.Report = FakeVulkanSurfaceApi.Minimised();
            rig.Boundary.QueueResize(0, 0);
            rig.Frame();

            Assert.True(rig.Boundary.IsOrphanBound);
            Assert.False(rig.Boundary.CurrentGenerationCopyable);
        }

        // ---- the device ----

        [Fact]
        public void A_headless_device_stores_the_request_and_is_never_copyable()
        {
            using var fixture = new VulkanDeviceFixture();
            IGpuSwapchainCapture capture = fixture.Device;

            capture.SwapchainCopySourceRequested = true;

            Assert.True(capture.SwapchainCopySourceRequested);
            Assert.False(capture.SwapchainCopyable);
            Assert.False(capture.SwapchainCopySupported);

            using IGpuTexture destination = fixture.StagingTexture();
            using VulkanCommandList list = fixture.RecordedList();
            Assert.Equal(GpuSwapchainCopyRefusal.SwapchainNotCopyable,
                Assert.Throws<GpuSwapchainCopyStateException>(() => capture.CopySwapchainColor(list, destination)).Reason);
        }

        // ---- the copy ----

        /// <summary>
        /// A LIST THAT NEVER BOUND THE SWAPCHAIN IS REFUSED, and nothing is recorded. It would find the image at
        /// rest in <c>PRESENT_SRC_KHR</c>, where a transition out discards, and its submit would not wait on the
        /// acquire. Binding an ordinary framebuffer does not count. Binding the swapchain does, until the next
        /// <c>Begin</c>.
        /// </summary>
        [Fact]
        public void A_swapchain_copy_from_a_list_that_never_bound_the_swapchain_is_refused()
        {
            var fixture = new VulkanResourceFixture();
            var attachment = new VulkanAttachment(0x5C0, 0x5C1, GpuPixelFormat.B8G8R8A8UNorm, DepthStencil: false,
                VulkanRestingLayout.PresentSrcKhr);
            var swapchain = new VulkanSwapchainFramebuffer(
                GpuPixelFormat.B8G8R8A8UNorm, attachment, new VulkanExtent(8, 4));
            IGpuTexture target = fixture.Factory.CreateTexture(
                VulkanResourceFixture.Texture(8, 4, GpuTextureUsage.RenderTarget));
            IGpuFramebuffer offscreen = fixture.Factory.CreateFramebuffer(null, target);
            var destination = (VulkanTexture)fixture.Factory.CreateTexture(VulkanResourceFixture.Texture(
                8, 4, GpuTextureUsage.Sampled, GpuPixelFormat.B8G8R8A8UNorm));

            try
            {
                using VulkanCommandList list = fixture.CreateList();
                list.Begin();
                list.SetFramebuffer(offscreen);
                fixture.Trace.Clear();

                GpuSwapchainCopyStateException refused = Assert.Throws<GpuSwapchainCopyStateException>(
                    () => list.CopyFromSwapchain(swapchain.Attachment, destination));

                Assert.IsAssignableFrom<InvalidOperationException>(refused);
                Assert.Equal(GpuSwapchainCopyRefusal.SwapchainNotBound, refused.Reason);
                Assert.Equal("CopySwapchainColor", refused.Command);
                Assert.Empty(fixture.Trace);
                Assert.Empty(fixture.TransferSink.ImageCopies);

                list.SetFramebuffer(swapchain);
                list.CopyFromSwapchain(swapchain.Attachment, destination);
                Assert.Single(fixture.TransferSink.ImageCopies);
                list.End();

                list.Begin();
                Assert.Throws<GpuSwapchainCopyStateException>(
                    () => list.CopyFromSwapchain(swapchain.Attachment, destination));
                list.End();
            }
            finally
            {
                destination.Dispose();
                offscreen.Dispose();
                target.Dispose();
            }
        }

        [Theory]
        [Trait("Issue", "2120")]
        [InlineData(true)]
        [InlineData(false)]
        public void SwapchainCaptureOrdersItsFirstUseAndRestoresThePresentLayout(bool clearFirst)
        {
            var fixture = new VulkanResourceFixture();
            using var rig = new Rig(FakeVulkanSurfaceApi.Desktop(8, 4));
            rig.Boundary.CopySourceRequested = true;
            rig.Boundary.Present();
            VulkanSwapchainFramebuffer swapchain = Assert.IsType<VulkanSwapchainFramebuffer>(rig.Boundary.Framebuffer);
            ulong image = swapchain.Attachment.Image;

            var destination = (VulkanTexture)fixture.Factory.CreateTexture(VulkanResourceFixture.Texture(
                8, 4, GpuTextureUsage.Sampled, GpuPixelFormat.B8G8R8A8UNorm));

            try
            {
                using VulkanCommandList list = fixture.CreateList();
                list.Begin();
                fixture.Trace.Clear();

                list.SetFramebuffer(swapchain);
                if (clearFirst) list.ClearColorTarget(0, Color.White);
                list.CopyFromSwapchain(swapchain.Attachment, destination);

                List<string> trace = fixture.Trace;
                int begin = trace.FindIndex(t => t.StartsWith("BeginRendering", StringComparison.Ordinal));
                int end = trace.IndexOf("EndRendering");
                int copy = trace.FindIndex(t => t.StartsWith("CopyImage(", StringComparison.Ordinal));

                if (clearFirst)
                {
                    Assert.True(begin >= 0 && begin < end && end < copy, string.Join(" | ", trace));
                    Assert.Equal(VulkanLoadOp.Clear, Assert.Single(fixture.RenderApi.Begins).Colour[0].LoadOp);
                }
                else
                {
                    Assert.Empty(fixture.RenderApi.Begins);
                }

                VulkanRecordedImageCopy recorded = Assert.Single(fixture.TransferSink.ImageCopies);
                Assert.Equal(image, recorded.Source);
                Assert.Equal(destination.Image, recorded.Destination);
                Assert.Equal(8u, recorded.Region.Extent.Width);
                Assert.Equal(4u, recorded.Region.Extent.Height);

                ImageMemoryBarrier2 toSource = fixture.Barriers.Barriers.Single(
                    b => b.Image.Handle == image && b.NewLayout == ImageLayout.TransferSrcOptimal);
                Assert.Equal(clearFirst ? ImageLayout.ColorAttachmentOptimal : ImageLayout.Undefined,
                    toSource.OldLayout);

                ImageMemoryBarrier2 firstUse = fixture.Barriers.Barriers.First(b => b.Image.Handle == image);
                Assert.Equal(clearFirst ? PipelineStageFlags2.ColorAttachmentOutputBit : PipelineStageFlags2.AllTransferBit,
                    firstUse.SrcStageMask);
                Assert.Equal(firstUse.DstStageMask, firstUse.SrcStageMask);
                Assert.Equal(AccessFlags2.None, firstUse.SrcAccessMask);

                list.End();

                rig.Boundary.Submit(fixture.Submits, list, null, default);
                VulkanFrameSemaphores frame = Assert.Single(fixture.CommandApi.FrameSemaphores);
                Assert.NotEqual(0UL, frame.Wait);
                Assert.Equal(firstUse.SrcStageMask, (PipelineStageFlags2)frame.WaitStage);

                ImageMemoryBarrier2 restored = fixture.Barriers.Barriers.Last(b => b.Image.Handle == image);
                Assert.Equal(ImageLayout.TransferSrcOptimal, restored.OldLayout);
                Assert.Equal(ImageLayout.PresentSrcKhr, restored.NewLayout);
            }
            finally
            {
                destination.Dispose();
            }
        }
    }
}
