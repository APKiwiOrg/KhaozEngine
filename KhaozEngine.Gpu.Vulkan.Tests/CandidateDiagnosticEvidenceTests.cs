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
        var control = new VulkanPipelineDiagnostics(true, true, true, new ExecutableEvidenceApi(), "off");
        var expected = control.Read(73, control.CaptureFlags, new("", "", "", "", ""), limits, _ => { }, default, witness);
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
    [InlineData(true)]
    [InlineData(false)]
    public void BudgetedReadRejectsDeadOwnerBeforeCapabilityAbsence(bool disposed)
    {
        using var fixture = new CandidateFixture();
        using var device = OpenWithExecutableFixture(fixture, CandidateFixture.Command.OmitPipelineExecutableFeature);
        using var shaders = device.Factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(device.Factory, GpuResourceKind.TextureReadOnly);
        using var pipeline = Assert.IsType<CppGpuPipeline>(device.Factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
        var witness = pipeline.ConstructionIdentity;
        var request = VulkanPipelineDiagnostics.MaximumRequest;
        var control = new VulkanPipelineDiagnostics(true, !disposed, !disposed, new ExecutableEvidenceApi(lost: true), "off");
        var expected = control.Read(disposed ? 0ul : 73ul, control.CaptureFlags, new("", "", "", "", ""),
            request, _ => { }, default, witness);

        if (disposed)
        {
            device.Dispose();
        }
        else
        {
            using var commands = device.Factory.CreateCommandList();
            commands.Begin();
            commands.End();
            fixture.Invoke(CandidateFixture.Command.LoseNextSubmit);
            Assert.Throws<VulkanResultException>(() => device.Submit(commands));
        }

        var actual = pipeline.ReadCompilerReport(request, _ => { }, default);
        Assert.False(expected.Complete);
        Assert.False(actual.Complete);
        Assert.Equal(expected.Report.Status, actual.Report.Status);
        Assert.Equal(expected.Counts, actual.Counts);
        Assert.Empty(actual.Report.Executables);
        Assert.Same(witness, actual.Report.Identity);
        var failure = Assert.Single(actual.Failures);
        if (disposed)
            Assert.IsType<ObjectDisposedException>(failure.Error);
        else
            Assert.Equal(VulkanResultRefusal.CandidateDeviceLost, Assert.IsType<VulkanResultException>(failure.Error).Reason);
    }

    static unsafe void AssertRawBudgetRefusalLeavesOutputUntouched(CppGpuDevice device, CppGpuPipeline pipeline,
        GpuPipelineCompilerReadRequest limits)
    {
        var bytes = new byte[16384];
        Array.Fill(bytes, (byte)0x71);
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
                max_text_utf8_bytes = 256,
                max_compiler_flags_utf8_bytes = 16384,
                max_enumeration_attempts = 4,
            };
            Assert.Equal(0, KhaozNative.khaoz_gpu_pipeline_read_diagnostics(device.Handle, pipeline.Handle, &request, &result, null));
        }
        Assert.Equal((uint)GpuDiagnosticStatus.Invalid, result.status);
        Assert.Equal((uint)GpuDiagnosticAvailabilityReason.LimitExceeded, result.reason);
        Assert.Equal(0u, result.written_bytes);
        Assert.Equal(-1, bytes.AsSpan().IndexOfAnyExcept((byte)0x71));
    }

    sealed class ExecutableEvidenceApi(bool lost = false) : IVulkanPipelineExecutableApi
    {
        public unsafe Result Properties(ulong pipeline, ref uint count, Span<PipelineExecutablePropertiesKHR> values)
        {
            if (lost) return Result.ErrorDeviceLost;
            count = 2;
            if (values.IsEmpty) return Result.Success;
            values[0].Stages = ShaderStageFlags.VertexBit;
            values[1].Stages = ShaderStageFlags.FragmentBit;
            fixed (byte* vertex = values[0].Name, fragment = values[1].Name)
            {
                "vertex executable"u8.CopyTo(new Span<byte>(vertex, 256));
                "fragment executable"u8.CopyTo(new Span<byte>(fragment, 256));
            }
            return Result.Success;
        }

        public unsafe Result Statistics(ulong pipeline, uint executable, ref uint count, Span<PipelineExecutableStatisticKHR> values)
        {
            count = 1;
            if (values.IsEmpty) return Result.Success;
            values[0].Format = PipelineExecutableStatisticFormatKHR.Uint64Khr;
            values[0].Value.U64 = 9007199254740993ul;
            fixed (byte* name = values[0].Name, description = values[0].Description)
            {
                "raw \"counter\""u8.CopyTo(new Span<byte>(name, 256));
                "driver\nvalue"u8.CopyTo(new Span<byte>(description, 256));
            }
            return Result.Success;
        }
    }
}
