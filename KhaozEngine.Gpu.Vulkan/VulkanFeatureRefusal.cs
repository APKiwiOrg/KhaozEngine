namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanFeature refusal family.</summary>
public enum VulkanFeatureRefusal
{
    /// <summary>Refuses a Vulkan device missing a mandatory Vulkan 1.3 feature.</summary>
    RequiredFeatureMissing,
    /// <summary>Refuses a feature outside the native candidate profile.</summary>
    CandidateFeatureUnavailable,
}
