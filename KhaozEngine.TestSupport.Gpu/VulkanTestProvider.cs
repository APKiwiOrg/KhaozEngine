using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Gpu.Vulkan;
using Silk.NET.Core.Loader;

namespace KhaozEngine.Tests.Gpu;

internal static class VulkanTestProvider
{
    internal const string Variable = "KE_VULKAN_TEST_PROVIDER";
    internal static string? ExplicitMode { get; } = Parse(Environment.GetEnvironmentVariable(Variable));
    static readonly IGpuBackendProvider? Candidate =
        ExplicitMode == "candidate" ? KhaozEngineVulkan.CreateCandidate() : null;

    internal static void Prepare()
    {
        if (ExplicitMode is null) return;
        string? loader = Environment.GetEnvironmentVariable("KE_VULKAN_SUITE_LOADER");
        if (!string.IsNullOrEmpty(loader) && PathResolver.Default is DefaultPathResolver resolver)
            resolver.Resolvers = [_ => [loader]];
        VulkanSuiteObservation.CapturePumps();
        GpuTestRegistration.RegisterVulkan = Register;
        Register();
    }

    internal static void Register()
    {
        if (Candidate is null)
            KhaozEngineVulkan.Register();
        else
            GpuBackendProviders.Register(GpuBackendKind.VulkanNative, Candidate);
    }

    internal static string? Parse(string? value) => value switch
    {
        null or "" => null,
        "control" or "candidate" => value,
        _ => throw new ArgumentOutOfRangeException(Variable, value, "Select control or candidate."),
    };
}
