using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.TestKit;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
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
        if (!string.IsNullOrEmpty(loader)) InstallAuditLoader(loader);
        VulkanSuiteObservation.CapturePumps();
        GpuTestRegistration.RegisterVulkan = Register;
        Register();
    }

    static void InstallAuditLoader(string loader)
    {
        var resolver = (DefaultPathResolver)PathResolver.Default;
        var normal = resolver.Resolvers;
        resolver.Resolvers = [name => Path.GetFileName(name) is
            "libvulkan.so.1" or "libvulkan.so" or "libvulkan.dylib" or "libvulkan.1.dylib" or
            "libMoltenVK.dylib" or "vulkan-1.dll"
                ? [loader] : normal.SelectMany(resolve => resolve(name))];

        nint library = NativeLibrary.Load(loader);
        VulkanTestAudit.SetContext = Marshal.GetDelegateForFunctionPointer<VulkanAuditSetContext>(
            NativeLibrary.GetExport(library, "ke_vulkan_audit_set_context"));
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
