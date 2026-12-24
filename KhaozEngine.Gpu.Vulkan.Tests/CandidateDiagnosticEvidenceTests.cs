using System;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Silk.NET.Vulkan;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void CandidateWireBoundaryPreservesTheReportPrefix(int delta)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.AdvertisePipelineExecutables);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var limits = VulkanPipelineDiagnostics.MaximumRequest;
        var witness = pipeline.ConstructionIdentity;
        int written = SuccessfulRawLength(device, pipeline, limits);
        var actual = pipeline.ReadCompilerReport(limits, _ => { }, default, written + delta);
        var whole = EverythingRead(2, 2);
        AssertCompilerReport(delta >= 0 ? new([1, 1], whole)
            : new([1, 0], whole with { OmittedStatistics = 1, RefusedExecutableIndex = 1 }, typeof(InvalidOperationException)),
            actual, limits, witness);
        if (delta < 0) Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.LimitExceeded), actual.RefusalReason);
        AssertValidated(device);
    }

    [NativeTheory]
    [Trait("VulkanFixture", "Required")]
    [InlineData("live")]
    [InlineData("disposed")]
    [InlineData("faulted")]
    [InlineData("faulted-disposed")]
    [InlineData("pipeline-disposed")]
    [InlineData("live", true)]
    [InlineData("live", true, "vkGetPipelineExecutablePropertiesKHR/count-before")]
    [InlineData("disposed", true, "read-start")]
    [InlineData("disposed", true, "vkGetPipelineExecutablePropertiesKHR/count-before")]
    [InlineData("faulted", true, "read-start")]
    [InlineData("faulted", true, "vkGetPipelineExecutablePropertiesKHR/count-before")]
    [InlineData("dispose-at-start", true, "vkGetPipelineExecutablePropertiesKHR/count-before")]
    [InlineData("fault-at-start", true, "vkGetPipelineExecutablePropertiesKHR/count-before")]
    public void CompilerOwnerPrecedesCallerChecks(string state, bool supported = false, string? throwAt = null)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, supported ? CandidateFixture.Command.AdvertisePipelineExecutables
            : CandidateFixture.Command.OmitPipelineExecutableFeature);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        var description = PipelineDescription(shaders, layout);
        description.Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, true);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(description));
        var configuration = device.DiagnosticConfiguration;
        Assert.True(configuration.Requested.CompilerMetadata);
        Assert.Equal(supported, configuration.PipelineStatisticsSupported);
        Assert.Equal(supported, configuration.CompilerMetadataEnabled);
        Assert.Equal(supported, configuration.PipelineCaptureFlags != 0);
        var witness = pipeline.ConstructionIdentity;
        var sentinel = new FormatException();
        if (state is "faulted" or "faulted-disposed") Fault();
        if (state is "disposed" or "faulted-disposed") device.Dispose();
        if (state == "pipeline-disposed") pipeline.Dispose();
        var actual = pipeline.ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, Check, default);
        CompilerExpectation report = (state, supported, throwAt) switch
        {
            ("live", false, _) => new([], NothingKnown with { EnumerationRequired = false, CountsComplete = true }),
            ("live", true, null) => new([1, 1], EverythingRead(2, 2)),
            ("live", _, _) => new([], NothingKnown, typeof(FormatException)),
            ("pipeline-disposed", _, _) => new([], NothingKnown, typeof(InvalidOperationException)),
            ("faulted" or "fault-at-start", _, _) => new([], NothingKnown, typeof(VulkanResultException), "vkQueueSubmit2"),
            _ => new([], NothingKnown, typeof(ObjectDisposedException)),
        };
        AssertCompilerReport(report, actual, VulkanPipelineDiagnostics.MaximumRequest, witness);
        if (state == "live" && throwAt is not null)
            Assert.Same(sentinel, Assert.Single(actual.Failures).Error);
        if (state == "live" && !supported)
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported), actual.Report.Reason);

        void Check(string stage)
        {
            if (stage == throwAt) throw sentinel;
            if (stage == "read-start" && state == "dispose-at-start")
                System.Threading.Tasks.Task.Run(device.Dispose).GetAwaiter().GetResult();
            if (stage == "read-start" && state == "fault-at-start") Fault();
        }

        void Fault()
        {
            using var commands = device.Factory.CreateCommandList();
            commands.Begin();
            commands.End();
            fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
            device.Submit(commands);
            Assert.True(device.Diagnostics.IsDeviceLost);
        }
    }

    static void AssertRawBudgetRefusalLeavesOutputUntouched(CppGpuDevice device, CppGpuPipeline pipeline,
        GpuPipelineCompilerReadRequest limits)
        => AssertRawRefusal(device, pipeline, limits, GpuDiagnosticAvailabilityReason.LimitExceeded);

    static void AssertRawRefusal(CppGpuDevice device, CppGpuPipeline pipeline, GpuPipelineCompilerReadRequest limits,
        GpuDiagnosticAvailabilityReason reason)
    {
        var bytes = new byte[16384];
        Array.Fill(bytes, (byte)0x71);
        var result = ReadRawReport(device, pipeline, limits, bytes);
        Assert.Equal((uint)GpuDiagnosticStatus.Invalid, result.status);
        Assert.Equal((uint)reason, result.reason);
        Assert.Equal(0u, result.written_bytes);
        Assert.Equal(-1, bytes.AsSpan().IndexOfAnyExcept((byte)0x71));
    }

    static int SuccessfulRawLength(CppGpuDevice device, CppGpuPipeline pipeline, GpuPipelineCompilerReadRequest limits)
    {
        var result = ReadRawReport(device, pipeline, limits, new byte[16384]);
        Assert.Equal((uint)GpuDiagnosticStatus.Available, result.status);
        return checked((int)result.written_bytes);
    }

    static unsafe khaoz_gpu_diagnostic_read_result ReadRawReport(CppGpuDevice device, CppGpuPipeline pipeline,
        GpuPipelineCompilerReadRequest limits, byte[] bytes)
    {
        var result = new khaoz_gpu_diagnostic_read_result
        {
            size = (uint)sizeof(khaoz_gpu_diagnostic_read_result),
            version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
        };
        fixed (byte* output = bytes)
        {
            var request = new khaoz_gpu_diagnostic_read_desc
            {
                size = (uint)sizeof(khaoz_gpu_diagnostic_read_desc),
                version = KhaozNative.KHAOZ_GPU_DESCRIPTOR_VERSION,
                kind = (uint)khaoz_gpu_diagnostic_read_kind.KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA,
                bytes = output,
                byte_capacity = (uint)bytes.Length,
                max_executables = (uint)limits.MaximumExecutables,
                max_statistics_per_executable = (uint)limits.MaximumStatisticsPerExecutable,
                max_total_statistics = (uint)limits.MaximumTotalStatistics,
                max_text_utf8_bytes = (uint)limits.MaximumTextUtf8Bytes,
                max_compiler_flags_utf8_bytes = (uint)limits.MaximumCompilerFlagsUtf8Bytes,
                max_enumeration_attempts = (uint)limits.MaximumEnumerationAttempts,
            };
            Assert.Equal(0, KhaozNative.khaoz_gpu_pipeline_read_diagnostics(device.Handle, pipeline.Handle, &request, &result, null));
        }
        return result;
    }
}
