using System;
using System.Buffers;
using System.Linq;
using System.Text.Json;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_diagnostic_read_kind;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed partial class CppGpuPipeline : IGpuPipelineDiagnostics, IGpuPipelineConstructionDiagnostics,
    IGpuBudgetedPipelineDiagnostics
{
    public GpuPipelineCompilerReport ReadCompilerReport()
        => ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, out _);

    public GpuPipelineCompilerReadResult ReadCompilerReport(GpuPipelineCompilerReadRequest limits,
        Action<string> checkOperation, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(checkOperation);
        cancellation.ThrowIfCancellationRequested();
        checkOperation(nameof(ReadCompilerReport));
        cancellation.ThrowIfCancellationRequested();
        var report = ReadCompilerReport(limits, out var reason);
        cancellation.ThrowIfCancellationRequested();
        checkOperation(nameof(ReadCompilerReport));
        cancellation.ThrowIfCancellationRequested();
        bool complete = report.Status != GpuDiagnosticStatus.Invalid;
        bool enumeration = Owner.DiagnosticConfiguration.CompilerMetadataEnabled;
        bool countsKnown = complete && enumeration;
        int executables = report.Executables.Length;
        int statistics = report.Executables.Sum(row => row.Statistics.Length);
        var counts = new GpuPipelineCompilerReadCounts(enumeration, countsKnown ? (uint)executables : null,
            countsKnown ? (ulong)statistics : null, executables, statistics, countsKnown ? 0u : null,
            countsKnown ? 0ul : null, complete, null, null);
        return new(limits, report, complete, counts, complete ? null : reason.ToString(), []);
    }

    unsafe GpuPipelineCompilerReport ReadCompilerReport(GpuPipelineCompilerReadRequest limits,
        out GpuDiagnosticAvailabilityReason reason)
    {
        const string operation = nameof(ReadCompilerReport);
        const int maximumBytes = (int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES;
        ulong pipeline = HandleOrZero;
        if (pipeline == 0)
        {
            reason = GpuDiagnosticAvailabilityReason.CaptureMissing;
            return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, "The pipeline was disposed.", []);
        }
        int capacity = Owner.DiagnosticConfiguration.CompilerMetadataEnabled ? maximumBytes : 0;
        byte[]? rented = capacity == 0 ? null : ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            fixed (byte* bytes = rented)
            {
                var request = new khaoz_gpu_diagnostic_read_desc
                {
                    size = (uint)sizeof(khaoz_gpu_diagnostic_read_desc),
                    version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                    kind = (uint)KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA,
                    byte_capacity = (uint)capacity,
                    bytes = bytes,
                    max_executables = (uint)limits.MaximumExecutables,
                    max_statistics_per_executable = (uint)limits.MaximumStatisticsPerExecutable,
                    max_total_statistics = (uint)limits.MaximumTotalStatistics,
                    max_text_utf8_bytes = (uint)limits.MaximumTextUtf8Bytes,
                    max_compiler_flags_utf8_bytes = (uint)limits.MaximumCompilerFlagsUtf8Bytes,
                    max_enumeration_attempts = (uint)limits.MaximumEnumerationAttempts,
                };
                var result = new khaoz_gpu_diagnostic_read_result
                {
                    size = (uint)sizeof(khaoz_gpu_diagnostic_read_result),
                    version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                };
                khaoz_gpu_refusal refusal;
                int status = khaoz_gpu_pipeline_read_diagnostics(Owner.Handle, pipeline, &request, &result, &refusal);
                if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET)
                {
                    reason = GpuDiagnosticAvailabilityReason.LimitExceeded;
                    return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, reason.ToString(), []);
                }
                if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE)
                    throw CppGpuDiagnosticRefusal.Unavailable(operation, (GpuDiagnosticAvailabilityReason)refusal.binding,
                        Owner.Capabilities.DeviceName, pipeline);
                CppGpuCall.Check(status, in refusal, operation);
                reason = (GpuDiagnosticAvailabilityReason)result.reason;
                return MaterializeCompilerReport(ConstructionIdentity, in result,
                    new ReadOnlySpan<byte>(bytes, (int)result.written_bytes));
            }
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    internal static GpuPipelineCompilerReport MaterializeCompilerReport(GpuPipelineConstructionIdentity construction,
        in khaoz_gpu_diagnostic_read_result result, ReadOnlySpan<byte> payload)
    {
        var status = (GpuDiagnosticStatus)result.status;
        if (status is GpuDiagnosticStatus.Unsupported or GpuDiagnosticStatus.Invalid)
            return new(construction, status, ((GpuDiagnosticAvailabilityReason)result.reason).ToString(), []);
        if (status != GpuDiagnosticStatus.Available)
            return new(construction, GpuDiagnosticStatus.Invalid, "Unknown native diagnostic status.", []);
        return JsonSerializer.Deserialize<GpuPipelineCompilerReport>(payload)
            ?? throw new JsonException("The pipeline diagnostic payload was empty.");
    }
}

internal static class CppGpuDiagnosticRefusal
{
    internal static VulkanFeatureException Unavailable(string operation, GpuDiagnosticAvailabilityReason reason,
        string? device = null, ulong? pipeline = null, GpuPipelineDiagnosticRequest? request = null)
        => new(VulkanFeatureRefusal.CandidateFeatureUnavailable, "The requested Vulkan pipeline diagnostics are unavailable.")
        { FeatureName = operation, DeviceName = device, DiagnosticReason = reason, PipelineHandle = pipeline,
          DiagnosticRequest = request };

    internal static VulkanFeatureException CaptureUnavailable(GpuPipelineDiagnosticRequest request,
        GpuDiagnosticAvailabilityReason reason)
        => Unavailable(request.RuntimeInvocations ? nameof(request.RuntimeInvocations) : nameof(request.CompilerMetadata),
            reason, request: request);
}
