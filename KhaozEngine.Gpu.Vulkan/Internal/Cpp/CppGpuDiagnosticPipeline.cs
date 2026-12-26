using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_diagnostic_read_kind;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal abstract class CppGpuDiagnosticPipeline(CppGpuDevice owner, ulong handle, string kind,
    GpuPipelineConstructionIdentity construction)
    : CppGpuResource(owner, handle, kind), IGpuPipelineDiagnostics, IGpuPipelineConstructionDiagnostics
{
    public GpuPipelineConstructionIdentity ConstructionIdentity { get; } = construction;

    public unsafe GpuPipelineCompilerReport ReadCompilerReport()
        => ReadNativeCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, null, out _, out _);

    protected unsafe GpuPipelineCompilerReport ReadNativeCompilerReport(GpuPipelineCompilerReadRequest limits,
        khaoz_gpu_compiler_read_counts* observed, out GpuDiagnosticAvailabilityReason reason, out VulkanResultException? loss, int byteCapacity = (int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES)
    {
        const string operation = nameof(ReadCompilerReport);
        loss = null;
        ulong pipeline = HandleOrZero;
        if (pipeline == 0)
        {
            reason = GpuDiagnosticAvailabilityReason.CaptureMissing;
            return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, "The pipeline was disposed.", []);
        }
        if ((uint)byteCapacity > KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES) throw new ArgumentOutOfRangeException(nameof(byteCapacity));
        int capacity = Owner.DiagnosticConfiguration.CompilerMetadataEnabled ? byteCapacity : 0;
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
                int status = observed == null
                    ? khaoz_gpu_pipeline_read_diagnostics(Owner.Handle, pipeline, &request, &result, &refusal)
                    : khaoz_gpu_pipeline_read_budgeted_diagnostics(Owner.Handle, pipeline, &request, &result, observed, &refusal);
                Owner.NoteLoss(in refusal);
                if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTIC_BUDGET)
                {
                    reason = GpuDiagnosticAvailabilityReason.LimitExceeded;
                    return new(ConstructionIdentity, GpuDiagnosticStatus.Invalid, reason.ToString(), []);
                }
                if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE)
                    throw CppGpuDiagnosticRefusal.Unavailable(operation, (GpuDiagnosticAvailabilityReason)refusal.binding,
                        Owner.Capabilities.DeviceName, pipeline);
                if (observed != null && status == (int)khaoz_status_code.KHAOZ_ERROR_FAULTED
                    && refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST
                    && result.written_bytes != 0)
                    loss = new VulkanResultException(VulkanResultRefusal.CandidateDeviceLost, CppGpuCall.Message(operation))
                    {
                        Call = Marshal.PtrToStringUTF8((nint)refusal.driver_call) ?? operation,
                        ResultCode = refusal.driver_result,
                        ResultToken = VulkanResultCodes.Token(refusal.driver_result),
                    };
                else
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
        var report = GpuPipelineDiagnosticJson.DeserializeReport(payload)
            ?? throw new JsonException("The pipeline diagnostic payload was empty.");
        return report.Status == GpuDiagnosticStatus.Invalid && report.Reason is null
            && result.reason != (uint)GpuDiagnosticAvailabilityReason.None
            ? report with { Reason = ((GpuDiagnosticAvailabilityReason)result.reason).ToString() } : report;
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
