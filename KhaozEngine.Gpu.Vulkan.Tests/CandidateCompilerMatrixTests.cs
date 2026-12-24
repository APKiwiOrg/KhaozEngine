using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Tests.Native;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("executables-below")]
    [InlineData("executables-fit")]
    [InlineData("executables-above")]
    [InlineData("per-executable-below")]
    [InlineData("per-executable-fit")]
    [InlineData("per-executable-above")]
    [InlineData("total-below")]
    [InlineData("total-fit")]
    [InlineData("total-above")]
    [InlineData("text-below")]
    [InlineData("text-fit")]
    [InlineData("text-above")]
    [InlineData("flags-below")]
    [InlineData("flags-fit")]
    [InlineData("flags-above")]
    [InlineData("loss-properties-count", 1)]
    [InlineData("loss-properties-fill", 2)]
    [InlineData("loss-first-count", 3)]
    [InlineData("loss-first-fill", 4)]
    [InlineData("loss-second-count", 5)]
    [InlineData("loss-second-fill", 6)]
    [InlineData("malformed")]
    [InlineData("positive-infinity")]
    [InlineData("negative-infinity")]
    [InlineData("nan")]
    [InlineData("empty-executables")]
    [InlineData("empty-statistics")]
    [InlineData("retry-loss")]
    [InlineData("excess-fill")]
    [InlineData("excess-fill-and-limit")]
    [InlineData("excess-statistic-fill")]
    [InlineData("retry-statistic-loss")]
    [InlineData("limit-before-terminal-check")]
    [InlineData("throw-after-snapshot")]
    [InlineData("cancel-after-snapshot")]
    [InlineData("pre-cancelled")]
    [InlineData("cancel-at-count")]
    [InlineData("throw-at-count")]
    public void CompilerReportKeepsWhatTheDriverAnswered(string scenario, int lossStep = 0)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, scenario switch
        {
            "empty-statistics" => CandidateFixture.Command.ZeroExecutableStatistics,
            "malformed" => CandidateFixture.Command.MalformedExecutableStatistic,
            _ => CandidateFixture.Command.AdvertisePipelineExecutables,
        });
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var witness = pipeline.ConstructionIdentity;
        var limits = new GpuPipelineCompilerReadRequest(3, 2, 3, 256, 16384, 4);
        var callbackError = new FormatException();
        int delta = scenario.EndsWith("-below", StringComparison.Ordinal) ? -1
            : scenario.EndsWith("-above", StringComparison.Ordinal) ? 1 : 0;
        if (scenario.StartsWith("executables-", StringComparison.Ordinal))
            limits = limits with { MaximumExecutables = 2 + delta, MaximumTotalStatistics = 2 };
        if (scenario.StartsWith("per-executable-", StringComparison.Ordinal))
            limits = limits with { MaximumStatisticsPerExecutable = 2 + delta, MaximumTotalStatistics = 3 };
        if (scenario == "excess-fill-and-limit")
            limits = limits with { MaximumExecutables = 2 };
        if (scenario.StartsWith("total-", StringComparison.Ordinal))
            limits = limits with { MaximumTotalStatistics = 2 + delta };
        if (scenario == "limit-before-terminal-check") limits = limits with { MaximumTotalStatistics = 1 };
        if (scenario.StartsWith("text-", StringComparison.Ordinal))
            limits = limits with { MaximumTextUtf8Bytes = "fragment executable"u8.Length + delta };
        if (scenario.StartsWith("flags-", StringComparison.Ordinal))
            limits = limits with { MaximumCompilerFlagsUtf8Bytes = System.Text.Encoding.UTF8.GetByteCount(witness.CompilerFlags) + delta };
        fixture.LoseCompilerQuery((uint)lossStep);
        if (scenario == "positive-infinity") fixture.FloatStatistic(double.PositiveInfinity);
        if (scenario == "negative-infinity") fixture.FloatStatistic(double.NegativeInfinity);
        if (scenario == "nan") fixture.FloatStatistic(double.NaN);

        var actual = Read();
        AssertCompilerReport(ExpectedCompilerReport(scenario), actual, limits, witness);
        if (scenario is "throw-at-count" or "throw-after-snapshot")
            Assert.Same(callbackError, Assert.Single(actual.Failures).Error);
        if (scenario == "per-executable-below")
        {
            Assert.Equal((uint)limits.MaximumStatisticsPerExecutable + 1, actual.Counts.RefusedCount);
            Assert.True(limits.MaximumTotalStatistics >= actual.Counts.RefusedCount);
            AssertRawBudgetRefusalLeavesOutputUntouched(device, pipeline, limits);
        }
        if (scenario is "total-below" or "executables-below" or "limit-before-terminal-check")
            AssertRawBudgetRefusalLeavesOutputUntouched(device, pipeline, limits);
        if (scenario is "text-below" or "executables-below" or "total-below" or "per-executable-below" or "limit-before-terminal-check")
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.LimitExceeded), actual.RefusalReason);
        if (scenario is "text-below" or "flags-below")
            AssertRawBudgetRefusalLeavesOutputUntouched(device, pipeline, limits);
        if (scenario is "excess-fill" or "excess-fill-and-limit" or "excess-statistic-fill" or "malformed" or "nan" or "positive-infinity" or "negative-infinity")
        {
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.QueryFailed), actual.RefusalReason);
            AssertRawRefusal(device, pipeline, limits, GpuDiagnosticAvailabilityReason.QueryFailed);
        }
        AssertValidated(device);

        GpuPipelineCompilerReadResult Read()
        {
            using var cancel = new CancellationTokenSource();
            if (scenario == "pre-cancelled") cancel.Cancel();
            fixture.SetEnumeration(scenario switch
            {
                "empty-executables" => CandidateFixture.EnumerationCase.EmptyProperties,
                "retry-loss" => CandidateFixture.EnumerationCase.RetryLoss,
                "retry-statistic-loss" => CandidateFixture.EnumerationCase.RetryStatisticLoss,
                "excess-statistic-fill" => CandidateFixture.EnumerationCase.ExcessStatisticFill,
                "excess-fill" or "excess-fill-and-limit" => CandidateFixture.EnumerationCase.ExcessFill,
                _ when scenario.StartsWith("per-executable-", StringComparison.Ordinal) => CandidateFixture.EnumerationCase.TwoStatistics,
                _ => CandidateFixture.EnumerationCase.Ordinary,
            });
            var result = pipeline.ReadCompilerReport(limits, Check, cancel.Token);
            if (cancel.IsCancellationRequested)
                Assert.Equal(cancel.Token, Assert.IsType<OperationCanceledException>(Assert.Single(result.Failures).Error).CancellationToken);
            return result;

            void Check(string stage)
            {
                if (stage == "native-read-after")
                {
                    if (scenario is "throw-after-snapshot" or "limit-before-terminal-check") throw callbackError;
                    if (scenario == "cancel-after-snapshot") cancel.Cancel();
                }
                if (stage != "vkGetPipelineExecutablePropertiesKHR/count-before") return;
                if (scenario == "throw-at-count") throw callbackError;
                if (scenario == "cancel-at-count") cancel.Cancel();
            }
        }
    }
}
