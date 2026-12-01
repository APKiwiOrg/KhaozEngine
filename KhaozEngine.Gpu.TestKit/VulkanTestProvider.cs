using System;
using KhaozEngine.Gpu.Vulkan;

namespace KhaozEngine.Gpu.TestKit;

internal static class VulkanTestProvider
{
    internal const string Variable = "KE_VULKAN_TEST_PROVIDER";
    internal static string? ExplicitMode { get; } = Parse(Environment.GetEnvironmentVariable(Variable));
    static readonly IGpuBackendProvider? Candidate =
        ExplicitMode == "candidate" ? KhaozEngineVulkan.CreateCandidate() : null;

    internal static void Register()
    {
        if (Candidate is null)
            KhaozEngineVulkan.Register();
        else
            GpuBackendProviders.Register(GpuBackendKind.VulkanNative, Candidate);

        VulkanSuiteObservation.Start();
    }

    internal static string? Parse(string? value) => value switch
    {
        null or "" => null,
        "control" or "candidate" => value,
        _ => throw new ArgumentOutOfRangeException(Variable, value, "Select control or candidate."),
    };
}
