using System;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan;

/// <summary>A structured VulkanBackendCreation refusal.</summary>
public sealed class VulkanBackendCreationUnsupportedException : NotSupportedException, IGpuDriverStartupRefusal
{
    /// <summary>Creates a refusal with its required reason and existing diagnostic data.</summary>
    public VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal reason, string message) : base(message)
    {
        Reason = reason;
    }

    /// <summary>Creates a refusal while retaining the native loader failure.</summary>
    public VulkanBackendCreationUnsupportedException(VulkanBackendCreationRefusal reason, string message, Exception inner)
        : base(message, inner) => Reason = reason;

    /// <summary>The rule that refused the operation.</summary>
    public VulkanBackendCreationRefusal Reason { get; }

    /// <summary>WindowKind associated with the refused operation, when applicable.</summary>
    public GpuWindowKind? WindowKind { get; init; }

    /// <summary>RequiredTranslationLayer associated with the refused operation, when applicable.</summary>
    public string? RequiredTranslationLayer { get; init; }

    /// <summary>RequiredExtension associated with the refused operation, when applicable.</summary>
    public string? RequiredExtension { get; init; }

    /// <summary>MissingRequirement associated with the refused operation, when applicable.</summary>
    public string? MissingRequirement { get; init; }

    /// <summary>Probe associated with the refused operation, when applicable.</summary>
    public string? Probe { get; init; }

    /// <summary>DriverPackage associated with the refused operation, when applicable.</summary>
    public string? DriverPackage { get; init; }

    /// <summary>LoaderExceptionType associated with the refused operation, when applicable.</summary>
    public Type? LoaderExceptionType { get; init; }

    /// <summary>The process RID for a shared native runtime refusal.</summary>
    public string? RuntimeIdentifier { get; init; }

    /// <summary>The ABI required by the native bindings.</summary>
    public uint? ExpectedAbi { get; init; }

    /// <summary>The ABI reported by the loaded library, when available.</summary>
    public uint? ActualAbi { get; init; }

    /// <summary>The retired backend that led to this refusal, when a redirect was attempted.</summary>
    public GpuBackendKind? RequestedBackend { get; private set; }

    /// <summary>The driver refusal with context from a retired backend redirect, when available.</summary>
    public override string Message => RequestedBackend is null ? base.Message
        : Direct3D11RedirectMessage.Describe(null, base.Message);

    bool IGpuDriverStartupRefusal.CanReportRedirect => Reason is VulkanBackendCreationRefusal.DriverMissing or VulkanBackendCreationRefusal.DriverTooOld
            or VulkanBackendCreationRefusal.LoaderUnavailable or VulkanBackendCreationRefusal.MachineUnsupported
            or VulkanBackendCreationRefusal.WindowInstanceExtensionMissing
        || Reason is VulkanBackendCreationRefusal.WindowSurfaceUnavailable && MissingRequirement is not null;

    void IGpuDriverStartupRefusal.ReportRedirect(GpuBackendKind requestedBackend) => RequestedBackend = requestedBackend;
}
