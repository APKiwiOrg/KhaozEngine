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
    [InlineData("bytes-below")]
    [InlineData("bytes-fit")]
    [InlineData("bytes-above")]
    [InlineData("pre-cancelled")]
    [InlineData("cancel-at-count")]
    [InlineData("throw-at-count")]
    public void CompilerEvidenceDifferential(string scenario, int lossStep = 0)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, scenario switch
        {
            "malformed" => CandidateFixture.Command.MalformedExecutableStatistic,
            _ => CandidateFixture.Command.AdvertisePipelineExecutables,
        });
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var witness = pipeline.ConstructionIdentity;
        var limits = new GpuPipelineCompilerReadRequest(3, 2, 3, 256, 16384, 4);
        var control = new VulkanPipelineDiagnostics(true, true, true, fixture, "fixture");
        var callbackError = new FormatException();
        int delta = scenario.EndsWith("-below", StringComparison.Ordinal) ? -1
            : scenario.EndsWith("-above", StringComparison.Ordinal) ? 1 : 0;
        if (scenario.StartsWith("executables-", StringComparison.Ordinal))
            limits = limits with { MaximumExecutables = 2 + delta, MaximumTotalStatistics = 2 };
        if (scenario.StartsWith("per-executable-", StringComparison.Ordinal))
            limits = limits with { MaximumStatisticsPerExecutable = 1 + delta, MaximumTotalStatistics = delta == -1 ? 0 : 2 };
        if (scenario.StartsWith("total-", StringComparison.Ordinal))
            limits = limits with { MaximumTotalStatistics = 2 + delta };
        if (scenario.StartsWith("text-", StringComparison.Ordinal))
            limits = limits with { MaximumTextUtf8Bytes = "fragment executable"u8.Length + delta };
        if (scenario.StartsWith("flags-", StringComparison.Ordinal))
            limits = limits with { MaximumCompilerFlagsUtf8Bytes = System.Text.Encoding.UTF8.GetByteCount(witness.CompilerFlags) + delta };
        fixture.LoseCompilerQuery((uint)lossStep);
        if (scenario == "positive-infinity") fixture.FloatStatistic(double.PositiveInfinity);
        if (scenario == "negative-infinity") fixture.FloatStatistic(double.NegativeInfinity);
        if (scenario == "nan") fixture.FloatStatistic(double.NaN);

        int wireCapacity = (int)KhaozEngine.Native.Interop.KhaozNative.KHAOZ_GPU_DIAGNOSTIC_MAX_BYTES;
        int? refusedStatistic = null;
        if (scenario.StartsWith("bytes-", StringComparison.Ordinal))
        {
            int written = SuccessfulRawLength(device, pipeline, limits);
            wireCapacity = written + delta;
            if (wireCapacity < written)
            {
                var complete = control.Read(fixture.CompilerPipeline, control.CaptureFlags, new("", "", "", "", ""),
                    limits, _ => { }, default, witness);
                Assert.True(complete.Complete);
                refusedStatistic = complete.Counts.RetainedStatistics;
            }
        }
        var expected = Read(controlRead: true);
        var actual = Read(controlRead: false);
        CompareCompilerEvidence(expected, actual, witness, witness);
        if (scenario == "throw-at-count")
            Assert.Same(callbackError, Assert.Single(actual.Failures).Error);
        if (lossStep != 0)
        {
            var controlLoss = Assert.IsType<VulkanResultException>(Assert.Single(expected.Failures).Error);
            var candidateLoss = Assert.IsType<VulkanResultException>(Assert.Single(actual.Failures).Error);
            Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, candidateLoss.Reason);
            Assert.Equal(controlLoss.Call, candidateLoss.Call);
            Assert.Equal(controlLoss.ResultToken, candidateLoss.ResultToken);
            Assert.Equal((int)Result.ErrorDeviceLost, candidateLoss.ResultCode);
        }
        AssertValidated(device);

        GpuPipelineCompilerReadResult Read(bool controlRead)
        {
            using var cancel = new CancellationTokenSource();
            if (scenario == "pre-cancelled") cancel.Cancel();
            int converted = 0;
            var result = controlRead
                ? control.Read(fixture.CompilerPipeline, control.CaptureFlags, new("", "", "", "", ""), limits, Check, cancel.Token, witness)
                : pipeline.ReadCompilerReport(limits, Check, cancel.Token, wireCapacity);
            if (cancel.IsCancellationRequested)
                Assert.Equal(cancel.Token, Assert.IsType<OperationCanceledException>(Assert.Single(result.Failures).Error).CancellationToken);
            return result;

            void Check(string stage)
            {
                if (stage == "statistic-conversion-before" && ++converted == refusedStatistic)
                    throw new InvalidOperationException("The last statistic exceeds the transport budget.");
                if (stage != "vkGetPipelineExecutablePropertiesKHR/count-before") return;
                if (scenario == "throw-at-count") throw callbackError;
                if (scenario == "cancel-at-count") cancel.Cancel();
            }
        }
    }

    static void CompareCompilerEvidence(GpuPipelineCompilerReadResult expected, GpuPipelineCompilerReadResult actual,
        GpuPipelineConstructionIdentity expectedWitness, GpuPipelineConstructionIdentity actualWitness)
    {
        Assert.Equal(expected.Request, actual.Request);
        Assert.Equal(expected.Report.Status, actual.Report.Status);
        Assert.Equal(expected.Complete, actual.Complete);
        Assert.Equal(expected.Counts, actual.Counts);
        Assert.Equal(expected.RefusalReason is null, actual.RefusalReason is null);
        Assert.Equal(expected.Report.Reason is null, actual.Report.Reason is null);
        Assert.Equal(JsonSerializer.Serialize(expected.Report.Executables), JsonSerializer.Serialize(actual.Report.Executables));
        Assert.Equal(JsonSerializer.Serialize(expectedWitness), JsonSerializer.Serialize(expected.Report.Identity));
        Assert.Equal(JsonSerializer.Serialize(actualWitness), JsonSerializer.Serialize(actual.Report.Identity));
        var comparable = actualWitness with
        {
            DiagnosticConfigurationSha256 = expectedWitness.DiagnosticConfigurationSha256,
            CompilerFlags = expectedWitness.CompilerFlags,
        };
        Assert.Equal(JsonSerializer.Serialize(expectedWitness), JsonSerializer.Serialize(comparable));
        Assert.Equal(expected.Failures.Select(f => (f.Stage, f.Error.GetType())), actual.Failures.Select(f => (f.Stage, f.Error.GetType())));
        for (int i = 0; i < expected.Failures.Length; ++i)
            if (expected.Failures[i].Error is VulkanResultException driver)
                Assert.Equal(driver.ResultCode, Assert.IsType<VulkanResultException>(actual.Failures[i].Error).ResultCode);
    }
}
