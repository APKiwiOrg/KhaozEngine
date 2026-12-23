using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

/// <summary>Reports a KE_METAL_DEVICE request that the C++ backend, which opens only the system default, cannot honour.</summary>
internal static class CppMetalDeviceRequest
{
    [SupportedOSPlatform("macos")]
    internal static void WarnUnlessSystemDefault(in MetalDeviceRequest request, ILogger log)
    {
        if (request.Kind == MetalDeviceRequestKind.Default) return;
        var (devices, systemDefault) = MetalDeviceEnumeration.ReadCandidates();
        if (SubstitutionWarning(in request, devices, systemDefault) is { } warning) log.Warn(warning);
    }

    internal static string? SubstitutionWarning(in MetalDeviceRequest request,
        IReadOnlyList<MetalDeviceCandidate> devices, ulong systemDefault)
    {
        int chosen = MetalDeviceSelection.Choose(in request, devices, out string? warning);
        if (warning is not null || chosen == MetalDeviceSelection.NoDevice
            || devices[chosen].RegistryId == systemDefault) return warning;

        int opened = 0;
        while (opened < devices.Count && devices[opened].RegistryId != systemDefault) opened++;
        return MetalDeviceSelection.Describe(opened, in request, devices, requestHonoured: false);
    }
}
