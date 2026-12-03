using System;
using System.Buffers;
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
    static readonly GpuDiagnosticDigest UnavailableConfiguration = new(null, GpuDiagnosticIdentityEncoding.ConfigurationDomain,
        GpuDiagnosticStatus.Unsupported, "The native Vulkan ABI does not expose the effective device diagnostic configuration.");

    public GpuPipelineConstructionIdentity ConstructionIdentity { get; } = construction;

    internal static GpuPipelineConstructionIdentity CreateConstructionIdentity(VulkanPipelineIdentity identity)
        => VulkanPipelineDiagnostics.CreateConstructionIdentity(identity, UnavailableConfiguration);

    public unsafe GpuPipelineCompilerReport ReadCompilerReport()
    {
        const string operation = nameof(ReadCompilerReport);
        const int maximumBytes = (int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES;
        var limits = VulkanPipelineDiagnostics.MaximumRequest;
        int capacity = Owner.SupportsPipelineDiagnostics ? maximumBytes : 0;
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
                ulong pipeline = Handle;
                khaoz_gpu_refusal refusal;
                int status = khaoz_gpu_pipeline_read_diagnostics(Owner.Handle, pipeline, &request, &result, &refusal);
                if (refusal.reason == (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE)
                    throw CppGpuDiagnosticRefusal.Unavailable(operation, (GpuDiagnosticAvailabilityReason)refusal.binding,
                        Owner.Capabilities.DeviceName, pipeline);
                CppGpuCall.Check(status, in refusal, operation);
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
        => Unavailable(request.CompilerMetadata ? nameof(request.CompilerMetadata) : nameof(request.RuntimeInvocations),
            reason, request: request);
}
