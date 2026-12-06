using Silk.NET.Vulkan;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed unsafe partial class VulkanSwapchainApi
{
    Fence _abandonedWaitFence;
    bool _abandonedWaitQueued;

    public bool SupportsPresentFences { get; }

    public ulong CreatePresentFence() => CreateCompletionFence().Handle;

    public void WaitForPresentFence(ulong fence) => WaitForCompletion(new Fence(fence), "vkWaitForFences (present)");

    public void ResetPresentFence(ulong fence)
    {
        if (_liveness.IsDead) return;
        var handle = new Fence(fence);
        CheckCompletion(_vk.ResetFences(_device, 1, in handle), "vkResetFences (present)");
    }

    public void DestroyPresentFence(ulong fence)
    {
        if (fence != 0 && !_ownership.IsDead) _vk.DestroyFence(_device, new Fence(fence), null);
    }

    public void WaitForPresentQueueIdle()
    {
        if (!_liveness.IsDead) CheckCompletion(_vk.QueueWaitIdle(_queue), "vkQueueWaitIdle (present retirement)");
    }

    public void ConsumeAbandonedSemaphore(ulong semaphore, bool releaseFence = true)
    {
        if (_liveness.IsDead) return;
        if (_abandonedWaitFence.Handle == 0) _abandonedWaitFence = CreateCompletionFence();
        if (_liveness.IsDead) return;

        if (!_abandonedWaitQueued)
        {
            var wait = new Semaphore(semaphore);
            var stage = PipelineStageFlags.AllCommandsBit;
            var submit = new SubmitInfo(sType: StructureType.SubmitInfo, waitSemaphoreCount: 1,
                pWaitSemaphores: &wait, pWaitDstStageMask: &stage);
            CheckCompletion(_vk.QueueSubmit(_queue, 1, in submit, _abandonedWaitFence),
                "vkQueueSubmit (abandoned swapchain semaphore)");
            _abandonedWaitQueued = true;
        }

        WaitForCompletion(_abandonedWaitFence, "vkWaitForFences (abandoned swapchain semaphore)");
        if (!releaseFence) return;

        DestroyPresentFence(_abandonedWaitFence.Handle);
        _abandonedWaitFence = default;
        _abandonedWaitQueued = false;
    }

    Fence CreateCompletionFence()
    {
        if (_liveness.IsDead) return default;
        var info = new FenceCreateInfo(sType: StructureType.FenceCreateInfo);
        CheckCompletion(_vk.CreateFence(_device, in info, null, out Fence fence), "vkCreateFence (swapchain)");
        return fence;
    }

    void WaitForCompletion(Fence fence, string call)
    {
        if (!_liveness.IsDead)
            CheckCompletion(_vk.WaitForFences(_device, 1, in fence, true, ulong.MaxValue), call);
    }

    void CheckCompletion(Result result, string call)
    {
        if (result == Result.Success || _loss.Check(result, call)) return;

        throw new VulkanResultException(VulkanResultRefusal.NativeCallFailed,
            $"Vulkan swapchain synchronization did not complete at {call} ({VulkanResultCodes.Token(result)}).")
        {
            Call = call,
            ResultCode = (int)result,
            ResultToken = VulkanResultCodes.Token(result),
        };
    }
}
