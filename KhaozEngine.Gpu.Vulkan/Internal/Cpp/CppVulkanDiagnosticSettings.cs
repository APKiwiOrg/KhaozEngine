namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed record CppVulkanDiagnosticSettings(VulkanHeadlessDiagnosticSettings Startup,
    GpuPipelineDiagnosticRequest Diagnostics) : IGpuHeadlessDiagnosticSettings
{
    public GpuBackendKind Backend => GpuBackendKind.VulkanNative;

    public IGpuHeadlessDiagnosticSettings WithDiagnostics(GpuPipelineDiagnosticRequest request)
        => this with { Diagnostics = request };

    public IGpuHeadlessDiagnosticSettings WithAdapter(string adapterKey)
        => this with { Startup = Startup with { AdapterKey = adapterKey } };
}
