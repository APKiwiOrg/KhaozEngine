using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    const string PropertiesCall = "vkGetPipelineExecutablePropertiesKHR", StatisticsCall = "vkGetPipelineExecutableStatisticsKHR";

    /// <summary>A report on the fixture's vertex and fragment executables, by the statistics kept of each one.</summary>
    sealed record CompilerExpectation(int[] Rows, GpuPipelineCompilerReadCounts Known, Type? Failure = null,
        string? LostCall = null, bool InvalidStatistic = false)
    {
        internal GpuPipelineCompilerReadCounts Counts
            => Known with { RetainedExecutables = Rows.Length, RetainedStatistics = Rows.Sum() };

        internal GpuDiagnosticStatus Status => Failure is not null ? GpuDiagnosticStatus.Invalid
            : Rows.Sum() == 0 ? GpuDiagnosticStatus.Unsupported : GpuDiagnosticStatus.Available;
    }

    /// <summary>No driver call was answered, so every total is unknown.</summary>
    static GpuPipelineCompilerReadCounts NothingKnown { get; } = new(true, null, null, 0, 0, null, null, false, null, null);

    static GpuPipelineCompilerReadCounts EverythingRead(uint executables, ulong statistics)
        => new(true, executables, statistics, 0, 0, 0, 0, true, null, null);

    /// <summary>The total of statistics is known only once the driver counted those of the last executable.</summary>
    static GpuPipelineCompilerReadCounts StoppedAt(uint executable, uint omitted)
        => NothingKnown with { ExecutableCount = 2, OmittedExecutables = omitted, RefusedExecutableIndex = executable };

    static CompilerExpectation ExpectedCompilerReport(string scenario) => scenario switch
    {
        "flags-below" => new([], NothingKnown, typeof(InvalidOperationException)),
        "throw-at-count" => new([], NothingKnown, typeof(FormatException)),
        "pre-cancelled" or "cancel-at-count" => new([], NothingKnown, typeof(OperationCanceledException)),
        "loss-properties-count" => new([], NothingKnown, typeof(VulkanResultException), PropertiesCall),

        "executables-below" => new([], NothingKnown with { ExecutableCount = 2, OmittedExecutables = 2, RefusedCount = 2 },
            typeof(InvalidOperationException)),
        // A count is final only with VK_SUCCESS and a fill that fits, so these two omit an unknown number.
        "loss-properties-fill" or "retry-loss" => new([], NothingKnown with { ExecutableCount = 2 },
            typeof(VulkanResultException), PropertiesCall),
        "excess-fill" or "excess-fill-and-limit" => new([], NothingKnown with { ExecutableCount = 3, RefusedCount = 3 },
            typeof(InvalidOperationException)),

        "loss-first-count" or "loss-first-fill" => new([0], StoppedAt(0, omitted: 1), typeof(VulkanResultException), StatisticsCall),
        "per-executable-below" => new([0], StoppedAt(0, omitted: 1) with { RefusedCount = 2 }, typeof(InvalidOperationException)),
        "malformed" or "nan" or "positive-infinity" or "negative-infinity" => new([1], StoppedAt(0, omitted: 1),
            typeof(InvalidOperationException), InvalidStatistic: true),
        // The longer name belongs to the second executable, which therefore leaves no row.
        "text-below" => new([1], StoppedAt(1, omitted: 1), typeof(InvalidOperationException)),

        "loss-second-count" or "loss-second-fill" or "retry-statistic-loss" => new([1, 0], StoppedAt(1, omitted: 0),
            typeof(VulkanResultException), StatisticsCall),
        "excess-statistic-fill" => new([1, 0], StoppedAt(1, omitted: 0) with { RefusedCount = 2 }, typeof(InvalidOperationException)),
        "total-below" or "limit-before-terminal-check" => new([1, 0], StoppedAt(1, omitted: 0) with
        {
            TotalStatistics = 2, OmittedStatistics = 1, CountsComplete = true, RefusedCount = 1,
        }, typeof(InvalidOperationException)),

        // The caller's stop after the last driver call takes the verdict and keeps the evidence.
        "throw-after-snapshot" => new([1, 1], EverythingRead(2, 2), typeof(FormatException)),
        "cancel-after-snapshot" => new([1, 1], EverythingRead(2, 2), typeof(OperationCanceledException)),
        "empty-executables" => new([], EverythingRead(0, 0)),
        "empty-statistics" => new([0, 0], EverythingRead(2, 0)),
        "per-executable-fit" or "per-executable-above" => new([2, 1], EverythingRead(2, 3)),
        "executables-fit" or "executables-above" or "total-fit" or "total-above" or "text-fit" or "text-above"
            or "flags-fit" or "flags-above" => new([1, 1], EverythingRead(2, 2)),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
    };

    static void AssertCompilerReport(CompilerExpectation expected, GpuPipelineCompilerReadResult actual,
        GpuPipelineCompilerReadRequest request, GpuPipelineConstructionIdentity witness,
        VulkanResultRefusal loss = VulkanResultRefusal.CandidateDeviceLost)
    {
        Assert.Equal(request, actual.Request);
        Assert.Equal(expected.Status, actual.Report.Status);
        Assert.Equal(expected.Counts, actual.Counts);
        Assert.Equal(expected.Failure is null, actual.Complete);
        Assert.Equal(expected.Failure is null, actual.RefusalReason is null);
        Assert.Equal(expected.Status == GpuDiagnosticStatus.Available, actual.Report.Reason is null);
        Assert.Equal(JsonSerializer.Serialize(witness), JsonSerializer.Serialize(actual.Report.Identity));
        Assert.Equal(JsonSerializer.Serialize(ExpectedRows(expected)),
            JsonSerializer.Serialize(actual.Report.Executables.Select(WithoutReasonText)));
        if (expected.Failure is null)
        {
            Assert.Empty(actual.Failures);
            return;
        }

        var failure = Assert.Single(actual.Failures);
        Assert.Equal("vulkan.compiler-read", failure.Stage);
        Assert.Equal(expected.Failure, failure.Error.GetType());
        if (expected.LostCall is null) return;
        var lost = Assert.IsType<VulkanResultException>(failure.Error);
        Assert.Equal(loss, lost.Reason);
        Assert.Equal((expected.LostCall, -4, "VK_ERROR_DEVICE_LOST"), (lost.Call, lost.ResultCode, lost.ResultToken));
    }

    const string ReasonGiven = "given";

    /// <summary>What <c>gpu_pipeline_executable_profile.cpp</c> answers for each executable.</summary>
    static ImmutableArray<GpuPipelineExecutableReport> ExpectedRows(CompilerExpectation expected)
    {
        var counter = new GpuDiagnosticValue(GpuDiagnosticValueType.UInt64, UInt64: 9007199254740993);
        ImmutableArray<GpuPipelineStatistic> statistics =
        [
            new("raw \"counter\"", "driver\nvalue", Statistic(expected.InvalidStatistic ? null : counter)),
            new("second counter", "second value", Statistic(new(GpuDiagnosticValueType.Int64, Int64: -17))),
        ];
        (string Name, string Stage)[] executables = [("vertex executable", "VertexBit"), ("fragment executable", "FragmentBit")];
        return [.. expected.Rows.Select((count, index) => new GpuPipelineExecutableReport(executables[index].Name,
            executables[index].Stage, "main", 0, 0, 0, statistics[..count], Unmeasured("registers"), Unmeasured("bytes"),
            Unmeasured("ratio"), Unmeasured("threads"), Unmeasured("threads")))];

        static GpuDiagnosticMetric Statistic(GpuDiagnosticValue? value) => new(value, "vendor-defined", StatisticsCall,
            value is null ? GpuDiagnosticStatus.Invalid : GpuDiagnosticStatus.Available, value is null ? ReasonGiven : null,
            GpuDiagnosticProvenance.VendorCompiler);

        static GpuDiagnosticMetric Unmeasured(string unit) => new(null, unit, "VK_KHR_pipeline_executable_properties",
            GpuDiagnosticStatus.Unsupported, ReasonGiven, GpuDiagnosticProvenance.Unknown);
    }

    static GpuPipelineExecutableReport WithoutReasonText(GpuPipelineExecutableReport row)
    {
        return row with
        {
            Statistics = [.. row.Statistics.Select(statistic => statistic with { Metric = Shape(statistic.Metric) })],
            PhysicalRegisters = Shape(row.PhysicalRegisters),
            SpillBytes = Shape(row.SpillBytes),
            AchievedOccupancy = Shape(row.AchievedOccupancy),
            ExecutionWidth = Shape(row.ExecutionWidth),
            MaximumThreadsPerGroup = Shape(row.MaximumThreadsPerGroup),
        };

        static GpuDiagnosticMetric Shape(GpuDiagnosticMetric metric)
            => metric.Reason is null ? metric : metric with { Reason = ReasonGiven };
    }
}
