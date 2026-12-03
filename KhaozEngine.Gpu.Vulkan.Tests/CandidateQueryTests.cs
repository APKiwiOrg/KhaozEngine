using System;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    [NativeTheory]
    [InlineData(nameof(IGpuResourceFactory.CreateTimestampPool))]
    [InlineData(nameof(IGpuCommandList.BeginTimestamps))]
    [InlineData(nameof(IGpuCommandList.WriteTimestamp))]
    [InlineData(nameof(IGpuCommandList.EndTimestamps))]
    [InlineData(nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd))]
    public void TimestampRefusalIdentifiesTheOperationAndBackend(string operation)
    {
        using var device = Open();
        Assert.False(device.Capabilities.SupportsTimestamps);
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        Action query = operation switch
        {
            nameof(IGpuResourceFactory.CreateTimestampPool) => () => device.Factory.CreateTimestampPool(1),
            nameof(IGpuCommandList.BeginTimestamps) => () => commands.BeginTimestamps(null!, 1),
            nameof(IGpuCommandList.WriteTimestamp) => () => commands.WriteTimestamp(null!, 0),
            nameof(IGpuCommandList.EndTimestamps) => () => commands.EndTimestamps(null!),
            nameof(IGpuCommandListTimestampEnd.FinishTimestampsOnEnd) => () =>
                Assert.IsAssignableFrom<IGpuCommandListTimestampEnd>(commands).FinishTimestampsOnEnd(null!, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown timestamp operation."),
        };
        var refusal = Assert.Throws<GpuTimestampUnsupportedException>(query);
        Assert.Equal(GpuTimestampRefusal.TimestampUnsupported, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
        Assert.Equal(operation, refusal.Command);
        commands.End();
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PipelineDiagnosticRefusalIdentifiesTheRead(bool compute)
    {
        using var device = Open();
        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute);
        var read = Assert.IsAssignableFrom<IGpuPipelineDiagnostics>(pipeline);
        var refusal = Assert.Throws<VulkanFeatureException>(() => read.ReadCompilerReport());
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, refusal.Reason);
        Assert.Equal(nameof(IGpuPipelineDiagnostics.ReadCompilerReport), refusal.FeatureName);
        Assert.Equal(device.Capabilities.DeviceName, refusal.DeviceName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, refusal.DiagnosticReason);
        Assert.Equal(pipeline.Handle, refusal.PipelineHandle);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PipelineConstructionWitnessSurvivesDisposalWithoutCapture(bool compute)
    {
        using var device = Open();
        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute);
        var construction = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline);
        var witness = construction.ConstructionIdentity;
        pipeline.Dispose();

        Assert.Same(witness, construction.ConstructionIdentity);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.PipelineSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.ShaderArtifactSha256.Status);
        Assert.Equal(GpuDiagnosticStatus.Available, witness.LayoutSha256.Status);
        if (compute)
        {
            var stage = Assert.Single(witness.Stages);
            Assert.Equal(("compute", "main"), (stage.Stage, stage.EntryPoint));
            Assert.Equal((1u, 1u, 1u), (witness.LocalSizeX, witness.LocalSizeY, witness.LocalSizeZ));
        }
    }

    [NativeTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PipelineWitnessReportsUnavailableEffectiveConfiguration(bool compute, bool validationArmed)
    {
        var provider = new CppVulkanProvider();
        var settings = Assert.IsType<CppVulkanDiagnosticSettings>(provider.ResolveHeadlessSettings(new(false, false)));
        var validation = validationArmed ? VulkanValidationMode.On : VulkanValidationMode.Off;
        var startup = settings.Startup with { Validation = validation };
        using var device = Assert.IsType<CppGpuDevice>(provider.CreateHeadless(settings with { Startup = startup }).Device);
        Assert.Equal(validationArmed, device.ValidationState.Armed);
        Assert.False(device.SupportsPipelineDiagnostics);

        using var pipeline = CreateDiagnosticPipeline(device.Factory, compute);
        var construction = Assert.IsAssignableFrom<IGpuPipelineConstructionDiagnostics>(pipeline);
        var configuration = construction.ConstructionIdentity.DiagnosticConfigurationSha256;

        Assert.Equal(GpuDiagnosticStatus.Unsupported, configuration.Status);
        Assert.Null(configuration.Sha256);
        Assert.False(string.IsNullOrWhiteSpace(configuration.Reason));
    }

    static CppGpuResource CreateDiagnosticPipeline(IGpuResourceFactory factory, bool compute)
    {
        if (compute)
        {
            using var shader = factory.CreateComputeShader(EmptyComputeProgram("diagnostic-compute"));
            return Assert.IsType<CppGpuComputePipeline>(factory.CreateComputePipeline(new(shader)));
        }

        using var shaders = factory.CreateShaders(LoadCompiledProgram());
        using var layout = PipelineLayout(factory, GpuResourceKind.TextureReadOnly);
        return Assert.IsType<CppGpuPipeline>(factory.CreateGraphicsPipeline(PipelineDescription(shaders, layout)));
    }

    [Theory]
    [InlineData(GpuDiagnosticStatus.Unsupported, GpuDiagnosticAvailabilityReason.NotRequested)]
    [InlineData(GpuDiagnosticStatus.Invalid, GpuDiagnosticAvailabilityReason.QueryFailed)]
    public void PipelineCompilerReportPreservesNativeAvailability(GpuDiagnosticStatus status, GpuDiagnosticAvailabilityReason reason)
    {
        var witness = KhaozEngine.Gpu.Vulkan.Internal.VulkanPipelineDiagnostics.DisabledIdentity;
        var native = new khaoz_gpu_diagnostic_read_result { status = (uint)status, reason = (uint)reason };
        var report = CppGpuDiagnosticPipeline.MaterializeCompilerReport(witness, in native, []);
        Assert.Same(witness, report.Identity);
        Assert.Equal(status, report.Status);
        Assert.Empty(report.Executables);
    }

    [Fact]
    public void AvailablePipelineCompilerReportKeepsTheNativeIdentity()
    {
        var construction = KhaozEngine.Gpu.Vulkan.Internal.VulkanPipelineDiagnostics.DisabledIdentity;
        var captured = construction with
        {
            PipelineSha256 = new(new string('a', 64), "test-pipeline/1", GpuDiagnosticStatus.Available, null),
            DiagnosticConfigurationSha256 = new(new string('b', 64), "test-capture/1", GpuDiagnosticStatus.Available, null),
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(new GpuPipelineCompilerReport(
            captured, GpuDiagnosticStatus.Available, null, []));
        var native = new khaoz_gpu_diagnostic_read_result
        {
            status = (uint)GpuDiagnosticStatus.Available,
            written_bytes = (uint)payload.Length,
        };

        var report = CppGpuDiagnosticPipeline.MaterializeCompilerReport(construction, in native, payload);
        Assert.Equal(GpuDiagnosticStatus.Available, report.Status);
        Assert.Equal(captured.PipelineSha256, report.Identity.PipelineSha256);
        Assert.Equal(captured.DiagnosticConfigurationSha256, report.Identity.DiagnosticConfigurationSha256);
    }

    [Fact]
    public void TimestampLossRefusalUsesTheTimestampFamily()
    {
        var native = new khaoz_gpu_refusal { reason = (uint)khaoz_gpu_reason.KHAOZ_GPU_REASON_DEVICE_LOST };
        var refusal = Assert.IsType<GpuTimestampStateException>(NativeGpuTimestampRefusal.Translate(in native,
            GpuBackendKind.VulkanNative, nameof(IGpuTimestampPool.TryResolve), "Device unavailable", "completion"));
        Assert.Equal(GpuTimestampRefusal.TimestampDeviceUnavailable, refusal.Reason);
        Assert.Equal(GpuBackendKind.VulkanNative, refusal.Backend);
    }

    [NativeFact]
    public void ForeignCandidateTimestampPoolIdentifiesItsOwnerAndType()
    {
        using var device = Assert.IsType<CppGpuDevice>(Open());
        using var other = Assert.IsType<CppGpuDevice>(Open());
        using var commands = device.Factory.CreateCommandList();
        commands.Begin();
        // Native Vulkan cannot allocate timestamp pools until its backend hooks are implemented.
        const ulong opaqueHandle = 0x1000;
        var foreign = new CppGpuTimestampPool(other, opaqueHandle, 1);
        var refusal = Assert.Throws<GpuResourceOwnershipArgumentException>(() => commands.BeginTimestamps(foreign, 1));
        Assert.Equal(GpuResourceOwnershipRefusal.DifferentDevice, refusal.Reason);
        Assert.Equal("pool", refusal.ParamName);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ActualType);
        Assert.Equal(typeof(CppGpuTimestampPool), refusal.ExpectedType);
        Assert.Equal(opaqueHandle, refusal.ResourceHandle);
        Assert.Equal(device.Handle, refusal.ExpectedOwner);
        Assert.Equal(other.Handle, refusal.ActualOwner);
        commands.End();
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenDiagnosticRefusalIdentifiesTheRequestedFeature(bool runtimeInvocations)
    {
        var provider = Assert.IsAssignableFrom<IGpuHeadlessDiagnosticProvider>(KhaozEngineVulkan.CreateCandidate());
        var request = new GpuPipelineDiagnosticRequest(!runtimeInvocations, runtimeInvocations);
        var baseline = provider.ResolveHeadlessSettings(new(false, false));
        var fromResolve = Assert.Throws<VulkanFeatureException>(() => provider.ResolveHeadlessSettings(request));
        var frozen = baseline.WithDiagnostics(request);
        var fromOpen = Assert.Throws<VulkanFeatureException>(() => provider.CreateHeadless(frozen));
        string feature = runtimeInvocations ? nameof(GpuPipelineDiagnosticRequest.RuntimeInvocations)
            : nameof(GpuPipelineDiagnosticRequest.CompilerMetadata);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromResolve.Reason);
        Assert.Equal(VulkanFeatureRefusal.CandidateFeatureUnavailable, fromOpen.Reason);
        Assert.Equal(feature, fromResolve.FeatureName);
        Assert.Equal(feature, fromOpen.FeatureName);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromResolve.DiagnosticReason);
        Assert.Equal(GpuDiagnosticAvailabilityReason.BackendUnavailable, fromOpen.DiagnosticReason);
        Assert.Equal(request, fromResolve.DiagnosticRequest);
        Assert.Equal(request, fromOpen.DiagnosticRequest);
    }
}
