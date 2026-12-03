using System;
using System.Linq;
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
    [InlineData("executables")]
    [InlineData("statistics")]
    [InlineData("late-check")]
    public void BudgetedNativeEvidenceMatchesTheControl(string scenario)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.AdvertisePipelineExecutables);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var witness = pipeline.ConstructionIdentity;
        var limits = new GpuPipelineCompilerReadRequest(scenario == "executables" ? 1 : 2, 1,
            scenario == "statistics" || scenario == "executables" ? 1 : 2, 256, 16384, 4);
        var control = new VulkanPipelineDiagnostics(true, true, true, fixture, "off");
        var expected = control.Read(fixture.CompilerPipeline, control.CaptureFlags, new("", "", "", "", ""), limits, _ => { }, default, witness);
        var callbackFailure = new FormatException();
        var actual = pipeline.ReadCompilerReport(limits, operation =>
        {
            if (scenario == "late-check" && operation == "native-read-after")
                throw callbackFailure;
        }, default);

        Assert.Equal(scenario == "late-check", expected.Complete);
        Assert.False(actual.Complete);
        Assert.Equal(GpuDiagnosticStatus.Invalid, actual.Report.Status);
        Assert.Equal(expected.Counts, actual.Counts);
        Assert.Equal(expected.Report.Executables.Select(row => row.Name), actual.Report.Executables.Select(row => row.Name));
        for (int index = 0; index < expected.Report.Executables.Length; ++index)
            Assert.Equal(expected.Report.Executables[index].Statistics.AsEnumerable(),
                actual.Report.Executables[index].Statistics.AsEnumerable());
        Assert.Equal(witness.PipelineSha256, actual.Report.Identity.PipelineSha256);
        Assert.Equal(witness.DiagnosticConfigurationSha256, actual.Report.Identity.DiagnosticConfigurationSha256);
        if (scenario == "late-check")
            Assert.Same(callbackFailure, Assert.Single(actual.Failures).Error);
        else
        {
            Assert.NotNull(actual.RefusalReason);
            Assert.IsType<InvalidOperationException>(Assert.Single(actual.Failures).Error);
            AssertRawBudgetRefusalLeavesOutputUntouched(device, pipeline, limits);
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
    public void BudgetedReadRejectsDeadOwnerBeforeCapabilityAbsence(string state)
    {
        using var fixture = new CandidateFixture();
        using var candidate = OpenWithExecutableFixture(fixture, CandidateFixture.Command.OmitPipelineExecutableFeature);
        var profile = new VulkanDiagnosticDeviceProfile(new(true, true, false, null, "feature omitted"));
        var settings = VulkanHeadlessDiagnosticSettings.Resolve(new(true, false), _ => null);
        using var control = VulkanGpuDevice.CreateHeadless(settings, profile).Device;
        var expected = Read(control);
        var actual = Read(candidate);
        CompareCompilerEvidence(expected.Result, actual.Result, expected.Witness, actual.Witness);
        Assert.Equal(state == "live", expected.Result.Complete);
        if (state is "disposed" or "faulted-disposed")
            Assert.IsType<ObjectDisposedException>(Assert.Single(actual.Result.Failures).Error);
        if (state == "faulted")
            Assert.Equal(VulkanResultRefusal.CandidateDeviceLost,
                Assert.IsType<VulkanResultException>(Assert.Single(actual.Result.Failures).Error).Reason);

        (GpuPipelineCompilerReadResult Result, GpuPipelineConstructionIdentity Witness) Read(IGpuDevice device)
        {
            var configuration = Assert.IsAssignableFrom<IGpuDeviceDiagnosticConfiguration>(device).DiagnosticConfiguration;
            Assert.True(configuration.Requested.CompilerMetadata);
            Assert.False(configuration.PipelineStatisticsSupported);
            using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
            using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
            var description = PipelineDescription(shaders, layout);
            description.Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, true);
            using var pipeline = device.Factory.CreateGraphicsPipeline(description);
            var witness = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline).ConstructionIdentity;
            bool fault = state is "faulted" or "faulted-disposed";
            if (fault && device == control)
            {
                Assert.True(profile.Loss.Check(Result.ErrorDeviceLost, "vkQueueSubmit2"));
                Assert.NotNull(device.Diagnostics.DeviceLossReason);
            }
            else if (fault)
            {
                using var commands = device.Factory.CreateCommandList();
                commands.Begin();
                commands.End();
                fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
                Assert.Throws<VulkanResultException>(() => device.Submit(commands));
            }
            if (state is "disposed" or "faulted-disposed") device.Dispose();
            if (state == "pipeline-disposed") pipeline.Dispose();
            return (Assert.IsAssignableFrom<IGpuBudgetedPipelineDiagnostics>(pipeline)
                .ReadCompilerReport(VulkanPipelineDiagnostics.MaximumRequest, _ => { }, default), witness);
        }
    }

    static void AssertRawBudgetRefusalLeavesOutputUntouched(CppGpuDevice device, CppGpuPipeline pipeline,
        GpuPipelineCompilerReadRequest limits)
    {
        var bytes = new byte[16384];
        Array.Fill(bytes, (byte)0x71);
        var result = ReadRawReport(device, pipeline, limits, bytes);
        Assert.Equal((uint)GpuDiagnosticStatus.Invalid, result.status);
        Assert.Equal((uint)GpuDiagnosticAvailabilityReason.LimitExceeded, result.reason);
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
