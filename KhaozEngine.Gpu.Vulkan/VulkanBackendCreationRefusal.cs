namespace KhaozEngine.Gpu.Vulkan;

/// <summary>The rules of the VulkanBackendCreation refusal family.</summary>
public enum VulkanBackendCreationRefusal
{
    /// <summary>Refuses Cocoa presentation because the native Vulkan package does not carry the Metal translation layer.</summary>
    CocoaSurfaceUnsupported,
    /// <summary>Refuses a Vulkan loader that lacks a required command or fails before it names an adapter.</summary>
    MachineUnsupported,
    /// <summary>Refuses a window kind with no supported Vulkan surface extension.</summary>
    WindowKindUnsupported,
    /// <summary>Refuses creation with frozen diagnostic settings when the Vulkan loader cannot be resolved.</summary>
    LoaderUnavailable,
    /// <summary>Refuses a pinned Vulkan adapter that is absent or ineligible.</summary>
    PinnedAdapterUnavailable,
    /// <summary>Refuses creation with frozen diagnostic settings when the Vulkan loader names no device.</summary>
    PhysicalDevicesMissing,
    /// <summary>Refuses a machine whose adapters are all ineligible although one of them reaches Vulkan 1.3.</summary>
    EligibleDeviceMissing,
    /// <summary>Refuses creation when the shared native runtime cannot load with the required ABI.</summary>
    NativeLibraryUnavailable,
    /// <summary>Refuses windowed creation on the headless candidate.</summary>
    CandidateHeadlessOnly,
    /// <summary>Refuses a malformed borrowed native window handle pair.</summary>
    InvalidWindowHandles,
    /// <summary>Refuses acquisition or use from outside the window owner thread.</summary>
    WindowOwnerThreadRequired,
    /// <summary>Refuses invalid windowed startup options.</summary>
    InvalidWindowedOptions,
    /// <summary>Refuses a host whose Vulkan surface operations are unavailable.</summary>
    WindowSurfaceUnavailable,
    /// <summary>Refuses an instance that lacks a required window-system extension.</summary>
    WindowInstanceExtensionMissing,
    /// <summary>Refuses an adapter that lacks VK_KHR_swapchain.</summary>
    WindowSwapchainExtensionMissing,
    /// <summary>Refuses an adapter with no queue that presents to this surface.</summary>
    WindowPresentQueueMissing,
    /// <summary>Refuses a surface with no usable format or present mode.</summary>
    WindowSurfaceProfileUnsupported,
    /// <summary>Refuses window admission when adapter surface rejections have different causes.</summary>
    WindowAdaptersRejected,
    /// <summary>Refuses a window request declined by its selector despite an admitted adapter.</summary>
    WindowAdapterSelectionDeclined,
    /// <summary>Refuses a platform window that cannot lease itself to a GPU device.</summary>
    PlatformWindowLeaseUnavailable,
    /// <summary>Refuses a machine without a Vulkan loader, a loader without a driver, or a driver without a device.</summary>
    DriverMissing,
    /// <summary>Refuses a Vulkan loader below version 1.3, or a machine where no adapter reaches it.</summary>
    DriverTooOld,
}
