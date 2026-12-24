using System;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData("capture-off")]
    [InlineData("attempts-1")]
    [InlineData("attempts-2")]
    [InlineData("attempts-3")]
    [InlineData("cancelled")]
    [InlineData("cancel-in-check")]
    [InlineData("throwing-check")]
    [InlineData("compiler-flags")]
    public void BudgetedDiagnosticAdmissionRefusesBeforeTheDriver(string scenario)
    {
        bool invalidAttempts = scenario.StartsWith("attempts-", StringComparison.Ordinal);
        var capture = new GpuPipelineDiagnosticRequest(scenario == "compiler-flags", false);
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(provider.ResolveHeadlessSettings(capture)).Device);
        var request = VulkanPipelineDiagnostics.MaximumRequest;
        if (invalidAttempts)
            request = request with { MaximumEnumerationAttempts = scenario[^1] - '0' };
        if (scenario == "compiler-flags")
            request = request with { MaximumCompilerFlagsUtf8Bytes = 1 };

        var callbackError = new FormatException();
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        using var cancellation = new CancellationTokenSource();
        if (scenario == "cancelled") cancellation.Cancel();
        var actual = pipeline.ReadCompilerReport(request, _ =>
        {
            if (invalidAttempts || scenario == "throwing-check") throw callbackError;
            if (scenario == "cancel-in-check") cancellation.Cancel();
        }, cancellation.Token);

        AssertCompilerReport(new([], NothingKnown, scenario switch
        {
            "cancelled" or "cancel-in-check" => typeof(OperationCanceledException),
            "throwing-check" => typeof(FormatException),
            _ => typeof(InvalidOperationException),
        }), actual, request, pipeline.ConstructionIdentity);
        var failure = Assert.Single(actual.Failures).Error;
        if (failure is OperationCanceledException cancelled) Assert.Equal(cancellation.Token, cancelled.CancellationToken);
        if (scenario == "throwing-check") Assert.Same(callbackError, failure);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public void EnumeratedExecutablesSurviveAnEmptyStatisticSet()
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.ZeroExecutableStatistics);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var request = VulkanPipelineDiagnostics.MaximumRequest with { MaximumTotalStatistics = 0 };
        var bounded = pipeline.ReadCompilerReport(request, _ => { }, default);

        Assert.True(bounded.Complete);
        Assert.True(bounded.Counts.EnumerationRequired);
        Assert.True(bounded.Counts.CountsComplete);
        Assert.Equal(2u, bounded.Counts.ExecutableCount);
        Assert.Equal(0ul, bounded.Counts.TotalStatistics);
        Assert.Equal(2, bounded.Counts.RetainedExecutables);
        Assert.Equal(0, bounded.Counts.RetainedStatistics);
        Assert.Equal(0u, bounded.Counts.OmittedExecutables);
        Assert.Equal(0ul, bounded.Counts.OmittedStatistics);
        Assert.Empty(bounded.Failures);
        Assert.Equal(GpuDiagnosticStatus.Unsupported, bounded.Report.Status);
        Assert.NotNull(bounded.Report.Reason);
        Assert.NotEqual(nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported), bounded.Report.Reason);
        Assert.Equal(pipeline.ConstructionIdentity.PipelineSha256, bounded.Report.Identity.PipelineSha256);
        Assert.Collection(bounded.Report.Executables, row => Assert.Empty(row.Statistics), row => Assert.Empty(row.Statistics));
        var simple = pipeline.ReadCompilerReport();
        Assert.Equal(bounded.Report.Status, simple.Status);
        Assert.Equal(bounded.Report.Executables.Length, simple.Executables.Length);
        AssertValidated(device);
    }

    [NativeFact]
    [Trait("VulkanFixture", "Required")]
    public unsafe void MalformedStatisticTagRefusesWithoutPublishingOutput()
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.MalformedExecutableStatistic);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var bytes = new byte[16384];
        Array.Fill(bytes, (byte)0x71);
        var result = new khaoz_gpu_diagnostic_read_result
        {
            size = (uint)sizeof(khaoz_gpu_diagnostic_read_result),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (byte* destination = bytes)
        {
            var request = new khaoz_gpu_diagnostic_read_desc
            {
                size = (uint)sizeof(khaoz_gpu_diagnostic_read_desc),
                version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)khaoz_gpu_diagnostic_read_kind.KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA,
                bytes = destination,
                byte_capacity = (uint)bytes.Length,
                max_executables = 2,
                max_statistics_per_executable = 1,
                max_total_statistics = 2,
                max_text_utf8_bytes = 256,
                max_compiler_flags_utf8_bytes = 16384,
                max_enumeration_attempts = 4,
            };
            Assert.Equal(0, KhaozNative.khaoz_gpu_pipeline_read_diagnostics(device.Handle, pipeline.Handle, &request, &result, null));
        }
        Assert.Equal((uint)GpuDiagnosticStatus.Invalid, result.status);
        Assert.Equal((uint)GpuDiagnosticAvailabilityReason.QueryFailed, result.reason);
        Assert.Equal(0u, result.written_bytes);
        Assert.Equal(-1, bytes.AsSpan().IndexOfAnyExcept((byte)0x71));
        AssertValidated(device);
    }

    static CppGpuDevice OpenWithExecutableFixture(CandidateFixture fixture, CandidateFixture.Command command)
    {
        fixture.Invoke(command);
        IGpuHeadlessDiagnosticProvider provider = new CppVulkanProvider();
        return Assert.IsType<CppGpuDevice>(provider.CreateHeadless(provider.ResolveHeadlessSettings(new(true, false))).Device);
    }
}
