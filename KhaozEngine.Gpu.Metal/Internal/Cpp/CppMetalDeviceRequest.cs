using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

/// <summary>Reports a KE_METAL_DEVICE request, because the C++ backend opens only the system default device.</summary>
internal static class CppMetalDeviceRequest
{
    internal static void WarnIfSet(in MetalDeviceRequest request, ILogger log)
    {
        if (request.Kind == MetalDeviceRequestKind.Default) return;
        log.Warn($"{MetalDeviceSelection.EnvVarName}='{request.RawValue}' has no effect. "
            + "The Metal backend opens only the system default device.");
    }
}
