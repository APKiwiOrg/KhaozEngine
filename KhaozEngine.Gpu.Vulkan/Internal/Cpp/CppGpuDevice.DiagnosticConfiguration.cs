using System;
using System.Globalization;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal unsafe partial class CppGpuDevice : IGpuDeviceDiagnosticConfiguration
{
    public GpuEffectiveDiagnosticConfiguration DiagnosticConfiguration { get; }
    internal VulkanPipelineDiagnostics PipelineEvidence { get; }

    internal uint DriverVersionForTests => DescribeDiagnostics(nameof(DriverVersionForTests)).driver_version;

    internal void RequireCompilerOwner() => DescribeDiagnostics(nameof(IGpuBudgetedPipelineDiagnostics.ReadCompilerReport));

    khaoz_gpu_device_diagnostic_info DescribeDiagnostics(string operation)
    {
        var info = new khaoz_gpu_device_diagnostic_info
        {
            size = (uint)sizeof(khaoz_gpu_device_diagnostic_info),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        khaoz_gpu_refusal refusal;
        Check(khaoz_gpu_device_describe_diagnostics(Handle, &info, &refusal), in refusal, operation);
        return info;
    }

    GpuEffectiveDiagnosticConfiguration ReadDiagnosticConfiguration(GpuPipelineDiagnosticRequest diagnostics,
        VulkanValidationMode mode, bool validationEnabled)
    {
        var info = DescribeDiagnostics(nameof(ReadDiagnosticConfiguration));
        ReadOnlySpan<byte> adapter = info.adapter_id;
        var validation = VulkanInstanceValidation.Select(mode, validationEnabled ? [VulkanValidation.LayerName] : []);
        bool capture = info.capture_flags != 0;
        return new(Backend, "uuid:" + Convert.ToHexStringLower(adapter),
            "VkPhysicalDeviceProperties.driverVersion=" + info.driver_version.ToString(CultureInfo.InvariantCulture),
            diagnostics, capture, false, false, validationEnabled, SupportsPipelineDiagnostics, capture,
            info.capture_flags, [new("frontend", "khaozengine.shader-bundle/1")],
            [new("cache.pipeline", (capture ? null : PipelineCache?.Path) ?? "disabled"), new("drain", "timeline"),
             new("recording", "vulkan-cpp"), new("validation.actual", validation.DiagnosticConfiguration)]);
    }
}
