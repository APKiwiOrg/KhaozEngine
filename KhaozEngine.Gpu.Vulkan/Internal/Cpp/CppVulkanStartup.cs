using System;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

/// <summary>Reads and reports the settings of one C++ Vulkan device, as the managed backend does.</summary>
internal static class CppVulkanStartup
{
    internal const string MissingDriver = "A compatible Vulkan driver";

    /// <summary>The sentence that says why the support probe answered no.</summary>
    internal static string UnsupportedReason(Exception error)
        => (error as VulkanBackendCreationUnsupportedException)?.MissingRequirement switch
        {
            MissingDriver => VulkanSupportProbe.NoDriverInstalled,
            { } requirement => requirement,
            null => (error.InnerException ?? error).Message,
        };

    /// <summary>Reads the environment of an ordinary device and warns about every setting the backend cannot use.</summary>
    internal static (VulkanValidationMode Validation, int FramesInFlight, GpuPipelineDiagnosticRequest? Diagnostics)
        ReadEnvironment(bool windowed, ILogger log)
    {
        var validation = VulkanValidation.FromEnvironment(out string? unrecognized);
        if (unrecognized is not null) log.Warn(VulkanValidation.UnrecognizedWarning(unrecognized));
        int framesInFlight = VulkanFramesInFlight.FromEnvironment(out unrecognized);
        if (unrecognized is not null) log.Warn(VulkanFramesInFlight.UnrecognizedWarning(unrecognized, poolsPerFrame: false));
        if (windowed) ReportAcquire(log);
        bool statistics = Environment.GetEnvironmentVariable(VulkanPipelineDiagnostics.EnvVarName) == "1";
        return (validation, framesInFlight, statistics ? new(CompilerMetadata: true, RuntimeInvocations: false) : null);
    }

    static void ReportAcquire(ILogger log)
    {
        var requested = VulkanAcquire.FromEnvironment(out string? unrecognized);
        if (unrecognized is not null) log.Warn(VulkanAcquire.UnrecognizedWarning(unrecognized, stallSupported: false));
        if (requested == VulkanAcquireMode.Stall) log.Warn(VulkanAcquire.StallUnsupportedWarning());
        log.Info(VulkanAcquire.ActiveDescription(VulkanAcquireMode.Semaphore, stallSupported: false));
    }

    /// <summary>Opens the device, and once more without validation when only CI would need the layer this machine lacks.</summary>
    internal static GpuProviderDevice Open(VulkanValidationMode validation, int framesInFlight, ILogger log,
        Func<bool, GpuProviderDevice> open)
    {
        bool armed = VulkanValidation.WantsMessenger(validation);
        GpuProviderDevice device;
        try
        {
            device = open(true);
        }
        catch (VulkanValidationException refusal) when (refusal.Reason == VulkanValidationRefusal.MessengerUnavailable)
        {
            if (VulkanValidationRequirements.IsCi(Environment.GetEnvironmentVariable("CI")) || !CppValidationLayer.IsMissing())
                throw;
            log.Warn(VulkanValidation.LayerUnavailableWarning(validation));
            armed = false;
            device = open(false);
        }

        log.Info(VulkanFramesInFlight.ActiveDescription(framesInFlight, poolsPerFrame: false));
        if (armed) log.Info(VulkanValidation.ActiveDescription(validation, namesObjects: false));
        return device;
    }
}
