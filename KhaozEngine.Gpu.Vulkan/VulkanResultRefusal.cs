namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanResult refusal family.</summary>
public enum VulkanResultRefusal
{
    /// <summary>Refuses a native call that returns a Vulkan result error.</summary>
    NativeCallFailed,
    /// <summary>Refuses a submit using a fence that still identifies another submission.</summary>
    CompletionFenceArmed,
    /// <summary>Refuses completion of a drain when the wait was inconclusive.</summary>
    CompletionWaitInconclusive,
    /// <summary>Refuses work against a lost candidate device.</summary>
    CandidateDeviceLost,
    /// <summary>Refuses a candidate operation when the device cannot proceed.</summary>
    CandidateDeviceFaulted,
    /// <summary>Window close stayed incomplete, so the device and host lease remain live for owner-thread retry.</summary>
    PresentationCloseInconclusive,
}
