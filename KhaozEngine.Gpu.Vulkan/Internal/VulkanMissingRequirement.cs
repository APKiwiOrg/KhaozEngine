namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>What this machine lacks: the reason a caller can tell apart, the sentence for a log and the package that helps.</summary>
internal readonly record struct VulkanMissingRequirement(VulkanBackendCreationRefusal Reason, string Text, string? DriverPackage = null);
