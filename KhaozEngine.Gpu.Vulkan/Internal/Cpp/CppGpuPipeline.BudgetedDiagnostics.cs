using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed partial class CppGpuPipeline
{
    static readonly GpuPipelineCompilerReadCounts UnstartedCounts = new(true, null, null, 0, 0, null, null, false, null, null);

    public GpuPipelineCompilerReadResult ReadCompilerReport(GpuPipelineCompilerReadRequest limits,
        Action<string> checkOperation, CancellationToken cancellation)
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
            if (!configuration.PipelineStatisticsSupported)
            {
                counts = counts with { EnumerationRequired = false, CountsComplete = true };
                report = report with { Status = GpuDiagnosticStatus.Unsupported, Reason = nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported) };
                return new(limits, report, true, counts, null, []);
            }

            VulkanCompilerReadAdmission.Check("vkGetPipelineExecutablePropertiesKHR/count-before", checkOperation, cancellation);
            report = ReadNativeCompilerReport(limits);
            if (report.Status != GpuDiagnosticStatus.Invalid)
                counts = CompletedCounts(report);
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

    static GpuPipelineCompilerReadCounts CompletedCounts(GpuPipelineCompilerReport report)
    {
        int executables = report.Executables.Length;
        int statistics = report.Executables.Sum(row => row.Statistics.Length);
        return new(true, (uint)executables, (ulong)statistics, executables, statistics, 0u, 0ul, true, null, null);
    }
}
