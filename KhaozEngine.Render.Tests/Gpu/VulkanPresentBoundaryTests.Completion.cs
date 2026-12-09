using KhaozEngine.Gpu.Vulkan.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class VulkanPresentBoundaryTests
    {
        [Theory]
        [Trait("Issue", "2120")]
        [InlineData(false, false, (int)VulkanPresentOutcome.Success)]
        [InlineData(true, false, (int)VulkanPresentOutcome.Success)]
        [InlineData(false, true, (int)VulkanPresentOutcome.Success)]
        [InlineData(true, true, (int)VulkanPresentOutcome.Success)]
        [InlineData(false, true, (int)VulkanPresentOutcome.Suboptimal)]
        [InlineData(false, true, (int)VulkanPresentOutcome.OutOfDate)]
        [InlineData(true, true, (int)VulkanPresentOutcome.SurfaceLost)]
        [InlineData(false, true, (int)VulkanPresentOutcome.Failed)]
        public void PresentCompletionProtectsSwapchainResourcesAtRetirementAndClose(bool close, bool fences, int result)
        {
            using var rig = new Rig(supportsPresentFences: fences);
            rig.Swapchains.HoldPresentation = true;
            ulong first = Assert.Single(rig.Swapchains.LiveSwapchains);

            rig.Frame();
            rig.Swapchains.ScriptPresents((VulkanPresentOutcome)result);
            rig.Frame();
            if (!close)
            {
                if (rig.Swapchains.LiveSwapchains.Contains(first))
                {
                    rig.Boundary.QueueResize(800, 600);
                    rig.Boundary.Present();
                }
                Assert.DoesNotContain(first, rig.Swapchains.LiveSwapchains);
            }

            rig.Dispose();

            Assert.Empty(rig.Swapchains.DestroyedWhileInUse);
            Assert.False(rig.Swapchains.MissingPresentFence);
            Assert.DoesNotContain(first, rig.Swapchains.LiveSwapchains);
            Assert.Empty(rig.Swapchains.LivePresentFences);
            Assert.Empty(rig.Swapchains.LiveViews);
            Assert.Empty(rig.Swapchains.LiveSemaphores);
        }

        [Theory]
        [Trait("Issue", "2120")]
        [InlineData(false)]
        [InlineData(true)]
        public void CloseConsumesTheOutstandingSignalOfAnUnpresentedImage(bool submitted)
        {
            using var rig = new Rig();
            ulong pending = submitted
                ? rig.Boundary.TakeFrameSemaphores(boundSwapchainFramebuffer: true).Signal
                : Assert.Single(rig.Swapchains.AcquireSemaphores);
            Assert.Contains(pending, rig.Swapchains.LiveSemaphores);
            rig.Swapchains.PendingAbandonedSemaphore = pending;

            rig.Dispose();

            Assert.Empty(rig.Swapchains.DestroyedWhileInUse);
            Assert.DoesNotContain(pending, rig.Swapchains.LiveSemaphores);
        }
    }
}
