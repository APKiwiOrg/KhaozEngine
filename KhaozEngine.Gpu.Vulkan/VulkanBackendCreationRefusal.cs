namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanBackendCreation refusal family.</summary>
public enum VulkanBackendCreationRefusal
{
    /// <summary>Refuses Cocoa presentation because the native Vulkan package does not carry the Metal translation layer.</summary>
    CocoaSurfaceUnsupported,
    /// <summary>Refuses Vulkan creation when the machine support probe reports a missing requirement.</summary>
    MachineUnsupported,
    /// <summary>Refuses a window kind with no supported Vulkan surface extension.</summary>
    WindowKindUnsupported,
    /// <summary>Refuses native instance creation when the Vulkan loader cannot be resolved.</summary>
    LoaderUnavailable,
    /// <summary>Refuses a pinned Vulkan adapter that is absent or ineligible.</summary>
    PinnedAdapterUnavailable,
    /// <summary>Refuses a native Vulkan loader with no physical devices after the support probe.</summary>
    PhysicalDevicesMissing,
    /// <summary>Refuses native Vulkan creation when every candidate is ineligible.</summary>
    EligibleDeviceMissing,
    /// <summary>Refuses creation when the shared native runtime cannot load with the required ABI.</summary>
    NativeLibraryUnavailable,
    /// <summary>Refuses windowed creation on the headless candidate.</summary>
    CandidateHeadlessOnly,
}
