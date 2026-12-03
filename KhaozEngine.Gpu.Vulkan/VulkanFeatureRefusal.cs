namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanFeature refusal family.</summary>
public enum VulkanFeatureRefusal
{
    /// <summary>Refuses a Vulkan device missing a mandatory Vulkan 1.3 feature.</summary>
    RequiredFeatureMissing,
    /// <summary>Refuses a feature outside the native candidate profile.</summary>
    CandidateFeatureUnavailable,
    /// <summary>Refuses blending on a color attachment whose format lacks blend support.</summary>
    ColorAttachmentBlendUnsupported,
    /// <summary>Refuses a SPIR-V vertex input array that needs an unsupported specialization construct.</summary>
    VertexInputSpecializationUnsupported,
    /// <summary>Refuses a texture format and usage combination unsupported by the Vulkan device.</summary>
    TextureFormatUsageUnsupported,
}
