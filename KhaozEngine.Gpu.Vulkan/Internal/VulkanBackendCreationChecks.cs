using System;
using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Gpu.Vulkan.Internal;

/// <summary>Value-only post-probe native Vulkan device admission.</summary>
internal static class VulkanBackendCreationChecks
{
    internal static void RequirePinnedAdapterForTests(int chosen, string adapterKey)
    {
        if (chosen >= 0) return;
        throw new VulkanBackendCreationStateException(VulkanBackendCreationRefusal.PinnedAdapterUnavailable,
            "The pinned Vulkan UUID is unavailable or ineligible.")
        { AdapterKey = adapterKey };
    }

    internal static void RequirePhysicalDevicesForTests(uint count,
        VulkanBackendCreationRefusal reason = VulkanBackendCreationRefusal.PhysicalDevicesMissing)
    {
        if (count != 0) return;
        throw new VulkanBackendCreationStateException(reason,
            "The native Vulkan backend found no physical device. That is a loader with no installed ICD behind it.")
        { PhysicalDeviceCount = count };
    }

    /// <summary>The rule that refused these adapters, which is a too old driver when none of them reaches Vulkan 1.3.</summary>
    internal static VulkanBackendCreationRefusal AdapterRule(IReadOnlyList<VulkanPhysicalDeviceInfo> candidates,
        VulkanBackendCreationRefusal rule)
        => candidates.Count > 0 && candidates.All(candidate => candidate.ApiVersion < VulkanDeviceRequirements.MinimumApiVersion)
            ? VulkanBackendCreationRefusal.DriverTooOld : rule;

    internal static void RequireEligibleDeviceForTests(bool eligible, IReadOnlyList<VulkanPhysicalDeviceInfo> candidates)
    {
        if (eligible) return;
        var reasons = new List<string>(candidates.Count);
        var names = new string[candidates.Count];
        var rejections = new string?[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            names[i] = candidates[i].Name;
            rejections[i] = candidates[i].RejectionReason;
            reasons.Add(names[i] + ": " + (rejections[i] ?? "no reason recorded"));
        }
        throw new VulkanBackendCreationStateException(AdapterRule(candidates, VulkanBackendCreationRefusal.EligibleDeviceMissing),
            "No physical device on this machine can run the native Vulkan backend, on a machine whose support "
            + "probe answered yes. Every device and its own reason: " + string.Join(". ", reasons)
            + ". The probe and this call ask the same requirement method, so a disagreement means the machine "
            + "changed between them.")
        { CandidateCount = candidates.Count, CandidateNames = names, CandidateRejections = rejections };
    }
}
