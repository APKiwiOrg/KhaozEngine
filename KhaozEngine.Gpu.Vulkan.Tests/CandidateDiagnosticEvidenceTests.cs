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
    public void CandidateWireBoundaryPreservesTheManagedPrefix(int delta)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.AdvertisePipelineExecutables);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var limits = VulkanPipelineDiagnostics.MaximumRequest;
        var witness = pipeline.ConstructionIdentity;
        var control = new VulkanPipelineDiagnostics(true, true, true, fixture, "fixture");
        int written = SuccessfulRawLength(device, pipeline, limits);
        var expected = control.Read(fixture.CompilerPipeline, control.CaptureFlags, new("", "", "", "", ""),
            limits, _ => { }, default, witness);
        Assert.True(expected.Complete);
        var actual = pipeline.ReadCompilerReport(limits, _ => { }, default, written + delta);
        var whole = EverythingRead(2, 2);
        AssertCompilerReport(new([1, 1], whole), expected, limits, witness);
        AssertCompilerReport(delta >= 0 ? new([1, 1], whole)
            : new([1, 0], whole with { OmittedStatistics = 1, RefusedExecutableIndex = 1 }, typeof(InvalidOperationException)),
            actual, limits, witness);
        if (delta >= 0)
            CompareCompilerEvidence(expected, actual, witness, witness);
        else
        {
            Assert.False(actual.Complete);
            Assert.Equal(GpuDiagnosticStatus.Invalid, actual.Report.Status);
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.LimitExceeded), actual.RefusalReason);
            Assert.IsType<InvalidOperationException>(Assert.Single(actual.Failures).Error);
            Assert.Equal(limits, actual.Request);
            var rows = expected.Report.Executables;
            int last = rows.Length - 1;
            var prefix = rows.SetItem(last, rows[last] with { Statistics = rows[last].Statistics.RemoveAt(rows[last].Statistics.Length - 1) });
            Assert.Equal(JsonSerializer.Serialize(prefix), JsonSerializer.Serialize(actual.Report.Executables));
            Assert.Equal(expected.Counts with
            {
                RetainedStatistics = expected.Counts.RetainedStatistics - 1,
                OmittedStatistics = 1,
                RefusedExecutableIndex = (uint)last,
            }, actual.Counts);
            Assert.Equal(JsonSerializer.Serialize(witness), JsonSerializer.Serialize(actual.Report.Identity));
        }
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
        using var candidate = OpenWithExecutableFixture(fixture, supported ? CandidateFixture.Command.AdvertisePipelineExecutables
            : CandidateFixture.Command.OmitPipelineExecutableFeature);
        var profile = new VulkanDiagnosticDeviceProfile(new(true, true, supported, supported ? fixture : null, "fixture"));
        var settings = VulkanHeadlessDiagnosticSettings.Resolve(new(true, false), _ => null) with { PipelineCache = "off" };
        using var control = VulkanGpuDevice.CreateHeadless(settings, profile).Device;
        var program = LoadCompiledProgram();
        using var candidateShaders = candidate.Factory.CreateShaders(program);
        using var candidateLayout = PipelineLayout(candidate.Factory, GpuResourceKind.TextureReadOnly);
        using var candidatePipeline = Create(candidate, candidateShaders, candidateLayout);
        using var controlShaders = control.Factory.CreateShaders(program);
        using var controlLayout = PipelineLayout(control.Factory, GpuResourceKind.TextureReadOnly);
        using var controlPipeline = Create(control, controlShaders, controlLayout);
        fixture.ControlPipeline = Assert.IsType<VulkanGraphicsPipeline>(controlPipeline).Handle;
        var sentinel = new FormatException();
        var expected = Read(control, controlPipeline);
        var actual = Read(candidate, candidatePipeline);
        CompareCompilerEvidence(expected.Result, actual.Result, expected.Witness, actual.Witness);
        CompilerExpectation report = (state, supported, throwAt) switch
        {
            ("live", false, _) => new([], NothingKnown with { EnumerationRequired = false, CountsComplete = true }),
            ("live", true, null) => new([1, 1], EverythingRead(2, 2)),
            ("live", _, _) => new([], NothingKnown, typeof(FormatException)),
            ("pipeline-disposed", _, _) => new([], NothingKnown, typeof(InvalidOperationException)),
            ("faulted" or "fault-at-start", _, _) => new([], NothingKnown, typeof(VulkanResultException), "vkQueueSubmit2"),
            _ => new([], NothingKnown, typeof(ObjectDisposedException)),
        };
        AssertCompilerReport(report, expected.Result, VulkanPipelineDiagnostics.MaximumRequest, expected.Witness, VulkanResultRefusal.NativeCallFailed);
        AssertCompilerReport(report, actual.Result, VulkanPipelineDiagnostics.MaximumRequest, actual.Witness);
        Assert.Equal(state == "live" && throwAt is null, expected.Result.Complete);
        if (state == "live" && throwAt is not null)
        {
            Assert.Same(sentinel, Assert.Single(expected.Result.Failures).Error);
            Assert.Same(sentinel, Assert.Single(actual.Result.Failures).Error);
        }
        if (state == "live" && supported && throwAt is null)
            Assert.True(expected.Result.Counts.RetainedStatistics > 0);
        if (state == "live" && !supported)
            Assert.Equal(nameof(GpuDiagnosticAvailabilityReason.DeviceUnsupported), actual.Result.Report.Reason);
        if (state is "disposed" or "faulted-disposed" or "dispose-at-start")
            Assert.IsType<ObjectDisposedException>(Assert.Single(actual.Result.Failures).Error);
        if (state is "faulted" or "fault-at-start")
            Assert.Equal(VulkanResultRefusal.CandidateDeviceLost,
                Assert.IsType<VulkanResultException>(Assert.Single(actual.Result.Failures).Error).Reason);

        static IGpuPipeline Create(IGpuDevice device, IGpuShaderSet shaders, IGpuResourceLayout layout)
        {
            var description = PipelineDescription(shaders, layout);
            description.Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, true);
            return device.Factory.CreateGraphicsPipeline(description);
        }

        (GpuPipelineCompilerReadResult Result, GpuPipelineConstructionIdentity Witness) Read(IGpuDevice device, IGpuPipeline pipeline)
        {
            var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
            Assert.True(configuration.Requested.CompilerMetadata);
            Assert.Equal(supported, configuration.PipelineStatisticsSupported);
            Assert.Equal(supported, configuration.CompilerMetadataEnabled);
            Assert.Equal(supported, configuration.PipelineCaptureFlags != 0);
            var witness = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
            if (state is "faulted" or "faulted-disposed") Fault();
            if (state is "disposed" or "faulted-disposed") device.Dispose();
            if (state == "pipeline-disposed") pipeline.Dispose();
            if (!supported && device == control)
            {
                var simple = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline).ReadCompilerReport();
                Assert.Equal(state == "live" ? GpuDiagnosticStatus.Unsupported : GpuDiagnosticStatus.Invalid, simple.Status);
                Assert.Same(witness, simple.Identity);
            }
            return (Assert.IsAssignableFrom<IGpuBudgetedPipelineDiagnostics>(pipeline)
                .ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, Check, default), witness);

            void Check(string stage)
            {
                if (stage == throwAt) throw sentinel;
                if (stage == "read-start" && state == "dispose-at-start")
                    System.Threading.Tasks.Task.Run(device.Dispose).GetAwaiter().GetResult();
                if (stage == "read-start" && state == "fault-at-start") Fault();
            }

            void Fault()
            {
                if (device == control)
                {
                    Assert.True(profile.Loss.Check(Result.ErrorDeviceLost, "vkQueueSubmit2"));
                    Assert.True(device.Diagnostics.IsDeviceLost);
                    return;
                }
                using var commands = device.Factory.CreateCommandList();
                commands.Begin();
                commands.End();
                fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
                device.Submit(commands);
                Assert.True(device.Diagnostics.IsDeviceLost);
            }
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
