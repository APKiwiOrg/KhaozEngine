namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed class VulkanSwapchainPresentation(IVulkanSwapchainApi api, int imageCount)
{
    readonly PresentSlot[]? _slots = api.SupportsPresentFences ? new PresentSlot[imageCount] : null;
    bool _needsQueueIdle;

    internal VulkanPresentOutcome Present(ulong swapchain, uint imageIndex, ulong waitSemaphore)
    {
        ulong fence = 0;
        if (_slots is not null)
        {
            ref PresentSlot slot = ref _slots[imageIndex];
            if (slot.Fence == 0) slot.Fence = api.CreatePresentFence();
            if (slot.Fence == 0) return VulkanPresentOutcome.DeviceLost;
            if (slot.Pending)
            {
                api.WaitForPresentFence(slot.Fence);
                api.ResetPresentFence(slot.Fence);
                slot.Pending = false;
            }
            fence = slot.Fence;
        }

        VulkanPresentOutcome result = api.Present(swapchain, imageIndex, waitSemaphore, fence);
        bool queued = result is VulkanPresentOutcome.Success or VulkanPresentOutcome.Suboptimal
            or VulkanPresentOutcome.OutOfDate or VulkanPresentOutcome.SurfaceLost;
        if (queued && _slots is not null) _slots[imageIndex].Pending = true;
        if ((queued && fence == 0) || (result == VulkanPresentOutcome.Failed && waitSemaphore != 0))
            _needsQueueIdle = true;
        return result;
    }

    internal void Drain()
    {
        if (_slots is not null)
        {
            foreach (PresentSlot slot in _slots)
                if (slot.Pending) api.WaitForPresentFence(slot.Fence);
        }

        if (_needsQueueIdle)
        {
            api.WaitForPresentQueueIdle();
            _needsQueueIdle = false;
        }
    }

    internal void DestroyFences(VulkanCloseSequence? close)
    {
        if (_slots is null) return;

        foreach (PresentSlot slot in _slots)
            if (slot.Fence != 0)
                VulkanCloseSequence.Release(close, "vkDestroyFence (present)", api.DestroyPresentFence, slot.Fence);
    }

    struct PresentSlot
    {
        internal ulong Fence;
        internal bool Pending;
    }
}
