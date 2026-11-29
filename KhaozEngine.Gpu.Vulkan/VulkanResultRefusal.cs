namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanResult refusal family.</summary>
public enum VulkanResultRefusal
{
    /// <summary>Refuses a native Vulkan call returning a negative result code.</summary>
    NativeCallFailed,
    /// <summary>Refuses reuse of a fence that still identifies another submission.</summary>
    CompletionFenceArmed,
    /// <summary>Refuses completion of a drain when the wait was inconclusive.</summary>
    CompletionWaitInconclusive,
    /// <summary>Refuses work against a lost candidate device.</summary>
    CandidateDeviceLost,
}
