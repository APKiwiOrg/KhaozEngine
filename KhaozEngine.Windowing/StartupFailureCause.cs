using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Windowing;

/// <summary>Why a window or its graphics device could not be created, as far as a player can do something about it.</summary>
internal enum StartupFailureCause
{
    Other,
    DriverMissing,
    DriverTooOld,
    DriverLacksFeature,
    GameFilesIncomplete,
}

/// <summary>Reads the cause from the public reason of a refusal, never from its message.</summary>
internal static class StartupFailureCauses
{
    static readonly Dictionary<Enum, StartupFailureCause> ByReason = new()
    {
        [VulkanBackendCreationRefusal.DriverMissing] = StartupFailureCause.DriverMissing,
        [VulkanBackendCreationRefusal.DriverTooOld] = StartupFailureCause.DriverTooOld,
        [VulkanBackendCreationRefusal.EligibleDeviceMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowInstanceExtensionMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowSwapchainExtensionMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowPresentQueueMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowSurfaceProfileUnsupported] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowAdaptersRejected] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.WindowAdapterSelectionDeclined] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.MachineUnsupported] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.LoaderUnavailable] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.PhysicalDevicesMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanFeatureRefusal.RequiredFeatureMissing] = StartupFailureCause.DriverLacksFeature,
        [VulkanBackendCreationRefusal.NativeLibraryUnavailable] = StartupFailureCause.GameFilesIncomplete,
        [MetalBackendCreationRefusal.CandidateUnavailable] = StartupFailureCause.GameFilesIncomplete,
        [MetalBackendCreationRefusal.NativeLibraryUnavailable] = StartupFailureCause.GameFilesIncomplete,
        [NativeWindowBackendStatus.LoadFailed] = StartupFailureCause.GameFilesIncomplete,
        [NativeWindowBackendStatus.MissingExport] = StartupFailureCause.GameFilesIncomplete,
        [NativeWindowBackendStatus.AbiMismatch] = StartupFailureCause.GameFilesIncomplete,
    };

    internal static StartupFailureCause Of(Exception? failure)
    {
        while (failure is not null)
        {
            if (ReasonOf(failure) is { } reason && ByReason.TryGetValue(reason, out StartupFailureCause cause)) return cause;
            // Without the name of a driver command it was the window host that failed.
            if (failure is VulkanBackendCreationUnsupportedException
                { Reason: VulkanBackendCreationRefusal.WindowSurfaceUnavailable, MissingRequirement: not null })
                return StartupFailureCause.DriverLacksFeature;
            // A stored backend choice came first here. What the player can fix is why the platform default failed.
            failure = failure is GpuNoUsableBackendException both ? both.FallbackFailure : failure.InnerException;
        }
        return StartupFailureCause.Other;
    }

    internal static bool TryGetDirect3D11Redirect(Exception failure, out IReadOnlyList<string>? names)
    {
        while (failure is not null)
        {
            if (failure is VulkanBackendCreationStateException { RequestedBackend: not null } state)
            {
                names = state.CandidateNames;
                return true;
            }
            if (failure is VulkanBackendCreationUnsupportedException { RequestedBackend: not null })
            {
                names = null;
                return true;
            }
            Exception? next = failure.InnerException;
            if (next is null) break;
            failure = next;
        }
        names = null;
        return false;
    }

    static Enum? ReasonOf(Exception failure) => failure switch
    {
        VulkanBackendCreationUnsupportedException refusal => refusal.Reason,
        VulkanBackendCreationStateException refusal => refusal.Reason,
        VulkanFeatureException refusal => refusal.Reason,
        MetalBackendCreationUnsupportedException refusal => refusal.Reason,
        MetalBackendCreationStateException refusal => refusal.Reason,
        NativeWindowException { BackendFailure: { } library } => library.Status,
        _ => null,
    };
}
