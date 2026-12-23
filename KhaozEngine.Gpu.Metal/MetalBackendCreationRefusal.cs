namespace KhaozEngine.Gpu.Metal;

/// <summary>The rules of the MetalBackendCreation refusal family.</summary>
public enum MetalBackendCreationRefusal
{
    /// <summary>Refuses a Cocoa window that has no content view.</summary>
    ContentViewMissing,
    /// <summary>Refuses Metal creation when the machine probe reports a missing requirement.</summary>
    MachineUnsupported,
    /// <summary>Refuses creation when a CAMetalLayer cannot be materialized.</summary>
    NativeLayerUnavailable,
    /// <summary>Refuses constructing a native Metal resource on another platform.</summary>
    NativeResourceUnavailableOnPlatform,
    /// <summary>Refuses native Metal creation off macOS.</summary>
    OperatingSystemUnsupported,
    /// <summary>Refuses a null Cocoa window handle.</summary>
    WindowHandleMissing,
    /// <summary>Refuses a Metal swapchain window that is not Cocoa.</summary>
    WindowKindUnsupported,
    /// <summary>Refuses creation when no eligible Metal device remains after the support probe.</summary>
    EligibleDeviceMissing,
    /// <summary>Refuses a Metal device that cannot create its native command queue.</summary>
    CommandQueueUnavailable,
    /// <summary>The Metal candidate cannot create a swapchain for the requested window.</summary>
    CandidateHeadlessOnly,
    /// <summary>The loaded native library does not contain the Metal backend.</summary>
    CandidateUnavailable,
    /// <summary>Cocoa admission must run on the AppKit main thread.</summary>
    WindowOwnerThreadRequired,
    /// <summary>The Cocoa handle pair is invalid or does not identify an NSWindow.</summary>
    InvalidWindowHandles,
    /// <summary>The prepared request contains invalid windowed device options.</summary>
    InvalidWindowedOptions,
    /// <summary>Refuses a platform window that cannot lease itself to a GPU device.</summary>
    PlatformWindowLeaseUnavailable,
    /// <summary>The Cocoa presentation target already belongs to a live GPU device.</summary>
    PresentationTargetInUse,
    /// <summary>Refuses creation when the shared native runtime cannot load with the required ABI.</summary>
    NativeLibraryUnavailable,
    /// <summary>Refuses frozen diagnostic settings that name another Metal device.</summary>
    PinnedAdapterUnavailable,
}
