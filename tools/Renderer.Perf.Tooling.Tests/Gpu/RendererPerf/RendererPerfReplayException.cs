using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public enum RendererPerfReplayRefusal
{
    BundleProgramKindMismatch,
    BundleBackendMismatch,
    BundleProgramSourceMissing,
    BundleProgramIdentityMismatch,
    BundleComputeStageMismatch,
    BundleComputeWorkgroupMismatch,
    BundleGraphicsStageMismatch,
    LegacySourceUnsupported,
}

public sealed class RendererPerfReplayException : InvalidOperationException
{
    internal RendererPerfReplayException(RendererPerfReplayRefusal reason, RendererPerfBundleProgramReference program,
        GpuBackendKind backend, string message) : base(message)
    {
        Reason = reason;
        ProgramId = program.Id;
        Variant = program.Variant;
        CapturedBackend = program.Backend;
        Backend = backend;
    }

    internal RendererPerfReplayException(int capturedShaderId, GpuBackendKind backend)
        : this(RendererPerfReplayRefusal.LegacySourceUnsupported, new("", "", backend), backend,
            "Captured shader source has no compiled program identity.") => CapturedShaderId = capturedShaderId;

    public RendererPerfReplayRefusal Reason { get; }
    public int? CapturedShaderId { get; }
    public string ProgramId { get; }
    public string Variant { get; }
    public GpuBackendKind CapturedBackend { get; }
    public GpuBackendKind Backend { get; }
}
