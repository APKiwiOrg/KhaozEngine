using System;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed partial class MetalGpuDevice : IGpuDeviceDiagnosticConfiguration
{
    GpuEffectiveDiagnosticConfiguration? _diagnosticConfiguration;
    public GpuEffectiveDiagnosticConfiguration DiagnosticConfiguration => _diagnosticConfiguration
        ?? throw new InvalidOperationException("This device did not use explicit frozen diagnostic settings.");
    [SupportedOSPlatform("macos")]
    static GpuEffectiveDiagnosticConfiguration EffectiveConfiguration(MTLDevice device, MetalHeadlessDiagnosticSettings settings, string? cache)
        => settings.EffectiveConfiguration(device.RegistryId(), device.ClassName().Contains("Debug", StringComparison.Ordinal),
            cache, settings.CompileCache);
}
