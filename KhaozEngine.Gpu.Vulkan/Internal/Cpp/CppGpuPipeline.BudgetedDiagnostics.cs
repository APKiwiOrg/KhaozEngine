using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_compiler_count_flag;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed partial class CppGpuPipeline
{
    static readonly GpuPipelineCompilerReadCounts UnstartedCounts = new(true, null, null, 0, 0, null, null, false, null, null);

    public GpuPipelineCompilerReadResult ReadCompilerReport(GpuPipelineCompilerReadRequest limits,
        Action<string> checkOperation, CancellationToken cancellation)
        => ReadCompilerReport(limits, checkOperation, cancellation, (int)KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES);

    internal unsafe GpuPipelineCompilerReadResult ReadCompilerReport(GpuPipelineCompilerReadRequest limits,
        Action<string> checkOperation, CancellationToken cancellation, int byteCapacity)
    {
        string? refusal = null;
        var report = new GpuPipelineCompilerReport(ConstructionIdentity, GpuDiagnosticStatus.Invalid, null, []);
        var counts = UnstartedCounts;
        try
        {
            RefuseIf(VulkanCompilerReadAdmission.RequestRefusal(limits));
            VulkanCompilerReadAdmission.Check("read-start", checkOperation, cancellation);
            RefuseIf(VulkanCompilerReadAdmission.WitnessRefusal(ConstructionIdentity, limits));
            RefuseIf(HandleOrZero == 0 ? "The pipeline was disposed." : null);
            var configuration = Owner.DiagnosticConfiguration;
            RefuseIf(configuration.Requested.CompilerMetadata ? null : "Compiler capture was not requested.");
            if (configuration.PipelineStatisticsSupported)
                VulkanCompilerReadAdmission.Check("vkGetPipelineExecutablePropertiesKHR/count-before", checkOperation, cancellation);
            var observed = new khaoz_gpu_compiler_read_counts
            {
                size = (uint)sizeof(khaoz_gpu_compiler_read_counts),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            };
            report = ReadNativeCompilerReport(limits, &observed, out var nativeReason, out var loss, byteCapacity);
            counts = ObservedCounts(report, observed, nativeReason);
            if (loss is not null) throw loss;
            if (configuration.PipelineStatisticsSupported)
                VulkanCompilerReadAdmission.Check("native-read-after", checkOperation, cancellation);
            RefuseIf(report.Status == GpuDiagnosticStatus.Invalid ? report.Reason ?? "Invalid native compiler report." : null);
            return new(limits, report, true, counts, null, []);
        }
        catch (Exception error)
        {
            var failures = ImmutableArray.CreateBuilder<GpuDiagnosticFailure>();
            GpuDiagnosticFailureException.Append(failures, "vulkan.compiler-read", error);
            string reason = refusal ?? VulkanCompilerReadAdmission.FailureReason(error);
            return new(limits, report with { Status = GpuDiagnosticStatus.Invalid, Reason = reason },
                false, counts, reason, failures.ToImmutable());
        }

        void RefuseIf(string? reason)
        {
            if (reason is null)
                return;
            refusal = reason;
            throw new InvalidOperationException(reason);
        }
    }

    static GpuPipelineCompilerReadCounts ObservedCounts(GpuPipelineCompilerReport report,
        khaoz_gpu_compiler_read_counts observed, GpuDiagnosticAvailabilityReason reason)
    {
        if (report.Status == GpuDiagnosticStatus.Unsupported && reason == GpuDiagnosticAvailabilityReason.DeviceUnsupported)
            return UnstartedCounts with { EnumerationRequired = false, CountsComplete = true };

        int executables = report.Executables.Length;
        int statistics = report.Executables.Sum(row => row.Statistics.Length);
        uint? executableCount = Has(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT) ? observed.executable_count : null;
        ulong? totalStatistics = Has(KHAOZ_GPU_COMPILER_TOTAL_STATISTICS) ? observed.total_statistics : null;
        uint? omittedExecutables = Has(KHAOZ_GPU_COMPILER_EXECUTABLE_COUNT_COMPLETE) ? executableCount - (uint)executables : null;
        return new(true, executableCount, totalStatistics, executables, statistics, omittedExecutables,
            totalStatistics - (ulong)statistics, totalStatistics.HasValue,
            Has(KHAOZ_GPU_COMPILER_REFUSED_EXECUTABLE_INDEX) ? observed.refused_executable_index : null,
            Has(KHAOZ_GPU_COMPILER_REFUSED_COUNT) ? observed.refused_count : null);

        bool Has(khaoz_gpu_compiler_count_flag flag) => (observed.flags & (uint)flag) != 0;
    }
}
