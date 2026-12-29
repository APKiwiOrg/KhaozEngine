using System;
using System.Globalization;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

internal sealed record RendererPerfNativeFacts(uint Vendor, uint Device, string Driver, string Recording,
    int TimestampBits, double TimestampPeriodNs);

// Cold, test-only inspection of the selected native device. No backend API or package changes.
internal static class RendererPerfNativeIdentity
{
    internal static RendererPerfNativeFacts Read(IGpuDevice device, RendererPerfExecutionClass executionClass = RendererPerfExecutionClass.Performance)
    {
        RendererPerfManifest.Require(device.Diagnostics.SoftwareAdapter == (executionClass == RendererPerfExecutionClass.Rehearsal) && device.Capabilities.SupportsTimestamps
            && device.Capabilities.SupportsCompletionFences, "Admission", "The native adapter, timestamps and completion fences are required.");
        RendererPerfNativeFacts facts;
        if (device is VulkanGpuDevice vulkan)
        {
            var configuration = vulkan.DiagnosticConfiguration;
            RendererPerfManifest.Require(vulkan.DiagnosticValidationRequest == VulkanValidationMode.Off
                && !configuration.ValidationEnabled && !configuration.DebugLayerEnabled
                && !configuration.CompilerMetadataEnabled && !configuration.RuntimeInvocationsEnabled && configuration.PipelineCaptureFlags == 0,
                "Admission", "Validation or compiler/invocation diagnostics cannot enter timed blocks.");
            var identity = vulkan.DiagnosticAdapterIdentity
                ?? throw new InvalidOperationException("The selected native Vulkan adapter identity was not retained.");
            facts = new(identity.VendorId, identity.DeviceId,
                "VkPhysicalDeviceProperties.driverVersion=" + identity.DriverVersion.ToString(CultureInfo.InvariantCulture),
                "vulkan-native", vulkan.TimestampSupport.ValidBits, vulkan.TimestampSupport.TickPeriodNanoseconds);
        }
        else throw new RendererPerfProtocolException("Admission", "Only the approved native backends can enter this workload.");
        RendererPerfManifest.Require(RendererPerfAdapterPolicy.Matches(executionClass, device.Diagnostics.SoftwareAdapter,
            "vulkan", facts.Vendor, facts.Device)
            && facts.TimestampBits is >= 1 and <= 64
            && double.IsFinite(facts.TimestampPeriodNs) && facts.TimestampPeriodNs > 0,
            "Admission", "Actual native adapter identity or timestamp calibration does not satisfy the execution class.");
        return facts;
    }
}
