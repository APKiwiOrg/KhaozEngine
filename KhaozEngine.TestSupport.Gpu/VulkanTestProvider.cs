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
    internal static bool RunsCpp => ExplicitMode != "control";
    static readonly IGpuBackendProvider? Control = RunsCpp ? null : KhaozEngineVulkan.CreateControl();

    static nint _auditLibrary;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate uint InvalidDeviceLookupCount();
    internal static InvalidDeviceLookupCount? ReadInvalidDeviceLookups { get; private set; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void InstanceCreationRefusal(int refuse);
    internal static InstanceCreationRefusal? RefuseInstanceCreation { get; private set; }

    internal static bool HasAuditExport(string name) => NativeLibrary.TryGetExport(_auditLibrary, name, out _);

    internal static void Prepare()
    {
        if (ExplicitMode is null && string.IsNullOrEmpty(VulkanSuiteObservation.EvidenceDirectory)) return;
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

        _auditLibrary = NativeLibrary.Load(loader);
        VulkanTestAudit.SetContext = Marshal.GetDelegateForFunctionPointer<VulkanAuditSetContext>(
            NativeLibrary.GetExport(_auditLibrary, "ke_vulkan_audit_set_context"));
        ReadInvalidDeviceLookups = Marshal.GetDelegateForFunctionPointer<InvalidDeviceLookupCount>(
            NativeLibrary.GetExport(_auditLibrary, "ke_vulkan_audit_invalid_device_lookups"));
        RefuseInstanceCreation = Marshal.GetDelegateForFunctionPointer<InstanceCreationRefusal>(
            NativeLibrary.GetExport(_auditLibrary, "ke_vulkan_audit_refuse_instance_creation"));
    }

    internal static void Register()
    {
        if (Control is null)
            KhaozEngineVulkan.Register();
        else
            GpuBackendProviders.Register(GpuBackendKind.VulkanNative, Control);
    }

    internal static string? Parse(string? value) => value switch
    {
        null or "" => null,
        "control" or "candidate" => value,
        _ => throw new ArgumentOutOfRangeException(Variable, value, "Select control or candidate."),
    };
}
